using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Locc.Uni
{
    internal static class LocRefExporter
    {
        // JsonUtility serializes field names verbatim in the CLI wire format.
        [Serializable]
        private sealed class Reference
        {
            public string id;
            public string key;
            public string asset;
        }

        [Serializable]
        private sealed class Manifest
        {
            public int schemaVersion = 1;
            public List<Reference> references = new List<Reference>();

            internal void Collect(GameObject root, string path)
            {
                foreach (var binding in root.GetComponentsInChildren<LocalizedText>(true))
                {
                    if (binding.MessageUuid.Length == 0 && binding.KeyHint.Length == 0)
                    {
                        continue;
                    }
                    references.Add(new Reference { id = binding.MessageUuid, key = binding.KeyHint, asset = path });
                }
            }
        }

        internal static string Export(string directory)
        {
            var manifest = new Manifest();
            foreach (var path in Assets("t:Prefab"))
            {
                manifest.Collect(AssetDatabase.LoadAssetAtPath<GameObject>(path), path);
            }
            foreach (var path in Assets("t:Scene"))
            {
                var scene = EditorSceneManager.OpenPreviewScene(path);
                try
                {
                    foreach (var root in scene.GetRootGameObjects())
                    {
                        manifest.Collect(root, path);
                    }
                }
                finally
                {
                    EditorSceneManager.ClosePreviewScene(scene);
                }
            }
            Directory.CreateDirectory(directory);
            var file = Path.Combine(directory, "references.json");
            File.WriteAllText(file, JsonUtility.ToJson(manifest));
            return file;
        }

        private static string[] Assets(string filter)
        {
            var ids = AssetDatabase.FindAssets(filter, new[] { "Assets" });
            var paths = Array.ConvertAll(ids, AssetDatabase.GUIDToAssetPath);
            Array.Sort(paths, StringComparer.Ordinal);
            return paths;
        }
    }
}
