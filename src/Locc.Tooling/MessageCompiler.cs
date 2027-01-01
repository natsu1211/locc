using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using static Locc.Tooling.Mf2Syntax;

namespace Locc.Tooling
{
    /// <summary>Parses a game-v1 message and resolves all declarations before catalog encoding.</summary>
    public static class MessageCompiler
    {
        /// <summary>Compiles one message against the ordered input slots and allowed markup.</summary>
        public static CompiledMessage Compile(string source, IReadOnlyList<Argument> arguments,
            IReadOnlyDictionary<string, TagRule> markup)
        {
            var syntax = new Mf2Syntax(source).Parse();
            Mf2Validation.Validate(syntax);
            return new Lowering(arguments, markup).Compile(syntax);
        }

        // Unannotated aliases preserve the resolved value and its selectability.
        // Applying a function again performs a new option resolution.
        private sealed record Operand(int? Slot, string? Literal, string Fn, bool Annotated,
            Dictionary<string, string> Options, bool InheritedSelect = false)
        {
            public JsonObject Encode()
            {
                var node = new JsonObject();
                if (Slot is int index)
                {
                    node["arg"] = index;
                }
                else
                {
                    node["literal"] = Literal;
                }
                node["fn"] = Fn;
                foreach (var (key, value) in Options.OrderBy(o => o.Key, StringComparer.Ordinal))
                {
                    node[key] = value;
                }
                return node;
            }
        }

        private sealed class Lowering
        {
            private readonly IReadOnlyList<Argument> _arguments;
            private readonly IReadOnlyDictionary<string, TagRule> _markup;
            private readonly Dictionary<string, Operand> _variables = new(StringComparer.Ordinal);
            private readonly HashSet<int> _selected = [];
            private readonly List<HashSet<int>> _outputs = [];

            public Lowering(IReadOnlyList<Argument> arguments, IReadOnlyDictionary<string, TagRule> markup)
            {
                _arguments = arguments;
                _markup = markup;
            }

            public CompiledMessage Compile(Message message)
            {
                if (_arguments.Count > Profile.MaxArguments)
                {
                    throw new CompileError("E-LIMIT", 0, "Too many arguments.");
                }
                var inputs = new HashSet<string>(StringComparer.Ordinal);
                foreach (var arg in _arguments)
                {
                    if (!inputs.Add(arg.Name.Normalize()) || arg.Type is not ("string" or "enum" or "int" or "message")
                        || arg.Usage is not ("required" or "optional" or "selector"))
                    {
                        throw new CompileError("E-SCHEMA", 0, $"Invalid or duplicate argument '{arg.Name}'.");
                    }
                }

                foreach (var declaration in message.Declarations)
                {
                    _variables[declaration.Name] = Resolve(declaration.Value);
                }

                var body = new JsonObject();
                if (message.Selectors.Length == 0)
                {
                    var parts = Pattern(message.Variants[0]);
                    if (parts.Count == 0)
                    {
                        body["text"] = "";
                    }
                    else if (parts.Count == 1 && parts[0] is JsonValue plain)
                    {
                        body["text"] = plain.GetValue<string>();
                    }
                    else
                    {
                        body["parts"] = parts;
                    }
                }
                else
                {
                    Matcher(message, body);
                }
                var uncertain = new List<string>();
                for (var i = 0; i < _arguments.Count; i++)
                {
                    if (_arguments[i].Usage != "required")
                    {
                        continue;
                    }
                    if (!_selected.Contains(i) && !_outputs.Any(branch => branch.Contains(i)))
                    {
                        throw new CompileError("E-ARG-USAGE", 0, $"Required argument '{_arguments[i].Name}' is unused.");
                    }
                    if (!_outputs.All(branch => branch.Contains(i)))
                    {
                        uncertain.Add(_arguments[i].Name);
                    }
                }
                return new(body, uncertain.ToArray());
            }

