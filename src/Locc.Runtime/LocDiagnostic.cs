namespace Locc
{
    /// <summary>A formatting or notification failure. For E-LISTENER the key is the published locale.</summary>
    public readonly struct LocDiagnostic
    {
        internal LocDiagnostic(string code, string key, System.Exception? cause = null)
        {
            Code = code;
            Key = key;
            Cause = cause;
        }

        /// <summary>Stable error identifier for diagnostic routing.</summary>
        public string Code { get; }

        /// <summary>Affected key, ID hint, or the UUID when an ID reference has no hint. Listener failures identify the published locale.</summary>
        public string Key { get; }

        /// <summary>The exception thrown by a change listener, when applicable.</summary>
        public System.Exception? Cause { get; }
    }
}
