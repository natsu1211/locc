using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Locc.Uni.Samples
{
    public partial class IntegrationTests
    {
        private const string ShopId = "7e2f0af7-299a-45e8-9f31-78ed22b4086b";

        [Test]
        public void Display_MultilinePatternAndMissingIdentity_ShowsFirstLineAndKeepsIdentityPrivate()
        {
            var message = new LocIndex.Message { text = ".input {$count :integer}\r\n.match $count\n* {{Other}}" };
            Assert.That(message.Summary, Is.EqualTo(".input {$count :integer}…"));
            Assert.That(message.text, Does.Contain("{{Other}}"));
            Assert.That(LocMessageView.Diagnostic("Unknown message " + PlayId), Is.EqualTo("Unknown message …"));
            Assert.That(LocMessageView.Diagnostic("Unknown message menu.play"), Is.EqualTo("Unknown message menu.play"));
            Assert.That(LocMessageView.HintWarning(PlayId), Is.EqualTo(LocUi.KeyHint));
            Assert.That(LocMessageView.HintWarning("menu.play (" + PlayId + ")"), Is.EqualTo(LocUi.KeyHint + " · menu.play (…)"));
        }

        [Test]
        public void SearchHint_FirstComposition_LeavesTheQueryVisible()
        {
            Assert.That(LocKeyPicker.ShowSearchHint("", ""), Is.True);
            Assert.That(LocKeyPicker.ShowSearchHint("", "か"), Is.False);
            Assert.That(LocKeyPicker.ShowSearchHint("開始", ""), Is.False);
        }

        [UnityTest]
        public IEnumerator Pick_LargeFilteredList_ScrollsToLastRowAndConfirmsOnlyOnDoubleClick()
        {
            var entries = new LocIndex.Message[60000];
            for (var i = 0; i < entries.Length; i++)
            {
                entries[i] = new LocIndex.Message
                {
                    id = Guid.NewGuid().ToString("D"),
                    key = "group" + i.ToString("D5") + ".entry",
                    text = "Anywhere in the list"
                };
            }
            LocIndex.Message selected = null;
            var elapsed = Stopwatch.StartNew();
            var picker = LocKeyPicker.Open(new LocIndex { messages = entries }, "", message =>
            {
                selected = message;
                return true;
            });
            var opened = elapsed.ElapsedMilliseconds;
            try
            {
                picker.position = new Rect(0, 0, 545, 397);
                yield return null;
                picker.SendEvent(new Event { type = EventType.Repaint });
                elapsed.Restart();
                picker.SendEvent(new Event { type = EventType.KeyDown, character = 'e' });
                var query = elapsed.ElapsedMilliseconds;
                picker.SendEvent(Event.KeyboardEvent("pagedown"));
                Assert.That(picker.Candidate, Is.Not.SameAs(entries[0]));
                picker.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.End, control = true });
                picker.SendEvent(new Event { type = EventType.Repaint });
                Assert.That(picker.Candidate, Is.SameAs(entries[59999]));
                var rect = picker.ListRect;
                var last = new Vector2(rect.center.x, rect.yMax - LocKeyPicker.RowHeight / 2);
                ClickResult(picker, last - new Vector2(0, LocKeyPicker.RowHeight), 1);
                Assert.That(picker.Candidate, Is.SameAs(entries[59998]));
                Assert.That(selected, Is.Null);
                ClickResult(picker, last, 2);
                Assert.That(selected, Is.SameAs(entries[59999]));
                Debug.Log($"LOCC UNITY 60000 keys and groups, open {opened} ms, filter event {query} ms, confirmed row 60000.");
            }
            finally
            {
                if (picker != null)
                {
                    picker.Close();
                }
            }
        }

        private static void ClickResult(LocKeyPicker picker, Vector2 point, int clicks)
        {
            // EditorWindow.SendEvent addresses the host, including its tab strip.
            point += picker.rootVisualElement.worldBound.position;
            picker.SendEvent(new Event { type = EventType.MouseDown, mousePosition = point, button = 0, clickCount = clicks });
            if (picker != null)
            {
                picker.SendEvent(new Event { type = EventType.MouseUp, mousePosition = point, button = 0, clickCount = clicks });
            }
        }

        [UnityTest]
        public IEnumerator Pick_ChangingScopeWhileSearching_KeepsTheQueryAndRejectsAnEmptySelection()
        {
            var index = LocIndex.Load(_settings);
            LocIndex.Message selected = null;
            var picker = LocKeyPicker.Open(index, PlayId, message =>
            {
                selected = message;
                return true;
            });
            try
            {
                yield return null;
                picker.SendEvent(new Event { type = EventType.Repaint });
                TypeBuy(picker);
                ClickResult(picker, new Vector2(picker.position.width - 162, 28), 1);
                Assert.That(picker.Candidate.key, Is.EqualTo("menu.play"));
                Assert.That(selected, Is.Null);
                TypeBuy(picker);

                // The first two namespaces in the sample are menu and shop.
                var first = new Vector2(45, picker.ListRect.y + 110);
                ClickResult(picker, first, 1);
                Assert.That(picker.Candidate, Is.Null);
                picker.SendEvent(Event.KeyboardEvent("return"));
                Assert.That(selected, Is.Null);
                Assert.That(picker != null, Is.True);
                ClickResult(picker, first + new Vector2(0, 27), 1);
                Assert.That(picker.Candidate.id, Is.EqualTo(ShopId));
                var action = new Vector2(picker.position.width - 66, picker.position.height - 27);
                ClickResult(picker, action, 1);
                Assert.That(selected.id, Is.EqualTo(ShopId));
                var search = new LocKeySearch(index.messages);
                search.Filter("", LocKeySearch.Recent);
                Assert.That(search.Results[0].id, Is.EqualTo(ShopId));
            }
            finally
            {
                if (picker != null)
                {
                    picker.Close();
                }
            }
        }

        private static void TypeBuy(LocKeyPicker picker)
        {
            foreach (var letter in "buy")
            {
                picker.SendEvent(new Event { type = EventType.KeyDown, character = letter });
                Assert.That(picker.Candidate.id, Is.EqualTo(ShopId));
            }
        }

        [UnityTest]
        public IEnumerator Pick_StaleIndexOrChangedOwner_DoesNotRebindOrReuseAnOldName()
        {
            var original = File.ReadAllBytes(Prefab);
            var root = PrefabUtility.LoadPrefabContents(Prefab);
            var window = ScriptableObject.CreateInstance<PickerTestWindow>();
            try
            {
                var binding = root.GetComponent<LocalizedText>();
                window.Binding = new SerializedObject(binding);
                window.View.Reload();
                var model = window.View.Model;
                model.SelectMessage(binding.MessageUuid);
                model.Index.Find(ShopId).id = Guid.NewGuid().ToString("D");
                window.ShowUtility();
                yield return null;
                window.SendEvent(new Event { type = EventType.Repaint });
                window.Click(window.Picker.center);
                yield return null;
                var picker = window.View.Picker;
                picker.SendEvent(Event.KeyboardEvent("down"));
                Assert.That(picker.Candidate.key, Is.EqualTo("shop.buy_confirm"));
                picker.SendEvent(Event.KeyboardEvent("return"));
                Assert.That(binding.MessageUuid, Is.EqualTo(PlayId));
                Assert.That(EditorUtility.IsDirty(binding), Is.False);
                Assert.That(model.Current.key, Is.EqualTo("menu.play"));

                window.Click(window.Picker.center);
                yield return null;
                picker = window.View.Picker;
                picker.SendEvent(Event.KeyboardEvent("down"));
                LocKeyDrawer.Select(window.Binding, model.Index.Find(MultiId));
                picker.SendEvent(Event.KeyboardEvent("return"));
                Assert.That(binding.MessageUuid, Is.EqualTo(MultiId));

                model.SelectMessage(MultiId);
                window.Click(window.Picker.center);
                yield return null;
                picker = window.View.Picker;
                Assert.That(picker.Candidate.id, Is.EqualTo(MultiId));
                window.Close();
                Assert.That(picker == null, Is.True);
            }
            finally
            {
                if (window != null)
                {
                    window.Close();
                }
                PrefabUtility.UnloadPrefabContents(root);
            }
            Assert.That(File.ReadAllBytes(Prefab), Is.EqualTo(original));
        }
    }
}
