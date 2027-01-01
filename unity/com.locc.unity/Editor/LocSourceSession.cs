#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace Locc.Uni
{
    // Only the CLI reads and mutates authoring records. The editor owns a draft and its opening snapshot.
    internal sealed class LocSourceSession
    {
        private readonly Func<string[], ProcessStartInfo> _command;
        private readonly Func<Task> _generate;
        private readonly Action? _verifyProject;
        private LocSourceDraft _opened = new LocSourceDraft();
        private XElement? _snapshot;
        private XElement? _latest;
        private string _id = "";

        internal LocSourceSession(Func<string[], ProcessStartInfo> command, Func<Task> generate, Action? verifyProject = null)
        {
            _command = command;
            _generate = generate;
            _verifyProject = verifyProject;
        }

        internal LocSourceDraft Draft { get; private set; } = new LocSourceDraft();

        internal LocSourceDraft? Latest { get; private set; }

        internal string Id => _id;

        internal string SourceFile => _snapshot?.Element("file")?.Value ?? "";

        internal string SourceLocale => _snapshot?.Element("sourceLocale")?.Value ?? "";

        internal bool Generated => (bool?)_snapshot?.Element("generated") == true;

        internal bool CanKeepEdits => _latest != null && (bool?)_latest.Element("generated") != true;

        internal bool Loaded => _id.Length == 0 || _snapshot != null;

        internal bool Busy { get; private set; }

        internal bool Saved { get; private set; }

        internal bool NeedsGeneration { get; private set; }

        internal bool Dirty => !Draft.Matches(_opened);

        internal bool CanSave => Loaded && !Busy && !Generated && Latest == null && !NeedsGeneration && Dirty;

        internal string Error { get; private set; } = "";

        internal int ErrorLine { get; private set; }

        internal int ErrorColumn { get; private set; }

        internal bool HasPatternLocation { get; private set; }

        internal event Action? Changed;

        // Retain the opening record independently of an invalid or incomplete draft during an editor reload.
        internal string OpeningJson()
        {
            if (_snapshot == null)
            {
                return "";
            }
            return LocSourceCodec.Encode(new XElement("root", _snapshot.Attributes(), _snapshot.Nodes()));
        }

        internal void Restore(string opening, LocSourceDraft draft, bool needsGeneration)
        {
            if (opening.Length > 0)
            {
                Accept(LocSourceCodec.Read(opening));
            }
            Draft = draft;
            NeedsGeneration = needsGeneration;
        }

        internal Task OpenAsync(string id)
        {
            if (Busy)
            {
                return Task.CompletedTask;
            }
            _id = id;
            _snapshot = null;
            return RunAsync(async () =>
            {
                var response = await ReadAsync();
                if (Succeeded(response))
                {
                    Accept(Source(response));
                }
            });
        }

        internal Task SaveAsync()
        {
            if (!CanSave)
            {
                return Task.CompletedTask;
            }
            return RunAsync(async () =>
            {
                _verifyProject?.Invoke();
                var input = LocSourceCodec.Request(_snapshot, _opened, Draft);
                var create = _snapshot == null;
                var command = _command(new[] { "message", create ? "add" : "set", "--input", "-" });
                // Put the key after all options, even if it starts with two hyphens.
                command.ArgumentList.Add("--");
                command.ArgumentList.Add(create ? Draft.Key : _opened.Key);
                var response = await LocSourceProcess.RunAsync(command, input);
                if (!Succeeded(response))
                {
                    if (!create && Diagnostics(response).Any(item => item.Element("code")?.Value == "E-CONFLICT"))
                    {
                        // A key may have been reused. Fetch the original identity for comparison only.
                        var current = await ReadAsync();
                        if (Succeeded(current))
                        {
                            _latest = Source(current);
                            Latest = LocSourceCodec.Draft(_latest);
                        }
                    }
                    return;
                }
                Accept(Source(response));
                NeedsGeneration = true;
                Changed?.Invoke();
                await GenerateAsync();
            });
        }

        internal Task RetryGenerationAsync()
        {
            return NeedsGeneration ? RunAsync(GenerateAsync) : Task.CompletedTask;
        }

        internal void Resolve(bool keepMine)
        {
            var mine = Draft;
            var opened = _opened;
            Accept(_latest!);
            _latest = null;
            Latest = null;
            if (keepMine)
            {
                Draft.KeepEdits(opened, mine);
            }
            ClearError();
            Changed?.Invoke();
        }

        private Task<XElement> ReadAsync() => LocSourceProcess.RunAsync(_command(new[] { "message", "get", _id }), null);

        private async Task GenerateAsync()
        {
            _verifyProject?.Invoke();
            await _generate();
            NeedsGeneration = false;
            Saved = true;
        }

        private async Task RunAsync(Func<Task> operation)
        {
            if (Busy)
            {
                return;
            }
            ClearError();
            Saved = false;
            Busy = true;
            Changed?.Invoke();
            try
            {
                await operation();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
                InvalidOperationException or ArgumentException or Win32Exception or XmlException or SerializationException)
            {
                Error = error.Message;
            }
            finally
            {
                Busy = false;
                Changed?.Invoke();
            }
        }

        private void ClearError()
        {
            Error = "";
            ErrorLine = 0;
            ErrorColumn = 0;
            HasPatternLocation = false;
        }

        private static XElement Source(XElement report)
        {
            return report.Element("operation")?.Element("source") ?? throw new InvalidDataException(LocUi.InvalidSourceResponse);
        }

        private void Accept(XElement source)
        {
            _snapshot = source;
            _id = source.Element("message")!.Element("id")!.Value;
            _opened = LocSourceCodec.Draft(source);
            Draft = LocSourceCodec.Draft(source);
        }

        private static IEnumerable<XElement> Diagnostics(XElement report)
        {
            return report.Elements("diagnostics").Elements();
        }

        private bool Succeeded(XElement report)
        {
            if ((bool?)report.Element("success") == true)
            {
                return true;
            }
            var items = Diagnostics(report).ToArray();
            if (items.Length == 0)
            {
                throw new InvalidDataException(LocUi.InvalidSourceResponse);
            }
            var error = items.FirstOrDefault(item => item.Element("severity")?.Value == "error") ?? items[0];
            ErrorLine = (int?)error.Element("line") ?? 0;
            ErrorColumn = (int?)error.Element("column") ?? 0;
            // Other diagnostics can also have a locale and a default 1:1 location.
            HasPatternLocation = ErrorLine > 0 && ErrorColumn > 0 && error.Element("code")?.Value is
                "E-SYNTAX" or "E-ARG-TYPE" or "E-ARG-UNKNOWN" or "E-MATCH" or "E-MARKUP" or "E-VAR" or "E-UNSUPPORTED-FEATURE";
            Error = string.Join("\n", items.Select(Describe));
            return false;
        }

        private static string Describe(XElement item)
        {
            var file = item.Element("file")?.Value;
            var location = string.IsNullOrEmpty(file) ? "" : $"{file}:{item.Element("line")?.Value}:{item.Element("column")?.Value}  ";
            return $"{item.Element("code")?.Value}  {location}{item.Element("message")?.Value}";
        }
    }
}
