using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public class LoadingTests
    {
        private sealed class DeferredSource : ICatalogSource
        {
            internal readonly Queue<TaskCompletionSource<ReadOnlyMemory<byte>>> Requests = new();

            public Task<ReadOnlyMemory<byte>> LoadAsync(string locale, CancellationToken cancellationToken)
            {
                var pending = new TaskCompletionSource<ReadOnlyMemory<byte>>(TaskCreationOptions.RunContinuationsAsynchronously);
                Requests.Enqueue(pending);
                return pending.Task;
            }
        }

        private static byte[] Plain(string locale, string text)
        {
            return TestCatalog.Encode(new JsonObject { ["text"] = text }, locale);
        }

        [Test]
        public async Task LoadAsync_SameLocale_RefreshesOnceEvenIfLanguageDoesNotChange()
        {
            var source = new TestCatalog();
            var localizer = new Localizer(source);
            var changes = new List<string>();
            localizer.Changed += () => changes.Add(localizer.Format("test.main"));
            Assert.That(localizer.IsReady, Is.False);
            source.Set("en", Plain("en", "old"));
            await localizer.LoadAsync("en");
            source.Set("en", Plain("en", "new"));
            await localizer.LoadAsync("en");
            Assert.That(localizer.IsReady, Is.True);
            Assert.That(changes, Is.EqualTo(new[] { "old", "new" }));
        }

        [Test]
        public async Task LoadAsync_FailingSubscriber_DoesNotInvalidateCommitOrSkipOtherBindings()
        {
            var source = new TestCatalog();
            var localizer = new Localizer(source);
            var notifications = new List<string>();
            source.Set("en", Plain("en", "Play"));
            localizer.Changed += () => throw new InvalidOperationException("observer");
            localizer.Changed += () => notifications.Add(localizer.Format("test.main"));
            localizer.Diagnostic += _ => throw new InvalidOperationException("logger");
            localizer.Diagnostic += failure => notifications.Add(failure.Code);
            await localizer.LoadAsync("en");
            Assert.That(localizer.Format("test.missing"), Is.EqualTo("[test.missing]"));
            Assert.That(notifications, Is.EqualTo(new[] { "E-LISTENER", "Play", "E-KEY-MISSING" }));
        }

        [Test]
        public async Task LoadAsync_OlderCompletion_CannotReplaceLastRequest()
        {
            var source = new DeferredSource();
            var localizer = new Localizer(source);
            var changes = 0;
            localizer.Changed += () => changes++;
            var older = localizer.LoadAsync("ja");
            var newer = localizer.LoadAsync("en");
            var oldRequest = source.Requests.Dequeue();
            source.Requests.Dequeue().SetResult(Plain("en", "Play"));
            await newer;
            oldRequest.SetResult(Plain("ja", "開始"));
            await older;
            Assert.That(localizer.Locale, Is.EqualTo("en"));
            Assert.That(changes, Is.EqualTo(1));
            Assert.That(localizer.Format("test.main"), Is.EqualTo("Play"));
        }

        [Test]
        public async Task LoadAsync_LastRequestCancelled_IgnoresLateBytesAndPreservesExistingSnapshot()
        {
            var source = new DeferredSource();
            var localizer = new Localizer(source);
            var initial = localizer.LoadAsync("en");
            source.Requests.Dequeue().SetResult(Plain("en", "Play"));
            await initial;
            var older = localizer.LoadAsync("ja");
            using var cancel = new CancellationTokenSource();
            var latest = localizer.LoadAsync("en", cancel.Token);
            cancel.Cancel();
            source.Requests.Dequeue().SetResult(Plain("ja", "開始"));
            source.Requests.Dequeue().SetResult(Plain("en", "late"));
            await older;
            Assert.CatchAsync<OperationCanceledException>(() => latest);
            Assert.That(localizer.Format("test.main"), Is.EqualTo("Play"));
        }

        [Test]
        public async Task LoadAsync_EmptyMapOrInvalidSlot_PreservesThePreviousSnapshot()
        {
            var source = new TestCatalog();
            var localizer = new Localizer(source);
            source.Set("en", Plain("en", "Play"));
            await localizer.LoadAsync("en");
            foreach (var shape in new[]
            {
                "{}",
                "{\"args\":[{\"name\":\"no spaces\",\"type\":\"string\"}],\"text\":\"x\"}",
                "{\"args\":[{\"name\":\"a\",\"type\":\"enum\",\"values\":[\"\"]}],\"text\":\"x\"}"
            })
            {
                var data = JsonNode.Parse(Plain("en", "ignored"))!.AsObject();
                var message = JsonNode.Parse(shape)!.AsObject();
                if (message.Count == 0)
                {
                    data["messages"] = message;
                }
                else
                {
                    message["key"] = "test.main";
                    data["messages"]![TestCatalog.Id] = message;
                }
                source.Set("en", Encoding.UTF8.GetBytes(data.ToJsonString()));
                Assert.ThrowsAsync<CatalogException>(() => localizer.LoadAsync("en"));
                Assert.That(localizer.Format("test.main"), Is.EqualTo("Play"));
            }
        }

        [Test]
        public async Task LoadAsync_InvalidCatalogOrSourceFailure_RetainsPreviousSnapshot()
        {
            var source = new TestCatalog();
            var localizer = new Localizer(source);
            source.Set("en", Plain("en", "Play"));
            await localizer.LoadAsync("en");
            var changes = 0;
            localizer.Changed += () => changes++;
            Assert.ThrowsAsync<KeyNotFoundException>(() => localizer.LoadAsync("ja"));
            source.Set("ja", Plain("en", "wrong locale"));
            Assert.ThrowsAsync<CatalogException>(() => localizer.LoadAsync("ja"));
            Assert.That(localizer.Format("test.main"), Is.EqualTo("Play"));
            Assert.That(changes, Is.Zero);
        }

        [Test]
        public async Task Format_ReentrantSwitch_NestedLookupsStayOnOriginalSnapshot()
        {
            var source = new TestCatalog();
            var argument = new Argument("label", "message");
            source.Set("en", TestCatalog.Encode(TestCatalog.Compile("Buy {$label :game:message}", argument), "en",
                other: TestCatalog.Compile("shoes")));
            source.Set("ja", TestCatalog.Encode(TestCatalog.Compile("購入 {$label}", argument), "ja",
                other: TestCatalog.Compile("靴")));
            var localizer = new Localizer(source);
            await localizer.LoadAsync("en");
            var sink = new TraceSink();
            sink.OnText = () =>
            {
                sink.OnText = null;
                localizer.LoadAsync("ja").GetAwaiter().GetResult();
            };
            var nested = new LocText("test.other");
            var text = new LocText("test.main", new LocArgs(new LocArg("label", nested)));
            localizer.Format(text, ref sink);
            Assert.That(sink.Parts, Is.EqualTo(new[] { "text:Buy ", "text:shoes" }));
            Assert.That(localizer.Format(text), Is.EqualTo("購入 靴"));
        }

        [Test]
        public void Format_NotReadyIdWithoutHint_UsesUuidPlaceholder()
        {
            var localizer = new Localizer(new TestCatalog());
            var diagnostics = new List<LocDiagnostic>();
            localizer.Diagnostic += diagnostics.Add;
            var uuid = Guid.Parse(TestCatalog.Id);
            Assert.That(localizer.Format(new LocText(new MessageId(uuid))), Is.EqualTo("[" + uuid.ToString("D") + "]"));
            Assert.That(diagnostics, Has.Count.EqualTo(1));
            Assert.That(diagnostics[0].Code, Is.EqualTo("E-NOT-READY"));
            Assert.That(diagnostics[0].Key, Is.EqualTo(uuid.ToString("D")));
        }

        [Test]
        public async Task Format_MissingIdWithEmptyHint_UsesUuidPlaceholder()
        {
            var localizer = new Localizer(new TestCatalog());
            var keys = new List<string>();
            localizer.Diagnostic += diagnostic => keys.Add(diagnostic.Key);
            var uuid = Guid.NewGuid().ToString("D");
            var text = new LocText(new MessageId(Guid.Parse(uuid)), "");
            Assert.That(localizer.Format(text), Is.EqualTo("[" + uuid + "]"));
            var loaded = await TestCatalog.Load(TestCatalog.Compile("Play"));
            loaded.Diagnostic += diagnostic => keys.Add(diagnostic.Key);
            Assert.That(loaded.Format(text), Is.EqualTo("[" + uuid + "]"));
            Assert.That(keys, Is.EqualTo(new[] { uuid, uuid }));
        }

        [Test]
        public async Task Format_NestedCycle_StopsWithDiagnostic()
        {
            var body = TestCatalog.Compile("{$next}", new Argument("next", "message"));
            var localizer = await TestCatalog.Load(body);
            var codes = new List<string>();
            localizer.Diagnostic += diagnostic => codes.Add(diagnostic.Code);
            var reference = new LocText(new MessageId(Guid.Parse(TestCatalog.Id)), "old.name");
            var args = new LocArgs(new LocArg("next", reference));
            Assert.That(localizer.Format("test.main", args), Is.EqualTo("[test.main]"));
            Assert.That(codes, Is.EqualTo(new[] { "E-REF-CYCLE" }));
        }

        [TestCase(@"{""parts"":[{""markup"":""game:br"",""kind"":""standalone"",""fn"":""""}]}")]
        [TestCase(@"{""args"":[{""name"":""count"",""type"":""int""}],""parts"":[{""arg"":0,""fn"":""string""}]}")]
        [TestCase(@"{""parts"":[{""arg"":0,""literal"":""a"",""fn"":""string""}]}")]
        [TestCase(@"{""parts"":[{""markup"":""game:color"",""kind"":""open"",""options"":{""value"":""unknown""}}]}")]
        [TestCase(@"{""args"":[{""name"":""bad input"",""type"":""int""}],""text"":""x""}")]
        [TestCase(@"{""args"":[{""name"":""1a"",""type"":""string""}],""text"":""x""}")]
        [TestCase(@"{""args"":[{""name"":""q"",""type"":""enum"",""values"":[""""]}],""text"":""x""}")]
        [TestCase(@"{""selectors"":[{""literal"":""1"",""fn"":""integer""}],""variants"":[{""keys"":[""bad""],""parts"":[]},{""keys"":[null],""parts"":[]}]}")]
        [TestCase("{}")]
        [TestCase(@"{""text"":""a"",""text"":""b""}")]
        [TestCase(@"{""text"":""a"",""parts"":[]}")]
        [TestCase(@"{""text"":""a"",""textLocale"":""xx""}")]
        [TestCase(@"{""text"":""\uD800""}")]
        [TestCase(@"{""text"":""a"",}")]
        [TestCase(@"{""text"":""x"",""unknown"":true}")]
        [TestCase(@"{""parts"":[{""arg"":1,""fn"":""integer""}]}")]
        [TestCase(@"{""parts"":[{""literal"":""01"",""fn"":""integer""}]}")]
        [TestCase(@"{""parts"":[{""literal"":""1"",""fn"":""number""}]}")]
        [TestCase(@"{""parts"":[{""literal"":""x"",""fn"":""string"",""useGrouping"":""always""}]}")]
        [TestCase(@"{""parts"":[{""markup"":""evil"",""kind"":""standalone""}]}")]
        [TestCase(@"{""parts"":[{""markup"":""game:em"",""kind"":""open""}]}")]
        [TestCase(@"{""parts"":[{""markup"":""game:icon"",""kind"":""standalone"",""options"":{""name"":""<b>""}}]}")]
        [TestCase(@"{""selectors"":[{""literal"":""x"",""fn"":""string""}],""variants"":[{""keys"":[""x""],""parts"":[]}]}")]
        [TestCase(@"{""selectors"":[{""literal"":""x"",""fn"":""string""}],""variants"":[{""keys"":[null],""parts"":[]},{""keys"":[null],""parts"":[]}]}")]
        public void LoadAsync_DamagedMessage_RejectsBeforePublication(string message)
        {
            var json = Encoding.UTF8.GetString(Plain("en", "Play"));
            var text = message.Insert(1, message == "{}" ? "\"key\":\"test.main\"" : "\"key\":\"test.main\",");
            var broken = json.Replace("{\"text\":\"Play\",\"key\":\"test.main\"}", text);
            Reject(Encoding.UTF8.GetBytes(broken));
        }

        [TestCase("\"formatVersion\":1", "\"formatVersion\":2")]
        [TestCase("\"formatVersion\":1", "\"formatVersion\":01")]
        [TestCase("\"cldr\":\"49\"", "\"cldr\":\"48\"")]
        [TestCase("game-v1", "unknown")]
        [TestCase(TestCatalog.Id, "bad-id")]
        [TestCase("test.main", "bad..name")]
        [TestCase("test.main", "no namespace")]
        public void LoadAsync_IncompatibleEnvelope_FailsClosed(string find, string replacement)
        {
            var json = Encoding.UTF8.GetString(Plain("en", "test")).Replace(find, replacement);
            Reject(Encoding.UTF8.GetBytes(json));
        }

        [Test]
        public void LoadAsync_DeepLargeOrMalformedJson_RejectsWithoutRecursiveDescentIntoUnknownData()
        {
            Reject(new byte[] { 0xff, 0x80 });
            Reject(new byte[64 * 1024 * 1024 + 1]);
            Reject(Encoding.UTF8.GetBytes(new string('[', 50000) + new string(']', 50000)));
            Reject(Plain("en", new string('a', 65537)));
            Reject(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Plain("en", "x")) + "[]"));
        }

        private static void Reject(byte[] data)
        {
            var source = new TestCatalog();
            source.Set("en", data);
            var localizer = new Localizer(source);
            Assert.ThrowsAsync<CatalogException>(() => localizer.LoadAsync("en"));
            Assert.That(localizer.IsReady, Is.False);
        }
    }
}
