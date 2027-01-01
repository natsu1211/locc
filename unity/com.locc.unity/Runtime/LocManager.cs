using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Locc.Uni
{
    /// <summary>Default player service for serialized bindings to bundled catalogs.</summary>
    public static class LocManager
    {
        /// <summary>Shared localizer for this play session.</summary>
        public static Localizer Current { get; private set; } = new Localizer(new UnityCatalogSource());

        /// <summary>Switch or reload a locale. Start on the Unity thread.</summary>
        public static Task SetLocaleAsync(string locale, CancellationToken cancellationToken = default)
        {
            return Current.LoadAsync(locale, cancellationToken);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            Current = new Localizer(new UnityCatalogSource());
        }
    }
}
