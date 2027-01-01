#if TOOLS
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Godot;

namespace Locc.Gdt;

// Keep the inspector index and the files compiled into the game on the same generation.
internal sealed class LocStage : IDisposable
{
    private readonly string _id = Guid.NewGuid().ToString("N");
    private readonly string _generated = LocCli.Generated;
    private readonly string _accessors = LocCli.Accessors;
    private readonly string _catalogs = ProjectSettings.GlobalizePath("res://catalogs");
    private readonly List<(string Target, string? Source, string? Before)> _changes = new();
    private readonly List<(string Target, string? Expected)> _unchanged = new();
    private (string Path, string Hash)[]? _previous;

    private string Candidate => _generated + "." + _id + ".new";

    internal bool AccessorsChanged { get; private set; }

    internal void Prepare(LocCli cli)
    {
        cli.Run("build", "--profile", "dev", "--out", Candidate);
        Plan(_accessors, "L.g.cs");
        AccessorsChanged = _changes.Count > 0;
        RejectLink(_catalogs);
        var locales = Directory.GetDirectories(Path.Combine(Candidate, "catalogs")).Select(Path.GetFileName);
        if (Directory.Exists(_catalogs))
        {
            locales = locales.Union(Directory.GetDirectories(_catalogs).Select(Path.GetFileName));
        }
        foreach (var locale in locales)
        {
            var directory = Path.Combine(_catalogs, locale!);
            Plan(Path.Combine(directory, "common.json"), $"catalogs/{locale}/common.json");
        }

        // Let the CLI validate ownership and contents. Only the first build supplies files to publish.
        if (Directory.Exists(_generated))
        {
            _previous = Snapshot(_generated).ToArray();
            cli.Run("build", "--profile", "dev", "--out", _generated, "--dry-run");
        }
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void RejectLink(string path)
    {
        if (new FileInfo(path).LinkTarget != null)
        {
            throw new IOException("Cannot stage through a link at " + path);
        }
    }

    private static IEnumerable<(string Path, string Hash)> Snapshot(string directory)
    {
        RejectLink(directory);
        foreach (var entry in Directory.GetFileSystemEntries(directory).OrderBy(path => path, StringComparer.Ordinal))
        {
            RejectLink(entry);
            var name = Path.GetFileName(entry);
            if (Directory.Exists(entry))
            {
                yield return (name, "");
                foreach (var (file, hash) in Snapshot(entry))
                {
                    yield return (Path.Combine(name, file), hash);
                }
            }
            else
            {
                yield return (name, Hash(entry));
            }
        }
    }

    private void Plan(string target, string relative)
    {
        RejectLink(Path.GetDirectoryName(target)!);
        RejectLink(target);
        if (Directory.Exists(target))
        {
            throw new IOException("Expected a file at " + target);
        }
        var next = Path.Combine(Candidate, relative);
        var current = File.Exists(target) ? Hash(target) : null;
        if (current == (File.Exists(next) ? Hash(next) : null))
        {
            _unchanged.Add((target, current));
            return;
        }
        var previous = Path.Combine(_generated, relative);
        if (current != null && (!File.Exists(previous) || current != Hash(previous)))
        {
            throw new IOException($"Refusing to replace {target}. Move the edited file aside or restore the generated copy.");
        }
        _changes.Add((target, File.Exists(next) ? next : null, current));
    }

    internal void Publish()
    {
        var previous = _generated + "." + _id + ".old";
        var applied = new Stack<(string Target, string Backup)>();
        try
        {
            foreach (var (target, source, before) in _changes)
            {
                var backup = target + "." + _id + ".old";
                Apply(target, source, backup, before != null);
                applied.Push((target, backup));
                // Check what was actually displaced, including edits made during the CLI preflight.
                if (before != null && Hash(backup) != before)
                {
                    throw new IOException("File changed during generation at " + target);
                }
            }
            if (_previous != null)
            {
                Directory.Move(_generated, previous);
                if (!_previous.SequenceEqual(Snapshot(previous)))
                {
                    throw new IOException("Build output changed during generation at " + _generated);
                }
            }
            // A translation-only build still depends on the same script and unaffected catalogs.
            foreach (var (target, expected) in _unchanged)
            {
                RejectLink(target);
                if (Directory.Exists(target) || (File.Exists(target) ? Hash(target) : null) != expected)
                {
                    throw new IOException("File changed during generation at " + target);
                }
            }
            Directory.Move(Candidate, _generated);
        }
        catch
        {
            if (Directory.Exists(previous))
            {
                Directory.Move(previous, _generated);
            }
            foreach (var (target, backup) in applied)
            {
                File.Delete(target);
                if (File.Exists(backup))
                {
                    File.Move(backup, target);
                }
            }
            throw;
        }
        foreach (var (_, backup) in applied)
        {
            File.Delete(backup);
        }
        if (Directory.Exists(previous))
        {
            Directory.Delete(previous, true);
        }
    }

    private static void Apply(string target, string? source, string backup, bool replace)
    {
        if (source == null)
        {
            File.Move(target, backup);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = backup + ".new";
        try
        {
            File.Copy(source, temporary);
            if (replace)
            {
                File.Replace(temporary, target, backup);
            }
            else
            {
                File.Move(temporary, target);
            }
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(Candidate))
        {
            Directory.Delete(Candidate, true);
        }
    }
}
#endif
