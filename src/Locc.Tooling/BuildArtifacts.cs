using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace Locc.Tooling
{
    internal static class BuildArtifacts
    {
        internal const string Manifest = "build-manifest.json";
        internal const string Version = "locc/2";

        private static readonly JsonSerializerOptions s_options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
            NewLine = "\n"
        };

        internal static Dictionary<string, byte[]> Create(ProjectSnapshot snapshot, ProjectReader project, BuildResult result,
            Dictionary<string, CatalogEncoder> encoders, AccessorGenerator accessors)
        {
            var artifacts = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var (locale, bytes) in result.ValidatedCatalogs)
            {
                artifacts.Add($"catalogs/{locale}/common.json", bytes);
                artifacts.Add($"charset/{locale}.txt", encoders[locale].Characters.Encode());
            }
            artifacts.Add("L.g.cs", accessors.Generate());
            var messages = project.Messages.Values.OrderBy(message => message.Key, StringComparer.Ordinal).Select(message => new
            {
                message.Id,
                message.Key,
                sourceLocale = message.Locale,
                message.Text,
                desc = message.Description,
                args = message.Arguments,
                message.Tier,
                message.Screen,
                rev = message.Revision,
                ctx = message.Context
            });
            artifacts.Add("index.json", Encode(new { schemaVersion = 1, messages }));
            artifacts.Add("report.json", Encode(new
            {
                schemaVersion = 1,
                result.Status.Profile,
                result.Status.Locales,
                result.Status.Messages,
                result.Diagnostics
            }));
            artifacts.Add(Manifest, Encode(new
            {
                generator = Version,
                formatVersion = 1,
                messageFormat = "game-v1",
                cldr = CldrData.Version,
                result.Status.Profile,
                inputs = Digests(snapshot.Files),
                outputs = Digests(artifacts)
            }));
            return artifacts;
        }

        private static SortedDictionary<string, string> Digests(IReadOnlyDictionary<string, byte[]> files)
        {
            var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var (name, bytes) in files)
            {
                hashes.Add(name, Convert.ToHexStringLower(SHA256.HashData(bytes)));
            }
            return hashes;
        }

        private static byte[] Encode<T>(T data)
        {
            return JsonSerializer.SerializeToUtf8Bytes(data, s_options);
        }
    }
}
