#if TOOLS
#nullable enable

using System;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Locc.Gdt;

internal static class LocStudio
{
    private static Process? s_process;
    private static (string Project, string Executable) s_owner;
    private static string? s_session;

    internal static bool Running => s_process != null && !s_process.HasExited;

    internal static void Open(LocCli cli, Guid? message = null)
    {
        var address = message.HasValue ? MessageAddress(cli, message.Value) : Start(cli);
        if (Godot.DisplayServer.GetName() != "headless" && Godot.OS.ShellOpen(address) != Godot.Error.Ok)
        {
            throw new InvalidOperationException("Cannot open the default browser.");
        }
    }

    internal static string MessageAddress(LocCli cli, Guid message)
    {
        var session = Start(cli);
        // Only the canonical message ID belongs in the query. Keep the credential in the fragment.
        return session.Insert(session.IndexOf('#'), "?message=" + message.ToString("D"));
    }

    internal static string Start(LocCli cli)
    {
        var owner = (cli.Project, cli.Executable);
        if (Running && s_session != null && s_owner == owner)
        {
            return s_session;
        }
        Stop();
        s_process = cli.Start("studio", "--lifetime", "stdin");
        try
        {
            // Never forward Studio output to Godot. The first line contains the session credential.
            s_process.BeginErrorReadLine();
            var line = s_process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
            s_session = ReadSession(line);
            s_owner = owner;
            return s_session;
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("Timed out waiting for locc Studio.");
        }
        finally
        {
            if (s_session == null)
            {
                Stop();
            }
        }
    }

    internal static string ReadSession(string? line)
    {
        const string Failure = "Cannot start Studio. Check the locc executable and project directory.";
        try
        {
            using var report = JsonDocument.Parse(line ?? "");
            var root = report.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("success", out var success) &&
                success.ValueKind == JsonValueKind.True && root.TryGetProperty("url", out var url) &&
                url.ValueKind == JsonValueKind.String && url.GetString() is string address &&
                Uri.TryCreate(address, UriKind.Absolute, out _) &&
                Regex.IsMatch(address, @"\Ahttp://127\.0\.0\.1:[1-9][0-9]{0,4}/#[0-9a-f]{64}\z"))
            {
                return address;
            }
        }
        catch (JsonException)
        {
            throw new InvalidOperationException(Failure);
        }
        throw new InvalidOperationException(Failure);
    }

    internal static void Stop()
    {
        using var process = s_process;
        s_process = null;
        s_owner = default;
        s_session = null;
        if (process == null || process.HasExited)
        {
            return;
        }
        process.StandardInput.Close();
        if (!process.WaitForExit(5000))
        {
            process.Kill(true);
            process.WaitForExit();
        }
    }
}
#endif
