using System;
using System.Collections;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.TestTools;

namespace Locc.Uni.Samples
{
    public partial class IntegrationTests
    {
        [Test]
        public void Command_DllWithDotnetRoot_PrefersExplicitHostAndLeavesSettingsPortable()
        {
            var variable = "DOTNET_ROOT_" + RuntimeInformation.ProcessArchitecture.ToString().ToUpperInvariant();
            var previousRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
            var previousArchitecture = Environment.GetEnvironmentVariable(variable);
            var root = Path.GetFullPath(Path.Combine(_root, "ツール SDK"));
            var binary = Application.platform == RuntimePlatform.WindowsEditor ? "dotnet.exe" : "dotnet";
            Directory.CreateDirectory(root);
            var host = Path.Combine(root, binary);
            File.WriteAllText(host, "");
            try
            {
                Environment.SetEnvironmentVariable(variable, null);
                Environment.SetEnvironmentVariable("DOTNET_ROOT", root);
                var start = LocCliBridge.Command(_settings, "message", "get", PlayId);
                Assert.That(start.FileName, Is.EqualTo(host));
                Assert.That(start.ArgumentList[0], Is.EqualTo(Path.GetFullPath(_settings.Cli)));
                Assert.That(_settings.Dotnet, Is.EqualTo("dotnet"));

                var architecture = Directory.CreateDirectory(Path.Combine(root, "native")).FullName;
                File.Copy(host, Path.Combine(architecture, binary));
                Environment.SetEnvironmentVariable(variable, architecture);
                Assert.That(LocCliBridge.Command(_settings, "--version").FileName, Is.EqualTo(Path.Combine(architecture, binary)));
                _settings.Dotnet = host;
                Assert.That(LocCliBridge.Command(_settings, "--version").FileName, Is.EqualTo(host));
            }
            finally
            {
                Environment.SetEnvironmentVariable("DOTNET_ROOT", previousRoot);
                Environment.SetEnvironmentVariable(variable, previousArchitecture);
            }
        }

        [Test]
        public void Run_ExecutableInUnicodePath_InvokesCliWithoutDotnet()
        {
            var directory = Path.Combine(_root, "ローカル CLI");
            Directory.CreateDirectory(directory);
            foreach (var file in Directory.GetFiles(Path.GetDirectoryName(_settings.Cli)))
            {
                File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
            }
            _settings.Cli = Path.Combine(directory, Application.platform == RuntimePlatform.WindowsEditor ? "locc.exe" : "locc");
            _settings.Dotnet = Path.Combine(_root, "no-dotnet");
            var report = LocCliBridge.Run(_settings, "check", "--profile", "dev");
            Assert.That(report, Does.Contain("\"success\":true"));
        }

        [Test]
        public void Run_Version_DoesNotRequireAProject()
        {
            _settings.Project = "";
            Assert.That(LocCliBridge.Run(_settings, "--version"), Does.Contain(LocToolchain.Version));
        }

        [Test]
        public void Open_ProjectMenu_ShowsSetupWindow()
        {
            Assert.That(EditorApplication.ExecuteMenuItem("Tools/Locc/Project"), Is.True);
            var windows = Resources.FindObjectsOfTypeAll<LocProject>();
            Assert.That(windows.Length, Is.EqualTo(1));
            windows[0].Close();
        }

        [Test]
        public void Generate_FirstBuildAndLaterKeyChanges_UpdatesCatalogsAndAccessors()
        {
            _settings.Accessors = Path.Combine(_root, "Scripts", "L.g.cs");
            LocBuildStep.Generate(_settings);
            Assert.That(File.Exists(_settings.Accessors), Is.True);
            LocCliBridge.Run(_settings, "message", "add", "menu.retry", "--text", "Retry");
            LocBuildStep.Generate(_settings);
            Assert.That(File.ReadAllText(_settings.Accessors), Does.Contain("Retry()"));
            Assert.That(LocPreviewModel.Load(_settings, "ja").Format("menu.retry"), Is.EqualTo("Retry"));
        }

        [Test]
        public void Generate_AccessorsInsideCompilerOutput_FailsBeforeBuilding()
        {
            _settings.Accessors = Path.Combine(_settings.Output, "L.g.cs");
            Assert.That(() => LocBuildStep.Generate(_settings), Throws.TypeOf<BuildFailedException>());
            Assert.That(File.Exists(_settings.Accessors), Is.False);
        }

