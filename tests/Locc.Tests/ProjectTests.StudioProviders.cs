using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        [Test]
        public async Task Studio_ProviderStatusDuringFileReplacement_RemainsReadableUntilTheNextPlan()
        {
            PrepareAi(false);
            using var server = new ApiProbe();
            ConfigureApi(server, "anthropic");
            using var app = new StudioProbe(LocalInvocation("studio", "--port", "0"));
            var version = (await app.Get("/api/version"))["version"]!.GetValue<long>();
            var config = ReadFile("loc.json");
            File.WriteAllText(Path.Combine(_project, "loc.json"), "{");
            await WaitForVersion(app, version);
            var status = await app.Get("/api/ai");
            Assert.That(status["providers"]!["availability"]!["anthropic"]!.ToString(), Is.EqualTo("ready"));

            config["ai"]!["roles"]!.AsObject().Remove("translator");
            File.WriteAllText(Path.Combine(_project, "loc.json"), config.ToJsonString());
            var plan = await app.Post("/api/ai/plan?provider=anthropic", new { operation = "translate", locale = "en", dryRun = true });
            Assert.That(plan["confirmation"], Is.Null);
            Assert.That(plan["missingModels"]!["anthropic"]!.AsArray().Select(v => v!.ToString()), Does.Contain("translate"));
        }

        [Test]
        public async Task Studio_ReviewWithoutTheRevisionModel_DoesNotOfferConfirmation()
        {
            PrepareAi();
            Invoke(0, "translation", "edit", "menu.play", "--locale", "en", "--text", "Start", "--by", "fixture");
            using var api = new ApiProbe();
            ConfigureApi(api, "chatgpt");
            Change("loc.json", config => config["ai"]!["roles"]!.AsObject().Remove("translator"));
            using var app = new StudioProbe(LocalInvocation("studio", "--port", "0"));
            var plan = await app.Post("/api/ai/plan?provider=chatgpt", new { operation = "review", locale = "en", dryRun = true });
            Assert.That(plan["confirmation"], Is.Null);
            Assert.That(plan["missingModels"]!["chatgpt"]!.AsArray().Select(v => v!.ToString()), Does.Contain("review"));
        }

        [Test]
        public async Task Studio_ApiRelayWithUnqualifiedHostName_RejectsNonLocalConfiguration()
        {
            PrepareAi(false);
            File.WriteAllText(ProviderFile, """{"chatgpt":{"baseUrl":"http://intranet:1234","apiKey":"fixture"}}""");
            using var app = new StudioProbe(LocalInvocation("studio", "--port", "0"));
            var status = await app.Get("/api/ai");
            Assert.That(status["providers"]!["availability"]!["chatgpt"]!.ToString(), Is.EqualTo("E-AI-CONFIG"));
        }

        [Test]
        public async Task Studio_ChangingTasks_PreservesAvailableDraftOnlyTranslation()
        {
            PrepareAi();
            using var server = new ApiProbe();
            ConfigureApi(server, "anthropic");
            Change("loc.json", root => root["ai"]!["roles"]!.AsObject().Remove("reviewer"));
            using var app = new StudioProbe(LocalInvocation("studio", "--port", "0"));
            var lint = await app.Post("/api/ai/plan?provider=anthropic", new { operation = "lint-source", dryRun = true });
            var missing = lint["missingModels"]!["anthropic"]!.AsArray().Select(v => v!.ToString());
            Assert.That(missing, Is.EqualTo(new[] { "review" }));
            var draft = await app.Post("/api/ai/plan?provider=anthropic", new
            {
                operation = "translate",
                locale = "en",
                draftOnly = true,
                dryRun = true
            });
            Assert.That(draft["confirmation"], Is.Not.Null);
            var combined = await app.Post("/api/ai/plan?provider=anthropic", new
            {
                operation = "translate",
                locale = "en",
                draftOnly = false,
                dryRun = true
            });
            Assert.That(combined["confirmation"], Is.Null);
        }

        [TestCase("chatgpt")]
        [TestCase("anthropic")]
        [TestCase("google-ai")]
        [TestCase("openrouter")]
        [TestCase("custom-api")]
        public async Task Studio_NamedApi_KeepsTheKeyLocalAndProtectsTheHumanDraft(string id)
        {
            OnlyMenu();
            using var server = new ApiProbe();
            ConfigureApi(server, id, "fixture");
            using var app = new StudioProbe(LocalInvocation("studio", "--port", "0"));
            var snapshot = await app.Get("/api/ai");
            Assert.That(snapshot["providers"]!["availability"]![id]?.ToString(), Is.EqualTo("ready"));
            Assert.That(snapshot.ToJsonString(), Does.Not.Contain("PRIVATE-TEST").And.Not.Contain(server.Origin));
            Assert.That(snapshot["providers"]!["localRelays"]!.AsArray(), Has.Count.EqualTo(id == "custom-api" ? 0 : 1));
            var request = server.Next();
            var confirmation = await HeadlessPlan(app, id);
            Assert.That(request.IsCompleted, Is.False);
            await app.Post("/api/ai/start", new { confirmation });
            var call = await request;
            ApiProbe.Reply(call, ApiReply(id, ValidTranslation));
            var state = await WaitForJob(app);
            Assert.That(state["report"]!["success"]!.GetValue<bool>(), Is.True, state.ToJsonString());
            Assert.That(state["provider"]!.ToString(), Is.EqualTo(id));
            Assert.That(state["report"]!["activity"]!["provider"]!.ToString(), Is.EqualTo(id));
            Assert.That(state.ToJsonString(), Does.Not.Contain("PRIVATE-TEST").And.Not.Contain(server.Origin));
            var entry = Entry(ReadFile(MenuFile));
            Assert.That(entry["current"]!["origin"]!.ToString(), Is.EqualTo("human:sample"));
            Assert.That(entry["candidate"]!["origin"]!.ToString(), Is.EqualTo($"ai:{id}/fixture@t1"));
            await app.Post("/api/ai/start", new { confirmation }, HttpStatusCode.Conflict);
        }

        [TestCase("apiKey", "PRIVATE-TEST-rotated")]
        [TestCase("model", "changed-model")]
        [TestCase("timeoutSeconds", "11")]
        [TestCase("baseUrl", "http://127.0.0.1:1")]
        public async Task Studio_NamedApiSettingsChanged_RejectsPreviousConfirmation(string field, string value)
        {
            PrepareAi(false);
            using var server = new ApiProbe();
            ConfigureApi(server, "google-ai", "fixture");
            using var app = new StudioProbe(LocalInvocation("studio", "--port", "0"));
            var confirmation = await HeadlessPlan(app, "google-ai");
            var settings = JsonNode.Parse(File.ReadAllText(ProviderFile))!;
            settings["google-ai"]![field] = field == "timeoutSeconds" ? JsonValue.Create(int.Parse(value)) : JsonValue.Create(value);
            File.WriteAllText(ProviderFile, settings.ToJsonString());
            var conflict = await app.Post("/api/ai/start", new { confirmation }, HttpStatusCode.Conflict);
            Assert.That(conflict.ToJsonString(), Does.Not.Contain("PRIVATE-TEST").And.Not.Contain(server.Origin));
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc")), Is.False);
        }

        [TestCase("apiKey", "PRIVATE-TEST-rotated")]
        [TestCase("baseUrl", "http://127.0.0.1:1/v1")]
        public async Task Studio_CustomApiSettingsChanged_RejectsPreviousConfirmation(string field, string value)
        {
            PrepareAi(false);
            using var server = new ApiProbe();
            ConfigureApi(server, "custom-api", "fixture");
            using var app = new StudioProbe(LocalInvocation("studio", "--port", "0"));
            var confirmation = await HeadlessPlan(app, "custom-api");
            var settings = JsonNode.Parse(File.ReadAllText(ProviderFile))!;
            settings["custom-api"]![field] = value;
            File.WriteAllText(ProviderFile, settings.ToJsonString());
            var conflict = await app.Post("/api/ai/start", new { confirmation }, HttpStatusCode.Conflict);
            Assert.That(conflict.ToJsonString(), Does.Not.Contain("PRIVATE-TEST").And.Not.Contain(server.Origin));
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc")), Is.False);
        }

        [Test]
        public async Task Studio_PartialApiRoles_OnlyOffersConfirmationForConfiguredTasks()
        {
            PrepareAi(false);
            Change("loc.json", root => root["ai"]!["roles"] = new JsonObject { ["linter"] = "lint-model" });
            using var server = new ApiProbe();
            ConfigureApi(server, "anthropic");
            using var app = new StudioProbe(LocalInvocation("studio", "--port", "0"));
            var translate = await app.Post("/api/ai/plan?provider=anthropic", new { operation = "translate", locale = "en", dryRun = true });
            Assert.That(translate["confirmation"], Is.Null);
            Assert.That(translate["results"]!.AsArray().Single()!["status"]!.ToString(), Is.EqualTo("planned"));
            var lint = await app.Post("/api/ai/plan?provider=anthropic", new { operation = "lint-source", dryRun = true });
            Assert.That(lint["confirmation"], Is.Not.Null);
            Assert.That(lint.ToJsonString(), Does.Not.Contain("PRIVATE-TEST").And.Not.Contain("lint-model"));
            await app.Post("/api/ai/start", new { confirmation = lint["confirmation"]!.ToString() });
            var request = await server.Next();
            var message = await ApiProbe.Read(request);
            Assert.That(message["model"]!.ToString(), Is.EqualTo("lint-model"));
            ApiProbe.Reply(request, ApiReply("anthropic", SourceWarnings));
            var done = await WaitForJob(app);
            Assert.That(done["report"]!["success"]!.GetValue<bool>(), Is.True);
            var checks = await app.Get("/api/ai/source-checks");
            Assert.That(checks.ToJsonString(), Does.Contain("anthropic").And.Not.Contain("PRIVATE-TEST"));
            Assert.That(Entry(ReadFile(MenuFile))["current"], Is.Null);
        }

        [Test]
        public async Task Studio_ApiCancellation_CancelsTheRequestWithoutProducingADraft()
        {
            PrepareAi(false);
            using var server = new ApiProbe();
            ConfigureApi(server, "openrouter");
            using var app = new StudioProbe(LocalInvocation("studio", "--port", "0"));
            var confirmation = await HeadlessPlan(app, "openrouter");
            await app.Post("/api/ai/start", new { confirmation });
            await server.Next();
            await app.Post("/api/ai/cancel", new { });
            var result = await WaitForJob(app).WaitAsync(TimeSpan.FromSeconds(6));
            Assert.That(result["report"]!["cancelled"]!.GetValue<bool>(), Is.True);
            Assert.That(Entry(ReadFile(MenuFile))["current"], Is.Null);
        }

        [Test]
        public async Task Studio_CustomArgumentsChanged_InvalidatesOnlyTheConfirmedConfiguration()
        {
            PrepareAi(false);
            InstallTools();
            using var app = new StudioProbe(LocalInvocation("studio", "--port", "0"));
            var confirmation = await HeadlessPlan(app, "custom-cli");
            var config = JsonNode.Parse(File.ReadAllText(ProviderFile))!;
            config["custom-cli"]!["args"] = new JsonArray("--other");
            File.WriteAllText(ProviderFile, config.ToJsonString());
            await app.Post("/api/ai/start", new { confirmation }, HttpStatusCode.Conflict);
            Assert.That(Directory.GetFiles(ToolFolder, "*.jsonl"), Is.Empty);
            var next = await HeadlessPlan(app, "custom-cli");
            config["custom-cli"]!["args"] = "bad";
            File.WriteAllText(ProviderFile, config.ToJsonString());
            await app.Post("/api/ai/start", new { confirmation = next }, HttpStatusCode.Conflict);
            var options = (await app.Get("/api/ai"))["providers"]!["availability"]!;
            Assert.That(options["custom-cli"]!.ToString(), Is.EqualTo("E-AI-CONFIG"));
            Assert.That(options["codex"]!.ToString(), Is.EqualTo("ready"));
        }
    }
}
