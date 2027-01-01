using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private const string MenuFile = "translations/en/menu.json";
        private const string ProofApproved = "e20fb14128b24f24";
        private const string ProofChecked = "2bca7a7b12ec9613";
        private const string ProofDraft = "007a03462b463d69";

        private void OnlyMenu()
        {
            foreach (var name in new[] { "test.json", "shop.json" })
            {
                File.Delete(Path.Combine(_project, "messages", name));
                File.Delete(Path.Combine(_project, "translations/en", name));
            }
        }

        private static JsonObject Entry(JsonObject file) => file["entries"]![TestCatalog.Id]!.AsObject();

        private static JsonObject Current(JsonObject file) => Entry(file)["current"]!.AsObject();

        private static JsonNode EnglishStatus(JsonObject response)
        {
            return response["status"]!["messages"]!.AsArray().Single(item => item!["locale"]!.GetValue<string>() == "en")!;
        }

        private void SetState(string state)
        {
            Change(MenuFile, root =>
            {
                var slot = Current(root);
                slot["state"] = state;
                slot["origin"] = state == "approved" ? "human:translator" : "ai:translator@p3";
                if (state != "draft")
                {
                    slot["by"] = "human:reviewer";
                }
                slot["seal"] = state switch
                {
                    "approved" => ProofApproved,
                    "checked" => ProofChecked,
                    _ => ProofDraft
                };
            });
        }

        private void SetTier(string state, bool human = false)
        {
            Change("loc.json", root =>
            {
                var tier = new JsonObject { ["release"] = state };
                if (human)
                {
                    tier["contextChange"] = "human";
                }
                root["tiers"] = new JsonObject { ["ui"] = tier };
            });
        }

        [Test]
        public void Release_DefaultDraft_CannotUseFallbackForRequiredLocale()
        {
            OnlyMenu();
            var report = Run(1, "build", "release", _output);
            Diagnostic(report, "E-TIER-STATE");
            Diagnostic(report, "E-REQUIRED-LOCALE");
            Assert.That(Directory.Exists(_output), Is.False);
            SetState("approved");
            Run(0, "build", "release", _output);
            Assert.That(File.ReadAllText(Catalog("en")), Does.Contain("Play"));
        }

        [Test]
        public void Release_OptionalLocale_UsesOnlyEligibleTextInChain()
        {
            OnlyMenu();
            SetState("approved");
            Change("loc.json", config =>
            {
                config["locales"]!.AsArray().Add("de");
                config["fallbacks"]!["de"] = new JsonArray("en");
            });
            Diagnostic(Run(0, "build", "release", _output), "W-FALLBACK");
            var content = JsonNode.Parse(File.ReadAllBytes(Catalog("de")))!["messages"]![TestCatalog.Id]!;
            Assert.That(content["textLocale"]!.GetValue<string>(), Is.EqualTo("en"));
            Assert.That(content["text"]!.GetValue<string>(), Is.EqualTo("Play"));
        }

        [TestCase("origin", "ai:another")]
        [TestCase("by", "human:other")]
        [TestCase("source", "始める")]
        [TestCase("text", "Modified")]
        [TestCase("state", "checked")]
        [TestCase("rev", "0000000000000000")]
        public void Release_TamperedProof_DowngradesAndProtectsTheSlot(string field, string value)
        {
            OnlyMenu();
            SetState("approved");
            Change(MenuFile, root => Current(root)[field] = value);
            var response = Run(1, "status", "release");
            Diagnostic(response, "E-SEAL");
            var current = EnglishStatus(response)["current"]!;
            Assert.That(current["effectiveState"]!.GetValue<string>(), Is.EqualTo("draft"));
            Assert.That(current["protected"]!.GetValue<bool>(), Is.True);
        }

        [Test]
        public void Status_AiDraft_RequiresAContentProofIncludingOrigin()
        {
            OnlyMenu();
            SetState("draft");
            var initial = EnglishStatus(Run(0, "status"))["current"]!;
            Assert.That(initial["sealValid"]!.GetValue<bool>(), Is.True);
            Assert.That(initial["protected"]!.GetValue<bool>(), Is.False);
            Change(MenuFile, root => Current(root)["text"] = "External edit");
            var modified = Run(0, "status");
            Diagnostic(modified, "E-SEAL");
            Assert.That(EnglishStatus(modified)["current"]!["protected"]!.GetValue<bool>(), Is.True);
            Assert.That(File.ReadAllText(Path.Combine(_project, MenuFile)), Does.Contain(ProofDraft));
        }

        [TestCase(false, 0)]
        [TestCase(true, 1)]
        public void Release_ApprovedContextChange_HonorsTierPolicy(bool human, int exit)
        {
            OnlyMenu();
            SetState("approved");
            SetTier("approved", human);
            Change("messages/menu.json", doc => doc["messages"]!["play"]!["desc"] = "New context");
            var result = Run(exit, "status", "release");
            Diagnostic(result, "W-CTX");
            var current = EnglishStatus(result)["current"]!;
            Assert.That(current["sealValid"]!.GetValue<bool>(), Is.True);
            Assert.That(current["eligible"]!.GetValue<bool>(), Is.EqualTo(!human));
        }

        [Test]
        public void Release_Checked_RequiresTierOptInValidSealAndCurrentContext()
        {
            OnlyMenu();
            SetState("checked");
            Diagnostic(Run(1, profile: "release"), "E-TIER-STATE");
            SetTier("checked");
            Run(0, profile: "release");
            Change("messages/menu.json", doc => doc["messages"]!["play"]!["speaker"] = "Narrator");
            Diagnostic(Run(1, profile: "release"), "W-CTX");
            Change(MenuFile, root => Current(root)["ctx"] = "0000000000000000");
            Diagnostic(Run(1, profile: "release"), "E-SEAL");
        }

        [Test]
        public void Release_ApprovedButStale_ReportsItWithoutInvalidatingTheProof()
        {
            OnlyMenu();
            SetState("approved");
            Change("messages/menu.json", doc => doc["messages"]!["play"]!["text"] = "始める");
            var result = Run(1, "status", "release");
            Diagnostic(result, "W-STALE");
            Assert.That(EnglishStatus(result)["current"]!["sealValid"]!.GetValue<bool>(), Is.True);
            Diagnostic(Run(0), "W-STALE");
        }

        [Test]
        public void Build_ValidCandidate_OnlyDevCanOptIntoExplicitPreview()
        {
            OnlyMenu();
            SetState("approved");
            Change(MenuFile, root =>
            {
                var candidate = Current(root).DeepClone().AsObject();
                candidate["text"] = "Preview";
                candidate["origin"] = "human:editor";
                candidate["state"] = "draft";
                candidate.Remove("seal");
                candidate.Remove("by");
                Entry(root)["candidate"] = candidate;
            });
            Change("loc.json", doc => doc["profiles"] = new JsonObject
            {
                ["dev"] = new JsonObject { ["allowCandidate"] = true }
            });
            Run(0, "build", output: _output);
            Assert.That(File.ReadAllText(Catalog("en")), Does.Contain("Preview"));
            Run(0, "build", "release", _output);
            Assert.That(File.ReadAllText(Catalog("en")), Does.Contain("Play").And.Not.Contain("Preview"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Release_BadCandidate_CannotPoisonCurrent(bool schemaError)
        {
            OnlyMenu();
            SetState("approved");
            Change(MenuFile, root =>
            {
                var candidate = Current(root).DeepClone().AsObject();
                candidate["text"] = "{$ghost}";
                Entry(root)["candidate"] = schemaError ? new JsonObject() : candidate;
            });
            var result = Run(0, "build", "release", _output);
            Assert.That(Diagnostic(result, schemaError ? "E-SCHEMA" : "E-ARG-UNKNOWN")["slot"]!.GetValue<string>(),
                Is.EqualTo("candidate"));
            Assert.That(File.ReadAllText(Catalog("en")), Does.Contain("Play"));
        }

        [Test]
        public void Release_BlockingIssue_PreventsPublicationEvenWithApproval()
        {
            OnlyMenu();
            SetState("approved");
            Change(MenuFile, root => Current(root)["issues"] = new JsonArray(new JsonObject
            {
                ["code"] = "meaning",
                ["severity"] = "error",
                ["message"] = "Unresolved issue"
            }));
            Diagnostic(Run(1, profile: "release"), "E-ISSUE");
            Diagnostic(Run(0), "E-ISSUE");
        }

        [TestCase("allowCandidate", true)]
        [TestCase("useStale", true)]
        public void Check_UnsafeReleaseSettings_FailClosed(string option, bool value)
        {
            Change("loc.json", root => root["profiles"] = new JsonObject
            {
                ["release"] = new JsonObject { [option] = value }
            });
            Diagnostic(Run(1, profile: "release"), "E-SCHEMA");
        }

        [Test]
        public void Check_PaidTier_CannotBeRelaxedToChecked()
        {
            Change("loc.json", root => root["tiers"] = new JsonObject
            {
                ["commerce"] = new JsonObject { ["release"] = "checked" }
            });
            Diagnostic(Run(1), "E-SCHEMA");
        }

        [Test]
        public void Check_ChangedContract_PrecedesProofAndStalenessErrors()
        {
            OnlyMenu();
            SetState("approved");
            Change(MenuFile, root =>
            {
                Current(root)["text"] = "{$removed}";
                Current(root)["rev"] = "0000000000000000";
            });
            var report = Run(1, profile: "release");
            var error = Diagnostic(report, "E-ARG-UNKNOWN");
            Assert.That(error["severity"]!.GetValue<string>(), Is.EqualTo("error"));
            Assert.That(report.ToJsonString(), Does.Not.Contain("E-SEAL"));
        }
    }
}
