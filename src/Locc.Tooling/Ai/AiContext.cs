using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    /// <summary>Builds the provider view from eligible messages, never from whole source files.</summary>
    internal sealed class AiContext
    {
        private readonly AuthoringProject _project;
        private readonly AiOptions _options;
        private readonly Dictionary<string, string[]> _neighbors = new(StringComparer.Ordinal);
        private readonly List<Definition[]> _sequences = new List<Definition[]>();
        private readonly Dictionary<string, List<JsonObject>> _examples = new(StringComparer.Ordinal);
        private readonly string _brief;
        private readonly string _style;
        private readonly JsonElement _markup;

        internal AiContext(AuthoringProject project, AiOptions options, AiInputs inputs)
        {
            _project = project;
            _options = options;
            _markup = JsonSerializer.SerializeToElement(project.Document("loc.json")["markup"]);
            _brief = inputs.Brief;
            _style = inputs.Style;
            foreach (var group in Eligible.OrderBy(message => message.Key, StringComparer.Ordinal).GroupBy(Group))
            {
                AddNeighbors(group.ToArray());
            }
            foreach (var sequence in project.Reader.Sequences)
            {
                var visible = sequence.Where(message => !Private(message)).ToArray();
                _sequences.Add(visible);
                AddNeighbors(visible);
            }
            if (options.Operation is "translate" or "review")
            {
                ReadExamples(inputs.Corrections);
            }
        }

        private IEnumerable<Definition> Eligible => _project.Reader.Messages.Values.Where(message => !Private(message));

        private bool Private(Definition message) => _project.Reader.Config.Confidential(message.Key);

        internal IEnumerable<Definition[]> Batches(List<Definition> selected)
        {
            var remaining = selected.Select(message => message.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var sequence in _sequences)
            {
                foreach (var batch in sequence.Where(message => remaining.Remove(message.Id)).Chunk(_options.BatchSize))
                {
                    yield return batch;
                }
            }
            var groups = selected.Where(message => remaining.Contains(message.Id)).GroupBy(Group);
            foreach (var batch in groups.SelectMany(group => group.Chunk(_options.BatchSize)))
            {
                yield return batch;
            }
        }

        private static string Group(Definition message)
        {
            return message.Screen.Length != 0 ? message.Screen : message.Key[..message.Key.LastIndexOf('.')];
        }

        private void AddNeighbors(Definition[] messages)
        {
            for (var i = 0; i < messages.Length; i++)
            {
                var nearby = new List<string>(2);
                if (i > 0)
                {
                    nearby.Add(messages[i - 1].Text);
                }
                if (i + 1 < messages.Length)
                {
                    nearby.Add(messages[i + 1].Text);
                }
                _neighbors[messages[i].Id] = nearby.ToArray();
            }
        }

        private void ReadExamples(IEnumerable<JsonObject> events)
        {
            var locale = _options.Locale;
            var corrections = events
                .Where(item => item["kind"]?.ToString() == "corrected")
                .ToLookup(item => item["id"]?.ToString());
            foreach (var message in Eligible)
            {
                if (!_project.Reader.Translations.TryGetValue((message.Id, locale), out var entry)
                    || entry.Current is not { State: "approved", SealValid: true, Invalid: null, Blocked: false } current
                    || current.Revision != message.Revision || current.Source != message.Text || current.Context != message.Context)
                {
                    continue;
                }
                var example = new JsonObject { ["key"] = message.Key, ["text"] = current.Text };
                var correction = corrections[message.Id].LastOrDefault(row =>
                    row["rev"]?.ToString() == message.Revision && row["text"]?.ToString() == current.Text);
                if (correction != null)
                {
                    example["correctedFrom"] = correction["aiText"]?.DeepClone();
                    example["reason"] = correction["reason"]?.DeepClone();
                }
                if (!_examples.TryGetValue(message.Text, out var examples))
                {
                    examples = new List<JsonObject>();
                    _examples.Add(message.Text, examples);
                }
                examples.Add(example);
            }
        }

        internal AiTarget Create(Definition message, int number)
        {
            var name = message.Key[(message.Key.LastIndexOf('.') + 1)..];
            var source = _project.Document(message.File)["messages"]![name]!.AsObject();
            var data = new JsonObject
            {
                ["key"] = message.Key,
                ["sourceLocale"] = message.Locale,
                ["source"] = message.Text,
                ["tier"] = message.Tier,
                ["rev"] = message.Revision,
                ["ctx"] = message.Context,
                ["nearby"] = JsonSerializer.SerializeToNode(_neighbors[message.Id])
            };
            foreach (var field in new[] { "args", "desc", "screen", "speaker", "listener", "limits" })
            {
                if (source[field] is JsonNode value)
                {
                    data[field] = value.DeepClone();
                }
            }
            if (source["characters"] is JsonArray ids)
            {
                var characters = new JsonObject();
                foreach (var id in ids)
                {
                    var key = id!.GetValue<string>();
                    characters[key] = _project.Document("context/characters.json")["characters"]![key]!.DeepClone();
                }
                data["characters"] = characters;
            }
            if (_examples.TryGetValue(message.Text, out var examples))
            {
                data["examples"] = new JsonArray(examples.Where(item => item["key"]!.ToString() != message.Key)
                    .Take(3).Select(item => item.DeepClone()).ToArray());
            }
            var terms = _project.Reader.Terms.Where(term => term.Applies(message.Key, _options.Locale)
                && message.Text.Contains(term.Source, StringComparison.Ordinal)).Select(term => term.Context());
            data["terms"] = JsonSerializer.SerializeToNode(terms);

            var edit = _options.Operation is "translate" or "review" ? new EditToken(_project, message, _options.Locale) : null;
            return new AiTarget(message, number, data, edit, _options.Slot);
        }

        internal string Input(IEnumerable<AiTarget> targets)
        {
            return JsonSerializer.Serialize(new
            {
                profile = "game-v1",
                locale = _options.Locale,
                project = _brief,
                style = _style,
                markup = _markup,
                items = targets.Select(item => item.Data())
            });
        }
    }
}
