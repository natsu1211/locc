using System;
using System.Collections.Generic;
using System.Linq;

namespace Locc.Tooling
{
    /// <summary>Coverage, review counts and the per-UUID decisions that explain them.</summary>
    public sealed class ProjectStatus
    {
        internal ProjectStatus(string profile, List<MessageStatus> messages)
        {
            Profile = profile;
            Messages = messages.AsReadOnly();
            Locales = messages.GroupBy(row => row.Locale).OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => new LocaleSummary(group.Key, group)).ToArray();
        }

        /// <summary>Name of the build policy used for selection.</summary>
        public string Profile { get; }

        /// <summary>Summary of source, translation and fallback counts by requested language.</summary>
        public IReadOnlyList<LocaleSummary> Locales { get; }

        /// <summary>Details for each compiled source and target locale.</summary>
        public IReadOnlyList<MessageStatus> Messages { get; }
    }
}
