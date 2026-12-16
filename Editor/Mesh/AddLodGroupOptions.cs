// AddLodGroupOptions.cs — how Add LOD Group (by name) treats a mesh with fewer LOD levels than the group (none at all,
// or a chain that ends early: Slat_LOD0/1 beside Frame_LOD0/1/2): left out of the group, or its last level carried
// into every level it misses. One per-user switch (EditorPrefs), shared by UV2 Transfer's Setup and LOD Gen.

using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal static class AddLodGroupOptions
    {
        const string PrefKey = "MeshLab.AddLodGroup.NoLodsInEveryLevel";
        static bool read, everyLevel;

        /// <summary>Whether a mesh with fewer LODs than a new group fills every level it misses (off: it stays out of the group).</summary>
        internal static bool NoLodsInEveryLevel
        {
            get
            {
                if (!read) { everyLevel = EditorPrefs.GetBool(PrefKey, false); read = true; }
                return everyLevel;
            }
            set
            {
                read = true;
                everyLevel = value;
                EditorPrefs.SetBool(PrefKey, value);
            }
        }

        const string Tooltip = "A mesh with fewer LOD levels than the new group: none of its own (no _LOD{N} suffix, no sibling " +
            "of its name with one, in no LODGroup below), or a chain that ends early (Slat_LOD0, Slat_LOD1 beside Frame_LOD0…2). " +
            "On: its last level also goes into every level it misses, drawn until the group culls. Off: it stays out of the " +
            "group, its first level drawn at every distance and its other levels turned off.";

        /// <summary>The switch, drawn beside an Add LOD Group button.</summary>
        internal static void DrawCheck()
        {
            bool value = UiFields.Check("Meshes without LODs in every level", Tooltip, NoLodsInEveryLevel);
            if (value != NoLodsInEveryLevel) NoLodsInEveryLevel = value;
        }

        /// <summary>The log's words for the meshes with fewer LODs than a new group: "" for none.</summary>
        internal static string Words(int withoutLods, int shortChains, int chainsLeftOut, int turnedOff, bool inEveryLevel)
        {
            string words = "";
            if (withoutLods > 0)
                words += $", {withoutLods} mesh(es) without LODs " + (inEveryLevel ? "put in every level" : "left out");
            if (shortChains == 0) return words;
            string off = turnedOff > 0 ? $" ({turnedOff} lower LOD renderer(s) turned off)" : "";
            string fate = "carried into the levels they miss";
            if (!inEveryLevel) fate = chainsLeftOut > 0 ? "left out" + off : "kept at their own levels (no chain is whole)";
            return words + $", {shortChains} LOD chain(s) shorter than the group " + fate;
        }
    }
}
