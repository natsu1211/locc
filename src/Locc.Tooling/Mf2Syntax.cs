using System;
using System.Collections.Generic;
using System.Text;

namespace Locc.Tooling
{
    // Syntax only. Parsing the whole message first keeps grammar errors distinct from
    // unknown functions, missing contracts and the more restrictive game profile.
    internal sealed class Mf2Syntax
    {
        internal sealed record Option(string Name, string Value, bool Variable, int At);
        internal sealed record Expression(string? Operand, bool Variable, string? Function, Option[] Options,
            bool Attributes, int At);
        internal abstract record Piece;
        internal sealed record Text(string Value) : Piece;
        internal sealed record Value(Expression Expression) : Piece;
        internal sealed record Tag(string Name, string Kind, Option[] Options, bool Attributes, int At) : Piece;
        internal sealed record Declaration(string Name, bool Input, Expression Value, int At);
        internal sealed record Variant(string?[] Keys, Piece[] Pattern, int At);
        internal sealed record Message(Declaration[] Declarations, string[] Selectors, Variant[] Variants);

        private readonly string _source;
        private int _position;

        internal Mf2Syntax(string source)
        {
            _source = source;
        }

        private char Current => _position == _source.Length ? '\0' : _source[_position];

        private bool Starts(string token) => _source.AsSpan(_position).StartsWith(token, StringComparison.Ordinal);

        private bool Take(char c)
        {
            if (Current != c)
            {
                return false;
            }
            _position++;
            return true;
        }

        private void Expect(char c)
        {
            if (!Take(c))
            {
                throw Error($"Expected '{c}'.");
            }
        }

        private CompileError Error(string detail) => new("E-SYNTAX", _position, detail);

        private void Limit(int count, int max, string what)
        {
            if (count > max)
            {
                throw new CompileError("E-LIMIT", _position, $"Too many {what} (limit {max}).");
            }
        }

        private static bool Bidi(char c) => c is '\u061c' or '\u200e' or '\u200f' or >= '\u2066' and <= '\u2069';

        private bool Space()
        {
            var required = false;
            while (Current is ' ' or '\t' or '\r' or '\n' or '\u3000' || Bidi(Current))
            {
                if (!Bidi(Current))
                {
                    required = true;
                }
                _position++;
            }
            return required;
        }

        private void RequiredSpace()
        {
            if (!Space())
            {
                throw Error("Expected whitespace.");
            }
        }

        private bool NameChar(bool first)
        {
            if (_position == _source.Length)
            {
                return false;
            }
            var code = char.ConvertToUtf32(_source, _position);
            if (!CatalogRules.NameCharacter(code, first))
            {
                return false;
            }
            _position += code > 0xffff ? 2 : 1;
            return true;
        }

        private string Name()
        {
            if (Bidi(Current))
            {
                _position++;
            }
            var start = _position;
            if (!NameChar(true))
            {
                throw Error("Expected name.");
            }
            while (NameChar(false))
            {
            }
            var name = _source[start.._position].Normalize();
            if (Bidi(Current))
            {
                _position++;
            }
            return name;
        }

        private string Identifier()
        {
            var name = Name();
            return Take(':') ? name + ":" + Name() : name;
        }

        private string Variable()
        {
            Expect('$');
            return Name();
        }

        private char Character()
        {
            if (Take('\\') && Current is not ('\\' or '{' or '}' or '|'))
            {
                throw Error("Invalid escape.");
            }
            return _source[_position++];
        }

        private string Literal()
        {
            if (!Take('|'))
            {
                var start = _position;
                while (NameChar(false))
                {
                }
                if (_position == start)
                {
                    throw Error("Expected a literal.");
                }
                return _source[start.._position];
            }

            var builder = new StringBuilder();
            while (_position < _source.Length && Current != '|')
            {
                builder.Append(Character());
            }
            Expect('|');
            return builder.ToString();
        }

        private (Option[] Options, bool Attributes) Suffix(bool optionsAllowed, bool separated)
        {
            var options = new List<Option>();
            var attributes = false;
            while (separated && Current is not ('}' or '/' or '\0'))
            {
                var at = _position;
                if (Take('@'))
                {
                    attributes = true;
                    Identifier();
                    separated = Space();
                    if (!Take('='))
                    {
                        continue;
                    }
                    Space();
                    Literal();
                }
                else
                {
                    if (!optionsAllowed || attributes)
                    {
                        throw Error("Unexpected option.");
                    }
                    var name = Identifier();
                    Space();
                    Expect('=');
                    Space();
                    var variable = Current == '$';
                    options.Add(new(name, variable ? Variable() : Literal(), variable, at));
                    Limit(options.Count, Profile.MaxOptions, "options");
                }
                separated = Space();
            }
            return (options.ToArray(), attributes);
        }

