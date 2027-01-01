using System;
using System.Collections.Generic;
using System.Linq;

namespace Locc.Cli
{
    /// <summary>Describes one command for parsing, validation and help.</summary>
    internal sealed class CommandSpec
    {
        private const string AiLimits = " --keys --batch-size --parallelism --max-calls --output-budget --cache";

        /// <summary>Every option with its value placeholder. Options without one are flags.</summary>
        internal static readonly IReadOnlyDictionary<string, (string? Value, string Description)> Options =
            new Dictionary<string, (string?, string)>(StringComparer.Ordinal)
            {
                ["--project"] = ("DIR", "Localization data. Defaults to the data of the game in the current directory."),
                ["--dry-run"] = (null, "Show what would happen without doing it."),
                ["--approve"] = (null, "Also approve the translation when separate review is on."),
                ["--args"] = ("JSON", "Parameters of the message, by name."),
                ["--batch-size"] = ("N", "Messages per request, up to 64. Defaults to 8."),
                ["--by"] = ("NAME", "Person who made the change or decision."),
                ["--cache"] = ("on|off", "Reuse validated responses. Defaults to on."),
                ["--comment"] = ("TEXT", "Note shared by translators and reviewers. An empty value removes it."),
                ["--desc"] = ("TEXT", "What the message is for."),
                ["--exclude"] = ("LANG,LANG", "Languages to leave out."),
                ["--expected"] = ("FILE", "Saved reply of message get, or - for standard input. Refuses to overwrite later changes."),
                ["--file"] = ("PATH", "One project file to export as JSON."),
                ["--format"] = ("json|xlsx", "File format."),
                ["--from-rev"] = ("HEX", "Earlier source revision to keep translations from."),
                ["--host"] = ("GAME", "Game root. Defaults to the current directory."),
                ["--input"] = ("FILE", "File to read. message add and message set accept - for standard input."),
                ["--issue"] = ("N", "Position of the problem, starting at 0."),
                ["--keys"] = ("KEY,KEY", "Only these messages."),
                ["--lifetime"] = ("stdin", "Stop when standard input closes."),
                ["--locale"] = ("LANG", "Language of the translation."),
                ["--max-calls"] = ("N", "Most model calls in this run. Defaults to 32."),
                ["--namespace"] = ("NAME", "Only messages in this namespace."),
                ["--new-key"] = ("KEY", "New name. The message keeps its identity."),
                ["--only"] = ("SCOPE", "ai translate: missing, stale, issues or all. ai review: draft, issues, context or all."),
                ["--out"] = ("PATH", "File or directory to write."),
                ["--output-budget"] = ("N", "Most generated tokens in this run. Defaults to 65536."),
                ["--parallelism"] = ("N", "Requests at the same time, up to 16. Defaults to 1."),
                ["--port"] = ("N", "Local port. Defaults to a free one."),
                ["--profile"] = ("dev|release", "Rules to apply. release accepts only finished translations."),
                ["--provider"] = ("ID", "AI service. See the README for the setup of each one."),
                ["--reason"] = ("TEXT", "Why the change was made."),
                ["--references"] = ("FILE", "Messages used by the game's assets."),
                ["--semantic-version"] = ("N", "Raise this when the meaning changes. Existing translations become outdated."),
                ["--severity"] = ("LEVEL", "info, warning or error."),
                ["--slot"] = ("SLOT", "current or candidate. Defaults to current."),
                ["--source"] = ("LANG", "Source language of a new project."),
                ["--staged-accessors"] = ("FILE", "Accessors that the game was compiled with. Fails if they are outdated."),
                ["--stage"] = ("draft|review", "Stop after drafting, or review the drafts too."),
                ["--targets"] = ("LANG,LANG", "Target languages of a new project."),
                ["--text"] = ("TEXT", "Message text in MessageFormat 2."),
                ["--tier"] = ("TIER", "Publication tier of the message."),
                ["--use-candidate"] = (null, "Take the text from the candidate.")
            };

