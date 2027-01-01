using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    public sealed partial class ProjectStore
    {
        /// <summary>Reports whether translation and human approval are separate steps.</summary>
        public bool GetReviewEnabled()
        {
            var project = new AuthoringProject(_root, allowEmpty: true);
            return project.Reader.Config.ReviewEnabled;
        }

        /// <summary>Changes the shared workflow, preserving all existing translations and approvals.</summary>
        public StoreResult SetReviewEnabled(bool enabled, bool dryRun = false, string? expectedVersion = null)
        {
            var project = new AuthoringProject(_root, allowEmpty: true);
            project.Snapshot.PreviewVersion(false, expectedVersion);
            if (project.Reader.Config.ReviewEnabled != enabled)
            {
                var config = project.Document("loc.json");
                var workflow = config["workflow"] ??= new JsonObject();
                workflow["reviewEnabled"] = enabled;
                project.Write("loc.json", config);
            }
            return project.Finish(dryRun, allowEmpty: true);
        }
    }
}
