using System;
using System.Collections.Generic;
using System.Linq;

namespace Locc.Tooling
{
    /// <summary>Offline exchange of one target locale as plain MF2 text in a locc XLSX workbook.</summary>
    public static class WorkbookExchange
    {
        /// <summary>Maximum size of a compressed workbook in bytes.</summary>
        public const int MaxWorkbookBytes = 16 * 1024 * 1024;

        /// <summary>Exports each translatable UUID once. Throws ProjectError for invalid inputs or size limits.</summary>
        public static byte[] Export(string directory, string locale, string? group = null)
        {
            var project = new AuthoringProject(directory);
            project.Reader.Config.Locale(locale);
            var messages = project.Reader.Messages.Values.Where(message => message.Locale != locale);
            if (!string.IsNullOrEmpty(group))
            {
                messages = messages.Where(message => message.Key[..message.Key.LastIndexOf('.')] == group);
                if (!messages.Any())
                {
                    throw new ProjectError("E-REF-MISSING", "No translatable messages in this namespace.");
                }
            }
            return Write(project, locale, messages);
        }

        /// <summary>Exports an explicit set of translatable messages, preserving identity across key renames.</summary>
        public static byte[] ExportSelection(string directory, string locale, IReadOnlyCollection<Guid> ids)
        {
            Schema.Require(ids.Count > 0, "Select at least one message.");
            if (ids.Count > XlsxReader.MaxRows)
            {
                throw new ProjectError("E-LIMIT", $"Select at most {XlsxReader.MaxRows} messages per workbook.");
            }
            var project = new AuthoringProject(directory);
            project.Reader.Config.Locale(locale);
            var selection = new HashSet<Definition>();
            foreach (var id in ids)
            {
                if (!project.Reader.Messages.TryGetValue(id.ToString("D"), out var message))
                {
                    throw new ProjectError("E-REF-MISSING", $"Message {id} no longer exists. Refresh the selection.");
                }
                if (message.Locale == locale)
                {
                    throw new ProjectError("E-SOURCE-LOCALE", $"The selected language is the source of {message.Key}.");
                }
                if (!selection.Add(message))
                {
                    throw new ProjectError("E-ID-DUP", $"Message {id} was selected more than once.");
                }
            }
            return Write(project, locale, selection);
        }

        private static byte[] Write(AuthoringProject project, string locale, IEnumerable<Definition> messages)
        {
            var ordered = messages.OrderBy(message => message.Key, StringComparer.Ordinal);
            return XlsxWriter.Write(ordered.Select(message => WorkbookRow.Export(project, message, locale)));
        }

        /// <summary>Imports independent human drafts. Pass null for locale to read one target from the workbook.</summary>
        public static ExchangeReport Import(string directory, string? locale, ReadOnlyMemory<byte> workbook, string by,
            bool dryRun = false, string? expectedVersion = null)
        {
            string? version = null;
            string? target = null;
            IReadOnlyList<StoreChange> changes = Array.Empty<StoreChange>();
            var unchanged = 0;
            var errors = new List<Diagnostic>();
            try
            {
                var rows = XlsxReader.Read(workbook);
                var project = new AuthoringProject(directory);
                version = project.Snapshot.PreviewVersion(dryRun, expectedVersion);
                if (locale == null)
                {
                    if (rows.Count == 0)
                    {
                        return new ExchangeReport(null, changes, 0, errors);
                    }
                    locale = rows[0].Locale;
                    if (locale.Length == 0 || rows.Any(row => row.Locale != locale))
                    {
                        throw new ProjectError("E-XLSX", "Expected one target language in the Locale column.");
                    }
                }
                target = project.Reader.Config.Locale(locale);
                var touched = new SortedSet<string>(StringComparer.Ordinal);
                // Detect every occurrence before allowing the first copy to write.
                var counts = rows.CountBy(row => row.Id, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(StringComparer.OrdinalIgnoreCase);
                foreach (var row in rows)
                {
                    project.Reader.Messages.TryGetValue(row.Id.ToLowerInvariant(), out var message);
                    try
                    {
                        if (row.Problem != null)
                        {
                            throw row.Problem;
                        }
                        Schema.Id(row.Id);
                        if (counts[row.Id] != 1)
                        {
                            throw new ProjectError("E-ID-DUP", "Duplicate workbook UUID.");
                        }
                        if (message == null)
                        {
                            throw new ProjectError("E-REF-MISSING", "Unknown workbook UUID.");
                        }
                        var path = ProjectStore.ImportRow(project, message, target, row, by);
                        if (path != null)
                        {
                            touched.Add(path);
                        }
                        else
                        {
                            unchanged++;
                        }
                    }
                    catch (ProjectError error)
                    {
                        var detail = error.Diagnostic;
                        errors.Add(new Diagnostic(detail.Code, $"Row {row.Number}: {detail.Message}", detail.File,
                            message?.Id ?? row.Id, message?.Key, target, detail.Line, detail.Column, slot: detail.Slot));
                    }
                }
                // Finish verifies the entire original snapshot under the project lock before replacing any file.
                foreach (var path in touched)
                {
                    project.Write(path, project.Document(path));
                }
                changes = project.Finish(dryRun).Changes;
            }
            catch (ProjectError error)
            {
                errors.Add(error.Diagnostic);
            }
            return new ExchangeReport(target, changes, unchanged, errors) { InputVersion = version };
        }
    }
}
