using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Locc.Tooling
{
    /// <summary>Only the authoring inputs belong to the snapshot. Generated output never becomes an input.</summary>
    internal sealed class ProjectSnapshot
    {
        internal const int MaxFileBytes = 4 * 1024 * 1024;
        private const int MaxTotalBytes = 256 * 1024 * 1024;
        private const int MaxFiles = 4096;

        private readonly SortedDictionary<string, byte[]> _files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        private readonly string? _references;
        private int _totalBytes;

        internal ProjectSnapshot(string root, string? references = null, bool sourcesOnly = false)
        {
            Root = Path.GetFullPath(root);
            Read("loc.json");
            ReadDirectory("messages", 0);
            if (!sourcesOnly && Directory.Exists(Path.Combine(Root, "translations")))
            {
                ReadDirectory("translations", 0);
            }
            foreach (var optional in new[] { "context/characters.json", "glossary.json" })
            {
                if (File.Exists(Path.Combine(Root, optional)))
                {
                    Read(optional);
                }
            }
            if (references != null)
            {
                _references = Path.GetFullPath(references);
                Read(AssetReferences.Name, _references);
            }
        }

        internal ProjectSnapshot(ProjectSnapshot original, IEnumerable<(string Path, byte[]? Bytes)> writes)
        {
            Root = original.Root;
            foreach (var (name, bytes) in original.Files)
            {
                _files.Add(name, bytes);
                _totalBytes += bytes.Length;
            }
            foreach (var (name, bytes) in writes)
            {
                if (name.StartsWith(".loc/", StringComparison.Ordinal))
                {
                    continue;
                }
                _totalBytes -= _files.GetValueOrDefault(name)?.Length ?? 0;
                if (bytes == null)
                {
                    _files.Remove(name);
                }
                else
                {
                    _files[name] = bytes;
                    _totalBytes += bytes.Length;
                }
                // Each copy-first intermediate state must still be readable after a crash.
                if (_files.Count > MaxFiles || _totalBytes > MaxTotalBytes)
                {
                    throw new ProjectError("E-LIMIT", "An intermediate write would exceed the project limits.", name);
                }
            }
        }

        internal string Root { get; }

        internal IReadOnlyDictionary<string, byte[]> Files => _files;

        // Bind delayed confirmations to the exact inputs used by the operation without retaining the entire project.
        internal string? PreviewVersion(bool preview, string? expected, IReadOnlyDictionary<string, byte[]>? extra = null)
        {
            if (!preview && expected == null)
            {
                return null;
            }

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var inputs = extra == null ? _files.AsEnumerable() : _files.Concat(extra);
            foreach (var (path, bytes) in inputs)
            {
                hash.AppendData(Encoding.UTF8.GetBytes(path));
                hash.AppendData([0]);
                hash.AppendData(SHA256.HashData(bytes));
            }
            var version = Convert.ToHexString(hash.GetHashAndReset());
            if (expected != null && expected != version)
            {
                throw new ProjectError("E-INPUT-CHANGED", "The project changed. Preview the operation again.");
            }
            return version;
        }

        internal void Verify(bool sourcesOnly = false)
        {
            var other = new ProjectSnapshot(Root, _references, sourcesOnly);
            var count = sourcesOnly ? _files.Keys.Count(name => !name.StartsWith("translations/", StringComparison.Ordinal)) : _files.Count;
            if (count != other._files.Count || other._files.Any(file =>
                    !_files.TryGetValue(file.Key, out var bytes) || !file.Value.AsSpan().SequenceEqual(bytes)))
            {
                if (sourcesOnly)
                {
                    throw new ProjectError("E-CONFLICT", "Source or privacy context changed. Restart the run.");
                }
                throw new ProjectError("E-INPUT-CHANGED", "Source files changed during compilation.");
            }
        }

        private void ReadDirectory(string relative, int depth)
        {
            var path = Path.Combine(Root, relative);
            if (depth > 8 || !Directory.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            {
                throw new ProjectError("E-SCHEMA", "Missing, linked or deeply nested input directory.", relative);
            }
            foreach (var entry in Directory.EnumerateFileSystemEntries(path).Order(StringComparer.Ordinal))
            {
                var child = relative + "/" + Path.GetFileName(entry);
                if (Directory.Exists(entry))
                {
                    ReadDirectory(child, depth + 1);
                }
                else if (entry.EndsWith(".json", StringComparison.Ordinal))
                {
                    Read(child);
                }
            }
        }

        private void Read(string relative, string? externalPath = null)
        {
            var path = externalPath ?? Path.Combine(Root, relative);
            if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)
                || new DirectoryInfo(Path.GetDirectoryName(path)!).LinkTarget != null)
            {
                throw new ProjectError("E-SCHEMA", "Missing or linked input file.", relative);
            }
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var length = input.Length;
            if (_files.Count >= MaxFiles || length > MaxFileBytes || _totalBytes + length > MaxTotalBytes)
            {
                throw new ProjectError("E-LIMIT", "Project input limit exceeded.", relative);
            }
            var bytes = new byte[length];
            input.ReadExactly(bytes);
            _totalBytes += bytes.Length;
            _files.Add(relative, bytes);
        }
    }
}
