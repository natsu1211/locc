using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    /// <summary>One short-lived view. Parsing and validation run before the exclusive write window.</summary>
    internal sealed class AuthoringProject
    {
        private readonly Dictionary<string, JsonObject> _documents = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        private readonly List<(string Path, byte[]? Bytes)> _writes = new List<(string, byte[]?)>();
        private readonly List<ReviewEvent> _events = new List<ReviewEvent>();

        internal AuthoringProject(string root, bool sourcesOnly = false, bool allowEmpty = false, bool raw = false)
        {
            Snapshot = new ProjectSnapshot(root);
            if (!raw)
            {
                var error = Reader.Read(Snapshot, sourcesOnly, allowEmpty);
                if (error != null)
                {
                    throw new ProjectError(error);
                }
            }
        }

        internal ProjectSnapshot Snapshot { get; }

        internal ProjectReader Reader { get; } = new ProjectReader();

        internal List<StoreChange> Changes { get; } = new List<StoreChange>();

        internal IEnumerable<string> Sources => Snapshot.Files.Keys.Where(path => path.StartsWith("messages/", StringComparison.Ordinal));

        internal IEnumerable<string> Translations => Snapshot.Files.Keys.Where(path => path.StartsWith("translations/", StringComparison.Ordinal));

        internal Definition Definition(string key, bool expected = false)
        {
            return Reader.Messages.Values.FirstOrDefault(message => message.Key == key)
                ?? throw new ProjectError(expected ? "E-CONFLICT" : "E-REF-MISSING", $"Message '{key}' not found.");
        }

        internal JsonObject Document(string path)
        {
            if (!_documents.TryGetValue(path, out var doc))
            {
                doc = ProjectFiles.Parse(Snapshot.Files[path]);
                _documents.Add(path, doc);
            }
            return doc;
        }

        internal JsonObject Shard(string path, string ns, string? locale)
        {
            if (Snapshot.Files.ContainsKey(path))
            {
                var existing = Document(path);
                Schema.Require(existing[locale == null ? "messages" : "entries"] is JsonObject, "Invalid shard body.");
                if (existing["namespace"]?.GetValue<string>() != ns || existing["locale"]?.GetValue<string>() != locale)
                {
                    throw new ProjectError("E-CONFLICT", "Destination shard belongs to a different namespace or locale.", path);
                }
                return existing;
            }
            if (!_documents.TryGetValue(path, out var doc))
            {
                doc = new JsonObject { ["schemaVersion"] = 1, ["namespace"] = ns };
                if (locale != null)
                {
                    doc["locale"] = locale;
                }
                doc[locale == null ? "messages" : "entries"] = new JsonObject();
                _documents.Add(path, doc);
            }
            return doc;
        }

        internal void Write(string path, JsonObject? document)
        {
            var full = ProjectFiles.Resolve(Snapshot.Root, path);
            if (!path.StartsWith(".loc/", StringComparison.Ordinal) && !Snapshot.Files.ContainsKey(path)
                && (File.Exists(full) || Directory.Exists(full)))
            {
                throw new ProjectError("E-CONFLICT", "The destination aliases an existing path.", path);
            }
            var bytes = document == null ? null : ProjectFiles.Encode(document);
            var last = _writes.FindLastIndex(item => item.Path == path);
            var before = last < 0 ? Snapshot.Files.GetValueOrDefault(path) : _writes[last].Bytes;
            if (before == null && bytes == null || before != null && bytes != null && before.AsSpan().SequenceEqual(bytes))
            {
                return;
            }
            _writes.Add((path, bytes));
        }

        internal void Record(Definition definition, Translation? previous, string kind, string by, string? text,
            string? reason = null, string? severity = null)
        {
            Schema.Require(severity is null or "info" or "warning" or "error", "Unknown human issue severity.");
            if (previous == null || previous.Invalid != null || previous.SealValid == false)
            {
                return;
            }
            JsonObject? accepted = null;
            if (!previous.IsAi)
            {
                // Acceptance changes the slot's origin to human. Retain the decision's attribution in history only.
                if (previous.Slot != "current" || kind is not ("corrected" or "approved"))
                {
                    return;
                }
                accepted = ReviewEvent.Read(Snapshot.Root, previous.Locale).LastOrDefault(row =>
                    row["kind"]?.ToString() == "accepted" && row["id"]?.ToString() == definition.Id
                    && row["rev"]?.ToString() == previous.Revision && row["text"]?.ToString() == previous.Text
                    && row["by"]?.ToString() == previous.Origin);
                if (accepted == null)
                {
                    return;
                }
            }
            _events.Add(new ReviewEvent(definition, previous, kind, by, text, reason, severity, accepted));
        }

        internal StoreResult Finish(bool dryRun, Action<ProjectReader>? validate = null, bool allowEmpty = false)
        {
            var paths = _writes.Select(write => write.Path).Distinct(StringComparer.Ordinal).ToArray();
            if (!OperatingSystem.IsLinux() && paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Length)
            {
                throw new ProjectError("E-CONFLICT", "Two output paths differ only in case.");
            }
            if (paths.Length != 0 || validate != null)
            {
                var final = new ProjectSnapshot(Snapshot, _writes);
                var reader = new ProjectReader();
                var error = reader.Read(final, allowEmpty: allowEmpty);
                if (error != null)
                {
                    throw new ProjectError(error);
                }
                validate?.Invoke(reader);
            }
            var history = _events.GroupBy(item => item.FileName).ToArray();
            if (!dryRun && paths.Length != 0)
            {
                using var held = ProjectFiles.Lock(Snapshot.Root);
                Snapshot.Verify();
                foreach (var group in history)
                {
                    ReviewEvent.Save(Snapshot.Root, group.Key, group);
                }
                foreach (var (path, bytes) in _writes)
                {
                    if (bytes == null)
                    {
                        File.Delete(ProjectFiles.Resolve(Snapshot.Root, path));
                    }
                    else
                    {
                        ProjectFiles.Replace(Snapshot.Root, path, bytes);
                    }
                }
            }
            var files = paths.Length == 0 || history.Length == 0 ? paths : paths.Concat(history.Select(group => group.Key)).ToArray();
            return new StoreResult(dryRun, files, Changes.AsReadOnly());
        }

        internal static string EntryName(JsonObject entries, string id)
        {
            return entries.FirstOrDefault(pair => string.Equals(pair.Key, id, StringComparison.OrdinalIgnoreCase)).Key ?? id;
        }

        internal JsonObject? Entry(Definition message, string locale, bool create, out string path)
        {
            var ns = message.Key[..message.Key.LastIndexOf('.')];
            var existing = Reader.Translations.GetValueOrDefault((message.Id, locale));
            path = existing?.File ?? $"translations/{locale}/{ns}.json";
            if (existing == null && !create)
            {
                return null;
            }
            var shard = existing == null ? Shard(path, ns, locale) : Document(path);
            var entries = shard["entries"]!.AsObject();
            var id = existing == null || entries.ContainsKey(message.Id) ? message.Id : EntryName(entries, message.Id);
            if (entries[id] == null)
            {
                if (!create)
                {
                    return null;
                }
                entries[id] = new JsonObject { ["key"] = message.Key };
            }
            return entries[id]!.AsObject();
        }
    }
}
