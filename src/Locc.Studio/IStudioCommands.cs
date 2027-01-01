using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Locc.Tooling;

namespace Locc.Studio
{
    /// <summary>Project-scoped CLI operations available to the local Studio session.</summary>
    public interface IStudioCommands
    {
        /// <summary>Gets the authoring directory selected by the CLI at startup.</summary>
        string Root { get; }

        /// <summary>Changes the project workflow without modifying any message or translation.</summary>
        StoreResult SetReviewEnabled(bool enabled, bool dryRun = false, string? expectedVersion = null);

        /// <summary>Creates an author-controlled message with a new identity.</summary>
        StoreResult Add(string key, string text, JsonObject? args, string? description, string? tier = null, bool dryRun = false);

        /// <summary>Saves a patch against the source version read by the author.</summary>
        StoreResult Set(string key, JsonObject expected, JsonObject changes, bool dryRun = false);

        /// <summary>Applies a review action and an optional shared comment to the original selection.</summary>
        StoreResult? Review(EditToken edit, string action, string by, string slot, string? text, int? issue,
            string? reason, string? severity, bool dryRun = false, string? comment = null, bool useCandidate = false);

        /// <summary>Marks a source finding as seen or unseen in its local report.</summary>
        int ConfirmSourceCheck(Guid run, string key, bool confirmed);

        /// <summary>Checks or imports a source or translation JSON file against the confirmed project version.</summary>
        JsonImportReport ImportJson(byte[] input, string by, bool dryRun, string? expectedVersion = null);

        /// <summary>Checks or imports a locc workbook against the confirmed project version.</summary>
        ExchangeReport ImportWorkbook(byte[] input, string? locale, string by, bool dryRun, string? expectedVersion = null);

        /// <summary>Plans or runs a job with the selected provider, preserving progress and cancellation.</summary>
        Task<AiReport> RunAiAsync(AiOptions options, Action<AiReport>? progress = null,
            CancellationToken cancellationToken = default, string? expectedVersion = null, IAiProvider? provider = null,
            AiRunLog? log = null);
    }
}
