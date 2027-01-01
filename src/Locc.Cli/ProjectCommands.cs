using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Locc.Studio;
using Locc.Tooling;

namespace Locc.Cli
{
    internal sealed class ProjectCommands : IStudioCommands
    {
        internal ProjectCommands(string directory)
        {
            Root = Path.GetFullPath(directory);
            Store = new ProjectStore(Root);
        }

        public string Root { get; }

        internal ProjectStore Store { get; }

        public StoreResult SetReviewEnabled(bool enabled, bool dryRun = false, string? expectedVersion = null)
        {
            return Store.SetReviewEnabled(enabled, dryRun, expectedVersion);
        }

        public StoreResult Add(string key, string text, JsonObject? args, string? description, string? tier = null, bool dryRun = false)
        {
            return Store.Add(key, text, args, description, tier, dryRun);
        }

        public StoreResult Set(string key, JsonObject expected, JsonObject changes, bool dryRun = false)
        {
            return Store.UpdateSource(key, expected, changes, dryRun);
        }

        public StoreResult? Review(EditToken edit, string action, string by, string slot, string? text, int? issue,
            string? reason, string? severity, bool dryRun = false, string? comment = null, bool useCandidate = false)
        {
            if (useCandidate)
            {
                if (slot != "current" || action is not ("edit" or "complete-translation" or "complete-and-approve"))
                {
                    return null;
                }
                return Store.Accept(edit, by, dryRun, text, complete: action != "edit", approve: action == "complete-and-approve",
                    reason: reason, severity: severity, comment: comment);
            }
            return action switch
            {
                "edit" when text != null => Store.SaveDraft(edit, text, by, slot, dryRun, reason, severity, comment),
                "edit" when slot == "current" && comment != null => Store.SaveComment(edit, comment, by, dryRun),
                "complete-translation" or "complete-and-approve" when slot == "current" =>
                    Store.CompleteTranslation(edit, by, text, action == "complete-and-approve", dryRun, reason, severity, comment),
                "approve" when slot == "current" => Store.Approve(edit, by, dryRun, comment),
                "reopen" when slot == "current" => Store.Reopen(edit, by, dryRun, comment),
                "clear-translation" when slot == "current" => Store.ClearTranslation(edit, dryRun),
                "accept" => Store.Accept(edit, by, dryRun),
                "reject" => Store.Reject(edit, dryRun, by, reason, severity),
                "ack-context" => Store.Acknowledge(edit, by, slot, dryRun),
                "resolve" when issue.HasValue => Store.ResolveIssue(edit, issue.Value, by, slot, dryRun),
                _ => null
            };
        }

        public int ConfirmSourceCheck(Guid run, string key, bool confirmed)
        {
            return AiFiles.ConfirmSourceCheck(Root, run, key, confirmed);
        }

        public JsonImportReport ImportJson(byte[] input, string by, bool dryRun, string? expectedVersion = null)
        {
            return Store.ImportJson(input, by, dryRun, expectedVersion);
        }

        public ExchangeReport ImportWorkbook(byte[] input, string? locale, string by, bool dryRun, string? expectedVersion = null)
        {
            return WorkbookExchange.Import(Root, locale, input, by, dryRun, expectedVersion);
        }

        public Task<AiReport> RunAiAsync(AiOptions options, Action<AiReport>? progress = null,
            CancellationToken cancellationToken = default, string? expectedVersion = null, IAiProvider? provider = null,
            AiRunLog? log = null)
        {
            return new AiPipeline(Root, provider).RunAsync(options, progress, cancellationToken, expectedVersion, log);
        }
    }
}
