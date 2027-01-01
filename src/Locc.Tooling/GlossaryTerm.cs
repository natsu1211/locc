using System;
using System.Linq;
using System.Text.Json;

namespace Locc.Tooling
{
    internal sealed class GlossaryTerm
    {
        private readonly string _locale;
        private readonly string _policy;
        private readonly string[] _scope;
        private readonly string[] _forms;

        internal GlossaryTerm(JsonElement term, ProjectConfig config)
        {
            term.Fields("locale", "source", "target", "policy", "scope", "forms", "strict");
            _locale = config.Locale(term.Text("locale"));
            Source = term.Text("source");
            _policy = term.Text("policy");
            Schema.Require(_policy is "required" or "preferred" or "forbidden" or "do-not-translate",
                "Unknown glossary policy.");
            Strict = term.Flag("strict");
            Schema.Require(!Strict || _policy == "do-not-translate", "Only literal identifiers can be strict.");
            _scope = term.Optional("scope")?.Strings() ?? Array.Empty<string>();
            var target = _policy == "do-not-translate" ? Source : term.Text("target");
            Schema.Require(!string.IsNullOrWhiteSpace(Source) && !string.IsNullOrWhiteSpace(target), "Empty glossary term.");
            var forms = term.Optional("forms")?.Strings() ?? Array.Empty<string>();
            Schema.Require(_policy != "do-not-translate" || forms.Length == 0, "Identifiers must remain literal.");
            _forms = forms.Prepend(target).ToArray();
        }

        internal string Source { get; }

        internal bool Strict { get; }

        internal object Context() => new { source = Source, policy = _policy, forms = _forms, strict = Strict };

        internal bool Applies(string key, string locale)
        {
            return locale == _locale && (_scope.Length == 0 || _scope.Any(prefix =>
                key == prefix || key.StartsWith(prefix + ".", StringComparison.Ordinal)));
        }

        internal bool Matches(string value)
        {
            var found = _forms.Any(form => value.Contains(form, StringComparison.Ordinal));
            return _policy == "forbidden" ? !found : found;
        }
    }
}
