using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private StudioProbe LaunchStudio(ApiProbe? server = null)
        {
            // Settings without these entries would find a real CLI through PATH.
            var absent = Path.Combine(_root, "absent-tool");
            File.WriteAllText(ProviderFile, new JsonObject
            {
                ["codex"] = new JsonObject { ["executable"] = absent },
                ["claude-code"] = new JsonObject { ["executable"] = absent },
                ["custom-api"] = new JsonObject { ["baseUrl"] = (server?.Origin ?? "http://127.0.0.1:1") + "/v1" }
            }.ToJsonString());
            var info = Invocation("studio", "--port", "0");
            info.Environment["LOCC_AI_CONFIG"] = ProviderFile;
            return new StudioProbe(info);
        }

        private const string PlayDetail = "/api/message/" + TestCatalog.Id + "?locale=en";

        [Test]
        public async Task Studio_MessageLinkAndSearch_ResolveInTheCurrentProject()
        {
            using var app = LaunchStudio();
            var page = await app.Get("/api/page?limit=1&focus=" + MultiId);
            Assert.That(page["offset"]!.GetValue<int>(), Is.EqualTo(4));
            Assert.That(page["rows"]![0]!["id"]!.ToString(), Is.EqualTo(MultiId));
            var found = await app.Get("/api/page?field=source&query=Play");
            Assert.That(found["total"]!.GetValue<int>(), Is.Zero);
            using var stale = await app.Client.GetAsync("/api/page?focus=" + Guid.NewGuid());
            Assert.That(stale.StatusCode, Is.EqualTo(HttpStatusCode.UnprocessableEntity));
            using var bad = await app.Client.GetAsync("/api/page?field=typo");
            Assert.That(bad.StatusCode, Is.EqualTo(HttpStatusCode.UnprocessableEntity));
        }

        [Test]
        public async Task Studio_OnlySameOriginWithCurrentTokenMayReadAndWrite()
        {
            using var app = LaunchStudio();
            using var outsider = new HttpClient { BaseAddress = app.Client.BaseAddress };
            var html = await outsider.GetStringAsync("/");
            Assert.That(html, Does.Not.Contain(app.Token).And.Not.Contain(_project));
            Assert.That(app.Token.Length, Is.GreaterThanOrEqualTo(32));
            Assert.That((await outsider.GetAsync("/api/page")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            var page = await app.Get("/api/page?limit=2");
            Assert.That(page["rows"]!.AsArray(), Has.Count.EqualTo(2));
            Assert.That(page.ToJsonString(), Does.Not.Contain(_project));
            var wrongHost = new HttpRequestMessage(HttpMethod.Get, "/api/page");
            wrongHost.Headers.Host = "example.invalid";
            Assert.That((await app.Client.SendAsync(wrongHost)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            using var crossSite = new HttpRequestMessage(HttpMethod.Post, "/api/write") { Content = JsonContent.Create(new { }) };
            crossSite.Headers.Add("Origin", "https://example.invalid");
            Assert.That((await app.Client.SendAsync(crossSite)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            var missingOrigin = await app.Client.PostAsJsonAsync("/api/write", new { });
            Assert.That(missingOrigin.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            using var other = LaunchStudio();
            Assert.That(other.Token, Is.Not.EqualTo(app.Token));
            using var stale = new HttpRequestMessage(HttpMethod.Get, "/api/page");
            stale.Headers.Add("X-Locc-Session", other.Token);
            Assert.That((await app.Client.SendAsync(stale)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        }

        [Test]
        public async Task Studio_EditPreviewAndApprove_UsesOriginalVersionAndProducesRelease()
        {
            OnlyMenu();
            using var app = LaunchStudio();
            var detail = await app.Get(PlayDetail);
            var error = await app.Post("/api/preview", new { id = TestCatalog.Id, locale = "en", text = "Line\n{", values = new { } },
                HttpStatusCode.UnprocessableEntity);
            Assert.That(error["diagnostic"]!["line"]!.GetValue<int>(), Is.EqualTo(2));
            var preview = await app.Post("/api/preview", new { id = TestCatalog.Id, locale = "en", text = "Launch", values = new { } });
            Assert.That(preview["text"]!.ToString(), Is.EqualTo("Launch"));
            Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo("Play"));
            await app.Post("/api/write", new { action = "save", edit = detail["edit"]!.ToString(), text = "Launch" });
            var saved = await app.Get(PlayDetail);
            Assert.That(saved["current"]!["state"]!.ToString(), Is.EqualTo("draft"));
            await app.Post("/api/write", new { action = "approve", edit = saved["edit"]!.ToString() });
            Run(0, profile: "release");
            Assert.That((await app.Get(PlayDetail))["current"]!["text"]!.ToString(), Is.EqualTo("Launch"));
        }

        [Test]
        public async Task Studio_ExternalChange_RefreshesVersionAndRefusesOldForm()
        {
            using var app = LaunchStudio();
            var item = await app.Get(PlayDetail);
            var version = item["version"]!.GetValue<long>();
            Change(MenuFile, file => Current(file)["text"] = "Outside Studio");
            await WaitForVersion(app, version);
            var response = await app.Post("/api/write", new
            {
                action = "save",
                edit = item["edit"]!.ToString(),
                text = "My buffer"
            }, HttpStatusCode.Conflict);
            Assert.That(response["diagnostic"]!["code"]!.ToString(), Is.EqualTo("E-CONFLICT"));
            Assert.That(response["latest"]!["current"]!["text"]!.ToString(), Is.EqualTo("Outside Studio"));
            Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo("Outside Studio"));
            var page = await app.Get("/api/page?locale=en&query=Outside");
            Assert.That(page["total"]!.GetValue<int>(), Is.EqualTo(1));
        }

        private static async Task WaitForVersion(StudioProbe app, long version)
        {
            for (var i = 0; i < 60; i++)
            {
                var next = await app.Get("/api/version");
                if (next["version"]!.GetValue<long>() != version)
                {
                    return;
                }
                await Task.Delay(50);
            }
            Assert.Fail("The external file change was not observed.");
        }

        [Test]
        public async Task Studio_JsonExport_DownloadsTheSavedFileOrTheWholeProjectAsAttachments()
        {
            OnlyMenu();
            File.WriteAllText(Path.Combine(_project, "providers.json"), "private");
            using var app = LaunchStudio();
            var list = await app.Get("/api/export/files");
            var names = new[] { "loc.json", "messages/menu.json", MenuFile };
            Assert.That(list["files"]!.AsArray().Select(path => path!.ToString()), Is.EquivalentTo(names));
            Change(MenuFile, data => Entry(data)["comment"] = "最新");
            var bytes = File.ReadAllBytes(Path.Combine(_project, MenuFile));
            using var file = await app.Client.GetAsync("/api/export/json?file=translations%2Fen%2Fmenu.json");
            Assert.That(file.Content.Headers.ContentType!.MediaType, Is.EqualTo("application/json"));
            Assert.That(file.Content.Headers.ContentDisposition!.DispositionType, Is.EqualTo("attachment"));
            Assert.That(file.Content.Headers.ContentDisposition.FileNameStar, Is.EqualTo("menu.json"));
            Assert.That(await file.Content.ReadAsByteArrayAsync(), Is.EqualTo(bytes));
            using var bundle = await app.Client.GetAsync("/api/export/zip");
            Assert.That(bundle.Content.Headers.ContentType!.MediaType, Is.EqualTo("application/zip"));
            Assert.That(bundle.Content.Headers.ContentDisposition!.FileNameStar, Is.EqualTo("locc-project.zip"));
            using var zip = new ZipArchive(await bundle.Content.ReadAsStreamAsync());
            Assert.That(zip.Entries.Select(entry => entry.FullName), Is.EquivalentTo(names));
            using var content = new MemoryStream();
            await zip.GetEntry(MenuFile)!.Open().CopyToAsync(content);
            Assert.That(content.ToArray(), Is.EqualTo(bytes));
        }

        [Test]
        public async Task Studio_JsonExport_RequiresASessionAndAnExactProjectFile()
        {
            File.WriteAllText(Path.Combine(_project, "providers.json"), "private");
            using var app = LaunchStudio();
            using var outsider = new HttpClient { BaseAddress = app.Client.BaseAddress };
            foreach (var url in new[] { "/api/export/files", "/api/export/json?file=loc.json", "/api/export/zip" })
            {
                using var denied = await outsider.GetAsync(url);
                Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            }
            foreach (var path in new[] { "providers.json", "messages/../loc.json", "messages/missing.json",
                ".loc/run.json", Path.Combine(_project, MenuFile), "" })
            {
                using var response = await app.Client.GetAsync("/api/export/json?file=" + Uri.EscapeDataString(path));
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.UnprocessableEntity), path);
                Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("E-REF-MISSING").And.Not.Contain(_project));
            }
            using var missing = await app.Client.GetAsync("/api/export/json");
            Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task Studio_JsonImport_RejectsWorkbookBytesAndKeepsTheProjectUntouched()
        {
            using var app = LaunchStudio();
            var before = Hash(Path.Combine(_project, MenuFile));
            using var response = await app.Client.GetAsync("/api/export?locale=en");
            Assert.That(response.Content.Headers.ContentType!.MediaType, Does.Contain("spreadsheetml"));
            var bytes = await response.Content.ReadAsByteArrayAsync();
            await UploadImport(app, bytes, expected: HttpStatusCode.UnprocessableEntity);
            Assert.That(Hash(Path.Combine(_project, MenuFile)), Is.EqualTo(before));
        }

        [Test]
        public async Task Studio_SelectedWorkbook_RequiresSameOriginAndExportsExactlyThoseRows()
        {
            using var app = LaunchStudio();
            var ids = new[] { Purchase, TestCatalog.Id };
            using var unexpected = await app.Client.PostAsJsonAsync("/api/export?locale=en", ids);
            Assert.That(unexpected.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            using var message = new HttpRequestMessage(HttpMethod.Post, "/api/export?locale=en")
            {
                Content = JsonContent.Create(ids)
            };
            message.Headers.Add("Origin", app.Origin);
            using var response = await app.Client.SendAsync(message);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var bytes = await response.Content.ReadAsByteArrayAsync();
            var preview = Locc.Tooling.WorkbookExchange.Import(_project, "en", bytes, "reviewer", true);
            Assert.That(preview.Unchanged, Is.EqualTo(2));
            var error = await app.Post("/api/export?locale=en", new[] { Purchase, Guid.NewGuid().ToString() },
                HttpStatusCode.UnprocessableEntity);
            Assert.That(error["diagnostic"]!["code"]!.ToString(), Is.EqualTo("E-REF-MISSING"));
        }

        [Test]
        public async Task Studio_WorkbookScope_CanSplitLargeProjectsByNamespace()
        {
            using var app = LaunchStudio();
            var workbook = await app.Client.GetByteArrayAsync("/api/export?locale=en&group=menu");
            var preview = Locc.Tooling.WorkbookExchange.Import(_project, "en", workbook, "reviewer", true);
            Assert.That(preview.Unchanged, Is.EqualTo(1));
        }

        [Test]
        public async Task Studio_AiScopePreview_RequiresDryRunAndNeverWrites()
        {
            PrepareAi();
            using var app = LaunchStudio();
            await app.Post("/api/ai/plan?provider=custom-api", new { operation = "translate", locale = "en" }, HttpStatusCode.BadRequest);
            var result = await app.Post("/api/ai/plan?provider=custom-api", new { operation = "translate", locale = "en", dryRun = true });
            Assert.That(result["results"]!.AsArray().Single()!["status"]!.ToString(), Is.EqualTo("planned"));
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc")), Is.False);
        }

        [Test]
        public async Task Studio_AiPlan_RequiresANamedProvider()
        {
            PrepareAi();
            using var app = LaunchStudio();
            var status = await app.Get("/api/ai");
            Assert.That(status["providers"]!.AsObject().ContainsKey("configured"), Is.False);
            var result = await app.Post("/api/ai/plan", new { operation = "translate", locale = "en", dryRun = true },
                HttpStatusCode.BadRequest);
            Assert.That(result["diagnostic"]!["code"]!.ToString(), Is.EqualTo("E-USAGE"));
        }

        [Test]
        public async Task Studio_RemovedProviderInHistory_RemainsReadable()
        {
            PrepareAi();
            var report = await new AiPipeline(_project, new ScriptedProvider(_ => ValidTranslation)).RunAsync(Drafts());
            var store = new ProjectStore(_project);
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Begin", "ai:copilot-cli/writing@t1");
            var file = Path.Combine(_project, ".loc", "runs", "ai-" + report.Activity!.Id + ".json");
            var saved = JsonNode.Parse(File.ReadAllText(file))!;
            saved["report"]!["activity"]!["provider"] = "copilot-cli";
            File.WriteAllText(file, saved.ToJsonString());
            Invoke(0, "translation", "approve", "menu.play", "--locale", "en", "--by", "reviewer");
            using var app = LaunchStudio();
            var message = await app.Get(PlayDetail);
            Assert.That(message["state"]!.ToString(), Is.EqualTo("approved"));
            Assert.That(Current(ReadFile(MenuFile))["origin"]!.ToString(), Is.EqualTo("ai:copilot-cli/writing@t1"));
            var history = await app.Get("/api/ai/history");
            Assert.That(history["runs"]!.AsArray().Single()!["provider"]!.ToString(), Is.EqualTo("copilot-cli"));
        }

        [Test]
        public async Task Studio_AiProviderOptions_KeepUnavailableIntegrationsPreviewOnly()
        {
            var info = Invocation("studio", "--port", "0");
            info.Environment["LOCC_AI_CONFIG"] = ProviderFile;
            using var app = new StudioProbe(info);
            var status = await app.Get("/api/ai");
            Assert.That(status["providers"], Is.Not.Null);
            var providers = status["providers"]!.AsObject();
            var commands = providers["headless"]!.AsObject();
            var services = providers["api"]!.AsObject();
            Assert.That(commands.Select(pair => pair.Key), Is.EquivalentTo(new[] { "codex", "claude-code", "custom-cli" }));
            Assert.That(services.Select(pair => pair.Key), Is.EquivalentTo(new[] { "chatgpt", "anthropic", "google-ai", "openrouter", "custom-api" }));
            var request = new { operation = "translate", locale = "en", dryRun = true, ids = new[] { TestCatalog.Id } };
            foreach (var option in commands.Concat(services))
            {
                var plan = await app.Post("/api/ai/plan?provider=" + option.Key, request);
                Assert.That(plan["results"]!.AsArray().Single()!["key"]!.ToString(), Is.EqualTo("menu.play"));
                Assert.That(plan["confirmation"], Is.Null, option.Key);
            }
            foreach (var id in new[] { "other", "configured", "" })
            {
                await app.Post("/api/ai/plan?provider=" + id, request, HttpStatusCode.BadRequest);
            }
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc")), Is.False);
        }
    }
}
