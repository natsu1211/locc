namespace Locc.Studio
{
    internal sealed class WorkflowRequest
    {
        public required bool ReviewEnabled { get; init; }

        public required string ExpectedVersion { get; init; }
    }
}
