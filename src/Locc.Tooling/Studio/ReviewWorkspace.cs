using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    /// <summary>One authoring snapshot for a local reviewer. Only the requested window is serialized.</summary>
    public sealed partial class ReviewWorkspace
    {
        private readonly AuthoringProject _project;
        private readonly string _inputVersion;
        private readonly Definition[] _messages;
        private readonly Dictionary<(string Id, string Locale), MessageStatus> _status;
        private readonly ILookup<string?, Diagnostic> _diagnostics;
        private readonly Dictionary<string, int> _groups;
        private readonly Dictionary<string, (Definition[] Group, int Index)> _positions = new(StringComparer.Ordinal);

        /// <summary>Reads an offline snapshot and evaluates the current contracts without building artifacts.</summary>
        public ReviewWorkspace(string directory)
        {
            _project = new AuthoringProject(directory, allowEmpty: true);
            _messages = Reader.Messages.Values.OrderBy(item => item.Key, StringComparer.Ordinal).ToArray();
            _groups = new Dictionary<string, int>(StringComparer.Ordinal);
            var statuses = new List<MessageStatus>();
            var diagnostics = new List<Diagnostic>();
            foreach (var message in _messages)
            {
                var group = Group(message);
                _groups[group] = _groups.GetValueOrDefault(group) + 1;
                ProjectCompiler.CompileMessage(Reader, message, null, diagnostics, Reader.Config.Dev, statuses);
            }
            foreach (var group in _messages.GroupBy(Group))
            {
                IndexNeighbors(group.ToArray());
            }
            foreach (var sequence in Reader.Sequences)
            {
                IndexNeighbors(sequence);
            }
            _status = statuses.ToDictionary(row => (row.Id, row.Locale));
            _diagnostics = diagnostics.ToLookup(diagnostic => diagnostic.Id);
            _project.Snapshot.Verify();
            // Several watcher events may describe the same atomic replacement.
            _inputVersion = _project.Snapshot.PreviewVersion(true, null)!;
        }

        private ProjectReader Reader => _project.Reader;

        /// <summary>Relative names of all saved JSON files in this authoring snapshot.</summary>
        public IEnumerable<string> JsonFiles => _project.Snapshot.Files.Keys;

        /// <summary>Checks a local service against the role defaults without disclosing model names to the browser.</summary>
        public bool HasAiModels(LocalAiProvider provider, string operation, bool? draftOnly)
        {
            try
            {
                provider.Models(Reader.Config, operation, draftOnly);
                return true;
            }
            catch (ProjectError error) when (error.Code == "E-AI-CONFIG")
            {
                return false;
            }
        }

        private static string Group(Definition message) => message.Key[..message.Key.LastIndexOf('.')];

        private static JsonObject Json(object value) => JsonSerializer.SerializeToNode(value, JsonSerializerOptions.Web)!.AsObject();

        private Definition Message(string id)
        {
            return Reader.Messages.GetValueOrDefault(Schema.Id(id)) ?? throw new ProjectError("E-REF-MISSING", "Unknown message.");
        }

        /// <summary>Captures a review, optionally continuing from an exact write without silently accepting later edits.</summary>
        public EditToken Capture(string id, string locale, StoreResult? saved = null)
        {
            var message = Message(id);
            saved?.Written?.Verify(_project, message);
            return new EditToken(_project, message, locale);
        }

        /// <summary>Returns a filtered window, optionally centered on a matching message.</summary>
        public JsonObject Page(string locale = "", string query = "", string status = "all", string group = "",
            int offset = 0, int limit = 100, string field = "all", string? focus = null)
        {
            var config = Reader.Config;
            if (locale == "")
            {
                locale = config.Locales.FirstOrDefault(language => language != config.SourceLocale) ?? config.SourceLocale;
            }
            config.Locale(locale);
            Schema.Require(offset >= 0 && limit is >= 1 and <= 250, "Invalid message window.");
            Schema.Require(field is "all" or "key" or "source" or "translation" or "description", "Unknown search field.");
            var selected = focus == null ? null : Message(focus);
            Schema.Require(selected == null || group.Length == 0 || Group(selected) == group,
                "The focused message is outside the selected namespace.");
            var counts = new Dictionary<string, int>();
            var window = new List<Definition>(limit);
            var total = 0;
            var all = 0;
            foreach (var message in _messages)
            {
                if (group.Length != 0 && Group(message) != group)
                {
                    continue;
                }
                var entry = Reader.Translations.GetValueOrDefault((message.Id, locale));
                if (!Matches(message, entry, query, field))
                {
                    continue;
                }
                all++;
                var cell = _status.GetValueOrDefault((message.Id, locale));
                var state = State(message, locale, cell);
                var flags = FlagsFor(cell);
                counts[state] = counts.GetValueOrDefault(state) + 1;
                var matched = status == "all" || status == state;
                foreach (var flag in flags)
                {
                    counts[flag] = counts.GetValueOrDefault(flag) + 1;
                    matched |= status == flag;
                }
                if (!matched)
                {
                    continue;
                }
                total++;
                if (selected != null || total > offset && window.Count < limit)
                {
                    window.Add(message);
                }
            }
            if (selected != null)
            {
                // Changing status moves the selection to a different index in the new filter.
                offset = Math.Clamp(window.IndexOf(selected) - limit / 3, 0, Math.Max(0, total - limit));
            }
            var rows = window.Skip(selected == null ? 0 : offset).Take(limit).Select(message =>
            {
                var cell = _status.GetValueOrDefault((message.Id, locale));
                return new
                {
                    message.Id,
                    message.Key,
                    source = message.Text,
                    sourceLocale = message.Locale,
                    message.Tier,
                    state = State(message, locale, cell),
                    hasComment = Reader.Translations.GetValueOrDefault((message.Id, locale))?.Comment.Length > 0,
                    hasAiSuggestion = cell?.Candidate is { AiOrigin: true, SealValid: true },
                    flags = FlagsFor(cell),
                    values = config.Locales.ToDictionary(language => language, language => Value(message, language))
                };
            });
            counts["all"] = all;
            return Json(new
            {
                project = new DirectoryInfo(_project.Snapshot.Root).Name,
                inputVersion = _inputVersion,
                config.SourceLocale,
                config.ReviewEnabled,
                config.Locales,
                locale,
                offset,
                total,
                counts,
                groups = _groups,
                rows
            });
        }

        private string? Value(Definition message, string locale)
        {
            return locale == message.Locale ? message.Text : Reader.Translations.GetValueOrDefault((message.Id, locale))?.Current?.Text;
        }

        private static bool Matches(Definition message, TranslationEntry? entry, string query, string field)
        {
            const StringComparison Match = StringComparison.OrdinalIgnoreCase;
            return query.Length == 0
                || (field is "all" or "key") && (message.Key.Contains(query, Match) || message.Id.Contains(query, Match))
                || (field is "all" or "source") && message.Text.Contains(query, Match)
                || (field is "all" or "description") && message.Description.Contains(query, Match)
                || (field is "all" or "translation") && entry?.Current?.Text.Contains(query, Match) == true;
        }

        private string State(Definition message, string locale, MessageStatus? cell)
        {
            if (locale == message.Locale)
            {
                return "source";
            }
            return cell?.Current switch
            {
                { IsStale: true } or { Valid: false } or { Blocked: true } => "pending",
                { EffectiveState: "approved" } => Reader.Config.ReviewEnabled ? "approved" : "translated",
                { EffectiveState: "checked" } or { Submitted: true } when Reader.Config.ReviewEnabled => "translated",
                _ => "pending"
            };
        }

        private static List<string> FlagsFor(MessageStatus? cell)
        {
            var flags = new List<string>();
            if (cell?.Current?.NeedsReview == true)
            {
                flags.Add("context");
            }
            if (cell?.Current?.IsStale == true)
            {
                flags.Add("stale");
            }
            if (cell == null || cell.Current?.Valid == false || cell.Candidate?.Valid == false
                || cell.Current?.IssueCount > 0 || cell.Candidate?.IssueCount > 0)
            {
                flags.Add("issues");
            }
            return flags;
        }

        /// <summary>Returns both slots and the guidance for one review without exposing the local filesystem.</summary>
        public JsonObject Detail(string id, string locale)
        {
            Reader.Config.Locale(locale);
            var message = Message(id);
            var cell = _status.GetValueOrDefault((message.Id, locale));
            var entry = _project.Entry(message, locale, false, out _);
            var terms = Reader.Terms.Where(term => term.Applies(message.Key, locale)
                && message.Text.Contains(term.Source, StringComparison.Ordinal)).Select(term => term.Context());
            return Json(new
            {
                message.Id,
                message.Key,
                source = message.Text,
                inputVersion = _inputVersion,
                sourceLocale = message.Locale,
                Reader.Config.ReviewEnabled,
                locale,
                message.Tier,
                message.Screen,
                desc = message.Description,
                args = message.Arguments,
                markup = _project.Document("loc.json")["markup"],
                state = State(message, locale, cell),
                flags = FlagsFor(cell),
                comment = Reader.Translations.GetValueOrDefault((message.Id, locale))?.Comment ?? "",
                current = entry?["current"],
                candidate = entry?["candidate"],
                status = cell,
                terms,
                neighbors = Neighbors(message),
                confidential = Reader.Config.Confidential(message.Key),
                diagnostics = _diagnostics[message.Id].Where(d => d.Locale == locale || d.Locale == message.Locale)
            });
        }

        private void IndexNeighbors(Definition[] group)
        {
            for (var i = 0; i < group.Length; i++)
            {
                _positions[group[i].Id] = (group, i);
            }
        }

        private IEnumerable<object> Neighbors(Definition message)
        {
            var (group, index) = _positions[message.Id];
            foreach (var i in new[] { index - 1, index + 1 })
            {
                if (i >= 0 && i < group.Length)
                {
                    var item = group[i];
                    yield return new { item.Id, item.Key, source = item.Text };
                }
            }
        }
    }
}
