using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Locc.Tooling;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;

namespace Locc.Studio
{
    internal sealed partial class WorkspaceSession : IDisposable
    {
        private const string LocalAuthor = "local";
        private readonly object _gate = new object();
        private readonly string _root;
        private readonly ProjectStore _store;
        private readonly IStudioCommands _commands;
        private readonly MemoryCache _edits = new MemoryCache(new MemoryCacheOptions { SizeLimit = 512 });
        private readonly FileSystemWatcher _watcher;
        private ReviewWorkspace _workspace;
        private long _version;
        private long _loaded;

        internal WorkspaceSession(IStudioCommands commands)
        {
            _commands = commands;
            _root = commands.Root;
            _store = new ProjectStore(_root);
            _watcher = new FileSystemWatcher(_root) { IncludeSubdirectories = true };
            _watcher.Created += Changed;
            _watcher.Changed += Changed;
            _watcher.Deleted += Changed;
            _watcher.Renamed += Renamed;
            _watcher.Error += (_, _) => Invalidate();
            _watcher.EnableRaisingEvents = true;
            _workspace = new ReviewWorkspace(_root);
        }

        internal long Version => Interlocked.Read(ref _version);

        internal void Invalidate() => Interlocked.Increment(ref _version);

        private void Renamed(object sender, RenamedEventArgs change)
        {
            if (Input(change.OldName) || Input(change.Name))
            {
                Invalidate();
            }
        }

        private void Changed(object sender, FileSystemEventArgs change)
        {
            if (Input(change.Name))
            {
                Invalidate();
            }
        }

        private static bool Input(string? name)
        {
            var top = name?.Split(Path.DirectorySeparatorChar)[0];
            return top is "loc.json" or "glossary.json" or "messages" or "translations" or "context" or "memory";
        }

        private ReviewWorkspace GetWorkspace()
        {
            var version = Version;
            if (_loaded != version)
            {
                _workspace = new ReviewWorkspace(_root);
                _loaded = version;
            }
            return _workspace;
        }

        internal JsonObject Page(string? locale, string? query, string? status, string? group, int? offset, int? limit,
            string? field, string? focus)
        {
            lock (_gate)
            {
                var page = GetWorkspace().Page(locale ?? "", query ?? "", status ?? "all", group ?? "",
                    offset ?? 0, limit ?? 100, field ?? "all", focus);
                page["version"] = _loaded;
                return page;
            }
        }

        internal JsonObject Detail(string id, string locale) => ReadDetail(id, locale, null);

        internal IResult ExportFiles()
        {
            lock (_gate)
            {
                return Results.Ok(new { files = GetWorkspace().JsonFiles });
            }
        }

        private JsonObject ReadDetail(string id, string locale, StoreResult? saved)
        {
            lock (_gate)
            {
                var workspace = GetWorkspace();
                var detail = workspace.Detail(id, locale);
                if (detail["sourceLocale"]!.ToString() != locale)
                {
                    detail["edit"] = Remember(workspace.Capture(id, locale, saved));
                }
                HideAttribution(detail["current"]);
                HideAttribution(detail["candidate"]);
                detail["version"] = _loaded;
                return detail;
            }
        }

        private static void HideAttribution(JsonNode? node)
        {
            if (node is not JsonObject slot)
            {
                return;
            }
            // A source edit must still detect changes to the underlying approval or provenance.
            slot["snapshot"] = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(slot)));
            slot["aiReviewed"] = slot["state"]?.ToString() == "checked"
                && slot["by"]?.ToString().StartsWith("ai:", StringComparison.Ordinal) == true;
            slot.Remove("origin");
            slot.Remove("by");
            slot.Remove("seal");
            if (slot["issues"] is JsonArray issues)
            {
                foreach (var issue in issues)
                {
                    if (issue is JsonObject finding)
                    {
                        finding["ai"] = finding["by"]?.ToString().StartsWith("ai:", StringComparison.Ordinal) == true;
                        finding.Remove("by");
                        finding.Remove("resolvedBy");
                    }
                }
            }
        }

        private string Remember(object snapshot)
        {
            var key = Guid.NewGuid().ToString("N");
            _edits.Set(key, snapshot, new MemoryCacheEntryOptions
            {
                Size = 1,
                SlidingExpiration = TimeSpan.FromHours(1)
            });
            return key;
        }

        internal Task<JsonObject> Preview(PreviewRequest request)
        {
            lock (_gate)
            {
                return GetWorkspace().PreviewAsync(request.Id, request.Locale, request.Text, request.Values);
            }
        }

        internal JsonObject SourceCheck(Guid run)
        {
            lock (_gate)
            {
                return GetWorkspace().SourceCheck(run);
            }
        }

        internal JsonArray Calibration()
        {
            lock (_gate)
            {
                return GetWorkspace().Calibration();
            }
        }

        internal IResult SetWorkflow(WorkflowRequest request)
        {
            try
            {
                _commands.SetReviewEnabled(request.ReviewEnabled, expectedVersion: request.ExpectedVersion);
                Invalidate();
                return Results.Ok(new { request.ReviewEnabled });
            }
            catch (ProjectError error) when (error.Code == "E-INPUT-CHANGED")
            {
                Invalidate();
                return Conflict("The project changed. Refresh before switching workflows.", null);
            }
        }

        internal IResult Write(EditRequest request)
        {
            if (!_edits.TryGetValue<EditToken>(request.Edit, out var edit) || edit == null)
            {
                return Conflict("The edit expired. Reload the row and compare changes.", null);
            }
            try
            {
                var action = request.Action switch
                {
                    "save" => "edit",
                    "ack" => "ack-context",
                    _ => request.Action
                };
                var result = _commands.Review(edit, action, LocalAuthor, request.Slot, request.Text,
                    request.Issue, request.Reason, request.Severity, comment: request.Comment, useCandidate: request.UseCandidate);
                if (result == null)
                {
                    return Results.BadRequest();
                }
                _edits.Remove(request.Edit);
                Invalidate();
                var message = ReadDetail(edit.Id, edit.Locale, result);
                return Results.Ok(new { success = true, version = message["version"], message });
            }
            catch (ProjectError error) when (error.Code is "E-CONFLICT" or "E-INPUT-CHANGED")
            {
                Invalidate();
                JsonObject? latest;
                try
                {
                    latest = Detail(edit.Id, edit.Locale);
                }
                catch (ProjectError missing) when (missing.Code == "E-REF-MISSING")
                {
                    latest = null;
                }
                return Conflict(error.Message, latest);
            }
        }

        private static IResult Conflict(string message, JsonObject? latest)
        {
            return Results.Conflict(new { diagnostic = new Diagnostic("E-CONFLICT", message), latest });
        }

        public void Dispose()
        {
            _watcher.Dispose();
            _edits.Dispose();
        }
    }
}
