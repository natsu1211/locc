using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Locc.Cli;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private static readonly string[] s_adapterTypes = { ".cs", ".meta", ".json", ".asmdef", ".uid", ".cfg" };

        private static string CliDirectory => Path.GetDirectoryName(CliAssembly())!;

        private static IReadOnlyDictionary<string, byte[]> AdapterFiles(string engine) => Adapter.Read(CliDirectory, engine);

        [TestCase("unity", "unity/com.locc.unity")]
        [TestCase("godot", "godot/addons/locc")]
        public void Adapter_Read_EachEngine_MatchesTheSourceAdapter(string engine, string source)
        {
            var root = Path.Combine(Workspace.Root, source);
            var expected = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Where(file => s_adapterTypes.Contains(Path.GetExtension(file)))
                .ToDictionary(file => Path.GetRelativePath(root, file).Replace('\\', '/'), File.ReadAllBytes);
            var files = AdapterFiles(engine);
            Assert.That(expected, Is.Not.Empty);
            foreach (var (name, bytes) in expected)
            {
                Assert.That(files.TryGetValue(name, out var actual) && actual.AsSpan().SequenceEqual(bytes), Is.True, name);
            }
            var generated = engine == "unity"
                ? new[]
                {
                    "Runtime/Locc.Runtime.dll", "Runtime/Locc.Runtime.dll.meta", "Runtime/Locc.Runtime.xml",
                    "Runtime/Locc.Runtime.xml.meta", "LICENSE.txt", "LICENSE.txt.meta", "UNICODE-LICENSE.txt",
                    "UNICODE-LICENSE.txt.meta"
                }
                : new[] { "LICENSE.txt", "UNICODE-LICENSE.txt", "lib/.gdignore", "lib/Locc.Runtime.dll", "lib/Locc.Runtime.xml" };
            Assert.That(files.Keys.Except(expected.Keys), Is.EquivalentTo(generated));
        }

        [TestCase("unity", "Runtime/")]
        [TestCase("godot", "lib/")]
        public void Adapter_Read_EachEngine_CarriesTheRunningRuntime(string engine, string folder)
        {
            var files = AdapterFiles(engine);
            foreach (var name in new[] { "Locc.Runtime.dll", "Locc.Runtime.xml" })
            {
                Assert.That(files[folder + name], Is.EqualTo(File.ReadAllBytes(Path.Combine(CliDirectory, name))));
            }
            Assert.That(files["LICENSE.txt"], Is.EqualTo(File.ReadAllBytes(Path.Combine(Workspace.Root, "LICENSE.txt"))));
            var unicode = File.ReadAllBytes(Path.Combine(Workspace.Root, "spec/UNICODE-LICENSE.txt"));
            Assert.That(files["UNICODE-LICENSE.txt"], Is.EqualTo(unicode));
            if (engine == "godot")
            {
                Assert.That(files["lib/.gdignore"], Is.Empty);
            }
        }

        [TestCase("Runtime/Locc.Runtime.dll", "88cbf2be5d3e4eca9aa339027f170298")]
        [TestCase("Runtime/Locc.Runtime.xml", "472e381a0b084159a49dfcc99d50b56d")]
        [TestCase("LICENSE.txt", "191f1f9a16984d90aa77e41c7f236b02")]
        [TestCase("UNICODE-LICENSE.txt", "b875ecaaf68545deaa65e542803c6ed3")]
        public void Adapter_Read_Unity_KeepsPluginGuids(string file, string guid)
        {
            var meta = Encoding.UTF8.GetString(AdapterFiles("unity")[file + ".meta"]);
            Assert.That(meta, Is.EqualTo($"fileFormatVersion: 2\nguid: {guid}\n"));
        }

        [Test]
        public void Adapter_Read_EachEngine_VersionMatchesTheProduct()
        {
            var package = JsonNode.Parse(AdapterFiles("unity")["package.json"])!;
            Assert.That(package["version"]!.ToString(), Is.EqualTo(ProductVersion));
            var plugin = Encoding.UTF8.GetString(AdapterFiles("godot")["plugin.cfg"]);
            Assert.That(plugin.ReplaceLineEndings("\n").Split('\n'), Does.Contain($"version=\"{ProductVersion}\""));
        }

        [Test]
        public void Adapter_Installed_ReadsVersionAndRefusesForeignFolders()
        {
            foreach (var engine in new[] { "unity", "godot" })
            {
                var folder = Path.Combine(_root, engine);
                Assert.That(Adapter.Installed(engine, folder), Is.Null);
                // A rolled back installation leaves empty directories.
                Directory.CreateDirectory(Path.Combine(folder, "Editor"));
                Assert.That(Adapter.Installed(engine, folder), Is.Null);
                File.WriteAllText(Path.Combine(folder, "Editor/Other.cs"), "");
                Assert.That(() => Adapter.Installed(engine, folder), Throws.TypeOf<SetupException>());
                var descriptor = engine == "unity" ? "package.json" : "plugin.cfg";
                var text = Encoding.UTF8.GetString(AdapterFiles(engine)[descriptor]);
                File.WriteAllText(Path.Combine(folder, descriptor), text);
                Assert.That(Adapter.Installed(engine, folder), Is.EqualTo(Version.Parse(ProductVersion)));
                File.WriteAllText(Path.Combine(folder, descriptor),
                    text.Replace("com.locc.unity", "com.other").Replace("name=\"locc\"", "name=\"other\""));
                Assert.That(() => Adapter.Installed(engine, folder), Throws.TypeOf<SetupException>());
            }
        }
    }
}
