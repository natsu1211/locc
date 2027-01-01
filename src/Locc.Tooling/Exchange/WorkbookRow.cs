using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    internal sealed class WorkbookRow
    {
        internal static readonly string[] Headers =
        {
            "Key", "Source", "Translation", "Context", "Constraints", "Current", "Candidate",
            "Source locale", "Locale", "UUID", "rev", "locc.v1"
        };

        private readonly string[] _cells;

        internal WorkbookRow(int number, string[] cells)
        {
            Number = number;
            _cells = cells;
        }

        internal ProjectError? Problem { get; init; }

        internal int Number { get; }

        internal string Id => _cells[9];

        internal string Locale => _cells[8];

        internal string Text => _cells[2];

        internal static string[] Export(AuthoringProject project, Definition message, string locale)
        {
            var entry = project.Entry(message, locale, false, out _);
            var source = Source(project, message, locale, message.Key);
            var snapshot = new JsonObject
            {
                ["source"] = source,
                ["current"] = entry?["current"]?.DeepClone(),
                ["candidate"] = entry?["candidate"]?.DeepClone()
            };
            var record = project.Reader.Translations.GetValueOrDefault((message.Id, locale));
            var current = record?.Current?.Text ?? "";
            return new[]
            {
                message.Key, message.Text, current, Context(source), Constraints(message), current,
                record?.Candidate?.Text ?? "", message.Locale, locale, message.Id, message.Revision, snapshot.ToJsonString()
            };
        }

        internal JsonObject Original(AuthoringProject project, Definition message, string locale)
        {
            var original = ReadSnapshot();
            var source = Source(project, message, locale, _cells[0]);
            if (Locale != locale || message.Locale == locale || _cells[7] != message.Locale ||
                _cells[10] != message.Revision || _cells[1] != message.Text || _cells[3] != Context(source) ||
                _cells[4] != Constraints(message) || !JsonNode.DeepEquals(source, original["source"]))
            {
                throw new ProjectError("E-CONFLICT", "Source, locale or reference columns changed. Export again.");
            }
            return original;
        }

        private JsonObject ReadSnapshot()
        {
            try
            {
                var original = ProjectFiles.Parse(Encoding.UTF8.GetBytes(_cells[11]));
                ProjectFiles.ValidateUnicode(original);
                if (original["source"] is JsonObject && Matches(original, "current", _cells[5]) &&
                    Matches(original, "candidate", _cells[6]))
                {
                    return original;
                }
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or ProjectError)
            {
                throw new ProjectError("E-XLSX", "Invalid original snapshot. Export again.");
            }
            throw new ProjectError("E-CONFLICT", "The original translation columns changed. Export again.");
        }

        private static bool Matches(JsonObject original, string name, string text)
        {
            return original.TryGetPropertyValue(name, out var slot) && (slot == null ? text == "" :
                slot is JsonObject && slot["text"]?.GetValue<string>() == text);
        }

        private static JsonObject Source(AuthoringProject project, Definition message, string locale, string key)
        {
            var name = message.Key[(message.Key.LastIndexOf('.') + 1)..];
            var definition = project.Document(message.File)["messages"]![name]!.DeepClone();
            // Compare effective settings, so moving between shards preserves identity.
            definition["sourceLocale"] = message.Locale;
            definition["tier"] = message.Tier;
            var characters = new JsonObject();
            if (definition["characters"] is JsonArray references)
            {
                foreach (var reference in references)
                {
                    var id = reference!.GetValue<string>();
                    characters[id] = JsonSerializer.SerializeToNode(project.Reader.Characters[id]);
                }
            }
            return new JsonObject
            {
                ["key"] = key,
                ["locale"] = locale,
                ["definition"] = definition,
                ["characters"] = characters
            };
        }

        private static string Context(JsonObject source)
        {
            var message = source["definition"]!;
            var lines = new List<string>();
            foreach (var field in new[] { "desc", "speaker", "listener", "screen" })
            {
                if (message[field] != null)
                {
                    lines.Add($"{field}: {message[field]}");
                }
            }
            return string.Join("\n", lines);
        }

        private static string Constraints(Definition message)
        {
            var lines = new List<string> { message.Tier };
            if (message.MaxChars != null)
            {
                lines.Add($"Max characters: {message.MaxChars}");
            }
            if (message.MaxLines != null)
            {
                lines.Add($"Max lines: {message.MaxLines}");
            }
            foreach (var arg in message.Arguments)
            {
                var values = arg.Values == null ? "" : " (" + string.Join(", ", arg.Values) + ")";
                lines.Add($"${arg.Name} {arg.Type}{values}, {arg.Usage} {arg.Desc}".TrimEnd());
            }
            return string.Join("\n", lines);
        }
    }
}
