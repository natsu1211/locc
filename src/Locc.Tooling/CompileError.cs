using System;

namespace Locc.Tooling
{
    /// <summary>A deterministic message error at a zero-based UTF-16 offset.</summary>
    public sealed class CompileError : Exception
    {
        internal CompileError(string code, int offset, string detail)
            : base(detail)
        {
            Code = code;
            Offset = offset;
        }

        /// <summary>Stable code identifying the failed profile or syntax rule.</summary>
        public string Code { get; }

        /// <summary>Zero-based offset in UTF-16 code units of the decoded message.</summary>
        public int Offset { get; }
    }
}
