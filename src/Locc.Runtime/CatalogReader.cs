using System;
using System.Collections.Generic;
using System.Globalization;

namespace Locc
{
    /// <summary>Reads only the versioned flat catalog grammar and validates all variants, including unreachable ones.</summary>
    internal sealed class CatalogReader
    {
        private readonly CatalogJson _json;
        private readonly Dictionary<MessageId, CatalogMessage> _byId = new Dictionary<MessageId, CatalogMessage>();
        private readonly Dictionary<string, CatalogMessage> _byKey = new Dictionary<string, CatalogMessage>(StringComparer.Ordinal);

        private CatalogReader(ReadOnlyMemory<byte> bytes)
        {
            _json = new CatalogJson(bytes);
        }

        internal static Catalog Read(ReadOnlyMemory<byte> bytes, string expectedLocale)
        {
            try
            {
                return new CatalogReader(bytes).ReadCatalog(expectedLocale);
            }
            catch (ArgumentException)
            {
                throw new CatalogException("Invalid Unicode in catalog.");
            }
        }

        private Catalog ReadCatalog(string expectedLocale)
        {
            var version = 0;
            string? profile = null;
            string? locale = null;
            string? cldr = null;
            _json.ReadObject(name =>
            {
                switch (name)
                {
                    case "formatVersion":
                        version = _json.ReadIndex();
                        break;
                    case "profile":
                        profile = _json.ReadString();
                        break;
                    case "locale":
                        locale = _json.ReadString();
                        break;
                    case "cldr":
                        cldr = _json.ReadString();
                        break;
                    case "messages":
                        _json.ReadObject(ReadMessage, Profile.MaxMessages);
                        break;
                    default:
                        throw _json.Error("Unknown catalog member.");
                }
            });
            _json.End();
            if (version != 1 || profile != "game-v1" || cldr != CldrData.Version || _byId.Count == 0)
            {
                throw _json.Error("Incompatible or incomplete catalog.");
            }
            if (locale == null || locale != expectedLocale || !CldrData.Supports(locale))
            {
                throw _json.Error("Unsupported or unexpected locale.");
            }
            return new Catalog(locale, _byId, _byKey);
        }

        private void ReadMessage(string rawId)
        {
            if (rawId.Length != 36 || !Guid.TryParseExact(rawId, "D", out var guid) || guid == Guid.Empty)
            {
                throw _json.Error("Invalid message UUID.");
            }
            var id = new MessageId(guid);
            var message = new CatalogMessage();
            _json.ReadObject(name =>
            {
                switch (name)
                {
                    case "key":
                        message.Key = _json.ReadString();
                        break;
                    case "textLocale":
                        message.TextLocale = _json.ReadString();
                        break;
                    case "text":
                        message.Text = _json.ReadString();
                        break;
                    case "args":
                        message.Arguments = _json.ReadArray(ReadArgument, Profile.MaxArguments);
                        break;
                    case "parts":
                        message.Parts = ReadParts();
                        break;
                    case "selectors":
                        message.Selectors = _json.ReadArray(ReadSelector, Profile.MaxSelectors);
                        break;
                    case "variants":
                        message.Variants = _json.ReadArray(ReadVariant, Profile.MaxVariants);
                        break;
                    default:
                        throw _json.Error("Unknown message member.");
                }
            });
            if (!Profile.IsKey(message.Key) || !_byId.TryAdd(id, message) || !_byKey.TryAdd(message.Key, message))
            {
                throw _json.Error("Invalid key, duplicate UUID or duplicate key.");
            }
            if (message.TextLocale != null && !CldrData.Supports(message.TextLocale))
            {
                throw _json.Error("Unsupported text locale.");
            }
            ValidateMessage(message);
        }

