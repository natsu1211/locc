using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Locc.Tooling;

namespace Locc.Cli
{
    internal sealed class GameData
    {
        private readonly ProjectStore _store;
        private readonly bool _create;
        private readonly string? _source;
        private readonly string[] _locales = Array.Empty<string>();

        internal GameData(CommandLine command, string root, string engine)
        {
            var configured = GameDirectory.ConfiguredProject(root, engine);
            DirectoryPath = command.Get("--project") == null
                ? configured ?? Path.Combine(root, "LocalizationData")
                : ProjectPaths.Resolve(command.Required("--project"));
            if (configured != null && DirectoryPath != configured)
            {
                throw new SetupException("The selected data directory differs from the existing game settings.");
            }
            if (engine == "unity")
            {
                GameDirectory.ValidateUnityProject(root, DirectoryPath);
            }
            if (ProjectPaths.Contains(Path.Combine(root, Adapter.Folder(engine)), DirectoryPath))
            {
                throw new SetupException($"Choose a data directory outside {Adapter.Folder(engine)}. Setup replaces the contents of that folder.");
            }
            if (ProjectPaths.Contains(DirectoryPath, root))
            {
                throw new SetupException("Choose a data directory separate from the game root and its parent directories.");
            }
            _store = new ProjectStore(DirectoryPath);
            var config = Path.Combine(DirectoryPath, "loc.json");
            _create = !File.Exists(config);
            if (_create && configured != null)
            {
                throw new SetupException("The configured data project is missing. Restore it from version control.");
            }
            _source = command.Get("--source");
            var targets = command.Get("--targets");
            if (_create && _source == null && targets == null && !Console.IsInputRedirected)
            {
                Console.Error.Write("Source language (e.g. ja): ");
                _source = Console.ReadLine()?.Trim();
                Console.Error.Write("Target languages (comma separated): ");
                targets = Console.ReadLine()?.Trim();
            }
            if (_create || _source != null || targets != null)
            {
                if (string.IsNullOrWhiteSpace(_source) || string.IsNullOrWhiteSpace(targets))
                {
                    throw new UsageException("Provide --source LANG --targets LANG,LANG or select an existing --project DIR.");
                }
                _locales = targets.Split(',', StringSplitOptions.TrimEntries).Prepend(_source).ToArray();
            }
            if (_create)
            {
                InitialFiles = _store.Initialize(_source!, _locales, dryRun: true, trackDirectories: true).Files;
                return;
            }
            if (_source != null)
            {
                var settings = JsonNode.Parse(File.ReadAllBytes(config))!;
                if (settings["sourceLocale"]?.ToString() != _source ||
                    settings["locales"]?.AsArray().Select(value => value!.ToString()).SequenceEqual(_locales) != true)
                {
                    throw new SetupException("The language selection differs from the existing project. Use its saved languages.");
                }
            }
            var messages = Path.Combine(DirectoryPath, "messages");
            if (Directory.Exists(messages) && !Directory.EnumerateFiles(messages, "*.json", SearchOption.AllDirectories).Any())
            {
                // An initialized project may be empty, but orphan translations or invalid settings still fail.
                InitialFiles = _store.TrackEmptyProject(dryRun: true).Files;
                return;
            }
            Build = ProjectCompiler.Compile(DirectoryPath);
        }

        internal string DirectoryPath { get; }

        internal IReadOnlyList<string> InitialFiles { get; } = Array.Empty<string>();

        internal BuildResult? Build { get; }

        internal void Initialize()
        {
            if (_create)
            {
                _store.Initialize(_source!, _locales, trackDirectories: true);
            }
            else if (InitialFiles.Count != 0)
            {
                _store.TrackEmptyProject();
            }
        }
    }
}
