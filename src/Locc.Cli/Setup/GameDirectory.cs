using System;
using System.IO;
using System.Text.Json.Nodes;
using Locc.Tooling;

namespace Locc.Cli
{
    internal static class GameDirectory
    {
        internal static bool IsUnity(string root) =>
            Directory.Exists(Path.Combine(root, "Assets")) && File.Exists(Path.Combine(root, "Packages/manifest.json"));

        internal static void ValidateUnityProject(string root, string project)
        {
            if (ProjectPaths.Contains(Path.Combine(root, "Assets"), project))
            {
                throw new SetupException("Choose a localization data directory outside Unity Assets.");
            }
        }

        internal static string Engine(string root)
        {
            var unity = IsUnity(root);
            var godot = File.Exists(Path.Combine(root, "project.godot"));
            if (unity == godot)
            {
                throw new SetupException("Run setup in a game root or choose setup unity|godot --host DIR.");
            }
            return unity ? "unity" : "godot";
        }

        internal static string? ConfiguredProject(string root, string? engine = null)
        {
            var unity = Path.Combine(root, "LoccSettings.json");
            var godot = Path.Combine(root, "project.godot");
            string? path = null;
            if (engine != "godot" && File.Exists(unity))
            {
                path = JsonNode.Parse(File.ReadAllBytes(unity))?["Project"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(path))
                {
                    throw new SetupException("Expected a Project in LoccSettings.json.");
                }
            }
            if (engine != "unity" && File.Exists(godot))
            {
                var data = GodotSettings.Read(godot, "project");
                if (data != null)
                {
                    if (path != null)
                    {
                        throw new SetupException("Multiple game settings found. Specify --project DIR.");
                    }
                    path = data.StartsWith("res://", StringComparison.Ordinal) ? data[6..] : data;
                }
            }
            return path == null ? null : ProjectPaths.Resolve(Path.GetFullPath(path, root));
        }
    }
}