        private Expression ExpressionBody(int at)
        {
            var variable = Current == '$';
            string? operand = Current == ':' ? null : variable ? Variable() : Literal();
            var separated = Space();
            string? fn = null;
            if ((operand == null || separated) && Take(':'))
            {
                fn = Identifier();
                separated = Space();
            }
            var (options, attributes) = Suffix(fn != null, separated);
            Expect('}');
            return new(operand, variable, fn, options, attributes, at);
        }

        private Expression DeclarationValue()
        {
            var at = _position;
            Expect('{');
            Space();
            return ExpressionBody(at);
        }

        private Piece Placeholder()
        {
            var at = _position;
            Expect('{');
            Space();
            if (Current is not ('#' or '/'))
            {
                return new Value(ExpressionBody(at));
            }
            var close = _source[_position++] == '/';
            var name = Identifier();
            var (options, attributes) = Suffix(true, Space());
            var kind = close ? "close" : Take('/') ? "standalone" : "open";
            Expect('}');
            return new Tag(name, kind, options, attributes, at);
        }

        private Piece[] Pattern(bool quoted)
        {
            if (quoted)
            {
                Expect('{');
                Expect('{');
            }
            var pieces = new List<Piece>();
            while (_position < _source.Length && Current != '}')
            {
                if (Current == '{')
                {
                    pieces.Add(Placeholder());
                }
                else
                {
                    var text = new StringBuilder();
                    while (_position < _source.Length && Current is not ('{' or '}'))
                    {
                        text.Append(Character());
                    }
                    pieces.Add(new Text(text.ToString()));
                }
                Limit(pieces.Count, Profile.MaxParts, "parts");
            }
            if (quoted)
            {
                Expect('}');
                Expect('}');
            }
            return pieces.ToArray();
        }

        public Message Parse()
        {
            Limit(_source.Length, Profile.MaxText, "UTF-16 code units");
            for (var i = 0; i < _source.Length; i++)
            {
                if (char.IsSurrogatePair(_source, i))
                {
                    i++;
                    continue;
                }
                if (_source[i] == '\0' || char.IsSurrogate(_source[i]))
                {
                    throw new CompileError("E-SYNTAX", i, "Invalid message character.");
                }
            }
            Space();
            var complex = Current == '.' || Starts("{{");
            if (!complex)
            {
                _position = 0; // Initial space is part of a simple pattern.
            }
            var declarations = new List<Declaration>();
            while (complex && (Starts(".input") || Starts(".local")))
            {
                var at = _position;
                var input = Starts(".input");
                _position += 6;
                if (input)
                {
                    Space();
                    var value = DeclarationValue();
                    if (!value.Variable)
                    {
                        throw Error("An input must declare a variable.");
                    }
                    declarations.Add(new(value.Operand!, true, value, at));
                }
                else
                {
                    RequiredSpace();
                    var name = Variable();
                    Space();
                    Expect('=');
                    Space();
                    declarations.Add(new(name, false, DeclarationValue(), at));
                }
                Limit(declarations.Count, Profile.MaxDeclarations, "declarations");
                Space();
            }

            var selectors = new List<string>();
            var variants = new List<Variant>();
            if (complex && Starts(".match"))
            {
                _position += 6;
                RequiredSpace();
                do
                {
                    selectors.Add(Variable());
                    Limit(selectors.Count, Profile.MaxSelectors, "selectors");
                    RequiredSpace();
                } while (Current == '$');

                do
                {
                    var at = _position;
                    var keys = new List<string?>();
                    do
                    {
                        keys.Add(Take('*') ? null : Literal().Normalize());
                        Limit(keys.Count, Profile.MaxSelectors, "keys");
                        if (!Space() && !Starts("{{"))
                        {
                            throw Error("Expected a quoted pattern or whitespace.");
                        }
                    } while (!Starts("{{"));
                    variants.Add(new(keys.ToArray(), Pattern(true), at));
                    Limit(variants.Count, Profile.MaxVariants, "variants");
                    Space();
                } while (_position < _source.Length);
            }
            else
            {
                var at = _position;
                variants.Add(new([], Pattern(complex), at));
                if (complex)
                {
                    Space();
                }
            }

            if (_position != _source.Length)
            {
                throw Error("Unexpected trailing input.");
            }
            return new(declarations.ToArray(), selectors.ToArray(), variants.ToArray());
        }
    }
}
