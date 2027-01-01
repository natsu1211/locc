using System;

namespace Locc
{
    /// <summary>The supplied bytes cannot safely be published as a catalog.</summary>
    public sealed class CatalogException : FormatException
    {
        internal CatalogException(string detail, int offset = 0)
            : base(detail)
        {
            Offset = offset;
        }

        /// <summary>Zero-based UTF-16 offset in the decoded catalog, or zero if no location is available.</summary>
        public int Offset { get; }
    }
}
