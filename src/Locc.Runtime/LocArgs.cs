using System;

namespace Locc
{
    /// <summary>An immutable set of call arguments. The default value is an empty set.</summary>
    public readonly struct LocArgs
    {
        private readonly LocArg[]? _values;

        /// <summary>Holds one argument without a defensive copy.</summary>
        public LocArgs(LocArg first)
        {
            _values = new[] { first };
        }

        /// <summary>Holds two arguments without a defensive copy.</summary>
        public LocArgs(LocArg first, LocArg second)
        {
            _values = new[] { first, second };
        }

        /// <summary>Holds three arguments without a defensive copy.</summary>
        public LocArgs(LocArg first, LocArg second, LocArg third)
        {
            _values = new[] { first, second, third };
        }

        /// <summary>Holds four arguments without a defensive copy.</summary>
        public LocArgs(LocArg first, LocArg second, LocArg third, LocArg fourth)
        {
            _values = new[] { first, second, third, fourth };
        }

        /// <summary>Copies the supplied arguments so later mutations of the array cannot affect the call.</summary>
        public LocArgs(params LocArg[] values)
        {
            if (values == null)
            {
                throw new ArgumentNullException(nameof(values));
            }
            _values = (LocArg[])values.Clone();
        }

        internal ReadOnlySpan<LocArg> Values => _values;
    }
}
