using System;
using System.Collections;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Locc.Uni.Tests
{
    public class PoolTests
    {
        private sealed class CachedSource : ICatalogSource
        {
            private readonly byte[] _bytes = Resources.Load<TextAsset>("Locc/en").bytes;

            public Task<ReadOnlyMemory<byte>> LoadAsync(string locale, CancellationToken cancellationToken)
            {
                return Task.FromResult<ReadOnlyMemory<byte>>(_bytes);
            }
        }

        [UnityTest]
        public IEnumerator Bind_RecycledWhileNotificationQueued_IgnoresPreviousSubscription()
        {
            var view = Object.Instantiate(Resources.Load<GameObject>("Play"));
            try
            {
                var binding = view.GetComponent<LocalizedText>();
                var text = view.GetComponent<Text>();
                var first = new Localizer(new CachedSource());
                binding.Bind(first);
                text.text = "Preview";
                Task.Run(() => first.LoadAsync("en")).GetAwaiter().GetResult();
                view.SetActive(false);
                var second = new Localizer(new UnityCatalogSource());
                second.LoadAsync("ja").GetAwaiter().GetResult();
                binding.Bind(second, new LocText("test.literal"));
                Assert.That(text.text, Is.EqualTo("Preview"));
                view.SetActive(true);
                Assert.That(text.text, Is.EqualTo("1,200枚"));

                // A queued refresh for the previous item must not touch the recycled row.
                text.text = "Recycled";
                yield return null;
                yield return null;
                Assert.That(text.text, Is.EqualTo("Recycled"));
                second.LoadAsync("ja").GetAwaiter().GetResult();
                Assert.That(text.text, Is.EqualTo("1,200枚"));
            }
            finally
            {
                Object.Destroy(view);
            }
        }
    }
}
