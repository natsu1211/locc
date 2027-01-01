#if TOOLS
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;

namespace Locc.Gdt;

internal static class LocBuild
{
    internal static bool TryBuild(string profile, Action<string, byte[]> stage, out string error)
    {
        try
        {
            LocEditorPlugin.RequireHost();
            var directory = ProjectSettings.GlobalizePath("res://.godot/locc");
            Directory.CreateDirectory(directory);
            var references = Path.Combine(directory, "references.json");
            var output = Path.Combine(directory, profile);
            // Installed games use .godot/locc/dev as the editor's last published generation.
            if (Path.GetRelativePath(output, LocCli.Generated) == ".")
            {
                output = Path.Combine(directory, "export-" + profile);
            }
            var files = EditorInterface.Singleton.GetResourceFilesystem().GetFilesystem();
            var assets = Scenes(files).OrderBy(path => path, StringComparer.Ordinal).SelectMany(References);
            File.WriteAllBytes(references, JsonSerializer.SerializeToUtf8Bytes(new { schemaVersion = 1, references = assets }));
            var cli = LocCli.Read();
            var check = cli.Run("check", "--profile", profile, "--references", references);
            GD.Print($"locc check {profile} {check}");
            var staged = LocCli.Accessors;
            var build = cli.Run("build", "--profile", profile, "--references", references,
                "--out", output, "--staged-accessors", staged);
            GD.Print($"locc build {profile} {build}");

            if (!File.ReadAllBytes(Path.Combine(output, "L.g.cs")).SequenceEqual(File.ReadAllBytes(staged)))
            {
                error = "E-ACCESSORS Regenerate and stage L.g.cs, then rebuild the .NET project.";
                return false;
            }
            var catalogs = Path.Combine(output, "catalogs");
            foreach (var locale in Directory.GetDirectories(catalogs).OrderBy(path => path, StringComparer.Ordinal))
            {
                stage($"res://catalogs/{Path.GetFileName(locale)}/common.json", File.ReadAllBytes(Path.Combine(locale, "common.json")));
            }
            error = "";
            return true;
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or ArgumentException)
        {
            error = failure.Message;
            return false;
        }
    }

    private static IEnumerable<string> Scenes(EditorFileSystemDirectory directory)
    {
        for (var i = 0; i < directory.GetFileCount(); i++)
        {
            if (directory.GetFileType(i) == "PackedScene")
            {
                yield return directory.GetFilePath(i);
            }
        }
        for (var i = 0; i < directory.GetSubdirCount(); i++)
        {
            foreach (var path in Scenes(directory.GetSubdir(i)))
            {
                yield return path;
            }
        }
    }

    private static IEnumerable<object> References(string asset)
    {
        var scene = ResourceLoader.Load<PackedScene>(asset, cacheMode: ResourceLoader.CacheMode.Ignore);
        if (scene == null)
        {
            throw new InvalidOperationException("Cannot read scene " + asset);
        }
        // Resolve inherited and instanced nodes without adding the scene to the live tree.
        var root = scene.Instantiate();
        try
        {
            foreach (var binder in root.FindChildren("*", owned: false).Prepend(root).OfType<LocalizedLabel>())
            {
                if (binder.MessageUuid.Length != 0 || binder.KeyHint.Length != 0)
                {
                    yield return new { id = binder.MessageUuid, key = binder.KeyHint, asset };
                }
            }
        }
        finally
        {
            root.Free();
        }
    }
}
#endif
