using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Locc
{
    /// <summary>Publishes a complete catalog atomically and formats synchronously against one snapshot per call.</summary>
    public sealed class Localizer
    {
        private readonly ICatalogSource _source;
        private readonly object _gate = new object();
        private readonly HashSet<string> _earlyLookups = new HashSet<string>(StringComparer.Ordinal);
        private Catalog? _catalog;
        private long _request;

        /// <summary>Creates a localizer without loading a catalog. The host controls when loading starts.</summary>
        public Localizer(ICatalogSource source)
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
        }

        /// <summary>The currently published locale, or an empty string before the first successful load.</summary>
        public string Locale => Volatile.Read(ref _catalog)?.Locale ?? "";

        /// <summary>True after the first successful publication, including during subsequent loads.</summary>
        public bool IsReady => Volatile.Read(ref _catalog) != null;

        /// <summary>Raised after publication. A failed observer reports E-LISTENER without skipping later observers.</summary>
        public event Action? Changed;

        /// <summary>Reports lookup and formatting failures. A failed load throws to its caller instead.</summary>
        public event Action<LocDiagnostic>? Diagnostic;

        /// <summary>Checks compatibility without loading or publishing a catalog.</summary>
        internal static void ValidateCatalog(ReadOnlyMemory<byte> bytes, string locale)
        {
            CatalogReader.Read(bytes, locale);
        }

        /// <summary>Only the last request may publish. Failure or cancellation retains the previous snapshot.</summary>
        public async Task LoadAsync(string locale, CancellationToken cancellationToken = default)
        {
            long request;
            lock (_gate)
            {
                request = ++_request;
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (!CldrData.Supports(locale))
            {
                throw new CatalogException("Unsupported locale.");
            }

            var bytes = await _source.LoadAsync(locale, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var next = CatalogReader.Read(bytes, locale);
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (request != _request)
                {
                    return;
                }
                Volatile.Write(ref _catalog, next);
                _earlyLookups.Clear();
            }
            var listeners = Changed;
            if (listeners == null)
            {
                return;
            }
            foreach (Action listener in listeners.GetInvocationList())
            {
                try
                {
                    listener();
                }
                catch (Exception error)
                {
                    Report(new LocDiagnostic("E-LISTENER", locale, error));
                }
            }
        }

        private void Report(LocDiagnostic diagnostic)
        {
            var observers = Diagnostic;
            if (observers == null)
            {
                return;
            }
            foreach (Action<LocDiagnostic> observer in observers.GetInvocationList())
            {
                try
                {
                    observer(diagnostic);
                }
                catch (Exception)
                {
                    // Reporting a broken diagnostic observer through this event would recurse.
                }
            }
        }

        /// <summary>Formats a dynamic key. Prefer generated accessors, which look messages up by stable UUID.</summary>
        public string Format(string key, in LocArgs args = default) => Format(new LocText(key, args));

        /// <summary>Returns plain text, with line breaks and bracketed icon names.</summary>
        public string Format(in LocText text)
        {
            TryFormat(text, out var result);
            return result;
        }

        /// <summary>Formats a message and returns false for any failed lookup or expansion, even after diagnostics are deduplicated.</summary>
        public bool TryFormat(in LocText reference, out string result)
        {
            var catalog = Volatile.Read(ref _catalog);
            var message = catalog?.Find(reference);
            if (message?.Text != null && message.Arguments.Length == 0 && reference.Args.Values.IsEmpty)
            {
                result = message.Text;
                return true;
            }
            var sink = new PlainTextSink();
            var success = Render(catalog, reference, ref sink);
            result = sink.ToString();
            return success;
        }

        /// <summary>Writes trusted markup separately from literal and argument text and returns false like <see cref="TryFormat"/>.</summary>
        public bool Format<TSink>(in LocText text, ref TSink sink) where TSink : ILocSink
        {
            return Render(Volatile.Read(ref _catalog), text, ref sink);
        }

        private bool Render<TSink>(Catalog? catalog, in LocText text, ref TSink sink) where TSink : ILocSink
        {
            if (catalog == null)
            {
                var key = text.DisplayKey;
                if (key.Length > Profile.MaxText)
                {
                    key = "?";
                }
                var diagnostic = Diagnostic;
                if (diagnostic != null)
                {
                    bool report;
                    lock (_gate)
                    {
                        report = _earlyLookups.Add(key);
                    }
                    if (report)
                    {
                        Report(new LocDiagnostic("E-NOT-READY", key));
                    }
                }
                sink.Text(("[" + key + "]").AsSpan());
                return false;
            }
            var formatter = new MessageFormatter(catalog, Diagnostic == null ? null : Report);
            return formatter.Render(text, ref sink);
        }
    }
}
