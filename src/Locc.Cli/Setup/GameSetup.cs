using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using Locc.Tooling;

namespace Locc.Cli
{
    internal sealed class GameSetup
    {
        private readonly string _root;
        private readonly CancellationToken _cancellation;
        private readonly Dictionary<string, (byte[]? Before, byte[]? After)> _changes = new();

        internal GameSetup(CommandLine command, CancellationToken cancellation)
        {
            _cancellation = cancellation;
            _root = ProjectPaths.Resolve(command.Get("--host") ?? Environment.CurrentDirectory);
            Engine = command.KeyCount == 0 ? GameDirectory.Engine(_root) : command.Key;
            Data = new GameData(command, _root, Engine);
            Project = Relative(Data.DirectoryPath);
        }

        internal string Engine { get; }

        internal GameData Data { get; }

        internal string Project { get; }

        internal string[] Removed => _changes.Where(pair => pair.Value.After == null).Select(pair => pair.Key).ToArray();

        private string Relative(string path) => Path.GetRelativePath(_root, path).Replace('\\', '/');

        internal string ProjectFile()
        {
            var projects = Directory.GetFiles(_root, "*.csproj");
            if (projects.Length != 1)
            {
                throw new SetupException("Expected one Godot C# project file in the game root.");
            }
            return Path.GetFileName(projects[0]);
        }

        internal string Target(string file)
        {
            var path = _root;
            foreach (var segment in file.Split('/'))
            {
                if (segment is "" or "." or ".." || segment.Contains('\\') || segment.Contains(':'))
                {
                    throw new SetupException("Expected a path inside the game.");
                }
                if (File.Exists(path))
                {
                    throw new SetupException($"A file blocks the installation directory for {file}.");
                }
                path = Path.Combine(path, segment);
                if (new FileInfo(path).LinkTarget != null)
                {
                    throw new SetupException($"Cannot install through a link at {file}.");
                }
            }
            return path;
        }

        internal void Add(string relative, byte[] bytes, Func<byte[], bool>? owned = null)
        {
            var path = Target(relative);
            if (File.Exists(path))
            {
                var current = File.ReadAllBytes(path);
                if (current.AsSpan().SequenceEqual(bytes))
                {
                    return;
                }
                if (owned?.Invoke(current) != true)
                {
                    throw new SetupException($"Existing file differs from the setup output at {relative}.");
                }
                _changes.Add(relative, (current, bytes));
                return;
            }
            if (Directory.Exists(path))
            {
                throw new SetupException($"Expected a file at {relative}.");
            }
            _changes.Add(relative, (null, bytes));
        }

        private void Remove(string relative)
        {
            _changes.Add(relative, (File.ReadAllBytes(Target(relative)), null));
        }

        // The adapter folder belongs to locc. Version control keeps the previous contents.
        private void Sync(string folder, IReadOnlyDictionary<string, byte[]> files)
        {
            foreach (var (name, bytes) in files)
            {
                var binary = name.EndsWith(".dll", StringComparison.Ordinal);
                var path = Target(folder + "/" + name);
                if (binary || !File.Exists(path) || !SameText(File.ReadAllBytes(path), bytes))
                {
                    Add(folder + "/" + name, bytes, _ => true);
                }
            }
            var root = Target(folder);
            if (!Directory.Exists(root))
            {
                return;
            }
            var scan = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            var types = files.Keys.Select(Path.GetExtension).ToHashSet(StringComparer.Ordinal);
            var shipped = files.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var other = Directory.EnumerateFiles(root, "*", scan).Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
                .Where(name => !shipped.Contains(name)).ToLookup(IsStale);
            foreach (var name in other[true])
            {
                // Unity also writes metadata for files and folders that the adapter does not own.
                var asset = name.EndsWith(".meta", StringComparison.Ordinal) ? name[..^5] : null;
                if (asset == null || !other[false].Any(kept => kept == asset || kept.StartsWith(asset + "/", StringComparison.Ordinal)))
                {
                    Remove(folder + "/" + name);
                }
            }

            bool IsStale(string name)
            {
                return types.Contains(Path.GetExtension(name)) && !name.Split('/').Any(part => part.StartsWith('.'));
            }
        }

