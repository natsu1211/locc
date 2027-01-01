using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        [Test]
        public void Build_Generation_ListsAllInputsAndVerifiedOutputs()
        {
            Run(0, "build", output: _output);
            var manifest = OutputJson("build-manifest.json");
            Assert.That(manifest["profile"]!.GetValue<string>(), Is.EqualTo("dev"));
            Assert.That(manifest["cldr"]!.GetValue<string>(), Is.EqualTo("49"));
            var inputs = manifest["inputs"]!.AsObject();
            Assert.That(inputs, Has.Count.EqualTo(7));
            foreach (var pair in inputs)
            {
                Assert.That(pair.Value!.GetValue<string>(), Is.EqualTo(Hash(Path.Combine(_project, pair.Key))));
            }
            var outputs = manifest["outputs"]!.AsObject();
            Assert.That(outputs.Select(pair => pair.Key), Is.EquivalentTo(new[]
            {
                "catalogs/ja/common.json", "catalogs/en/common.json", "L.g.cs", "index.json",
                "charset/ja.txt", "charset/en.txt", "report.json"
            }));
            foreach (var pair in outputs)
            {
                Assert.That(pair.Value!.GetValue<string>(), Is.EqualTo(Hash(Path.Combine(_output, pair.Key))));
            }
            var index = OutputJson("index.json")["messages"]!.AsArray();
            Assert.That(index, Has.Count.EqualTo(5));
            var play = index.Single(message => message!["id"]!.GetValue<string>() == TestCatalog.Id)!;
            Assert.That(play["key"]!.GetValue<string>(), Is.EqualTo("menu.play"));
            Assert.That(play["text"]!.GetValue<string>(), Is.EqualTo("開始"));
            var report = OutputJson("report.json");
            Assert.That(report["messages"]!.AsArray(), Has.Count.EqualTo(10));
            var english = report["locales"]!.AsArray().Single(row => row!["locale"]!.GetValue<string>() == "en")!;
            Assert.That(english["direct"]!.GetValue<int>(), Is.EqualTo(5));
            Assert.That(english["draft"]!.GetValue<int>(), Is.EqualTo(5));
            Assert.That(english["coverage"]!.GetValue<double>(), Is.EqualTo(1));
            Assert.That(report["diagnostics"]!.AsArray(), Is.Empty);
        }

        [Test]
        public void Build_FallbackAndVariants_CharsetContainsOnlyVisibleScalarsAndNumericSymbols()
        {
            Change("translations/en/menu.json", root => Entry(root).Remove("current"));
            Change("messages/menu.json", root => root["messages"]!["play"]!["text"] = "開始🎮🎮");
            Run(0, "build", output: _output);
            var text = File.ReadAllText(Path.Combine(_output, "charset/en.txt"));
            Assert.That(text, Does.Contain("🎮").And.Contain("始").And.Contain("0").And.Contain(","));
            Assert.That(text, Does.Not.Contain("$").And.Not.Contain("{"));
            var codes = text.EnumerateRunes().Select(rune => rune.Value).ToArray();
            Assert.That(codes, Is.EqualTo(codes.Distinct().Order().ToArray()));
            var report = OutputJson("report.json");
            Assert.That(report["diagnostics"]!.AsArray().Any(d => d!["code"]!.GetValue<string>() == "W-FALLBACK"), Is.True);
        }

        [TestCase("name", "menu", "buy_now", "menu", "buy-now")]
        [TestCase("namespace", "buy-now", "a", "buy_now", "b")]
        [TestCase("nested member", "menu", "shop", "menu.shop", "title")]
        [TestCase("enclosing name", "menu", "menu", "items", "x")]
        public void Check_CSharpSymbolCollision_ReportsBeforePublishing(string scenario, string ns, string a, string other, string b)
        {
            OnlyMenu();
            Change("messages/menu.json", root =>
            {
                root["namespace"] = ns;
                var messages = root["messages"]!.AsObject();
                messages[a] = messages["play"]!.DeepClone();
                messages.Remove("play");
            });
            WriteJson("messages/other.json", new JsonObject
            {
                ["schemaVersion"] = 1,
                ["namespace"] = other,
                ["messages"] = new JsonObject
                {
                    [b] = new JsonObject { ["id"] = TestCatalog.OtherId, ["text"] = "Second" }
                }
            });
            var error = Diagnostic(Run(1, "build", output: _output), "E-CODEGEN");
            Assert.That(error["key"], Is.Not.Null, scenario);
            Assert.That(Directory.Exists(_output), Is.False, scenario);
        }

        [Test]
        public void Build_GeneratedAccessors_CompileAsCSharpNineAndCallTheRuntime()
        {
            Invoke(0, "message", "add", "ui.greet", "--text", "{$nameof}", "--args",
                """{"nameof":{"type":"enum","values":["red","blue"]}}""");
            Run(0, "build", output: _output);
            var consumer = Path.Combine(_root, "consumer");
            Directory.CreateDirectory(consumer);
            File.Copy(Path.Combine(_output, "L.g.cs"), Path.Combine(consumer, "L.g.cs"));
            File.Copy(typeof(Localizer).Assembly.Location, Path.Combine(consumer, "Locc.Runtime.dll"));
            File.WriteAllText(Path.Combine(consumer, "Client.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <LangVersion>9.0</LangVersion>
                    <OutputType>Exe</OutputType>
                    <NuGetAudit>false</NuGetAudit>
                    <GenerateDocumentationFile>true</GenerateDocumentationFile>
                    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                    <UseSharedCompilation>false</UseSharedCompilation>
                  </PropertyGroup>
                  <ItemGroup><Reference Include="Locc.Runtime" HintPath="Locc.Runtime.dll" /></ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(consumer, "Program.cs"), """
                using System;
                using System.IO;
                using System.Threading;
                using System.Threading.Tasks;
                using Locc;
                var localizer = new Localizer(new Bytes());
                await localizer.LoadAsync("en");
                var selected = L.Test.MultiSelect(count: 1, gender: L.Test.MultiSelectGender.Female);
                if (L.Menu.Play().Id.Value.ToString() != "0b149d61-9bd6-47ac-aef1-d00200678041"
                    || selected.Key != "test.multi_select"
                    || localizer.Format(L.Ui.Greet(L.Ui.GreetNameof.Red)) != "red"
                    || localizer.Format(L.Shop.BuyConfirm(1)) != "[confirm] Buy 1 item"
                    || localizer.Format(L.Shop.PurchaseSuccess("Box")) != "You obtained Box!"
                    || localizer.Format(selected) != "She obtained exactly one.")
                {
                    throw new InvalidOperationException("The generated accessor lost its identity or argument type.");
                }
                Console.WriteLine("TYPED PASS");
                internal sealed class Bytes : ICatalogSource
                {
                    public Task<ReadOnlyMemory<byte>> LoadAsync(string locale, CancellationToken cancellationToken)
                    {
                        return Task.FromResult<ReadOnlyMemory<byte>>(File.ReadAllBytes("../generated/catalogs/en/common.json"));
                    }
                }
                """);
            using var process = Process.Start(new ProcessStartInfo("dotnet", "run -c Release")
            {
                WorkingDirectory = consumer,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            })!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(60000))
            {
                process.Kill(true);
                Assert.Fail("Generated code compilation timed out.");
            }
            var log = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
            Assert.That(process.ExitCode, Is.Zero, log);
            Assert.That(log, Does.Contain("TYPED PASS"));
            var docs = File.ReadAllText(Path.Combine(consumer, "bin/Release/net10.0/Client.xml"));
            Assert.That(docs, Does.Contain("F:Locc.L.Test.MultiSelectGender.Female"));
        }

        [TestCase("index.json")]
        [TestCase("L.g.cs")]
        [TestCase("charset/ja.txt")]
        public void Publish_ModifiedDerivedOutput_RefusesToReplaceAnyFile(string relative)
        {
            Run(0, "build", output: _output);
            var path = Path.Combine(_output, relative);
            File.AppendAllText(path, "changed");
            Diagnostic(Run(3, "build", output: _output), "E-OUTPUT");
            Assert.That(File.ReadAllText(path), Does.EndWith("changed"));
        }

        private JsonNode OutputJson(string relative) => JsonNode.Parse(File.ReadAllBytes(Path.Combine(_output, relative)))!;

        private static string Hash(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
    }
}
