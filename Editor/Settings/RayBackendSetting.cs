// RayBackendSetting.cs — the per-user switch between the Embree ray plugin (meshlab-rays) and the C# triangle tree, in
// Project Settings ▸ Mesh Lab ▸ Ray Queries. On by default; off, every tree built after it is a TriangleBvh (and
// Visibility / Light Probes take their Burst path where com.unity.burst is in the project). A tree already built keeps
// its path until it is built again.

using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class RayBackendSetting
    {
        const string PrefKey = "MeshLab.Rays.UseEmbree";

        /// <summary>Whether the user lets the ray queries run in Embree (EditorPrefs, per user; on by default).</summary>
        internal static bool UseEmbree
        {
            get => EditorPrefs.GetBool(PrefKey, true);
            set
            {
                EditorPrefs.SetBool(PrefKey, value);
                TriangleRays.UseNative = value;
            }
        }

        [InitializeOnLoadMethod]
        static void Apply() => TriangleRays.UseNative = UseEmbree;

        /// <summary>The settings block: the switch and what answers the rays on this machine now.</summary>
        internal static void Draw()
        {
            EditorGUILayout.LabelField("Ray Queries (per-user)", EditorStyles.boldLabel);
            bool use = EditorGUILayout.Toggle(new GUIContent("Use Embree",
                "Rays and nearest-point queries (Visibility, Light Probes, Vertex AO, scene shadows) in the meshlab-rays " +
                "plugin (Intel Embree), 7–16× faster on rays. Off: the C# tree, or Burst where the tool has it. " +
                "Trees already built keep their path until they are built again."), UseEmbree);
            if (use != UseEmbree) UseEmbree = use;
            EditorGUILayout.LabelField(" ", Status(use), EditorStyles.miniLabel);
        }

        static string Status(bool use)
        {
            if (!use) return "Off: the C# tree answers (Burst where the tool has it).";
            return TriangleRays.NativeAvailable
                ? "Embree answers: the plugin is loaded."
                : "The plugin does not load on this machine (macOS, or missing / another version): the C# tree answers.";
        }
    }
}
