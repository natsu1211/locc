using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        [Test]
        public void SaveDraft_UnrelatedCharacterAndKeyHintChanges_MergesNewData()
        {
            var store = new ProjectStore(_project);
            WriteJson("context/characters.json", new JsonObject
            {
                ["schemaVersion"] = 1,
                ["characters"] = new JsonObject { ["guest"] = new JsonObject { ["name"] = "Guest" } }
            });
            var token = store.Capture("menu.play", "en");
            Change(MenuFile, root => Entry(root)["key"] = "old.play");
            Change("context/characters.json", file => file["characters"]!["guest"]!["name"] = "Guest 2");
            store.SaveDraft(token, "Start", "editor");
            Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo("Start"));
            Assert.That(Entry(ReadFile(MenuFile))["key"]!.ToString(), Is.EqualTo("menu.play"));
            Assert.That(ReadFile("context/characters.json")["characters"]!["guest"]!["name"]!.ToString(), Is.EqualTo("Guest 2"));
        }

        private const string Buy = "7e2f0af7-299a-45e8-9f31-78ed22b4086b";
        private const string Purchase = "305c9a1f-e1a3-4cf0-82b9-160bfb56a299";
        private const string EnglishShop = "translations/en/shop.json";

        [Test]
        public void SaveDraft_ConcurrentIndependentMessageInSameShard_MergesBoth()
        {
            var store = new ProjectStore(_project);
            var first = store.Capture("shop.buy_confirm", "en");
            var other = store.Capture("shop.purchase_success", "en");
            store.SaveDraft(first, "{#game:icon name=confirm/} Order {$count}", "A");
            store.SaveDraft(other, "Found {#game:color value=rare}{$itemName}{/game:color}", "B");
            var entries = ReadFile(EnglishShop)["entries"]!;
            Assert.That(entries[Buy]!["current"]!["origin"]!.ToString(), Is.EqualTo("human:A"));
            Assert.That(entries[Purchase]!["current"]!["origin"]!.ToString(), Is.EqualTo("human:B"));
        }

        [TestCase("text")]
        [TestCase("origin")]
        [TestCase("source")]
        [TestCase("description")]
        [TestCase("issues")]
        [TestCase("candidate")]
        public void SaveDraft_ExternalChangeWithUnchangedFingerprints_RejectsStaleToken(string field)
        {
            var store = new ProjectStore(_project);
            var saved = store.Capture("menu.play", "en");
            if (field == "description")
            {
                Change("messages/menu.json", file => file["messages"]!["play"]!["desc"] = "Outside editor");
            }
            else
            {
                Change(MenuFile, file =>
                {
                    if (field == "issues")
                    {
                        Current(file)["issues"] = new JsonArray(new JsonObject
                        {
                            ["code"] = "note",
                            ["severity"] = "warning",
                            ["message"] = "Human issue"
                        });
                    }
                    else if (field == "candidate")
                    {
                        Entry(file)["candidate"] = Current(file).DeepClone();
                    }
                    else
                    {
                        Current(file)[field] = "External change";
                    }
                });
            }
            var before = File.ReadAllBytes(Path.Combine(_project, MenuFile));
            var error = Assert.Throws<ProjectError>(() => store.SaveDraft(saved, "Lost edit", "A"));
            Assert.That(error!.Code, Is.EqualTo("E-CONFLICT"));
            Assert.That(File.ReadAllBytes(Path.Combine(_project, MenuFile)), Is.EqualTo(before));
        }

        [Test]
        public void ApplyMachineDraft_UnknownOrHumanOrigin_OnlyUpdatesAnUnprotectedCandidate()
        {
            var store = new ProjectStore(_project);
            var human = Current(ReadFile(MenuFile));
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "First", "ai:translator@p1");
            var file = ReadFile(MenuFile);
            Assert.That(JsonNode.DeepEquals(human, Current(file)), Is.True);
            Assert.That(Entry(file)["candidate"]!["seal"]!.ToString(), Has.Length.EqualTo(16));
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Second", "ai:translator@p1");
            Change(MenuFile, root => Entry(root)["candidate"]!["origin"] = "ai:tampered");
            var error = Assert.Throws<ProjectError>(() =>
                store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Third", "ai:translator@p1"));
            Assert.That(error!.Code, Is.EqualTo("E-PROTECTED"));
            Assert.That(Entry(ReadFile(MenuFile))["candidate"]!["text"]!.ToString(), Is.EqualTo("Second"));
        }

        [Test]
        public void ApplyMachineDraft_OnlyIntactMachineCurrent_CanBeReplaced()
        {
            OnlyMenu();
            Change(MenuFile, root => Entry(root).Remove("current"));
            var store = new ProjectStore(_project);
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Play", "ai:translator@p3");
            Assert.That(Current(ReadFile(MenuFile))["seal"]!.ToString(), Is.EqualTo(ProofDraft));
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Proceed", "ai:translator@p3");
            Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo("Proceed"));
            Change(MenuFile, file => Current(file)["text"] = "Edited by a person");
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Revised", "ai:translator@p3");
            var entry = Entry(ReadFile(MenuFile));
            Assert.That(entry["current"]!["text"]!.ToString(), Is.EqualTo("Edited by a person"));
            Assert.That(entry["candidate"]!["text"]!.ToString(), Is.EqualTo("Revised"));
            Invoke(0, "translation", "accept", "menu.play", "--locale", "en", "--by", "reviewer");
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Next", "ai:translator@p3");
            Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo("Revised"));
        }

        [Test]
        public void ApplyMachineDraft_InvalidOrOutdatedResponse_WritesNothing()
        {
            var store = new ProjectStore(_project);
            var token = store.Capture("menu.play", "en");
            var invalid = Assert.Throws<ProjectError>(() => store.ApplyMachineDraft(token, "{$wrong}", "ai:test"));
            Assert.That(invalid!.Code, Is.EqualTo("E-ARG-UNKNOWN"));
            Change("messages/menu.json", doc => doc["messages"]!["play"]!["screen"] = "another.screen");
            var stale = Assert.Throws<ProjectError>(() => store.ApplyMachineDraft(token, "Old response", "ai:test"));
            Assert.That(stale!.Code, Is.EqualTo("E-CONFLICT"));
            Assert.That(Entry(ReadFile(MenuFile))["candidate"], Is.Null);
        }

        [Test]
        public async Task Edit_TwoProcessesUpdatingOneShard_KeepIndependentChanges()
        {
            using var first = Process.Start(Invocation("translation", "edit", "shop.buy_confirm", "--locale", "en", "--by", "first",
                "--text", "{#game:icon name=confirm/} {$count} left"))!;
            using var second = Process.Start(Invocation("translation", "edit", "shop.purchase_success", "--locale", "en", "--by", "second",
                "--text", "Bought {#game:color value=rare}{$itemName}{/game:color}"))!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await Task.WhenAll(first.WaitForExitAsync(timeout.Token), second.WaitForExitAsync(timeout.Token));
            Assert.That(first.ExitCode, Is.Zero, await first.StandardOutput.ReadToEndAsync());
            Assert.That(second.ExitCode, Is.Zero, await second.StandardOutput.ReadToEndAsync());
            var entries = ReadFile(EnglishShop)["entries"]!;
            Assert.That(entries[Buy]!["current"]!["origin"]!.ToString(), Is.EqualTo("human:first"));
            Assert.That(entries[Purchase]!["current"]!["origin"]!.ToString(), Is.EqualTo("human:second"));
            Assert.That(Directory.GetFiles(_project, "*.tmp", SearchOption.AllDirectories), Is.Empty);
        }

        [Test]
        public void Capture_AfterProjectFilesReplaced_UsesFreshUuidIndex()
        {
            var store = new ProjectStore(_project);
            var token = store.Capture("menu.play", "en");
            Change("messages/menu.json", file => file["namespace"] = "startup");
            var conflict = Assert.Throws<ProjectError>(() => store.SaveDraft(token, "Previous branch", "editor"));
            Assert.That(conflict!.Code, Is.EqualTo("E-CONFLICT"));
            store.SaveDraft(store.Capture("startup.play", "en"), "Start", "editor");
            Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo("Start"));
        }
    }
}
