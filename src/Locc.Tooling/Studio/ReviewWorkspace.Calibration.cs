using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    public sealed partial class ReviewWorkspace
    {
        /// <summary>Groups distinct model suggestions by language, tier, model and prompt version.</summary>
        public JsonArray Calibration()
        {
            var outcomes = new List<JsonObject>();
            foreach (var locale in Reader.Config.Locales)
            {
                var decisions = new Dictionary<(string Id, string Rev, string Slot, string Origin, string Text), JsonObject>();
                foreach (var item in ReviewEvent.Read(_project.Snapshot.Root, locale))
                {
                    decisions[(item["id"]!.ToString(), item["rev"]!.ToString(), item["slot"]!.ToString(),
                        item["origin"]!.ToString(), item["aiText"]!.ToString())] = item;
                }
                foreach (var message in _messages)
                {
                    if (!Reader.Translations.TryGetValue((message.Id, locale), out var entry))
                    {
                        continue;
                    }
                    foreach (var slot in new[] { entry.Current, entry.Candidate })
                    {
                        // A retained approval can span several revisions. Count the recorded human action once.
                        if (slot is not { IsAi: true, SealValid: true, Invalid: null, State: "draft" or "checked" })
                        {
                            continue;
                        }
                        decisions.TryAdd((message.Id, slot.Revision, slot.Slot, slot.Origin, slot.Text), new JsonObject
                        {
                            ["locale"] = locale,
                            ["tier"] = message.Tier,
                            ["origin"] = slot.Origin,
                            ["kind"] = "unreviewed"
                        });
                    }
                }
                outcomes.AddRange(decisions.Values);
            }
            var groups = outcomes.GroupBy(item => new
            {
                locale = item["locale"]!.ToString(),
                tier = item["tier"]!.ToString(),
                origin = item["origin"]!.ToString()
            });
            var summary = groups.OrderBy(group => group.Key.locale, StringComparer.Ordinal)
                .ThenBy(group => group.Key.tier, StringComparer.Ordinal)
                .ThenBy(group => group.Key.origin, StringComparer.Ordinal)
                .Select(group =>
                {
                    var origin = group.Key.origin;
                    var separator = origin.LastIndexOf('@');
                    var model = separator > 3 ? origin[3..separator] : origin[3..];
                    var prompt = separator > 3 ? origin[(separator + 1)..] : "";
                    int Count(string kind) => group.Count(entry => entry["kind"]!.ToString() == kind);
                    var severity = new[] { "info", "warning", "error" }.ToDictionary(level => level,
                        level => group.Count(entry => entry["severity"]?.ToString() == level));
                    return new
                    {
                        group.Key.locale,
                        group.Key.tier,
                        model,
                        prompt,
                        approved = Count("approved"),
                        corrected = Count("corrected"),
                        rejected = Count("rejected"),
                        accepted = Count("accepted"),
                        unreviewed = Count("unreviewed"),
                        severity
                    };
                });
            return JsonSerializer.SerializeToNode(summary)!.AsArray();
        }
    }
}
