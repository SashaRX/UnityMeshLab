// UiNumber.cs — how a number is written in the interface: one way on every computer, "2,480" and "0.85", whatever the
// system's language. The settings' fields, the guide and the reports write them so, and the same number written "2 480"
// beside them reads as another one.
using System.Globalization;

namespace SashaRX.UnityMeshLab
{
    internal static class UiNumber
    {
        /// <summary>A count: 2,480.</summary>
        internal static string Count(long count) => count.ToString("N0", CultureInfo.InvariantCulture);

        /// <summary>A measure in a .NET number format: Of(.849f, "0.##") is 0.85.</summary>
        internal static string Of(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);
    }
}
