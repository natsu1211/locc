using System;

namespace Locc.Tooling
{
    /// <summary>One step of a localization job. No input text, raw output or command arguments are recorded.</summary>
    public sealed record AiLogEntry
    {
        /// <summary>UTC time at which the step was recorded.</summary>
        public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;

        /// <summary>Stable event identifier, localized by Studio.</summary>
        public required string Kind { get; init; }

        /// <summary>Provider role when the event concerns a model request.</summary>
        public string? Role { get; init; }

        /// <summary>Message key, or first key for a batch.</summary>
        public string? Key { get; init; }

        /// <summary>Current or candidate when an outcome refers to a translation slot.</summary>
        public string? Slot { get; init; }

        /// <summary>Number of messages in a request.</summary>
        public int Count { get; init; }

        /// <summary>One-based attempt number within the current stage.</summary>
        public int Attempt { get; init; }

        /// <summary>Diagnostic identifier without any provider response body.</summary>
        public string? Code { get; init; }

        /// <summary>Local provider process exit code, if it failed.</summary>
        public int? ExitCode { get; init; }

        /// <summary>Unsuccessful HTTP status, without the request URL or credentials.</summary>
        public int? HttpStatus { get; init; }
    }
}
