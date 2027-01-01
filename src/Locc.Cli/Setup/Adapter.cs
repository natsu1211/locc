using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Locc.Cli
{
    internal static class Adapter
    {
        // Unity asset identities must survive every reinstall and update.
        private static readonly Dictionary<string, string> s_unityAssets = new(StringComparer.Ordinal)
        {
            ["Runtime/Locc.Runtime.dll"] = "88cbf2be5d3e4eca9aa339027f170298",
            ["Runtime/Locc.Runtime.xml"] = "472e381a0b084159a49dfcc99d50b56d",
            ["LICENSE.txt"] = "191f1f9a16984d90aa77e41c7f236b02",
            ["UNICODE-LICENSE.txt"] = "b875ecaaf68545deaa65e542803c6ed3"
        };

        internal static string Folder(string engine) => engine == "unity" ? "Packages/com.locc.unity" : "addons/locc";

        internal static IReadOnlyDictionary<string, byte[]> Read(string directory, string engine)
        {
            var adapters = Path.Combine(directory, "adapters");
            var source = Path.Combine(adapters, engine);
            var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                files.Add(Path.GetRelativePath(source, file).Replace('\\', '/'), File.ReadAllBytes(file));
            }
            var library = engine == "unity" ? "Runtime/" : "lib/";
            foreach (var name in new[] { "Locc.Runtime.dll", "Locc.Runtime.xml" })
            {
                files.Add(library + name, File.ReadAllBytes(Path.Combine(directory, name)));
            }
            foreach (var name in new[] { "LICENSE.txt", "UNICODE-LICENSE.txt" })
            {
                files.Add(name, File.ReadAllBytes(Path.Combine(adapters, name)));
            }
            if (engine == "unity")
            {
                foreach (var (name, guid) in s_unityAssets)
                {
                    files.Add(name + ".meta", Encoding.UTF8.GetBytes($"fileFormatVersion: 2\nguid: {guid}\n"));
                }
            }
            else
            {
                files.Add(library + ".gdignore", Array.Empty<byte>());
            }
            return files;
        }

        internal static Version? Installed(string engine, string folder)
        {
            if (!Directory.Exists(folder) || !Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any())
            {
                return null;
            }
            var (name, version) = engine == "unity"
                ? ReadPackage(Path.Combine(folder, "package.json"))
                : ReadPlugin(Path.Combine(folder, "plugin.cfg"));
            if (name != (engine == "unity" ? "com.locc.unity" : "locc") || !Version.TryParse(version, out var installed))
            {
                throw new SetupException($"{Folder(engine)} does not contain the locc adapter. Move the folder away before setup.");
            }
            return installed;
        }

        private static (string? Name, string? Version) ReadPackage(string file)
        {
            if (!File.Exists(file))
            {
                return default;
            }
            try
            {
                var package = JsonNode.Parse(File.ReadAllBytes(file)) as JsonObject;
                return (package?["name"]?.ToString(), package?["version"]?.ToString());
            }
            catch (JsonException)
            {
                return default;
            }
        }

        private static (string? Name, string? Version) ReadPlugin(string file)
        {
            if (!File.Exists(file))
            {
                return default;
            }
            var values = File.ReadLines(file).Select(line => line.Split('=', 2, StringSplitOptions.TrimEntries))
                .Where(pair => pair.Length == 2).ToLookup(pair => pair[0], pair => pair[1].Trim('"'));
            return (values["name"].FirstOrDefault(), values["version"].FirstOrDefault());
        }
    }
}
