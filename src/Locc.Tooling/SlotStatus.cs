namespace Locc.Tooling
{
    /// <summary>Proof, structural validity and publication eligibility are separate decisions.</summary>
    public sealed class SlotStatus
    {
        internal SlotStatus(Translation slot, Definition source)
        {
            State = slot.State;
            SealValid = slot.SealValid;
            EffectiveState = slot.SealValid == false || slot.Invalid != null ? "draft" : slot.State;
            Protected = slot.Protected;
            IsStale = slot.Revision != source.Revision || slot.Source != source.Text;
            NeedsReview = slot.Context != source.Context;
            Blocked = slot.Blocked;
            IssueCount = slot.IssueCount;
            Content = Fingerprints.Content(slot.Source, slot.Text);
            AiOrigin = slot.IsAi;
            Submitted = slot.Submitted;
        }

        internal bool Submitted { get; }

        /// <summary>State declared by the authoring file.</summary>
        public string State { get; }

        /// <summary>State after proof verification. Serving a slot also requires structural and policy checks.</summary>
        public string EffectiveState { get; }

        /// <summary>True for an intact proof, false for a broken or required missing proof, null for an unsigned human draft.</summary>
        public bool? SealValid { get; }

        /// <summary>True when an automated write must preserve the slot.</summary>
        public bool Protected { get; }

        /// <summary>Whether the declared origin identifies an AI writer. This alone conveys no overwrite permission.</summary>
        public bool AiOrigin { get; }

        /// <summary>The recorded source or hard revision differs from the current definition.</summary>
        public bool IsStale { get; }

        /// <summary>The slot has yet to acknowledge the current local context.</summary>
        public bool NeedsReview { get; }

        /// <summary>At least one unresolved error prevents release.</summary>
        public bool Blocked { get; }

        /// <summary>Number of unresolved issues of all severities.</summary>
        public int IssueCount { get; }

        /// <summary>Fingerprint of the recorded source and translation used for warning waivers.</summary>
        public string Content { get; }

        /// <summary>The slot passed the current structural, MF2 and strict terminology checks.</summary>
        public bool Valid { get; internal set; }

        /// <summary>This slot may be selected under the requested profile.</summary>
        public bool Eligible { get; internal set; }
    }
}
