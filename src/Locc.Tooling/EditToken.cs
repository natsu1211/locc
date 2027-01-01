using System;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    /// <summary>Captures full authoring content before a human edit or a delayed external result.</summary>
    public sealed class EditToken
    {
        private readonly JsonObject _source;
        private readonly JsonObject? _entry;
        private readonly JsonObject _settings;

        internal EditToken(AuthoringProject project, Definition definition, string locale, JsonObject? written = null)
        {
            Root = project.Snapshot.Root;
            Key = definition.Key;
            Id = definition.Id;
            Source = definition.Text;
            Locale = project.Reader.Config.Locale(locale);
            if (locale == definition.Locale)
            {
                throw new ProjectError("E-SCHEMA", "A translation cannot replace the source.");
            }
            _source = SourceRecord(project, definition);
            _settings = Settings(project, definition);
            _entry = Slots(written ?? project.Entry(definition, locale, false, out _));
        }

        internal string Root { get; }

        /// <summary>Key at capture time. Renaming it invalidates this token.</summary>
        public string Key { get; }

        /// <summary>UUID used to detect replacement by another message with the same name.</summary>
        public string Id { get; }

        /// <summary>Source text shown to the editor when the token was captured.</summary>
        public string Source { get; }

        /// <summary>Target locale for this edit.</summary>
        public string Locale { get; }

        /// <summary>Text in the captured current slot, if present.</summary>
        public string? Current => _entry?["current"]?["text"]?.GetValue<string>();

        /// <summary>Text in the captured proposal, if present.</summary>
        public string? Candidate => _entry?["candidate"]?["text"]?.GetValue<string>();

        internal JsonObject? Slot(string name) => _entry?[name] as JsonObject;

        internal void Verify(AuthoringProject project, Definition definition)
        {
            if (Root != project.Snapshot.Root || Id != definition.Id || Key != definition.Key ||
                !JsonNode.DeepEquals(_source, SourceRecord(project, definition)) ||
                !JsonNode.DeepEquals(_settings, Settings(project, definition)) ||
                !JsonNode.DeepEquals(_entry, Slots(project.Entry(definition, Locale, false, out _))))
            {
                throw new ProjectError("E-CONFLICT", "The source or translation changed. Read it again before saving.");
            }
        }

        private static JsonObject? Slots(JsonObject? original)
        {
            var entry = original?.DeepClone().AsObject();
            entry?.Remove("key");
            return entry;
        }

        private static JsonObject SourceRecord(AuthoringProject project, Definition definition)
        {
            var name = definition.Key[(definition.Key.LastIndexOf('.') + 1)..];
            return project.Document(definition.File)["messages"]![name]!.DeepClone().AsObject();
        }

        private static JsonObject Settings(AuthoringProject project, Definition definition)
        {
            var file = project.Document(definition.File);
            var settings = new JsonObject
            {
                ["file"] = definition.File,
                ["defaults"] = file["defaults"]?.DeepClone(),
                ["sourceLocale"] = file["sourceLocale"]?.DeepClone()
            };
            foreach (var path in new[] { "loc.json", "glossary.json" })
            {
                if (project.Snapshot.Files.ContainsKey(path))
                {
                    settings[path] = project.Document(path).DeepClone();
                }
            }
            if (SourceRecord(project, definition)["characters"] is JsonArray references)
            {
                var selected = new JsonObject();
                foreach (var reference in references)
                {
                    var id = reference!.GetValue<string>();
                    selected[id] = project.Document("context/characters.json")["characters"]![id]!.DeepClone();
                }
                settings["characters"] = selected;
            }
            return settings;
        }
    }
}
