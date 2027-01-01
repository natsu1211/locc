using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    public static partial class AiFiles
    {
        internal sealed record CheckItem(string Key, string Status, ReviewIssue[] Issues, string? Id = null,
            string? Revision = null, string? Context = null);

        private sealed record CheckData(AiActivity Activity, CheckItem[] Results);

        private sealed record CheckFile(string Operation, CheckData Report);

        internal sealed record SourceReport(AiActivity Activity, int CheckedCount, CheckItem[] Items, HashSet<string> Confirmed)
        {
            internal int Remaining => Items.Count(item => !Confirmed.Contains(item.Key));
        }

        private static readonly JsonSerializerOptions s_checkOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            AllowDuplicateProperties = false
        };

        /// <summary>Lists the last ten source inspections independently of translation traffic. Omits finding text.</summary>
        public static JsonArray SourceChecks(string directory)
        {
            var runs = new JsonArray();
            foreach (var file in Reports(directory))
            {
                var check = ReadCheck(file);
                if (check == null)
                {
                    continue;
                }
                var activity = check.Activity;
                runs.Add(new JsonObject
                {
                    ["id"] = activity.Id,
                    ["startedAt"] = activity.StartedAt,
                    ["provider"] = activity.Provider,
                    ["status"] = activity.Status,
                    ["total"] = activity.Total,
                    ["failed"] = activity.Failed,
                    ["checkedCount"] = check.CheckedCount,
                    ["issueCount"] = check.Items.Sum(item => item.Issues.Length),
                    ["remaining"] = check.Remaining
                });
                if (runs.Count == 10)
                {
                    break;
                }
            }
            return runs;
        }

        private static bool OtherOperation(Stream stream)
        {
            // Save writes the operation first. Skip unrelated results without reading the whole file.
            // Reordered or longer headers still go through the regular deserializer.
            Span<byte> header = stackalloc byte[64];
            var length = stream.Read(header);
            stream.Position = 0;
            var reader = new Utf8JsonReader(header[..length], false, default);
            return reader.Read() && reader.TokenType == JsonTokenType.StartObject
                && reader.Read() && reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("operation")
                && reader.Read() && reader.TokenType == JsonTokenType.String && !reader.ValueTextEquals("lint-source");
        }

        private static SourceReport? ReadCheck(FileInfo file)
        {
            try
            {
                if (!Readable(file))
                {
                    return null;
                }
                using var stream = file.OpenRead();
                if (OtherOperation(stream))
                {
                    return null;
                }
                var data = JsonSerializer.Deserialize<CheckFile>(stream, s_checkOptions);
                if (data?.Operation != "lint-source")
                {
                    return null;
                }
                var activity = data.Report.Activity;
                if (activity.Operation != "lint-source" || !ValidActivity(file, activity))
                {
                    return null;
                }
                var rows = data.Report.Results;
                // Null elements inside JSON arrays are not covered by RespectNullableAnnotations.
                if (rows.Any(row => row == null || row.Issues.Any(issue => issue == null)))
                {
                    return null;
                }
                var issues = rows.Where(row => row.Status == "issues").ToArray();
                if (issues.Any(row => row.Issues.Length == 0 || !Profile.IsKey(row.Key)))
                {
                    return null;
                }
                return new SourceReport(activity, rows.Count(row => row.Status == "clean") + issues.Length, issues,
                    ReadProgress(file));
            }
            catch (Exception error) when (error is JsonException or ProjectError or FileNotFoundException)
            {
                // Invalid local results or a concurrent clean must not hide other inspections.
                return null;
            }
        }

        private static HashSet<string> ReadProgress(FileInfo report)
        {
            var file = new FileInfo(Path.ChangeExtension(report.FullName, ".seen.json"));
            try
            {
                if (Readable(file))
                {
                    using var stream = file.OpenRead();
                    return JsonSerializer.Deserialize<HashSet<string>>(stream, s_checkOptions) ?? new HashSet<string>();
                }
            }
            catch (Exception error) when (error is JsonException or FileNotFoundException)
            {
                // Missing or corrupt local progress cannot invalidate an inspection.
            }
            return new HashSet<string>();
        }

        internal static SourceReport SourceCheck(string directory, Guid run)
        {
            var path = ProjectFiles.Resolve(Path.GetFullPath(directory), $".loc/runs/ai-{run:N}.json");
            return ReadCheck(new FileInfo(path)) ?? throw new ProjectError("E-REF-MISSING", "The source check is unavailable.");
        }

        /// <summary>Changes local reading progress only. The report and the author's messages remain immutable.</summary>
        public static int ConfirmSourceCheck(string directory, Guid run, string key, bool confirmed)
        {
            var root = Path.GetFullPath(directory);
            using var writer = ProjectFiles.Lock(root);
            var report = SourceCheck(root, run);
            Schema.Require(report.Items.Any(item => item.Key == key), "This message has no findings in the selected check.");
            var changed = confirmed ? report.Confirmed.Add(key) : report.Confirmed.Remove(key);
            if (changed)
            {
                var keys = JsonSerializer.SerializeToUtf8Bytes(report.Confirmed.Order(StringComparer.Ordinal));
                ProjectFiles.Replace(root, $".loc/runs/ai-{run:N}.seen.json", keys);
            }
            return report.Remaining;
        }
    }
}
