using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private const string MultiId = "6ebf840d-2da2-4cac-9270-3697d85acbc5";

        [Test]
        public void Workspace_ScopedSearch_UsesOnlyTheRequestedFields()
        {
            Change(JapaneseMenu, file => file["messages"]!["play"]!["desc"] = "Launch button");
            var store = new ProjectStore(_project);
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Start here", "ai:example");
            var workspace = new ReviewWorkspace(_project);
            int Count(string query, string field)
            {
                return workspace.Page("en", query, field: field)["total"]!.GetValue<int>();
            }

            Assert.That(Count("MENU.PL", "key"), Is.EqualTo(1));
            Assert.That(Count(TestCatalog.Id.ToUpperInvariant(), "key"), Is.EqualTo(1));
            Assert.That(Count("開始", "source"), Is.EqualTo(1));
            Assert.That(Count("開始", "translation"), Is.Zero);
            Assert.That(Count("Play", "translation"), Is.EqualTo(1));
            Assert.That(Count("START HERE", "translation"), Is.Zero);
            Assert.That(Count("Start here", "all"), Is.Zero);
            Assert.That(Count("Start here", "source"), Is.Zero);
            Assert.That(Count("Launch", "description"), Is.EqualTo(1));
            Assert.That(Count("Launch", "all"), Is.EqualTo(1));
            Assert.That(Count("Launch", "key"), Is.Zero);
            Assert.That(() => Count("", "unknown"), Throws.TypeOf<ProjectError>());
        }

        [Test]
        public void Workspace_FocusedWindow_UsesStableIdAfterKeyReuse()
        {
            var store = new ProjectStore(_project);
            store.Move("menu.play", "menu.start");
            store.Add("menu.play", "Something else");
            var workspace = new ReviewWorkspace(_project);
            var page = workspace.Page(limit: 1, focus: TestCatalog.Id.ToUpperInvariant());
            Assert.That(page["total"]!.GetValue<int>(), Is.EqualTo(6));
            Assert.That(page["offset"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(page["rows"]!.AsArray().Single()!["key"]!.ToString(), Is.EqualTo("menu.start"));
            Assert.That(() => workspace.Page(focus: Guid.NewGuid().ToString("D")),
                Throws.TypeOf<ProjectError>().With.Property("Code").EqualTo("E-REF-MISSING"));
            Assert.That(() => workspace.Page(group: "shop", focus: TestCatalog.Id), Throws.TypeOf<ProjectError>());
        }

        [Test]
        public void Workspace_QueryAndPaging_ReturnsOnlyTheVisibleLanguageWindow()
        {
            var workspace = new ReviewWorkspace(_project);
            var first = workspace.Page("en", limit: 2);
            Assert.That(first["total"]!.GetValue<int>(), Is.EqualTo(5));
            Assert.That(first["rows"]!.AsArray(), Has.Count.EqualTo(2));
            Assert.That(first["counts"]!["pending"]!.GetValue<int>(), Is.EqualTo(5));
            Assert.That(first["rows"]![0]!["values"]!["ja"]!.ToString(), Is.EqualTo("開始"));
            Assert.That(first["rows"]![0]!["values"]!["en"]!.ToString(), Is.EqualTo("Play"));
            Assert.That(first.ToJsonString(), Does.Not.Contain(_project));
            var filtered = workspace.Page("en", group: "shop", offset: 1, limit: 1);
            Assert.That(filtered["total"]!.GetValue<int>(), Is.EqualTo(2));
            Assert.That(filtered["rows"]![0]!["id"]!.ToString(), Is.EqualTo(Purchase));
            var found = workspace.Page("en", query: "BUY", status: "pending");
            Assert.That(found["rows"]!.AsArray().Single()!["id"]!.ToString(), Is.EqualTo(Buy));
        }

        [Test]
        public void Workspace_SelectionCapturesOriginalVersion_RejectsExternalOverwriteAndShowsUpdatedText()
        {
            var workspace = new ReviewWorkspace(_project);
            var token = workspace.Capture(TestCatalog.Id, "en");
            Change(MenuFile, file => Current(file)["text"] = "External");
            var store = new ProjectStore(_project);
            var error = Assert.Throws<ProjectError>(() => store.SaveDraft(token, "Lost update", "person"));
            Assert.That(error!.Code, Is.EqualTo("E-CONFLICT"));
            var fresh = new ReviewWorkspace(_project);
            Assert.That(fresh.Detail(TestCatalog.Id, "en")["current"]!["text"]!.ToString(), Is.EqualTo("External"));
        }

        [Test]
        public void Workspace_ContextIncludesOldSourceAndCandidate_FindsIssuesAndTerms()
        {
            var store = new ProjectStore(_project);
            SetSource(store, "menu.play", "開始する");
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Start", "ai:example@t1");
            Change(MenuFile, file => Current(file)["issues"] = JsonNode.Parse("""
                [{"code":"accuracy","message":"Please verify","severity":"error"}]
                """));
            WriteJson("glossary.json", JsonNode.Parse("""
                {"schemaVersion":1,"terms":[{"source":"開始","locale":"en","policy":"preferred","target":"Launch"}]}
                """)!);
            var workspace = new ReviewWorkspace(_project);
            var detail = workspace.Detail(TestCatalog.Id, "en");
            Assert.That(detail["source"]!.ToString(), Is.EqualTo("開始する"));
            Assert.That(detail["current"]!["source"]!.ToString(), Is.EqualTo("開始"));
            Assert.That(detail["candidate"]!["text"]!.ToString(), Is.EqualTo("Start"));
            Assert.That(detail["terms"]!.ToJsonString(), Does.Contain("Launch"));
            Assert.That(workspace.Page("en", field: "translation", query: "Start")["total"]!.GetValue<int>(), Is.Zero);
            Assert.That(workspace.Page("en")["counts"]!["candidate"], Is.Null);
            foreach (var filter in new[] { "stale", "issues" })
            {
                var rows = workspace.Page("en", status: filter)["rows"]!.AsArray();
                Assert.That(rows.Single()!["id"]!.ToString(), Is.EqualTo(TestCatalog.Id), filter);
            }
            var shop = workspace.Detail(Buy, "en");
            Assert.That(shop["neighbors"]!.ToJsonString(), Does.Contain("shop.purchase_success"));
            Assert.That(shop["args"]![0]!["name"]!.ToString(), Is.EqualTo("count"));
            Assert.That(shop["markup"]!.ToJsonString(), Does.Contain("game:icon"));
        }

        [Test]
        public async Task Workspace_Preview_EnumeratesSelectorsAndUsesRuntimeFormatting()
        {
            var workspace = new ReviewWorkspace(_project);
            var pattern = workspace.Capture(MultiId, "en").Current!;
            var values = new Dictionary<string, string> { ["count"] = "1", ["gender"] = "female" };
            var preview = await workspace.PreviewAsync(MultiId, "en", pattern, values);
            Assert.That(preview["text"]!.ToString(), Is.EqualTo("She obtained exactly one."));
            Assert.That(preview["choices"]!["gender"]!.AsArray().Select(symbol => symbol!.ToString()),
                Is.EquivalentTo(new[] { "female", "male", "other" }));
            Assert.That(preview["choices"]!["count"]!.AsArray().Select(symbol => symbol!.ToString()), Does.Contain("1"));
            var purchase = workspace.Capture(Purchase, "en");
            var untrusted = new Dictionary<string, string> { ["itemName"] = "<script>Bad</script>" };
            var literal = await workspace.PreviewAsync(Purchase, "en", purchase.Current!, untrusted);
            Assert.That(literal["text"]!.ToString(), Is.EqualTo("You obtained <script>Bad</script>!"));
            var confirm = workspace.Capture(Buy, "en");
            var count = new Dictionary<string, string> { ["count"] = "1234" };
            var plural = await workspace.PreviewAsync(Buy, "en", confirm.Current!, count);
            Assert.That(plural["text"]!.ToString(), Is.EqualTo("[confirm] Buy 1,234 items"));
        }

        [Test]
        public void Workspace_DialogueNeighbors_FollowExplicitCrossFileSequence()
        {
            Change(JapaneseMenu, root => root["sequence"] = new JsonArray(Purchase, TestCatalog.Id, Buy));
            var workspace = new ReviewWorkspace(_project);
            var neighbors = workspace.Detail(TestCatalog.Id, "en")["neighbors"]!.AsArray();
            Assert.That(neighbors.Select(row => row!["id"]!.ToString()), Is.EqualTo(new[] { Purchase, Buy }));
        }

        [Test]
        public async Task Workspace_NestedReference_UsesTheSelectedLanguageAndFallback()
        {
            var store = new ProjectStore(_project);
            var id = store.Add("menu.nested", "「{$child}」", JsonNode.Parse("""{"child":{"type":"message"}}""")!.AsObject()).Changes[0].Id;
            var values = new Dictionary<string, string> { ["child"] = "menu.play" };
            var workspace = new ReviewWorkspace(_project);
            var preview = await workspace.PreviewAsync(id, "en", "Choose {$child}", values);
            Assert.That(preview["text"]!.ToString(), Is.EqualTo("Choose Play"));
            Change(MenuFile, root => Entry(root).Remove("current"));
            workspace = new ReviewWorkspace(_project);
            preview = await workspace.PreviewAsync(id, "en", "Choose {$child}", values);
            Assert.That(preview["text"]!.ToString(), Is.EqualTo("Choose 開始"));
        }

        [Test]
        public void Workspace_InvalidInput_ExposesPositionAndDoesNotWriteDraft()
        {
            var workspace = new ReviewWorkspace(_project);
            var before = Hash(System.IO.Path.Combine(_project, MenuFile));
            var exception = Assert.ThrowsAsync<ProjectError>(async () =>
                await workspace.PreviewAsync(TestCatalog.Id, "en", "first\n{", new Dictionary<string, string>()));
            Assert.That(exception!.Code, Is.EqualTo("E-SYNTAX"));
            Assert.That(exception.Diagnostic.Line, Is.EqualTo(2));
            Assert.That(Hash(System.IO.Path.Combine(_project, MenuFile)), Is.EqualTo(before));
        }
    }
}
