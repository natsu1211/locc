using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    // The bytes used for preview verification must be the bytes consumed by the prompt and evaluation.
    internal sealed class AiInputs
    {
        private const string BriefFile = "context/project.md";
        private readonly SortedDictionary<string, byte[]> _files = new(StringComparer.Ordinal);
        private readonly string _locale;

        internal AiInputs(AuthoringProject project, AiOptions options)
        {
            _locale = options.Operation == "lint-source" ? "" : project.Reader.Config.Locale(options.Locale);
            Capture(BriefFile);
            if (_locale != "")
            {
                Capture($"context/style/{_locale}.md");
            }
            if (options.Operation is "translate" or "review")
            {
                Capture($"memory/{_locale}.jsonl");
            }
            if (options.Operation == "eval")
            {
                Capture($"eval/{_locale}.json");
            }

            void Capture(string relative)
            {
                var path = ProjectFiles.Resolve(project.Snapshot.Root, relative);
                if (File.Exists(path))
                {
                    _files.Add(relative, File.ReadAllBytes(path));
                }
            }
        }

        internal IReadOnlyDictionary<string, byte[]> Files => _files;

        internal string Brief => Text(BriefFile);

        internal string Style => Text($"context/style/{_locale}.md");

        internal IEnumerable<JsonObject> Corrections => ReviewEvent.Parse(Text($"memory/{_locale}.jsonl").Split('\n'));

        internal JsonObject Evaluation()
        {
            var path = $"eval/{_locale}.json";
            if (!_files.TryGetValue(path, out var bytes))
            {
                throw new ProjectError("E-REF-MISSING", "Expected an evaluation file.", path);
            }
            return ProjectFiles.Parse(bytes);
        }

        private string Text(string path)
        {
            if (!_files.TryGetValue(path, out var bytes))
            {
                return "";
            }
            using var reader = new StreamReader(new MemoryStream(bytes));
            return reader.ReadToEnd();
        }
    }
}
