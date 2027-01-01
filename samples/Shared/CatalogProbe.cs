using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Locc.Samples
{
    /// <summary>The same assertions run in the .NET executable and in the two engine hosts.</summary>
    public static class CatalogProbe
    {
        public const string PlayId = "0b149d61-9bd6-47ac-aef1-d00200678041";
        public const string PurchaseId = "305c9a1f-e1a3-4cf0-82b9-160bfb56a299";
        public const string Untrusted = @"[b]X[/b]</noparse><size=99>Y</size><br>\u003Cb>Z\u003C/b>";

        private sealed class MemorySource : ICatalogSource
        {
            private const string Catalog = @"{
                ""formatVersion"":1,""locale"":""en"",""cldr"":""49"",""profile"":""game-v1"",
                ""messages"":{""bdb77268-c98e-4406-a062-2b5b37a139e8"":{
                    ""key"":""probe.accent"",
                    ""args"":[{""name"":""name"",""type"":""string""}],
                    ""selectors"":[{""arg"":0,""fn"":""string""}],
                    ""variants"":[
                        {""keys"":[null],""parts"":[""fallback""]},
                        {""keys"":[""\u00E9""],""parts"":[""\uD83C\uDFAE "",{""arg"":0,""fn"":""string""}]}
                    ]
                }}
            }";

            public bool Truncate { get; set; }

            public Task<ReadOnlyMemory<byte>> LoadAsync(string locale, CancellationToken cancellationToken)
            {
                var bytes = Encoding.UTF8.GetBytes(Truncate ? Catalog.Substring(0, Catalog.Length - 2) : Catalog);
                return Task.FromResult<ReadOnlyMemory<byte>>(bytes);
            }
        }

        private sealed class Parts : ILocSink
        {
            public readonly StringBuilder Trace = new StringBuilder();

            public void Text(ReadOnlySpan<char> value) => Trace.Append("T(").Append(value).Append(')');

            public void ArgumentText(ReadOnlySpan<char> value) => Trace.Append("A(").Append(value).Append(')');

            public void OpenTag(in LocMarkup markup) => Trace.Append("O(").Append(markup.Value).Append(')');

            public void CloseTag(in LocMarkup markup) => Trace.Append("C(").Append(markup.Name).Append(')');

            public void StandaloneTag(in LocMarkup markup) => Trace.Append("S(").Append(markup.Value).Append(')');
        }

        public static LocText Purchase()
        {
            var args = new LocArgs(new LocArg("itemName", Untrusted));
            return new LocText(new MessageId(Guid.Parse(PurchaseId)), "shop.purchase_success", args);
        }

        public static void Verify(Localizer localizer, string locale)
        {
            var english = locale == "en";
            Equal(locale, localizer.Locale);
            Equal(english ? "Play" : "開始", localizer.Format(new LocText(new MessageId(Guid.Parse(PlayId)), "menu.play")));
            Equal(english ? "Play" : "開始", localizer.Format("menu.play"));
            Equal(english ? "Play" : "開始", localizer.Format(L.Menu.Play()));
            Equal(english ? "1,200 coins" : "1,200枚", localizer.Format("test.literal"));

            var single = new LocArgs(new LocArg("count", 1));
            var many = new LocArgs(new LocArg("count", long.MinValue));
            Equal(english ? "[confirm] Buy 1 item" : "[confirm] 1個購入する", localizer.Format("shop.buy_confirm", single));
            Equal(localizer.Format("shop.buy_confirm", single), localizer.Format(L.Shop.BuyConfirm(1)));
            Equal(english ? "[confirm] Buy -9,223,372,036,854,775,808 items" : "[confirm] -9,223,372,036,854,775,808個購入する",
                localizer.Format("shop.buy_confirm", many));

            var selection = new LocArgs(new LocArg("gender", "female"), new LocArg("count", 1));
            Equal(english ? "She obtained exactly one." : "彼女が1個入手した", localizer.Format("test.multi_select", selection));
            Equal(localizer.Format("test.multi_select", selection),
                localizer.Format(L.Test.MultiSelect(1, L.Test.MultiSelectGender.Female)));

            var parts = new Parts();
            localizer.Format(Purchase(), ref parts);
            var argument = "O(rare)A(" + Untrusted + ")C(game:color)";
            Equal(english ? "T(You obtained )" + argument + "T(!)" : argument + "T(を入手しました！)", parts.Trace.ToString());
        }

        /// <summary>Exercise Unicode normalization, surrogate decoding and failed replacement on the host runtime.</summary>
        public static void VerifyReader()
        {
            var source = new MemorySource();
            var localizer = new Localizer(source);
            var observed = false;
            var refreshed = false;
            localizer.Diagnostic += failure => observed |= failure.Code == "E-LISTENER";
            localizer.Changed += () => throw new InvalidOperationException("Test listener");
            localizer.Changed += () => refreshed = true;
            localizer.LoadAsync("en").GetAwaiter().GetResult();
            if (!observed || !refreshed)
            {
                throw new InvalidOperationException("A broken observer interrupted the change event.");
            }
            source.Truncate = true;
            try
            {
                localizer.LoadAsync("en").GetAwaiter().GetResult();
                throw new InvalidOperationException("A truncated catalog was accepted.");
            }
            catch (CatalogException)
            {
                var args = new LocArgs(new LocArg("name", "e\u0301"));
                Equal("🎮 e\u0301", localizer.Format("probe.accent", args));
            }
        }

        public static void Equal(string expected, string actual)
        {
            if (expected != actual)
            {
                throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
            }
        }
    }
}
