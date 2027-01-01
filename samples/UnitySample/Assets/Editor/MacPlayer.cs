using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Locc.Uni.Samples
{
    /// <summary>Builds a local, unsigned smoke player with a generated empty start scene.</summary>
    public static class MacPlayer
    {
        public static void Build()
        {
            var target = NamedBuildTarget.Standalone;
            var previous = PlayerSettings.GetScriptingBackend(target);
            try
            {
                PlayerSettings.SetScriptingBackend(target, ScriptingImplementation.IL2CPP);
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                const string ScenePath = "Assets/ProbeScene.unity";
                if (!EditorSceneManager.SaveScene(scene, ScenePath))
                {
                    throw new InvalidOperationException("Could not save the smoke scene.");
                }
                var path = Path.GetFullPath(Path.Combine(Application.dataPath, "../../../artifacts/unity/Locc.app"));
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var options = new BuildPlayerOptions
                {
                    scenes = new[] { ScenePath },
                    target = BuildTarget.StandaloneOSX,
                    locationPathName = path,
                    options = BuildOptions.StrictMode
                };
                var report = BuildPipeline.BuildPlayer(options);
                if (report.summary.result != BuildResult.Succeeded)
                {
                    throw new BuildFailedException("IL2CPP smoke player failed to build.");
                }
            }
            finally
            {
                PlayerSettings.SetScriptingBackend(target, previous);
            }
        }
    }
}
