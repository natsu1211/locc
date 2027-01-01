using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Locc.Uni
{
    [Serializable]
    internal sealed class LocSettings
    {
        internal const string FileName = "LoccSettings.json";
        internal const string Setup = "Run \"dotnet locc setup\" in the game root to configure locc.";
        private const string Generated = "Library/Locc/generated";

        public string Dotnet = "dotnet";
        public string Cli = "";
        public string Project = "";
        public string Bootstrap = Generated;
        public string Accessors = "Assets/LoccGenerated/L.g.cs";
        public bool DevPlayer = false;

        internal string Output = Generated;
        internal string CatalogDirectory = "Assets/LoccGenerated/Resources/Locc";

        internal bool HasSourceDirectory => File.Exists(Path.Combine(Project, "loc.json")) && Directory.Exists(Path.Combine(Project, "messages"));

        internal bool HasMessages => HasSourceDirectory &&
            Directory.EnumerateFiles(Path.Combine(Project, "messages"), "*.json", SearchOption.AllDirectories).Any();

        internal string PublishedIndex => Path.Combine(Path.GetDirectoryName(Output), "index.json");

        internal string IndexPath
        {
            get
            {
                // The working directory can contain a build whose publication was refused.
                var bootstrap = Path.Combine(Bootstrap, "index.json");
                var working = Path.Combine(Output, "index.json");
                return File.Exists(PublishedIndex) || Path.GetFullPath(bootstrap) == Path.GetFullPath(working)
                    ? PublishedIndex
                    : bootstrap;
            }
        }

        internal static LocSettings Read()
        {
            if (!File.Exists(FileName))
            {
                throw new InvalidDataException(Setup);
            }
            var settings = Load(FileName);
            settings.Validate();
            return settings;
        }

        private static LocSettings Load(string file)
        {
            var settings = new LocSettings();
            JsonUtility.FromJsonOverwrite(File.ReadAllText(file), settings);
            return settings;
        }

        internal static LocSettings LoadIfConfigured() => File.Exists(FileName) ? Load(FileName) : null;

        internal void Validate()
        {
            if (string.IsNullOrWhiteSpace(Project))
            {
                throw new InvalidDataException($"Configure Project in {FileName}.");
            }
            var assets = Path.GetFullPath("Assets") + Path.DirectorySeparatorChar;
            var data = Path.GetFullPath(Project) + Path.DirectorySeparatorChar;
            if (data.StartsWith(assets, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Choose a localization data directory outside Unity Assets.");
            }
        }
    }
}
