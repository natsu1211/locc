#nullable enable

using System;
using System.Threading;
using Godot;

namespace Locc.Gdt;

/// <summary>Autoload that coalesces snapshot notifications on the Godot thread.</summary>
public partial class LocHost : Node
{
    private int _pending;
    private long _publication;

    internal long Publication => Volatile.Read(ref _publication);

    public Localizer Localizer { get; } = new Localizer(new GodotCatalogSource());

    public event Action? Refreshed;

    public override void _EnterTree()
    {
        Localizer.Changed += RequestRefresh;
    }

    public override void _ExitTree()
    {
        Localizer.Changed -= RequestRefresh;
    }

    private void RequestRefresh()
    {
        Interlocked.Increment(ref _publication);
        if (Interlocked.Exchange(ref _pending, 1) == 0)
        {
            Callable.From(Refresh).CallDeferred();
        }
    }

    private void Refresh()
    {
        Interlocked.Exchange(ref _pending, 0);
        if (IsInsideTree())
        {
            Refreshed?.Invoke();
        }
    }
}
