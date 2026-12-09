using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// Whether a number or every component of a vector is finite (neither NaN nor infinite): the
    /// one check every pass makes before it trusts a position, a UV or a setting. A file takes it
    /// as <c>using static SashaRX.UnityMeshLab.FiniteValues;</c> and calls <c>Finite(x)</c>; never
    /// a local copy.
    /// </summary>
    internal static class FiniteValues
    {
        internal static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        internal static bool Finite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
        internal static bool Finite(Vector2 v) => Finite(v.x) && Finite(v.y);
        internal static bool Finite(Vector3 v) => Finite(v.x) && Finite(v.y) && Finite(v.z);
        internal static bool Finite(Vector4 v) => Finite(v.x) && Finite(v.y) && Finite(v.z) && Finite(v.w);
    }
}
