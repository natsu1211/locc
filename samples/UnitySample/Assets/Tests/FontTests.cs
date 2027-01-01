using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Locc.Uni.Tests
{
    public class FontTests
    {
        [Test]
        public void SetLocale_BothControls_UseFallbackAndRestoreOriginalFonts()
        {
            var view = Object.Instantiate(Resources.Load<GameObject>("Play"));
            var richView = new GameObject("Rich", typeof(RectTransform), typeof(TextMeshProUGUI));
            var fonts = ScriptableObject.CreateInstance<LocFontSet>();
            var plain = view.GetComponent<Text>();
            var rich = richView.GetComponent<TextMeshProUGUI>();
            var original = plain.font;
            var originalRich = rich.font;
            var mappedRich = Resources.Load<TMP_FontAsset>("Fonts & Materials/LiberationSans SDF - Fallback");
            var mapped = mappedRich.sourceFontFile;
            Assert.That(mapped, Is.Not.Null.And.Not.EqualTo(original));
            Assert.That(mappedRich, Is.Not.EqualTo(originalRich));
            try
            {
                fonts.Entries = new[]
                {
                    new LocFontSet.Entry { Locale = "en", Plain = mapped, Fallbacks = new[] { "missing", "base" } },
                    new LocFontSet.Entry { Locale = "base", Rich = mappedRich }
                };
                view.GetComponent<LocalizedText>().Fonts = fonts;
                var binding = richView.AddComponent<LocalizedText>();
                binding.Fonts = fonts;
                binding.Bind(LocManager.Current, new LocText("menu.play"));

                LocManager.SetLocaleAsync("en").GetAwaiter().GetResult();
                Assert.That(plain.text, Is.EqualTo("Play"));
                Assert.That(plain.font, Is.EqualTo(mapped));
                Assert.That(rich.font, Is.EqualTo(mappedRich));
                LocManager.SetLocaleAsync("ja").GetAwaiter().GetResult();
                Assert.That(plain.text, Is.EqualTo("開始"));
                Assert.That(plain.font, Is.EqualTo(original));
                Assert.That(rich.font, Is.EqualTo(originalRich));
            }
            finally
            {
                Object.Destroy(view);
                Object.Destroy(richView);
                Object.Destroy(fonts);
            }
        }
    }
}
