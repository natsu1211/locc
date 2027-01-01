using System;
using System.Collections.Generic;
using System.Text;

namespace Locc
{
    /// <summary>
    /// A forward-only cursor over the JSON tokens used by the catalog. Callers choose the next
    /// production. No generic value parser descends into unknown fields or allocates a DOM.
    /// </summary>
    internal sealed class CatalogJson
    {
        private const int MaxDepth = 12;
        private const int MaxTokens = 4000000;

        private readonly string _json;
        private int _position;
        private int _depth;
        private int _tokens;

        internal CatalogJson(ReadOnlyMemory<byte> data)
        {
            if (data.Length == 0 || data.Length > Profile.MaxCatalogBytes)
            {
                throw new CatalogException("Catalog size is outside the supported range.");
            }
            try
            {
                _json = new UTF8Encoding(false, true).GetString(data.Span);
            }
            catch (DecoderFallbackException)
            {
                throw new CatalogException("Invalid UTF-8.");
            }
        }

        internal CatalogException Error(string detail) => new CatalogException(detail, _position);

        private char Current => _position < _json.Length ? _json[_position] : '\0';

        private void SkipSpace()
        {
            while (Current is ' ' or '\t' or '\r' or '\n')
            {
                _position++;
            }
        }

        internal bool IsString
        {
            get
            {
                SkipSpace();
                return Current == '"';
            }
        }

        private bool Take(char token)
        {
            SkipSpace();
            if (Current != token)
            {
                return false;
            }
            _position++;
            return true;
        }

        private void Expect(char token)
        {
            if (!Take(token))
            {
                throw Error($"Expected '{token}'.");
            }
        }

        private void CountToken()
        {
            if (++_tokens > MaxTokens)
            {
                throw Error("Catalog has too many tokens.");
            }
        }

        private void Begin(char token)
        {
            CountToken();
            if (++_depth > MaxDepth)
            {
                throw Error("Catalog nesting limit exceeded.");
            }
            Expect(token);
        }

        internal void End()
        {
            SkipSpace();
            if (_position != _json.Length)
            {
                throw Error("Unexpected trailing input.");
            }
        }

        internal void ReadObject(Action<string> readProperty, int limit = 16)
        {
            Begin('{');
            if (!Take('}'))
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                do
                {
                    var name = ReadString();
                    if (names.Count >= limit || !names.Add(name))
                    {
                        throw Error("Too many or duplicate object members.");
                    }
                    Expect(':');
                    readProperty(name);
                } while (Take(','));
                Expect('}');
            }
            _depth--;
        }

        internal T[] ReadArray<T>(Func<T> readItem, int limit)
        {
            Begin('[');
            var items = new List<T>();
            if (!Take(']'))
            {
                do
                {
                    if (items.Count >= limit)
                    {
                        throw Error("Array limit exceeded.");
                    }
                    items.Add(readItem());
                } while (Take(','));
                Expect(']');
            }
            _depth--;
            return items.ToArray();
        }

        internal int ReadIndex()
        {
            CountToken();
            SkipSpace();
            if (Current < '0' || Current > '9')
            {
                throw Error("Expected a non-negative integer.");
            }
            var index = _json[_position++] - '0';
            if (index == 0)
            {
                return 0;
            }
            while (Current >= '0' && Current <= '9')
            {
                if (index > Profile.MaxArguments)
                {
                    throw Error("Index out of range.");
                }
                index = 10 * index + _json[_position++] - '0';
            }
            return index;
        }

        internal string? ReadKey()
        {
            SkipSpace();
            if (_json.AsSpan(_position).StartsWith("null".AsSpan(), StringComparison.Ordinal))
            {
                CountToken();
                _position += 4;
                return null;
            }
            var key = ReadString();
            if (!key.IsNormalized())
            {
                throw Error("Expected an NFC variant key.");
            }
            return key;
        }

        internal string ReadString()
        {
            CountToken();
            Expect('"');
            var start = _position;
            StringBuilder? output = null;
            while (_position < _json.Length)
            {
                var c = _json[_position++];
                if (c == '"')
                {
                    var length = _position - 1 - start;
                    return output == null
                        ? _json.Substring(start, length)
                        : output.Append(_json, start, length).ToString();
                }
                if (c < ' ')
                {
                    throw Error("Unescaped control character.");
                }
                if (c == '\\')
                {
                    output ??= new StringBuilder();
                    output.Append(_json, start, _position - 1 - start);
                    AppendEscape(output);
                    start = _position;
                }
                if ((output?.Length ?? 0) + _position - start > Profile.MaxText)
                {
                    throw Error("String limit exceeded.");
                }
            }
            throw Error("Unterminated string.");
        }

        private void AppendEscape(StringBuilder output)
        {
            if (_position == _json.Length)
            {
                throw Error("Incomplete escape.");
            }
            var c = _json[_position++];
            if (c == 'u')
            {
                var first = HexChar();
                if (char.IsLowSurrogate(first) || first == '\0')
                {
                    throw Error("Invalid character.");
                }
                output.Append(first);
                if (char.IsHighSurrogate(first))
                {
                    if (_position + 2 > _json.Length || _json[_position++] != '\\' || _json[_position++] != 'u')
                    {
                        throw Error("Incomplete surrogate pair.");
                    }
                    var second = HexChar();
                    if (!char.IsLowSurrogate(second))
                    {
                        throw Error("Invalid surrogate pair.");
                    }
                    output.Append(second);
                }
                return;
            }
            output.Append(c switch
            {
                '"' or '\\' or '/' => c,
                'b' => '\b',
                'f' => '\f',
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                _ => throw Error("Invalid escape.")
            });
        }

        private char HexChar()
        {
            var value = 0;
            for (var i = 0; i < 4; i++)
            {
                var c = Current;
                var digit = c switch
                {
                    >= '0' and <= '9' => c - '0',
                    >= 'a' and <= 'f' => c - 'a' + 10,
                    >= 'A' and <= 'F' => c - 'A' + 10,
                    _ => throw Error("Invalid Unicode escape.")
                };
                value = (value << 4) + digit;
                _position++;
            }
            return (char)value;
        }
    }
}
