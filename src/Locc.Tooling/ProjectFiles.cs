using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using System.Threading;

namespace Locc.Tooling
{
    internal static class ProjectFiles
    {
        private static readonly JsonSerializerOptions s_json = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
            NewLine = "\n"
        };

        internal static byte[] Encode(JsonObject file)
        {
            ValidateUnicode(file);
            var bytes = Encoding.UTF8.GetBytes(file.ToJsonString(s_json) + "\n");
            if (bytes.Length > ProjectSnapshot.MaxFileBytes)
            {
                throw new ProjectError("E-LIMIT", "Write would exceed the shard size limit.");
            }
            return bytes;
        }

        internal static void RequireText(string text)
        {
            if (!CatalogRules.ValidText(text))
            {
                throw new ProjectError("E-SYNTAX", "NUL and unpaired UTF-16 surrogates are not allowed.");
            }
        }

        internal static void ValidateUnicode(JsonNode? node, int depth = 0)
        {
            if (depth > 32)
            {
                throw new ProjectError("E-LIMIT", "JSON nesting exceeds the authoring limit.");
            }
            if (node is JsonObject obj)
            {
                foreach (var (key, value) in obj)
                {
                    RequireText(key);
                    ValidateUnicode(value, depth + 1);
                }
            }
            else if (node is JsonArray array)
            {
                foreach (var item in array)
                {
                    ValidateUnicode(item, depth + 1);
                }
            }
            else if (node is JsonValue scalar && scalar.TryGetValue<string>(out var text))
            {
                RequireText(text);
            }
        }

        internal static JsonDocument ReadDocument(byte[] bytes)
        {
            var start = bytes.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0;
            return JsonDocument.Parse(bytes.AsMemory(start), new JsonDocumentOptions
            {
                AllowDuplicateProperties = false,
                MaxDepth = 32
            });
        }

        internal static JsonObject Parse(byte[] bytes)
        {
            using var document = ReadDocument(bytes);
            Schema.Require(document.RootElement.ValueKind == JsonValueKind.Object, "Expected an object.");
            return JsonObject.Create(document.RootElement.Clone())!;
        }

        internal static string Resolve(string root, string relative)
        {
            var path = root;
            foreach (var segment in relative.Split('/'))
            {
                if (segment is "" or "." or ".." || segment.Contains('\\') || Path.IsPathRooted(segment))
                {
                    throw new ProjectError("E-PATH", "Invalid relative path.");
                }
                path = Path.Combine(path, segment);
                if (new FileInfo(path).LinkTarget != null || new DirectoryInfo(path).LinkTarget != null)
                {
                    throw new ProjectError("E-PATH", "Authoring paths cannot traverse links.", relative);
                }
            }
            return path;
        }

        internal static FileStream Lock(string root)
        {
            var path = Resolve(root, ".loc/write.lock");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var elapsed = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    // Never unlink the lock. All writers must contend for the same inode, including after a crash.
                    return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException)
                {
                    if (elapsed.Elapsed >= TimeSpan.FromSeconds(5))
                    {
                        throw new ProjectError("E-LOCK", "The project is busy. Retry after the active writer finishes.");
                    }
                    Thread.Sleep(20);
                }
            }
        }

        internal static void Replace(string root, string relative, byte[] bytes)
        {
            var path = Resolve(root, relative);
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            var temporary = Path.Combine(directory, ".locc-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(bytes);
                    file.Flush(true);
                }
                if (!OperatingSystem.IsWindows() && File.Exists(path))
                {
                    File.SetUnixFileMode(temporary, File.GetUnixFileMode(path));
                }
                File.Move(temporary, path, true);
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
        }
    }
}
