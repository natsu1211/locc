using System.Text.Json;

namespace Locc.Tooling
{
    internal sealed class TranslationEntry
    {
        internal TranslationEntry(string id, string file, string locale, JsonElement entry)
        {
            File = file;
            Comment = entry.Text("comment", "");
            ProjectFiles.RequireText(Comment);
            if (entry.TryGetProperty("current", out var current))
            {
                Current = new Translation(id, file, locale, "current", current);
            }
            if (entry.TryGetProperty("candidate", out var candidate))
            {
                Candidate = new Translation(id, file, locale, "candidate", candidate);
            }
        }

        internal string File { get; }

        internal string Comment { get; }

        internal Translation? Current { get; }

        internal Translation? Candidate { get; }
    }
}
