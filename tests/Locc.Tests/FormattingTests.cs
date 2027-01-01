using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public class FormattingTests
    {
        private struct CountingSink : ILocSink
        {
            public int Characters { get; private set; }

            public int Depth { get; private set; }

            public void Text(ReadOnlySpan<char> value) => Characters += value.Length;

            public void ArgumentText(ReadOnlySpan<char> value) => Characters += value.Length;

            public void OpenTag(in LocMarkup markup) => Depth++;

            public void CloseTag(in LocMarkup markup) => Depth--;

            public void StandaloneTag(in LocMarkup markup) => Characters += (markup.Value?.Length ?? 0) + 2;
        }

        private static readonly Argument s_count = new Argument("n", "int");
        private static readonly Argument s_name = new Argument("name", "string");

        [Test]
        public async Task Format_PlainText_UsesIdAndKeyAndIgnoresStaleHint()
        {
            var localizer = await TestCatalog.Load(TestCatalog.Compile("開始 🎮"));
            var id = new MessageId(Guid.Parse(TestCatalog.Id));
            Assert.That(localizer.Format(new LocText(id, "test.main")), Is.EqualTo("開始 🎮"));
            Assert.That(localizer.Format("test.main"), Is.EqualTo("開始 🎮"));
            Assert.That(localizer.Format(new LocText(id, "old.name")), Is.EqualTo("開始 🎮"));
            Assert.That(localizer.TryFormat(new LocText(id, "x"), out var text), Is.True);
            Assert.That(text, Is.EqualTo("開始 🎮"));
        }

        [Test]
        public async Task Format_IdWithoutHint_ResolvesById()
        {
            var localizer = await TestCatalog.Load(TestCatalog.Compile("開始 🎮"));
            var id = new MessageId(Guid.Parse(TestCatalog.Id));
            Assert.That(localizer.Format(new LocText(id)), Is.EqualTo("開始 🎮"));
        }

        [Test]
        public async Task Format_MissingIdWithoutHint_UsesUuidPlaceholder()
        {
            var localizer = await TestCatalog.Load(TestCatalog.Compile("Play"));
            var diagnostics = new List<LocDiagnostic>();
            localizer.Diagnostic += diagnostics.Add;
            var uuid = Guid.NewGuid();
            var text = localizer.Format(new LocText(new MessageId(uuid)));
            Assert.That(text, Is.EqualTo("[" + uuid.ToString("D") + "]"));
            Assert.That(diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "E-KEY-MISSING" }));
            Assert.That(diagnostics[0].Key, Is.EqualTo(uuid.ToString("D")));
        }

        [Test]
        public async Task Format_PlainIdLookupWithHint_AllocatesNothing()
        {
            var localizer = await TestCatalog.Load(TestCatalog.Compile("Play"));
            var text = new LocText(new MessageId(Guid.Parse(TestCatalog.Id)), "test.main");
            Assert.That(localizer.Format(text), Is.EqualTo("Play"));
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 1000; i++)
            {
                localizer.Format(text);
            }
            Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        [TestCase(4)]
        public async Task Format_FixedArityArguments_MatchArrayArguments(int arity)
        {
            var names = new[] { "a", "b", "c", "d" }.Take(arity).ToArray();
            var body = TestCatalog.Compile(string.Concat(names.Select(name => "{$" + name + "}-")),
                names.Select(name => new Argument(name, "int")).ToArray());
            var localizer = await TestCatalog.Load(body);
            var values = names.Select((name, index) => new LocArg(name, index + 1L)).ToArray();
            var fixedArity = arity switch
            {
                1 => new LocArgs(values[0]),
                2 => new LocArgs(values[0], values[1]),
                3 => new LocArgs(values[0], values[1], values[2]),
                _ => new LocArgs(values[0], values[1], values[2], values[3])
            };
            var expected = localizer.Format("test.main", new LocArgs(values));
            Assert.That(expected, Is.EqualTo(string.Concat(Enumerable.Range(1, arity).Select(value => value + "-"))));
            Assert.That(localizer.Format("test.main", fixedArity), Is.EqualTo(expected));
        }

        [Test]
        public void LocArgs_FixedArity_AllocatesOneArray()
        {
            var argument = new LocArg("n", 1L);
            var fixedArity = Allocated(() => new LocArgs(argument));
            var array = Allocated(() => new LocArgs(new[] { argument }));
            Assert.That(fixedArity, Is.LessThan(array));
        }

        private static long Allocated(Func<LocArgs> create)
        {
            create();
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 100; i++)
            {
                create();
            }
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        [Test]
        public async Task FormatSink_Failure_ReturnsFalseLikeTryFormat()
        {
            var localizer = await TestCatalog.Load(TestCatalog.Compile("{$n}", s_count));
            var sink = new CountingSink();
            Assert.That(localizer.Format(new LocText("unknown"), ref sink), Is.False);
            Assert.That(localizer.Format(new LocText("test.main"), ref sink), Is.False);
            var unloaded = new Localizer(new TestCatalog());
            Assert.That(unloaded.Format(new LocText("test.main"), ref sink), Is.False);
            var plain = await TestCatalog.Load(TestCatalog.Compile("Play"));
            Assert.That(plain.Format(new LocText("test.main"), ref sink), Is.True);
        }

        [TestCase("en", long.MinValue, "", "-9,223,372,036,854,775,808")]
        [TestCase("ja", long.MaxValue, "", "9,223,372,036,854,775,807")]
        [TestCase("de", -54321, "", "-54.321")]
        [TestCase("en", 0, "signDisplay=always", "+0")]
        [TestCase("en", 0, "signDisplay=exceptZero", "0")]
        [TestCase("en", 42, "signDisplay=exceptZero minimumIntegerDigits=5", "+00,042")]
        [TestCase("en", -53, "signDisplay=never", "53")]
        [TestCase("ja", -53, "signDisplay=negative", "-53")]
        [TestCase("en", 1000, "useGrouping=min2", "1000")]
        [TestCase("en", 10000, "useGrouping=min2", "10,000")]
        [TestCase("en", 1000, "useGrouping=always", "1,000")]
        [TestCase("en", 1000, "useGrouping=never", "1000")]
        public async Task Format_Integer_UsesPinnedSymbolsAndOptions(string locale, long value, string options, string expected)
        {
            var body = TestCatalog.Compile("{$n :integer " + options + "}", s_count);
            var localizer = await TestCatalog.Load(body, locale);
            var args = new LocArgs(new LocArg("n", value));
            Assert.That(localizer.Format("test.main", args), Is.EqualTo(expected));
            Assert.That(localizer.Format(new LocText(new MessageId(Guid.Parse(TestCatalog.Id)), "test.main", args)), Is.EqualTo(expected));
        }

        [TestCase("plural", "en", 1, "exact")]
        [TestCase("plural", "en", -1, "one")]
        [TestCase("plural", "en", 8, "other")]
        [TestCase("plural", "ja", -1, "other")]
        [TestCase("exact", "en", -1, "default")]
        [TestCase("exact", "en", 0, "zero")]
        [TestCase("exact", "en", long.MinValue, "min")]
        [TestCase("ordinal", "en", 21, "one")]
        [TestCase("ordinal", "en", -22, "two")]
        [TestCase("ordinal", "en", 23, "few")]
        [TestCase("ordinal", "en", 11, "other")]
        [TestCase("ordinal", "en", 112, "other")]
        [TestCase("ordinal", "en", -13, "other")]
        [TestCase("ordinal", "en", long.MinValue, "min")]
        [TestCase("ordinal", "de", 21, "other")]
        public async Task Format_Fallback_SelectsUsingTextLocale(string mode, string textLocale, long value, string expected)
        {
            var body = TestCatalog.Compile(".input {$n :integer select=" + mode + "} .match $n " +
                "* {{default}} 1.0 {{fraction}} 1e0 {{exponent}} -0 {{negative zero}} one {{one}} two {{two}} few {{few}} other {{other}} " +
                "1 {{exact}} 0 {{zero}} -9223372036854775808 {{min}}", s_count);
            var localizer = await TestCatalog.Load(body, "ja", textLocale);
            Assert.That(localizer.Format("test.main", new LocArgs(new LocArg("n", value))), Is.EqualTo(expected));
        }

        [Test]
        public async Task Format_MinimumIntegerWithoutExactKey_UsesOrdinalRule()
        {
            var body = TestCatalog.Compile(".input {$n :integer select=ordinal} .match $n other {{other}} * {{fallback}}", s_count);
            var localizer = await TestCatalog.Load(body);
            var args = new LocArgs(new LocArg("n", long.MinValue));
            Assert.That(localizer.Format("test.main", args), Is.EqualTo("other"));
        }

        [TestCase("female", 1, "left exact")]
        [TestCase("female", -1, "left category")]
        [TestCase("female", 2, "left wildcard")]
        [TestCase("other", 2, "right exact")]
        [TestCase("other", 3, "fallback")]
        public async Task Format_MultipleSelectors_ComparesPreferencesLeftToRight(string name, long count, string expected)
        {
            var body = TestCatalog.Compile("""
                .input {$name :string}
                .input {$n :integer}
                .match $name $n
                * 2 {{right exact}}
                * * {{fallback}}
                female * {{left wildcard}}
                female one {{left category}}
                female 1 {{left exact}}
                """, s_name, s_count);
            var localizer = await TestCatalog.Load(body);
            var args = new LocArgs(new LocArg("n", count), new LocArg("name", name));
            Assert.That(localizer.Format("test.main", args), Is.EqualTo(expected));
        }

        [Test]
        public async Task Format_FallbackLiteral_PreservesTheActualLocaleAndResolvedOptions()
        {
            var body = TestCatalog.Compile("""
                .local $n = {1234 :integer select=exact signDisplay=always}
                .local $m = {$n}
                .match $m
                1234 {{{$m} / {$m :integer useGrouping=never}}}
                * {{wrong}}
                """);
            var localizer = await TestCatalog.Load(body, "en", "de");
            Assert.That(localizer.Format("test.main"), Is.EqualTo("+1.234 / +1234"));
        }

        [Test]
        public async Task Format_LocalString_ExplicitAnnotationPreservesLiteral()
        {
            var body = TestCatalog.Compile(".local $x = {foo} {{{$x :string} bar}}");
            var localizer = await TestCatalog.Load(body);
            Assert.That(localizer.Format("test.main"), Is.EqualTo("foo bar"));
        }

        [Test]
        public async Task Format_StringSelector_ComparesNfcAndKeepsInputSpelling()
        {
            var body = TestCatalog.Compile(".input {$name :string} .match $name é {{OK {$name}}} * {{no}}", s_name);
            var localizer = await TestCatalog.Load(body);
            var args = new LocArgs(new LocArg("name", "e\u0301"));
            Assert.That(localizer.Format("test.main", args), Is.EqualTo("OK e\u0301"));
        }

        [Test]
        public async Task Format_InvalidInputs_ReturnsPlaceholdersAndReportsOnce()
        {
            var localizer = await TestCatalog.Load(TestCatalog.Compile("{$n}", s_count));
            var codes = new List<string>();
            localizer.Diagnostic += diagnostic => codes.Add(diagnostic.Code);
            Assert.That(localizer.Format("unknown"), Is.EqualTo("[unknown]"));
            Assert.That(localizer.Format("unknown"), Is.EqualTo("[unknown]"));
            Assert.That(localizer.Format("test.main"), Is.EqualTo("[test.main]"));
            Assert.That(localizer.TryFormat(new LocText("test.main"), out _), Is.False);
            Assert.That(localizer.Format("test.main", new LocArgs(new LocArg("n", "12"))), Is.EqualTo("[test.main]"));
            Assert.That(codes, Is.EqualTo(new[] { "E-KEY-MISSING", "E-ARG-MISSING", "E-ARG-TYPE" }));
        }

        [Test]
        public async Task Format_OptionalUsage_StillRequiresEveryCallArgument()
        {
            var body = TestCatalog.Compile("OK", new Argument("quality", "enum", "optional", new[] { "rare" }));
            var localizer = await TestCatalog.Load(body);
            Assert.That(localizer.Format("test.main"), Is.EqualTo("[test.main]"));
            Assert.That(localizer.Format("test.main", new LocArgs(new LocArg("quality", "bogus"))), Is.EqualTo("[test.main]"));
            Assert.That(localizer.Format("test.main", new LocArgs(new LocArg("quality", "rare"))), Is.EqualTo("OK"));
        }

        [Test]
        public async Task Format_MalformedDynamicText_NeverReachesControl()
        {
            var localizer = await TestCatalog.Load(TestCatalog.Compile("a{$name}b", s_name));
            var diagnostics = new List<string>();
            localizer.Diagnostic += failure => diagnostics.Add(failure.Code);
            foreach (var invalid in new[] { "a\0b", "\ud800", "\udfff", "\ud800z" })
            {
                var args = new LocArgs(new LocArg("name", invalid));
                Assert.That(localizer.Format("test.main", args), Is.EqualTo("[test.main]"));
            }
            Assert.That(diagnostics, Is.EqualTo(new[] { "E-ARG-TYPE" }));
            var valid = new LocArgs(new LocArg("name", "🎮"));
            Assert.That(localizer.Format("test.main", valid), Is.EqualTo("a🎮b"));
        }

        [Test]
        public async Task TryFormat_RepeatedMissingArgumentMessage_ReturnsFalseForEveryFailure()
        {
            var source = new TestCatalog();
            var body = TestCatalog.Compile("Play {$child}", new Argument("child", "message"));
            source.Set("en", TestCatalog.Encode(body, other: TestCatalog.Compile("again")));
            var localizer = new Localizer(source);
            await localizer.LoadAsync("en");
            var codes = new List<string>();
            localizer.Diagnostic += diagnostic => codes.Add(diagnostic.Code);
            var bad = new LocText("test.main", new LocArgs(new LocArg("child", new LocText("test.missing"))));
            var good = new LocText("test.main", new LocArgs(new LocArg("child", new LocText("test.other"))));
            Assert.That(localizer.TryFormat(bad, out var first), Is.False);
            Assert.That(first, Is.EqualTo("Play [test.missing]"));
            Assert.That(localizer.TryFormat(good, out var middle), Is.True);
            Assert.That(middle, Is.EqualTo("Play again"));
            Assert.That(localizer.TryFormat(bad, out var last), Is.False);
            Assert.That(last, Is.EqualTo(first));
            Assert.That(codes, Is.EqualTo(new[] { "E-KEY-MISSING" }));
        }

        [Test]
        public async Task Format_RepeatedMissingReferences_CountsPlaceholdersAndClosesTags()
        {
            var pattern = "{#game:em}" + string.Concat(Enumerable.Repeat("{$child}", 1022)) + "{/game:em}";
            var body = TestCatalog.Compile(pattern, new Argument("child", "message"));
            var localizer = await TestCatalog.Load(body);
            var diagnostics = new List<string>();
            localizer.Diagnostic += error => diagnostics.Add(error.Code);
            var missing = new LocText(new string('x', 2048));
            var text = new LocText("test.main", new LocArgs(new LocArg("child", missing)));
            var sink = new CountingSink();
            localizer.Format(text, ref sink);
            Assert.That(sink.Characters, Is.InRange(2050, 1024 * 1024));
            Assert.That(sink.Depth, Is.Zero);
            Assert.That(diagnostics, Is.EqualTo(new[] { "E-KEY-MISSING", "E-LIMIT" }));
        }

        [Test]
        public async Task Format_OversizedLookup_DoesNotEchoTheEntireKey()
        {
            var source = new TestCatalog();
            var localizer = new Localizer(source);
            var key = new string('x', 1024 * 1024);
            Assert.That(localizer.Format(key).Length, Is.LessThan(128));
            source.Set("en", TestCatalog.Encode(TestCatalog.Compile("Play")));
            await localizer.LoadAsync("en");
            Assert.That(localizer.Format(key).Length, Is.LessThan(128));
        }

        [Test]
        public async Task Format_Parts_SeparatesUntrustedInputFromTrustedTags()
        {
            var body = TestCatalog.Compile("<b>{#game:em}{$name}{/game:em}{#game:br/}{#game:icon name=confirm/}", s_name);
            var localizer = await TestCatalog.Load(body);
            var values = new[] { new LocArg("name", "[url=x]</noparse>") };
            var text = new LocText("test.main", new LocArgs(values));
            values[0] = new LocArg("name", "replaced");
            var sink = new TraceSink();
            localizer.Format(text, ref sink);
            Assert.That(sink.Parts, Is.EqualTo(new[]
            {
                "text:<b>", "open:game:em", "arg:[url=x]</noparse>", "close:game:em", "single:game:br", "single:game:icon=confirm"
            }));
            Assert.That(localizer.Format(text), Is.EqualTo("<b>[url=x]</noparse>\n[confirm]"));
        }
    }
}
