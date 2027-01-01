using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Locc.Tooling
{
    public sealed partial class ReviewWorkspace
    {
        private sealed class PreviewSource : ICatalogSource
        {
            private readonly byte[] _catalog;

            internal PreviewSource(byte[] catalog)
            {
                _catalog = catalog;
            }

            public Task<ReadOnlyMemory<byte>> LoadAsync(string locale, CancellationToken cancellationToken)
            {
                return Task.FromResult<ReadOnlyMemory<byte>>(_catalog);
            }
        }

        /// <summary>Checks a proposed translation, then renders it with the game interpreter and example arguments.</summary>
        public async Task<JsonObject> PreviewAsync(string id, string locale, string text, IReadOnlyDictionary<string, string> input)
        {
            var message = Message(id);
            Reader.Config.Locale(locale);
            var compiled = ProjectStore.ValidateSuggestion(_project, message, locale, text);
            var choices = Choices(message, compiled.Body);
            var encoder = new CatalogEncoder(locale);
            encoder.Add(message.Id, message.Encode(compiled.Body, locale, locale));
            var nested = new HashSet<string>(StringComparer.Ordinal) { message.Id };
            var arguments = new List<LocArg>();
            foreach (var arg in message.Arguments)
            {
                var value = input.GetValueOrDefault(arg.Name) ?? choices[arg.Name][0];
                switch (arg.Type)
                {
                    case "int":
                        if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                        {
                            throw new ProjectError("E-ARG-TYPE", $"Expected a signed integer for '{arg.Name}'.");
                        }
                        arguments.Add(new LocArg(arg.Name, number));
                        break;
                    case "message":
                        var child = _project.Definition(value);
                        if (nested.Add(child.Id))
                        {
                            AddNested(encoder, child, locale);
                        }
                        arguments.Add(new LocArg(arg.Name, new LocText(value)));
                        break;
                    default:
                        arguments.Add(new LocArg(arg.Name, value));
                        break;
                }
            }
            var localizer = new Localizer(new PreviewSource(encoder.Finish()));
            LocDiagnostic? failure = null;
            localizer.Diagnostic += diagnostic => failure = diagnostic;
            await localizer.LoadAsync(locale).ConfigureAwait(false);
            var output = localizer.Format(message.Key, new LocArgs(arguments.ToArray()));
            if (failure.HasValue)
            {
                throw new ProjectError(failure.Value.Code, $"Check the arguments for '{failure.Value.Key}'.");
            }
            return Json(new { text = output, choices, warnings = compiled.UncertainArguments });
        }

        private void AddNested(CatalogEncoder encoder, Definition child, string locale)
        {
            var row = _status[(child.Id, locale)];
            var actual = row.TextLocale ?? child.Locale;
            var selected = _status[(child.Id, actual)].Selected;
            var pattern = child.Text;
            if (actual != child.Locale)
            {
                var entry = Reader.Translations[(child.Id, actual)];
                pattern = (selected == "candidate" ? entry.Candidate : entry.Current)!.Text;
            }
            var nested = MessageCompiler.Compile(pattern, child.Arguments, Reader.Config.Markup);
            encoder.Add(child.Id, child.Encode(nested.Body, locale, actual));
        }

        private Dictionary<string, List<string>> Choices(Definition message, JsonObject body)
        {
            var choices = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var arg in message.Arguments)
            {
                var values = new List<string>();
                if (arg.Examples is { } examples)
                {
                    values.AddRange(examples.EnumerateArray().Select(item => item.ToString()));
                }
                if (arg.Values != null)
                {
                    values.AddRange(arg.Values);
                }
                else if (arg.Type == "int")
                {
                    values.AddRange(new[] { "1", "0", "2", "3", "11", "21", "1234" });
                }
                else if (arg.Type == "message")
                {
                    values.AddRange(_messages.Where(item => item.Arguments.Length == 0).Take(20).Select(item => item.Key));
                }
                if (values.Count == 0)
                {
                    values.Add(arg.Name);
                }
                choices.Add(arg.Name, values.Distinct(StringComparer.Ordinal).ToList());
            }
            if (body["selectors"] is JsonArray selectors)
            {
                for (var i = 0; i < selectors.Count; i++)
                {
                    if (selectors[i]!["arg"] is not JsonValue index)
                    {
                        continue;
                    }
                    var arg = message.Arguments[index.GetValue<int>()];
                    var values = choices[arg.Name];
                    foreach (var variant in body["variants"]!.AsArray())
                    {
                        var key = variant!["keys"]![i]?.GetValue<string>();
                        if (key != null && !values.Contains(key) && (arg.Type == "string"
                            || arg.Type == "int" && long.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)))
                        {
                            values.Add(key);
                        }
                    }
                }
            }
            return choices;
        }
    }
}
