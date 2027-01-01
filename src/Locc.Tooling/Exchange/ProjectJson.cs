using System;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace Locc.Tooling
{
    /// <summary>Exports saved authoring inputs without reserializing their contents.</summary>
    public static class ProjectJson
    {
        /// <summary>Maximum UTF-8 input size for a single JSON file.</summary>
        public const int MaxFileBytes = ProjectSnapshot.MaxFileBytes;

        /// <summary>Returns one exact project-relative JSON file, or a ZIP of all authoring inputs if file is omitted.</summary>
        public static ReadOnlyMemory<byte> Export(string directory, string? file = null)
        {
            var project = new AuthoringProject(directory, allowEmpty: true);
            var snapshot = project.Snapshot;
            snapshot.Verify();
            if (file != null)
            {
                if (!snapshot.Files.TryGetValue(file, out var bytes))
                {
                    throw new ProjectError("E-REF-MISSING", "Select a JSON file from the current project.");
                }
                return bytes;
            }

            using var output = new MemoryStream();
            using (var archive = new ZipArchive(output, ZipArchiveMode.Create, true))
            {
                // An initialized project requires messages/ even before the first definition exists.
                if (!project.Sources.Any())
                {
                    Add(archive, "messages/", Array.Empty<byte>());
                }
                foreach (var (path, data) in snapshot.Files)
                {
                    Add(archive, path, data);
                }
            }
            return output.GetBuffer().AsMemory(0, (int)output.Length);
        }

        private static void Add(ZipArchive archive, string path, byte[] data)
        {
            // A literal backslash on Unix becomes a directory separator on Windows.
            if (path.Contains('\\') || path.Contains(':'))
            {
                throw new ProjectError("E-PATH", "Rename this file before exporting a portable archive.", path);
            }
            var entry = archive.CreateEntry(path);
            entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
            using var stream = entry.Open();
            stream.Write(data);
        }
    }
}
