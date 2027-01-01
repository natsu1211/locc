using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Locc.Uni.Samples
{
    public partial class IntegrationTests
    {
        private const string PlayId = "0b149d61-9bd6-47ac-aef1-d00200678041";
        private const string MultiId = "6ebf840d-2da2-4cac-9270-3697d85acbc5";

        [UnityTest]
        public IEnumerator Select_NarrowInspectorAndLongSource_OnlyTheVisibleActionChangesBinding()
        {
            var original = File.ReadAllBytes(Prefab);
            var root = PrefabUtility.LoadPrefabContents(Prefab);
            var window = ScriptableObject.CreateInstance<PickerTestWindow>();
            var language = LocUi.Language;
            try
            {
                var binding = root.GetComponent<LocalizedText>();
                window.Binding = new SerializedObject(binding);
                window.View.Reload();
                window.View.Model.SelectMessage(binding.MessageUuid);
                window.View.Model.Current.text = new string('あ', 450);
                window.ShowUtility();
                window.position = new Rect(0, 0, 260, 600);
                for (var i = 0; i < LocUi.Languages.Length; i++)
                {
                    LocUi.Language = i;
                    window.Repaint();
                    yield return null;
                    window.SendEvent(new Event { type = EventType.Repaint });
                    Assert.That(window.Picker.width, Is.InRange(200f, 260f));
                    Assert.That(EditorUtility.IsDirty(binding), Is.False);
                }

                Assert.That(window.Picker.yMin, Is.LessThan(52));
                window.Click(window.Picker.center);
                yield return null;
                var picker = window.View.Picker;
                Assert.That(picker, Is.Not.Null);
                Assert.That(binding.MessageUuid, Is.EqualTo(PlayId));
                Assert.That(picker.Candidate.key, Is.EqualTo("menu.play"));
                picker.SendEvent(Event.KeyboardEvent("down"));
                Assert.That(picker.Candidate.key, Is.EqualTo("shop.buy_confirm"));
                Assert.That(window.View.Model.Result, Is.EqualTo("Play"));
                Assert.That(EditorUtility.IsDirty(binding), Is.False);
                picker.SendEvent(Event.KeyboardEvent("escape"));
                yield return null;
                Assert.That(window.View.Picker == null, Is.True);
                Assert.That(binding.MessageUuid, Is.EqualTo(PlayId));
                window.Click(window.Picker.center);
                yield return null;
                picker = window.View.Picker;
                picker.SendEvent(new Event { type = EventType.Repaint });
                foreach (var letter in "shop")
                {
                    picker.SendEvent(new Event { type = EventType.KeyDown, character = letter });
                }
                Assert.That(picker.Candidate.key, Is.EqualTo("shop.buy_confirm"));
                Assert.That(binding.MessageUuid, Is.EqualTo(PlayId));
                picker.SendEvent(Event.KeyboardEvent("return"));
                yield return null;
                Assert.That(binding.MessageUuid, Is.EqualTo(ShopId));
                Assert.That(binding.KeyHint, Is.EqualTo("shop.buy_confirm"));
                Assert.That(window.View.Model.Result, Is.EqualTo("[confirm] Buy 1 item"));
                Undo.PerformUndo();
                Assert.That(binding.MessageUuid, Is.EqualTo(PlayId));
                Assert.That(binding.KeyHint, Is.EqualTo("menu.play"));
            }
            finally
            {
                LocUi.Language = language;
                window.Close();
                PrefabUtility.UnloadPrefabContents(root);
            }
            Assert.That(File.ReadAllBytes(Prefab), Is.EqualTo(original));
        }

        [Test]
        public void Search_ManyPartialMatches_KeepsExactResultsAndWaitsForSelection()
        {
            var index = LocIndex.Load(_settings);
            var play = index.Find(PlayId);
            play.desc = "Start a new game";
            var messages = new LocIndex.Message[60000];
            for (var i = 0; i < messages.Length - 1; i++)
            {
                messages[i] = new LocIndex.Message
                {
                    id = Guid.NewGuid().ToString("D"),
                    key = "menu.play" + i,
                    text = "開始する",
                    desc = "Start a new game here"
                };
            }
            messages[messages.Length - 1] = play;
            index.messages = messages;
            File.WriteAllText(_settings.PublishedIndex, JsonUtility.ToJson(index));

            var preview = new LocPreviewModel();
            preview.Reload(_settings);
            var search = new LocKeySearch(preview.Index.messages);
            foreach (var query in new[] { " MENU.PLAY ", "開始", "start a NEW game" })
            {
                search.Filter(query, "");
                Assert.That(search.Results.Count, Is.EqualTo(messages.Length));
                Assert.That(search.Results[0].id, Is.EqualTo(PlayId));
                Assert.That(preview.Current, Is.Null);
            }

            search.Filter(PlayId.ToUpperInvariant(), "");
            Assert.That(search.Results.Count, Is.EqualTo(1));
            preview.SelectMessage(search.Results[0].id);
            Assert.That(preview.Current.key, Is.EqualTo("menu.play"));
            search.Filter("not present", "");
            Assert.That(search.Results, Is.Empty);
            search.Filter("menu PLAY   開始", "");
            Assert.That(search.Results.Count, Is.EqualTo(messages.Length));
            search.Filter("", "");
            Assert.That(search.Results.Count, Is.EqualTo(messages.Length));
            Assert.That(search.Results[messages.Length - 1].id, Is.EqualTo(PlayId));
            Assert.That(preview.Current.id, Is.EqualTo(PlayId));
        }

        [Test]
        public void Search_ScopeAndWords_MatchCompleteNamespacesAndRankKeysBeforeText()
        {
            var entries = new[]
            {
                new LocIndex.Message { key = "shopper.title", text = "Buy" },
                new LocIndex.Message { key = "shop.menu.offer", text = "Buy now", desc = "Featured" },
                new LocIndex.Message { key = "shop.buy", desc = "Featured" },
                new LocIndex.Message { key = "buy.more" },
                new LocIndex.Message { key = "shop.action", text = "BUY" },
                new LocIndex.Message { key = "buy" }
            };
            var search = new LocKeySearch(entries);
            Assert.That(search.Groups, Is.EqualTo(new[] { "buy", "shop", "shopper" }));
            Assert.That(search.GroupCount("shop"), Is.EqualTo(3));
            Assert.That(search.GroupCount(""), Is.EqualTo(6));
            search.Filter("Buy", "");
            Assert.That(search.Results, Is.EqualTo(new[] { entries[5], entries[0], entries[4], entries[3], entries[2], entries[1] }));
            search.Filter("buy", "shop");
            Assert.That(search.Results, Is.EqualTo(new[] { entries[4], entries[2], entries[1] }));
            search.Filter("featured  now", "shop");
            Assert.That(search.Results, Is.EqualTo(new[] { entries[1] }));
            search.Filter("featured", "shopper");
            Assert.That(search.Results, Is.Empty);
        }

        [Test]
        public void Search_Recent_ResolvesRenamesAndOmitsRemovedAndReusedKeys()
        {
            var original = new LocIndex.Message { key = "shop.buy", id = Guid.NewGuid().ToString("D") };
            var other = new LocIndex.Message { key = "shop.more", id = Guid.NewGuid().ToString("D") };
            var search = new LocKeySearch(new[] { original, other });
            search.Remember(original.id);
            search.Remember(other.id);
            search.Remember(original.id);
            search.Filter("", LocKeySearch.Recent);
            Assert.That(search.Results, Is.EqualTo(new[] { original, other }));

            var renamed = new LocIndex.Message { key = "shop.order", id = original.id };
            var replacement = new LocIndex.Message { key = "shop.buy", id = Guid.NewGuid().ToString("D") };
            var updated = new LocKeySearch(new[] { replacement, renamed });
            updated.Filter("", LocKeySearch.Recent);
            Assert.That(updated.GroupCount(LocKeySearch.Recent), Is.EqualTo(1));
            Assert.That(updated.Results, Is.EqualTo(new[] { renamed }));
        }

        [Test]
        public void Preview_EnumAndInteger_UpdatesFromCachedLanguageUntilReload()
        {
            LocBuildStep.Rebuild(_settings, false);
            var preview = new LocPreviewModel();
            preview.Reload(_settings);
            preview.SelectMessage(MultiId);
            Assert.That(preview.Current.args[1].values, Is.EqualTo(new[] { "female", "male", "other" }));
            Assert.That(preview.Result, Is.EqualTo("She obtained exactly one."));

            var file = Path.Combine(_settings.CatalogDirectory, "en.bytes");
            var catalog = File.ReadAllBytes(file);
            File.WriteAllText(file, "{");
            preview.SetArgument(1, "male");
            Assert.That(preview.Result, Is.EqualTo("They obtained exactly one."));
            preview.SetArgument(0, "-");
            Assert.That(preview.Result, Is.Empty);
            Assert.That(preview.Error, Does.Contain("count"));
            preview.SetArgument(0, "2");
            Assert.That(preview.Result, Is.EqualTo("They obtained items."));

            preview.Reload(_settings);
            Assert.That(preview.Current.id, Is.EqualTo(MultiId));
            Assert.That(preview.Result, Is.Empty);
            Assert.That(preview.Error, Does.Contain("en"));
            File.WriteAllBytes(file, catalog);
            preview.Retry();
            Assert.That(preview.Result, Is.EqualTo("They obtained items."));
            preview.SelectLocale(1);
            Assert.That(preview.Result, Is.EqualTo("入手した"));
            preview.Reload(_settings);
            Assert.That(preview.Result, Is.EqualTo("入手した"));
        }

        [Test]
        public void Preview_CatalogRemovedAfterFormatting_ShowsInlineErrorAndKeepsPlayLanguage()
        {
            LocBuildStep.Rebuild(_settings, false);
            var preview = new LocPreviewModel();
            preview.Reload(_settings);
            preview.SelectMessage(PlayId);
            var player = LocPreviewModel.Load(_settings, "ja");
            Assert.That(preview.CanApply, Is.True);
            var file = Path.Combine(_settings.CatalogDirectory, "en.bytes");
            var bytes = File.ReadAllBytes(file);
            File.Delete(file);
            preview.Apply(player);
            Assert.That(preview.CanApply, Is.False);
            Assert.That(preview.Error, Does.Contain("en"));
            Assert.That(player.Locale, Is.EqualTo("ja"));
            File.WriteAllBytes(file, bytes);
            preview.Retry();
            preview.Apply(player);
            Assert.That(player.Format("menu.play"), Is.EqualTo("Play"));
            File.WriteAllText(file, "{");
            preview.Retry();
            Assert.That(preview.CanApply, Is.False);
        }

        [Test]
        public void Preview_NestedMessageAndString_UsesKeysAndLiteralText()
        {
            LocCliBridge.Run(_settings, "message", "add", "menu.nested", "--text", "「{$child}」", "--args", "{\"child\":{\"type\":\"message\"}}");
            LocBuildStep.Rebuild(_settings, false);
            var preview = new LocPreviewModel();
            preview.Reload(_settings);
            var search = new LocKeySearch(preview.Index.messages);
            search.Filter("menu.nested", "");
            preview.SelectMessage(search.Results[0].id);
            Assert.That(preview.Result, Is.EqualTo("「Play」"));
            preview.SetArgument(0, "menu.absent");
            Assert.That(preview.Error, Is.Not.Empty);
            preview.SetArgument(0, "test.literal");
            Assert.That(preview.Result, Is.EqualTo("「1,200 coins」"));
            preview.SetArgument(0, "menu.absent");
            Assert.That(preview.Error, Is.Not.Empty);
            Assert.That(preview.Result, Is.Empty);
            preview.SelectMessage("305c9a1f-e1a3-4cf0-82b9-160bfb56a299");
            preview.SetArgument(0, "<b>宝石</b>");
            Assert.That(preview.Result, Is.EqualTo("You obtained <b>宝石</b>!"));
        }

        [Test]
        public void Reload_UnavailableIndex_RestoresLanguageAndCompatibleInputsForSameUuid()
        {
            LocBuildStep.Rebuild(_settings, false);
            var preview = new LocPreviewModel();
            preview.Reload(_settings);
            preview.SelectMessage(MultiId);
            preview.SelectLocale(1);
            preview.SetArgument(0, "27");
            preview.SetArgument(1, "male");
            var search = new LocKeySearch(preview.Index.messages);
            search.Filter("multi_select", "");
            Assert.That(search.Results.Count, Is.EqualTo(1));

            // The Inspector withdraws its model while a broken index is being repaired.
            preview.Reload(null);
            Assert.That(preview.Index, Is.Null);
            Assert.That(preview.Current, Is.Null);
            Assert.That(preview.Result, Is.Empty);
            Assert.That(preview.CanApply, Is.False);
            preview.Reload(_settings);
            Assert.That(preview.Current.id, Is.EqualTo(MultiId));
            Assert.That(preview.Locale, Is.EqualTo("ja"));
            Assert.That(preview.Values, Is.EqualTo(new[] { "27", "male" }));
            Assert.That(preview.Result, Is.EqualTo("入手した"));

            preview.Reload(null);
            preview.SelectMessage(PlayId);
            preview.Reload(_settings);
            Assert.That(preview.Current.id, Is.EqualTo(PlayId));
            Assert.That(preview.Values, Is.Empty);
            Assert.That(preview.Result, Is.EqualTo("開始"));
        }

#if UNITY_EDITOR_OSX
        [Test]
        public void Reload_UnreadableCatalogDirectory_KeepsTheIndexAndRetriesWithCurrentInputs()
        {
            LocBuildStep.Rebuild(_settings, false);
            var firstLoad = new LocPreviewModel();
            var preview = new LocPreviewModel();
            preview.Reload(_settings);
            preview.SelectMessage(MultiId);
            preview.SelectLocale(1);
            preview.SetArgument(0, "27");
            try
            {
                SetCatalogPermissions("100");
                preview.Reload(_settings);
                Assert.That(preview.Current.key, Is.EqualTo("test.multi_select"));
                Assert.That(preview.Current.text, Does.Contain("$gender"));
                Assert.That(preview.Locale, Is.EqualTo("ja"));
                Assert.That(preview.Values[0], Is.EqualTo("27"));
                Assert.That(preview.Result, Is.Empty);
                Assert.That(preview.Error, Is.Not.Empty);
                Assert.That(preview.CanApply, Is.False);
                preview.SetArgument(1, "male");
                Assert.That(preview.Error, Is.Not.Empty);
                preview.Retry();
                Assert.That(preview.Error, Is.Not.Empty);

                firstLoad.Reload(_settings);
                firstLoad.SelectMessage(PlayId);
                Assert.That(firstLoad.Current.text, Is.EqualTo("開始"));
                Assert.That(firstLoad.Error, Is.Not.Empty);
            }
            finally
            {
                SetCatalogPermissions("700");
            }
            preview.Retry();
            Assert.That(preview.Error, Is.Empty);
            Assert.That(preview.Locale, Is.EqualTo("ja"));
            Assert.That(preview.Values, Is.EqualTo(new[] { "27", "male" }));
            Assert.That(preview.Result, Is.EqualTo("入手した"));
            Assert.That(preview.CanApply, Is.True);
            firstLoad.Reload(_settings);
            Assert.That(firstLoad.Result, Is.EqualTo("Play"));
        }

        private void SetCatalogPermissions(string mode)
        {
            using var process = System.Diagnostics.Process.Start("/bin/chmod", $"{mode} \"{_settings.CatalogDirectory}\"");
            process.WaitForExit();
            Assert.That(process.ExitCode, Is.Zero);
        }
#endif

        [Test]
        public void Load_InvalidIdentityOrArgument_RejectsTheIndexBeforeDrawing()
        {
            var index = LocIndex.Load(_settings);
            var message = index.Find(MultiId);
            var file = _settings.PublishedIndex;
            message.id = "bad-id";
            File.WriteAllText(file, JsonUtility.ToJson(index));
            Assert.That(() => LocIndex.Load(_settings), Throws.TypeOf<InvalidDataException>());

            message.id = MultiId;
            message.args[1].name = message.args[0].name;
            File.WriteAllText(file, JsonUtility.ToJson(index));
            Assert.That(() => LocIndex.Load(_settings), Throws.TypeOf<InvalidDataException>());

            message.args[1].name = "gender";
            message.args[1].values = Array.Empty<string>();
            File.WriteAllText(file, JsonUtility.ToJson(index));
            Assert.That(() => LocIndex.Load(_settings), Throws.TypeOf<InvalidDataException>());
        }

        [Test]
        public void Reload_MissingIdentityAndReusedKey_DropsPreviousResultAndSelection()
        {
            LocBuildStep.Rebuild(_settings, false);
            var preview = new LocPreviewModel();
            preview.Reload(_settings);
            preview.SelectMessage(PlayId);
            Assert.That(preview.Result, Is.EqualTo("Play"));
            var index = LocIndex.Load(_settings);
            index.Find(PlayId).id = Guid.NewGuid().ToString("D");
            File.WriteAllText(_settings.PublishedIndex, JsonUtility.ToJson(index));
            preview.Reload(_settings);
            var search = new LocKeySearch(preview.Index.messages);
            search.Filter("menu.play", "");
            Assert.That(search.Results[0].id, Is.Not.EqualTo(PlayId));
            Assert.That(preview.Current, Is.Null);
            Assert.That(preview.Result, Is.Empty);
        }

        [Test]
        public void Language_LocalPreference_DoesNotChangeTheMessageOrPreviewLocale()
        {
            LocBuildStep.Rebuild(_settings, false);
            var preview = new LocPreviewModel();
            preview.Reload(_settings);
            preview.SelectMessage(PlayId);
            preview.SelectLocale(1);
            var key = "Locc.Tests." + Guid.NewGuid().ToString("N");
            var previous = LocUi.Language;
            try
            {
                LocProject.LoadLanguage(key);
                Assert.That(LocUi.TextKey, Is.EqualTo("Text Key"));
                Assert.That(LocUi.CopyKey, Is.EqualTo("Copy key"));
                LocProject.SetLanguage(key, 1);
                Assert.That(LocUi.TextKey, Is.EqualTo("文本 Key"));
                Assert.That(LocUi.CopyKey, Is.EqualTo("复制 Key"));
                LocProject.SetLanguage(key, 2);
                LocUi.Language = 0;
                LocProject.LoadLanguage(key);
                Assert.That(LocUi.TextKey, Is.EqualTo("テキストキー"));
                Assert.That(LocUi.CopyKey, Is.EqualTo("キーをコピー"));
                Assert.That(preview.Current.id, Is.EqualTo(PlayId));
                Assert.That(preview.Result, Is.EqualTo("開始"));
            }
            finally
            {
                EditorPrefs.DeleteKey(key);
                LocUi.Language = previous;
            }
        }
    }
}
