using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Locc.Samples;

namespace Locc.Tests
{
    internal static class Program
    {
        private sealed class Files : ICatalogSource
        {
            private readonly string _root;

            internal Files(string root)
            {
                _root = root;
            }

            public async Task<ReadOnlyMemory<byte>> LoadAsync(string locale, CancellationToken cancellationToken)
            {
                return await File.ReadAllBytesAsync(Path.Combine(_root, "catalogs", locale, "common.json"), cancellationToken);
            }
        }

        public static async Task Main(string[] args)
        {
            CatalogProbe.VerifyReader();
            var localizer = new Localizer(new Files(args[0]));
            var changes = 0;
            localizer.Changed += () => changes++;
            foreach (var locale in new[] { "en", "ja", "ja", "en" })
            {
                await localizer.LoadAsync(locale);
                CatalogProbe.Verify(localizer, locale);
            }
            if (changes != 4)
            {
                throw new InvalidOperationException("Refresh was lost.");
            }
            Console.WriteLine("LOCC NATIVE PASS");
        }
    }
}
