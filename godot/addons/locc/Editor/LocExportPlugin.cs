#if TOOLS
using System;
using Godot;

namespace Locc.Gdt;

[Tool]
internal partial class LocExportPlugin : EditorExportPlugin
{
    private string _data = "";

    public override string _GetName() => "locc";

    public override void _ExportFile(string path, string type, string[] features)
    {
        // Explicit include filters can also match local setup files. Only publish catalogs built for this export.
        if (path.StartsWith("res://catalogs/", StringComparison.Ordinal) && path.EndsWith("/common.json", StringComparison.Ordinal) ||
            path.StartsWith("res://addons/locc/Editor/", StringComparison.Ordinal) ||
            path is "res://addons/locc/plugin.cfg" or "res://dotnet-tools.json" or "res://.config/dotnet-tools.json" ||
            _data.Length > 0 && path.StartsWith(_data, StringComparison.Ordinal))
        {
            Skip();
        }
    }

    public override void _ExportBegin(string[] features, bool isDebug, string path, uint flags)
    {
        var data = LocCli.Setting("project", LocCli.DefaultProject);
        _data = ProjectSettings.LocalizePath(ProjectSettings.GlobalizePath(data)).TrimEnd('/') + "/";
        var profile = ProjectSettings.GetSetting("locc/export_profile", "release").AsString();
        if (!LocBuild.TryBuild(profile, (file, bytes) => AddFile(file, bytes, false), out var error))
        {
            GetExportPlatform().AddMessage(EditorExportPlatform.ExportMessageType.Error, "locc", error);
            // Godot resets the exit status after _ExportBegin even for an Error message.
            if (Array.Exists(OS.GetCmdlineArgs(), arg => arg.StartsWith("--export-", StringComparison.Ordinal)))
            {
                Callable.From(() => ((SceneTree)Engine.GetMainLoop()).Quit(1)).CallDeferred();
            }
        }
    }
}
#endif