        private CatalogArgument ReadArgument()
        {
            var argument = new CatalogArgument();
            _json.ReadObject(name =>
            {
                switch (name)
                {
                    case "name":
                        argument.Name = _json.ReadString();
                        break;
                    case "type":
                        argument.Type = _json.ReadString();
                        break;
                    case "values":
                        argument.Values = _json.ReadArray(_json.ReadString, 256);
                        break;
                    default:
                        throw _json.Error("Unknown argument member.");
                }
            });
            if (!CatalogRules.ValidName(argument.Name) || !argument.Name.IsNormalized()
                || argument.Type is not ("string" or "enum" or "int" or "message"))
            {
                throw _json.Error("Invalid argument name or type.");
            }
            if (argument.Type == "enum")
            {
                var values = argument.Values;
                if (values == null || values.Length == 0 || Array.IndexOf(values, "") >= 0
                    || new HashSet<string>(values, StringComparer.Ordinal).Count != values.Length)
                {
                    throw _json.Error("Expected distinct enum symbols.");
                }
            }
            else if (argument.Values != null)
            {
                throw _json.Error("Only enum arguments can have symbols.");
            }
            return argument;
        }

        private CatalogVariant ReadVariant()
        {
            var variant = new CatalogVariant();
            var hasParts = false;
            _json.ReadObject(name =>
            {
                switch (name)
                {
                    case "keys":
                        variant.Keys = _json.ReadArray(_json.ReadKey, Profile.MaxSelectors);
                        break;
                    case "parts":
                        variant.Parts = ReadParts();
                        hasParts = true;
                        break;
                    default:
                        throw _json.Error("Unknown variant member.");
                }
            });
            if (!hasParts || variant.Keys.Length == 0)
            {
                throw _json.Error("Incomplete variant.");
            }
            return variant;
        }

        private CatalogPart[] ReadParts()
        {
            var parts = _json.ReadArray(ReadPart, Profile.MaxParts);
            var stack = new Stack<string>();
            foreach (var part in parts)
            {
                if (part.Kind == "open")
                {
                    if (stack.Count >= Profile.MaxTags)
                    {
                        throw _json.Error("Markup depth limit exceeded.");
                    }
                    stack.Push(part.Markup.Name);
                }
                else if (part.Kind == "close" && (stack.Count == 0 || stack.Pop() != part.Markup.Name))
                {
                    throw _json.Error("Mismatched markup.");
                }
            }
            if (stack.Count != 0)
            {
                throw _json.Error("Unclosed markup.");
            }
            return parts;
        }

        private CatalogOperand ReadSelector()
        {
            var operand = ReadPart().Operand;
            if (operand == null || operand.Function == "game:message" || operand.MinimumDigits != 0)
            {
                throw _json.Error("Invalid selector.");
            }
            return operand;
        }

        private CatalogPart ReadPart()
        {
            if (_json.IsString)
            {
                return new CatalogPart("text", text: _json.ReadString());
            }

            var operand = new CatalogOperand();
            string? tag = null;
            string? kind = null;
            string? option = null;
            string? value = null;
            var hasOptions = false;
            _json.ReadObject(field =>
            {
                switch (field)
                {
                    case "markup":
                        tag = _json.ReadString();
                        break;
                    case "kind":
                        kind = _json.ReadString();
                        break;
                    case "options":
                        _json.ReadObject(name =>
                        {
                            option = name;
                            value = _json.ReadString();
                        }, 1);
                        if (option == null)
                        {
                            throw _json.Error("Empty markup options.");
                        }
                        break;
                    case "arg":
                        operand.Slot = _json.ReadIndex();
                        break;
                    case "literal":
                        operand.Literal = _json.ReadString();
                        break;
                    case "fn":
                        operand.Function = _json.ReadString();
                        if (operand.Function.Length == 0)
                        {
                            throw _json.Error("Empty function name.");
                        }
                        break;
                    default:
                        ReadOption(operand, field);
                        hasOptions = true;
                        break;
                }
            });
            if (tag != null || kind != null || option != null)
            {
                if (tag == null || kind == null || !Profile.ValidMarkup(tag, kind, option, value)
                    || operand.Slot != -1 || operand.Literal != null || operand.Function.Length != 0 || hasOptions)
                {
                    throw _json.Error("Illegal markup or mixed part.");
                }
                return new CatalogPart(kind, markup: new LocMarkup(tag, value));
            }

            if ((operand.Slot >= 0) == (operand.Literal != null)
                || operand.Function is not ("string" or "integer" or "game:message")
                || hasOptions && operand.Function != "integer")
            {
                throw _json.Error("Invalid operand shape.");
            }
            if (operand.Literal != null)
            {
                if (operand.Function == "game:message")
                {
                    throw _json.Error("A message requires a typed input slot.");
                }
                if (operand.Function == "integer" &&
                    (!long.TryParse(operand.Literal, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out operand.Integer)
                     || operand.Integer.ToString(CultureInfo.InvariantCulture) != operand.Literal))
                {
                    throw _json.Error("Invalid integer literal.");
                }
            }
            return new CatalogPart("value", operand: operand);
        }

