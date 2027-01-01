using System;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace Locc.Uni.Samples
{
    public class MacPlayerTests
    {
        [Test]
        [Category("IL2CPP")]
        public void BuildAndRun_MacStandalone_PassesCatalogProbeInNativePlayer()
        {
            MacPlayer.Build();
            var root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../../artifacts/unity"));
            var contents = Path.Combine(root, "Locc.app/Contents");
            Assert.That(File.Exists(Path.Combine(contents, "Frameworks/GameAssembly.dylib")), Is.True);

            var executable = Path.Combine(contents, "MacOS", Application.productName);
            var log = Path.Combine(root, "player-" + Guid.NewGuid().ToString("N") + ".log");
            var start = new ProcessStartInfo
            {
                FileName = executable,
                Arguments = "-batchmode -nographics -logFile \"" + log + "\"",
                UseShellExecute = false
            };
            using var process = Process.Start(start);
            if (!process.WaitForExit(90000))
            {
                process.Kill();
                Assert.Fail("Timed out waiting for the IL2CPP player.");
            }
            var output = File.Exists(log) ? File.ReadAllText(log) : "Player did not produce a log.";
            Assert.That(process.ExitCode, Is.Zero, output);
            Assert.That(output, Does.Contain("LOCC UNITY IL2CPP PASS"), output);
        }
    }
}
