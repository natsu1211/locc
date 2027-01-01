#nullable enable

using System;
using System.Threading;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Locc.Uni
{
    /// <summary>Event-driven binder for a UGUI Text or TextMeshProUGUI on this GameObject.</summary>
    [DisallowMultipleComponent]
    public sealed class LocalizedText : MonoBehaviour
    {
        [SerializeField] private string _messageUuid = "";
        [SerializeField] private string _keyHint = "";
        [SerializeField] private LocFontSet? _fonts;

        private Text? _plain;
        private TextMeshProUGUI? _rich;
        private Font? _originalPlain;
        private TMP_FontAsset? _originalRich;
        private Localizer? _localizer;
        private LocText _reference;
        private Action? _subscription;

        /// <summary>Serialized stable ID, empty on a purely dynamic binding.</summary>
        public string MessageUuid => _messageUuid;

        /// <summary>Informational name preserved for review after renames.</summary>
        public string KeyHint => _keyHint;

        /// <summary>Set or clear locale-dependent font overrides.</summary>
        public LocFontSet? Fonts
        {
            get => _fonts;
            set
            {
                _fonts = value;
                if (_subscription != null)
                {
                    Refresh();
                }
            }
        }

        private void Awake()
        {
            _plain = GetComponent<Text>();
            _rich = GetComponent<TextMeshProUGUI>();
            _originalPlain = _plain?.font;
            _originalRich = _rich?.font;
            if (_localizer == null && _messageUuid.Length != 0)
            {
                _localizer = LocManager.Current;
                _reference = SerializedText(default);
            }
        }

        /// <summary>Construct a stable reference from this binding without touching its target control.</summary>
        public LocText SerializedText(LocArgs arguments = default)
        {
            return new LocText(new MessageId(Guid.Parse(_messageUuid)), _keyHint, arguments);
        }

        /// <summary>Resolve the serialized UUID. The hint can be stale after a rename.</summary>
        public void Bind(Localizer localizer, LocArgs arguments = default)
        {
            Bind(localizer, SerializedText(arguments));
        }

        /// <summary>Set a new message and update the target immediately when enabled.</summary>
        public void Bind(Localizer localizer, LocText text)
        {
            Unsubscribe();
            _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
            _reference = text;
            if (isActiveAndEnabled)
            {
                Subscribe();
            }
        }

        private void OnEnable() => Subscribe();

        private void OnDisable() => Unsubscribe();

        private void Subscribe()
        {
            if (_localizer == null)
            {
                return;
            }
            // An old notification can still be in flight after this row returns to the pool.
            var context = SynchronizationContext.Current;
            var mainThread = Thread.CurrentThread.ManagedThreadId;
            var pending = 0;
            Action? subscription = null;
            subscription = Changed;
            _subscription = subscription;
            _localizer.Changed += subscription;
            Refresh();

            void Changed()
            {
                if (Thread.CurrentThread.ManagedThreadId == mainThread)
                {
                    Apply(null);
                }
                else if (Interlocked.Exchange(ref pending, 1) == 0)
                {
                    context.Post(Apply, null);
                }
            }

            void Apply(object? state)
            {
                Interlocked.Exchange(ref pending, 0);
                if (ReferenceEquals(_subscription, subscription))
                {
                    Refresh();
                }
            }
        }

        private void Unsubscribe()
        {
            if (_localizer != null)
            {
                _localizer.Changed -= _subscription;
                _subscription = null;
            }
        }

        private void Refresh()
        {
            if (_localizer == null || !_localizer.IsReady)
            {
                return;
            }
            var fonts = _fonts != null ? _fonts.Resolve(_localizer.Locale) : default;
            if (_plain != null)
            {
                var font = fonts.Plain ?? _originalPlain;
                if (_plain.font != font)
                {
                    _plain.font = font;
                }
                _plain.supportRichText = false;
                var value = _localizer.Format(_reference);
                if (_plain.text != value)
                {
                    _plain.text = value;
                }
            }
            if (_rich != null)
            {
                var font = fonts.Rich ?? _originalRich;
                if (_rich.font != font)
                {
                    _rich.font = font;
                }
                _rich.richText = true;
                _rich.parseCtrlCharacters = false;
                var renderer = new TmpTagRenderer();
                _localizer.Format(_reference, ref renderer);
                var value = renderer.ToString();
                if (_rich.text != value)
                {
                    _rich.text = value;
                }
            }
        }
    }
}
