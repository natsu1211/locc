using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Locc.Tooling;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;

namespace Locc.Studio
{
    internal sealed partial class WorkspaceSession
    {
        private sealed record PlannedJob(AiOptions Options, string Version, string Provider, string Configuration);

        private sealed record PlannedImport(string Format, string? Locale, byte[] Hash, string Version);

        private T? Take<T>(string confirmation) where T : class
        {
            lock (_gate)
            {
                if (!_edits.TryGetValue<T>(confirmation, out var plan))
                {
                    return null;
                }
                _edits.Remove(confirmation);
                return plan;
            }
        }

        internal AiProviderOptions Providers(AiOptions? plan = null)
        {
            ReviewWorkspace workspace;
            lock (_gate)
            {
                // Polling can overlap a translation write. Only an explicit plan needs to refresh the workspace.
                workspace = plan == null ? _workspace : GetWorkspace();
            }
            var draftOnly = plan?.Operation == "translate" ? plan.DraftOnly : true;
            return new AiProviderOptions(_root, workspace, draftOnly);
        }

        internal async Task<IResult> PlanAsync(AiOptions options, string? provider)
        {
            if (!options.DryRun)
            {
                return Results.BadRequest(new { diagnostic = new Diagnostic("E-USAGE", "A plan must use dryRun.") });
            }
            var providers = Providers(options);
            if (provider == null || !providers.Availability.ContainsKey(provider))
            {
                return Results.BadRequest(new { diagnostic = new Diagnostic("E-USAGE", "Choose a supported AI provider.") });
            }
            var selected = providers.Resolve(provider, options.Operation);
            if (options.Operation == "translate" && options.Ids.Length > 0 && options.Only == null)
            {
                options = options with { Only = "all" };
            }
            options = options with { PreserveCurrent = true };
            var report = await _commands.RunAiAsync(options);
            var keys = report.Results.Where(row => row.Status == "planned").Select(row => row.Key).ToArray();
            var confirmation = selected == null || keys.Length == 0 ? null :
                Remember(new PlannedJob(options with { Keys = keys, Ids = Array.Empty<Guid>(), DryRun = false },
                    report.InputVersion!, selected.Id, selected.ConfigurationVersion()));
            return Results.Ok(new
            {
                report.Results,
                report.Diagnostics,
                report.Success,
                confirmation,
                providers.Availability,
                providers.MissingModels,
                providers.LocalRelays
            });
        }

        internal IResult Start(AiJob job, string confirmation)
        {
            var plan = Take<PlannedJob>(confirmation);
            if (plan == null)
            {
                return Conflict("This confirmation is no longer valid. Select Start to confirm the current scope.", null);
            }
            var provider = Providers().Resolve(plan.Provider, plan.Options.Operation);
            if (provider == null || provider.ConfigurationVersion() != plan.Configuration)
            {
                return Conflict("The AI provider or its local settings changed. Select Start to confirm the current scope.", null);
            }
            return job.Start(plan.Options, plan.Version, provider)
                ? Results.Ok(new { running = true })
                : Conflict("An AI job is already running.", null);
        }

        internal async Task<IResult> ImportAsync(HttpRequest request, bool dryRun, string? confirmation, string? format, string? locale)
        {
            // Earlier clients sent the target locale for workbooks and no options for JSON.
            format ??= locale == null ? "json" : "xlsx";
            if (format is not ("json" or "xlsx") || format == "json" && locale != null)
            {
                return Results.BadRequest(new { diagnostic = new Diagnostic("E-USAGE", "Expected JSON or a locc XLSX workbook.") });
            }
            using var input = new MemoryStream();
            await request.Body.CopyToAsync(input, request.HttpContext.RequestAborted);
            var bytes = input.ToArray();
            var hash = SHA256.HashData(bytes);
            string? version = null;
            if (!dryRun)
            {
                var plan = confirmation == null ? null : Take<PlannedImport>(confirmation);
                if (plan == null || plan.Format != format || plan.Locale != locale || !hash.AsSpan().SequenceEqual(plan.Hash))
                {
                    return Conflict("Preview the file again before importing.", null);
                }
                version = plan.Version;
            }

            string? Confirm(int changed, string? inputVersion)
            {
                if (changed == 0)
                {
                    return null;
                }
                if (dryRun)
                {
                    return Remember(new PlannedImport(format, locale, hash, inputVersion!));
                }
                Invalidate();
                return null;
            }

            const string Changed = "The project changed. Preview the file again.";
            if (format == "xlsx")
            {
                var book = _commands.ImportWorkbook(bytes, locale, LocalAuthor, dryRun, version);
                if (book.Diagnostics.Any(issue => issue.Code == "E-INPUT-CHANGED"))
                {
                    return Conflict(Changed, null);
                }
                if (book.Locale == null && !book.Success)
                {
                    return Results.UnprocessableEntity(new { diagnostic = book.Diagnostics[0] });
                }
                return Results.Ok(new
                {
                    book.Locale,
                    book.Changed,
                    book.Unchanged,
                    book.Candidates,
                    book.Keys,
                    book.Diagnostics,
                    book.Success,
                    confirmation = Confirm(book.Changed, book.InputVersion)
                });
            }
            try
            {
                var result = _commands.ImportJson(bytes, LocalAuthor, dryRun, version);
                return Results.Ok(new
                {
                    result.Namespace,
                    result.Locale,
                    result.Changed,
                    result.Unchanged,
                    result.Files,
                    result.Keys,
                    confirmation = Confirm(result.Changed, result.InputVersion)
                });
            }
            catch (ProjectError error) when (error.Code == "E-INPUT-CHANGED")
            {
                return Conflict(Changed, null);
            }
        }
    }
}