        private static bool SameText(byte[] left, byte[] right)
        {
            return Encoding.UTF8.GetString(left).ReplaceLineEndings("\n") == Encoding.UTF8.GetString(right).ReplaceLineEndings("\n");
        }

        internal void Edit(string relative, Func<byte[], byte[]> transform)
        {
            var path = Target(relative);
            if (!File.Exists(path))
            {
                throw new SetupException($"Missing game project file {relative}.");
            }
            var original = File.ReadAllBytes(path);
            var bytes = transform(original);
            if (!original.AsSpan().SequenceEqual(bytes))
            {
                _changes.Add(relative, (original, bytes));
            }
        }

        private void CheckAccessors(string directory, string destination)
        {
            var scan = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
            };
            foreach (var file in Directory.EnumerateFiles(directory, "L.g.cs", scan))
            {
                var relative = Relative(file);
                if (relative == destination || relative.Split('/').Any(part => part is ".godot" or "obj" or "bin"))
                {
                    continue;
                }
                if (IsAccessor(File.ReadAllBytes(file)))
                {
                    throw new SetupException($"Another locc accessor exists at {relative}. Use the existing path or move it before setup.");
                }
            }
        }

        private static bool IsAccessor(byte[] bytes)
        {
            using var reader = new StreamReader(new MemoryStream(bytes));
            return reader.ReadLine() == "// <auto-generated/>" && reader.ReadLine() == "namespace Locc";
        }

