using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Locc.Tooling
{
    /// <summary>Local diagnostics and cleanup for AI jobs. Authoring data and decision history are separate.</summary>
    public static partial class AiFiles
    {
        // Deserialize only the log. A full report can contain thousands of review findings.
        private sealed record StoredReport(StoredActivity? Report);

        private sealed record StoredActivity(AiActivity? Activity);

        internal static void Save(string root, AiOptions options, AiReport report)
        {
            var path = $".loc/runs/ai-{report.Log!.Id}.json";
            var data = new { options.Operation, options.Locale, report };
            ProjectFiles.Replace(root, path, JsonSerializer.SerializeToUtf8Bytes(data, JsonSerializerOptions.Web));
        }

        private static IEnumerable<FileInfo> Reports(string directory)
        {
            var folder = new DirectoryInfo(ProjectFiles.Resolve(Path.GetFullPath(directory), ".loc/runs"));
            if (!folder.Exists)
            {
                return Array.Empty<FileInfo>();
            }
            return folder.EnumerateFiles("ai-*.json")
                .Where(file => Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name)[3..], "N", out _))
                .OrderByDescending(file => file.LastWriteTimeUtc);
        }

        private static bool Readable(FileInfo file)
        {
            return file.Exists && file.LinkTarget == null && file.Length <= ProjectSnapshot.MaxFileBytes * 4;
        }

        private static bool ValidActivity(FileInfo file, AiActivity run)
        {
            return run.Events != null && run.Events.All(item => item != null)
                && run.Status is "completed" or "cancelled" or "failed"
                && run.Operation is "translate" or "review" or "lint-source" or "eval"
                && run.Locale != null && (run.Locale.Length == 0 || CldrData.Supports(run.Locale))
                && file.Name == $"ai-{run.Id}.json";
        }

        /// <summary>Reads only recent activity summaries and bounded event logs, never the raw results or credentials.</summary>
        public static IReadOnlyList<AiActivity> Recent(string directory)
        {
            var runs = new List<AiActivity>();
            foreach (var file in Reports(directory))
            {
                try
                {
                    if (!Readable(file))
                    {
                        continue;
                    }
                    using var stream = file.OpenRead();
                    var run = JsonSerializer.Deserialize<StoredReport>(stream, JsonSerializerOptions.Web)?.Report?.Activity;
                    if (run == null || !ValidActivity(file, run))
                    {
                        continue;
                    }
                    runs.Add(run);
                    if (runs.Count == 10)
                    {
                        break;
                    }
                }
                catch (Exception error) when (error is JsonException or FileNotFoundException)
                {
                    // A damaged report or concurrent clean must not hide the other local runs.
                }
            }
            return runs;
        }

        /// <summary>Removes only locc response caches and run reports, or lists them in a dry run.</summary>
        public static StoreResult Clean(string directory, bool dryRun = false)
        {
            var root = Path.GetFullPath(directory);
            var files = new List<string>();
            foreach (var (folder, pattern) in new[] { (".loc/cache/ai", "*.json"), (".loc/runs", "ai-*.json") })
            {
                var path = ProjectFiles.Resolve(root, folder);
                if (!Directory.Exists(path))
                {
                    continue;
                }
                foreach (var file in Directory.EnumerateFiles(path, pattern).Order(StringComparer.Ordinal))
                {
                    var name = Path.GetFileNameWithoutExtension(file);
                    if (folder == ".loc/runs" && name.EndsWith(".seen", StringComparison.Ordinal))
                    {
                        name = Path.GetFileNameWithoutExtension(name);
                    }
                    var owned = folder == ".loc/runs" ? Guid.TryParseExact(name[3..], "N", out _)
                        : name.Length == 64 && name.All(char.IsAsciiHexDigitLower);
                    if (owned)
                    {
                        files.Add(folder + "/" + Path.GetFileName(file));
                        if (!dryRun)
                        {
                            File.Delete(file);
                        }
                    }
                }
            }
            return new StoreResult(dryRun, files, Array.Empty<StoreChange>());
        }
    }
}
