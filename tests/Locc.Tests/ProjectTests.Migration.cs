using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private const string JapaneseMenu = "messages/menu.json";
        private const string JapaneseTitle = "messages/title.json";

        [Test]
        public void Move_SameFile_RenamesOnceAndFormatOnlyChangesHints()
        {
            SetState("approved");
            var previous = Current(ReadFile(MenuFile)).DeepClone();
            Invoke(0, "message", "move", "menu.play", "menu.start", "--dry-run");
            Assert.That(ReadFile(JapaneseMenu)["messages"]!["play"], Is.Not.Null);
            Invoke(0, "message", "move", "menu.play", "menu.start");
            var source = ReadFile(JapaneseMenu)["messages"]!;
            Assert.That(source["play"], Is.Null);
            Assert.That(source["start"]!["id"]!.ToString(), Is.EqualTo(TestCatalog.Id));
            Assert.That(Entry(ReadFile(MenuFile))["key"]!.ToString(), Is.EqualTo("menu.play"));
            Invoke(0, "project", "format");
            Assert.That(Entry(ReadFile(MenuFile))["key"]!.ToString(), Is.EqualTo("menu.start"));
            Assert.That(JsonNode.DeepEquals(Current(ReadFile(MenuFile)), previous), Is.True);
            var second = Invoke(0, "project", "format");
            Assert.That(second["operation"]!["files"]!.AsArray(), Is.Empty);
        }

        [Test]
        public void Move_CrossFile_PreservesInheritedTierAndLocale()
        {
            Change("loc.json", doc => doc["locales"]!.AsArray().Add("de"));
            Change(JapaneseMenu, file =>
            {
                file["sourceLocale"] = "de";
                file["defaults"] = new JsonObject { ["tier"] = "commerce" };
            });
            Invoke(0, "message", "move", "menu.play", "shop.play");
            Assert.That(File.Exists(Path.Combine(_project, JapaneseMenu)), Is.False);
            var moved = ReadFile("messages/shop.json")["messages"]!["play"]!;
            Assert.That(moved["sourceLocale"]!.ToString(), Is.EqualTo("de"));
            Assert.That(moved["tier"]!.ToString(), Is.EqualTo("commerce"));
            Assert.That(moved["id"]!.ToString(), Is.EqualTo(TestCatalog.Id));
            Run(0);
            Invoke(0, "project", "format");
            Assert.That(Entry(ReadFile(EnglishShop))["key"]!.ToString(), Is.EqualTo("shop.play"));
            Assert.That(File.Exists(Path.Combine(_project, MenuFile)), Is.False);
            Assert.That(ReadFile(EnglishShop)["entries"]!.AsObject(), Has.Count.EqualTo(3));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Move_InterruptedAfterCopy_RetriesOnlyAnIdenticalDestination(bool changed)
        {
            var source = ReadFile(JapaneseMenu);
            var copy = source["messages"]!["play"]!.DeepClone();
            if (changed)
            {
                copy["text"] = "Conflicting edit";
            }
            WriteJson(JapaneseTitle, new JsonObject
            {
                ["schemaVersion"] = 1,
                ["namespace"] = "title",
                ["messages"] = new JsonObject { ["start"] = copy }
            });
            Diagnostic(Run(1), "E-ID-DUP");
            Diagnostic(Invoke(1, "project", "format"), "E-ID-DUP");
            if (changed)
            {
                Diagnostic(Invoke(1, "message", "move", "menu.play", "title.start"), "E-CONFLICT");
                Assert.That(JsonNode.DeepEquals(source, ReadFile(JapaneseMenu)), Is.True);
                Assert.That(ReadFile(JapaneseTitle)["messages"]!["start"]!["text"]!.ToString(), Is.EqualTo("Conflicting edit"));
                return;
            }
            Invoke(0, "message", "move", "menu.play", "title.start");
            Assert.That(File.Exists(Path.Combine(_project, JapaneseMenu)), Is.False);
            Invoke(0, "project", "format");
            Assert.That(Entry(ReadFile("translations/en/title.json"))["key"]!.ToString(), Is.EqualTo("title.start"));
            Run(0);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void Format_DuplicatedTranslation_MergesOnlyIdenticalAuthority(bool conflict)
        {
            var extra = ReadFile(MenuFile);
            Entry(extra)["key"] = "old.play";
            if (conflict)
            {
                Current(extra)["text"] = "Disagree";
            }
            WriteJson("translations/en/old.json", extra);
            var old = File.ReadAllBytes(Path.Combine(_project, MenuFile));
            Diagnostic(Run(1), "E-ID-DUP");
            if (conflict)
            {
                Diagnostic(Invoke(1, "project", "format"), "E-CONFLICT");
                Assert.That(File.ReadAllBytes(Path.Combine(_project, MenuFile)), Is.EqualTo(old));
                Assert.That(File.Exists(Path.Combine(_project, "translations/en/old.json")), Is.True);
                return;
            }
            Invoke(0, "project", "format");
            Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo("Play"));
            Assert.That(File.Exists(Path.Combine(_project, "translations/en/old.json")), Is.False);
            Run(0);
        }

        [Test]
        public void Move_GeneratedOrCollidingTarget_DoesNotDestroyInput()
        {
            Diagnostic(Invoke(1, "message", "move", "menu.play", "shop.buy_confirm"), "E-CONFLICT");
            Change(JapaneseMenu, file => file["generated"] = true);
            Diagnostic(Invoke(1, "message", "move", "menu.play", "title.play"), "E-PROTECTED");
            Diagnostic(Invoke(1, "message", "set", "menu.play", "--text", "Overwritten"), "E-PROTECTED");
            Assert.That(ReadFile(JapaneseMenu)["messages"]!["play"]!["text"]!.ToString(), Is.EqualTo("開始"));
        }

        [Test]
        public void Write_ProcessDiesHoldingTheProjectLock_OtherWriterCanFinish()
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.Ignore("POSIX lock-holder fixture.");
            }
            var path = Path.Combine(_project, ".loc");
            Directory.CreateDirectory(path);
            var start = new ProcessStartInfo("python3")
            {
                RedirectStandardOutput = true,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("import fcntl,sys; f=open(sys.argv[1],'a+'); fcntl.flock(f,fcntl.LOCK_EX); print('locked',flush=True); sys.stdin.read()");
            start.ArgumentList.Add(Path.Combine(path, "write.lock"));
            using var holder = Process.Start(start)!;
            try
            {
                Assert.That(holder.StandardOutput.ReadLine(), Is.EqualTo("locked"));
                using var waiting = Process.Start(Invocation("translation", "edit", "menu.play", "--locale", "en", "--by", "author",
                    "--text", "After crash"))!;
                Assert.That(waiting.WaitForExit(350), Is.False, "The second process must not ignore the lock.");
                holder.Kill();
                Assert.That(holder.WaitForExit(5000), Is.True);
                Assert.That(waiting.WaitForExit(8000), Is.True);
                Assert.That(waiting.ExitCode, Is.Zero, waiting.StandardOutput.ReadToEnd());
                Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo("After crash"));
            }
            finally
            {
                if (!holder.HasExited)
                {
                    holder.Kill();
                }
            }
        }

        [Test]
        public void Write_SymlinkedLockDirectory_CannotWriteOutsideTheProject()
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.Ignore("POSIX symlink fixture.");
            }
            Directory.CreateSymbolicLink(Path.Combine(_project, ".loc"), _root);
            Diagnostic(Invoke(1, "translation", "approve", "menu.play", "--locale", "en", "--by", "reviewer"), "E-PATH");
            Assert.That(File.Exists(Path.Combine(_root, "write.lock")), Is.False);
        }
    }
}
