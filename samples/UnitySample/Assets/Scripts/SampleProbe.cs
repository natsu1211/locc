using System;
using Locc.Samples;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Locc.Uni.Samples
{
    /// <summary>Checks the same controls and resource loads in Play Mode and in a standalone player.</summary>
    public static class SampleProbe
    {
        public static void Run()
        {
            CatalogProbe.VerifyReader();
            var localizer = LocManager.Current;
            var canvas = new GameObject("Catalog sample", typeof(Canvas));
            var changes = 0;
            localizer.Changed += CountChange;
            try
            {
                var plain = UnityEngine.Object.Instantiate(Resources.Load<Text>("Play"), canvas.transform);
                var rich = Create<TextMeshProUGUI>(canvas.transform);
                var playBinding = plain.GetComponent<LocalizedText>();
                var itemBinding = rich.gameObject.AddComponent<LocalizedText>();
                itemBinding.Bind(localizer, CatalogProbe.Purchase());
                foreach (var locale in new[] { "en", "ja", "ja", "en" })
                {
                    LocManager.SetLocaleAsync(locale).GetAwaiter().GetResult();
                    CatalogProbe.Verify(localizer, locale);
                    CatalogProbe.Equal(locale == "en" ? "Play" : "開始", plain.text);
                    if (plain.supportRichText || !rich.richText || rich.parseCtrlCharacters)
                    {
                        throw new InvalidOperationException("Untrusted control text is not protected.");
                    }
                    if (locale == "en")
                    {
                        rich.ForceMeshUpdate();
                        CatalogProbe.Equal("You obtained " + CatalogProbe.Untrusted + "!", rich.GetParsedText());
                        if (!rich.text.Contains("<color=#438ADE>"))
                        {
                            throw new InvalidOperationException("The semantic color is missing.");
                        }
                    }
                    else if (!rich.text.EndsWith("を入手しました！", StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException("TMP did not switch locale.");
                    }
                }
                if (changes != 4)
                {
                    throw new InvalidOperationException("Missing same-locale refresh.");
                }
                playBinding.enabled = false;
                LocManager.SetLocaleAsync("ja").GetAwaiter().GetResult();
                CatalogProbe.Equal("Play", plain.text);
                playBinding.enabled = true;
                CatalogProbe.Equal("開始", plain.text);
            }
            finally
            {
                localizer.Changed -= CountChange;
                UnityEngine.Object.Destroy(canvas);
            }

            void CountChange()
            {
                changes++;
            }
        }

        private static T Create<T>(Transform parent) where T : Graphic
        {
            var view = new GameObject(typeof(T).Name, typeof(RectTransform));
            view.transform.SetParent(parent, false);
            var graphic = view.AddComponent<T>();
            graphic.rectTransform.sizeDelta = new Vector2(1000, 120);
            return graphic;
        }

#if !UNITY_EDITOR
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void RunPlayer()
        {
            try
            {
                Run();
#if ENABLE_IL2CPP
                Debug.Log("LOCC UNITY IL2CPP PASS");
#else
                Debug.Log("LOCC UNITY MONO PASS");
#endif
                Application.Quit(0);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                Application.Quit(1);
            }
        }
#endif
    }
}
