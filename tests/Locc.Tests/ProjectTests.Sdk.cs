using System;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        [Test]
        public void Version_WithoutProject_ReportsProductVersion()
        {
            var start = new ProcessStartInfo("dotnet")
            {
                ArgumentList = { CliAssembly(), "--version" },
                RedirectStandardOutput = true,
                WorkingDirectory = _root
            };
            using var child = Process.Start(start)!;
            var output = child.StandardOutput.ReadToEnd();
            child.WaitForExit();
            Assert.That(child.ExitCode, Is.Zero, output);
            var report = JsonNode.Parse(output)!;
            Assert.That(report["success"]!.GetValue<bool>(), Is.True);
            Assert.That(report["version"]!.ToString(), Is.EqualTo(typeof(Localizer).Assembly.GetName().Version!.ToString(3)));
            Diagnostic(Invoke(2, "--version"), "E-USAGE");
        }

        [Test]
        public async Task Studio_EditorClosesInput_StopsServing()
        {
            var start = Invocation("studio", "--lifetime", "stdin");
            start.RedirectStandardInput = true;
            using var app = new StudioProbe(start);
            var page = await app.Get("/api/page");
            Assert.That(page["total"]!.GetValue<int>(), Is.EqualTo(5));
            Assert.That(await app.CloseInputAsync(), Is.Zero);
        }

        [Test]
        public void Studio_UnknownLifetime_ReturnsUsageError()
        {
            Diagnostic(Invoke(2, "studio", "--lifetime", "other"), "E-USAGE");
        }
    }
}
