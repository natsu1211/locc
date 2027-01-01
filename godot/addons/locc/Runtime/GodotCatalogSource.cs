using System;
using System.Threading;
using System.Threading.Tasks;

namespace Locc.Gdt;

/// <summary>Loads the raw JSON included in both the project and the exported PCK.</summary>
public sealed class GodotCatalogSource : ICatalogSource
{
    private readonly string _directory;

    /// <summary>Reads from the player PCK or an isolated directory during editor preview.</summary>
    public GodotCatalogSource(string directory = "res://catalogs")
    {
        _directory = directory;
    }

    /// <inheritdoc/>
    public Task<ReadOnlyMemory<byte>> LoadAsync(string locale, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var bytes = Godot.FileAccess.GetFileAsBytes($"{_directory}/{locale}/common.json");
        return Task.FromResult<ReadOnlyMemory<byte>>(bytes);
    }
}
