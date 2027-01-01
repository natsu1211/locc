using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Locc.Cli
{
    internal sealed class CommandLine
    {
        private readonly Dictionary<string, string> _options = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<string> _keys = new List<string>();

        private readonly CommandSpec _spec;

        internal CommandLine(string[] args)
        {
            _spec = CommandSpec.Find(args);
            for (var i = _spec.Group == "" ? 1 : 2; i < args.Length; i++)
            {
                if (args[i] == "--")
                {
                    _keys.AddRange(args[(i + 1)..]);
                    break;
                }
                if (!args[i].StartsWith("--", StringComparison.Ordinal))
                {
                    _keys.Add(args[i]);
                    continue;
                }
                var split = args[i].IndexOf('=');
                var name = split < 0 ? args[i] : args[i][..split];
                if (!_spec.Allowed.Contains(name, StringComparer.Ordinal))
                {
                    throw new UsageException($"Unknown option {name}. Run locc {Name} --help.");
                }
                var flag = CommandSpec.Options[name].Value == null;
                if (split >= 0 ? flag : !flag && (++i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal)))
                {
                    throw new UsageException(flag ? $"{name} does not take a value." : $"Missing value for {name}.");
                }
                if (!_options.TryAdd(name, flag ? "" : split < 0 ? args[i] : args[i][(split + 1)..]))
                {
                    throw new UsageException($"Duplicate {name}.");
                }
            }
            _spec.CheckKeys(_keys.Count);
        }

        internal string Name => _spec.Name;

        internal string Action => _spec.Action;

        internal bool DryRun => Has("--dry-run");

        internal string Project
        {
            get
            {
                var root = Environment.CurrentDirectory;
                var project = Get("--project") != null ? Required("--project") : GameDirectory.ConfiguredProject(root)
                    ?? throw new UsageException("Specify --project DIR or run from a configured game root.");
                if (GameDirectory.IsUnity(root))
                {
                    GameDirectory.ValidateUnityProject(root, project);
                }
                return project;
            }
        }

        internal int KeyCount => _keys.Count;

        internal string Key => _keys[0];

        internal string Destination => _keys[1];

        internal bool Has(string name) => _options.ContainsKey(name);

        internal string? Get(string name) => _options.GetValueOrDefault(name);

        internal string Required(string name)
        {
            if (!_options.TryGetValue(name, out var value) || name != "--text" && string.IsNullOrWhiteSpace(value))
            {
                throw new UsageException($"Missing {name}. Run locc {Name} --help.");
            }
            return value;
        }

        /// <summary>Refuses options that do not apply to the selected form of the command.</summary>
        internal void Only(string form, params string[] allowed)
        {
            var extra = _options.Keys.FirstOrDefault(name => name is not ("--project" or "--dry-run") && !allowed.Contains(name, StringComparer.Ordinal));
            if (extra != null)
            {
                throw new UsageException($"{extra} cannot be used with {form}.");
            }
        }

        internal JsonObject Input(string option)
        {
            var path = Required(option);
            using var input = path == "-" ? Console.OpenStandardInput() : File.OpenRead(path);
            var options = new JsonDocumentOptions { AllowDuplicateProperties = false };
            return JsonNode.Parse(input, documentOptions: options) as JsonObject
                ?? throw new UsageException($"Expected a JSON object for {option}.");
        }

        internal JsonObject? Arguments()
        {
            if (Get("--args") is not string args)
            {
                return null;
            }
            using var document = JsonDocument.Parse(args, new JsonDocumentOptions { MaxDepth = 16, AllowDuplicateProperties = false });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new UsageException("Expected a JSON object for --args.");
            }
            return JsonNode.Parse(args)!.AsObject();
        }

        internal int? Number(string name)
        {
            if (Get(name) is not string value)
            {
                return null;
            }
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                throw new UsageException($"Expected a non-negative integer for {name}.");
            }
            return number;
        }
    }
}
