using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    /// <summary>Publishes a complete generation. Refuses to replace edited files or unrelated output directories.</summary>
    public static class CatalogWriter
    {
        private const string ManifestName = BuildArtifacts.Manifest;

        /// <summary>Publishes a complete build to a new or unchanged managed directory. A dry run only validates.</summary>
        public static void Publish(BuildResult result, string path, bool dryRun = false)
        {
            var snapshot = result.Snapshot;
            var catalogs = result.ValidatedCatalogs;
            if (!result.Success || catalogs.Count == 0 || snapshot == null)
            {
                throw new InvalidOperationException("No complete build to publish.");
            }
            var output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var parent = Path.GetDirectoryName(output);
            if (string.IsNullOrEmpty(parent) || File.Exists(output) || new DirectoryInfo(output).LinkTarget != null)
            {
                throw new IOException("Expected an output directory.");
            }
            ProjectPaths.CheckOutput(snapshot.Root, output);

            var manifest = Encoding.UTF8.GetString(result.Artifacts[ManifestName]);
            var previous = Inspect(output);
            if (dryRun || manifest == previous)
            {
                snapshot.Verify();
                return;
            }

            Directory.CreateDirectory(parent);
            var prefix = Path.Combine(parent, ".locc-" + Guid.NewGuid().ToString("N"));
            var stage = prefix + ".new";
            var backup = prefix + ".old";
            Directory.CreateDirectory(stage);
            try
            {
                foreach (var (relative, bytes) in result.Artifacts)
                {
                    var filename = Path.Combine(stage, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(filename)!);
                    File.WriteAllBytes(filename, bytes);
                }

                using var held = ProjectFiles.Lock(snapshot.Root);
                snapshot.Verify();
                if (Inspect(output) != previous)
                {
                    throw new IOException("The output changed during staging.");
                }
                if (Directory.Exists(output))
                {
                    Directory.Move(output, backup);
                }
                try
                {
                    Directory.Move(stage, output);
                }
                catch
                {
                    if (Directory.Exists(backup) && !Directory.Exists(output))
                    {
                        Directory.Move(backup, output);
                    }
                    throw;
                }
                if (Directory.Exists(backup) && Inspect(backup) == previous)
                {
                    Directory.Delete(backup, true);
                }
            }
            finally
            {
                if (Directory.Exists(stage))
                {
                    Directory.Delete(stage, true);
                }
            }
        }

        private static string? Inspect(string output)
        {
            if (!Directory.Exists(output))
            {
                return null;
            }
            RequireOwned(output);
            if (!Directory.EnumerateFileSystemEntries(output).Any())
            {
                return "";
            }

            var manifest = Path.Combine(output, ManifestName);
            var catalogs = Path.Combine(output, "catalogs");
            if (!File.Exists(manifest) || !Directory.Exists(catalogs))
            {
                throw new IOException("Not a managed output directory.");
            }
            RequireOwned(manifest);
            RequireOwned(catalogs);
            if (new FileInfo(manifest).Length > 4 * 1024 * 1024)
            {
                throw new IOException("Invalid output manifest.");
            }
            try
            {
                var text = File.ReadAllText(manifest, new UTF8Encoding(false, true));
                using var parsed = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
                var root = parsed.RootElement;
                if (root.Text("generator") != BuildArtifacts.Version)
                {
                    throw new IOException("Not a managed output directory.");
                }
                InspectArtifacts(output, root);
                return text;
            }
            catch (Exception error) when (error is ProjectError or JsonException or InvalidOperationException or ArgumentException)
            {
                throw new IOException("Invalid output manifest.", error);
            }
        }

        private static void InspectArtifacts(string output, JsonElement root)
        {
            root.Fields("generator", "formatVersion", "messageFormat", "cldr", "profile", "inputs", "outputs");
            if (!root.Field("formatVersion", JsonValueKind.Number).TryGetInt32(out var version) || version != 1
                || root.Text("messageFormat") != "game-v1" || root.Text("cldr") != CldrData.Version
                || root.Text("profile") is not ("dev" or "release"))
            {
                throw new IOException("Unsupported output manifest.");
            }
            var inputs = root.Field("inputs", JsonValueKind.Object);
            if (!inputs.TryGetProperty("loc.json", out _) ||
                !inputs.EnumerateObject().Any(field => field.Name.StartsWith("messages/", StringComparison.Ordinal)))
            {
                throw new IOException("Invalid input manifest.");
            }
            foreach (var input in inputs.EnumerateObject())
            {
                if (input.Value.GetString() is not string hash || hash.Length != 64 || !hash.All(char.IsAsciiHexDigitLower))
                {
                    throw new IOException("Invalid input digest.");
                }
            }
            var hashes = root.Field("outputs", JsonValueKind.Object);
            var expected = new HashSet<string>(StringComparer.Ordinal) { "index.json", "L.g.cs", "report.json" };
            var allowedDirectories = new HashSet<string>(StringComparer.Ordinal) { "catalogs", "charset" };
            var locales = 0;
            foreach (var item in hashes.EnumerateObject())
            {
                var parts = item.Name.Split('/');
                if (parts.Length == 3 && parts[0] == "catalogs" && parts[2] == "common.json" && CldrData.Supports(parts[1]))
                {
                    allowedDirectories.Add($"catalogs/{parts[1]}");
                    expected.Add($"charset/{parts[1]}.txt");
                    expected.Add(item.Name);
                    locales++;
                }
            }
            if (locales == 0 || hashes.EnumerateObject().Count() != expected.Count)
            {
                throw new IOException("Unexpected output manifest contents.");
            }
            CheckDirectory(output, "", expected, allowedDirectories, hashes);
            if (expected.Count != 0 || allowedDirectories.Count != 0)
            {
                throw new IOException("Incomplete build output.");
            }
        }

        private static void CheckDirectory(string directory, string prefix, HashSet<string> expected,
            HashSet<string> allowedDirectories, JsonElement hashes)
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                RequireOwned(path);
                var relative = prefix + Path.GetFileName(path);
                if (relative == ManifestName)
                {
                    continue;
                }
                if (Directory.Exists(path))
                {
                    if (!allowedDirectories.Remove(relative))
                    {
                        throw new IOException("Unexpected output subdirectory.");
                    }
                    CheckDirectory(path, relative + "/", expected, allowedDirectories, hashes);
                    continue;
                }
                if (!expected.Remove(relative) || !hashes.TryGetProperty(relative, out var digest))
                {
                    throw new IOException("Unexpected output file.");
                }
                using var stream = File.OpenRead(path);
                if (Convert.ToHexStringLower(SHA256.HashData(stream)) != digest.GetString())
                {
                    throw new IOException("The previous output has been edited.");
                }
            }
        }

        private static void RequireOwned(string path)
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            {
                throw new IOException("Linked entries cannot be replaced.");
            }
        }
    }
}
