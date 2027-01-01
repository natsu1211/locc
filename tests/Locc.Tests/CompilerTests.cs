using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public class CompilerTests
    {
        private static readonly Argument s_count = new("count", "int");
        private static readonly Argument s_player = new("player", "string");
        private static readonly Dictionary<string, TagRule> s_tags = new()
        {
            ["game:icon"] = new("standalone", "required", ["confirm"]),
            ["game:br"] = new("standalone", "free"),
            ["game:color"] = new("span", "semantic", ["rare", "warn"]),
            ["game:em"] = new("span", "free")
        };

        private static JsonObject Compile(string source, params Argument[] args)
            => MessageCompiler.Compile(source, args, s_tags).Body;

        [TestCase("Play", "Play")]
        [TestCase("", "")]
        [TestCase("　開始  ", "　開始  ")]
        [TestCase("  {{  .Play }}\n", "  .Play ")]
        [TestCase(@"a\{b\}\|\\", @"a{b}|\")]
        [TestCase("e\u0301 🎮", "e\u0301 🎮")]
        public void Compile_PlainText_PreservesOutput(string source, string expected)
        {
            Assert.That(Compile(source)["text"]!.GetValue<string>(), Is.EqualTo(expected));
        }

        [Test]
        public void Compile_Buy_UsesSameSlotInSelectorAndOutput()
        {
            var body = Compile("""
                .input {$count :integer}
                .match $count
                0   {{{#game:icon name=confirm/} None}}
                one {{{#game:icon name=confirm/} Buy one}}
                *   {{{#game:icon name=confirm/} Buy {$count} items}}
                """, s_count);
            Assert.That(body["selectors"]![0]!["arg"]!.GetValue<int>(), Is.Zero);
            var fallback = body["variants"]![2]!;
            Assert.That(fallback["keys"]![0], Is.Null);
            Assert.That(fallback["parts"]![0]!["options"]!["name"]!.GetValue<string>(), Is.EqualTo("confirm"));
            Assert.That(fallback["parts"]![2]!["fn"]!.GetValue<string>(), Is.EqualTo("integer"));
        }

        [Test]
        public void Compile_Purchase_DistinguishesMarkupFromArguments()
        {
            var parts = Compile("Got {#game:color value=rare}{$player}{/game:color}!", s_player)["parts"]!;
            Assert.That(parts[1]!["kind"]!.GetValue<string>(), Is.EqualTo("open"));
            Assert.That(parts[2]!["arg"]!.GetValue<int>(), Is.Zero);
            Assert.That(parts[3]!["kind"]!.GetValue<string>(), Is.EqualTo("close"));
        }

        [Test]
        public void Compile_LocalChain_RetainsLiteralAndInheritsOptionsWithOverride()
        {
            var value = Compile("""
                .local $a = {|1234| :integer signDisplay=always useGrouping=never}
                .local $b = {$a}
                .local $c = {$b :integer signDisplay=never}
                {{{ $c }}}
                """)["parts"]![0]!;
            Assert.That(value["literal"]!.GetValue<string>(), Is.EqualTo("1234"));
            Assert.That(value["useGrouping"]!.GetValue<string>(), Is.EqualTo("never"));
            Assert.That(value["signDisplay"]!.GetValue<string>(), Is.EqualTo("never"));
            Assert.That(value["arg"], Is.Null);
        }

        [Test]
        public void Compile_Selectors_NormalizesKeysAndPreservesAuthorOrder()
        {
            var body = Compile("""
                .input {$player :string}
                .input {$count :integer}
                .match $player $count
                * * {{other}}
                * 1.0 {{fractional key}}
                |é| * {{accent}}
                |*| one {{star}}
                """, s_player, s_count);
            var variants = body["variants"]!;
            Assert.That(variants[0]!["keys"]![0], Is.Null);
            Assert.That(variants[1]!["keys"]![1]!.GetValue<string>(), Is.EqualTo("1.0"));
            Assert.That(variants[2]!["keys"]![0]!.GetValue<string>(), Is.EqualTo("é"));
            Assert.That(variants[3]!["keys"]![0]!.GetValue<string>(), Is.EqualTo("*"));
        }

        [TestCase("{missing", "E-SYNTAX")]
        [TestCase("a\\q", "E-SYNTAX")]
        [TestCase("{$player:string}", "E-SYNTAX")]
        [TestCase("{$nope}", "E-ARG-UNKNOWN")]
        [TestCase("{$player :integer}", "E-ARG-TYPE")]
        [TestCase("{9223372036854775808 :integer}", "E-ARG-TYPE")]
        [TestCase("{01 :integer}", "E-ARG-TYPE")]
        [TestCase("{$count :number}", "E-UNSUPPORTED-FEATURE")]
        [TestCase("{$count :date}", "E-UNSUPPORTED-FEATURE")]
        [TestCase("{$count :currency}", "E-UNSUPPORTED-FEATURE")]
        [TestCase("{$count :custom}", "E-UNSUPPORTED-FEATURE")]
        [TestCase("{$player @foo}", "E-UNSUPPORTED-FEATURE")]
        [TestCase("{$count :integer select=$player}", "E-UNSUPPORTED-FEATURE")]
        [TestCase("{$count :integer useGrouping=true}", "E-UNSUPPORTED-FEATURE")]
        [TestCase("{$count :integer useGrouping=auto useGrouping=never}", "E-SYNTAX")]
        [TestCase("{$count :integer minimumIntegerDigits=00}", "E-UNSUPPORTED-FEATURE")]
        [TestCase(".input {$count :integer minimumIntegerDigits=1} .match $count * {{x}}", "E-UNSUPPORTED-FEATURE")]
        [TestCase(".input {$count :integer} .input {$count} {{x}}", "E-VAR")]
        [TestCase(".local $v = {$count} .input {$count :integer} {{x}}", "E-VAR")]
        [TestCase(".local $v = {$v} {{x}}", "E-VAR")]
        [TestCase(".input {$count} .match $count * {{x}}", "E-MATCH")]
        [TestCase(".match $player * {{}}", "E-MATCH")]
        [TestCase(".input {$count :integer} .match $count 1 {{x}}", "E-MATCH")]
        [TestCase(".input {$count :integer} .match $count * * {{x}}", "E-MATCH")]
        [TestCase(".input {$player :string} .match $player é {{a}} |e\u0301| {{b}} * {{c}}", "E-MATCH")]
        [TestCase("{#game:em}a{/game:color}", "E-MARKUP")]
        [TestCase("{#game:color value=red}a{/game:color}", "E-MARKUP")]
        [TestCase("{#game:icon name=bogus/}", "E-MARKUP")]
        [TestCase("{#game:br}", "E-MARKUP")]
        [TestCase("{#game:em}x", "E-MARKUP")]
        [TestCase("{#evil/}", "E-MARKUP")]
        public void Compile_InvalidOrUnsupported_ReportsCodeAndOffset(string source, string expected)
        {
            var failure = Assert.Throws<CompileError>(() => Compile(source, new Argument("count", "int", "optional"),
                new Argument("player", "string", "optional")));
            Assert.That(failure!.Code, Is.EqualTo(expected));
            Assert.That(failure.Offset, Is.InRange(0, source.Length));
        }

        [Test]
        public void Compile_LocalWithUnusedExternalName_ResolvesToTheLocal()
        {
            var body = Compile(".local $player = {guest} {{{$player}}}", new Argument("player", "string", "optional"));
            Assert.That(body["parts"]![0]!["literal"]!.GetValue<string>(), Is.EqualTo("guest"));
        }

        [TestCase(".input {$a :unknown} .match $a x {{missing wildcard}}", "E-MATCH")]
        [TestCase(".local $x = {$a} .local $a = {hello} {{}}", "E-VAR")]
        [TestCase("{:unknown id=a id=b}", "E-SYNTAX")]
        [TestCase(".local $x = {1 :integer select=exact} .local $y = {$x :integer} .match $y * {{}}", "E-UNSUPPORTED-FEATURE")]
        public void Compile_InvalidDataModel_PrecedesContractAndFunctionResolution(string source, string expected)
        {
            var exception = Assert.Throws<CompileError>(() => Compile(source));
            Assert.That(exception!.Code, Is.EqualTo(expected));
        }

        [TestCase("01")]
        [TestCase("+1")]
        [TestCase("typo")]
        [TestCase("|*|")]
        [TestCase("||")]
        [TestCase("| 1 |")]
        [TestCase("2.")]
        [TestCase(".5")]
        [TestCase("1e+")]
        [TestCase("１")]
        public void Compile_InvalidNumericVariant_RejectsOnlyInIntegerDimension(string key)
        {
            var source = ".input {$count :integer} .match $count " + key + " {{x}} * {{y}}";
            var error = Assert.Throws<CompileError>(() => Compile(source, s_count));
            Assert.That(error!.Code, Is.EqualTo("E-MATCH"));
            var text = ".input {$player :string} .match $player " + key + " {{x}} * {{y}}";
            Assert.DoesNotThrow(() => Compile(text, s_player));
        }

        [TestCase("1.0")]
        [TestCase("-0")]
        [TestCase("1e0")]
        [TestCase("one")]
        public void Compile_ExactSelectorWithOnlyUnreachableKeys_CannotRepresentRequiredInput(string key)
        {
            var source = ".input {$count :integer select=exact} .match $count " + key + " {{x}} * {{y}}";
            var error = Assert.Throws<CompileError>(() => Compile(source, s_count));
            Assert.That(error!.Code, Is.EqualTo("E-ARG-USAGE"));
        }

        [Test]
        public void Compile_RequiredSelectorWithOnlyWildcard_DoesNotCarryAnyInformation()
        {
            var result = Assert.Throws<CompileError>(() => Compile(".input {$count :integer} .match $count * {{items}}", s_count));
            Assert.That(result!.Code, Is.EqualTo("E-ARG-USAGE"));
        }

        [Test]
        public void Compile_RequiredSelectorWithDifferentBranches_AsksForReview()
        {
            var message = MessageCompiler.Compile(".input {$count :integer} .match $count one {{one}} * {{many}}",
                new[] { s_count }, s_tags);
            Assert.That(message.UncertainArguments, Is.EqualTo(new[] { "count" }));
        }

        [Test]
        public void Compile_ExcessiveStructures_ReportsLimitsBeforeLowering()
        {
            var deep = string.Concat(Enumerable.Repeat("{#game:em}", 17)) + string.Concat(Enumerable.Repeat("{/game:em}", 17));
            var variants = ".local $n = {1 :integer} .match $n " +
                string.Concat(Enumerable.Range(0, 256).Select(n => n + " {{item}} ")) + "* {{other}}";
            foreach (var source in new[] { deep, variants, new string('a', 65537), string.Concat(Enumerable.Repeat("{a}", 1025)) })
            {
                var exception = Assert.Throws<CompileError>(() => Compile(source));
                Assert.That(exception!.Code, Is.EqualTo("E-LIMIT"));
            }
        }

        [TestCase("{$count :time}")]
        [TestCase("{$count :integer maximumSignificantDigits=3}")]
        [TestCase("{$count :integer unlisted=always}")]
        [TestCase("{$count :integer minimumIntegerDigits=22}")]
        [TestCase("{$count :integer signDisplay=negativeOnly}")]
        [TestCase(".input {$count :integer minimumIntegerDigits=3} .local $n = {$count} .match $n * {{}}")]
        public void Compile_OutsideTheStaticFunctionSubset_RejectsExplicitly(string source)
        {
            var exception = Assert.Throws<CompileError>(() => Compile(source, s_count));
            Assert.That(exception!.Code, Is.EqualTo("E-UNSUPPORTED-FEATURE"));
        }

        [Test]
        public void Compile_RequiredValueOnlyInAnImpossibleBranch_ReportsLostInformation()
        {
            var role = new Argument("role", "enum", "selector", new[] { "wizard", "knight" });
            const string Pattern = ".input {$role :string} .match $role ghost {{{$player}}} * {{nothing}}";
            var error = Assert.Throws<CompileError>(() => Compile(Pattern, role, s_player));
            Assert.That(error!.Code, Is.EqualTo("E-ARG-USAGE"));
        }

        [Test]
        public void Compile_EnumMemberComparedUsingNfc_CountsAsAnExplicitSelector()
        {
            var label = new Argument("label", "enum", "required", new[] { "e\u0301", "x" });
            const string Pattern = ".input {$label :string} .match $label é {{accent}} * {{other}}";
            Assert.DoesNotThrow(() => Compile(Pattern, label));
        }

        [Test]
        public void Compile_UnusedDeclaration_ReportsMissingRequiredArgument()
        {
            var failure = Assert.Throws<CompileError>(() => Compile(".input {$count :integer} {{no quantity}}", s_count));
            Assert.That(failure!.Code, Is.EqualTo("E-ARG-USAGE"));
        }
    }
}