        internal static readonly (string Name, string Title)[] Groups =
        {
            ("", "Commands"), ("project", "Project settings"), ("message", "Source messages"),
            ("translation", "Translations"), ("ai", "AI jobs")
        };

        internal static readonly IReadOnlyList<CommandSpec> All = new CommandSpec[]
        {
            new("setup", "[unity|godot]", "Add locc to a game, or update it after changing the tool version.",
                "--source --targets --host", optionalKeys: 1),
            new("studio", "", "Start the translation workbench and print its address.", "--port --lifetime", writable: false),
            new("status", "", "Summarize progress and problems for every language.", "--profile --references", writable: false),
            new("check", "", "Check that the project can be released. Use --profile dev to accept drafts.",
                "--profile --references", writable: false),
            new("build", "--profile dev|release --out DIR", "Compile the catalogs and the C# accessors.",
                "--profile --out --references --staged-accessors"),
            new("import", "--format json|xlsx --input FILE", "Import messages or translations.", "--format --input --by --locale"),
            new("export", "--format json|xlsx --out FILE", "Export a workbook, one project file or the whole project.",
                "--format --out --file --locale --namespace"),
            new("project init", "--source LANG --targets LANG,LANG", "Create an empty localization project.",
                "--source --targets"),
            new("project review", "[on|off]", "Show or set whether finished translations need a separate review.", "", optionalKeys: 1),
            new("project format", "", "Rewrite the project files in their normal form.", ""),
            new("message get", "KEY|UUID", "Show the definition of a message.", "", keys: 1, writable: false),
            new("message add", "KEY --text TEXT", "Add a message.", "--text --args --desc --tier --input", keys: 1),
            new("message set", "KEY", "Change the text, name, parameters or description of a message.",
                "--text --args --desc --new-key --semantic-version --expected --input", keys: 1),
            new("message move", "OLD_KEY NEW_KEY", "Rename a message, also across namespaces.", "", keys: 2),
            new("message sync", "--input FILE", "Replace a generated namespace with the rows of an exported table.", "--input"),
            new("translation edit", "KEY --locale LANG --by NAME", "Save a draft, a candidate or a comment.",
                "--locale --by --text --comment --slot --use-candidate --reason --severity", keys: 1),
            new("translation complete", "KEY --locale LANG --by NAME",
                "Finish a translation. This also approves it unless separate review is on.",
                "--locale --by --text --comment --use-candidate --approve --reason --severity", keys: 1),
            new("translation approve", "KEY --locale LANG --by NAME", "Approve the current translation.",
                "--locale --by --comment", keys: 1),
            new("translation reopen", "KEY --locale LANG --by NAME", "Turn a finished translation back into a draft.",
                "--locale --by --comment", keys: 1),
            new("translation clear", "KEY --locale LANG", "Remove a translation and its candidate. The comment stays.",
                "--locale", keys: 1),
            new("translation accept", "KEY --locale LANG", "Replace the translation with its candidate, as a draft.",
                "--locale --by", keys: 1),
            new("translation reject", "KEY --locale LANG", "Discard the candidate.", "--locale --by --reason --severity", keys: 1),
            new("translation resolve", "KEY --locale LANG --issue N --by NAME", "Mark a reported problem as handled.",
                "--locale --issue --by --slot", keys: 1),
            new("translation confirm-context", "KEY --locale LANG --by NAME", "Confirm that a translation still fits its changed context.",
                "--locale --by --slot", keys: 1),
            new("translation keep", "KEY --reason TEXT --by NAME", "Keep translations after a source edit that did not change the meaning.",
                "--reason --by --locale --exclude --from-rev", keys: 1),
            new("ai translate", "--locale LANG --provider ID", "Draft missing and outdated translations.",
                "--locale --provider --only --stage" + AiLimits),
            new("ai review", "--locale LANG --provider ID", "Look for problems in existing translations. Needs separate review.",
                "--locale --provider --only --slot" + AiLimits),
            new("ai check-source", "--provider ID", "Look for ambiguous or hard to translate source text.", "--provider" + AiLimits),
            new("ai eval", "--locale LANG --provider ID", "Compare a model with the reference translations in eval/.",
                "--locale --provider" + AiLimits),
            new("ai clean", "", "Delete cached responses and run reports.", "")
        };

