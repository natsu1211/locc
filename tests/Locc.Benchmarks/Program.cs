using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Locc.Tooling;

namespace Locc.Benchmarks
{
    internal static class Program
    {
        private sealed class CatalogFiles : ICatalogSource
        {
            private readonly string _directory;

            internal CatalogFiles(string directory)
            {
                _directory = directory;
            }

            public Task<ReadOnlyMemory<byte>> LoadAsync(string locale, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = Path.Combine(_directory, "catalogs", locale, "common.json");
                return Task.FromResult<ReadOnlyMemory<byte>>(File.ReadAllBytes(path));
            }
        }

        public static int Main(string[] args)
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            if (args.Length != 5 || !int.TryParse(args[3], out var count) || !int.TryParse(args[4], out var iterations)
                || count < 20 || iterations < 1)
            {
                Console.Error.WriteLine("Run through tools/scale.py.");
                return 2;
            }
            var result = args[0] switch
            {
                "build" => Compile(args[1], args[2], false),
                "compile" => Compile(args[1], args[2], true),
                "verify" => Verify(args[2], count),
                "runtime" => Measure(args[2], count, iterations),
                _ => throw new ArgumentException("Unexpected benchmark mode.")
            };
            Console.WriteLine(JsonSerializer.Serialize(result));
            return 0;
        }

        private static object Compile(string source, string output, bool measure)
        {
            var clock = measure ? Stopwatch.StartNew() : null;
            var result = ProjectCompiler.Compile(source, "release");
            var compile = clock?.Elapsed.TotalMilliseconds;
            if (!result.Success)
            {
                var first = result.Diagnostics.First(diagnostic => diagnostic.Severity == "error");
                throw new InvalidOperationException($"{first.Code} {first.Key} {first.Message}");
            }
            CatalogWriter.Publish(result, output);
            return measure
                ? new { compileMs = compile, compileAndPublishMs = clock!.Elapsed.TotalMilliseconds }
                : new { success = true };
        }

        private static object Verify(string output, int count)
        {
            var localizer = new Localizer(new CatalogFiles(output));
            var verified = 0;
            foreach (var locale in new[] { "en", "ja" })
            {
                localizer.LoadAsync(locale).GetAwaiter().GetResult();
                for (var i = 0; i < count; i++)
                {
                    var key = Key(i);
                    var args = Arguments(i);
                    var id = new MessageId(ProjectStore.ExtractedId($"scale:{i}"));
                    var expected = Expected(i, locale == "en");
                    if (localizer.Format(key, args) != expected || localizer.Format(new LocText(id, key, args)) != expected)
                    {
                        throw new InvalidOperationException($"Invalid lookup or selection for {locale}/{key}.");
                    }
                    verified++;
                }
            }
            return new { verified };
        }

        private static string Key(int i) => $"region{i / 1000:000}.entry_{i:00000}";

        private static LocArgs Arguments(int i)
        {
            return (i % 20) switch
            {
                12 or 13 or 18 => new LocArgs(new LocArg("n", 1234L)),
                14 or 15 => new LocArgs(new LocArg("name", "Alex")),
                19 => new LocArgs(new LocArg("side", "red"), new LocArg("n", 1L)),
                _ => default
            };
        }

        private static string Expected(int i, bool en)
        {
            return (i % 20) switch
            {
                < 12 => en ? $"Expedition {i}" : $"遠征 {i}",
                12 or 13 => en ? "1,234 left" : "残り1,234個",
                14 or 15 => en ? "Hello, Alex" : "Alexさん",
                16 or 17 => en ? "[confirm] Buy" : "[confirm] 購入",
                18 => en ? "1,234 items" : "1,234個",
                _ => en ? "Red one" : "赤一"
            };
        }

        private static object Measure(string output, int count, int iterations)
        {
            var localizer = new Localizer(new CatalogFiles(output));
            using var process = Process.GetCurrentProcess();
            var heapBefore = GC.GetTotalMemory(true);
            var rssBefore = process.WorkingSet64;
            var timer = Stopwatch.StartNew();
            localizer.LoadAsync("en").GetAwaiter().GetResult();
            timer.Stop();
            var heapAfter = GC.GetTotalMemory(true);
            process.Refresh();
            var rssAfter = process.WorkingSet64;

            var keys = new string[count / 20];
            var ids = new MessageId[keys.Length];
            var pluralKeys = new string[keys.Length];
            var pluralIds = new MessageId[keys.Length];
            var plural = Arguments(18);
            var multiple = Arguments(19);
            var multipleKeys = new string[keys.Length];
            for (var i = 0; i < keys.Length; i++)
            {
                keys[i] = Key(20 * i);
                ids[i] = new MessageId(ProjectStore.ExtractedId($"scale:{20 * i}"));
                pluralKeys[i] = Key(20 * i + 18);
                pluralIds[i] = new MessageId(ProjectStore.ExtractedId($"scale:{20 * i + 18}"));
                multipleKeys[i] = Key(20 * i + 19);
            }
            return new
            {
                framework = RuntimeInformation.FrameworkDescription,
                architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                firstLoadMs = timer.Elapsed.TotalMilliseconds,
                heapBefore,
                heapAfter,
                rssBefore,
                rssAfter,
                key = Loop(iterations, keys.Length, i => localizer.Format(keys[i])),
                id = Loop(iterations, ids.Length, i => localizer.Format(new LocText(ids[i], keys[i]))),
                plural = Loop(iterations, pluralKeys.Length, i => localizer.Format(pluralKeys[i], plural)),
                accessor = Loop(iterations, pluralIds.Length,
                    i => localizer.Format(new LocText(pluralIds[i], pluralKeys[i], new LocArgs(new LocArg("n", 1234L))))),
                multi = Loop(iterations, multipleKeys.Length, i => localizer.Format(multipleKeys[i], multiple))
            };
        }

        private static object Loop(int iterations, int length, Func<int, string> operation)
        {
            long checksum = 0;
            for (var i = 0; i < 10000; i++)
            {
                checksum += operation(i % length).Length;
            }
            var before = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            for (var i = 0; i < iterations; i++)
            {
                checksum += operation(i % length).Length;
            }
            var elapsed = Stopwatch.GetElapsedTime(start);
            var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            return new
            {
                nsPerCall = elapsed.TotalNanoseconds / iterations,
                bytesPerCall = (double)bytes / iterations,
                checksum
            };
        }
    }
}
