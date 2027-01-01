using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Locc.Uni
{
    // Each Inspector and Preview window owns one snapshot, separate from the game's Localizer.
    internal sealed class LocPreviewModel
    {
        private sealed class StagedSource : ICatalogSource
        {
            private readonly string _directory;

            internal StagedSource(string directory)
            {
                _directory = directory;
            }

            public Task<ReadOnlyMemory<byte>> LoadAsync(string locale, CancellationToken cancellationToken)
            {
                return Task.FromResult<ReadOnlyMemory<byte>>(File.ReadAllBytes(Path.Combine(_directory, locale + ".bytes")));
            }
        }

        private LocSettings _settings;
        private Localizer _localizer;
        private string _catalogError = "";
        private LocIndex.Message _selection;
        private string[] _values = Array.Empty<string>();

        internal LocIndex Index { get; private set; }

        internal string SelectedId { get; private set; } = "";

        internal LocIndex.Message Current => Index == null ? null : _selection;

        internal string[] Locales { get; private set; } = Array.Empty<string>();

        internal int SelectedLocale { get; private set; }

        internal string Locale => Locales.Length == 0 ? "" : Locales[SelectedLocale];

        internal IReadOnlyList<string> Values => _values;

        internal string Result { get; private set; } = "";

        internal string Error { get; private set; } = "";

        internal bool CanApply => Current != null && _localizer != null && Error.Length == 0;

        internal void Apply(Localizer player)
        {
            try
            {
                player.LoadAsync(Locale).GetAwaiter().GetResult();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or CatalogException or InvalidOperationException)
            {
                Result = "";
                Error = $"Cannot apply {Locale}. {error.Message}";
            }
        }

        internal void Reload(LocSettings settings)
        {
            _settings = settings;
            Index = LocIndex.Load(settings);
            _localizer = null;
            _catalogError = "";
            if (Index == null)
            {
                // Hide stale output but keep the last inputs until a valid index can reconcile them.
                Render();
                return;
            }
            ReadLocales();
            SelectMessage(SelectedId);
        }

        private void ReadLocales()
        {
            var locale = Locale;
            var directory = _settings.CatalogDirectory;
            try
            {
                Locales = Directory.Exists(directory)
                    ? Array.ConvertAll(Directory.GetFiles(directory, "*.bytes"), Path.GetFileNameWithoutExtension)
                    : Array.Empty<string>();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Keep the last locale choice and the newly published index available for binding.
                _catalogError = $"Cannot read preview catalogs. {error.Message}";
                return;
            }
            _catalogError = "";
            Array.Sort(Locales, StringComparer.Ordinal);
            SelectedLocale = Math.Max(0, Array.IndexOf(Locales, locale));
        }

        internal void SelectMessage(string id)
        {
            var previous = _selection;
            SelectedId = id;
            _selection = id.Length == 0 ? null : Index?.Find(id);
            if (Current == null)
            {
                _values = Array.Empty<string>();
            }
            else
            {
                _values = Array.ConvertAll(Current.args, argument => InitialValue(argument, previous));
            }
            Render();
        }

        private string InitialValue(LocIndex.Argument argument, LocIndex.Message previous)
        {
            // A regenerated index can reorder arguments or change the available enum values.
            if (previous?.id == Current.id)
            {
                var index = Array.FindIndex(previous.args, old => old.name == argument.name && old.type == argument.type);
                if (index >= 0 && (argument.type != "enum" || Array.IndexOf(argument.values, _values[index]) >= 0))
                {
                    return _values[index];
                }
            }
            return argument.type switch
            {
                "int" => "1",
                "enum" => argument.values[0],
                "message" => Array.Find(Index.messages, message => message.args.Length == 0)?.key ?? "",
                _ => argument.name
            };
        }

        internal void SelectLocale(int index)
        {
            if (index != SelectedLocale)
            {
                SelectedLocale = index;
                Retry();
            }
        }

        internal void SetArgument(int index, string value)
        {
            if (_values[index] != value)
            {
                _values[index] = value;
                Render();
            }
        }

        internal void Retry()
        {
            _localizer = null;
            if (_catalogError.Length > 0)
            {
                ReadLocales();
            }
            Render();
        }

        private void Render()
        {
            Result = "";
            Error = _catalogError;
            if (Current == null || Locales.Length == 0 || Error.Length > 0)
            {
                return;
            }
            if (_localizer == null)
            {
                try
                {
                    _localizer = Load(_settings, Locale);
                    _localizer.Diagnostic += diagnostic => Error = $"{diagnostic.Code} ({diagnostic.Key})";
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or CatalogException)
                {
                    Error = $"Cannot preview {Locale}. {error.Message}";
                    return;
                }
            }

            var args = new LocArg[Current.args.Length];
            for (var i = 0; i < args.Length; i++)
            {
                var arg = Current.args[i];
                var value = _values[i];
                if (arg.type == "int")
                {
                    if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                    {
                        Error = $"Enter a signed integer for {arg.name}.";
                        return;
                    }
                    args[i] = new LocArg(arg.name, number);
                }
                else if (arg.type == "message")
                {
                    args[i] = new LocArg(arg.name, new LocText(value));
                }
                else
                {
                    args[i] = new LocArg(arg.name, value);
                }
            }
            var reference = new LocText(new MessageId(Guid.Parse(Current.id)), Current.key, new LocArgs(args));
            if (_localizer.TryFormat(reference, out var result))
            {
                Result = result;
            }
            else if (Error.Length == 0)
            {
                Error = $"Cannot format {Current.key}. Check arguments and nested message keys.";
            }
        }

        internal static Localizer Load(LocSettings settings, string locale)
        {
            var localizer = new Localizer(new StagedSource(settings.CatalogDirectory));
            localizer.LoadAsync(locale).GetAwaiter().GetResult();
            return localizer;
        }
    }
}
