using System;
using System.IO;
using System.Text.Json.Nodes;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private void WriteJson(string relative, JsonNode value)
        {
            var path = Path.Combine(_project, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, value.ToJsonString());
        }

        [Test]
        public void Config_PassiveAiMetadata_ValidatesShapeWithoutActivatingAnyProvider()
        {
            Change("loc.json", doc => doc["ai"] = new JsonObject
            {
                ["roles"] = new JsonObject { ["translator"] = "future-model" },
                ["confidentialNamespaces"] = new JsonArray("story")
            });
            Run(0);
            Change("loc.json", doc => doc["ai"]!["roles"] = false);
            Diagnostic(Run(1), "E-SCHEMA");
        }

        [Test]
        public void Index_ContractDocumentation_PreservesExamplesButCatalogExcludesThem()
        {
            Change("messages/shop.json", doc =>
            {
                var arg = doc["messages"]!["buy_confirm"]!["args"]!["count"]!;
                arg["desc"] = "Inventory quantity";
                arg["examples"] = new JsonArray(1, 12);
            });
            Run(0, "build", output: _output);
            var index = OutputJson("index.json")["messages"]!.AsArray();
            var message = System.Linq.Enumerable.Single(index, item => item!["key"]!.ToString() == "shop.buy_confirm")!;
            Assert.That(message["args"]![0]!["desc"]?.ToString(), Is.EqualTo("Inventory quantity"));
            Assert.That(message["args"]![0]!["examples"]![1]!.GetValue<int>(), Is.EqualTo(12));
            Assert.That(File.ReadAllText(Catalog("en")), Does.Not.Contain("Inventory quantity"));
        }

        [Test]
        public void Check_LayoutAndLocation_DoNotInvalidateContextOrApproval()
        {
            OnlyMenu();
            SetState("approved");
            Change("messages/menu.json", file =>
            {
                file["defaults"] = new JsonObject { ["tier"] = "commerce" };
                file["sequence"] = new JsonArray(TestCatalog.Id);
                var message = file["messages"]!["play"]!;
                message["limits"] = new JsonObject { ["maxChars"] = 3, ["maxLines"] = 1 };
                message["screen"] = "title.screen";
                message["screenshots"] = new JsonArray("title.png");
            });
            var report = Run(0, "status", "release");
            Diagnostic(report, "W-LENGTH");
            Assert.That(EnglishStatus(report)["tier"]!.GetValue<string>(), Is.EqualTo("commerce"));
            Assert.That(EnglishStatus(report)["current"]!["needsReview"]!.GetValue<bool>(), Is.False);
            Assert.That(report.ToJsonString(), Does.Not.Contain("W-STALE"));
        }

        [Test]
        public void Status_CharacterEdits_OnlyAffectExplicitReferences()
        {
            OnlyMenu();
            var characters = new JsonObject
            {
                ["schemaVersion"] = 1,
                ["characters"] = new JsonObject
                {
                    ["guide"] = new JsonObject { ["name"] = "Guide", ["desc"] = "Royal" },
                    ["guest"] = new JsonObject { ["name"] = "Guest" }
                }
            };
            WriteJson("context/characters.json", characters);
            Change("messages/menu.json", file => file["messages"]!["play"]!["characters"] = new JsonArray("guide"));
            var first = EnglishStatus(Run(0, "status"))["ctx"]!.GetValue<string>();
            Change("context/characters.json", file => file["characters"]!["guest"]!["name"] = "Guest 2");
            Assert.That(EnglishStatus(Run(0, "status"))["ctx"]!.GetValue<string>(), Is.EqualTo(first));
            Change("context/characters.json", file => file["characters"]!["guide"]!["desc"] = "New voice");
            var response = Run(0, "status");
            Assert.That(EnglishStatus(response)["ctx"]!.GetValue<string>(), Is.Not.EqualTo(first));
            Diagnostic(response, "W-CTX");
            Assert.That(response.ToJsonString(), Does.Not.Contain("W-STALE"));
        }

        [TestCase("references", "E-REF-CYCLE")]
        [TestCase("characters", "E-REF-MISSING")]
        [TestCase("sequence", "E-REF-MISSING")]
        public void Check_InvalidReference_StopsBuild(string field, string code)
        {
            Change("messages/menu.json", root =>
            {
                var message = root["messages"]!["play"]!;
                if (field == "sequence")
                {
                    root["sequence"] = new JsonArray("f62413c0-db83-4b47-831f-102c81c9a657");
                }
                else if (field == "characters")
                {
                    message[field] = new JsonArray("ghost");
                }
                else
                {
                    message[field] = new JsonArray(new JsonObject { ["id"] = TestCatalog.Id, ["key"] = "menu.play" });
                }
            });
            Diagnostic(Run(1), code);
        }

        [Test]
        public void Release_GlossaryStrictIdentifier_CheckedEvenOnApprovedContent()
        {
            OnlyMenu();
            SetState("approved");
            var term = new JsonObject
            {
                ["locale"] = "en",
                ["source"] = "開始",
                ["policy"] = "do-not-translate",
                ["strict"] = true,
                ["scope"] = new JsonArray("menu")
            };
            var glossary = new JsonObject { ["schemaVersion"] = 1, ["terms"] = new JsonArray(term) };
            WriteJson("glossary.json", glossary);
            Diagnostic(Run(1, profile: "release"), "E-TERM-STRICT");
            Diagnostic(Run(0), "W-FALLBACK");
            term["strict"] = false;
            WriteJson("glossary.json", glossary);
            var result = Run(0, profile: "release");
            Diagnostic(result, "W-TERM");
            Assert.That(result.ToJsonString(), Does.Not.Contain("W-CTX"));
        }

        [Test]
        public void Check_WarningWaiver_ExpiresAfterTextChanges()
        {
            OnlyMenu();
            Change(MenuFile, root => Current(root)["text"] = " Play ");
            var first = Run(0, "status");
            Diagnostic(first, "W-SPACE");
            var content = EnglishStatus(first)["current"]!["content"]!.GetValue<string>();
            Change(MenuFile, root => Current(root)["waive"] = new JsonArray(new JsonObject
            {
                ["code"] = "W-SPACE",
                ["reason"] = "Intentional padding",
                ["content"] = content
            }));
            Assert.That(Run(0).ToJsonString(), Does.Not.Contain("W-SPACE"));
            Change(MenuFile, root => Current(root)["text"] = " Edited ");
            Diagnostic(Run(0), "W-SPACE");
        }

        [Test]
        public void Check_ErrorWaiver_IsNotAnApprovalOverride()
        {
            OnlyMenu();
            SetState("approved");
            Change(MenuFile, root => Current(root)["waive"] = new JsonArray(new JsonObject
            {
                ["code"] = "E-ISSUE",
                ["reason"] = "Ignore it",
                ["content"] = "0000000000000000"
            }));
            Diagnostic(Run(1, profile: "release"), "E-SCHEMA");
        }

        [Test]
        public void Check_SourceNumbersAndPunctuation_ProduceNonblockingWarnings()
        {
            OnlyMenu();
            Change("messages/menu.json", root => root["messages"]!["play"]!["text"] = "開始 42！");
            Change(MenuFile, root => Current(root)["text"] = "Play 24");
            var report = Run(0);
            Diagnostic(report, "W-NUMBER");
            Diagnostic(report, "W-PUNCT");
            Change(MenuFile, root => Current(root)["text"] = "開始 42！");
            Diagnostic(Run(0), "W-UNTRANSLATED");
        }
    }
}
