using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Locc.Tooling
{
    /// <summary>A named service chosen by ID. Project data cannot supply commands, endpoints or credentials.</summary>
    public abstract class LocalAiProvider : IAiProvider
    {
        private protected LocalAiProvider(string id)
        {
            Id = id;
        }

        /// <summary>Stable identifier for selection, activity and provenance.</summary>
        public string Id { get; }

        /// <inheritdoc/>
        public abstract string Name { get; }

        internal abstract AiProviderSettings Settings { get; }

        /// <summary>Selects a known provider without reading settings or initializing its transport.</summary>
        public static LocalAiProvider? Create(string id, string project)
        {
            if (ApiProvider.Supports(id))
            {
                return new ApiProvider(id, project);
            }
            return id is "codex" or "claude-code" or "custom-cli"
                ? new HeadlessProvider(id, project) : null;
        }

        /// <summary>Binds an in-memory confirmation to local settings without retaining a credential in the plan.</summary>
        public string ConfigurationVersion()
        {
            var bytes = Encoding.UTF8.GetBytes(Name + "\n" + Settings.ApiKey);
            return Convert.ToHexStringLower(SHA256.HashData(bytes));
        }

        /// <summary>Indicates a loopback relay that receives a named service key, without exposing its address.</summary>
        public bool UsesLocalRelay => Id != "custom-api" && Settings.BaseUrl != null;

        internal Dictionary<string, string> Models(ProjectConfig config, string operation, bool? draftOnly)
        {
            // Review can request a revision, even if the initial request only checks a translation.
            var roles = operation switch
            {
                "lint-source" => new[] { "linter" },
                "review" => new[] { "reviewer", "translator" },
                "translate" when !(draftOnly ?? !config.ReviewEnabled) => new[] { "translator", "reviewer" },
                _ => new[] { "translator" }
            };
            var models = new Dictionary<string, string>();
            foreach (var role in roles)
            {
                var model = Settings.Model ?? config.Models.GetValueOrDefault(role) ?? "default";
                AiProviderSettings.CheckModel(Id, model);
                models[role] = model;
            }
            return models;
        }

        /// <inheritdoc/>
        public abstract Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken cancellationToken);
    }
}
