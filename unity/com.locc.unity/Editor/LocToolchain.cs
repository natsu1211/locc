#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Xml;

namespace Locc.Uni
{
    internal static class LocToolchain
    {
        internal const string Version = "1.0.0";

        private const string Restore = "dotnet tool restore";
        private const string Install = "dotnet tool install Locc.Cli";
        private const string Setup = "dotnet locc setup";
        private const string Update = "dotnet tool update Locc.Cli";

        private static readonly Dictionary<string, string> s_tools = new Dictionary<string, string>();

        internal static string? Fix(string message)
        {
            return Array.Find(new[] { Restore, Install, Update, Setup }, message.Contains);
        }

        internal static ProcessStartInfo Command(string root, string configured, string dotnet, string project, string[] arguments)
        {
            var executable = Locate(root, configured, dotnet);
            var dll = executable.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
            var start = Start(root, dll ? ResolveDotnet(dotnet) : executable);
            start.RedirectStandardInput = arguments[0] == "studio" || Array.IndexOf(arguments, "--input") >= 0;
            if (dll)
            {
                start.EnvironmentVariables["DOTNET_HOST_PATH"] = start.FileName;
                start.ArgumentList.Add(executable);
            }
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }
            if (arguments[0] is not ("--version" or "tool-info"))
            {
                start.ArgumentList.Add("--project");
                start.ArgumentList.Add(project);
            }
            return start;
        }

        // Killing "dotnet tool run" leaves its child running, so start the located tool directly.
        internal static string Locate(string root, string configured, string dotnet)
        {
            if (!string.IsNullOrWhiteSpace(configured))
            {
                var path = Path.GetFullPath(Path.Combine(root, configured));
                return File.Exists(path) ? path : throw new InvalidDataException($"Cannot find the configured locc CLI at {path}.");
            }
            lock (s_tools)
            {
                if (!s_tools.TryGetValue(root, out var tool) || !File.Exists(tool))
                {
                    tool = FindProjectTool(root, ResolveDotnet(dotnet));
                    s_tools[root] = tool;
                }
                return tool;
            }
        }

        private static string FindProjectTool(string root, string dotnet)
        {
            var start = Start(root, dotnet);
            foreach (var argument in new[] { "tool", "run", "locc", "--", "tool-info" })
            {
                start.ArgumentList.Add(argument);
            }
            string output;
            try
            {
                using var process = Process.Start(start)!;
                var report = process.StandardOutput.ReadToEndAsync();
                var errors = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(30000))
                {
                    process.Kill();
                    throw new InvalidDataException("Timed out looking for the project's locc tool.");
                }
                output = report.GetAwaiter().GetResult();
                if (process.ExitCode != 0)
                {
                    var detail = errors.GetAwaiter().GetResult() + output;
                    // Restoring succeeds without effect when the manifest has no locc entry. Only the command survives translation.
                    var fix = detail.Contains(Restore) ? Restore : Install;
                    throw new InvalidDataException($"The project's locc tool is unavailable. Run \"{fix}\" in the game root.\n{detail.Trim()}");
                }
            }
            catch (Win32Exception error)
            {
                throw new InvalidDataException($"Cannot start {dotnet}. Install the .NET 10 SDK. {error.Message}");
            }
            return ReadTool(output);
        }

        private static string ReadTool(string output)
        {
            string? version;
            string? path;
            try
            {
                var report = LocSourceCodec.Read(output);
                version = report.Element("version")?.Value;
                path = report.Element("path")?.Value;
            }
            catch (Exception error) when (error is XmlException or InvalidOperationException)
            {
                throw new InvalidDataException("Unexpected reply from the project's locc tool.", error);
            }
            if (!System.Version.TryParse(version, out var tool) || !File.Exists(path))
            {
                throw new InvalidDataException("Unexpected reply from the project's locc tool.");
            }
            if (version != Version)
            {
                var fix = tool > System.Version.Parse(Version)
                    ? $"Run \"{Setup}\" in the game root to update the adapter."
                    : $"Run \"{Update}\" in the game root to update the tool.";
                throw new InvalidDataException($"The project uses the locc {version} tool with the locc {Version} adapter. {fix}");
            }
            return path!;
        }

        private static ProcessStartInfo Start(string root, string file)
        {
            var start = new ProcessStartInfo(file)
            {
                WorkingDirectory = root,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            start.EnvironmentVariables["DOTNET_NOLOGO"] = "1";
            return start;
        }

        internal static string ResolveDotnet(string configured)
        {
            if (!string.IsNullOrWhiteSpace(configured) && configured != "dotnet")
            {
                return configured;
            }

            var binary = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "dotnet.exe" : "dotnet";
            foreach (var directory in DotnetDirectories())
            {
                if (!string.IsNullOrEmpty(directory) && Path.IsPathRooted(directory))
                {
                    var candidate = Path.Combine(directory, binary);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
            throw new InvalidDataException("Cannot find dotnet. Install the .NET 10 SDK.");
        }

        private static IEnumerable<string?> DotnetDirectories()
        {
            // Graphical editors may not inherit the terminal's PATH.
            var architecture = RuntimeInformation.ProcessArchitecture.ToString();
            yield return Environment.GetEnvironmentVariable("DOTNET_ROOT_" + architecture.ToUpperInvariant());
            yield return Environment.GetEnvironmentVariable("DOTNET_ROOT");
            var path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var directory in path.Split(Path.PathSeparator))
            {
                yield return directory;
            }
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");
                yield break;
            }

            const string Registration = "/etc/dotnet/install_location";
            foreach (var file in new[] { Registration + "_" + architecture.ToLowerInvariant(), Registration })
            {
                if (File.Exists(file))
                {
                    yield return File.ReadAllText(file).Trim();
                }
            }
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                yield return "/usr/local/share/dotnet";
            }
            else
            {
                yield return "/usr/share/dotnet";
                yield return "/usr/lib/dotnet";
            }
        }
    }
}