            private void Matcher(Message message, JsonObject body)
            {
                var selectors = new JsonArray();
                var variants = new JsonArray();
                var operands = new Operand[message.Selectors.Length];
                for (var i = 0; i < message.Selectors.Length; i++)
                {
                    var name = message.Selectors[i];
                    var operand = _variables[name];
                    if (operand.Fn == "game:message")
                    {
                        throw new CompileError("E-MATCH", 0, $"Selector '{name}' cannot reference a message.");
                    }
                    if (operand.InheritedSelect || operand.Options.ContainsKey("minimumIntegerDigits"))
                    {
                        throw Unsupported(0, "Inherited select or digit options on a selector");
                    }
                    operands[i] = operand;
                    selectors.Add(operand.Encode());
                }

                foreach (var variant in message.Variants)
                {
                    var keys = new JsonArray();
                    var reachable = true;
                    for (var i = 0; i < operands.Length; i++)
                    {
                        var key = variant.Keys[i];
                        keys.Add(key);
                        if (key == null)
                        {
                            continue;
                        }
                        if (operands[i].Fn == "integer" && !CatalogRules.NumericKey(key))
                        {
                            throw new CompileError("E-MATCH", variant.At, $"Invalid numeric key '{key}'.");
                        }
                        reachable &= CanMatch(operands[i], key);
                    }
                    if (reachable)
                    {
                        for (var i = 0; i < operands.Length; i++)
                        {
                            if (variant.Keys[i] != null && operands[i].Slot is int slot)
                            {
                                _selected.Add(slot);
                            }
                        }
                    }
                    // Even a branch outside the current domain must still pass syntax, type and markup checks.
                    variants.Add(new JsonObject { ["keys"] = keys, ["parts"] = Pattern(variant, reachable) });
                }
                body["selectors"] = selectors;
                body["variants"] = variants;
            }

            private bool CanMatch(Operand operand, string key)
            {
                if (operand.Fn == "string")
                {
                    if (operand.Slot is not int slot)
                    {
                        return operand.Literal!.Normalize() == key;
                    }
                    var contract = _arguments[slot];
                    return contract.Type != "enum" || contract.Values?.Any(value => value.Normalize() == key) == true;
                }
                if (CatalogRules.Category(key))
                {
                    return !operand.Options.TryGetValue("select", out var mode) || mode != "exact";
                }
                return (operand.Literal == null || operand.Literal == key)
                    && long.TryParse(key, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
                    && number.ToString(CultureInfo.InvariantCulture) == key;
            }

            private Operand Input(string name, int at)
            {
                if (_variables.TryGetValue(name, out var known))
                {
                    return known;
                }
                for (var i = 0; i < _arguments.Count; i++)
                {
                    if (_arguments[i].Name.Normalize() != name)
                    {
                        continue;
                    }
                    var fn = _arguments[i].Type switch
                    {
                        "int" => "integer",
                        "message" => "game:message",
                        _ => "string"
                    };
                    return _variables[name] = new(i, null, fn, false, []);
                }
                throw new CompileError("E-ARG-UNKNOWN", at, $"Unknown input '{name}'.");
            }

            private static CompileError Unsupported(int at, string feature)
                => new("E-UNSUPPORTED-FEATURE", at, $"{feature} is outside game-v1.");

            private static Dictionary<string, string> StaticOptions(Option[] options)
            {
                var result = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var option in options)
                {
                    if (option.Variable)
                    {
                        throw Unsupported(option.At, "Variable option");
                    }
                    result.Add(option.Name, option.Value);
                }
                return result;
            }

