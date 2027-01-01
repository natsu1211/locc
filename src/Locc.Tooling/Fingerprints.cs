using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Locc.Tooling
{
    /// <summary>Lengths count UTF-8 bytes, so punctuation and embedded newlines cannot merge adjacent fields.</summary>
    internal static class Fingerprints
    {
        private static string Hash(params string[] fields)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Span<byte> size = stackalloc byte[4];
            foreach (var field in fields)
            {
                var bytes = Encoding.UTF8.GetBytes(field);
                BinaryPrimitives.WriteInt32BigEndian(size, bytes.Length);
                hash.AppendData(size);
                hash.AppendData(bytes);
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset().AsSpan(0, 8));
        }

        internal static string Revision(string text, string locale, int semanticVersion)
        {
            return Hash("locc.rev.v1", text, locale, semanticVersion.ToString(CultureInfo.InvariantCulture));
        }

        internal static string Content(string source, string text)
        {
            return Hash("locc.content.v1", source, text);
        }

        internal static string Seal(string id, string locale, string revision, string source, string text,
            string state, string origin, string by, string context)
        {
            if (state == "checked")
            {
                return Hash("locc.seal.v1", id, locale, revision, source, text, state, origin, by, context);
            }
            return Hash("locc.seal.v1", id, locale, revision, source, text, state, origin, by);
        }

        internal static string Context(JsonElement message, Argument[] arguments, IReadOnlyDictionary<string, string[]> characters)
        {
            var fields = new List<string>
            {
                "locc.ctx.v1", message.Text("desc", ""), message.Text("speaker", ""), message.Text("listener", ""),
                arguments.Length.ToString(CultureInfo.InvariantCulture)
            };
            foreach (var argument in arguments)
            {
                var details = message.GetProperty("args").GetProperty(argument.Name);
                var values = argument.Values ?? Array.Empty<string>();
                fields.Add(argument.Name.Normalize());
                fields.Add(argument.Type);
                fields.Add(argument.Usage);
                fields.Add(details.Text("desc", ""));
                fields.Add(values.Length.ToString(CultureInfo.InvariantCulture));
                fields.AddRange(values.Order(StringComparer.Ordinal));
                if (details.TryGetProperty("examples", out var examples))
                {
                    Schema.Require(examples.ValueKind == JsonValueKind.Array, "Expected an examples array.");
                    fields.Add(examples.GetArrayLength().ToString(CultureInfo.InvariantCulture));
                    foreach (var example in examples.EnumerateArray())
                    {
                        if (argument.Type == "int" && example.ValueKind == JsonValueKind.Number && example.TryGetInt64(out var n))
                        {
                            fields.Add(n.ToString(CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            Schema.Require(argument.Type != "int" && example.ValueKind == JsonValueKind.String,
                                "Example does not match argument type.");
                            var text = example.GetString()!;
                            Schema.Require(argument.Type != "enum" || values.Contains(text), "Unknown enum example.");
                            fields.Add(text);
                        }
                    }
                }
                else
                {
                    fields.Add("0");
                }
            }
            var references = message.Optional("characters")?.Strings() ?? Array.Empty<string>();
            fields.Add(references.Length.ToString(CultureInfo.InvariantCulture));
            foreach (var id in references.Order(StringComparer.Ordinal))
            {
                if (!characters.TryGetValue(id, out var character))
                {
                    throw new ProjectError("E-REF-MISSING", $"Unknown character '{id}'.");
                }
                fields.Add(id);
                fields.AddRange(character);
            }
            return Hash(fields.ToArray());
        }
    }
}
