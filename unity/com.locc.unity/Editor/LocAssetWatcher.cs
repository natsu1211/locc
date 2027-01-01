using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using UnityEditor;

namespace Locc.Uni
{
    internal sealed class LocAssetWatcher : IDisposable
    {
        private static LocAssetWatcher s_active;
        private readonly FileSystemWatcher _watcher;
        private readonly Action _rebuild;
        private long _lastChange;

        [InitializeOnLoadMethod]
        private static void Start()
        {
            AssemblyReloadEvents.beforeAssemblyReload += Stop;
            EditorApplication.quitting += Stop;
            Watch();
        }

        private static void Stop()
        {
            s_active?.Dispose();
            s_active = null;
        }

        internal static void Watch() => Watch(LocSettings.LoadIfConfigured);

        internal static void Watch(Func<LocSettings> load)
        {
            Stop();
            var directory = load()?.Project;
            if (Directory.Exists(directory))
            {
                s_active = new LocAssetWatcher(directory, () =>
                {
                    var settings = load();
                    if (settings?.Project != directory)
                    {
                        return;
                    }
                    if (settings.HasMessages)
                    {
                        LocBuildStep.Rebuild(settings, false);
                    }
                    else
                    {
                        LocProject.RefreshBindings();
                    }
                });
            }
        }

        internal LocAssetWatcher(string project, Action rebuild)
        {
            _rebuild = rebuild;
            _watcher = new FileSystemWatcher(Path.GetFullPath(project)) { IncludeSubdirectories = true };
            _watcher.Changed += Changed;
            _watcher.Created += Changed;
            _watcher.Deleted += Changed;
            _watcher.Renamed += Changed;
            _watcher.EnableRaisingEvents = true;
            EditorApplication.update += Tick;
        }

        internal static bool IsInput(string path)
        {
            var name = path.Replace('\\', '/');
            return name is "loc.json" or "glossary.json" or "context/characters.json" or "messages" or "translations" ||
                name.EndsWith(".json", StringComparison.Ordinal) &&
                (name.StartsWith("messages/", StringComparison.Ordinal) || name.StartsWith("translations/", StringComparison.Ordinal));
        }

        internal static void ConsumeChanges(LocSettings settings)
        {
            // An explicit source save builds all inputs seen so far. Later changes still get their own tick.
            if (s_active != null && s_active._watcher.Path == Path.GetFullPath(settings.Project))
            {
                Interlocked.Exchange(ref s_active._lastChange, 0);
            }
        }

        private void Changed(object sender, FileSystemEventArgs change)
        {
            if (IsInput(change.Name) || change is RenamedEventArgs move && IsInput(move.OldName))
            {
                Interlocked.Exchange(ref _lastChange, Stopwatch.GetTimestamp());
            }
        }

        private void Tick()
        {
            var change = Interlocked.Read(ref _lastChange);
            if (change == 0 || Stopwatch.GetTimestamp() - change < Stopwatch.Frequency / 2 ||
                EditorApplication.isCompiling || BuildPipeline.isBuildingPlayer || LocSourceWindow.IsWriting)
            {
                return;
            }
            if (Interlocked.CompareExchange(ref _lastChange, 0, change) == change)
            {
                _rebuild();
            }
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            EditorApplication.update -= Tick;
            _watcher.Dispose();
        }
    }
}