        [Test]
        public void Generate_UnchangedAccessorsEditedDuringTranslation_RefusesNewCatalog()
        {
            _settings.Accessors = Path.Combine(_root, "L.g.cs");
            LocBuildStep.Generate(_settings);
            var stage = new LocStage(_settings);
            LocCliBridge.Run(_settings, "translation", "edit", "menu.play", "--text", "Run", "--locale", "en", "--by", "test");
            LocCliBridge.Run(_settings, "build", "--profile", "dev", "--out", _settings.Output);
            Assert.That(stage.PrepareAccessors(true), Is.True);
            File.AppendAllText(_settings.Accessors, "// external");
            Assert.That(() => stage.Publish(), Throws.TypeOf<BuildFailedException>());
            Assert.That(File.ReadAllText(_settings.Accessors), Does.EndWith("// external"));
            Assert.That(LocPreviewModel.Load(_settings, "en").Format("menu.play"), Is.EqualTo("Play"));
        }

        [Test]
        public void Generate_AccessorsEditedDuringStaging_LeavesNewContentsAndPreviousCatalogs()
        {
            _settings.Accessors = Path.Combine(_root, "L.g.cs");
            LocBuildStep.Generate(_settings);
            var catalog = Path.Combine(_settings.CatalogDirectory, "ja.bytes");
            var before = File.ReadAllBytes(catalog);
            var stage = new LocStage(_settings);
            LocCliBridge.Run(_settings, "message", "add", "menu.retry", "--text", "Retry");
            LocCliBridge.Run(_settings, "build", "--profile", "dev", "--out", _settings.Output);
            stage.PrepareAccessors(true);
            File.WriteAllText(_settings.Accessors, "// concurrent edit");
            Assert.That(() => stage.Publish(), Throws.TypeOf<BuildFailedException>());
            Assert.That(File.ReadAllText(_settings.Accessors), Is.EqualTo("// concurrent edit"));
            Assert.That(File.ReadAllBytes(catalog), Is.EqualTo(before));
        }

        [Test]
        public void Generate_AccessorsCreatedDuringStaging_DoesNotTakeOverNewFile()
        {
            _settings.Accessors = Path.Combine(_root, "L.g.cs");
            var stage = new LocStage(_settings);
            LocCliBridge.Run(_settings, "build", "--profile", "dev", "--out", _settings.Output);
            stage.PrepareAccessors(true);
            File.WriteAllText(_settings.Accessors, "// another generator");
            Assert.That(() => stage.Publish(), Throws.InstanceOf<IOException>());
            Assert.That(File.ReadAllText(_settings.Accessors), Is.EqualTo("// another generator"));
            Assert.That(Directory.Exists(_settings.CatalogDirectory), Is.False);
        }

        [Test]
        public void Generate_HandEditedAccessors_RefusesToReplaceThem()
        {
            _settings.Accessors = Path.Combine(_root, "L.g.cs");
            _settings.Bootstrap = _settings.Output;
            File.WriteAllText(_settings.Accessors, "// <auto-generated/>\n// hand edited");
            Assert.That(() => LocBuildStep.Generate(_settings),
                Throws.TypeOf<BuildFailedException>().With.Message.Contains(_settings.Accessors));
            Assert.That(File.ReadAllText(_settings.Accessors), Does.EndWith("// hand edited"));
            Assert.That(Directory.Exists(_settings.CatalogDirectory), Is.False);
            Assert.That(LocIndex.Load(_settings), Is.Null);
        }

        [Test]
        public void Generate_PublishingIndexFails_RollsBackCatalogsAndScript()
        {
            _settings.Accessors = Path.Combine(_root, "L.g.cs");
            LocBuildStep.Generate(_settings);
            var script = File.ReadAllBytes(_settings.Accessors);
            var catalog = Path.Combine(_settings.CatalogDirectory, "ja.bytes");
            var previous = File.ReadAllBytes(catalog);
            LocCliBridge.Run(_settings, "message", "add", "menu.retry", "--text", "Retry");
            File.Delete(_settings.PublishedIndex);
            Directory.CreateDirectory(_settings.PublishedIndex);

            Assert.That(() => LocBuildStep.Generate(_settings), Throws.InstanceOf<IOException>());
            Assert.That(File.ReadAllBytes(_settings.Accessors), Is.EqualTo(script));
            Assert.That(File.ReadAllBytes(catalog), Is.EqualTo(previous));
            Directory.Delete(_settings.PublishedIndex);
            LocBuildStep.Generate(_settings);
            Assert.That(File.ReadAllText(_settings.Accessors), Does.Contain("Retry()"));
        }

