using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace Locc.Cli
{
    internal static class SetupDotnet
    {
        internal static void Run(string root, CancellationToken cancellation, params string[] arguments)
        {
            cancellation.ThrowIfCancellationRequested();
            var processHost = Environment.ProcessPath ?? "";
            var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ??
                (Path.GetFileNameWithoutExtension(processHost) == "dotnet" ? processHost : "dotnet");
            var start = new ProcessStartInfo(host)
            {
                WorkingDirectory = root,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            start.Environment["DOTNET_NOLOGO"] = "1";
            start.Environment["DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE"] = "1";
            start.Environment["DOTNET_GENERATE_ASPNET_CERTIFICATE"] = "false";
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            using var process = new Process { StartInfo = start };
            var command = "dotnet " + string.Join(" ", arguments);
            try
            {
                process.Start();
            }
            catch (Win32Exception)
            {
                throw new SetupException("Cannot start dotnet. Install the .NET 10 SDK.");
            }
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            try
            {
                process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                // Do not roll back project files while a restore or build still owns them.
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit();
                }
                cancellation.ThrowIfCancellationRequested();
                throw new SetupException($"Timed out running {command}.");
            }
            var output = stdout.GetAwaiter().GetResult();
            _ = stderr.GetAwaiter().GetResult();
            if (process.ExitCode != 0)
            {
                throw new SetupException($"Failed to run {command}. {FirstError(output, root)}");
            }
        }

        private static string FirstError(string output, string root)
        {
            // Compiler and NuGet errors share this format in every display language.
            var error = output.Split('\n').FirstOrDefault(line => line.Contains(": error ", StringComparison.Ordinal));
            return error == null
                ? "Check the .NET SDK, project and package sources in the game root."
                : error.Replace(root + Path.DirectorySeparatorChar, "").Trim();
        }
    }
}
