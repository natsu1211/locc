using System;

namespace Locc.Tooling
{
    /// <summary>Selection, concurrency and hard limits for one explicit run.</summary>
    public sealed record AiOptions
    {
        /// <summary>Sets the command name and target locale. Source lint can omit the locale.</summary>
        public AiOptions(string operation, string locale = "")
        {
            Operation = operation;
            Locale = locale;
        }

        /// <summary>One of translate, review, lint-source or eval.</summary>
        public string Operation { get; }

        /// <summary>The target language for translations and reviews.</summary>
        public string Locale { get; }

        /// <summary>Comma-separated state filters, or all.</summary>
        public string? Only { get; init; }

        /// <summary>Explicit keys to include. Omit both keys and IDs to select the whole project.</summary>
        public string[] Keys { get; init; } = Array.Empty<string>();

        /// <summary>Stable message IDs for a selection that may outlive a key rename.</summary>
        public Guid[] Ids { get; init; } = Array.Empty<Guid>();

        /// <summary>The translation slot to review.</summary>
        public string Slot { get; init; } = "current";

        /// <summary>True stops after translation, false requests review, null uses the project workflow.</summary>
        public bool? DraftOnly { get; init; }

        /// <summary>Propose replacements for existing text, including unprotected machine drafts.</summary>
        public bool PreserveCurrent { get; init; }

        /// <summary>List targets without dispatch, cache or project writes.</summary>
        public bool DryRun { get; init; }

        /// <summary>Read and populate the project-local response cache.</summary>
        public bool UseCache { get; init; } = true;

        /// <summary>Upper bound on the items in a request.</summary>
        public int BatchSize { get; init; } = 8;

        /// <summary>Maximum concurrently active batches.</summary>
        public int Parallelism { get; init; } = 1;

        /// <summary>Hard limit across all stages, retries and rechecks.</summary>
        public int MaxCalls { get; init; } = 32;

        /// <summary>Total output tokens available to this run. Unreported usage consumes the reservation.</summary>
        public int OutputBudget { get; init; } = 65536;
    }
}
