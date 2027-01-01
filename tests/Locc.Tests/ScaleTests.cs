using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using NUnit.Framework;

namespace Locc.Tests
{
    public class ScaleTests
    {
        [Test]
        public void Verify_SmallRepresentativeFixture_ChecksEveryLookupWithoutCollectingTimings()
        {
            var folder = Directory.CreateTempSubdirectory("locc-scale-");
            try
            {
                var configuration = new DirectoryInfo(TestContext.CurrentContext.TestDirectory).Parent!.Name;
                var info = new ProcessStartInfo("python3")
                {
                    WorkingDirectory = Workspace.Root,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false
                };
                foreach (var arg in new[] { "tools/scale.py", "--work", folder.FullName, "--count", "100",
                    "--configuration", configuration, "--verify-only" })
                {
                    info.ArgumentList.Add(arg);
                }
                using var process = Process.Start(info)!;
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(60000))
                {
                    process.Kill(true);
                    Assert.Fail("Scale probe timed out.");
                }
                Assert.That(process.ExitCode, Is.Zero, stderr.GetAwaiter().GetResult());
                var summary = JsonNode.Parse(stdout.GetAwaiter().GetResult())!;
                Assert.That(summary["verified"]!.GetValue<int>(), Is.EqualTo(200));
                Assert.That(summary["reproducible"]!.GetValue<bool>(), Is.True);
                Assert.That(summary["measurements"], Is.Null);
                var file = Path.Combine(folder.FullName, "generated/report.json");
                var english = JsonNode.Parse(File.ReadAllBytes(file))!["locales"]!.AsArray()
                    .Single(row => row!["locale"]!.ToString() == "en")!;
                Assert.That(english["approved"]!.GetValue<int>(), Is.EqualTo(100));
                Assert.That(english["fallback"]!.GetValue<int>(), Is.Zero);
            }
            finally
            {
                folder.Delete(true);
            }
        }
    }
}
