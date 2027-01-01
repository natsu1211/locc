#if TOOLS
using System;
using Godot;

namespace Locc.Gdt;

/// <summary>Registers the localization inspector while editing a .NET project.</summary>
[Tool]
public partial class LocEditorPlugin : EditorPlugin, ISerializationListener
{
    private const string Menu = "Locc Project…";
    private const string Host = "autoload/LocHost";
    private const string Script = "res://addons/locc/Runtime/LocHost.cs";
    private const string HostError = "Expected the LocHost Autoload to point to " + Script + ". Resolve the conflict and re-enable locc.";
    private readonly LocExportPlugin _export = new();
    private readonly LocKeyInspector _inspector = new();
    private readonly LocProject _project = new();

    // The installer writes a path. Godot stores the resource UID on manual enable.
    private static bool HasHost
    {
        get
        {
            var value = ProjectSettings.GetSetting(Host, "").AsString();
            return value == "*" + Script || value == "*" + ResourceUid.PathToUid(Script);
        }
    }

    internal static void RequireHost()
    {
        if (!HasHost)
        {
            throw new InvalidOperationException(HostError);
        }
    }

    /// <inheritdoc/>
    public override void _EnablePlugin()
    {
        if (!ProjectSettings.HasSetting(Host))
        {
            AddAutoloadSingleton("LocHost", Script);
        }
    }

    /// <inheritdoc/>
    public override void _DisablePlugin()
    {
        if (HasHost)
        {
            RemoveAutoloadSingleton("LocHost");
        }
    }

    /// <inheritdoc/>
    public override void _EnterTree()
    {
        if (ProjectSettings.HasSetting(Host) && !HasHost)
        {
            GD.PushWarning(HostError);
        }
        _inspector.Project = _project;
        AddInspectorPlugin(_inspector);
        AddExportPlugin(_export);
        AddChild(_project);
        AddToolMenuItem(Menu, Callable.From(_project.Open));
    }

    /// <inheritdoc/>
    public override void _ExitTree()
    {
        LocStudio.Stop();
        RemoveToolMenuItem(Menu);
        RemoveExportPlugin(_export);
        RemoveInspectorPlugin(_inspector);
    }

    /// <inheritdoc/>
    public void OnBeforeSerialize() => LocStudio.Stop();

    /// <inheritdoc/>
    public void OnAfterDeserialize()
    {
    }
}
#endif
