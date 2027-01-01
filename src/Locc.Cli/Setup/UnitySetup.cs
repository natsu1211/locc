using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Locc.Cli
{
    internal static class UnitySetup
    {
        private static readonly JsonSerializerOptions s_json = new JsonSerializerOptions { WriteIndented = true };

        private const string Package = "com.locc.unity";
        private const string SettingsFile = "LoccSettings.json";

        internal static void Configure(GameSetup game, IEnumerable<string> locales)
        {
            CheckManifest(game);
            CheckAssets(game, locales);
            ConfigureSettings(game);
        }

        private static void CheckManifest(GameSetup game)
        {
            const string Manifest = "Packages/manifest.json";
            var file = game.Target(Manifest);
            if (!File.Exists(file) || JsonNode.Parse(File.ReadAllBytes(file)) is not JsonObject manifest)
            {
                throw new SetupException($"Expected a Unity package manifest at {Manifest}.");
            }
            // Unity silently prefers the embedded folder over this entry.
            if ((manifest["dependencies"] as JsonObject)?.ContainsKey(Package) == true)
            {
                throw new SetupException($"Remove {Package} from {Manifest}. Setup installs the package in {Adapter.Folder("unity")}.");
            }
        }

        private static void CheckAssets(GameSetup game, IEnumerable<string> locales)
        {
            var assets = game.Target("Assets");
            if (!Directory.Exists(assets))
            {
                throw new SetupException("Expected a Unity project containing Assets.");
            }
            var scan = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            if (Directory.EnumerateFiles(assets, "Locc.Runtime.dll", scan).Any())
            {
                throw new SetupException("The Unity package includes Locc.Runtime.dll. Remove the existing Assets copy first.");
            }
            var destination = game.Target("Assets/LoccGenerated/Resources/Locc");
            foreach (var directory in Directory.EnumerateDirectories(assets, "Locc", scan))
            {
                if (!directory.Replace('\\', '/').EndsWith("/Resources/Locc", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                foreach (var file in Directory.EnumerateFiles(directory, "*.bytes"))
                {
                    if (directory != destination || !locales.Contains(Path.GetFileNameWithoutExtension(file)))
                    {
                        throw new SetupException("Unexpected Resources/Locc catalog. Resolve duplicate resources or regenerate in Unity.");
                    }
                }
            }
        }

        private static void ConfigureSettings(GameSetup game)
        {
            var settings = new JsonObject
            {
                ["Project"] = game.Project,
                ["Bootstrap"] = "Library/Locc/generated",
                ["Accessors"] = "Assets/LoccGenerated/L.g.cs"
            };
            var path = game.Target(SettingsFile);
            if (!File.Exists(path))
            {
                game.Add(SettingsFile, Encoding.UTF8.GetBytes(settings.ToJsonString(s_json) + "\n"));
                return;
            }
            var existing = JsonNode.Parse(File.ReadAllBytes(path)) as JsonObject;
            foreach (var (key, value) in settings)
            {
                if (!JsonNode.DeepEquals(existing?[key], value))
                {
                    throw new SetupException($"Existing {SettingsFile} differs at {key}.");
                }
            }
        }
    }
}
