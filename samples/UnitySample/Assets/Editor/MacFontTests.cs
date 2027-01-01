#if UNITY_EDITOR_OSX
using NUnit.Framework;
using UnityEngine;

namespace Locc.Uni.Samples
{
    public class MacFontTests
    {
        [Test]
        public void Resolve_MappedJapaneseFallback_CoversSampleGlyphs()
        {
            var fonts = ScriptableObject.CreateInstance<LocFontSet>();
            var systemFont = Font.CreateDynamicFontFromOSFont("Hiragino Sans", 24);
            try
            {
                fonts.Entries = new[]
                {
                    new LocFontSet.Entry { Locale = "en", Fallbacks = new[] { "ja" } },
                    new LocFontSet.Entry { Locale = "ja", Plain = systemFont }
                };
                var mapped = fonts.Resolve("en").Plain;
                Assert.That(mapped, Is.EqualTo(systemFont));
                mapped.RequestCharactersInTexture("開始", 24);
                Assert.That(mapped.HasCharacter('開'), Is.True);
                Assert.That(mapped.HasCharacter('始'), Is.True);
            }
            finally
            {
                Object.DestroyImmediate(systemFont);
                Object.DestroyImmediate(fonts);
            }
        }
    }
}
#endif
