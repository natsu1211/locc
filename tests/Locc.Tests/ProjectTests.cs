using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private string _root = "";
        private string _project = "";
        private string _output = "";

        [SetUp]
        public void SetUp()
        {
            _root = Directory.CreateTempSubdirectory("locc tests ").FullName;
            _project = Path.Combine(_root, "source project");
            _output = Path.Combine(_root, "generated");
            var sample = Path.Combine(Workspace.Root, "samples/LocalizationData");
            foreach (var file in Directory.GetFiles(sample, "*.json", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(sample, file);
                // Using the sample locally leaves an ignored AI cache there.
                if (relative.StartsWith(".loc" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                {
                    continue;
                }
                var destination = Path.Combine(_project, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination);
            }
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(_root, true);
        }

        private JsonObject Run(int expected, string command = "check", string profile = "dev",
            string? output = null, params string[] extra)
        {
            var arguments = new System.Collections.Generic.List<string> { command, "--profile", profile };
            if (output != null)
            {
                arguments.Add("--out");
                arguments.Add(output);
            }
            arguments.AddRange(extra);
            return Invoke(expected, arguments.ToArray());
        }

        private static string CliAssembly()
        {
            var configuration = new DirectoryInfo(TestContext.CurrentContext.TestDirectory).Parent!.Name;
            return Path.Combine(Workspace.Root, "src/Locc.Cli/bin", configuration, "net10.0/locc.dll");
        }

        private ProcessStartInfo Invocation(params string[] arguments)
        {
            var info = new ProcessStartInfo("dotnet")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = _root,
                UseShellExecute = false
            };
            info.ArgumentList.Add(CliAssembly());
            var path = arguments[0] is "project" or "message" or "translation" or "ai" ? 2 : 1;
            foreach (var argument in arguments[..path].Append("--project").Append(_project).Concat(arguments[path..]))
            {
                info.ArgumentList.Add(argument);
            }
            return info;
        }

        private JsonObject Invoke(int expected, params string[] arguments)
        {
            return InvokeWithInput(expected, null, arguments);
        }

        private JsonObject InvokeWithInput(int expected, string? input, params string[] arguments)
        {
            var info = Invocation(arguments);
            info.RedirectStandardInput = input != null;
            if (input != null)
            {
                info.StandardInputEncoding = new System.Text.UTF8Encoding(false);
            }
            using var process = Process.Start(info)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (input != null)
            {
                process.StandardInput.Write(input);
                process.StandardInput.Close();
            }
            if (!process.WaitForExit(15000))
            {
                process.Kill(true);
                Assert.Fail("CLI timed out.");
            }
            var json = stdout.GetAwaiter().GetResult();
            Assert.That(process.ExitCode, Is.EqualTo(expected), json + stderr.GetAwaiter().GetResult());
            Assert.That(json, Does.Not.Contain(_root));
            var report = JsonNode.Parse(json)!.AsObject();
            Assert.That(report["success"]!.GetValue<bool>(), Is.EqualTo(expected == 0));
            return report;
        }

        private void Change(string path, Action<JsonObject> edit)
        {
            var file = Path.Combine(_project, path);
            var node = JsonNode.Parse(File.ReadAllBytes(file))!.AsObject();
            edit(node);
            File.WriteAllText(file, node.ToJsonString());
        }

        private static JsonNode Diagnostic(JsonObject report, string code)
        {
            var items = report["diagnostics"]!.AsArray();
            var match = items.FirstOrDefault(d => d!["code"]!.GetValue<string>() == code);
            Assert.That(match, Is.Not.Null, report.ToJsonString());
            return match!;
        }

        private string Catalog(string locale) => Path.Combine(_output, "catalogs", locale, "common.json");

        [Test]
        public async Task Build_FiveMessages_AreUsableInBothLanguages()
        {
            var report = Run(0, "build", output: _output);
            Assert.That(report["diagnostics"]!.AsArray(), Is.Empty);
            var source = new TestCatalog();
            foreach (var locale in new[] { "en", "ja" })
            {
                source.Set(locale, File.ReadAllBytes(Catalog(locale)));
            }
            var localizer = new Localizer(source);
            var id = new MessageId(Guid.Parse(TestCatalog.Id));
            var one = new LocArgs(new LocArg("count", 1));
            var many = new LocArgs(new LocArg("count", 1234));
            var player = new LocArgs(new LocArg("itemName", "<test>"));
            var selection = new LocArgs(new LocArg("gender", "female"), new LocArg("count", 1));

            await localizer.LoadAsync("en");
            Assert.That(localizer.Format(new LocText(id, "menu.play")), Is.EqualTo("Play"));
            Assert.That(localizer.Format("shop.buy_confirm", one), Is.EqualTo("[confirm] Buy 1 item"));
            Assert.That(localizer.Format("shop.buy_confirm", many), Is.EqualTo("[confirm] Buy 1,234 items"));
            Assert.That(localizer.Format("shop.purchase_success", player), Is.EqualTo("You obtained <test>!"));
            Assert.That(localizer.Format("test.multi_select", selection), Is.EqualTo("She obtained exactly one."));
            Assert.That(localizer.Format("test.literal"), Is.EqualTo("1,200 coins"));

            await localizer.LoadAsync("ja");
            Assert.That(localizer.Format("menu.play"), Is.EqualTo("開始"));
            Assert.That(localizer.Format("shop.buy_confirm", many), Is.EqualTo("[confirm] 1,234個購入する"));
            Assert.That(localizer.Format("shop.purchase_success", player), Is.EqualTo("<test>を入手しました！"));
            Assert.That(localizer.Format("test.multi_select", selection), Is.EqualTo("彼女が1個入手した"));
            Assert.That(localizer.Format("test.literal"), Is.EqualTo("1,200枚"));
        }

        [Test]
        public void Check_DevAndDryRun_LeaveTheProjectUntouched()
        {
            var baseline = Directory.GetFiles(_root, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllBytes);
            var result = Run(0);
            Assert.That(result["diagnostics"]!.AsArray(), Is.Empty);
            Run(0, "build", "dev", _output, "--dry-run");
            Assert.That(Directory.Exists(_output), Is.False);
            Assert.That(Directory.GetFiles(_root, "*", SearchOption.AllDirectories), Is.EquivalentTo(baseline.Keys));
            foreach (var pair in baseline)
            {
                Assert.That(File.ReadAllBytes(pair.Key), Is.EqualTo(pair.Value));
            }
        }

        [Test]
        public void Build_IndependentDirectoriesAndRepeat_AreByteIdentical()
        {
            var second = Path.Combine(_root, "out2");
            Run(0, "build", output: _output);
            Run(0, "build", output: second);
            Run(0, "build", output: _output);
            var files = Directory.GetFiles(_output, "*", SearchOption.AllDirectories);
            Assert.That(files.Length, Is.GreaterThanOrEqualTo(2));
            foreach (var file in files)
            {
                var relative = Path.GetRelativePath(_output, file);
                Assert.That(File.ReadAllBytes(file), Is.EqualTo(File.ReadAllBytes(Path.Combine(second, relative))));
                Assert.That(File.ReadAllText(file), Does.Not.Contain(_root));
            }
        }

        [Test]
        public void Build_InvalidSource_ReportsLocationAndKeepsPreviousCatalog()
        {
            Run(0, "build", output: _output);
            var original = File.ReadAllBytes(Catalog("ja"));
            Change("messages/menu.json", root => root["messages"]!["play"]!["text"] = "line 1\nHello {");
            var error = Diagnostic(Run(1, "build", output: _output), "E-SYNTAX");
            Assert.That(error["file"]!.GetValue<string>(), Is.EqualTo("messages/menu.json"));
            Assert.That(error["id"]!.GetValue<string>(), Is.EqualTo(TestCatalog.Id));
            Assert.That(error["key"]!.GetValue<string>(), Is.EqualTo("menu.play"));
            Assert.That(error["line"]!.GetValue<int>(), Is.EqualTo(2));
            Assert.That(error["column"]!.GetValue<int>(), Is.Positive);
            Assert.That(File.ReadAllBytes(Catalog("ja")), Is.EqualTo(original));
        }

        [TestCase("shop.buy", "E-KEY-DUP")]
        [TestCase("test.duplicate", "E-ID-DUP")]
        public void Check_ConflictingIdentity_RejectsTheProject(string key, string code)
        {
            var other = Path.Combine(_project, "messages/other.json");
            File.Copy(Path.Combine(_project, "messages/menu.json"), other);
            Change("messages/other.json", o =>
            {
                if (key == "shop.buy")
                {
                    o["messages"]!["play"]!["id"] = "8f060953-e111-4180-9d28-fad892808ab5";
                }
                else
                {
                    o["namespace"] = "another";
                }
            });
            Diagnostic(Run(1), code);
        }

        [Test]
        public async Task Build_RenamedKey_TranslationStillFollowsTheUuid()
        {
            Change("messages/menu.json", root => root["namespace"] = "new_menu");
            Run(0, "build", output: _output);
            var source = new TestCatalog();
            source.Set("en", File.ReadAllBytes(Catalog("en")));
            var localizer = new Localizer(source);
            await localizer.LoadAsync("en");
            Assert.That(localizer.Format("new_menu.play"), Is.EqualTo("Play"));
            Assert.That(localizer.Format(new LocText(new MessageId(Guid.Parse(TestCatalog.Id)), "new_menu.play")), Is.EqualTo("Play"));
            Assert.That(localizer.TryFormat(new LocText("menu.play"), out _), Is.False);
        }

        [TestCase("{$wrong}", "E-ARG-UNKNOWN")]
        [TestCase("Buy {$count}", "E-MARKUP")]
        [TestCase("{#game:icon name=confirm/} Buy", "E-ARG-USAGE")]
        [TestCase("{#game:icon name=confirm/} {$count :number}", "E-UNSUPPORTED-FEATURE")]
        public void Build_StructurallyInvalidStaleTranslation_UsesValidSource(string text, string code)
        {
            const string id = "7e2f0af7-299a-45e8-9f31-78ed22b4086b";
            Change("translations/en/shop.json", root =>
            {
                var slot = root["entries"]![id]!["current"]!;
                slot["text"] = text;
                slot["rev"] = "0000000000000000";
            });
            var report = Run(0, "build", output: _output);
            Diagnostic(report, code);
            Diagnostic(report, "W-FALLBACK");
            var result = JsonNode.Parse(File.ReadAllBytes(Catalog("en")))!["messages"]![id]!;
            Assert.That(result["textLocale"]!.GetValue<string>(), Is.EqualTo("ja"));
            Assert.That(result.ToJsonString(), Does.Not.Contain("Buy"));
        }

        [Test]
        public void Build_FallbackChain_RecordsTextLocaleWhereItWasFound()
        {
            Change("loc.json", root =>
            {
                root["locales"]!.AsArray().Add("de");
                root["fallbacks"]!["de"] = new JsonArray("en");
            });
            Diagnostic(Run(0, "build", output: _output), "W-FALLBACK");
            var message = JsonNode.Parse(File.ReadAllBytes(Catalog("de")))!["messages"]![TestCatalog.Id]!;
            Assert.That(message["textLocale"]!.GetValue<string>(), Is.EqualTo("en"));
            Assert.That(message["text"]!.GetValue<string>(), Is.EqualTo("Play"));
        }

        [Test]
        public void Check_FallbackCycle_IsAnErrorEvenWhenAllMessagesExist()
        {
            Change("loc.json", root => root["fallbacks"]!["ja"] = new JsonArray("en"));
            Diagnostic(Run(1), "E-FALLBACK");
        }

        [Test]
        public void Check_ChangingAnArgumentOnly_TriggersContextWarning()
        {
            Change("messages/shop.json", root => root["messages"]!["buy_confirm"]!["args"]!["count"]!["usage"] = "optional");
            var result = Run(0);
            Diagnostic(result, "W-CTX");
            Assert.That(result.ToJsonString(), Does.Not.Contain("W-STALE"));
        }

        [Test]
        public void Check_ChangingTheMeaning_TriggersStaleWarningWithoutEditingTranslations()
        {
            Change("messages/menu.json", root => root["messages"]!["play"]!["semanticVersion"] = 1);
            Diagnostic(Run(0), "W-STALE");
        }

        [TestCase("check", "nightly", "E-UNSUPPORTED-FEATURE")]
        [TestCase("build", "dev", "E-USAGE")]
        [TestCase("unknown", "dev", "E-USAGE")]
        public void Run_InvalidCommand_ReportsUsage(string command, string profile, string code)
        {
            Diagnostic(Run(2, command, profile), code);
        }

        [TestCase("{}")]
        [TestCase("{\"schemaVersion\":1,\"schemaVersion\":1}")]
        [TestCase("{\"schemaVersion\":1,\"namespace\":\"menu\",\"messages\":{}}")]
        [TestCase("{\"schemaVersion\":1,\"namespace\":\"menu\",\"messages\":null}")]
        [TestCase("{\"schemaVersion\":1,\"namespace\":\"menu\",\"messages\":{\"play\":{\"id\":\"bad\",\"text\":1}}}")]
        [TestCase("{\"schemaVersion\":1,\"namespace\":\"menu\",\"messages\":{\"play\":{\"id\":\"bad\",\"text\":\"\\uDE00\"}}}")]
        public void Check_BadMessageFile_GivesStructuredFailure(string json)
        {
            File.WriteAllText(Path.Combine(_project, "messages/menu.json"), json, Encoding.UTF8);
            Diagnostic(Run(1), "E-SCHEMA");
        }

        [TestCase("messages")]
        [TestCase("translations/en")]
        public void Build_OutputUnderAuthoringInputs_RejectsWithoutCreatingFiles(string subtree)
        {
            var output = Path.Combine(_project, subtree, "catalog-output");
            Diagnostic(Run(3, "build", output: output), "E-OUTPUT");
            Assert.That(Directory.Exists(output), Is.False);
            Run(0);
        }

        [Test]
        public void Compile_LargeLiteralRepeatedInTheSamePattern_ReportsLimitBeforeBuildingJson()
        {
            var pattern = ".local $s = {|" + new string('x', 60000) + "|} {{" +
                string.Concat(Enumerable.Repeat("{$s}", 18)) + "}}";
            Change("messages/menu.json", root => root["messages"]!["play"]!["text"] = pattern);
            var error = Diagnostic(Run(1), "E-LIMIT");
            Assert.That(error["key"]!.GetValue<string>(), Is.EqualTo("menu.play"));
        }

        [Test]
        public void Compile_AggregateCatalogExpansion_IsBoundedDuringEncoding()
        {
            var literal = ".local $s = {|" + new string('a', 5000) + "|} ";
            var pattern = "{{" + string.Concat(Enumerable.Repeat("{$s}", 200)) + "}}";
            var variants = string.Concat(Enumerable.Range(0, 68).Select(i => i + " " + pattern));
            var source = literal + ".local $n = {1 :integer} .match $n " + variants + "* {{}}";
            Change("messages/menu.json", root => root["messages"]!["play"]!["text"] = source);
            Diagnostic(Run(1, "build", output: _output), "E-LIMIT");
            Assert.That(Directory.Exists(_output), Is.False);
        }

        [Test]
        public void Compile_ExcessiveNamespace_ReportsLimitBeforeExpandingKeys()
        {
            var longName = string.Join(".", Enumerable.Repeat(new string('n', 64), 1024));
            Change("messages/menu.json", root => root["namespace"] = longName);
            Diagnostic(Run(1), "E-LIMIT");
        }

        [Test]
        public void Publish_CallerChangesReceivedBytes_WritesOnlyTheValidatedSnapshot()
        {
            var result = ProjectCompiler.Compile(_project);
            var bytes = result.Catalogs["en"];
            bytes[0] = 0xff;
            CatalogWriter.Publish(result, _output);
            var published = File.ReadAllBytes(Catalog("en"));
            Assert.DoesNotThrow(() => Localizer.ValidateCatalog(published, "en"));
            Assert.That(published[0], Is.EqualTo((byte)'{'));
        }

        [Test]
        public void Publish_SourceChangedAfterCompile_RefusesAnOutdatedGeneration()
        {
            var result = ProjectCompiler.Compile(_project);
            Assert.That(result.Success, Is.True);
            Change("messages/menu.json", root => root["messages"]!["play"]!["text"] = "始める");
            Assert.Catch<IOException>(() => CatalogWriter.Publish(result, _output));
            Assert.That(Directory.Exists(_output), Is.False);
        }

        [Test]
        public void Build_OutputViaAliasToMessages_CannotPolluteInputs()
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.Ignore("Creating directory symlinks may require elevated privileges on Windows.");
            }
            var alias = Path.Combine(_root, "alias");
            Directory.CreateSymbolicLink(alias, Path.Combine(_project, "messages"));
            Diagnostic(Run(3, "build", output: Path.Combine(alias, "catalogs")), "E-OUTPUT");
            Assert.That(Directory.Exists(Path.Combine(_project, "messages/catalogs")), Is.False);
        }

        [Test]
        public void Build_ChangedTranslation_ReplacesGenerationAndProtectsManualChanges()
        {
            Run(0, "build", output: _output);
            Change("translations/en/menu.json", root => root["entries"]![TestCatalog.Id]!["current"]!["text"] = "Start");
            Run(0, "build", output: _output);
            Assert.That(File.ReadAllText(Catalog("en")), Does.Contain("Start"));
            File.WriteAllText(Catalog("en"), "manually changed");
            Diagnostic(Run(3, "build", output: _output), "E-OUTPUT");
            Assert.That(File.ReadAllText(Catalog("en")), Is.EqualTo("manually changed"));
        }

        [TestCase("candidate")]
        [TestCase("ai")]
        [TestCase("approved")]
        public void Check_ReviewStateWithoutValidProof_CannotEnablePublishing(string state)
        {
            Change("translations/en/menu.json", root =>
            {
                var entry = root["entries"]![TestCatalog.Id]!;
                if (state == "candidate")
                {
                    entry["candidate"] = entry["current"]!.DeepClone();
                }
                else if (state == "ai")
                {
                    entry["current"]!["origin"] = "ai:unverified";
                }
                else
                {
                    entry["current"]!["state"] = state;
                }
            });
            var report = Run(1, profile: "release");
            Diagnostic(report, "E-REQUIRED-LOCALE");
            if (state != "candidate")
            {
                Diagnostic(report, "E-SEAL");
            }
        }

        [Test]
        public void Build_OutputContainsUnrelatedFiles_RefusesToOverwrite()
        {
            Directory.CreateDirectory(_output);
            var keep = Path.Combine(_output, "important.txt");
            File.WriteAllText(keep, "keep");
            Diagnostic(Run(3, "build", output: _output), "E-OUTPUT");
            Assert.That(File.ReadAllText(keep), Is.EqualTo("keep"));
        }
    }
}
