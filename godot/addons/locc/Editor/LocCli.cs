#if TOOLS
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Godot;

namespace Locc.Gdt;

internal sealed class LocCli
{
    private readonly string _root = ProjectSettings.GlobalizePath("res://");

    internal const string DefaultProject = "res://LocalizationData";

    internal LocCli(string executable, string project)
    {
        // An empty path selects the project's .NET tool.
        Executable = string.IsNullOrWhiteSpace(executable) ? "" : Resolve(executable);
        Project = Resolve(project);
    }

    internal string Executable { get; }

    internal string Project { get; }

    internal static bool HasSourceFiles(string project)
    {
        var directory = Path.Combine(project, "messages");
        return Directory.Exists(directory) && Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories).Any();
    }

    internal static bool Configured => ProjectSettings.HasSetting("locc/project");

    internal static string Generated => Path.TrimEndingDirectorySeparator(Resolve(Setting("generated", "res://.godot/locc/dev")));

    internal static string Accessors => Resolve(Setting("accessors", "res://Generated/L.g.cs"));

    internal static string Setting(string key, string fallback)
    {
        return ProjectSettings.GetSetting("locc/" + key, fallback).AsString();
    }

    internal static LocCli Read() => new LocCli(Setting("cli", ""), Setting("project", DefaultProject));

    internal static string Resolve(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Expected a path in the locc project settings.");
        }
        var value = path.StartsWith("res://", StringComparison.Ordinal) ? ProjectSettings.GlobalizePath(path) : path;
        return Path.GetFullPath(value, ProjectSettings.GlobalizePath("res://"));
    }

    internal string Locate() => LocToolchain.Locate(_root, Executable, "dotnet");

    internal ProcessStartInfo Command(params string[] arguments)
    {
        return LocToolchain.Command(_root, Executable, "dotnet", Project, arguments);
    }

    internal Process Start(params string[] arguments) => Process.Start(Command(arguments))!;

    internal string Run(params string[] arguments)
    {
        using var process = Start(arguments);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120000))
        {
            process.Kill(true);
            throw new InvalidOperationException("Timed out running locc " + arguments[0]);
        }
        var result = stdout.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"locc {arguments[0]} failed ({process.ExitCode}) {result}{stderr.GetAwaiter().GetResult()}");
        }
        return result;
    }
}
#endif
