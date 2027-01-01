using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private static readonly string[] s_commands =
        {
            "setup", "studio", "status", "check", "build", "import", "export",
            "project init", "project review", "project format",
            "message get", "message add", "message set", "message move", "message sync",
            "translation edit", "translation complete", "translation approve", "translation reopen", "translation clear",
            "translation accept", "translation reject", "translation resolve", "translation confirm-context", "translation keep",
            "ai translate", "ai review", "ai check-source", "ai eval", "ai clean"
        };

        private string Help(params string[] arguments)
        {
            var info = Invocation("status");
            while (info.ArgumentList.Count > 1)
            {
                info.ArgumentList.RemoveAt(1);
            }
            foreach (var argument in arguments)
            {
                info.ArgumentList.Add(argument);
            }
            using var process = Process.Start(info)!;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Assert.That(process.ExitCode, Is.Zero, output);
            return output;
        }

        private string UsageError(params string[] arguments) => Diagnostic(Invoke(2, arguments), "E-USAGE")["message"]!.ToString();

        [TestCase("")]
        [TestCase("--help")]
        [TestCase("-h")]
        public void Help_NoCommand_ListsEveryCommand(string argument)
        {
            var help = argument == "" ? Help() : Help(argument);
            var listed = help.Split('\n').Where(line => line.StartsWith("  ")).Select(line => line[2..].Split("  ")[0]);
            Assert.That(listed, Is.EqualTo(s_commands));
        }

        [TestCase("message")]
        [TestCase("message", "--help")]
        public void Help_Group_ListsOnlyItsCommands(params string[] arguments)
        {
            var help = Help(arguments);
            Assert.That(help, Does.Contain("message add").And.Contain("message sync").And.Not.Contain("translation"));
        }

        [TestCaseSource(nameof(s_commands))]
        public void Help_Command_ShowsUsageAndOptions(string command)
        {
            var help = Help(command.Split(' ').Append("--help").ToArray());
            Assert.That(help, Does.Contain("Usage: locc " + command).And.Contain("--project DIR"));
        }

        [Test]
        public void Help_AfterOtherArguments_DoesNotRunTheCommand()
        {
            var before = Hash(Path.Combine(_project, JapaneseMenu));
            var help = Help("message", "set", "menu.play", "--project", _project, "--text", "changed", "--help");
            Assert.That(help, Does.Contain("--expected FILE").And.Contain("--dry-run"));
            Assert.That(Hash(Path.Combine(_project, JapaneseMenu)), Is.EqualTo(before));
        }

        [Test]
        public void Help_TextOrKeyThatLooksLikeHelp_IsData()
        {
            Invoke(0, "message", "set", "menu.play", "--text", "-h");
            Invoke(0, "message", "add", "--text=--help", "--", "menu.--help");
            Assert.That(GetSource("menu.play")["message"]!["text"]!.ToString(), Is.EqualTo("-h"));
            Assert.That(GetSource("menu.--help")["message"]!["text"]!.ToString(), Is.EqualTo("--help"));
        }

        [TestCase("ai translate", "transalte")]
        [TestCase("check", "chekc")]
        [TestCase("message add", "add")]
        [TestCase("project init", "init")]
        [TestCase("message add", "message", "ad")]
        [TestCase("translation approve", "message", "approve")]
        public void Command_Misspelled_SuggestsTheClosest(string expected, params string[] arguments)
        {
            var message = UsageError(arguments);
            Assert.That(message, Does.Contain(string.Join(" ", arguments)).And.Contain($"Did you mean {expected}?"));
        }

        [Test]
        public void Command_SharedName_SuggestsEveryMatch()
        {
            Assert.That(UsageError("review"), Does.Contain("Did you mean project review or ai review?"));
        }

        [Test]
        public void Command_Unrecognized_PointsToHelp()
        {
            Assert.That(UsageError("frobnicate"), Does.Contain("frobnicate").And.Contain("--help").And.Not.Contain("Did you mean"));
        }

        [Test]
        public void Command_WrongOption_NamesTheOptionAndTheCommand()
        {
            Assert.That(UsageError("message", "add", "menu.new", "--txt", "New"), Does.Contain("--txt").And.Contain("message add --help"));
            Assert.That(UsageError("message", "get"), Does.Contain("KEY").And.Contain("message get --help"));
        }

        [Test]
        public void Check_WithoutProfile_UsesReleaseRules()
        {
            Diagnostic(Invoke(1, "check"), "E-REQUIRED-LOCALE");
            Invoke(0, "check", "--profile", "dev");
            Diagnostic(Invoke(2, "build", "--out", _output), "E-USAGE");
        }

        [Test]
        public void MessageSet_WithoutExpected_ChangesTheCurrentDefinition()
        {
            Invoke(0, "message", "set", "menu.play", "--desc", "Title screen");
            Invoke(0, "message", "set", "menu.play", "--text", "遊ぶ", "--semantic-version", "2");
            var message = GetSource("menu.play")["message"]!.AsObject();
            Assert.That(message["text"]!.ToString(), Is.EqualTo("遊ぶ"));
            Assert.That(message["desc"]!.ToString(), Is.EqualTo("Title screen"));
            Assert.That(message["semanticVersion"]!.GetValue<int>(), Is.EqualTo(2));
        }
    }
}
