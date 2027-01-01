using System.Collections.Generic;

namespace Locc.Tooling
{
    /// <summary>Counts direct translations separately from source text, previews and fallback.</summary>
    public sealed class LocaleSummary
    {
        internal LocaleSummary(string locale, IEnumerable<MessageStatus> records)
        {
            Locale = locale;
            foreach (var record in records)
            {
                Total++;
                if (record.SourceLocale == locale)
                {
                    Source++;
                    continue;
                }
                if (record.Current == null)
                {
                    Missing++;
                }
                else
                {
                    var slot = record.Current;
                    Stale += slot.IsStale ? 1 : 0;
                    NeedsReview += slot.NeedsReview ? 1 : 0;
                    OpenIssues += slot.IssueCount;
                    Approved += slot.EffectiveState == "approved" ? 1 : 0;
                    Checked += slot.EffectiveState == "checked" ? 1 : 0;
                    Draft += slot.EffectiveState == "draft" ? 1 : 0;
                    ApprovedAi += slot.EffectiveState == "approved" && slot.AiOrigin ? 1 : 0;
                }
                Candidates += record.Candidate == null ? 0 : 1;
                CandidateIssues += record.Candidate?.IssueCount ?? 0;
                Direct += record.TextLocale == locale ? 1 : 0;
                Fallback += record.Selected == "fallback" ? 1 : 0;
                Unavailable += record.Selected == "missing" ? 1 : 0;
            }
        }

        /// <summary>Language requested for this catalog.</summary>
        public string Locale { get; }

        /// <summary>Number of evaluated messages, including source-language entries.</summary>
        public int Total { get; }

        /// <summary>Messages authored directly in this language.</summary>
        public int Source { get; }

        /// <summary>Non-source entries without a current translation, even if fallback succeeded.</summary>
        public int Missing { get; }

        /// <summary>Messages supplied by a selected translation or candidate in this locale.</summary>
        public int Direct { get; }

        /// <summary>Messages served by another locale under the configured fallback chain.</summary>
        public int Fallback { get; }

        /// <summary>Messages left without eligible text by the profile.</summary>
        public int Unavailable { get; }

        /// <summary>Current slots that refer to an older source revision or different source text.</summary>
        public int Stale { get; }

        /// <summary>Current slots that have yet to acknowledge a context change.</summary>
        public int NeedsReview { get; }

        /// <summary>Translation entries with a proposal, including ineligible proposals.</summary>
        public int Candidates { get; }

        /// <summary>Unresolved issues across current slots.</summary>
        public int OpenIssues { get; }

        /// <summary>Unresolved issues across candidate slots.</summary>
        public int CandidateIssues { get; }

        /// <summary>Current slots with effective approval, counted independently of staleness.</summary>
        public int Approved { get; }

        /// <summary>Current slots whose effective state is checked.</summary>
        public int Checked { get; }

        /// <summary>Current slots treated as drafts, including those with invalid proofs.</summary>
        public int Draft { get; }

        /// <summary>Effective approvals that retain AI authorship.</summary>
        public int ApprovedAi { get; }

        /// <summary>Direct coverage of messages requiring translation, or one if there are none.</summary>
        public double Coverage => Total == Source ? 1 : (double)Direct / (Total - Source);

        /// <summary>Share of effective approvals with AI authorship, or null when there are no approvals.</summary>
        public double? UneditedAiShareOfApprovals => Approved == 0 ? null : (double)ApprovedAi / Approved;
    }
}
