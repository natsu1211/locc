using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Locc.Uni.Samples
{
    public partial class IntegrationTests
    {
        [Test]
        public void Source_StructuredWrites_UseRedirectedStandardInput()
        {
            using var process = LocCliBridge.Start(_settings, "message", "set", "menu.play", "--input", "-");
            try
            {
                Assert.That(process.StartInfo.RedirectStandardInput, Is.True);
                process.StandardInput.Close();
                Assert.That(process.WaitForExit(10000), Is.True);
                Assert.That(process.ExitCode, Is.Not.EqualTo(0));
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill();
                }
            }
        }

        private LocSourceSession SourceSession(Func<Task> generate = null)
        {
            return new LocSourceSession(args => LocCliBridge.Command(_settings, args), generate ?? (() => Task.CompletedTask));
        }

        private static IEnumerator Finish(Task operation)
        {
            while (!operation.IsCompleted)
            {
                yield return null;
            }
            operation.GetAwaiter().GetResult();
        }

        [UnityTest]
        public IEnumerator Source_CreateRenameAndEdit_RoundTripsAllArgumentFieldsAndAuthorMetadata()
        {
            var translation = Path.Combine(_settings.Project, "translations/en/menu.json");
            var original = File.ReadAllBytes(translation);
            var session = SourceSession();
            session.Draft.Key = "menu.reward";
            session.Draft.Text = "獲得 🎁\n{$count :integer} / {$状態} / {$name}";
            session.Draft.Description = "A note with \"quotes\" & <markup>";
            var count = new LocSourceArgument { Name = "count", Type = "int", Description = "Item count" };
            count.Examples.AddRange(new[] { "-9223372036854775808", "9223372036854775807" });
            var state = new LocSourceArgument { Name = "状態", Type = "enum", Usage = "selector" };
            state.Values.AddRange(new[] { "ok", "no" });
            state.Examples.Add("ok");
            var name = new LocSourceArgument { Name = "name", Type = "string", Usage = "optional" };
            name.Examples.AddRange(new[] { "a,b", "one\ntwo", "" });
            session.Draft.Arguments.AddRange(new[] { count, state, name });
            yield return Finish(session.SaveAsync());
            Assert.That(session.Error, Is.Empty);
            Assert.That(session.Saved, Is.True);
            var id = session.Id;
            Assert.That(Guid.TryParse(id, out _), Is.True);

            var reopened = SourceSession();
            yield return Finish(reopened.OpenAsync(id));
            Assert.That(reopened.Error, Is.Empty);
            Assert.That(reopened.Draft.Text, Is.EqualTo(session.Draft.Text));
            Assert.That(reopened.Draft.Description, Is.EqualTo(session.Draft.Description));
            Assert.That(reopened.Draft.Arguments.Find(a => a.Name == "count").Examples, Is.EqualTo(count.Examples));
            Assert.That(reopened.Draft.Arguments.Find(a => a.Name == "count").Description, Is.EqualTo("Item count"));
            Assert.That(reopened.Draft.Arguments.Find(a => a.Name == "状態").Usage, Is.EqualTo("selector"));
            Assert.That(reopened.Draft.Arguments.Find(a => a.Name == "状態").Values, Is.EqualTo(state.Values));
            Assert.That(reopened.Draft.Arguments.Find(a => a.Name == "name").Examples, Is.EqualTo(name.Examples));
            reopened.Draft.Key = "dialogue.received";
            reopened.Draft.Text = "「{$child}」";
            reopened.Draft.Description = "";
            reopened.Draft.Arguments.Clear();
            reopened.Draft.Arguments.Add(new LocSourceArgument { Name = "child", Type = "message" });
            yield return Finish(reopened.SaveAsync());
            Assert.That(reopened.Error, Is.Empty);
            Assert.That(reopened.Id, Is.EqualTo(id));
            yield return Finish(session.OpenAsync(id));
            Assert.That(session.Draft.Key, Is.EqualTo("dialogue.received"));
            Assert.That(session.Draft.Arguments[0].Type, Is.EqualTo("message"));
            Assert.That(session.Draft.Description, Is.Empty);
            Assert.That(File.ReadAllBytes(translation), Is.EqualTo(original));
        }

        [UnityTest]
        public IEnumerator Source_ConflictByIdentity_KeepsBothSidesUntilExplicitDecision()
        {
            var session = SourceSession();
            yield return Finish(session.OpenAsync(PlayId));
            Assert.That(session.Draft.Key, Is.EqualTo("menu.play"));
            session.Draft.Description = "My note";
            LocCliBridge.Run(_settings, "message", "move", "menu.play", "menu.start");
            LocCliBridge.Run(_settings, "message", "add", "menu.play", "--text", "Replacement");
            yield return Finish(session.SaveAsync());
            Assert.That(session.Error, Does.Contain("E-CONFLICT"));
            Assert.That(session.Draft.Description, Is.EqualTo("My note"));
            Assert.That(session.Latest.Key, Is.EqualTo("menu.start"));
            Assert.That(session.CanSave, Is.False);
            session.Resolve(true);
            Assert.That(session.Draft.Description, Is.EqualTo("My note"));
            Assert.That(session.Draft.Key, Is.EqualTo("menu.start"));
            Assert.That(LocCliBridge.Run(_settings, "message", "get", PlayId), Does.Not.Contain("My note"));
            yield return Finish(session.SaveAsync());
            Assert.That(session.Error, Is.Empty);
            Assert.That(LocCliBridge.Run(_settings, "message", "get", PlayId), Does.Contain("My note"));
            Assert.That(LocCliBridge.Run(_settings, "message", "get", "menu.play"), Does.Not.Contain("My note"));
            session.Draft.Text = "Local";
            LocCliBridge.Run(_settings, "message", "set", "menu.start", "--text", "Remote");
            yield return Finish(session.SaveAsync());
            session.Resolve(false);
            Assert.That(session.Draft.Text, Is.EqualTo("Remote"));
            Assert.That(session.Dirty, Is.False);
        }

        [UnityTest]
        public IEnumerator Source_CompilerFailure_PreservesDraftAndStructuredLocation()
        {
            var calls = 0;
            var session = new LocSourceSession(args =>
            {
                calls++;
                return LocCliBridge.Command(_settings, args);
            }, () => Task.CompletedTask);
            yield return Finish(session.OpenAsync(PlayId));
            session.Draft.Text = "Good\nBad {";
            Assert.That(calls, Is.EqualTo(1));
            yield return Finish(session.SaveAsync());
            Assert.That(session.Error, Does.Contain("E-SYNTAX").And.Contain("messages/menu.json"));
            Assert.That(session.ErrorLine, Is.EqualTo(2));
            Assert.That(session.ErrorColumn, Is.GreaterThan(1));
            Assert.That(session.Draft.Text, Is.EqualTo("Good\nBad {"));
            Assert.That(session.Dirty, Is.True);
            Assert.That(session.CanSave, Is.True);
            var count = new LocSourceArgument { Name = "count", Type = "int" };
            count.Examples.Add("123oops");
            session.Draft.Arguments.Add(count);
            yield return Finish(session.SaveAsync());
            Assert.That(session.Error, Does.Contain("count"));
            count.Examples.Clear();
            session.Draft.Arguments.Add(new LocSourceArgument { Name = "count" });
            yield return Finish(session.SaveAsync());
            Assert.That(session.Error, Does.Contain("count"));
            Assert.That(calls, Is.EqualTo(2));
        }

        [UnityTest]
        public IEnumerator Source_PublicationFailed_RetriesOnlyGenerationAndSuppressesDuplicateSubmit()
        {
            var calls = 0;
            var builds = 0;
            var session = new LocSourceSession(args =>
            {
                calls++;
                return LocCliBridge.Command(_settings, args);
            }, () =>
            {
                builds++;
                return builds == 1 ? Task.FromException(new IOException("Edited accessors")) : Task.CompletedTask;
            });
            session.Draft.Key = "menu.created";
            session.Draft.Text = "初回";
            var save = session.SaveAsync();
            Assert.That(session.Busy, Is.True);
            yield return Finish(session.SaveAsync());
            yield return Finish(save);
            Assert.That(session.Error, Does.Contain("Edited accessors"));
            Assert.That(session.NeedsGeneration, Is.True);
            Assert.That(session.CanSave, Is.False);
            Assert.That(session.Id, Is.Not.Empty);
            yield return Finish(session.RetryGenerationAsync());
            Assert.That(session.Error, Is.Empty);
            Assert.That(session.Saved, Is.True);
            Assert.That(builds, Is.EqualTo(2));
            Assert.That(calls, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator Source_GeneratedShard_RemainsReadOnlyAndShowsSourcePath()
        {
            var file = Path.Combine(_settings.Project, "messages/menu.json");
            File.WriteAllText(file, File.ReadAllText(file).Replace("\"namespace\":", "\"generated\": true, \"namespace\":"));
            var original = File.ReadAllBytes(file);
            var session = SourceSession();
            yield return Finish(session.OpenAsync(PlayId));
            Assert.That(session.Generated, Is.True);
            Assert.That(session.SourceFile, Is.EqualTo("messages/menu.json"));
            session.Draft.Text = "Forbidden";
            Assert.That(session.CanSave, Is.False);
            yield return Finish(session.SaveAsync());
            Assert.That(File.ReadAllBytes(file), Is.EqualTo(original));
        }

        [UnityTest]
        public IEnumerator Source_HiddenMetadataChange_ConflictsAndPreservesUneditedFields()
        {
            var file = Path.Combine(_settings.Project, "messages/menu.json");
            var first = File.ReadAllText(file).Replace("\"text\":", "\"screen\": \"title\", \"semanticVersion\": 3, \"text\":");
            File.WriteAllText(file, first);
            var session = SourceSession();
            yield return Finish(session.OpenAsync(PlayId));
            session.Draft.Description = "  local note  ";
            File.WriteAllText(file, first.Replace("\"title\"", "\"shop\""));
            yield return Finish(session.SaveAsync());
            Assert.That(session.Error, Does.Contain("E-CONFLICT"));
            Assert.That(session.Draft.Text, Is.EqualTo("開始"));
            session.Resolve(true);
            yield return Finish(session.SaveAsync());
            Assert.That(session.Error, Is.Empty);
            Assert.That(session.Draft.Description, Is.EqualTo("  local note  "));
            Assert.That(File.ReadAllText(file), Does.Contain("\"screen\": \"shop\"").And.Contain("\"semanticVersion\": 3"));
        }

        [UnityTest]
        public IEnumerator SourceWindow_NarrowInspector_OpensBoundSourceWithoutChangingTheAsset()
        {
            var original = File.ReadAllBytes(Prefab);
            var root = PrefabUtility.LoadPrefabContents(Prefab);
            var host = ScriptableObject.CreateInstance<PickerTestWindow>();
            LocSourceWindow editor = null;
            try
            {
                var binding = root.GetComponent<LocalizedText>();
                host.Binding = new SerializedObject(binding);
                host.View.Reload();
                host.View.Model.SelectMessage(binding.MessageUuid);
                host.ShowUtility();
                host.position = new Rect(20, 20, 260, 540);
                yield return null;
                host.SendEvent(new Event { type = EventType.Repaint });
                host.Click(new Vector2(host.Picker.xMax - 48, host.Picker.yMin - 12));
                yield return null;
                editor = Resources.FindObjectsOfTypeAll<LocSourceWindow>().SingleOrDefault();
                Assert.That(editor, Is.Not.Null);
                yield return Finish(editor.Pending);
                Assert.That(editor.Session.Error, Is.Empty);
                Assert.That(editor.Session.Draft.Key, Is.EqualTo("menu.play"));
                Assert.That(editor.Session.Draft.Text, Is.EqualTo("開始"));
                Assert.That(binding.MessageUuid, Is.EqualTo(PlayId));
                Assert.That(EditorUtility.IsDirty(binding), Is.False);
            }
            finally
            {
                if (editor != null)
                {
                    editor.Close();
                }
                host.Close();
                PrefabUtility.UnloadPrefabContents(root);
            }
            Assert.That(File.ReadAllBytes(Prefab), Is.EqualTo(original));
        }

        [UnityTest]
        public IEnumerator SourceWindow_SaveAndRetry_OnlyPublishesSuccessfulGeneration()
        {
            _settings.Accessors = Path.Combine(_root, "L.g.cs");
            LocBuildStep.Generate(_settings);
            var before = File.ReadAllBytes(_settings.Accessors);
            var oldIndex = File.ReadAllBytes(_settings.PublishedIndex);
            var original = File.ReadAllBytes(Prefab);
            var preview = new LocPreviewModel();
            preview.Reload(_settings);
            preview.SelectMessage(PlayId);
            preview.SelectLocale(1);
            var notifications = 0;
            void Refresh()
            {
                notifications++;
                preview.Reload(_settings);
            }

            LocBuildStep.Generated += Refresh;
            var window = LocSourceWindow.Open(_settings, PlayId, () => _settings);
            try
            {
                yield return Finish(window.Pending);
                var session = window.Session;
                Assert.That(session.Draft.Key, Is.EqualTo("menu.play"));
                session.Draft.Key = "menu.start";
                session.Draft.Text = "冒険へ";
                File.WriteAllText(_settings.Accessors, "// local edits");
                yield return Finish(window.SaveAsync());
                Assert.That(session.NeedsGeneration, Is.True);
                Assert.That(session.Error, Does.Contain("Refusing to replace"));
                Assert.That(File.ReadAllBytes(_settings.PublishedIndex), Is.EqualTo(oldIndex));
                Assert.That(preview.Result, Is.EqualTo("開始"));
                Assert.That(notifications, Is.Zero);
                Assert.That(LocCliBridge.Run(_settings, "message", "get", PlayId), Does.Contain("menu.start"));
                File.WriteAllBytes(_settings.Accessors, before);
                yield return Finish(window.SaveAsync());
                Assert.That(session.Error, Is.Empty);
                Assert.That(session.Saved, Is.True);
                Assert.That(notifications, Is.EqualTo(1));
                Assert.That(preview.Current.key, Is.EqualTo("menu.start"));
                Assert.That(preview.Result, Is.EqualTo("冒険へ"));
                Assert.That(File.ReadAllText(_settings.Accessors), Does.Contain("Start("));
                Assert.That(File.ReadAllBytes(Prefab), Is.EqualTo(original));
            }
            finally
            {
                LocBuildStep.Generated -= Refresh;
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator SourceWindow_ChangedTool_LeavesDraftAndSourceIntact()
        {
            var current = JsonUtility.FromJson<LocSettings>(JsonUtility.ToJson(_settings));
            var window = LocSourceWindow.Open(_settings, PlayId, () => current);
            try
            {
                yield return Finish(window.Pending);
                var file = Path.Combine(_settings.Project, "messages/menu.json");
                var original = File.ReadAllBytes(file);
                window.Session.Draft.Text = "kept locally";
                current.Cli = "../other/locc.dll";
                yield return Finish(window.SaveAsync());
                Assert.That(window.Session.Draft.Text, Is.EqualTo("kept locally"));
                Assert.That(window.Session.Error, Is.EqualTo(LocUi.ProjectChanged));
                Assert.That(File.ReadAllBytes(file), Is.EqualTo(original));
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator SourceWindow_ChangedProject_RefusesToWriteEitherProject()
        {
            var current = _settings;
            var window = LocSourceWindow.Open(_settings, PlayId, () => current);
            try
            {
                yield return Finish(window.Pending);
                var file = Path.Combine(_settings.Project, "messages/menu.json");
                var original = File.ReadAllBytes(file);
                window.Session.Draft.Text = "unsaved";
                current = LocSettings.Read();
                yield return Finish(window.SaveAsync());
                Assert.That(window.Session.Draft.Text, Is.EqualTo("unsaved"));
                Assert.That(window.Session.Error, Is.EqualTo(LocUi.ProjectChanged));
                Assert.That(File.ReadAllBytes(file), Is.EqualTo(original));
            }
            finally
            {
                window.Close();
            }
        }

        [Test]
        public void SourceWindow_EmptyProject_IgnoresOtherProjectsPublishedIndex()
        {
            _settings.Project = Path.Combine(_root, "empty");
            LocCliBridge.Run(_settings, "project", "init", "--source", "ja", "--targets", "en");
            Assert.That(File.Exists(_settings.IndexPath), Is.True);
            Assert.That(LocIndex.Load(_settings), Is.Null);
        }

        [UnityTest]
        public IEnumerator Source_OptionLikeKey_RoundTripsAddAndSetAsPositionalValues()
        {
            var session = SourceSession();
            session.Draft.Key = "--archive.start";
            session.Draft.Text = "--original";
            yield return Finish(session.SaveAsync());
            Assert.That(session.Error, Is.Empty);
            var id = session.Id;
            session.Draft.Key = "--archive.finish";
            session.Draft.Text = "--changed";
            yield return Finish(session.SaveAsync());
            Assert.That(session.Error, Is.Empty);
            yield return Finish(session.OpenAsync(id));
            Assert.That(session.Draft.Key, Is.EqualTo("--archive.finish"));
            Assert.That(session.Draft.Text, Is.EqualTo("--changed"));
        }

        [UnityTest]
        public IEnumerator SourceWindow_TypeAndClickCreate_RefreshesIndexWithoutRebinding()
        {
            _settings.Accessors = Path.Combine(_root, "L.g.cs");
            var original = File.ReadAllBytes(Prefab);
            var window = LocSourceWindow.Open(_settings, "", () => _settings);
            try
            {
                window.position = new Rect(0, 0, 520, 480);
                yield return null;
                window.SendEvent(new Event { type = EventType.Repaint });
                var offset = window.rootVisualElement.worldBound.position;
                void Click(Vector2 position)
                {
                    window.SendEvent(new Event { type = EventType.MouseDown, mousePosition = position + offset, button = 0 });
                    window.SendEvent(new Event { type = EventType.MouseUp, mousePosition = position + offset, button = 0 });
                }

                void TypeText(string value)
                {
                    foreach (var letter in value)
                    {
                        window.SendEvent(new Event { type = EventType.KeyDown, character = letter });
                    }
                }

                Click(new Vector2(42, 42));
                TypeText("menu.back");
                Click(new Vector2(42, 94));
                TypeText("戻る");
                Assert.That(window.Session.Draft.Key, Is.EqualTo("menu.back"));
                Assert.That(window.Session.Draft.Text, Is.EqualTo("戻る"));
                Assert.That(File.ReadAllText(Path.Combine(_settings.Project, "messages/menu.json")), Does.Not.Contain("back"));
                Click(new Vector2(465, 452));
                yield return Finish(window.Pending);
                Assert.That(window.Session.Saved, Is.True, window.Session.Error);
                var message = LocIndex.Load(_settings).Find(window.Session.Id);
                Assert.That(message.key, Is.EqualTo("menu.back"));
                Assert.That(message.text, Is.EqualTo("戻る"));
                Assert.That(File.ReadAllBytes(Prefab), Is.EqualTo(original));
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator SourceWindow_CompilerError_FocusesTheReportedPositionForCorrection()
        {
            var window = LocSourceWindow.Open(_settings, PlayId, () => _settings);
            try
            {
                yield return Finish(window.Pending);
                window.Session.Draft.Text = "始め\n開く {";
                yield return Finish(window.SaveAsync());
                Assert.That(window.Session.Error, Does.Contain("E-SYNTAX"));
                Assert.That(window.Session.ErrorLine, Is.EqualTo(2));
                window.SendEvent(new Event { type = EventType.Repaint });
                window.SendEvent(new Event { type = EventType.KeyDown, character = 'x' });
                Assert.That(window.Session.Draft.Text, Is.EqualTo("始め\n開く {x"));
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator Source_ParameterNamedLikeSerializerMetadata_RoundTripsTheLiteralNameAndContent()
        {
            const string original = "\"__type\": {$__type}";
            var session = SourceSession();
            session.Draft.Key = "menu.metadata";
            session.Draft.Text = original;
            session.Draft.Description = "Literal \"__type\": and __type";
            session.Draft.Arguments.Add(new LocSourceArgument { Name = "__type" });
            yield return Finish(session.SaveAsync());
            Assert.That(session.Error, Is.Empty);
            Assert.That(session.Saved, Is.True);
            var other = SourceSession();
            yield return Finish(other.OpenAsync(session.Id));
            Assert.That(other.Error, Is.Empty);
            Assert.That(other.Draft.Text, Is.EqualTo(original));
            Assert.That(other.Draft.Arguments[0].Name, Is.EqualTo("__type"));
            other.Draft.Arguments[0].Examples.Add("__type");
            yield return Finish(other.SaveAsync());
            Assert.That(other.Error, Is.Empty);
            yield return Finish(session.OpenAsync(other.Id));
            Assert.That(session.Draft.Description, Is.EqualTo("Literal \"__type\": and __type"));
            Assert.That(session.Draft.Arguments[0].Examples, Is.EqualTo(new[] { "__type" }));
        }

        [UnityTest]
        public IEnumerator SourceWindow_NativeClose_RestoresUnsentDraftAndOriginalConflictSnapshot()
        {
            var window = LocSourceWindow.Open(_settings, PlayId, () => _settings);
            yield return Finish(window.Pending);
            window.Session.Draft.Text = "My draft";
            window.Session.Draft.Description = "My unsaved note";
            window.Session.Draft.Arguments.Add(new LocSourceArgument { Name = "n", Type = "int" });
            window.Session.Draft.Arguments[0].Examples.Add("not an integer yet");
            window.Close();
            LocCliBridge.Run(_settings, "message", "set", "menu.play", "--text", "External change");
            window = LocSourceWindow.Open(_settings, PlayId.ToUpperInvariant(), () => _settings);
            try
            {
                yield return Finish(window.Pending);
                Assert.That(window.Session.Draft.Text, Is.EqualTo("My draft"));
                Assert.That(window.Session.Draft.Arguments[0].Examples[0], Is.EqualTo("not an integer yet"));
                Assert.That(window.Session.Dirty, Is.True);
                window.Session.Draft.Arguments.Clear();
                yield return Finish(window.SaveAsync());
                Assert.That(window.Session.Error, Does.Contain("E-CONFLICT"));
                Assert.That(window.Session.Latest.Text, Is.EqualTo("External change"));
                window.Session.Resolve(false);
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator SourceWindow_BoundRename_DoesNotLogPrivateIds()
        {
            _settings.Accessors = Path.Combine(_root, "L.g.cs");
            LocBuildStep.Generate(_settings);
            var window = LocSourceWindow.Open(_settings, PlayId, () => _settings);
            var warning = "";
            void Observe(string message, string stack, LogType type)
            {
                if (type == LogType.Warning && message.Contains("W-KEY-HINT"))
                {
                    warning = message;
                }
            }

            Application.logMessageReceived += Observe;
            try
            {
                yield return Finish(window.Pending);
                window.Session.Draft.Key = "menu.renamed";
                yield return Finish(window.SaveAsync());
                Assert.That(window.Session.Saved, Is.True, window.Session.Error);
                Assert.That(warning, Does.Contain("W-KEY-HINT").And.Contain("menu.renamed"));
                Assert.That(warning.ToLowerInvariant(), Does.Not.Contain(PlayId));
            }
            finally
            {
                Application.logMessageReceived -= Observe;
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator Source_KeyAndSchemaDiagnostics_DoNotMoveCaretToUnrelatedText()
        {
            var session = SourceSession();
            session.Draft.Key = "menu._play";
            session.Draft.Text = "hello";
            yield return Finish(session.SaveAsync());
            Assert.That(session.Error, Does.Contain("E-CODEGEN"));
            Assert.That(session.HasPatternLocation, Is.False);
            session.Draft.Key = "menu.other";
            session.Draft.Text = "{$item}";
            session.Draft.Arguments.Add(new LocSourceArgument { Name = "item", Type = "enum" });
            yield return Finish(session.SaveAsync());
            Assert.That(session.Error, Does.Contain("E-SCHEMA"));
            Assert.That(session.HasPatternLocation, Is.False);
        }

        [Test]
        public void Source_ConflictSummary_PreservesListBoundariesAndWhitespace()
        {
            var argument = new LocSourceArgument { Name = "value", Type = "enum" };
            var draft = new LocSourceDraft { Key = "menu.title", Text = "  " };
            draft.Arguments.Add(argument);
            argument.Values.Add("one, two");
            argument.Examples.Add("line\nend ");
            var first = draft.Summary();
            argument.Values.Clear();
            argument.Values.AddRange(new[] { "one", "two" });
            Assert.That(draft.Summary(), Is.Not.EqualTo(first));
            var second = draft.Summary();
            argument.Examples[0] = "line\nend";
            Assert.That(draft.Summary(), Is.Not.EqualTo(second));
        }

        [UnityTest]
        public IEnumerator SourceWindow_LastShardDisappears_InvalidatesThePublishedPreview()
        {
            _settings.Accessors = Path.Combine(_root, "L.g.cs");
            LocBuildStep.Generate(_settings);
            var preview = new LocPreviewModel();
            preview.Reload(_settings);
            preview.SelectMessage(PlayId);
            Assert.That(preview.Result, Is.EqualTo("Play"));
            void Invalidate() => preview.Reload(_settings);

            LocProject.SettingsChanged += Invalidate;
            try
            {
                LocAssetWatcher.Watch(() => _settings);
                var folder = Path.Combine(_settings.Project, "messages");
                foreach (var path in Directory.GetFiles(folder, "*.json"))
                {
                    File.Delete(path);
                }
                var deadline = EditorApplication.timeSinceStartup + 4;
                while (preview.Index != null && EditorApplication.timeSinceStartup < deadline)
                {
                    yield return null;
                }
                Assert.That(preview.Index, Is.Null);
                Assert.That(preview.Result, Is.Empty);
            }
            finally
            {
                LocProject.SettingsChanged -= Invalidate;
                LocAssetWatcher.Watch();
            }
        }

        [Test]
        public void SourceWindow_ConfigMissing_DoesNotReadCachedKeys()
        {
            File.Delete(Path.Combine(_settings.Project, "loc.json"));
            Assert.That(LocIndex.Load(_settings), Is.Null);
        }
    }
}
