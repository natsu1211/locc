using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

namespace Locc.Uni.Samples
{
    public partial class IntegrationTests
    {
        private const string Prefab = "Assets/Resources/Play.prefab";
        private const string Scene = "Assets/LoccGenerated/ReferenceTest.unity";

        private string _root;
        private LocSettings _settings;

        [SetUp]
        public void CopyProject()
        {
            _root = Path.Combine("Library", "Locc test " + Guid.NewGuid().ToString("N"));
            _settings = LocSettings.Read();
            var source = _settings.Project;
            _settings.Project = Path.Combine(_root, "Project");
            _settings.Output = Path.Combine(_root, "generated");
            _settings.CatalogDirectory = Path.Combine(_root, "Resources/Locc");
            foreach (var file in Directory.GetFiles(source, "*.json", SearchOption.AllDirectories))
            {
                var target = Path.Combine(_settings.Project, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(file, target);
            }
        }

        [TearDown]
        public void DeleteProject()
        {
            Directory.Delete(_root, true);
        }

        [Test]
        public void Rebuild_RenamedPrefabAndReusedKey_ResolvesUuidUntilExplicitHintRefresh()
        {
            var original = File.ReadAllBytes(Prefab);
            LocCliBridge.Run(_settings, "message", "move", "menu.play", "menu.start");
            LocCliBridge.Run(_settings, "message", "add", "menu.play", "--text", "Different message");
            LocCliBridge.Run(_settings, "translation", "edit", "menu.play", "--locale", "en", "--text", "Other", "--by", "test");
            var report = LocBuildStep.Rebuild(_settings, false);
            Assert.That(report, Does.Contain("W-KEY-HINT").And.Contain(Prefab));

            var root = PrefabUtility.LoadPrefabContents(Prefab);
            try
            {
                var binding = root.GetComponent<LocalizedText>();
                var id = binding.MessageUuid;
                var localizer = LocPreviewModel.Load(_settings, "en");
                Assert.That(localizer.Format(binding.KeyHint), Is.EqualTo("Other"));
                Assert.That(localizer.Format(binding.SerializedText()), Is.EqualTo("Play"));
                Assert.That(binding.KeyHint, Is.EqualTo("menu.play"));

                var index = LocIndex.Load(_settings);
                var message = index.Find(id);
                Assert.That(message.key, Is.EqualTo("menu.start"));
                var preview = new LocPreviewModel();
                preview.Reload(_settings);
                preview.SelectMessage(id);
                var search = new LocKeySearch(preview.Index.messages);
                search.Filter(binding.KeyHint, "");
                Assert.That(search.Results[0].key, Is.EqualTo("menu.play"));
                Assert.That(preview.Current.key, Is.EqualTo("menu.start"));
                Assert.That(preview.Result, Is.EqualTo("Play"));
                Assert.That(binding.KeyHint, Is.EqualTo("menu.play"));
                LocKeyDrawer.RefreshHint(new SerializedObject(binding), index);
                Assert.That(binding.MessageUuid, Is.EqualTo(id));
                Assert.That(binding.KeyHint, Is.EqualTo("menu.start"));
                var replacement = Array.Find(index.messages, item => item.key == "menu.play");
                LocKeyDrawer.Select(new SerializedObject(binding), replacement);
                Assert.That(binding.MessageUuid, Is.EqualTo(replacement.id).And.Not.EqualTo(id));
                Assert.That(binding.KeyHint, Is.EqualTo("menu.play"));
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
            Assert.That(File.ReadAllBytes(Prefab), Is.EqualTo(original));
            Assert.That(() => LocBuildStep.Rebuild(_settings, true),
                Throws.TypeOf<BuildFailedException>().With.Message.Contains("L.g.cs"));
        }

        [Test]
        public void Rebuild_StalePlayerAccessors_PreservesMatchingPickerAndPreviewUntilRestaged()
        {
            LocBuildStep.Rebuild(_settings, true);
            var catalog = Path.Combine(_settings.CatalogDirectory, "en.bytes");
            var previousCatalog = File.ReadAllBytes(catalog);
            var previousIndex = File.ReadAllBytes(_settings.IndexPath);
            LocCliBridge.Run(_settings, "message", "add", "menu.resume", "--text", "続ける");
            LocCliBridge.Run(_settings, "translation", "edit", "menu.resume", "--locale", "en", "--text", "Resume", "--by", "test");

            Assert.That(() => LocBuildStep.Rebuild(_settings, true),
                Throws.TypeOf<BuildFailedException>().With.Message.Contains("L.g.cs"));
            Assert.That(Array.Exists(LocIndex.Load(_settings).messages, item => item.key == "menu.resume"), Is.False);
            Assert.That(File.ReadAllBytes(_settings.IndexPath), Is.EqualTo(previousIndex));
            Assert.That(File.ReadAllBytes(catalog), Is.EqualTo(previousCatalog));
            Assert.That(LocPreviewModel.Load(_settings, "en").Format("menu.play"), Is.EqualTo("Play"));

            _settings.Accessors = Path.Combine(_root, "L.g.cs");
            File.Copy(Path.Combine(_settings.Output, "L.g.cs"), _settings.Accessors);
            LocBuildStep.Rebuild(_settings, true);
            var message = Array.Find(LocIndex.Load(_settings).messages, item => item.key == "menu.resume");
            Assert.That(message, Is.Not.Null);
            var preview = new LocPreviewModel();
            preview.Reload(_settings);
            preview.SelectMessage(message.id);
            Assert.That(preview.Result, Is.EqualTo("Resume"));
            Assert.That(Directory.GetFiles(_settings.CatalogDirectory, "*.json"), Is.Empty);
        }

        [Test]
        public void Rebuild_UnknownIdInInactiveSceneObject_BlocksPlayerAndKeepsLastCatalog()
        {
            LocBuildStep.Rebuild(_settings, false);
            var catalog = Path.Combine(_settings.CatalogDirectory, "en.bytes");
            var previous = File.ReadAllBytes(catalog);
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            try
            {
                var root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(Prefab), scene);
                root.SetActive(false);
                var binding = new SerializedObject(root.GetComponent<LocalizedText>());
                binding.FindProperty("_messageUuid").stringValue = Guid.NewGuid().ToString("D");
                binding.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(EditorSceneManager.SaveScene(scene, Scene), Is.True);
                foreach (var player in new[] { false, true })
                {
                    Assert.That(() => LocBuildStep.Rebuild(_settings, player),
                        Throws.TypeOf<BuildFailedException>().With.Message.Contains("E-REF-MISSING").And.Message.Contains(Scene));
                    Assert.That(File.ReadAllBytes(catalog), Is.EqualTo(previous));
                }
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                AssetDatabase.DeleteAsset(Scene);
            }
        }

        [Test]
        public void Preview_FormatsArgumentsWithoutChangingSceneOrPrefab()
        {
            LocBuildStep.Rebuild(_settings, false);
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Prefab);
            LocPreview window = null;
            LocKeyDrawer inspector = null;
            try
            {
                var root = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                Assert.That(EditorSceneManager.SaveScene(scene, Scene), Is.True);
                var prefabBytes = File.ReadAllBytes(Prefab);
                var sceneBytes = File.ReadAllBytes(Scene);
                var dirty = EditorUtility.IsDirty(root);
                var binding = root.GetComponent<LocalizedText>();
                var bindingBefore = EditorJsonUtility.ToJson(binding);
                inspector = (LocKeyDrawer)UnityEditor.Editor.CreateEditor(binding);
                var preview = inspector.View.Model;
                Assert.That(preview.Result, Is.EqualTo("Play"));
                preview.SelectLocale(1);
                new LocKeySearch(preview.Index.messages).Filter("shop", "");
                Assert.That(preview.Result, Is.EqualTo("開始"));
                window = ScriptableObject.CreateInstance<LocPreview>();
                window.ShowUtility();
                var standalone = window.View.Model;
                standalone.Reload(_settings);
                standalone.SelectMessage("7e2f0af7-299a-45e8-9f31-78ed22b4086b");
                standalone.SetArgument(0, "2");
                Assert.That(standalone.Result, Is.EqualTo("[confirm] Buy 2 items"));
                Assert.That(preview.Result, Is.EqualTo("開始"));
                Assert.That(EditorJsonUtility.ToJson(binding), Is.EqualTo(bindingBefore));
                Assert.That(scene.isDirty, Is.False);
                Assert.That(EditorUtility.IsDirty(prefab), Is.False);
                Assert.That(EditorUtility.IsDirty(root), Is.EqualTo(dirty));
                Assert.That(File.ReadAllBytes(Scene), Is.EqualTo(sceneBytes));
                Assert.That(File.ReadAllBytes(Prefab), Is.EqualTo(prefabBytes));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(inspector);
                window?.Close();
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                AssetDatabase.DeleteAsset(Scene);
            }
        }