        private static bool IsCatalog(byte[] bytes, string locale)
        {
            try
            {
                return JsonNode.Parse(bytes) is JsonObject catalog && catalog["profile"]?.ToString() == "game-v1" &&
                    catalog["locale"]?.ToString() == locale;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private void AddGenerated(BuildResult build, bool unity, string accessors)
        {
            var before = _changes.Count;
            Add(accessors, build.GetArtifact("L.g.cs"), IsAccessor);
            foreach (var (locale, catalog) in build.Catalogs)
            {
                Add(unity ? $"Assets/LoccGenerated/Resources/Locc/{locale}.bytes" : $"catalogs/{locale}/common.json", catalog,
                    bytes => IsCatalog(bytes, locale));
            }
            if (!unity)
            {
                return;
            }
            Add("Library/Locc/index.json", build.GetArtifact("index.json"), _ => true);
            // The editor adopts the files published below when it has no record of its own.
            const string Staged = "Library/Locc/staged.sha256";
            if (_changes.Count != before && File.Exists(Target(Staged)))
            {
                Remove(Staged);
            }
        }

        internal string[] Install(bool dryRun)
        {
            var unity = Engine == "unity";
            var build = Data.Build;
            var locales = build?.Catalogs.Keys ?? Array.Empty<string>();
            var adapter = Adapter.Read(AppContext.BaseDirectory, Engine);
            var folder = Adapter.Folder(Engine);
            var installed = Adapter.Installed(Engine, Target(folder));
            if (installed > Version.Parse(Program.ProductVersion))
            {
                throw new SetupException($"The game uses the locc {installed} adapter, but this CLI is {Program.ProductVersion}. " +
                    "Run \"dotnet tool restore\" and start setup with \"dotnet locc setup\".");
            }
            if (unity)
            {
                UnitySetup.Configure(this, locales);
            }
            else
            {
                if (ProjectPaths.Contains(_root, Data.DirectoryPath))
                {
                    Add(Project + "/.gdignore", Array.Empty<byte>());
                }
                GodotSetup.Configure(this, locales, Encoding.UTF8.GetString(adapter["Runtime/LocHost.cs.uid"]).Trim());
            }
            Sync(folder, adapter);

            var accessors = unity ? "Assets/LoccGenerated/L.g.cs" : "Generated/L.g.cs";
            CheckAccessors(unity ? Target("Assets") : _root, accessors);
            if (build != null)
            {
                AddGenerated(build, unity, accessors);
            }
            else if (File.Exists(Target(accessors)))
            {
                throw new SetupException("Found generated accessors without source messages. Restore the authoring project first.");
            }

            var files = _changes.Where(pair => pair.Value.After != null).Select(pair => pair.Key)
                .Concat(Data.InitialFiles.Select(file => Project + "/" + file)).ToList();
            if (build != null)
            {
                var generated = unity ? "Library/Locc/generated" : ".godot/locc/dev";
                var manifest = Target(generated + "/build-manifest.json");
                if (!File.Exists(manifest) || !File.ReadAllBytes(manifest).AsSpan().SequenceEqual(build.GetArtifact("build-manifest.json")))
                {
                    files.Add(generated + "/");
                }
                CatalogWriter.Publish(build, Target(generated), true);
            }
            if (!dryRun)
            {
                Apply();
            }
            return files.ToArray();
        }

        private void Apply()
        {
            var written = new Stack<string>();
            var created = new Stack<string>();
            var completed = false;
            try
            {
                foreach (var file in _changes.Keys.Where(file => !IsSetting(file)))
                {
                    Commit(file);
                }
                if (Engine == "godot")
                {
                    // Godot disables a C# plugin whose assembly is missing, so build before enabling it.
                    SetupDotnet.Run(_root, _cancellation, "restore", ProjectFile(), "-p:NuGetAudit=false");
                    SetupDotnet.Run(_root, _cancellation, "build", ProjectFile(), "--no-restore", "-p:UseSharedCompilation=false");
                }
                foreach (var file in _changes.Keys.Where(IsSetting))
                {
                    Commit(file);
                }
                _cancellation.ThrowIfCancellationRequested();
                if (Data.Build != null)
                {
                    var generated = Engine == "unity" ? "Library/Locc/generated" : ".godot/locc/dev";
                    CatalogWriter.Publish(Data.Build, Target(generated));
                }
                Data.Initialize();
                completed = true;
            }
            finally
            {
                if (!completed)
                {
                    foreach (var file in written)
                    {
                        var change = _changes[file];
                        var path = Target(file);
                        if (Matches(path, change.After))
                        {
                            Replace(path, change.After, change.Before);
                        }
                    }
                    foreach (var directory in created.Where(directory => !Directory.EnumerateFileSystemEntries(directory).Any()))
                    {
                        Directory.Delete(directory);
                    }
                }
                PruneAdapter();
            }

            void PruneAdapter()
            {
                // Unity would keep creating metadata for directories left empty here.
                var root = Target(Adapter.Folder(Engine));
                foreach (var file in _changes.Keys.Where(file => file.StartsWith(Adapter.Folder(Engine) + "/", StringComparison.Ordinal)))
                {
                    var directory = Path.GetDirectoryName(Target(file))!;
                    while (directory.Length >= root.Length && Directory.Exists(directory) &&
                        !Directory.EnumerateFileSystemEntries(directory).Any())
                    {
                        Directory.Delete(directory);
                        directory = Path.GetDirectoryName(directory)!;
                    }
                }
            }

            void Commit(string file)
            {
                _cancellation.ThrowIfCancellationRequested();
                var change = _changes[file];
                var path = Target(file);
                var missing = new Stack<string>();
                for (var directory = Path.GetDirectoryName(path)!; !Directory.Exists(directory); directory = Path.GetDirectoryName(directory)!)
                {
                    missing.Push(directory);
                }
                foreach (var directory in missing)
                {
                    Directory.CreateDirectory(directory);
                    created.Push(directory);
                }
                Replace(path, change.Before, change.After);
                written.Push(file);
            }
        }

        private static bool IsSetting(string file) => file is "project.godot" or "LoccSettings.json";

        private static bool Matches(string path, byte[]? expected)
        {
            return expected == null ? !File.Exists(path) : File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(expected);
        }

        private static void Replace(string path, byte[]? before, byte[]? after)
        {
            if (after == null)
            {
                if (!Matches(path, before))
                {
                    throw new SetupException($"The game changed during setup at {Path.GetFileName(path)}.");
                }
                File.Delete(path);
                return;
            }
            // Restoring a removed file may need the folder that setup emptied.
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, after);
                if (!Matches(path, before))
                {
                    throw new SetupException($"The game changed during setup at {Path.GetFileName(path)}.");
                }
                File.Move(temporary, path, before != null);
            }
            finally
            {
                File.Delete(temporary);
            }
        }
    }
}
