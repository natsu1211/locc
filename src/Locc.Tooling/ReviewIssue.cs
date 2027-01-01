using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    /// <summary>One finding about a source message or a translation, without any authority to approve it.</summary>
    public sealed class ReviewIssue
    {
        /// <summary>Creates a finding. Only error severity blocks release.</summary>
        public ReviewIssue(string code, string severity, string message, string? suggestion = null)
        {
            Schema.Require(Profile.IsToken(code) && severity is "error" or "warning" or "info"
                && !string.IsNullOrWhiteSpace(message), "Invalid review finding.");
            Code = code;
            Severity = severity;
            Message = message;
            Suggestion = suggestion;
        }

        /// <summary>Category such as accuracy, terminology or question.</summary>
        public string Code { get; }

        /// <summary>One of error, warning and info.</summary>
        public string Severity { get; }

        /// <summary>The reason for the finding.</summary>
        public string Message { get; }

        /// <summary>Optional advice for a subsequent revision.</summary>
        public string? Suggestion { get; }

        internal JsonObject ToDocument(string by)
        {
            var finding = new JsonObject
            {
                ["code"] = Code,
                ["severity"] = Severity,
                ["message"] = Message,
                ["by"] = by
            };
            if (Suggestion != null)
            {
                finding["suggestion"] = Suggestion;
            }
            return finding;
        }
    }
}
