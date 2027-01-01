using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Locc.Cli
{
    // Edit only the affected sections. project.godot can also contain serialized engine objects.
    internal sealed class GodotSettings
    {
        private const string Plugin = "\"res://addons/locc/plugin.cfg\"";
        private readonly List<string> _lines;

        private GodotSettings(string text)
        {
            _lines = text.ReplaceLineEndings("\n").Split('\n').ToList();
        }

        internal static string? Read(string file, string key)
        {
            var inSection = false;
            foreach (var raw in File.ReadLines(file))
            {
                var line = raw.Trim();
                if (line.StartsWith('['))
                {
                    inSection = line == "[locc]";
                }
                else if (inSection)
                {
                    var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
                    if (pair.Length == 2 && pair[0] == key)
                    {
                        return JsonSerializer.Deserialize<string>(pair[1]);
                    }
                }
            }
            return null;
        }

        internal static byte[] AddPlugin(byte[] bytes, string project, string hostUid)
        {
            var text = Encoding.UTF8.GetString(bytes);
            var settings = new GodotSettings(text);
            if (!settings._lines.Any(line => line.Trim() == "config_version=5"))
            {
                throw new SetupException("Expected a Godot 4 project.godot with config_version=5.");
            }
            settings.Set("autoload", "LocHost", "\"*res://addons/locc/Runtime/LocHost.cs\"", $"\"*{hostUid}\"");
            settings.Set("editor_plugins", "enabled", "PackedStringArray(" + Plugin + ")");
            settings.Set("locc", "project", PathValue(project));
            settings.Set("locc", "generated", "\"res://.godot/locc/dev\"");
            settings.Set("locc", "accessors", "\"res://Generated/L.g.cs\"");
            var newline = text.Contains("\r\n") ? "\r\n" : "\n";
            return Encoding.UTF8.GetBytes(string.Join(newline, settings._lines).TrimEnd('\r', '\n') + newline);
        }

        private static string PathValue(string path)
        {
            // Godot interprets JSON-style Unicode escapes in setting paths as Latin-1.
            var value = Path.IsPathRooted(path) ? path : "res://" + path;
            return "\"" + value.Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r") + "\"";
        }

        private void Set(string section, string key, string value, string? equivalent = null)
        {
            var header = "[" + section + "]";
            var start = _lines.FindIndex(line => line.Trim() == header);
            if (start < 0)
            {
                _lines.AddRange(new[] { header, "", key + "=" + value, "" });
                return;
            }
            var position = start + 1;
            while (position < _lines.Count && !_lines[position].TrimStart().StartsWith('['))
            {
                var parts = _lines[position].Split('=', 2, StringSplitOptions.TrimEntries);
                if (parts.Length == 2 && parts[0] == key)
                {
                    if (parts[1] == value || parts[1] == equivalent)
                    {
                        return;
                    }
                    if (section != "editor_plugins")
                    {
                        throw new SetupException($"Existing Godot setting differs at {section}/{key}.");
                    }
                    _lines[position] = key + "=" + EnablePlugin(parts[1]);
                    return;
                }
                position++;
            }
            _lines.Insert(position, key + "=" + value);
        }

        private static string EnablePlugin(string current)
        {
            const string Prefix = "PackedStringArray(";
            if (!current.StartsWith(Prefix, StringComparison.Ordinal) || !current.EndsWith(')'))
            {
                throw new SetupException("Expected a PackedStringArray for editor_plugins/enabled.");
            }
            var items = current[Prefix.Length..^1].Trim();
            if (items.Contains(Plugin, StringComparison.Ordinal))
            {
                return Prefix + items + ")";
            }
            return Prefix + (items.Length == 0 ? "" : items + ", ") + Plugin + ")";
        }
    }
}
