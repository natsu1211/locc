#if TOOLS
#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Locc.Gdt;

internal sealed class LocIndex
{
    internal sealed class Argument
    {
        public required string Name { get; init; }

        public required string Type { get; init; }

        public string[] Values { get; init; } = Array.Empty<string>();
    }

    internal sealed class Message
    {
        public required string Id { get; init; }

        public required string Key { get; init; }

        public required string Text { get; init; }

        public required string Desc { get; init; }

        public required string SourceLocale { get; init; }

        public required Argument[] Args { get; init; }
    }

    private static readonly JsonSerializerOptions s_options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public int SchemaVersion { get; init; }

    public required Message[] Messages { get; init; }

    internal static LocIndex Load(string path)
    {
        using var stream = File.OpenRead(path);
        var index = JsonSerializer.Deserialize<LocIndex>(stream, s_options);
        if (index?.SchemaVersion != 1 || index.Messages == null)
        {
            throw new JsonException("Expected a locc schemaVersion 1 message index.");
        }
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var message in index.Messages)
        {
            if (message == null || !Guid.TryParseExact(message.Id, "D", out _) || string.IsNullOrEmpty(message.Key) ||
                message.Text == null || message.Desc == null || message.SourceLocale == null || message.Args == null)
            {
                throw new JsonException("Invalid message in the locc index.");
            }
            names.Clear();
            foreach (var argument in message.Args)
            {
                if (argument == null || string.IsNullOrEmpty(argument.Name) || !names.Add(argument.Name.Normalize()) ||
                    argument.Type is not ("int" or "enum" or "string" or "message") ||
                    argument.Type == "enum" && (argument.Values is not { Length: > 0 } ||
                        Array.Exists(argument.Values, value => value == null)))
                {
                    throw new JsonException("Invalid arguments for " + message.Key + ".");
                }
            }
        }
        return index;
    }

    internal Message? Find(string id)
    {
        return Array.Find(Messages, message => string.Equals(message.Id, id, StringComparison.OrdinalIgnoreCase));
    }
}
#endif
