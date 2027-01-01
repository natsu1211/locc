using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Locc.Tooling
{
    /// <summary>Runs explicit AI operations over project files. Compilation never creates this service.</summary>
    public sealed class AiPipeline
    {
        private readonly string _directory;
        private readonly IAiProvider? _provider;

        /// <summary>Sets the authoring root and provider for all roles. Only a dry run may omit the provider.</summary>
        public AiPipeline(string directory, IAiProvider? provider)
        {
            _directory = directory;
            _provider = provider;
        }

        /// <summary>Processes selected messages and reports progress after each decision.</summary>
        public async Task<AiReport> RunAsync(AiOptions options, Action<AiReport>? progress = null,
            CancellationToken cancellationToken = default, string? expectedVersion = null, AiRunLog? log = null)
        {
            var project = new AuthoringProject(_directory);
            var inputs = new AiInputs(project, options);
            var session = new AiSession(project, _provider, options, progress, cancellationToken);
            try
            {
                session.Report.InputVersion = project.Snapshot.PreviewVersion(options.DryRun, expectedVersion, inputs.Files);
            }
            catch (ProjectError error) when (log != null && !options.DryRun && error.Code == "E-INPUT-CHANGED")
            {
                // Keep the reason a confirmed job stopped without sending a request or touching any translation.
                session.Begin(log);
                session.Report.Findings.Enqueue(error.Diagnostic);
                log.Fail(error.Code);
                AiFiles.Save(project.Snapshot.Root, options, session.Report);
                throw;
            }
            if (options.Operation == "eval")
            {
                session.ReadGolden(inputs.Evaluation());
            }
            var messages = Select(project.Reader, session);
            if (!options.DryRun && _provider == null)
            {
                throw new ProjectError("E-AI-CONFIG", "Choose an AI provider before running a job.");
            }
            if (options.DryRun || messages.Count == 0)
            {
                return session.Report;
            }
            var id = _provider is LocalAiProvider local ? local.Id : "external";
            session.Begin(log ?? new AiRunLog(options, id, messages.Count));
            var context = new AiContext(project, options, inputs);
            var batches = context.Batches(messages);
            var settings = new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = options.Parallelism
            };
            try
            {
                await Parallel.ForEachAsync(batches, settings, async (batch, cancellation) =>
                {
                    AiTarget[] targets;
                    // AuthoringProject caches JSON nodes. Keep that step synchronous and outside the provider call.
                    lock (project)
                    {
                        targets = batch.Select((message, index) => context.Create(message, index + 1)).ToArray();
                    }
                    var worker = new AiBatch(session, context);
                    await worker.RunAsync(targets, cancellation).ConfigureAwait(false);
                }).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                session.Report.Cancelled = true;
            }
            session.Log.End(session.Report);
            AiFiles.Save(project.Snapshot.Root, options, session.Report);
            return session.Report;
        }

        private static List<Definition> Select(ProjectReader reader, AiSession session)
        {
            var options = session.Options;
            var config = reader.Config;
            Schema.Require(options.Operation is "translate" or "review" or "lint-source" or "eval", "Unknown AI operation.");
            Schema.Require(options.Slot == "current" || options.Operation == "review" && options.Slot == "candidate",
                "Select current or candidate for review.");
            Schema.Require(options.BatchSize is >= 1 and <= 64 && options.Parallelism is >= 1 and <= 16,
                "Use a batch size of 1 to 64 and parallelism of 1 to 16.");
            if (!config.ReviewEnabled && (options.Operation == "review" || options.Operation == "translate" && !session.DraftOnly))
            {
                throw new ProjectError("E-WORKFLOW", "Review is disabled. Enable it with locc project review on.", "loc.json");
            }
            var lint = options.Operation == "lint-source";
            var locale = lint ? "" : config.Locale(options.Locale);
            var defaults = options.Operation == "translate" ? "missing,stale,issues" : "all";
            var filters = (options.Only ?? defaults).Split(',', StringSplitOptions.TrimEntries);
            Schema.Require(filters.All(f => f == "all" || options.Operation switch
            {
                "translate" => f is "missing" or "stale" or "issues",
                "review" => f is "context" or "draft" or "issues",
                _ => false
            }), "Unknown AI filter.");
            var byId = options.Ids.Length > 0;
            Schema.Require(!byId || options.Keys.Length == 0, "Select messages by either key or ID.");
            var requested = byId ? options.Ids.Select(id => id.ToString("D")).ToHashSet(StringComparer.Ordinal)
                : options.Keys.ToHashSet(StringComparer.Ordinal);
            var all = requested.Count == 0;
            var selected = new List<Definition>();
            foreach (var message in reader.Messages.Values.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                if (!all && !requested.Remove(byId ? message.Id : message.Key) || message.Locale == locale
                    || options.Operation == "eval" && !session.Golden.ContainsKey(message.Id))
                {
                    continue;
                }
                if (config.Confidential(message.Key))
                {
                    session.Finish(new AiResult(message.Key, "confidential"));
                    continue;
                }
                var entry = reader.Translations.GetValueOrDefault((message.Id, locale));
                var current = entry?.Current;
                var target = options.Slot == "candidate" ? entry?.Candidate : current;
                if (options.Operation == "review" && target == null)
                {
                    continue;
                }
                if (!filters.Contains("all") && !filters.Any(filter => Matches(filter, message, target)))
                {
                    continue;
                }
                var proposing = options.Operation == "translate" && current != null && (current.Protected || options.PreserveCurrent);
                if (proposing && entry?.Candidate?.Protected == true)
                {
                    session.Finish(new AiResult(message.Key, "protected", "candidate"));
                    continue;
                }
                if (options.Operation == "translate" && !filters.Contains("all")
                    && entry?.Candidate is { Invalid: null, SealValid: true, IssueCount: 0 } pending
                    && pending.Revision == message.Revision && pending.Context == message.Context)
                {
                    session.Finish(new AiResult(message.Key, "pending-candidate", "candidate"));
                    continue;
                }
                if (options.DryRun)
                {
                    session.Finish(new AiResult(message.Key, "planned", proposing ? "candidate" : options.Slot));
                    continue;
                }
                selected.Add(message);
            }
            if (requested.Count != 0)
            {
                throw new ProjectError("E-REF-MISSING", "Unknown message in the selection.");
            }
            return selected;
        }

        private static bool Matches(string filter, Definition message, Translation? target)
        {
            return filter switch
            {
                "missing" => target == null,
                "stale" => target != null && target.Revision != message.Revision,
                "issues" => target?.IssueCount > 0,
                "context" => target != null && target.Context != message.Context,
                "draft" => target?.State == "draft",
                _ => false
            };
        }
    }
}
