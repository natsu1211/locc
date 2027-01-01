using System;
using System.IO;
using System.Runtime.Versioning;
using Locc.Uni;
using NUnit.Framework;

namespace Locc.Tests
{
    [Platform(Exclude = "Win")]
    [UnsupportedOSPlatform("windows")]
    public class EditorToolchainTests
    {
        private string _root = "";
        private string _dotnet = "";
        private string _tool = "";

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Directory.CreateTempSubdirectory("locc editor ").FullName, "Game 日本語");
            Directory.CreateDirectory(_root);
            _dotnet = Path.Combine(_root, "dotnet");
            _tool = Path.Combine(_root, "locc.dll");
            File.WriteAllText(_tool, "");
            File.WriteAllText(_dotnet, """
                #!/bin/sh
                home=$(dirname "$0")
                pwd > "$home/cwd"
                echo "$@" >> "$home/calls"
                cat "$home/reply"
                cat "$home/errors" >&2
                exit "$(cat "$home/code")"
                """);
            File.SetUnixFileMode(_dotnet, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Reply(LocToolchain.Version);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(Path.GetDirectoryName(_root)!, true);
        }

        private void Reply(string version) => Reply(0, "{\"success\":true,\"version\":\"" + version + "\",\"path\":\"" + _tool + "\"}", "");

        private void Reply(int code, string output, string errors)
        {
            File.WriteAllText(Path.Combine(_root, "code"), code.ToString());
            File.WriteAllText(Path.Combine(_root, "reply"), output);
            File.WriteAllText(Path.Combine(_root, "errors"), errors);
        }

        private string[] Calls()
        {
            var file = Path.Combine(_root, "calls");
            return File.Exists(file) ? File.ReadAllLines(file) : Array.Empty<string>();
        }

        private string Locate() => LocToolchain.Locate(_root, "", _dotnet);

        [Test]
        public void Locate_ConfiguredPath_ResolvesFromTheGameWithoutStartingDotnet()
        {
            var tool = Path.GetFullPath("../tools/locc.dll", _root);
            Directory.CreateDirectory(Path.GetDirectoryName(tool)!);
            File.WriteAllText(tool, "");
            Assert.That(LocToolchain.Locate(_root, "../tools/locc.dll", _dotnet), Is.EqualTo(tool));
            Assert.That(Calls(), Is.Empty);
        }

        [Test]
        public void Locate_ConfiguredPathIsMissing_NamesTheResolvedPath()
        {
            Assert.That(() => LocToolchain.Locate(_root, "../tools/locc.dll", _dotnet),
                Throws.TypeOf<InvalidDataException>().With.Message.Contains(Path.GetFullPath("../tools/locc.dll", _root)));
            Assert.That(Calls(), Is.Empty);
        }

        [Test]
        public void Locate_ProjectTool_ReturnsThePathFromToolInfo()
        {
            Assert.That(Locate(), Is.EqualTo(_tool));
            Assert.That(Locate(), Is.EqualTo(_tool));
            Assert.That(Calls(), Is.EqualTo(new[] { "tool run locc -- tool-info" }));
            Assert.That(File.ReadAllText(Path.Combine(_root, "cwd")).Trim(), Does.EndWith(_root));
        }

        [Test]
        public void Locate_CachedToolRemoved_AsksAgain()
        {
            Locate();
            File.Delete(_tool);
            _tool = Path.Combine(_root, "new.dll");
            File.WriteAllText(_tool, "");
            Reply(LocToolchain.Version);
            Assert.That(Locate(), Is.EqualTo(_tool));
        }

        [Test]
        public void Locate_ToolNotRestored_NamesTheRestoreCommandAndRecovers()
        {
            Reply(1, "", "Run \"dotnet tool restore\" to make the \"locc\" command available. [detail]");
            var error = Assert.Throws<InvalidDataException>(() => Locate())!;
            Assert.That(error.Message, Does.Contain("dotnet tool restore").And.Contain("[detail]"));
            Assert.That(LocToolchain.Fix(error.Message), Is.EqualTo("dotnet tool restore"));
            Reply(LocToolchain.Version);
            Assert.That(Locate(), Is.EqualTo(_tool));
        }

        [Test]
        public void Locate_ToolNotInstalled_NamesTheInstallCommand()
        {
            Reply(1, "", "Cannot find a tool in the manifest file that has a command named 'locc'.");
            var error = Assert.Throws<InvalidDataException>(() => Locate())!;
            Assert.That(error.Message, Does.Contain("Cannot find a tool"));
            Assert.That(LocToolchain.Fix(error.Message), Is.EqualTo("dotnet tool install Locc.Cli"));
        }

        [TestCase("99.2.3", "dotnet locc setup")]
        [TestCase("0.2.3", "dotnet tool update Locc.Cli")]
        public void Locate_DifferentVersion_NamesBothVersionsAndTheFix(string version, string command)
        {
            Reply(version);
            var error = Assert.Throws<InvalidDataException>(() => Locate())!;
            Assert.That(error.Message, Does.Contain(version).And.Contain(LocToolchain.Version).And.Contain(command));
            Assert.That(LocToolchain.Fix(error.Message), Is.EqualTo(command));
        }

        [TestCase("not json")]
        [TestCase("")]
        [TestCase("{\"success\":true}")]
        public void Locate_InvalidReply_ExplainsTheFailure(string reply)
        {
            Reply(0, reply, "");
            Assert.That(() => Locate(), Throws.TypeOf<InvalidDataException>().With.Message.Contains("locc"));
        }

        [Test]
        public void Locate_DotnetCannotStart_ExplainsTheFailure()
        {
            Assert.That(() => LocToolchain.Locate(_root, "", Path.Combine(_root, "missing")),
                Throws.TypeOf<InvalidDataException>().With.Message.Contains(".NET 10 SDK"));
        }

        [Test]
        public void Command_ProjectTool_StartsTheLocatedDllDirectly()
        {
            var start = LocToolchain.Command(_root, "", _dotnet, "Data", new[] { "studio", "--lifetime", "stdin" });
            Assert.That(start.FileName, Is.EqualTo(_dotnet));
            Assert.That(start.ArgumentList, Is.EqualTo(new[] { _tool, "studio", "--lifetime", "stdin", "--project", "Data" }));
            Assert.That(start.WorkingDirectory, Is.EqualTo(_root));
            Assert.That(start.RedirectStandardInput, Is.True);
        }
    }
}
