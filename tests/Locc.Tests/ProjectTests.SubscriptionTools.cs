using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        [TestCase("codex")]
        [TestCase("claude-code")]
        public async Task SubscriptionTools_NullUsage_PreservesTheDraftAndConsumesTheReservation(string id)
        {
            PrepareAi();
            InstallTools("null-usage");
            var result = await RunTool(1, "ai", "translate", "--provider", id, "--locale", "en", "--output-budget", "4096");
            Diagnostic(result, "E-AI-BUDGET");
            Assert.That(result["run"]!["calls"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(result["run"]!["outputTokens"]!.GetValue<int>(), Is.Zero);
            Assert.That(Current(ReadFile(MenuFile))["state"]!.ToString(), Is.EqualTo("draft"));
        }

        [TestCase("codex", "codex")]
        [TestCase("claude-code", "claude")]
        public async Task SubscriptionTools_MessageBecomesConfidentialDuringLogin_DoesNotDispatch(string id, string file)
        {
            PrepareAi(false);
            InstallTools("login-wait", 15);
            var run = RunTool(1, "ai", "translate", "--locale", "en", "--provider", id);
            try
            {
                Assert.That(() => File.Exists(Path.Combine(ToolFolder, "waiting")), Is.True.After(8000, 50));
                Change("loc.json", config => config["ai"]!["confidentialNamespaces"] = new JsonArray("menu"));
            }
            finally
            {
                File.WriteAllText(Path.Combine(ToolFolder, "continue"), "");
            }
            var result = await run;
            Diagnostic(result, "E-CONFLICT");
            Assert.That(Invocations(file), Is.Empty);
            Assert.That(File.Exists(Path.Combine(ToolFolder, file + ".prompt")), Is.False);
            Assert.That(Entry(ReadFile(MenuFile))["current"], Is.Null);
        }
    }
}
