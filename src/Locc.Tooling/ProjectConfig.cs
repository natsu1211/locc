using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Locc.Tooling
{
    internal sealed class ProjectConfig
    {
        private readonly Dictionary<string, string[]> _fallbacks = new Dictionary<string, string[]>(StringComparer.Ordinal);
        private readonly Dictionary<string, TierRule> _tiers = new Dictionary<string, TierRule>(StringComparer.Ordinal);

        internal ProjectConfig(JsonElement root)
        {
            root.Fields("schemaVersion", "sourceLocale", "locales", "requiredLocales", "fallbacks", "messageFormat",
                "markup", "tiers", "profiles", "ai", "workflow");
            Schema.Version(root);
            Locales = root.Field("locales", JsonValueKind.Array).Strings();
            Schema.Require(Locales.Length > 0, "At least one locale is required.");
            if (!Locales.All(CldrData.Supports))
            {
                throw new ProjectError("E-UNSUPPORTED-FEATURE", "No pinned data for the requested locale.");
            }
            SourceLocale = Locale(root.Text("sourceLocale"));
            var required = root.Optional("requiredLocales")?.Strings() ?? Locales;
            RequiredLocales = new HashSet<string>(required.Select(Locale), StringComparer.Ordinal);
            if (root.TryGetProperty("tiers", out _))
            {
                foreach (var tier in root.Field("tiers", JsonValueKind.Object).EnumerateObject())
                {
                    _tiers.Add(tier.Name, new TierRule(tier.Name, tier.Value));
                }
            }
            var profiles = root.Optional("profiles");
            profiles?.Fields("dev", "release");
            Dev = new BuildPolicy("dev", profiles?.Optional("dev"));
            Release = new BuildPolicy("release", profiles?.Optional("release"));
            if (root.TryGetProperty("workflow", out var workflow))
            {
                workflow.Fields("reviewEnabled");
                ReviewEnabled = workflow.Flag("reviewEnabled");
            }
            if (root.TryGetProperty("ai", out var ai))
            {
                ai.Fields("roles", "confidentialNamespaces", "sendScreenshots");
                Schema.Require(!ai.Flag("sendScreenshots"), "Screenshot upload is not supported.");
                if (ai.TryGetProperty("roles", out _))
                {
                    foreach (var role in ai.Field("roles", JsonValueKind.Object).EnumerateObject())
                    {
                        Schema.Require(Profile.IsToken(role.Name) && role.Value.ValueKind == JsonValueKind.String &&
                            !string.IsNullOrWhiteSpace(role.Value.GetString()), "Invalid role mapping.");
                        Models.Add(role.Name, role.Value.GetString()!);
                    }
                }
                _confidential = ai.Optional("confidentialNamespaces")?.Strings() ?? Array.Empty<string>();
                foreach (var ns in _confidential)
                {
                    Schema.Require(ns.Split('.').All(Profile.IsToken), "Invalid confidential namespace.");
                }
            }
            var format = root.Field("messageFormat", JsonValueKind.Object);
            format.Fields("syntax", "profile", "cldr");
            if (format.Text("syntax") != "mf2" || format.Text("profile") != "game-v1" || format.Text("cldr") != CldrData.Version)
            {
                throw new ProjectError("E-UNSUPPORTED-FEATURE", "Expected mf2, game-v1 and CLDR 49.");
            }

            if (root.TryGetProperty("markup", out _))
            {
                foreach (var tag in root.Field("markup", JsonValueKind.Object).EnumerateObject())
                {
                    Markup.Add(tag.Name, ReadRule(tag));
                }
            }
            if (root.TryGetProperty("fallbacks", out _))
            {
                foreach (var entry in root.Field("fallbacks", JsonValueKind.Object).EnumerateObject())
                {
                    _fallbacks.Add(Locale(entry.Name), entry.Value.Strings().Select(Locale).ToArray());
                }
            }
            foreach (var locale in Locales)
            {
                var chain = new List<string>();
                Visit(locale, new HashSet<string>(StringComparer.Ordinal), chain);
                Chains.Add(locale, chain.ToArray());
            }
        }

        private readonly string[] _confidential = Array.Empty<string>();

        internal Dictionary<string, string> Models { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        internal bool Confidential(string key)
        {
            return _confidential.Any(prefix => key == prefix || key.StartsWith(prefix + ".", StringComparison.Ordinal));
        }

        internal bool ReviewEnabled { get; }

        internal string SourceLocale { get; }

        internal string[] Locales { get; }

        internal HashSet<string> RequiredLocales { get; }

        internal BuildPolicy Dev { get; }

        internal BuildPolicy Release { get; }

        internal TierRule Tier(string name)
        {
            if (!_tiers.TryGetValue(name, out var rule))
            {
                rule = new TierRule(name);
                _tiers.Add(name, rule);
            }
            return rule;
        }

        internal Dictionary<string, TagRule> Markup { get; } = new Dictionary<string, TagRule>(StringComparer.Ordinal);

        internal Dictionary<string, string[]> Chains { get; } = new Dictionary<string, string[]>(StringComparer.Ordinal);

        internal string Locale(string locale)
        {
            Schema.Require(Locales.Contains(locale), $"Locale '{locale}' is not configured.");
            return locale;
        }

        private void Visit(string locale, HashSet<string> path, List<string> chain)
        {
            if (!path.Add(locale))
            {
                throw new ProjectError("E-FALLBACK", $"Fallback cycle at '{locale}'.");
            }
            if (!chain.Contains(locale))
            {
                chain.Add(locale);
                if (_fallbacks.TryGetValue(locale, out var children))
                {
                    foreach (var child in children)
                    {
                        Visit(child, path, chain);
                    }
                }
            }
            path.Remove(locale);
        }

        private static TagRule ReadRule(JsonProperty tag)
        {
            tag.Value.Fields("kind", "sync", "values");
            var kind = tag.Value.Text("kind");
            var sync = tag.Value.Text("sync");
            var values = tag.Value.TryGetProperty("values", out var list) ? list.Strings() : null;
            var valid = tag.Name switch
            {
                "game:em" => kind == "span" && values == null,
                "game:br" => kind == "standalone" && values == null,
                "game:color" => kind == "span" && values is { Length: > 0 } && values.All(v => v is "rare" or "warn"),
                "game:icon" => kind == "standalone" && (values == null || values.Length > 0 && values.All(Profile.IsToken)),
                _ => false
            };
            if (!valid || sync is not ("free" or "semantic" or "required"))
            {
                throw new ProjectError("E-MARKUP", $"Invalid tag rule '{tag.Name}'.");
            }
            return new TagRule(kind, sync, values);
        }
    }
}
