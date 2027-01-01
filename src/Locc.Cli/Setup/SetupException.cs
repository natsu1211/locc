using System;

namespace Locc.Cli
{
    internal sealed class SetupException : Exception
    {
        internal SetupException(string message) : base(message)
        {
        }
    }
}