        [Test]
        public void Preview_SelectionChangesAndCatalogFailures_RefreshImmediatelyAndAllowRetry()
        {
            LocBuildStep.Rebuild(_settings, false);
            var catalog = Path.Combine(_settings.CatalogDirectory, "ja.bytes");
            var bytes = File.ReadAllBytes(catalog);
            var window = ScriptableObject.CreateInstance<LocPreview>();
            try
            {
                window.ShowUtility();
                var preview = window.View.Model;
                preview.Reload(_settings);
                preview.SelectMessage("0b149d61-9bd6-47ac-aef1-d00200678041");
                Assert.That(preview.Result, Is.EqualTo("Play"));
                preview.SelectMessage("cc158f7c-4ba6-4d2d-be46-c3f03351bc2b");
                Assert.That(preview.Result, Is.EqualTo("1,200 coins"));

                File.WriteAllText(catalog, "{");
                preview.SelectLocale(1);
                Assert.That(preview.Result, Is.Empty);
                Assert.That(preview.Error, Does.Contain("ja"));
                File.Delete(catalog);
                preview.Retry();
                Assert.That(preview.Result, Is.Empty);
                Assert.That(preview.Error, Does.Contain("ja"));
                File.WriteAllBytes(catalog, bytes);
                preview.Retry();
                Assert.That(preview.Error, Is.Empty);
                Assert.That(preview.Result, Is.EqualTo("1,200枚"));
            }
            finally
            {
                window.Close();
            }
        }

