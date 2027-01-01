using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public class PublicApiTests
    {
        [Test]
        public void PublicApi_Runtime_MatchesSnapshot()
        {
            MatchSnapshot("runtime-api", PublicApi.Describe(typeof(Localizer).Assembly));
        }

        // The adapters compile only inside an engine, so compare their declarations as text.
        [TestCase("unity-api", "unity/com.locc.unity/Runtime")]
        [TestCase("godot-api", "godot/addons/locc/Runtime")]
        public void PublicApi_Adapter_MatchesSnapshot(string name, string folder)
        {
            var files = Directory.GetFiles(Path.Combine(Workspace.Root, folder), "*.cs").OrderBy(Path.GetFileName, StringComparer.Ordinal);
            MatchSnapshot(name, string.Concat(files.Select(file => PublicApi.Declarations(File.ReadAllText(file)))));
        }

        [Test]
        public void PublicApi_Accessors_MatchSnapshot()
        {
            var build = ProjectCompiler.Compile(Path.Combine(Workspace.Root, "samples/LocalizationData"));
            MatchSnapshot("accessor-api", PublicApi.Declarations(Encoding.UTF8.GetString(build.GetArtifact("L.g.cs"))));
        }

        private static void MatchSnapshot(string name, string actual)
        {
            var snapshot = Path.Combine(Workspace.Root, "spec", name + ".txt");
            var expected = File.Exists(snapshot) ? File.ReadAllText(snapshot) : "";
            if (actual != expected)
            {
                var output = Path.Combine(TestContext.CurrentContext.WorkDirectory, name + ".actual.txt");
                File.WriteAllText(output, actual);
                TestContext.Out.WriteLine($"Actual public API written to {output}");
            }
            Assert.That(actual, Is.EqualTo(expected));
        }
    }

    internal static class PublicApi
    {
        private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            | BindingFlags.Static | BindingFlags.DeclaredOnly;

        private static readonly NullabilityInfoContext s_nullability = new();

        /// <summary>Lists public types and members, and the private fields that scenes serialize.</summary>
        internal static string Declarations(string source)
        {
            var builder = new StringBuilder();
            var hidden = -1;
            var values = -1;
            foreach (var line in source.Split('\n'))
            {
                var text = line.Trim();
                var depth = line.Length - line.TrimStart().Length;
                if (hidden >= 0 || values >= 0)
                {
                    if (values >= 0 && text.TrimEnd(',').All(char.IsLetterOrDigit) && text.Length > 0)
                    {
                        builder.Append(line.TrimEnd().TrimEnd(',')).Append('\n');
                    }
                    if (text == "}" && depth == Math.Max(hidden, values))
                    {
                        hidden = values = -1;
                    }
                    continue;
                }
                if (Regex.IsMatch(text, @"^(internal|private) .*\b(class|struct|interface|enum) "))
                {
                    hidden = depth;
                }
                else if (Regex.IsMatch(text, @"^(public|protected|\[SerializeField\]) "))
                {
                    var declaration = Regex.Replace(line.TrimEnd(), @"( =>.*|;|(?<=^[^(]*|\}) = .*;)$", "");
                    builder.Append(declaration).Append('\n');
                    values = text.Contains(" enum ") ? depth : -1;
                }
            }
            return builder.ToString();
        }

        internal static string Describe(Assembly assembly)
        {
            var builder = new StringBuilder();
            foreach (var type in assembly.GetExportedTypes().OrderBy(type => type.FullName, StringComparer.Ordinal))
            {
                builder.Append(DescribeType(type)).Append('\n');
                foreach (var member in DescribeMembers(type).OrderBy(line => line, StringComparer.Ordinal))
                {
                    builder.Append("    ").Append(member).Append('\n');
                }
            }
            return builder.ToString();
        }

        private static string DescribeType(Type type)
        {
            string kind;
            if (type.IsInterface)
            {
                kind = "interface";
            }
            else if (type.IsEnum)
            {
                kind = "enum";
            }
            else if (type.IsValueType)
            {
                kind = type.IsDefined(typeof(IsReadOnlyAttribute)) ? "readonly struct" : "struct";
            }
            else if (type.IsAbstract && type.IsSealed)
            {
                kind = "static class";
            }
            else
            {
                kind = type.IsSealed ? "sealed class" : type.IsAbstract ? "abstract class" : "class";
            }
            var bases = new List<string>();
            if (type.BaseType != null && type.BaseType != typeof(object) && type.BaseType != typeof(ValueType)
                && type.BaseType != typeof(Enum))
            {
                bases.Add(Name(type.BaseType));
            }
            bases.AddRange(type.GetInterfaces().Select(Name).OrderBy(name => name, StringComparer.Ordinal));
            var line = $"{kind} {type.FullName}";
            return bases.Count == 0 ? line : $"{line} : {string.Join(", ", bases)}";
        }

        private static IEnumerable<string> DescribeMembers(Type type)
        {
            foreach (var constructor in type.GetConstructors(Declared).Where(IsVisible))
            {
                yield return $"{(constructor.IsStatic ? "static " : "")}ctor({Parameters(constructor)})";
            }
            foreach (var method in type.GetMethods(Declared).Where(IsVisible))
            {
                if (method.IsSpecialName && !method.Name.StartsWith("op_", StringComparison.Ordinal))
                {
                    continue;
                }
                yield return DescribeMethod(type, method);
            }
            foreach (var property in type.GetProperties(Declared))
            {
                var accessors = new List<string>();
                if (property.GetMethod != null && IsVisible(property.GetMethod))
                {
                    accessors.Add("get;");
                }
                if (property.SetMethod != null && IsVisible(property.SetMethod))
                {
                    accessors.Add(property.SetMethod.ReturnParameter.GetRequiredCustomModifiers()
                        .Contains(typeof(IsExternalInit)) ? "init;" : "set;");
                }
                if (accessors.Count > 0)
                {
                    var accessor = property.GetMethod ?? property.SetMethod!;
                    var prefix = accessor.IsStatic ? "static " : "";
                    yield return $"{prefix}{Name(s_nullability.Create(property))} {property.Name} {{ {string.Join(" ", accessors)} }}";
                }
            }
            foreach (var @event in type.GetEvents(Declared))
            {
                if (@event.AddMethod != null && IsVisible(@event.AddMethod))
                {
                    var prefix = @event.AddMethod.IsStatic ? "static " : "";
                    yield return $"{prefix}event {Name(s_nullability.Create(@event))} {@event.Name}";
                }
            }
            foreach (var field in type.GetFields(Declared).Where(field => field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly))
            {
                if (type.IsEnum && field.IsSpecialName)
                {
                    continue;
                }
                var modifier = field.IsLiteral ? "const " : field.IsStatic ? field.IsInitOnly ? "static readonly " : "static " : field.IsInitOnly ? "readonly " : "";
                var value = field.IsLiteral ? $" = {Literal(field.GetRawConstantValue(), field.FieldType)}" : "";
                yield return $"{modifier}{Name(s_nullability.Create(field))} {field.Name}{value}";
            }
        }

        private static string DescribeMethod(Type type, MethodInfo method)
        {
            var builder = new StringBuilder();
            if (method.IsStatic)
            {
                builder.Append("static ");
            }
            else if (!type.IsInterface)
            {
                if (method.GetBaseDefinition() != method)
                {
                    builder.Append("override ");
                }
                else if (method.IsAbstract)
                {
                    builder.Append("abstract ");
                }
                else if (method.IsVirtual && !method.IsFinal)
                {
                    builder.Append("virtual ");
                }
            }
            builder.Append(Name(s_nullability.Create(method.ReturnParameter))).Append(' ').Append(method.Name);
            var arguments = method.GetGenericArguments();
            if (arguments.Length > 0)
            {
                builder.Append('<').Append(string.Join(", ", arguments.Select(argument => argument.Name))).Append('>');
            }
            builder.Append('(').Append(Parameters(method)).Append(')');
            foreach (var argument in arguments)
            {
                var constraints = argument.GetGenericParameterConstraints().Select(Name).ToList();
                var attributes = argument.GenericParameterAttributes;
                if ((attributes & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0)
                {
                    constraints.Remove("System.ValueType");
                    constraints.Insert(0, "struct");
                }
                else if ((attributes & GenericParameterAttributes.ReferenceTypeConstraint) != 0)
                {
                    constraints.Insert(0, "class");
                }
                if (constraints.Count > 0)
                {
                    builder.Append(" where ").Append(argument.Name).Append(" : ").Append(string.Join(", ", constraints));
                }
            }
            return builder.ToString();
        }

        private static string Parameters(MethodBase method)
        {
            return string.Join(", ", method.GetParameters().Select(Parameter));
        }

        private static string Parameter(ParameterInfo parameter)
        {
            var builder = new StringBuilder();
            if (parameter.IsDefined(typeof(ParamArrayAttribute)))
            {
                builder.Append("params ");
            }
            if (parameter.ParameterType.IsByRef)
            {
                builder.Append(parameter.IsOut ? "out " : parameter.IsIn ? "in " : "ref ");
            }
            builder.Append(Name(s_nullability.Create(parameter))).Append(' ').Append(parameter.Name);
            if (parameter.HasDefaultValue)
            {
                var type = parameter.ParameterType.IsByRef ? parameter.ParameterType.GetElementType()! : parameter.ParameterType;
                builder.Append(" = ").Append(Literal(parameter.DefaultValue, type));
            }
            return builder.ToString();
        }

        private static string Literal(object? value, Type type)
        {
            return value switch
            {
                null => type.IsValueType && Nullable.GetUnderlyingType(type) == null ? "default" : "null",
                string text => $"\"{text}\"",
                bool flag => flag ? "true" : "false",
                _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!
            };
        }

        private static bool IsVisible(MethodBase method)
        {
            return method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly;
        }

        private static string Name(NullabilityInfo info)
        {
            var type = info.Type.IsByRef ? info.Type.GetElementType()! : info.Type;
            if (type.IsArray)
            {
                var element = info.ElementType != null ? Name(info.ElementType) : Name(type.GetElementType()!);
                return Annotate($"{element}[]", type, info);
            }
            if (type.IsGenericType && Nullable.GetUnderlyingType(type) == null)
            {
                var arguments = info.GenericTypeArguments.Length == type.GetGenericArguments().Length
                    ? info.GenericTypeArguments.Select(Name)
                    : type.GetGenericArguments().Select(Name);
                return Annotate($"{BaseName(type)}<{string.Join(", ", arguments)}>", type, info);
            }
            return Annotate(Name(type), type, info);
        }

        private static string Annotate(string name, Type type, NullabilityInfo info)
        {
            return !type.IsValueType && info.ReadState == NullabilityState.Nullable ? name + "?" : name;
        }

        private static string Name(Type type)
        {
            if (type.IsByRef)
            {
                return Name(type.GetElementType()!);
            }
            if (type.IsGenericParameter)
            {
                return type.Name;
            }
            var underlying = Nullable.GetUnderlyingType(type);
            if (underlying != null)
            {
                return Name(underlying) + "?";
            }
            if (type.IsArray)
            {
                return Name(type.GetElementType()!) + "[]";
            }
            if (type.IsGenericType)
            {
                return $"{BaseName(type)}<{string.Join(", ", type.GetGenericArguments().Select(Name))}>";
            }
            return Keyword(type) ?? type.FullName!;
        }

        private static string BaseName(Type type)
        {
            var name = type.GetGenericTypeDefinition().FullName!;
            return name.Substring(0, name.IndexOf('`'));
        }

        private static string? Keyword(Type type)
        {
            if (type == typeof(void))
            {
                return "void";
            }
            return Type.GetTypeCode(type) switch
            {
                TypeCode.Boolean => "bool",
                TypeCode.Byte => "byte",
                TypeCode.Char => "char",
                TypeCode.Int32 => "int",
                TypeCode.Int64 => "long",
                TypeCode.String => "string",
                TypeCode.Double => "double",
                TypeCode.Object when type == typeof(object) => "object",
                _ => null
            };
        }
    }
}
