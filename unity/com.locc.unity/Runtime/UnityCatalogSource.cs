using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Locc.Uni
{
    /// <summary>Reads a bundled TextAsset. Start a load on the Unity thread.</summary>
    public sealed class UnityCatalogSource : ICatalogSource
    {
        public Task<ReadOnlyMemory<byte>> LoadAsync(string locale, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var asset = Resources.Load<TextAsset>("Locc/" + locale);
            if (asset == null)
            {
                throw new InvalidOperationException($"Missing catalog resource for '{locale}'.");
            }
            return Task.FromResult<ReadOnlyMemory<byte>>(asset.bytes);
        }
    }
}