        [Test]
        public void Generate_AfterWatcherRebuild_ReplacesOnlyKnownAccessors()
        {
            _settings.Accessors = Path.Combine(_root, "L.g.cs");
            File.Copy(Path.Combine(_settings.Bootstrap, "L.g.cs"), _settings.Accessors);
            LocCliBridge.Run(_settings, "message", "add", "menu.retry", "--text", "Retry");
            LocBuildStep.Rebuild(_settings, false);
            Assert.That(File.ReadAllText(_settings.Accessors), Does.Not.Contain("Retry()"));
            LocBuildStep.Generate(_settings);
            Assert.That(File.ReadAllText(_settings.Accessors), Does.Contain("Retry()"));
            File.AppendAllText(_settings.Accessors, "// new user code");
            Assert.That(() => LocBuildStep.Generate(_settings),
                Throws.TypeOf<BuildFailedException>().With.Message.Contains(_settings.Accessors));
            Assert.That(File.ReadAllText(_settings.Accessors), Does.EndWith("// new user code"));
        }

        [Test]
        public void Initialize_EmptyProject_CreatesNoMessagesUntilExplicitAdd()
        {
            _settings.Project = Path.Combine(_root, "新しい data");
            LocCliBridge.Run(_settings, "project", "init", "--source", "en", "--targets", "ja,de");
            Assert.That(_settings.HasMessages, Is.False);
            LocCliBridge.Run(_settings, "message", "add", "title.start", "--text=--Play \"start\"");
            _settings.Bootstrap = Path.Combine(_root, "Bootstrap");
            LocCliBridge.Run(_settings, "build", "--profile", "dev", "--out", _settings.Bootstrap);
            var index = LocIndex.Load(_settings);
            Assert.That(index.messages.Length, Is.EqualTo(1));
            Assert.That(index.messages[0].key, Is.EqualTo("title.start"));
            Assert.That(index.messages[0].text, Is.EqualTo("--Play \"start\""));
            Assert.That(Directory.GetDirectories(Path.Combine(_settings.Bootstrap, "catalogs")).Length, Is.EqualTo(3));
        }

        [Test]
        public void StartStudio_SameProject_ReusesOneServerUntilStopped()
        {
            int port;
            try
            {
                var url = LocStudio.Start(_settings);
                var uri = new Uri(url);
                Assert.That(uri.Host, Is.EqualTo("127.0.0.1"));
                Assert.That(uri.Fragment.Length, Is.EqualTo(65));
                var linked = LocStudio.MessageAddress(_settings, "7E2F0AF7-299A-45E8-9F31-78ED22B4086B");
                // Do not print session addresses in assertion reports, even if the link is wrong.
                var expected = $"http://127.0.0.1:{uri.Port}/?message=7e2f0af7-299a-45e8-9f31-78ed22b4086b{uri.Fragment}";
                Assert.That(linked == expected, Is.True);
                Assert.That(url == LocStudio.Start(_settings), Is.True);
                port = uri.Port;
                using var open = new TcpClient("127.0.0.1", port);
                Assert.That(open.Connected, Is.True);
            }
            finally
            {
                LocStudio.Stop();
            }
            using var closed = new TcpClient();
            Assert.That(() => closed.Connect("127.0.0.1", port), Throws.TypeOf<SocketException>());
        }

        [Test]
        public void StartStudio_FailedStartup_ReleasesChild()
        {
            _settings.Project = Path.Combine(_root, "missing");
            Assert.That(() => LocStudio.Start(_settings), Throws.TypeOf<BuildFailedException>());
            Assert.That(LocStudio.Running, Is.False);
        }

        [Test]
        public void StartStudio_DifferentCliForSameProject_ReplacesSession()
        {
            try
            {
                var first = LocStudio.Start(_settings);
                _settings.Cli = Path.Combine(Path.GetDirectoryName(_settings.Cli),
                    Application.platform == RuntimePlatform.WindowsEditor ? "locc.exe" : "locc");
                Assert.That(first != LocStudio.Start(_settings), Is.True);
            }
            finally
            {
                LocStudio.Stop();
            }
        }

