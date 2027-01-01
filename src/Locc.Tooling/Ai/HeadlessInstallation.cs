using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace Locc.Tooling
{
    internal sealed class HeadlessInstallation
    {
        private HeadlessInstallation(string id, string executable, string searchPath, AiProviderSettings settings)
        {
            Id = id;
            Executable = executable;
            SearchPath = searchPath;
            Settings = settings;
            var file = new FileInfo(executable);
            var identity = JsonSerializer.SerializeToUtf8Bytes(new
            {
                id,
                executable,
                searchPath,
                file.Length,
                file.LastWriteTimeUtc,
                settings.Model,
                settings.Timeout,
                settings.Arguments,
                protocol = 1
            });
            Fingerprint = Convert.ToHexStringLower(SHA256.HashData(identity));
        }

        internal string Id { get; }

        internal string Executable { get; }

        internal string SearchPath { get; }

        internal AiProviderSettings Settings { get; }

        internal string Fingerprint { get; }

        internal static HeadlessInstallation Find(string id, string project, string command)
        {
            try
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var settings = AiProviderSettings.Read(id, project);
                // A trusted launcher may itself use /usr/bin/env to find its interpreter.
                var directories = SearchDirectories(home).Where(Path.IsPathFullyQualified)
                    .Where(directory => !ProjectPaths.Contains(project, directory)).Distinct().ToArray();
                var path = settings.Executable ?? FindCommand(command, directories);
                if (path == null || !Runnable(path))
                {
                    throw new ProjectError("E-AI-TOOL", $"Install {command} or set its absolute path in providers.json.");
                }
                path = ProjectPaths.Resolve(path);
                if (ProjectPaths.Contains(project, path))
                {
                    throw AiProviderSettings.Invalid(id);
                }
                if (id == "codex")
                {
                    CheckCodexHome(home);
                }
                return new HeadlessInstallation(id, path, string.Join(Path.PathSeparator, directories), settings);
            }
            catch (Exception error) when (error is not ProjectError && error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                throw AiProviderSettings.Invalid(id);
            }
        }

        private static void CheckCodexHome(string home)
        {
            // --ignore-user-config does not suppress the global instruction file.
            var root = Environment.GetEnvironmentVariable("CODEX_HOME") ?? Path.Combine(home, ".codex");
            if (!Path.IsPathFullyQualified(root) || File.Exists(Path.Combine(root, "AGENTS.md"))
                || File.Exists(Path.Combine(root, "AGENTS.override.md")))
            {
                throw new ProjectError("E-AI-CONTEXT",
                    "Use a signed-in CODEX_HOME with an absolute path and no global AGENTS.md or AGENTS.override.md.");
            }
        }

        private static string? FindCommand(string command, IEnumerable<string> directories)
        {
            var name = OperatingSystem.IsWindows() ? command + ".exe" : command;
            foreach (var directory in directories)
            {
                var path = Path.Combine(directory, name);
                if (Runnable(path))
                {
                    return path;
                }
            }
            return null;
        }

        private static IEnumerable<string> SearchDirectories(string home)
        {
            foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                yield return directory;
            }
            // Editors launched from Finder often omit the shell's user and Homebrew paths.
            yield return Path.Combine(home, ".local", "bin");
            if (OperatingSystem.IsMacOS())
            {
                yield return "/opt/homebrew/bin";
                yield return "/usr/local/bin";
            }
        }

        private static bool Runnable(string path)
        {
            if (!File.Exists(path))
            {
                return false;
            }
            if (OperatingSystem.IsWindows())
            {
                return path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
            }
            const UnixFileMode Execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            return (File.GetUnixFileMode(path) & Execute) != 0;
        }
    }
}
