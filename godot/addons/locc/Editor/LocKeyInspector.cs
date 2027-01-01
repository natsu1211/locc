#if TOOLS
#nullable enable

using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Locc.Gdt;

[Tool]
internal partial class LocKeyInspector : EditorInspectorPlugin
{
    private readonly List<FoldableContainer> _sections = new();

    internal LocProject Project { private get; set; } = null!;

    public override bool _CanHandle(GodotObject @object)
    {
        // Godot exposes shared export fields through a proxy when several nodes are selected.
        return @object is LocalizedLabel || @object.IsClass("MultiNodeEdit") &&
            EditorInterface.Singleton.GetSelection().GetSelectedNodes().Any(node => node is LocalizedLabel);
    }

    public override void _ParseBegin(GodotObject @object)
    {
        if (@object is LocalizedLabel label)
        {
            var binding = new LocBindingPanel(label, Project);
            AddCustomControl(binding.View);
        }
    }

    public override void _ParseCategory(GodotObject @object, string category)
    {
        if (category is not (nameof(LocalizedLabel) or nameof(Node)))
        {
            return;
        }
        // A mixed selection still hides the binding identity, but keeps the common Node controls.
        if (@object is not LocalizedLabel && EditorInterface.Singleton.GetSelection().GetSelectedNodes().Any(node => node is not LocalizedLabel))
        {
            return;
        }
        var fonts = category == nameof(LocalizedLabel);
        var section = new FoldableContainer
        {
            Name = fonts ? "LocFonts" : "LocAdvanced",
            AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled,
            Folded = true
        };

        void Translate()
        {
            section.Title = fonts ? LocUi.Fonts : LocUi.Text("Advanced Settings", "高级设置", "詳細設定");
        }

        Translate();
        section.TreeEntered += () => Project.LanguageChanged += Translate;
        section.TreeExiting += () => Project.LanguageChanged -= Translate;
        _sections.Add(section);
        AddCustomControl(section);
    }

    public override void _ParseEnd(GodotObject @object)
    {
        foreach (var section in _sections)
        {
            GroupProperties(section);
        }
        _sections.Clear();
    }

    private static void GroupProperties(FoldableContainer section)
    {
        // Godot inserts the category header before _ParseCategory and finishes the metadata row before _ParseEnd.
        var parent = section.GetParent();
        var index = section.GetIndex();
        var header = parent.GetChild<Control>(index - 1);
        if (header.IsClass("EditorInspectorCategory"))
        {
            header.Hide();
        }
        // Only the section title follows locc's language. The original editors follow the Godot UI.
        var rows = new VBoxContainer
        {
            AutoTranslateMode = parent.CanAutoTranslate() ? Node.AutoTranslateModeEnum.Always : Node.AutoTranslateModeEnum.Disabled
        };
        section.AddChild(rows);
        foreach (var row in parent.GetChildren().Skip(index + 1).OfType<Control>())
        {
            if (row.IsClass("EditorInspectorCategory"))
            {
                // MultiNodeEdit ends with an empty RefCounted header.
                if (row == parent.GetChild(-1))
                {
                    row.Hide();
                }
                break;
            }
            row.Reparent(rows, false);
        }
        section.Visible = rows.GetChildCount() > 0;
    }

    public override bool _ParseProperty(GodotObject @object, Variant.Type type, string name, PropertyHint hintType,
        string hintString, PropertyUsageFlags usageFlags, bool wide)
    {
        // Select and Clear change both properties together in a single undo action.
        return name is nameof(LocalizedLabel.MessageUuid) or nameof(LocalizedLabel.KeyHint);
    }
}
#endif
