using System;
using System.Collections.Generic;
using System.Linq;
using static Locc.Tooling.Mf2Syntax;

namespace Locc.Tooling
{
    /// <summary>Checks the MF2 data model independently of available functions and application inputs.</summary>
    internal static class Mf2Validation
    {
        internal static void Validate(Message message)
        {
            var declared = new HashSet<string>(StringComparer.Ordinal);
            var annotated = new HashSet<string>(StringComparer.Ordinal);
            foreach (var declaration in message.Declarations)
            {
                var value = declaration.Value;
                CheckOptions(value.Options);
                // A use in a declaration implicitly declares an external input. An unused
                // application slot, however, does not introduce a name into the message.
                if (!declaration.Input && value.Variable)
                {
                    declared.Add(value.Operand!);
                }
                foreach (var option in value.Options)
                {
                    if (option.Variable)
                    {
                        declared.Add(option.Value);
                    }
                }
                if (!declared.Add(declaration.Name))
                {
                    throw new CompileError("E-VAR", declaration.At, $"Redeclared variable '{declaration.Name}'.");
                }
                if (value.Function != null || value.Variable && annotated.Contains(value.Operand!))
                {
                    annotated.Add(declaration.Name);
                }
            }

            foreach (var selector in message.Selectors)
            {
                if (!annotated.Contains(selector))
                {
                    throw new CompileError("E-MATCH", 0, $"Selector '{selector}' requires a function annotation.");
                }
            }

            var previous = new List<string?[]>();
            foreach (var variant in message.Variants)
            {
                if (variant.Keys.Length != message.Selectors.Length || previous.Any(keys => keys.SequenceEqual(variant.Keys)))
                {
                    throw new CompileError("E-MATCH", variant.At, "Wrong key count or duplicate variant.");
                }
                previous.Add(variant.Keys);
                foreach (var piece in variant.Pattern)
                {
                    if (piece is Value value)
                    {
                        CheckOptions(value.Expression.Options);
                    }
                    else if (piece is Tag tag)
                    {
                        CheckOptions(tag.Options);
                    }
                }
            }
            if (!previous.Any(keys => keys.All(key => key == null)))
            {
                throw new CompileError("E-MATCH", 0, "Missing all-wildcard variant.");
            }
        }

        private static void CheckOptions(Option[] options)
        {
            if (options.Length < 2)
            {
                return;
            }
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var option in options)
            {
                if (!names.Add(option.Name))
                {
                    throw new CompileError("E-SYNTAX", option.At, $"Duplicate option '{option.Name}'.");
                }
            }
        }
    }
}
