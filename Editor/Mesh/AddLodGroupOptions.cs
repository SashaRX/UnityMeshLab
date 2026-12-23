// AddLodGroupOptions.cs — how making a LODGroup by name treats a mesh with fewer LOD levels than the group (none at all,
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

        const string Label = "Repeat the last LOD of parts that have fewer";

        const string Tooltip = "A part with fewer LODs than the new LODGroup: a mesh with none of its own (no _LOD{N} in its name, no " +
            "sibling of its name with one, in no LODGroup below), or one whose LODs end early (Slat_LOD0, Slat_LOD1 beside Frame_LOD0…2). " +
            "On: its last LOD is also shown at every level it misses. Off: it stays out of the LODGroup, its first LOD drawn at every " +
            "distance and its other LODs switched off.";

        /// <summary>The switch, drawn beside the button that makes a LODGroup by name, with what it comes to as it stands.</summary>
        internal static void DrawCheck()
        {
            bool value = UiFields.Check(Label, Tooltip, NoLodsInEveryLevel);
            if (value != NoLodsInEveryLevel) NoLodsInEveryLevel = value;
            UiStatus.Note(value
                ? "A part with fewer LODs shows its last one at the levels it misses, and goes when the model goes."
                : "A part with fewer LODs stays out of the LODGroup: always drawn, never switched.");
        }

        /// <summary>What became of the parts with fewer LODs than a new group, for the log and the tab: "" for none.</summary>
        internal static string Words(int withoutLods, int shortChains, int chainsLeftOut, int turnedOff, bool inEveryLevel)
        {
            string words = "";
            if (withoutLods > 0)
                words += $", {Parts(withoutLods)} without LODs " + (inEveryLevel ? "put in every level" : "left out");
            if (shortChains == 0) return words;
            string off = turnedOff > 0 ? $" ({turnedOff} lower LOD object{(turnedOff == 1 ? "" : "s")} switched off)" : "";
            string fate = "shown with the last one at the levels missed";
            if (!inEveryLevel) fate = chainsLeftOut > 0 ? "left out" + off : "kept at their own levels (no part has them all)";
            return words + $", {Parts(shortChains)} with fewer LODs " + fate;
        }

        static string Parts(int count) => count == 1 ? "1 part" : $"{count:N0} parts";
    }
}
