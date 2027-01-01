using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEditor;
using UnityEditor.Build;

namespace Locc.Uni
{
    // The CLI can advance without publishing (for example, when a player has stale accessors).
    // Remember the last files actually staged in Assets independently of that working directory.
    internal sealed class LocStage
    {
        private readonly LocSettings _settings;
        private readonly string _record;
        private readonly List<string> _hashes = new List<string>();
        private readonly List<(string Path, string Source, string Before)> _changes = new List<(string, string, string)>();
        private readonly List<(string Path, string Hash)> _unchanged = new List<(string, string)>();
        private bool _scriptChanged;

        internal LocStage(LocSettings settings)
        {
            _settings = settings;
            _record = Path.Combine(Path.GetDirectoryName(settings.Output), "staged.sha256");
            if (File.Exists(_record))
            {
                _hashes.AddRange(File.ReadAllLines(_record));
                return;
            }

            // Adopt the installer's generation or the source sample's bootstrap before the first build.
            var root = File.Exists(Path.Combine(settings.Output, "build-manifest.json")) ? settings.Output : settings.Bootstrap;
            if (File.Exists(Path.Combine(root, "build-manifest.json")))
            {
                _hashes.Add("L.g.cs " + Hash(Path.Combine(root, "L.g.cs")));
                foreach (var directory in Directory.GetDirectories(Path.Combine(root, "catalogs")))
                {
                    _hashes.Add(Path.GetFileName(directory) + ".bytes " + Hash(Path.Combine(directory, "common.json")));
                }
                File.WriteAllLines(_record, _hashes);
            }
        }

        private static string Hash(string file)
        {
            using var stream = File.OpenRead(file);
            using var sha = SHA256.Create();
            return Convert.ToBase64String(sha.ComputeHash(stream));
        }

        internal bool PrepareAccessors(bool generate)
        {
            var ready = Plan(_settings.Accessors, Path.Combine(_settings.Output, "L.g.cs"), generate);
            _scriptChanged = _changes.Count > 0;
            return ready;
        }

        internal void Publish()
        {
            var destination = _settings.CatalogDirectory;
            var catalogs = Path.Combine(_settings.Output, "catalogs");
            foreach (var directory in Directory.GetDirectories(catalogs))
            {
                Plan(Path.Combine(destination, Path.GetFileName(directory) + ".bytes"), Path.Combine(directory, "common.json"));
            }
            if (Directory.Exists(destination))
            {
                foreach (var file in Directory.GetFiles(destination, "*.bytes"))
                {
                    if (!Directory.Exists(Path.Combine(catalogs, Path.GetFileNameWithoutExtension(file))))
                    {
                        Plan(file, null);
                        if (File.Exists(file + ".meta"))
                        {
                            _changes.Add((file + ".meta", null, Hash(file + ".meta")));
                        }
                    }
                }
            }

            Commit();
            if (destination.StartsWith("Assets/", StringComparison.Ordinal))
            {
                AssetDatabase.ImportAsset(destination, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ImportRecursive);
            }
            if (_scriptChanged && _settings.Accessors.StartsWith("Assets/", StringComparison.Ordinal))
            {
                AssetDatabase.ImportAsset(_settings.Accessors);
            }
        }

        private bool Plan(string destination, string source, bool replace = true)
        {
            var name = Path.GetFileName(destination) + " ";
            var before = File.Exists(destination) ? Hash(destination) : null;
            var after = source == null ? null : Hash(source);
            if (before != after)
            {
                if (!replace)
                {
                    return false;
                }
                if (before != null && !_hashes.Contains(name + before))
                {
                    throw new BuildFailedException($"Refusing to replace {destination}. Move the edited file aside or restore the generated copy.");
                }
                _changes.Add((destination, source, before));
            }
            else if (before != null)
            {
                _unchanged.Add((destination, before));
            }
            _hashes.RemoveAll(line => line.StartsWith(name, StringComparison.Ordinal));
            if (after != null)
            {
                _hashes.Add(name + after);
            }
            return true;
        }

        private void Commit()
        {
            foreach (var (path, expected) in _unchanged)
            {
                if (!File.Exists(path) || Hash(path) != expected)
                {
                    throw new BuildFailedException($"File changed during generation. Review {path} and try again.");
                }
            }
            var temporary = Path.Combine(Path.GetDirectoryName(_record), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temporary);
            var applied = new Stack<(string Path, string Backup)>();
            try
            {
                var record = Path.Combine(temporary, "hashes");
                _hashes.Sort(StringComparer.Ordinal);
                File.WriteAllLines(record, _hashes);
                _changes.Add((_record, record, File.Exists(_record) ? Hash(_record) : null));
                var index = _settings.PublishedIndex;
                _changes.Add((index, Path.Combine(_settings.Output, "index.json"), File.Exists(index) ? Hash(index) : null));
                foreach (var (path, source, before) in _changes)
                {
                    var backup = Path.Combine(temporary, applied.Count.ToString());
                    Apply(path, source, backup, before != null);
                    applied.Push((path, backup));
                    // Check the bytes actually displaced by the move. A pre-write check alone leaves a race.
                    if (before != null && Hash(backup) != before)
                    {
                        throw new BuildFailedException($"File changed during generation. Review {path} and try again.");
                    }
                }
            }
            catch
            {
                // Keep backups on disk if restoration itself fails.
                foreach (var (path, backup) in applied)
                {
                    File.Delete(path);
                    if (File.Exists(backup))
                    {
                        File.Move(backup, path);
                    }
                }
                Directory.Delete(temporary, true);
                throw;
            }
            Directory.Delete(temporary, true);
        }

        private static void Apply(string path, string source, string backup, bool replace)
        {
            if (source == null)
            {
                File.Move(path, backup);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var next = backup + ".new";
            File.Copy(source, next);
            if (replace)
            {
                File.Replace(next, path, backup);
            }
            else
            {
                File.Move(next, path);
            }
        }
    }
}
