using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public class UnicodeVectorTests
    {
        private static IEnumerable<TestCaseData> Vectors()
        {
            var manifest = Path.Combine(Workspace.Root, "spec/vectors/unicode.lock.json");
            using var document = JsonDocument.Parse(File.ReadAllBytes(manifest));
            foreach (var file in document.RootElement.GetProperty("files").EnumerateObject())
            {
                var count = file.Value.GetProperty("count").GetInt32();
                var seen = new HashSet<int>();
                var root = file.Value.TryGetProperty("blob", out _) ? "spec/vectors" : "spec/vectors/icu-79.1";
                var cache = Path.Combine(Workspace.Root, root, file.Name);
                using var data = ReadCache(cache, file.Value);
                foreach (var group in file.Value.GetProperty("cases").EnumerateObject())
                {
                    foreach (var item in group.Value.EnumerateArray())
                    {
                        var index = item.GetInt32();
                        if (index < 0 || index >= count || !seen.Add(index))
                        {
                            throw new InvalidDataException($"Invalid vector index {file.Name}/{index}.");
                        }
                        var vector = data.RootElement.GetProperty("tests")[index].GetRawText();
                        var test = new TestCaseData(group.Name, vector)
                            .SetName($"Unicode_{file.Name}_{index}_{group.Name}")
                            .SetCategory(Category(group.Name));
                        if (group.Name == "isolation")
                        {
                            test.Ignore("Automatic bidirectional isolation is outside game-v1.");
                        }
                        yield return test;
                    }
                }
                if (seen.Count != count)
                {
                    throw new InvalidDataException($"Unclassified cases in {file.Name}.");
                }
            }
        }

        private static JsonDocument ReadCache(string path, JsonElement metadata)
        {
            var bytes = File.ReadAllBytes(path);
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (hash != metadata.GetProperty("rawSha256").GetString())
            {
                throw new InvalidDataException($"Wrong Unicode test snapshot: {path}");
            }
            var result = JsonDocument.Parse(bytes);
            if (result.RootElement.GetProperty("tests").GetArrayLength() != metadata.GetProperty("count").GetInt32())
            {
                throw new InvalidDataException($"Wrong Unicode vector count: {path}");
            }
            return result;
        }

        private static string Category(string kind)
        {
            return kind switch
            {
                "format" or "syntax" or "match" or "variable" or "option" => "UnicodeProfile",
                "isolation" => "UnicodePending",
                _ => "UnicodeRejection"
            };
        }

        [TestCaseSource(nameof(Vectors))]
        public async Task Unicode_PinnedInput_FormatsOrRejectsWithExpectedCode(string kind, string json)
        {
            using var doc = JsonDocument.Parse(json);
            var example = doc.RootElement;
            var source = example.GetProperty("src").GetString()!;
            var contract = new List<Argument>();
            var values = new List<LocArg>();
            if (example.TryGetProperty("params", out var parameters))
            {
                foreach (var parameter in parameters.EnumerateArray())
                {
                    var name = parameter.GetProperty("name").GetString()!.Normalize();
                    var value = parameter.GetProperty("value");
                    if (value.ValueKind == JsonValueKind.String)
                    {
                        contract.Add(new Argument(name, "string", "optional"));
                        values.Add(new LocArg(name, value.GetString()!));
                    }
                    else if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
                    {
                        contract.Add(new Argument(name, "int", "optional"));
                        values.Add(new LocArg(name, number));
                    }
                    else if (kind == "decimal-input")
                    {
                        contract.Add(new Argument(name, "decimal", "optional"));
                    }
                }
            }
            var arguments = contract.ToArray();
            if (kind == "format")
            {
                var body = TestCatalog.Compile(source, arguments);
                var localizer = await TestCatalog.Load(body);
                var actual = localizer.Format("test.main", new LocArgs(values.ToArray()));
                Assert.That(actual, Is.EqualTo(example.GetProperty("exp").GetString()));
                return;
            }

            var expected = kind switch
            {
                "syntax" or "option" => "E-SYNTAX",
                "match" => "E-MATCH",
                "variable" => "E-VAR",
                "unsupported" => "E-UNSUPPORTED-FEATURE",
                "unbound" => "E-ARG-UNKNOWN",
                "markup" => "E-MARKUP",
                "decimal-literal" => "E-ARG-TYPE",
                "decimal-input" => "E-SCHEMA",
                _ => throw new InvalidDataException($"Unknown classification '{kind}'.")
            };
            var error = Assert.Throws<CompileError>(() => TestCatalog.Compile(source, arguments));
            Assert.That(error!.Code, Is.EqualTo(expected));
        }
    }
}
