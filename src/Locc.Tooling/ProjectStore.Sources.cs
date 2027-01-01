using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    public sealed partial class ProjectStore
    {
        private const string MessagesMarker = "messages/.gitkeep";

        /// <summary>Creates a new project with all listed languages required at release.</summary>
        public StoreResult Initialize(string sourceLocale, string[] locales, bool dryRun = false, bool trackDirectories = false)
        {
            var languages = new JsonArray(locales.Select(value => (JsonNode?)value).ToArray());
            var config = new JsonObject
            {
                ["schemaVersion"] = 1,
                ["sourceLocale"] = sourceLocale,
                ["locales"] = languages,
                ["requiredLocales"] = languages.DeepClone(),
                ["messageFormat"] = new JsonObject
                {
                    ["syntax"] = "mf2",
                    ["profile"] = "game-v1",
                    ["cldr"] = CldrData.Version
                }
            };
            _ = new ProjectConfig(JsonSerializer.SerializeToElement(config));
            var path = ProjectFiles.Resolve(_root, "loc.json");
            EnsureNew(path);
            var files = new List<string> { "loc.json", MessagesMarker };
            if (trackDirectories)
            {
                files.Add("translations/.gitkeep");
            }
            if (!dryRun)
            {
                using var held = ProjectFiles.Lock(_root);
                EnsureNew(path);
                Directory.CreateDirectory(ProjectFiles.Resolve(_root, "messages"));
                Directory.CreateDirectory(ProjectFiles.Resolve(_root, "translations"));
                foreach (var marker in files.Skip(1))
                {
                    ProjectFiles.Replace(_root, marker, Array.Empty<byte>());
                }
                ProjectFiles.Replace(_root, "loc.json", ProjectFiles.Encode(config));
            }
            return new StoreResult(dryRun, files, Array.Empty<StoreChange>());
        }

        /// <summary>Validates an existing empty project and keeps its required source directory in a checkout.</summary>
        public StoreResult TrackEmptyProject(bool dryRun = false)
        {
            var project = new AuthoringProject(_root, allowEmpty: true);
            if (project.Sources.Any())
            {
                throw new ProjectError("E-CONFLICT", "Messages appeared during setup. Retry with the current project.");
            }
            var marker = ProjectFiles.Resolve(_root, MessagesMarker);
            var files = File.Exists(marker) ? Array.Empty<string>() : new[] { MessagesMarker };
            if (!dryRun && files.Length != 0)
            {
                using var held = ProjectFiles.Lock(_root);
                project.Snapshot.Verify();
                if (!File.Exists(marker))
                {
                    ProjectFiles.Replace(_root, MessagesMarker, Array.Empty<byte>());
                }
            }
            return new StoreResult(dryRun, files, Array.Empty<StoreChange>());
        }

        /// <summary>Creates a new author-controlled definition. Only a real write persists the generated UUID.</summary>
        public StoreResult Add(string key, string text, JsonObject? arguments = null, string? description = null,
            string? tier = null, bool dryRun = false)
        {
            ProjectFiles.RequireText(text);
            ProjectFiles.ValidateUnicode(arguments);
            var (ns, name) = SplitKey(key);
            var project = new AuthoringProject(_root, allowEmpty: true);
            if (project.Reader.Messages.Values.Any(message => message.Key == key))
            {
                throw new ProjectError("E-KEY-DUP", "The key is already in use.");
            }
            var path = SourcePath(project, ns);
            var shard = project.Shard(path, ns, null);
            RequireEditable(shard);
            var id = Guid.NewGuid().ToString("D");
            var record = new JsonObject { ["id"] = id, ["text"] = text };
            if (arguments != null)
            {
                record["args"] = arguments.DeepClone();
            }
            if (description != null)
            {
                record["desc"] = description;
            }
            if (tier != null)
            {
                record["tier"] = tier;
            }
            shard["messages"]![name] = record;
            project.Write(path, shard);
            project.Changes.Add(new StoreChange(id, key));
            return FinishSource(project, id, dryRun);
        }

        private void EnsureNew(string path)
        {
            if (File.Exists(path) || Directory.Exists(path) || File.Exists(_root))
            {
                throw new ProjectError("E-CONFLICT", "The project path is already occupied.");
            }
            foreach (var folder in new[] { "messages", "translations" })
            {
                var child = ProjectFiles.Resolve(_root, folder);
                if (File.Exists(child) || Directory.Exists(child) && Directory.EnumerateFileSystemEntries(child).Any())
                {
                    throw new ProjectError("E-CONFLICT", $"Existing {folder} would be taken over.");
                }
            }
        }

        private static StoreResult FinishSource(AuthoringProject project, string id, bool dryRun)
        {
            JsonObject? source = null;
            var result = project.Finish(dryRun, reader =>
            {
                var definition = reader.Messages[id];
                ValidatePattern(reader, definition);
                // Register the edited symbol last so a collision points to the user's change.
                ValidateNames(reader.Messages.Values.Where(item => item.Id != id).Append(definition));
                // Keep the exact proposed state even if another client writes immediately after us.
                source = SourceSnapshot(project, definition.File, definition.Key);
            });
            result.Source = source;
            return result;
        }

        private static void ValidatePattern(ProjectReader reader, Definition definition)
        {
            try
            {
                var rules = reader.Config.Markup;
                var compiled = MessageCompiler.Compile(definition.Text, definition.Arguments, rules);
                MarkupSync.Check(compiled.Body, rules, null);
            }
            catch (CompileError error)
            {
                throw new ProjectError(Diagnostic.At(error, definition, definition.File, definition.Locale, definition.Text, false));
            }
        }

        private static void RequireEditable(JsonObject document)
        {
            if (document["generated"]?.GetValue<bool>() == true)
            {
                throw new ProjectError("E-PROTECTED", "Update generated messages with locc message sync.");
            }
        }

        private static void ValidateNames(IEnumerable<Definition> messages)
        {
            var generator = new AccessorGenerator();
            foreach (var message in messages)
            {
                try
                {
                    generator.Register(message);
                }
                catch (CompileError error)
                {
                    throw new ProjectError(new Diagnostic(error.Code, error.Message, message.File,
                        message.Id, message.Key, message.Locale));
                }
            }
        }

        private static (string Namespace, string Name) SplitKey(string key)
        {
            Schema.Require(key.Length <= Profile.MaxText && Profile.IsKey(key), "Invalid message key.");
            var dot = key.LastIndexOf('.');
            return (key[..dot], key[(dot + 1)..]);
        }

        private static string SourcePath(AuthoringProject project, string ns)
        {
            var match = project.Sources.FirstOrDefault(file => project.Document(file)["namespace"]?.GetValue<string>() == ns);
            return match ?? $"messages/{ns}.json";
        }
    }
}