        [TestCase("https://example.org/")]
        [TestCase("http://127.0.0.1:8123@evil.invalid/")]
        [TestCase("http://127.0.0.1:8123/other")]
        public void ReadSession_UnexpectedStudioUrl_RejectsItWithoutEchoingToken(string address)
        {
            var token = new string('a', 64);
            var line = "{\"success\":true,\"url\":\"" + address + "#" + token + "\"}";
            Assert.That(() => LocStudio.ReadSession(line),
                Throws.TypeOf<BuildFailedException>().With.Message.Not.Contains(token));
        }

        [UnityTest]
        public IEnumerator Watch_ChangingProject_SwitchesToSavedData()
        {
            try
            {
                LocAssetWatcher.Watch(() => _settings);
                LocCliBridge.Run(_settings, "translation", "edit", "menu.play", "--locale", "en", "--text", "Run", "--by", "test");
                var end = EditorApplication.timeSinceStartup + 8;
                while (!File.Exists(_settings.PublishedIndex) && EditorApplication.timeSinceStartup < end)
                {
                    yield return null;
                }
                Assert.That(File.Exists(_settings.PublishedIndex), Is.True);
                Assert.That(LocPreviewModel.Load(_settings, "en").Format("menu.play"), Is.EqualTo("Run"));
            }
            finally
            {
                LocAssetWatcher.Watch();
            }
        }

        [Test]
        public void Preview_BeforeFirstBuild_OpensWithoutAnIndex()
        {
            _settings.Bootstrap = _settings.Output;
            var window = ScriptableObject.CreateInstance<LocPreview>();
            try
            {
                window.ShowUtility();
                Assert.That(() => window.View.Model.Reload(_settings), Throws.Nothing);
                Assert.That(File.Exists(_settings.IndexPath), Is.False);
            }
            finally
            {
                window.Close();
            }
        }

        [Test]
        public void Rebuild_UnrelatedFileInResourceDirectory_PreservesIt()
        {
            Directory.CreateDirectory(_settings.CatalogDirectory);
            var path = Path.Combine(_settings.CatalogDirectory, "notes.txt");
            File.WriteAllText(path, "keep me");
            LocBuildStep.Rebuild(_settings, false);
            Assert.That(File.ReadAllText(path), Is.EqualTo("keep me"));
        }

        [Test]
        public void Rebuild_RemovedLocale_DeletesOnlyItsUnmodifiedCatalogAndMeta()
        {
            var config = Path.Combine(_settings.Project, "loc.json");
            var original = File.ReadAllText(config);
            File.WriteAllText(config, original.Replace("\"locales\": [", "\"locales\": [\"de\","));
            LocBuildStep.Rebuild(_settings, false);
            var removed = Path.Combine(_settings.CatalogDirectory, "de.bytes");
            var kept = Path.Combine(_settings.CatalogDirectory, "ja.bytes");
            var generated = File.ReadAllBytes(removed);
            File.WriteAllText(removed + ".meta", "stale");
            File.WriteAllText(kept + ".meta", "stable");
            File.WriteAllText(config, original);
            File.AppendAllText(removed, "user content");
            Assert.That(() => LocBuildStep.Rebuild(_settings, false),
                Throws.TypeOf<BuildFailedException>().With.Message.Contains(removed));
            Assert.That(File.ReadAllText(removed), Does.EndWith("user content"));
            File.WriteAllBytes(removed, generated);
            LocBuildStep.Rebuild(_settings, false);
            Assert.That(File.Exists(removed), Is.False);
            Assert.That(File.Exists(removed + ".meta"), Is.False);
            Assert.That(File.ReadAllText(kept + ".meta"), Is.EqualTo("stable"));
        }

        [Test]
        public void Rebuild_ModifiedLocale_LeavesEditedFileAndPreviousIndexIntact()
        {
            LocBuildStep.Rebuild(_settings, false);
            var path = Path.Combine(_settings.CatalogDirectory, "en.bytes");
            File.WriteAllText(path, "hand edited");
            var previousIndex = File.ReadAllBytes(_settings.IndexPath);
            LocCliBridge.Run(_settings, "message", "add", "menu.retry", "--text", "Retry");
            Assert.That(() => LocBuildStep.Rebuild(_settings, false),
                Throws.TypeOf<BuildFailedException>().With.Message.Contains(path));
            Assert.That(File.ReadAllText(path), Is.EqualTo("hand edited"));
            Assert.That(File.ReadAllBytes(_settings.IndexPath), Is.EqualTo(previousIndex));
        }
    }
}
