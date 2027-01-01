using System;

namespace Locc.Tooling
{
    /// <summary>A location in a source file. Message positions refer to the decoded MF2 string.</summary>
    public sealed class Diagnostic
    {
        /// <summary>Creates a structured diagnostic. Locations are one-based and default to the start of the input.</summary>
        public Diagnostic(string code, string message, string file = "", string? id = null, string? key = null,
            string? locale = null, int line = 1, int column = 1, bool warning = false, string? slot = null)
        {
            Code = code;
            Message = message;
            File = file;
            Id = id;
            Key = key;
            Locale = locale;
            Slot = slot;
            Line = line;
            Column = column;
            Severity = warning ? "warning" : "error";
        }

        /// <summary>Stable identifier shared by the CLI and tooling clients.</summary>
        public string Code { get; }

        /// <summary>The effective severity after slot isolation and profile policy.</summary>
        public string Severity { get; }

        /// <summary>Human-readable explanation of the failing condition.</summary>
        public string Message { get; }

        /// <summary>Project-relative file path, or an empty string for a project-wide finding.</summary>
        public string File { get; }

        /// <summary>Message UUID when the input can be identified.</summary>
        public string? Id { get; }

        /// <summary>Current readable key when known.</summary>
        public string? Key { get; }

        /// <summary>Language concerned by this finding.</summary>
        public string? Locale { get; }

        /// <summary>Translation slot name, or null for a finding outside a translation.</summary>
        public string? Slot { get; }

        /// <summary>One-based line in the decoded message or malformed JSON input.</summary>
        public int Line { get; }

        /// <summary>One-based UTF-16 column in a pattern, or byte column for a JSON parse error.</summary>
        public int Column { get; }

        internal static Diagnostic At(CompileError error, Definition definition, string file, string locale,
            string pattern, bool warning, string? slot = null)
        {
            var line = 1;
            var column = 1;
            for (var i = 0; i < Math.Min(pattern.Length, error.Offset); i++)
            {
                if (pattern[i] == '\r' || pattern[i] == '\n')
                {
                    if (pattern[i] == '\r' || i == 0 || pattern[i - 1] != '\r')
                    {
                        line++;
                    }
                    column = 1;
                }
                else
                {
                    column++;
                }
            }
            return new Diagnostic(error.Code, error.Message, file, definition.Id, definition.Key, locale, line, column, warning, slot);
        }
    }
}
