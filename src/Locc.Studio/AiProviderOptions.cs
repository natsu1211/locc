using System.Collections.Generic;
using System.Linq;
using Locc.Tooling;

namespace Locc.Studio
{
    /// <summary>Exposes only display names and non-sensitive availability codes to the browser.</summary>
    internal sealed class AiProviderOptions
    {
        private static readonly string[] s_operations = { "translate", "review", "lint-source" };

        private readonly Dictionary<string, LocalAiProvider> _providers = new Dictionary<string, LocalAiProvider>();

        internal AiProviderOptions(string project, ReviewWorkspace workspace, bool? draftOnly)
        {
            var status = new Dictionary<string, string>();
            var missing = new Dictionary<string, string[]>();
            var relays = new List<string>();
            foreach (var id in Headless.Keys.Concat(Api.Keys))
            {
                try
                {
                    var provider = LocalAiProvider.Create(id, project)!;
                    _ = provider.Name;
                    _providers[id] = provider;
                    status[id] = "ready";
                    if (provider.UsesLocalRelay)
                    {
                        relays.Add(id);
                    }
                    var tasks = s_operations.Where(task => !workspace.HasAiModels(provider, task, draftOnly)).ToArray();
                    if (tasks.Length > 0)
                    {
                        missing[id] = tasks;
                    }
                }
                catch (ProjectError error)
                {
                    status[id] = error.Code;
                }
            }
            Availability = status;
            MissingModels = missing;
            LocalRelays = relays;
        }

        public IReadOnlyDictionary<string, string> Availability { get; }

        public IReadOnlyDictionary<string, string[]> MissingModels { get; }

        public IReadOnlyList<string> LocalRelays { get; }

        internal LocalAiProvider? Resolve(string id, string operation)
        {
            return MissingModels.TryGetValue(id, out var missing) && missing.Contains(operation) ? null : _providers.GetValueOrDefault(id);
        }

        public IReadOnlyDictionary<string, string> Headless { get; } = new Dictionary<string, string>
        {
            ["codex"] = "Codex",
            ["claude-code"] = "Claude Code",
            ["custom-cli"] = "Custom command"
        };

        public IReadOnlyDictionary<string, string> Api { get; } = new Dictionary<string, string>
        {
            ["chatgpt"] = "ChatGPT",
            ["anthropic"] = "Anthropic",
            ["google-ai"] = "Google AI",
            ["openrouter"] = "OpenRouter",
            ["custom-api"] = "Custom API"
        };
    }
}
