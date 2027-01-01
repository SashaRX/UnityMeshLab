// UiNumber.cs — how a number is written in the interface: one way on every computer, "2,480" and "0.85", whatever the
// system's language. The settings' fields, the guide and the reports write them so, and the same number written "2 480"
// beside them reads as another one.
using System;
using System.Globalization;

namespace SashaRX.MeshLab
{
    internal static class UiNumber
    {
        /// <summary>A count: 2,480.</summary>
        internal static string Count(long count) => count.ToString("N0", CultureInfo.InvariantCulture);

        /// <summary>A measure in a .NET number format: Of(.849f, "0.##") is 0.85.</summary>
        internal static string Of(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

        /// <summary>
        /// Every number put into a string on this thread is written this way until the scope is left: for a long text made of
        /// many lines (a report, a run's notes). Taken by each worker for itself, and never held over a yield.
        /// </summary>
        internal static InvariantScope Invariant()
        {
            var before = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            return new InvariantScope(before);
        }

        /// <summary>Puts the thread's own way of writing numbers back (<see cref="Invariant"/>).</summary>
        internal readonly struct InvariantScope : IDisposable
        {
            readonly CultureInfo before;

            internal InvariantScope(CultureInfo before) { this.before = before; }

            public void Dispose() => CultureInfo.CurrentCulture = before;
        }
    }
}
