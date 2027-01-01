using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using UnityEditor.Build;
using UnityEngine;

namespace Locc.Uni
{
    internal static class LocCliBridge
    {
        internal static string Locate(LocSettings settings)
        {
            return LocToolchain.Locate(Directory.GetCurrentDirectory(), settings.Cli, settings.Dotnet);
        }

        internal static ProcessStartInfo Command(LocSettings settings, params string[] arguments)
        {
            return LocToolchain.Command(Directory.GetCurrentDirectory(), settings.Cli, settings.Dotnet, settings.Project, arguments);
        }

        internal static Process Start(LocSettings settings, params string[] arguments)
        {
            var start = Command(settings, arguments);
            try
            {
                return Process.Start(start);
            }
            catch (Win32Exception error)
            {
                throw new BuildFailedException($"Cannot launch {start.FileName}. {error.Message}");
            }
        }

        internal static string Run(LocSettings settings, params string[] arguments)
        {
            using var process = Start(settings, arguments);
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(120000))
            {
                process.Kill();
                throw new BuildFailedException("Timed out running locc " + arguments[0]);
            }
            var report = output.GetAwaiter().GetResult();
            if (process.ExitCode != 0)
            {
                throw new BuildFailedException($"locc {arguments[0]} failed. {report}{errors.GetAwaiter().GetResult()}");
            }
            return report;
        }
    }
}
