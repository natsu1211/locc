using System.IO;
using NUnit.Framework;

namespace Locc.Uni.Samples
{
    public partial class IntegrationTests
    {
        [Test]
        public void Validate_LocalDataInAssets_RejectsAccessFromPlayerContent()
        {
            foreach (var relative in new[] { "Assets", "Assets/StreamingAssets/Data", "Assets/Menu/Resources/Data" })
            {
                _settings.Project = Path.GetFullPath(relative);
                Assert.That(_settings.Validate, Throws.TypeOf<InvalidDataException>().With.Message.Contains("Assets"));
            }
            _settings.Project = "AssetsBackup/Data";
            _settings.Validate();
        }

        [Test]
        public void Read_EmptyCli_UsesTheProjectTool()
        {
            // The sample runs a source build and has no tool manifest.
            _settings.Cli = "";
            var error = Assert.Throws<InvalidDataException>(() => LocCliBridge.Run(_settings, "message", "get", PlayId));
            Assert.That(LocToolchain.Fix(error.Message), Is.EqualTo("dotnet tool install Locc.Cli"));
        }

        [Test]
        public void Command_GameRoot_PinsWorkingDirectoryAndKeepsProtocolClean()
        {
            var start = LocCliBridge.Command(_settings, "studio", "--lifetime", "stdin");
            Assert.That(start.WorkingDirectory, Is.EqualTo(Directory.GetCurrentDirectory()));
            Assert.That(start.EnvironmentVariables["DOTNET_NOLOGO"], Is.EqualTo("1"));
            Assert.That(start.RedirectStandardInput, Is.True);
            Assert.That(start.RedirectStandardOutput, Is.True);
            Assert.That(start.RedirectStandardError, Is.True);
        }
    }
}
