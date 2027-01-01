using System.IO;

namespace Locc.Tooling
{
    /// <summary>A stable diagnostic for a failed authoring operation.</summary>
    public sealed class ProjectError : IOException
    {
        internal ProjectError(string code, string detail, string file = "")
            : this(new Diagnostic(code, detail, file))
        {
        }

        internal ProjectError(Diagnostic diagnostic)
            : base(diagnostic.Message)
        {
            Diagnostic = diagnostic;
        }

        /// <summary>Full diagnostic, including message and slot information when available.</summary>
        public Diagnostic Diagnostic { get; }

        /// <summary>Stable error code suitable for conditional handling.</summary>
        public string Code => Diagnostic.Code;

        /// <summary>Project-relative file, or an empty string for a project-wide error.</summary>
        public string File => Diagnostic.File;
    }
}
