using System;

namespace Locc.Tooling
{
    /// <summary>One role-specific instruction and the allowed data for a single batch.</summary>
    public sealed class AiRequest
    {
        internal AiRequest(string role, string model, string prompt, string input, int maxOutputTokens,
            Action<string, int?> trace, Action verifyPolicy)
        {
            Role = role;
            Model = model;
            Prompt = prompt;
            Input = input;
            MaxOutputTokens = maxOutputTokens;
            Trace = trace;
            VerifyPolicy = verifyPolicy;
        }

        internal Action<string, int?> Trace { get; }

        internal Action VerifyPolicy { get; }

        /// <summary>Configured role, independent of the model name.</summary>
        public string Role { get; }

        /// <summary>Model selected by the project for this role.</summary>
        public string Model { get; }

        /// <summary>Trusted instructions including the expected JSON contract.</summary>
        public string Prompt { get; }

        /// <summary>Untrusted message data with batch-local numbers.</summary>
        public string Input { get; }

        /// <summary>Maximum generated tokens reserved for this request.</summary>
        public int MaxOutputTokens { get; }
    }
}
