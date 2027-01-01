using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Locc.Cli
{
    internal static class CommandHelp
    {
        /// <summary>Returns the requested help, or null when the arguments run a command.</summary>
        internal static string? Read(string[] args)
        {
            var path = args.TakeWhile(arg => !arg.StartsWith('-')).ToArray();
            var asked = args.TakeWhile(arg => arg != "--").Contains("--help") || args.ElementAtOrDefault(path.Length) == "-h";
            if (args.Length == 0 || asked && path.Length == 0)
            {
                return List(CommandSpec.Groups);
            }
            if (path.Length == 1 && CommandSpec.IsGroup(path[0]) && (asked || args.Length == 1))
            {
                return List(CommandSpec.Groups.Where(group => group.Name == path[0]));
            }
            return asked ? Describe(CommandSpec.Find(path)) : null;
        }

        private static string List(IEnumerable<(string Name, string Title)> groups)
        {
            var width = CommandSpec.All.Max(command => command.Name.Length) + 2;
            var text = new StringBuilder("locc ").Append(Program.ProductVersion).Append(", offline game localization\n");
            foreach (var (name, title) in groups)
            {
                text.Append('\n').Append(title).Append(":\n");
                foreach (var command in CommandSpec.All.Where(command => command.Group == name))
                {
                    text.Append("  ").Append(command.Name.PadRight(width)).Append(command.Summary).Append('\n');
                }
            }
            return text.Append("\nRun \"locc COMMAND --help\" for the options of a command.\n").ToString();
        }

        private static string Describe(CommandSpec command)
        {
            var text = new StringBuilder(command.Summary).Append("\n\nUsage: ");
            text.Append($"locc {command.Name} {command.Usage}".TrimEnd()).Append(" [options]\n\nOptions:\n");
            foreach (var name in command.Allowed)
            {
                var (value, description) = CommandSpec.Options[name];
                text.Append("  ").Append($"{name} {value}".PadRight(27)).Append(description).Append('\n');
            }
            return text.ToString();
        }
    }
}
