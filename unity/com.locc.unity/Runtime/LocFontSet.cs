#nullable enable

using System;
using TMPro;
using UnityEngine;

namespace Locc.Uni
{
    /// <summary>Locale overrides. Configure per-glyph fallback on the font assets themselves.</summary>
    [CreateAssetMenu(menuName = "Locc/Font Set")]
    public sealed class LocFontSet : ScriptableObject
    {
        /// <summary>Each control uses its own first available font in the ordered chain.</summary>
        [Serializable]
        public sealed class Entry
        {
            /// <summary>Catalog locale or a named fallback.</summary>
            public string Locale = "";

            /// <summary>UGUI override.</summary>
            public Font? Plain;

            /// <summary>TextMeshPro override.</summary>
            public TMP_FontAsset? Rich;

            /// <summary>Explicit ordered list of alternate entries, without recursive traversal.</summary>
            public string[] Fallbacks = Array.Empty<string>();
        }

        /// <summary>One entry per locale.</summary>
        public Entry[] Entries = Array.Empty<Entry>();

        /// <summary>Pick the first available font for each control. Null keeps its original font.</summary>
        public (Font? Plain, TMP_FontAsset? Rich) Resolve(string locale)
        {
            var entry = Find(locale);
            if (entry == null)
            {
                return default;
            }
            var plain = entry.Plain;
            var rich = entry.Rich;
            foreach (var name in entry.Fallbacks)
            {
                if (plain != null && rich != null)
                {
                    break;
                }
                var alternate = Find(name);
                plain ??= alternate?.Plain;
                rich ??= alternate?.Rich;
            }
            return (plain, rich);
        }

        private Entry? Find(string locale)
        {
            foreach (var entry in Entries)
            {
                if (entry.Locale == locale)
                {
                    return entry;
                }
            }
            return null;
        }
    }
}
