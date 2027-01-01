using System;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace Locc.Uni.Samples
{
    // Invoked only by host validation in disposable games.
    public static class ToolInstallProbe
    {
        public static void CrossEdit()
        {
            if (!File.Exists("LoccProbe.tmp"))
            {
                throw new InvalidOperationException("Missing disposable game marker.");
            }
            var settings = LocSettings.Read();
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Resources/Play.prefab");
            var id = prefab.GetComponent<LocalizedText>().MessageUuid;
            var session = new LocSourceSession(args => LocCliBridge.Command(settings, args), () => Task.CompletedTask);
            Task.Run(async () =>
            {
                await session.OpenAsync(id);
                if (session.Draft.Key != "menu.play" || session.Draft.Text != "開始")
                {
                    throw new InvalidOperationException("Expected the original binding. " + session.Error);
                }
                session.Draft.Text = "スタート";
                await session.SaveAsync();
                if (!session.Saved || session.Id != id)
                {
                    throw new InvalidOperationException("Unexpected source save. " + session.Error);
                }
            }).GetAwaiter().GetResult();
            LocBuildStep.Generate(settings);
            Debug.Log("LOCC UNITY CROSS PASS");
        }

        public static void Run()
        {
            if (!File.Exists("LoccProbe.tmp"))
            {
                throw new InvalidOperationException("Run the installation probe in a temporary game.");
            }
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath("Packages/com.locc.unity/package.json");
            if (package.source != UnityEditor.PackageManager.PackageSource.Embedded || package.version != LocToolchain.Version)
            {
                throw new InvalidOperationException($"Expected the embedded adapter, found {package.source} {package.version}.");
            }
            var settings = LocSettings.Read();
            var tool = LocCliBridge.Locate(settings);
            if (settings.Cli.Length != 0 || !File.Exists(tool))
            {
                throw new InvalidOperationException("Expected the project tool.");
            }
            if (!EditorApplication.ExecuteMenuItem("Tools/Locc/Project"))
            {
                throw new InvalidOperationException("Missing project menu.");
            }
            var window = EditorWindow.GetWindow<LocProject>();
            if (window.Status.Length != 0)
            {
                throw new InvalidOperationException("The installed project is not ready. " + window.Status);
            }
            window.Close();
            LocBuildStep.Generate(settings);
            if (!File.ReadAllText(settings.Accessors).Contains("Play"))
            {
                throw new InvalidDataException("Expected generated accessors.");
            }
            try
            {
                LocStudio.Start(settings);
                if (!LocStudio.Running)
                {
                    throw new InvalidOperationException("Studio did not start.");
                }
            }
            finally
            {
                LocStudio.Stop();
            }
            Debug.Log("LOCC UNITY INSTALL PASS");
        }
    }
}
