// RayBackendSetting.cs — the per-user switch between the ray plugin (meshlab-rays) and the C# triangle tree, in
// Project Settings ▸ Mesh Lab ▸ Debug. On by default; off, every tree built after it is a TriangleBvh (and
// Visibility / Light Probes take their Burst path where com.unity.burst is in the project). A tree already built keeps
// its path until it is built again.

using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal static class RayBackendSetting
    {
        // Named when the plugin was Embree: a choice made then still holds.
        const string PrefKey = "MeshLab.Rays.UseEmbree";

        /// <summary>Whether the user lets the ray queries run in the plugin (EditorPrefs, per user; on by default).</summary>
        internal static bool UsePlugin
        {
            get => EditorPrefs.GetBool(PrefKey, true);
            set
            {
                EditorPrefs.SetBool(PrefKey, value);
                TriangleRays.UseNative = value;
            }
        }

        [InitializeOnLoadMethod]
        static void Apply() => TriangleRays.UseNative = UsePlugin;

        /// <summary>The setting on the page's Debug part: the switch, and what answers the rays on this computer now.</summary>
        internal static void Draw()
        {
            bool use = UiFields.Check("Fast Ray Queries",
                "Finds what is hidden, what is near and what casts a shadow (Visibility, Light Probes, ambient occlusion, the 3D view's shadows) with a library made for it, "
                + "many times faster. Turn it off only to compare the results. What is already loaded keeps its way until it is loaded again. "
                + "Yours alone, on this computer.", UsePlugin);
            if (use != UsePlugin) UsePlugin = use;
            UiStatus.Note(Status(use));
        }

        static string Status(bool use)
        {
            if (!use) return "Off: the slower way is used.";
            return TriangleRays.NativeAvailable
                ? "The library is loaded on this computer."
                : "The library does not load on this computer (its file is missing or of another version): the slower way is used.";
        }
    }
}
