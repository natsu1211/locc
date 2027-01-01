using System;
using System.Linq;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    public sealed partial class ReviewWorkspace
    {
        /// <summary>Joins source findings to live messages by ID. Older reports can only suggest a key match.</summary>
        public JsonObject SourceCheck(Guid run)
        {
            var report = AiFiles.SourceCheck(_project.Snapshot.Root, run);
            var byKey = report.Items.Any(row => row.Id == null) ? _messages.ToDictionary(item => item.Key) : null;
            var items = report.Items.Select(row =>
            {
                Definition? current;
                if (row.Id == null)
                {
                    byKey!.TryGetValue(row.Key, out current);
                }
                else
                {
                    Reader.Messages.TryGetValue(row.Id, out current);
                }
                return new
                {
                    row.Key,
                    id = current?.Id,
                    currentKey = current?.Key,
                    source = current?.Text,
                    changed = current != null && row.Id != null
                        && (current.Revision != row.Revision || current.Context != row.Context),
                    legacy = row.Id == null,
                    confirmed = report.Confirmed.Contains(row.Key),
                    row.Issues
                };
            });
            return Json(new { report.Activity.Id, report.Remaining, items });
        }
    }
}
