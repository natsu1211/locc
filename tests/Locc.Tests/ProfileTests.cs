using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public class ProfileTests
    {
        [TestCase("zh-Hans")]
        [TestCase("zh-Hant")]
        [TestCase("ko")]
        public async Task Format_BaselineCjkLocales_UsePinnedCardinalsAndGrouping(string locale)
        {
            var body = TestCatalog.Compile(".input {$n :integer} .match $n one {{wrong}} other {{{$n}}} * {{wrong}}",
                new Argument("n", "int"));
            var localizer = await TestCatalog.Load(body, locale);
            Assert.That(localizer.Format("test.main", new LocArgs(new LocArg("n", 1))), Is.EqualTo("1"));
            Assert.That(localizer.Format("test.main", new LocArgs(new LocArg("n", 1234))), Is.EqualTo("1,234"));
        }

        [Test]
        public void UnicodeSuite_CleanCheckout_ContainsThePinnedTimeFunctionCases()
        {
            var directory = Path.Combine(Workspace.Root, "spec/vectors/icu-79.1");
            Assert.That(File.Exists(Path.Combine(directory, "functions/time.json")), Is.True);
            Assert.That(Directory.GetFiles(directory, "*.json", SearchOption.AllDirectories), Has.Length.EqualTo(16));
        }

        [Test]
        public async Task IntegerOptions_AllAdvertisedValues_RoundTripThroughReader()
        {
            var file = Path.Combine(Workspace.Root, "spec/game-v1.json");
            using var profile = JsonDocument.Parse(File.ReadAllBytes(file));
            var options = profile.RootElement.GetProperty("functions").GetProperty("integer").GetProperty("options");
            foreach (var option in options.EnumerateObject())
            {
                foreach (var optionValue in Values(option.Value))
                {
                    var pattern = "{1234 :integer " + option.Name + "=" + optionValue + "}";
                    var localizer = await TestCatalog.Load(TestCatalog.Compile(pattern));
                    Assert.That(localizer.Format("test.main"), Does.EndWith("234"), pattern);
                }
            }
        }

        private static IEnumerable<string> Values(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var value in element.EnumerateArray())
                {
                    yield return value.GetString()!;
                }
            }
            else
            {
                var min = element.GetProperty("min").GetInt32();
                var max = element.GetProperty("max").GetInt32();
                for (var i = min; i <= max; i++)
                {
                    yield return i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
            }
        }

        [Test]
        public async Task GameVectors_LockedExamples_UseBothCompilerAndInterpreter()
        {
            var path = Path.Combine(Workspace.Root, "spec/vectors/game-v1.json");
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            foreach (var item in document.RootElement.EnumerateArray())
            {
                var name = item.GetProperty("name").GetString();
                var pattern = item.GetProperty("source").GetString()!;
                var locale = item.GetProperty("locale").GetString()!;
                var actualLocale = item.TryGetProperty("textLocale", out var fallback) ? fallback.GetString() : null;
                var contract = new List<Argument>();
                var values = new List<LocArg>();
                foreach (var argument in item.GetProperty("args").EnumerateObject())
                {
                    var type = argument.Value.GetProperty("type").GetString()!;
                    var value = argument.Value.GetProperty("value").GetString()!;
                    contract.Add(new Argument(argument.Name, type));
                    values.Add(type == "int"
                        ? new LocArg(argument.Name, long.Parse(value, System.Globalization.CultureInfo.InvariantCulture))
                        : new LocArg(argument.Name, value));
                }
                var body = TestCatalog.Compile(pattern, contract.ToArray());
                var localizer = await TestCatalog.Load(body, locale, actualLocale);
                var result = localizer.Format("test.main", new LocArgs(values.ToArray()));
                Assert.That(result, Is.EqualTo(item.GetProperty("expected").GetString()), name);
            }
        }
    }
}
