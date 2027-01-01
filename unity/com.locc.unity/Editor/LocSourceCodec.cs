#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Locc.Uni
{
    // The framework's JSON reader exposes a typed XML tree on both editor runtimes.
    // Keep the full tree for compare-and-set, including author fields this UI does not edit.
    internal static class LocSourceCodec
    {
        internal static XElement Read(string report)
        {
            // The framework reserves a leading "__type" member for serialization metadata.
            // Escape one character in the CLI's compact member token. JSON string values are unchanged.
            report = report.Replace("\"__type\":", "\"\\u005F_type\":");
            using var reader = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(report), XmlDictionaryReaderQuotas.Max);
            return XElement.Load(reader, LoadOptions.PreserveWhitespace);
        }

        internal static LocSourceDraft Draft(XElement source)
        {
            var message = source.Element("message")!;
            var draft = new LocSourceDraft
            {
                Key = source.Element("key")!.Value,
                Text = message.Element("text")!.Value,
                Description = message.Element("desc")?.Value ?? ""
            };
            var arguments = message.Element("args");
            if (arguments == null)
            {
                return draft;
            }
            foreach (var field in arguments.Elements())
            {
                var argument = new LocSourceArgument
                {
                    Name = field.Attribute("item")?.Value ?? field.Name.LocalName,
                    Type = field.Element("type")!.Value,
                    Usage = field.Element("usage")?.Value ?? "required",
                    Description = field.Element("desc")?.Value ?? ""
                };
                foreach (var value in field.Elements("values").Elements())
                {
                    argument.Values.Add(value.Value);
                }
                foreach (var example in field.Elements("examples").Elements())
                {
                    argument.Examples.Add(example.Value);
                }
                draft.Arguments.Add(argument);
            }
            return draft;
        }

        internal static string Request(XElement? snapshot, LocSourceDraft opened, LocSourceDraft draft)
        {
            var fields = Object(snapshot == null ? "root" : "changes");
            if (snapshot != null && draft.Key != opened.Key)
            {
                fields.Add(Text("key", draft.Key));
            }
            if (snapshot == null || draft.Text != opened.Text)
            {
                fields.Add(Text("text", draft.Text));
            }
            if (draft.Description != opened.Description)
            {
                fields.Add(Text("desc", draft.Description));
            }
            if (!draft.SameArguments(opened))
            {
                fields.Add(Arguments(draft.Arguments));
            }

            var root = fields;
            if (snapshot != null)
            {
                root = Object("root");
                root.Add(new XElement("expected", snapshot.Attributes(), snapshot.Nodes()), fields);
            }
            return Encode(root);
        }

        internal static string Encode(XElement root)
        {
            using var stream = new MemoryStream();
            using (var writer = JsonReaderWriterFactory.CreateJsonWriter(stream, Encoding.UTF8, false))
            {
                root.WriteTo(writer);
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static XElement Object(string name) => new XElement(name, new XAttribute("type", "object"));

        private static XElement Text(string name, string value) => new XElement(name, new XAttribute("type", "string"), value);

        private static XElement Arguments(List<LocSourceArgument> arguments)
        {
            var result = Object("args");
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var argument in arguments)
            {
                if (!names.Add(argument.Name.Normalize()))
                {
                    throw new ArgumentException(LocUi.DuplicateArgument + " " + argument.Name);
                }

                // This is the framework JSON mapping for arbitrary object member names.
                var field = new XElement(XName.Get("item", "item"), new XAttribute(XNamespace.Xmlns + "a", "item"),
                    new XAttribute("item", argument.Name), new XAttribute("type", "object"), Text("type", argument.Type));
                if (argument.Usage != "required")
                {
                    field.Add(Text("usage", argument.Usage));
                }
                if (argument.Description.Length > 0)
                {
                    field.Add(Text("desc", argument.Description));
                }
                if (argument.Type == "enum")
                {
                    field.Add(Items("values", argument.Values, argument));
                }
                if (argument.Examples.Count > 0)
                {
                    field.Add(Items("examples", argument.Examples, argument));
                }
                result.Add(field);
            }
            return result;
        }

        private static XElement Items(string name, List<string> values, LocSourceArgument argument)
        {
            var items = new XElement(name, new XAttribute("type", "array"));
            foreach (var value in values)
            {
                if (argument.Type != "int")
                {
                    items.Add(Text("item", value));
                }
                else if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                {
                    items.Add(new XElement("item", new XAttribute("type", "number"), number.ToString(CultureInfo.InvariantCulture)));
                }
                else
                {
                    throw new ArgumentException(LocUi.IntegerExample + " " + argument.Name);
                }
            }
            return items;
        }
    }
}