        // The editors use this to locate the tool. It is not part of the help.
        private static readonly CommandSpec s_toolInfo = new("tool-info", "", "", "", writable: false);

        private readonly int _keys;
        private readonly int _optionalKeys;

        private CommandSpec(string name, string usage, string summary, string options, int keys = 0, int optionalKeys = 0, bool writable = true)
        {
            Name = name;
            Usage = usage;
            Summary = summary;
            Allowed = options.Split(' ', StringSplitOptions.RemoveEmptyEntries).Append("--project").ToArray();
            if (writable)
            {
                Allowed = Allowed.Append("--dry-run").ToArray();
            }
            _keys = keys;
            _optionalKeys = optionalKeys;
        }

        internal string Name { get; }

        internal string Usage { get; }

        internal string Summary { get; }

        internal string[] Allowed { get; }

        internal string Group => Name.Contains(' ') ? Name[..Name.IndexOf(' ')] : "";

        internal string Action => Name[(Name.IndexOf(' ') + 1)..];

        internal static bool IsGroup(string name) => name != "" && Groups.Any(group => group.Name == name);

        internal static CommandSpec Find(string[] args)
        {
            var name = args[0];
            if (IsGroup(name))
            {
                if (args.Length == 1 || args[1].StartsWith('-'))
                {
                    throw new UsageException($"Choose a command. Run locc {name} --help to list them.");
                }
                name += " " + args[1];
            }
            return name == s_toolInfo.Name ? s_toolInfo : All.FirstOrDefault(command => command.Name == name)
                ?? throw new UsageException($"Unknown command {name}.{Suggest(name)} Run locc --help to list the commands.");
        }

        internal void CheckKeys(int count)
        {
            if (count < _keys || count > _keys + _optionalKeys)
            {
                throw new UsageException($"Expected: locc {Name} {Usage}".TrimEnd() + $". Run locc {Name} --help.");
            }
        }

        private static string Suggest(string name)
        {
            var typed = name[(name.IndexOf(' ') + 1)..];
            var group = name[..^typed.Length].TrimEnd();
            var scored = All.Select(command => (command.Name, Distance: Distance(typed, command.Action), Other: command.Group != group))
                .Where(item => item.Distance <= Math.Max(1, typed.Length / 3)).ToArray();
            // A close name in the requested group beats an equally close name elsewhere.
            var best = scored.OrderBy(item => item.Distance).ThenBy(item => item.Other && group != "").FirstOrDefault();
            var matches = scored.Where(item => item.Distance == best.Distance && (group == "" || item.Other == best.Other))
                .Select(item => item.Name).ToArray();
            return matches.Length == 0 ? "" : $" Did you mean {string.Join(" or ", matches)}?";
        }

        // Edit distance that counts two swapped neighbors as one mistake.
        private static int Distance(string left, string right)
        {
            var cost = new int[left.Length + 1, right.Length + 1];
            for (var i = 0; i <= left.Length; i++)
            {
                for (var j = 0; j <= right.Length; j++)
                {
                    if (i == 0 || j == 0)
                    {
                        cost[i, j] = i + j;
                        continue;
                    }
                    var change = left[i - 1] == right[j - 1] ? 0 : 1;
                    cost[i, j] = Math.Min(cost[i - 1, j - 1] + change, Math.Min(cost[i - 1, j], cost[i, j - 1]) + 1);
                    if (i > 1 && j > 1 && left[i - 1] == right[j - 2] && left[i - 2] == right[j - 1])
                    {
                        cost[i, j] = Math.Min(cost[i, j], cost[i - 2, j - 2] + 1);
                    }
                }
            }
            return cost[left.Length, right.Length];
        }
    }
}
