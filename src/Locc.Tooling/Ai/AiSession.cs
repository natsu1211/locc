using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Locc.Tooling
{
    /// <summary>One shared reservation counter for all parallel batches and their follow-up reviews.</summary>
    internal sealed class AiSession
    {
        private readonly IAiProvider? _provider;
        private readonly Lazy<Dictionary<string, string>> _models;
        private readonly AuthoringProject _project;
        private readonly ProjectStore _store;
        private readonly CancellationToken _cancellation;
        private readonly Action<AiReport>? _progress;
        private int _remaining;

        internal AiSession(AuthoringProject project, IAiProvider? provider, AiOptions options, Action<AiReport>? progress,
            CancellationToken cancellation)
        {
            _project = project;
            _provider = provider;
            _models = new Lazy<Dictionary<string, string>>(() => provider is LocalAiProvider local
                ? local.Models(project.Reader.Config, options.Operation, options.DraftOnly) : project.Reader.Config.Models);
            _progress = progress;
            _remaining = options.OutputBudget;
            Options = options;
            _store = new ProjectStore(project.Snapshot.Root);
            _cancellation = cancellation;
        }

        internal AiOptions Options { get; }

        internal bool DraftOnly => Options.DraftOnly ?? !_project.Reader.Config.ReviewEnabled;

        internal AiReport Report { get; } = new AiReport();

        internal AiRunLog Log => Report.Log!;

        internal void Begin(AiRunLog log)
        {
            Report.Log = log;
            log.Report = Report;
        }

        internal StoreResult Write(string key, string role, Func<ProjectStore, StoreResult> change)
        {
            // Provider requests run in parallel. Writes within this run share one project snapshot protocol.
            lock (_store)
            {
                _cancellation.ThrowIfCancellationRequested();
                Log.Record("write", key, role);
                return change(_store);
            }
        }

        internal Dictionary<string, string> Golden { get; } = new(StringComparer.Ordinal);

        internal void ReadGolden(JsonObject data)
        {
            var root = JsonSerializer.SerializeToElement(data);
            root.Fields("schemaVersion", "cases");
            Schema.Version(root);
            foreach (var item in root.Field("cases", JsonValueKind.Array).EnumerateArray())
            {
                item.Fields("id", "expected");
                var id = Schema.Id(item.Text("id"));
                Schema.Require(_project.Reader.Messages.ContainsKey(id), "Unknown evaluation message.");
                Schema.Require(Golden.TryAdd(id, item.Text("expected")), "Duplicate evaluation message.");
            }
            Schema.Require(Golden.Count != 0, "An evaluation needs at least one golden case.");
        }

        internal void Evaluate(AiTarget target, string text)
        {
            var message = target.Definition;
            lock (_project)
            {
                ProjectStore.ValidateSuggestion(_project, message, Options.Locale, text);
            }
            var matched = text == Golden[message.Id];
            if (!matched)
            {
                Report.Findings.Enqueue(new Diagnostic("E-EVAL", "Output differs from the golden translation.",
                    $"eval/{Options.Locale}.json", message.Id, message.Key, Options.Locale));
            }
            Finish(new AiResult(message.Key, matched ? "matched" : "different"));
        }

        internal string Model(string role)
        {
            return _models.Value.GetValueOrDefault(role)
                ?? throw new ProjectError("E-AI-CONFIG", $"Configure ai.roles.{role} in loc.json.");
        }

        internal string Origin(string role, string version)
        {
            var prefix = _provider is LocalAiProvider local ? local.Id + "/" : "";
            return "ai:" + prefix + Model(role) + "@" + version;
        }

        internal void Finish(AiResult result, bool final = true, string? code = null)
        {
            Report.Items[result.Key] = result;
            Report.Log?.Outcome(result, final, code);
            _progress?.Invoke(Report);
        }

        internal void Fail(Definition message, string code, string detail)
        {
            Report.Findings.Enqueue(new Diagnostic(code, detail, message.File, message.Id, message.Key, Options.Locale));
            Finish(new AiResult(message.Key, "failed"), code: code);
        }

        private void VerifyPolicy()
        {
            // A rename can move a target or a neighboring line into a private namespace.
            // Our own completed translations do not invalidate the source snapshot.
            _project.Snapshot.Verify(sourcesOnly: true);
        }

        internal async Task<(string Content, string? Cache)> RequestAsync(string role, string prompt, string input,
            string key, int count, int attempt, CancellationToken cancellation)
        {
            var model = Model(role);
            VerifyPolicy();
            var root = _project.Snapshot.Root;
            var cache = Options.UseCache ? CachePath(role, model, prompt, input) : null;
            if (cache != null && attempt == 1)
            {
                var path = ProjectFiles.Resolve(root, cache);
                if (File.Exists(path))
                {
                    var cached = await File.ReadAllTextAsync(path, cancellation).ConfigureAwait(false);
                    lock (Log.Gate)
                    {
                        Report.CacheHits++;
                        Log.Record("cache", key, role, count, attempt);
                    }
                    return (cached, null);
                }
            }

            int reserved;
            lock (Log.Gate)
            {
                if (Report.Calls >= Options.MaxCalls || _remaining <= 0)
                {
                    throw new ProjectError("E-AI-BUDGET", "The AI call or output token budget has been exhausted.");
                }
                reserved = Math.Min(_remaining, 4096);
                _remaining -= reserved;
                Report.Calls++;
            }
            void Trace(string stage, int? exitCode)
            {
                Log.Record(stage, key, role, count, attempt, exitCode: exitCode);
            }

            var request = new AiRequest(role, model, prompt, input, reserved, Trace, VerifyPolicy);
            if (_provider is not HeadlessProvider)
            {
                Trace("request", null);
            }
            var response = await _provider!.CompleteAsync(request, cancellation).ConfigureAwait(false);
            if (response.OutputTokens > reserved || response.MinimumOutputTokens > reserved
                || response.OutputTokens < 0 || response.InputTokens < 0 || response.CostUsd < 0)
            {
                throw new ProjectError("E-AI-BUDGET", "Invalid usage reported by the provider.");
            }
            lock (Log.Gate)
            {
                Report.InputTokens += response.InputTokens ?? 0;
                Report.OutputTokens += response.OutputTokens ?? 0;
                if (response.CostUsd is decimal cost)
                {
                    Report.CostUsd = (Report.CostUsd ?? 0) + cost;
                }
                _remaining += reserved - (response.OutputTokens ?? reserved);
            }
            cancellation.ThrowIfCancellationRequested();
            VerifyPolicy();
            return (response.Content, cache);
        }

        internal void Cache(string path, string content)
        {
            VerifyPolicy();
            ProjectFiles.Replace(_project.Snapshot.Root, path, Encoding.UTF8.GetBytes(content));
        }

        private string CachePath(string role, string model, string prompt, string input)
        {
            var key = JsonSerializer.SerializeToUtf8Bytes(new { provider = _provider!.Name, role, model, prompt, input });
            var hash = Convert.ToHexStringLower(SHA256.HashData(key));
            return $".loc/cache/ai/{hash}.json";
        }
    }
}
