using System;
using System.Buffers;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;

namespace Locc.Tooling
{
    /// <summary>Encodes one message at a time. Aliased literals cannot grow an unbounded JSON string.</summary>
    internal sealed class CatalogEncoder : IBufferWriter<byte>
    {
        private static readonly JavaScriptEncoder s_encoder = JavaScriptEncoder.Create(UnicodeRanges.All);

        private readonly MemoryStream _bytes = new MemoryStream();
        private readonly Utf8JsonWriter _writer;
        private byte[] _chunk = new byte[16384];

        internal CharacterSet Characters { get; } = new CharacterSet();

        internal CatalogEncoder(string locale)
        {
            _writer = new Utf8JsonWriter(this, new JsonWriterOptions
            {
                Indented = true,
                Encoder = s_encoder,
                NewLine = "\n"
            });
            _writer.WriteStartObject();
            _writer.WriteNumber("formatVersion", 1);
            _writer.WriteString("profile", "game-v1");
            _writer.WriteString("locale", locale);
            _writer.WriteString("cldr", CldrData.Version);
            _writer.WriteStartObject("messages");
        }

        internal void Add(string id, JsonObject message)
        {
            _writer.WritePropertyName(id);
            message.WriteTo(_writer);
            _writer.Flush();
        }

        internal byte[] Finish()
        {
            _writer.WriteEndObject();
            _writer.WriteEndObject();
            _writer.Dispose();
            _bytes.WriteByte((byte)'\n');
            return _bytes.ToArray();
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            if (sizeHint > Profile.MaxCatalogBytes)
            {
                throw new ProjectError("E-LIMIT", "Catalog token too large.");
            }
            if (sizeHint > _chunk.Length)
            {
                _chunk = new byte[sizeHint];
            }
            return _chunk;
        }

        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;

        public void Advance(int count)
        {
            // Leave one byte for the final LF.
            if (_bytes.Length + count >= Profile.MaxCatalogBytes)
            {
                throw new ProjectError("E-LIMIT", "Catalog exceeds the byte limit.");
            }
            var required = (int)_bytes.Length + count;
            if (required > _bytes.Capacity)
            {
                _bytes.Capacity = Math.Min(Profile.MaxCatalogBytes, Math.Max(required, _bytes.Capacity * 2));
            }
            _bytes.Write(_chunk, 0, count);
        }
    }
}
