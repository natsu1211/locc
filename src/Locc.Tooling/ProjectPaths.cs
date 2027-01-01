using System;
using System.IO;

namespace Locc.Tooling
{
    /// <summary>Directory identities shared by catalog publishing and game project setup.</summary>
    public static class ProjectPaths
    {
        /// <summary>Resolve links, including linked ancestors, before comparing roots or computing relative references.</summary>
        public static string Resolve(string path) => PhysicalPath(Path.GetFullPath(path), 32);

        /// <summary>Rejects destinations that would become project inputs or write into private project state.</summary>
        public static void CheckOutput(string project, string output)
        {
            var root = Resolve(project);
            var target = Resolve(output) + Path.DirectorySeparatorChar;
            var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            foreach (var subtree in new[] { "loc.json", "glossary.json", "messages", "translations", "context", "memory", ".loc", ".git" })
            {
                var inputs = Path.Combine(root, subtree) + Path.DirectorySeparatorChar;
                if (target.StartsWith(inputs, comparison))
                {
                    throw new IOException("Choose an output outside the project inputs.");
                }
            }
        }

        /// <summary>Tests whether a file, including a link to an existing file, is inside a managed output.</summary>
        public static bool Contains(string directory, string file)
        {
            var root = Resolve(directory);
            var target = Resolve(file);
            var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            return target.Equals(root, comparison) || target.StartsWith(root + Path.DirectorySeparatorChar, comparison);
        }

        private static string PhysicalPath(string path, int remaining)
        {
            if (remaining == 0)
            {
                throw new IOException("Too many directory links.");
            }
            var root = Path.GetPathRoot(path)!;
            var current = root;
            foreach (var segment in path.Substring(root.Length).Split(Path.DirectorySeparatorChar))
            {
                var entry = new DirectoryInfo(Path.Combine(current, segment));
                // An absolute link can reintroduce an alias in its parent, e.g. /var on macOS.
                current = entry.LinkTarget == null
                    ? entry.FullName
                    : PhysicalPath(entry.ResolveLinkTarget(true)!.FullName, remaining - 1);
            }
            var physical = Path.TrimEndingDirectorySeparator(current);
            return OperatingSystem.IsMacOS() ? physical.Normalize() : physical;
        }
    }
}
