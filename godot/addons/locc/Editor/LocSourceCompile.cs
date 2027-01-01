#if TOOLS
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace Locc.Gdt;

// Recompile changed accessors against the open game's restored .NET project.
internal static class LocSourceCompile
{
    internal static async Task RunAsync(CancellationToken cancellation)
    {
        var directory = ProjectSettings.GlobalizePath("res://");
        var projects = Directory.GetFiles(directory, "*.csproj");
        if (projects.Length != 1)
        {
            throw new InvalidOperationException("Expected one Godot C# project file in the game root.");
        }
        // Editors opened from the Dock may have a minimal PATH. Prefer the host of the loaded CLR.
        var binary = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        var host = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "../../..", binary));
        // Replacing the loaded editor assembly here can unload this dialog mid-save.
        // Compile now in the project cache. Godot installs the assembly on its next Build or Play.
        var output = Path.Combine(directory, ".godot", "locc", "compiled");
        var start = new ProcessStartInfo(File.Exists(host) ? host : binary)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "build", projects[0], "--no-restore", "--output", output, "-m:1", "-nodeReuse:false", "-p:UseSharedCompilation=false", "-v:q" }
        };
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            // A build target can also leave a child holding an output pipe open.
            await Task.WhenAll(process.WaitForExitAsync(), stdout, stderr).WaitAsync(cancellation);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!process.HasExited)
            {
                process.Kill(true);
            }
            throw new InvalidOperationException(LocUi.Text("The C# build was canceled or timed out.",
                "C# 编译已取消或超时。", "C# のビルドがキャンセルされたかタイムアウトしました。"));
        }
        var report = await stdout + await stderr;
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(report.Trim());
        }
    }
}
#endif