        [Test]
        public void Rebuild_ReleaseProfile_RejectsSampleDrafts()
        {
            _settings.DevPlayer = false;
            Assert.That(() => LocBuildStep.Rebuild(_settings, true),
                Throws.TypeOf<BuildFailedException>().With.Message.Contains("E-TIER-STATE"));
            Assert.That(Directory.Exists(_settings.CatalogDirectory), Is.False);
        }

        [Test]
        public void Watch_FiltersCompilerInputsAndExcludesOutputs()
        {
            foreach (var path in new[] { "loc.json", "messages/a.json", "translations/en/a.json", "glossary.json", "context/characters.json" })
            {
                Assert.That(LocAssetWatcher.IsInput(path), Is.True, path);
            }
            foreach (var path in new[] { ".loc/intent.json", "generated/index.json", "context/report.json" })
            {
                Assert.That(LocAssetWatcher.IsInput(path), Is.False, path);
            }
        }

        [UnityTest]
        public IEnumerator Watch_BurstOfEdits_RebuildsOnceUsingLatestInput()
        {
            var builds = 0;
            using var watcher = new LocAssetWatcher(_settings.Project, () =>
            {
                LocBuildStep.Rebuild(_settings, false);
                builds++;
            });
            foreach (var text in new[] { "Intermediate", "Final" })
            {
                LocCliBridge.Run(_settings, "translation", "edit", "menu.play", "--locale", "en", "--text", text, "--by", "test");
            }
            var end = EditorApplication.timeSinceStartup + 8;
            while (builds == 0 && EditorApplication.timeSinceStartup < end)
            {
                yield return null;
            }
            Assert.That(builds, Is.EqualTo(1));
            Assert.That(LocPreviewModel.Load(_settings, "en").Format("menu.play"), Is.EqualTo("Final"));
            end = EditorApplication.timeSinceStartup + 1;
            while (EditorApplication.timeSinceStartup < end)
            {
                yield return null;
            }
            Assert.That(builds, Is.EqualTo(1));
        }
    }
}
