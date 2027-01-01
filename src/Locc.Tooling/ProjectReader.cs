using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Locc.Tooling
{
    /// <summary>Indexes source definitions before translations, independently of filename and key hints.</summary>
    internal sealed class ProjectReader
    {
        private readonly HashSet<string> _keys = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<(string Id, string Locale)> _entries = new HashSet<(string, string)>();
        private readonly List<(string File, string Id)> _sequence = new List<(string, string)>();
        private readonly Dictionary<string, string[]> _characters = new Dictionary<string, string[]>(StringComparer.Ordinal);
        private string _file = "";
        private string? _id;
        private string? _key;
        private string? _locale;
        private int _totalKeyLength;

        internal ProjectConfig Config { get; private set; } = null!;

        internal List<GlossaryTerm> Terms { get; } = new List<GlossaryTerm>();

        internal List<Diagnostic> AssetDiagnostics { get; } = new List<Diagnostic>();

        internal IReadOnlyDictionary<string, string[]> Characters => _characters;

        internal SortedDictionary<string, Definition> Messages { get; } = new SortedDictionary<string, Definition>(StringComparer.Ordinal);

        internal IEnumerable<Definition[]> Sequences => _sequence.GroupBy(item => item.File)
            .Select(group => group.Select(item => Messages[item.Id]).ToArray());

        internal Dictionary<(string Id, string Locale), TranslationEntry> Translations { get; } = new();

        internal Diagnostic? Read(ProjectSnapshot snapshot, bool sourcesOnly = false, bool allowEmpty = false)
        {
            try
            {
                ReadFile("loc.json", snapshot.Files["loc.json"], root => Config = new ProjectConfig(root));
                if (snapshot.Files.TryGetValue("context/characters.json", out var characters))
                {
                    ReadFile("context/characters.json", characters, ReadCharacters);
                }
                if (snapshot.Files.TryGetValue("glossary.json", out var glossary))
                {
                    ReadFile("glossary.json", glossary, ReadGlossary);
                }
                foreach (var pair in snapshot.Files)
                {
                    if (pair.Key.StartsWith("messages/", StringComparison.Ordinal))
                    {
                        ReadFile(pair.Key, pair.Value, ReadMessages);
                    }
                }
                Schema.Require(allowEmpty || Messages.Count > 0, "No messages found.");
                CheckReferences();
                if (snapshot.Files.TryGetValue(AssetReferences.Name, out var references))
                {
                    ReadFile(AssetReferences.Name, references, root => AssetReferences.Check(root, Messages, AssetDiagnostics));
                }
                if (sourcesOnly)
                {
                    return null;
                }
                foreach (var pair in snapshot.Files)
                {
                    if (pair.Key.StartsWith("translations/", StringComparison.Ordinal))
                    {
                        ReadFile(pair.Key, pair.Value, ReadEntries);
                    }
                }
                return null;
            }
            catch (ProjectError error)
            {
                return new Diagnostic(error.Code, error.Message, _file, _id, _key, _locale);
            }
            catch (JsonException error)
            {
                return new Diagnostic("E-SCHEMA", "Invalid JSON or duplicate property.", _file, _id, _key, _locale,
                    (int)(error.LineNumber ?? 0) + 1, (int)(error.BytePositionInLine ?? 0) + 1);
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                return new Diagnostic("E-SCHEMA", "Invalid Unicode or field value.", _file, _id, _key, _locale);
            }
        }

        private void ReadFile(string file, byte[] data, Action<JsonElement> read)
        {
            _file = file;
            _id = null;
            _key = null;
            _locale = null;
            using var document = ProjectFiles.ReadDocument(data);
            read(document.RootElement);
        }

        private void ReadMessages(JsonElement root)
        {
            root.Fields("schemaVersion", "namespace", "messages", "sourceLocale", "defaults", "sequence", "generated");
            Schema.Version(root);
            root.Flag("generated");
            if (root.TryGetProperty("sequence", out var sequence))
            {
                foreach (var id in sequence.Strings(Profile.MaxMessages))
                {
                    _sequence.Add((_file, Schema.Id(id)));
                }
            }
            var ns = Namespace(root);
            var locale = Config.Locale(root.Text("sourceLocale", Config.SourceLocale));
            var defaultTier = "ui";
            if (root.TryGetProperty("defaults", out var defaults))
            {
                defaults.Fields("tier");
                defaultTier = defaults.Text("tier");
                Schema.Require(Profile.IsToken(defaultTier), "Invalid default tier.");
            }
            var messages = root.Field("messages", JsonValueKind.Object);
            Schema.Require(messages.EnumerateObject().Any() || root.TryGetProperty("sequence", out _), "Empty message file.");
            foreach (var entry in messages.EnumerateObject())
            {
                _id = null;
                _locale = locale;
                _key = null;
                Schema.Require(Profile.IsToken(entry.Name), "Invalid message key.");
                var length = ns.Length + 1 + entry.Name.Length;
                if (length > Profile.MaxText || _totalKeyLength + length > Profile.MaxCatalogBytes)
                {
                    throw new ProjectError("E-LIMIT", "Expanded message keys exceed the catalog limits.");
                }
                _totalKeyLength += length;
                _key = ns + "." + entry.Name;
                Schema.Require(entry.Value.ValueKind == JsonValueKind.Object, "Expected a message definition.");
                _id = Schema.Id(entry.Value.Text("id"));
                _locale = Config.Locale(entry.Value.Text("sourceLocale", locale));
                if (Messages.ContainsKey(_id))
                {
                    throw new ProjectError("E-ID-DUP", "Duplicate message UUID.");
                }
                if (!_keys.Add(_key))
                {
                    throw new ProjectError("E-KEY-DUP", "Duplicate message key.");
                }
                if (Messages.Count >= Profile.MaxMessages)
                {
                    throw new ProjectError("E-LIMIT", "Too many messages.");
                }
                Messages.Add(_id, new Definition(_id, _key, _file, _locale, entry.Value, defaultTier, _characters));
            }
        }

        private void ReadEntries(JsonElement root)
        {
            root.Fields("schemaVersion", "namespace", "locale", "entries");
            Schema.Version(root);
            Namespace(root);
            _locale = Config.Locale(root.Text("locale"));
            foreach (var entry in root.Field("entries", JsonValueKind.Object).EnumerateObject())
            {
                _key = null;
                _id = null;
                _id = Schema.Id(entry.Name);
                if (!Messages.TryGetValue(_id, out var message))
                {
                    throw new ProjectError("E-REF-MISSING", "Translation refers to an unknown UUID.");
                }
                _key = message.Key;
                Schema.Require(_locale != message.Locale, "A translation cannot replace its source language.");
                if (!_entries.Add((_id, _locale)))
                {
                    throw new ProjectError("E-ID-DUP", "Duplicate translation UUID in the same locale.");
                }
                entry.Value.Fields("key", "current", "candidate", "comment");
                Schema.Require(!string.IsNullOrWhiteSpace(entry.Value.Text("key")), "Missing key hint.");
                Translations.Add((_id, _locale), new TranslationEntry(_id, _file, _locale, entry.Value));
            }
        }

        private void ReadCharacters(JsonElement root)
        {
            root.Fields("schemaVersion", "characters");
            Schema.Version(root);
            foreach (var pair in root.Field("characters", JsonValueKind.Object).EnumerateObject())
            {
                Schema.Require(Profile.IsToken(pair.Name), "Invalid character identifier.");
                pair.Value.Fields("name", "desc", "voice");
                _characters.Add(pair.Name, new[] { pair.Value.Text("name"), pair.Value.Text("desc", ""), pair.Value.Text("voice", "") });
            }
        }

        private void ReadGlossary(JsonElement root)
        {
            root.Fields("schemaVersion", "terms");
            Schema.Version(root);
            foreach (var term in root.Field("terms", JsonValueKind.Array).EnumerateArray())
            {
                Terms.Add(new GlossaryTerm(term, Config));
            }
        }

        private void CheckReferences()
        {
            foreach (var (file, id) in _sequence)
            {
                if (!Messages.ContainsKey(id))
                {
                    _file = file;
                    _id = id;
                    _key = null;
                    throw new ProjectError("E-REF-MISSING", "Unknown sequence UUID.");
                }
            }
            if (Messages.Values.All(message => message.References.Count == 0))
            {
                return;
            }
            var incoming = Messages.Keys.ToDictionary(id => id, _ => 0, StringComparer.Ordinal);
            foreach (var message in Messages.Values)
            {
                foreach (var id in message.References)
                {
                    if (!incoming.ContainsKey(id))
                    {
                        ReferenceError(message, "E-REF-MISSING", $"Unknown reference '{id}'.");
                    }
                    incoming[id]++;
                }
            }
            var pending = new Queue<string>(incoming.Where(pair => pair.Value == 0).Select(pair => pair.Key));
            while (pending.TryDequeue(out var next))
            {
                foreach (var id in Messages[next].References)
                {
                    if (--incoming[id] == 0)
                    {
                        pending.Enqueue(id);
                    }
                }
            }
            foreach (var pair in incoming)
            {
                if (pair.Value != 0)
                {
                    ReferenceError(Messages[pair.Key], "E-REF-CYCLE", "Cyclic message references.");
                }
            }
        }

        private void ReferenceError(Definition message, string code, string detail)
        {
            _file = message.File;
            _id = message.Id;
            _key = message.Key;
            _locale = message.Locale;
            throw new ProjectError(code, detail);
        }

        internal static string Namespace(JsonElement root)
        {
            var ns = root.Text("namespace");
            if (ns.Length > Profile.MaxText)
            {
                throw new ProjectError("E-LIMIT", "Namespace is too long.");
            }
            Schema.Require(ns.Split('.').All(Profile.IsToken), "Invalid namespace.");
            return ns;
        }
    }
}
