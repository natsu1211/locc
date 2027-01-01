using System;
using System.Threading;
using System.Threading.Tasks;

namespace Locc
{
    /// <summary>Supplies a complete, immutable UTF-8 catalog. The host owns all I/O.</summary>
    public interface ICatalogSource
    {
        /// <summary>Returns a complete catalog for the requested locale and honors cancellation while reading.</summary>
        Task<ReadOnlyMemory<byte>> LoadAsync(string locale, CancellationToken cancellationToken);
    }
}
