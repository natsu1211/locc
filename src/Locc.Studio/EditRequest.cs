namespace Locc.Studio
{
    internal sealed class EditRequest
    {
        public required string Edit { get; init; }

        public required string Action { get; init; }

        public string Slot { get; init; } = "current";

        public string? Text { get; init; }

        public string? Comment { get; init; }

        public bool UseCandidate { get; init; }

        public int? Issue { get; init; }

        public string? Reason { get; init; }

        public string? Severity { get; init; }
    }
}
