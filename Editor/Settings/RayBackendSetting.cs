// RayBackendSetting.cs — the per-user switch between the Embree ray plugin (meshlab-rays) and the C# triangle tree, in
// Project Settings ▸ Mesh Lab ▸ Debug. On by default; off, every tree built after it is a TriangleBvh (and
// Visibility / Light Probes take their Burst path where com.unity.burst is in the project). A tree already built keeps
// its path until it is built again.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;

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

        /// <summary>
        /// Whether one of these plugins is the library, for any system. The build for the Asset Store
        /// (Tools~/store_package.py) is made without it, and there the switch would switch nothing.
        /// </summary>
        internal static bool Among(IEnumerable<string> pluginPaths) =>
            pluginPaths.Any(path => Path.GetFileNameWithoutExtension(path) is "meshlab-rays" or "libmeshlab-rays");

        // The project's plugins, not the package's folder: Mesh Lab may lie in Assets/ too.
        static readonly Lazy<bool> Shipped = new Lazy<bool>(() =>
            Among(PluginImporter.GetAllImporters().Select(plugin => plugin.assetPath)));

        internal static bool Shown => Shipped.Value;

        /// <summary>The setting on the page's Debug part: the switch, and what answers the rays on this computer now.
        /// Nothing in a package without the library.</summary>
        internal static void Draw()
        {
            if (!Shown) return;
            bool use = UiFields.Check("Fast Ray Queries",
                "Finds what is hidden, what is near and what casts a shadow (Visibility, Light Probes, ambient occlusion, the 3D view's shadows) with a library made for it, "
                + "7 to 16 times faster (Intel Embree). Turn it off only to compare the results. What is already loaded keeps its way until it is loaded again. "
                + "Yours alone, on this computer.", UseEmbree);
            if (use != UseEmbree) UseEmbree = use;
            UiStatus.Note(Status(use));
        }

        static string Status(bool use)
        {
            if (!use) return "Off: Mesh Lab's own, slower way is used.";
            return TriangleRays.NativeAvailable
                ? "The library is loaded on this computer."
                : "The library does not load on this computer (macOS, or its file is missing or of another version): the slower way is used.";
        }
    }
}
