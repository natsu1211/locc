using System.Linq;
using System.Text.Json.Nodes;
using Locc.Tooling;

namespace Locc.Cli
{
    internal static class SourceCommand
    {
        internal static StoreResult Add(ProjectCommands commands, CommandLine command)
        {
            if (command.Get("--input") == null)
            {
                return commands.Add(command.Key, command.Required("--text"), command.Arguments(),
                    command.Get("--desc"), command.Get("--tier"), command.DryRun);
            }

            command.Only("--input", "--input");
            var input = command.Input("--input");
            if (input["text"] == null || input.Any(field =>
                field.Key is not ("text" or "args" or "desc" or "tier") || field.Value == null))
            {
                throw new UsageException("Expected text and optional args, desc or tier for add.");
            }
            return commands.Add(command.Key, input["text"]!.GetValue<string>(), input["args"]?.AsObject(),
                input["desc"]?.GetValue<string>(), input["tier"]?.GetValue<string>(), command.DryRun);
        }

        internal static StoreResult Set(ProjectCommands commands, CommandLine command)
        {
            if (command.Get("--input") != null)
            {
                command.Only("--input", "--input");
                var input = command.Input("--input");
                if (input.Count != 2 || input["expected"] is not JsonObject snapshot || input["changes"] is not JsonObject patch)
                {
                    throw new UsageException("Expected the source snapshot and changes in 'expected' and 'changes'.");
                }
                return commands.Set(command.Key, snapshot, patch, command.DryRun);
            }

            var changes = new JsonObject();
            if (command.Get("--new-key") is string newKey)
            {
                changes["key"] = newKey;
            }
            if (command.Get("--text") is string text)
            {
                changes["text"] = text;
            }
            if (command.Get("--desc") is string description)
            {
                changes["desc"] = description;
            }
            if (command.Arguments() is JsonObject arguments)
            {
                changes["args"] = arguments;
            }
            if (command.Number("--semantic-version") is int version)
            {
                changes["semanticVersion"] = version;
            }
            if (changes.Count == 0)
            {
                throw new UsageException("Expected at least one source change.");
            }
            if (command.Get("--expected") == null)
            {
                return commands.Set(command.Key, commands.Store.GetSource(command.Key), changes, command.DryRun);
            }
            var response = command.Input("--expected");
            if (response["operation"]?["source"] is not JsonObject expected)
            {
                throw new UsageException("Expected the reply of locc message get.");
            }
            return commands.Set(command.Key, expected, changes, command.DryRun);
        }
    }
}