        private void ReadOption(CatalogOperand operand, string field)
        {
            var value = _json.ReadString();
            if (!Profile.IsIntegerOption(field, value))
            {
                throw _json.Error("Invalid integer option.");
            }
            switch (field)
            {
                case "select":
                    operand.Select = value;
                    break;
                case "minimumIntegerDigits":
                    operand.MinimumDigits = int.Parse(value, CultureInfo.InvariantCulture);
                    break;
                case "useGrouping":
                    operand.Grouping = value;
                    break;
                case "signDisplay":
                    operand.Sign = value;
                    break;
            }
        }

        private void ValidateMessage(CatalogMessage message)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var argument in message.Arguments)
            {
                if (!names.Add(argument.Name))
                {
                    throw _json.Error("Duplicate argument name.");
                }
            }
            var selectors = message.Selectors;
            var variants = message.Variants;
            if (selectors == null && variants == null)
            {
                if ((message.Text == null) == (message.Parts == null))
                {
                    throw _json.Error("Expected exactly one body.");
                }
                if (message.Parts != null)
                {
                    ValidateSlots(message, message.Parts);
                }
                return;
            }

            if (message.Text != null || message.Parts != null || selectors == null || selectors.Length == 0 || variants == null)
            {
                throw _json.Error("Invalid matcher.");
            }
            foreach (var operand in selectors)
            {
                ValidateSlot(message, operand);
            }
            var fallback = false;
            for (var i = 0; i < variants.Length; i++)
            {
                var keys = variants[i].Keys;
                if (keys.Length != selectors.Length)
                {
                    throw _json.Error("Key count mismatch.");
                }
                for (var j = 0; j < i; j++)
                {
                    if (SameKeys(keys, variants[j].Keys))
                    {
                        throw _json.Error("Duplicate variant.");
                    }
                }
                var wildcard = true;
                for (var dimension = 0; dimension < keys.Length; dimension++)
                {
                    var key = keys[dimension];
                    if (key != null && selectors[dimension].Function == "integer" && !CatalogRules.NumericKey(key))
                    {
                        throw _json.Error("Invalid numeric variant key.");
                    }
                    wildcard &= key == null;
                }
                fallback |= wildcard;
                ValidateSlots(message, variants[i].Parts);
            }
            if (!fallback)
            {
                throw _json.Error("Missing wildcard variant.");
            }
        }

        private static bool SameKeys(string?[] left, string?[] right)
        {
            for (var i = 0; i < left.Length; i++)
            {
                if (left[i] != right[i])
                {
                    return false;
                }
            }
            return true;
        }

        private void ValidateSlots(CatalogMessage message, CatalogPart[] parts)
        {
            foreach (var part in parts)
            {
                if (part.Operand != null)
                {
                    ValidateSlot(message, part.Operand);
                }
            }
        }

        private void ValidateSlot(CatalogMessage message, CatalogOperand operand)
        {
            if (operand.Slot < 0)
            {
                return;
            }
            if (operand.Slot >= message.Arguments.Length)
            {
                throw _json.Error("Argument slot out of range.");
            }
            var type = message.Arguments[operand.Slot].Type;
            var expected = type switch
            {
                "int" => "integer",
                "message" => "game:message",
                _ => "string"
            };
            if (operand.Function != expected)
            {
                throw _json.Error("Function does not match argument type.");
            }
        }
    }
}
