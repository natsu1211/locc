using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private const string PlaySource = "/api/source/" + TestCatalog.Id;

        [Test]
        public async Task Studio_EmptyProject_CreatesFirstMessageWithExactExamples()
        {
            _project = Path.Combine(_root, "new");
            Invoke(0, "project", "init", "--source", "ja", "--targets", "en");
            using var app = LaunchStudio();
            var page = await app.Get("/api/page");
            Assert.That(page["total"]!.GetValue<int>(), Is.Zero);
            var result = await app.Post("/api/source", new
            {
                edit = (string?)null,
                key = "home.lives",
                text = "残り{$n :integer}回",
                desc = "Retry count",
                args = new { n = new { type = "int", examples = new[] { "-9223372036854775808", "9223372036854775807" } } }
            });
            var id = result["id"]!.ToString();
            var disk = GetSource(id);
            Assert.That(disk["message"]!["args"]!["n"]!["examples"]![1]!.GetValue<long>(), Is.EqualTo(long.MaxValue));
            var opened = await app.Get("/api/source/" + id);
            Assert.That(opened["args"]!["n"]!["examples"]![0]!.GetValue<string>(), Is.EqualTo("-9223372036854775808"));
            Assert.That(opened["desc"]!.ToString(), Is.EqualTo("Retry count"));
            Assert.That(opened.ContainsKey("file"), Is.False);
            Assert.That((await app.Get("/api/page"))["total"]!.GetValue<int>(), Is.EqualTo(1));
        }

        [Test]
        public async Task Studio_SourceRename_PreservesMetadataAndInvalidatesOutstandingApproval()
        {
            Change(JapaneseMenu, file => file["messages"]!["play"]!["screen"] = "start");
            using var app = LaunchStudio();
            var before = Hash(Path.Combine(_project, MenuFile));
            var review = await app.Get(PlayDetail);
            var source = await app.Get(PlaySource);
            var result = await app.Post("/api/source", new
            {
                edit = source["edit"]!.ToString(),
                key = "start.begin",
                text = "開始 {$player}",
                desc = "Button",
                args = new { player = new { type = "string", usage = "required", desc = "Player name" } }
            });
            Assert.That(result["id"]!.ToString(), Is.EqualTo(TestCatalog.Id));
            var disk = GetSource(TestCatalog.Id);
            Assert.That(disk["key"]!.ToString(), Is.EqualTo("start.begin"));
            Assert.That(disk["message"]!["screen"]!.ToString(), Is.EqualTo("start"));
            var conflict = await app.Post("/api/write", new
            {
                action = "approve",
                edit = review["edit"]!.ToString()
            }, HttpStatusCode.Conflict);
            Assert.That(conflict["latest"]!["source"]!.ToString(), Is.EqualTo("開始 {$player}"));
            Assert.That(Hash(Path.Combine(_project, MenuFile)), Is.EqualTo(before));
        }

        [Test]
        public async Task Studio_SourceConflict_FollowsExternalMoveByUuidAndKeepsNewOccupant()
        {
            using var app = LaunchStudio();
            var source = await app.Get(PlaySource);
            Invoke(0, "message", "move", "menu.play", "menu.start");
            Invoke(0, "message", "add", "menu.play", "--text", "別のボタン");
            var conflict = await app.Post("/api/source", new
            {
                edit = source["edit"]!.ToString(),
                key = "menu.play",
                text = "変更",
                desc = "",
                args = new { }
            }, HttpStatusCode.Conflict);
            Assert.That(conflict["latest"]!["key"]!.ToString(), Is.EqualTo("menu.start"));
            Assert.That(conflict["latest"]!["edit"]!.ToString(), Is.Not.EqualTo(source["edit"]!.ToString()));
            Assert.That(GetSource("menu.play")["message"]!["text"]!.ToString(), Is.EqualTo("別のボタン"));
        }

        [Test]
        public async Task Studio_SourceValidation_ReportsPositionAndAllowsRetryWithSameToken()
        {
            using var app = LaunchStudio();
            var edit = (await app.Get(PlaySource))["edit"]!.ToString();
            var invalid = await app.Post("/api/source", new
            {
                edit,
                key = "menu.play",
                text = "開始\n{",
                desc = "",
                args = new { }
            }, HttpStatusCode.UnprocessableEntity);
            Assert.That(invalid["diagnostic"]!["line"]!.GetValue<int>(), Is.EqualTo(2));
            var overflow = await app.Post("/api/source", new
            {
                edit,
                key = "menu.play",
                text = "{$n :integer}",
                desc = "",
                args = new { n = new { type = "int", examples = new[] { "9223372036854775808" } } }
            }, HttpStatusCode.UnprocessableEntity);
            Assert.That(overflow["diagnostic"]!["code"]!.ToString(), Is.EqualTo("E-SCHEMA"));
            await app.Post("/api/source", new { edit, key = "menu.play", text = "遊ぶ", desc = "", args = new { } });
            Assert.That(GetSource(TestCatalog.Id)["message"]!["text"]!.ToString(), Is.EqualTo("遊ぶ"));
        }

        [Test]
        public async Task Studio_SourceBoundary_RejectsForeignFieldsAndReviewTokens()
        {
            using var app = LaunchStudio();
            var before = Hash(Path.Combine(_project, JapaneseMenu));
            using var message = new HttpRequestMessage(HttpMethod.Post, "/api/source")
            {
                Content = JsonContent.Create(new
                {
                    edit = (string?)null,
                    key = "menu.inject",
                    text = "Injected",
                    desc = "",
                    args = new { },
                    project = _root,
                    command = "clean",
                    id = Guid.NewGuid()
                })
            };
            message.Headers.Add("Origin", app.Origin);
            using var response = await app.Client.SendAsync(message);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            var edit = (await app.Get(PlayDetail))["edit"]!.ToString();
            await app.Post("/api/source", new { edit, key = "menu.inject", text = "Injected", desc = "", args = new { } },
                HttpStatusCode.Conflict);
            Assert.That(Hash(Path.Combine(_project, JapaneseMenu)), Is.EqualTo(before));
        }

        [Test]
        public async Task Studio_GeneratedSource_ExposesNoWriteToken()
        {
            Change(JapaneseMenu, file => file["generated"] = true);
            using var app = LaunchStudio();
            var source = await app.Get(PlaySource);
            Assert.That(source["generated"]!.GetValue<bool>(), Is.True);
            Assert.That(source["edit"], Is.Null);
            Assert.That(source["text"]!.ToString(), Is.EqualTo("開始"));
        }
    }
}
