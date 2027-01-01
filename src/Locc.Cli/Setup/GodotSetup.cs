using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace Locc.Cli
{
    internal static class GodotSetup
    {
        private const string RuntimePath = "addons/locc/lib/Locc.Runtime.dll";

        internal static void Configure(GameSetup game, IEnumerable<string> locales, string hostUid)
        {
            game.Edit("project.godot", bytes => GodotSettings.AddPlugin(bytes, game.Project, hostUid));
            game.Edit(game.ProjectFile(), AddRuntime);
            var catalogs = game.Target("catalogs");
            if (!Directory.Exists(catalogs))
            {
                return;
            }
            foreach (var directory in Directory.EnumerateDirectories(catalogs))
            {
                if (File.Exists(Path.Combine(directory, "common.json")) && !locales.Contains(Path.GetFileName(directory)))
                {
                    throw new SetupException("Unexpected language in res://catalogs. Regenerate in the Godot editor.");
                }
            }
        }

        private static byte[] AddRuntime(byte[] source)
        {
            using var stream = new MemoryStream(source);
            var document = XDocument.Load(stream);
            var root = document.Root!;
            if (root.Attribute("Sdk")?.Value.StartsWith("Godot.NET.Sdk", StringComparison.Ordinal) != true)
            {
                throw new SetupException("Expected a Godot.NET.Sdk C# project.");
            }
            var references = root.Descendants().Where(IsRuntimeReference).ToArray();
            if (references.Length == 1 && IsInstalled(references[0]))
            {
                return source;
            }
            if (references.Length != 0)
            {
                throw new SetupException("This project already references a different Locc.Runtime. Remove that reference before setup.");
            }
            // Insert text instead of saving the document, which would rewrite the rest of the file.
            var text = Encoding.UTF8.GetString(source);
            var end = text.LastIndexOf("</Project", StringComparison.Ordinal);
            if (end < 0)
            {
                throw new SetupException("Expected a UTF-8 C# project with a closing Project element.");
            }
            var reference = string.Join(text.Contains("\r\n") ? "\r\n" : "\n", "  <ItemGroup>", "    <Reference Include=\"Locc.Runtime\">",
                $"      <HintPath>{RuntimePath}</HintPath>", "    </Reference>", "  </ItemGroup>", "");
            return Encoding.UTF8.GetBytes(text.Insert(end, reference));
        }

        private static bool IsRuntimeReference(XElement item)
        {
            if (item.Name.LocalName is not ("Reference" or "ProjectReference" or "PackageReference"))
            {
                return false;
            }
            var include = ((string?)item.Attribute("Include") ?? "").Split(',')[0].Trim();
            return include.Equals("Locc.Runtime", StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileNameWithoutExtension(include.Replace('\\', '/')).Equals("Locc.Runtime", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsInstalled(XElement item)
        {
            return item.Name.LocalName == "Reference" && item.Element("HintPath")?.Value.Replace('\\', '/') == RuntimePath;
        }
    }
}
