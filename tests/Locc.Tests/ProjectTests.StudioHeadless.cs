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
        private static async Task<string> HeadlessPlan(StudioProbe app, string provider)
        {
            var result = await app.Post("/api/ai/plan?provider=" + provider, new
            {
                operation = "translate",
                locale = "en",
                ids = new[] { TestCatalog.Id },
                dryRun = true
            });
            Assert.That(result["confirmation"], Is.Not.Null);
            return result["confirmation"]!.ToString();
        }

        [TestCase("codex", "codex", "Play", false)]
        [TestCase("codex", "codex", "Play", true)]
        [TestCase("claude-code", "claude", "Start", false)]
        [TestCase("claude-code", "claude", "Start", true)]
        [TestCase("custom-cli", "local tool", "Play", false)]
        public async Task Studio_HeadlessSelection_UsesOnlyTheConfirmedTool(string provider, string program, string expected,
            bool reviewEnabled)
        {
            OnlyMenu();
            if (reviewEnabled)
            {
                EnableReview();
            }
            InstallTools();
            using var app = new StudioProbe(LocalInvocation("studio", "--port", "0"));
            var snapshot = await app.Get("/api/ai");
            var choices = snapshot["providers"]!;
            Assert.That(choices["availability"]?[provider]?.ToString(), Is.EqualTo("ready"));
            Assert.That(snapshot.ToJsonString(), Does.Not.Contain(ToolFolder).And.Not.Contain("PRIVATE-TEST"));
            var confirmation = await HeadlessPlan(app, provider);
            Assert.That(Directory.GetFiles(ToolFolder, "*.jsonl"), Is.Empty, "No probes during preview.");
            using var forged = new HttpRequestMessage(HttpMethod.Post, "/api/ai/start")
            {
                Content = JsonContent.Create(new { confirmation, provider = "custom-api" })
            };
            forged.Headers.Add("Origin", app.Origin);
            using var rejected = await app.Client.SendAsync(forged);
            Assert.That(rejected.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            await app.Post("/api/ai/start", new { confirmation });
            var done = await WaitForJob(app);
            Assert.That(done["report"]!["success"]!.GetValue<bool>(), Is.True, done.ToJsonString());
            Assert.That(done.ToJsonString(), Does.Not.Contain(ToolFolder).And.Not.Contain("DO-NOT-PERSIST"));
            Assert.That(Invocations(program), Has.Length.EqualTo(reviewEnabled ? 2 : 1));
            var entry = Entry(ReadFile(MenuFile));
            Assert.That(entry["current"]!["origin"]!.ToString(), Is.EqualTo("human:sample"));
            Assert.That(entry["candidate"]!["text"]!.ToString(), Is.EqualTo(expected));
            Assert.That(entry["candidate"]!["state"]!.ToString(), Is.EqualTo(reviewEnabled ? "checked" : "draft"));
            await app.Post("/api/ai/start", new { confirmation }, HttpStatusCode.Conflict);
        }

        [Test]
        public async Task Studio_HeadlessSettingsChange_RequiresNewConfirmationWithoutRunningAnyTool()
        {
            PrepareAi();
            InstallTools();
            using var app = new StudioProbe(LocalInvocation("studio", "--port", "0"));
            var first = await HeadlessPlan(app, "codex");
            var settings = JsonNode.Parse(File.ReadAllText(ProviderFile))!;
            settings["codex"]!["model"] = "changed";
            File.WriteAllText(ProviderFile, settings.ToJsonString());
            await app.Post("/api/ai/start", new { confirmation = first }, HttpStatusCode.Conflict);
            var second = await HeadlessPlan(app, "claude-code");
            File.Delete(Path.Combine(ToolFolder, "claude"));
            await app.Post("/api/ai/start", new { confirmation = second }, HttpStatusCode.Conflict);
            var status = await app.Get("/api/ai");
            Assert.That(status["providers"]!["availability"]!["claude-code"]!.ToString(), Is.EqualTo("E-AI-TOOL"));
            Assert.That(Directory.GetFiles(ToolFolder, "*.jsonl"), Is.Empty);
            Assert.That(Entry(ReadFile(MenuFile))["current"], Is.Null);
        }

        [TestCase("codex")]
        [TestCase("claude-code")]
        [TestCase("custom-cli")]
        public async Task Studio_HeadlessCancel_TerminatesTheProcessTreeAndDoesNotSave(string provider)
        {
            PrepareAi();
            InstallTools("timeout", 30);
            using var app = new StudioProbe(LocalInvocation("studio", "--port", "0"));
            var confirmation = await HeadlessPlan(app, provider);
            await app.Post("/api/ai/start", new { confirmation });
            Assert.That(() => File.Exists(Path.Combine(ToolFolder, "child")), Is.True.After(6000, 50));
            await app.Post("/api/ai/cancel", new { });
            var state = await WaitForJob(app).WaitAsync(TimeSpan.FromSeconds(6));
            Assert.That(state["report"]!["cancelled"]!.GetValue<bool>(), Is.True);
            Assert.That(Entry(ReadFile(MenuFile))["current"], Is.Null);
            AssertToolChildExited();
        }
    }
}
