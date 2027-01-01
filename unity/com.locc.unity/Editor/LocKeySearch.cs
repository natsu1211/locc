using System;
using System.Collections.Generic;

namespace Locc.Uni
{
    // Editor-only search, also shipped in the Godot addon via tools/editor-shared.py.
    internal sealed class LocKeySearch
    {
        internal const string Recent = "@recent";
        private const int HistorySize = 8;
        private static readonly List<string> s_recent = new List<string>(HistorySize);

        private readonly LocIndex.Message[] _messages;
        private readonly List<LocIndex.Message> _recent = new List<LocIndex.Message>();
        private readonly List<string> _groups = new List<string>();
        private readonly Dictionary<string, int> _counts = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly List<LocIndex.Message> _results = new List<LocIndex.Message>();
        private readonly List<LocIndex.Message> _exact = new List<LocIndex.Message>();
        private readonly List<LocIndex.Message> _prefix = new List<LocIndex.Message>();
        private readonly List<LocIndex.Message> _keys = new List<LocIndex.Message>();
        private readonly List<LocIndex.Message> _content = new List<LocIndex.Message>();

        internal LocKeySearch(LocIndex.Message[] messages)
        {
            _messages = messages;
            Results = messages;
            var previous = "";
            foreach (var message in messages)
            {
                var key = message.Key;
                var dot = key.IndexOf('.');
                if (dot < 0)
                {
                    continue;
                }
                // Index rows are usually adjacent within a group. Share the prefix between rows.
                if (previous.Length != dot || string.CompareOrdinal(key, 0, previous, 0, dot) != 0)
                {
                    previous = key.Substring(0, dot);
                }
                if (!_counts.TryGetValue(previous, out var count))
                {
                    _groups.Add(previous);
                }
                _counts[previous] = count + 1;
            }
            _groups.Sort(StringComparer.Ordinal);
            LoadRecent();
        }

        internal IReadOnlyList<string> Groups => _groups;

        internal IReadOnlyList<LocIndex.Message> Results { get; private set; }

        internal int GroupCount(string scope)
        {
            return scope switch
            {
                "" => _messages.Length,
                Recent => _recent.Count,
                _ => _counts[scope]
            };
        }

        internal void Remember(string id)
        {
            s_recent.RemoveAll(value => value.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (s_recent.Count == HistorySize)
            {
                s_recent.RemoveAt(HistorySize - 1);
            }
            s_recent.Insert(0, id);
            LoadRecent();
        }

        private void LoadRecent()
        {
            _recent.Clear();
            foreach (var id in s_recent)
            {
                var item = Array.Find(_messages, row => row.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (item != null)
                {
                    _recent.Add(item);
                }
            }
        }

        internal int IndexOf(string id)
        {
            for (var i = 0; i < Results.Count; i++)
            {
                if (Results[i].Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            return -1;
        }

        internal void Filter(string query, string scope)
        {
            query = query.Trim();
            IReadOnlyList<LocIndex.Message> rows = scope == Recent ? _recent : _messages;
            var group = scope.Length == 0 || scope == Recent ? "" : scope + ".";
            if (query.Length == 0 && group.Length == 0)
            {
                Results = rows;
                return;
            }

            // Stable buckets avoid sorting every keystroke. Only store references, never a control per match.
            _results.Clear();
            _exact.Clear();
            _prefix.Clear();
            _keys.Clear();
            _content.Clear();
            var words = query.Split(Array.Empty<char>(), StringSplitOptions.RemoveEmptyEntries);
            var byId = Guid.TryParseExact(query, "D", out _);
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (group.Length != 0 && !row.Key.StartsWith(group, StringComparison.Ordinal))
                {
                    continue;
                }
                if (query.Length == 0 || row.Key.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                    byId && row.Id.Equals(query, StringComparison.OrdinalIgnoreCase))
                {
                    _results.Add(row);
                }
                else if (row.Text.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                         row.Desc.Equals(query, StringComparison.OrdinalIgnoreCase))
                {
                    _exact.Add(row);
                }
                else if (row.Key.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                {
                    _prefix.Add(row);
                }
                else
                {
                    MatchWords(row, words);
                }
            }
            _results.AddRange(_exact);
            _results.AddRange(_prefix);
            _results.AddRange(_keys);
            _results.AddRange(_content);
            Results = _results;
        }

        private void MatchWords(LocIndex.Message row, string[] words)
        {
            var keyOnly = true;
            foreach (var word in words)
            {
                if (row.Key.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue;
                }
                if (row.Text.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0 &&
                    row.Desc.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    return;
                }
                keyOnly = false;
            }
            (keyOnly ? _keys : _content).Add(row);
        }
    }
}
