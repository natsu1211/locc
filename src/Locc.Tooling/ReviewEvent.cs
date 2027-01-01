using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    /// <summary>Records one human decision on a verified model response. Only approved corrections are reusable.</summary>
    internal sealed class ReviewEvent
    {
        private static readonly JsonSerializerOptions s_json = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private readonly JsonObject _record;

        internal ReviewEvent(Definition definition, Translation previous, string kind, string by, string? text,
            string? reason, string? severity, JsonObject? accepted)
        {
            FileName = PathFor(previous.Locale);
            _record = new JsonObject
            {
                ["kind"] = kind,
                ["id"] = definition.Id,
                ["tier"] = definition.Tier,
                ["slot"] = accepted?["slot"]?.ToString() ?? previous.Slot,
                ["locale"] = previous.Locale,
                ["rev"] = previous.Revision,
                ["source"] = previous.Source,
                ["origin"] = accepted?["origin"]?.ToString() ?? previous.Origin,
                ["aiText"] = accepted?["aiText"]?.ToString() ?? previous.Text,
                ["text"] = text,
                ["by"] = by,
                ["reason"] = reason ?? ""
            };
            if (severity != null)
            {
                _record["severity"] = severity;
            }
            ProjectFiles.ValidateUnicode(_record);
            var digest = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(_record));
            _record["eventId"] = Convert.ToHexStringLower(digest);
        }

        internal string FileName { get; }

        private static string PathFor(string locale) => $"memory/{locale}.jsonl";

        internal static IEnumerable<JsonObject> Read(string root, string locale)
        {
            var path = ProjectFiles.Resolve(root, PathFor(locale));
            return File.Exists(path) ? Parse(File.ReadLines(path)) : Array.Empty<JsonObject>();
        }

        internal static IEnumerable<JsonObject> Parse(IEnumerable<string> lines)
        {
            foreach (var line in lines)
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    yield return JsonNode.Parse(line) as JsonObject ?? throw new ProjectError("E-SCHEMA", "Invalid review event.");
                }
            }
        }

        // This merge runs under the same short project lock as the edit.
        internal static void Save(string root, string fileName, IEnumerable<ReviewEvent> events)
        {
            var path = ProjectFiles.Resolve(root, fileName);
            var before = File.Exists(path) ? File.ReadAllText(path) : "";
            var seen = Parse(before.Split('\n')).Select(row => row["eventId"]?.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
            var merged = new StringBuilder(before);
            foreach (var item in events)
            {
                if (!seen.Add(item._record["eventId"]!.GetValue<string>()))
                {
                    continue;
                }
                if (merged.Length != 0 && merged[^1] != '\n')
                {
                    merged.Append('\n');
                }
                merged.Append(item._record.ToJsonString(s_json)).Append('\n');
            }
            if (merged.Length != before.Length)
            {
                ProjectFiles.Replace(root, fileName, Encoding.UTF8.GetBytes(merged.ToString()));
            }
        }
    }
}