            private Operand Resolve(Expression expression)
            {
                var at = expression.At;
                if (expression.Attributes)
                {
                    throw Unsupported(at, "Attributes");
                }
                if (expression.Function is not (null or "integer" or "string" or "game:message"))
                {
                    throw Unsupported(at, $":{expression.Function}");
                }
                if (expression.Operand == null)
                {
                    throw Unsupported(at, "A function without an operand");
                }
                var operand = expression.Variable ? Input(expression.Operand, at)
                    : new Operand(null, expression.Operand, "string", false, []);
                if (expression.Function is not string fn)
                {
                    return operand;
                }
                string? literal = operand.Literal;
                if (fn == "integer" && literal != null && operand.Fn == "string" && !operand.Annotated)
                {
                    if (!long.TryParse(literal, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long n)
                        || literal != "-0" && n.ToString(CultureInfo.InvariantCulture) != literal)
                    {
                        throw new CompileError("E-ARG-TYPE", at, "Expected a decimal int64 literal.");
                    }
                    literal = n.ToString(CultureInfo.InvariantCulture);
                }
                else if (fn != operand.Fn)
                {
                    throw new CompileError("E-ARG-TYPE", at, $"Cannot apply :{fn} to {operand.Fn}.");
                }
                var options = new Dictionary<string, string>(operand.Options, StringComparer.Ordinal);
                var own = StaticOptions(expression.Options);
                foreach (var (name, value) in own)
                {
                    if (fn != "integer" || !Profile.IsIntegerOption(name, value))
                    {
                        throw Unsupported(at, $":{fn} option {name}={value}");
                    }
                    options[name] = value;
                }
                var inheritedSelect = options.ContainsKey("select") && !own.ContainsKey("select");
                return new(operand.Slot, literal, fn, true, options, inheritedSelect);
            }

            private JsonArray Pattern(Variant variant, bool reachable = true)
            {
                var parts = new JsonArray();
                var stack = new Stack<Tag>();
                var used = new HashSet<int>();
                var staticLength = 0;
                if (reachable)
                {
                    _outputs.Add(used);
                }
                foreach (var piece in variant.Pattern)
                {
                    switch (piece)
                    {
                        case Text text:
                            staticLength += text.Value.Length;
                            parts.Add(text.Value);
                            break;
                        case Value expression:
                            var value = Resolve(expression.Expression);
                            staticLength += value.Literal?.Length ?? 0;
                            if (value.Slot is int index)
                            {
                                used.Add(index);
                            }
                            parts.Add(value.Encode());
                            break;
                        case Tag tag:
                            parts.Add(Markup(tag, stack));
                            break;
                    }
                    if (staticLength > Profile.MaxOutput)
                    {
                        throw new CompileError("E-LIMIT", variant.At, "Expanded pattern exceeds the output budget.");
                    }
                }
                if (stack.TryPeek(out var open))
                {
                    throw new CompileError("E-MARKUP", open.At, $"Unclosed tag '{open.Name}'.");
                }
                return parts;
            }

            private JsonObject Markup(Tag tag, Stack<Tag> stack)
            {
                if (tag.Attributes)
                {
                    throw Unsupported(tag.At, "Attributes");
                }
                var options = StaticOptions(tag.Options);
                var option = options.FirstOrDefault();
                if (!_markup.TryGetValue(tag.Name, out var rule) || options.Count > 1
                    || !Profile.ValidMarkup(tag.Name, tag.Kind, option.Key, option.Value)
                    || rule.Kind != (tag.Kind == "standalone" ? "standalone" : "span")
                    || option.Key != null && rule.Values != null && !rule.Values.Contains(option.Value))
                {
                    throw new CompileError("E-MARKUP", tag.At, $"Disallowed tag or option '{tag.Name}'.");
                }
                if (tag.Kind == "open")
                {
                    if (stack.Count == Profile.MaxTags)
                    {
                        throw new CompileError("E-LIMIT", tag.At, "Too many nested tags.");
                    }
                    stack.Push(tag);
                }
                if (tag.Kind == "close" && (!stack.TryPop(out var open) || open.Name != tag.Name))
                {
                    throw new CompileError("E-MARKUP", tag.At, $"Unmatched closing tag '{tag.Name}'.");
                }
                var node = new JsonObject { ["markup"] = tag.Name, ["kind"] = tag.Kind };
                if (option.Key != null)
                {
                    node["options"] = new JsonObject { [option.Key] = option.Value };
                }
                return node;
            }
        }
    }
}
