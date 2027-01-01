using System;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Locc.Uni
{
    internal sealed class LocBuildStep : IPreprocessBuildWithReport
    {
        internal static event Action Generated;

        /// <inheritdoc/>
        public int callbackOrder => 0;

        /// <inheritdoc/>
        public void OnPreprocessBuild(BuildReport report)
        {
            try
            {
                Rebuild(LocSettings.Read(), true);
            }
            catch (Exception error) when (error is not BuildFailedException)
            {
                // Unity logs any other exception and still completes the player build.
                throw new BuildFailedException(error.Message);
            }
        }

        [MenuItem("Tools/Locc/Rebuild Catalogs")]
        internal static void RebuildDevelopment()
        {
            var settings = LocSettings.LoadIfConfigured();
            if (settings == null)
            {
                LocProject.Open();
                return;
            }
            Rebuild(settings, false);
        }

        internal static void Generate(LocSettings settings) => Build(settings, false, true);

        internal static string Rebuild(LocSettings settings, bool player) => Build(settings, player, false);

        internal static async Task GenerateAsync(LocSettings settings, Action verifyProject)
        {
            // Exporting references and importing assets require the editor thread.
            LocAssetWatcher.ConsumeChanges(settings);
            var references = LocRefExporter.Export(Path.GetDirectoryName(settings.Output));
            var stage = new LocStage(settings);
            var report = await Task.Run(() => Compile(settings, "dev", references));
            verifyProject();
            Publish(settings, stage, report, false, true);
        }

        private static string Build(LocSettings settings, bool player, bool generate)
        {
            var references = LocRefExporter.Export(Path.GetDirectoryName(settings.Output));
            var profile = player && !settings.DevPlayer ? "release" : "dev";
            if (player)
            {
                LocCliBridge.Run(settings, "check", "--profile", profile, "--references", references);
            }
            var stage = new LocStage(settings);
            var report = Compile(settings, profile, references);
            Publish(settings, stage, report, player, generate);
            return report;
        }

        private static string Compile(LocSettings settings, string profile, string references)
        {
            return LocCliBridge.Run(settings, "build", "--profile", profile, "--references", references,
                "--out", settings.Output, "--staged-accessors", settings.Accessors);
        }

        private static void Publish(LocSettings settings, LocStage stage, string report, bool player, bool generate)
        {
            if (report.Contains("W-KEY-HINT"))
            {
                Debug.LogWarning(LocMessageView.Diagnostic(report));
            }

            if (!stage.PrepareAccessors(generate))
            {
                var message = $"Update {settings.Accessors} in Tools > Locc > Project and recompile before building a player.";
                if (player)
                {
                    throw new BuildFailedException(message);
                }
                Debug.LogWarning(message);
            }

            stage.Publish();
            if (generate)
            {
                Generated?.Invoke();
            }
        }
    }
}
