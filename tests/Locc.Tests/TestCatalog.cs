using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Locc.Tooling;

namespace Locc.Tests
{
    internal sealed class TestCatalog : ICatalogSource
    {
        internal const string Id = "0b149d61-9bd6-47ac-aef1-d00200678041";
        internal const string OtherId = "305c9a1f-e1a3-4cf0-82b9-160bfb56a299";

        private readonly Dictionary<string, byte[]> _bytes = new Dictionary<string, byte[]>();

        internal void Set(string locale, byte[] bytes)
        {
            _bytes[locale] = bytes;
        }

        internal static byte[] Encode(JsonObject body, string locale = "en", string? textLocale = null,
            JsonObject? other = null)
        {
            var messages = new JsonObject { [Id] = body };
            body["key"] = "test.main";
            if (textLocale != null)
            {
                body["textLocale"] = textLocale;
            }
            if (other != null)
            {
                messages[OtherId] = other;
                other["key"] = "test.other";
            }
            var catalog = new JsonObject
            {
                ["formatVersion"] = 1,
                ["profile"] = "game-v1",
                ["locale"] = locale,
                ["cldr"] = "49",
                ["messages"] = messages
            };
            return Encoding.UTF8.GetBytes(catalog.ToJsonString());
        }

        internal static JsonObject Compile(string source, params Argument[] args)
        {
            var tags = new Dictionary<string, TagRule>
            {
                ["game:em"] = new TagRule("span", "free"),
                ["game:br"] = new TagRule("standalone", "free"),
                ["game:icon"] = new TagRule("standalone", "required", new[] { "confirm" })
            };
            var body = MessageCompiler.Compile(source, args, tags).Body;
            if (args.Length != 0)
            {
                var slots = new JsonArray();
                foreach (var arg in args)
                {
                    var slot = new JsonObject { ["name"] = arg.Name, ["type"] = arg.Type };
                    if (arg.Values != null)
                    {
                        slot["values"] = new JsonArray(Array.ConvertAll(arg.Values, v => (JsonNode?)v));
                    }
                    slots.Add(slot);
                }
                body["args"] = slots;
            }
            return body;
        }

        internal static async Task<Localizer> Load(JsonObject body, string locale = "en", string? textLocale = null)
        {
            var source = new TestCatalog();
            source.Set(locale, Encode(body, locale, textLocale));
            var localizer = new Localizer(source);
            await localizer.LoadAsync(locale);
            return localizer;
        }

        public Task<ReadOnlyMemory<byte>> LoadAsync(string locale, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<ReadOnlyMemory<byte>>(_bytes[locale]);
        }
    }
}
