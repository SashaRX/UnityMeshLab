// AddLodGroupOptions.cs — how Add LOD Group (by name) treats a mesh without LOD levels of its own: left out of a group of
// several levels, or put in every level. One per-user switch (EditorPrefs), shared by UV2 Transfer's Setup and LOD Gen.

using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal static class AddLodGroupOptions
    {
        const string PrefKey = "MeshLab.AddLodGroup.NoLodsInEveryLevel";
        static bool read, everyLevel;

        /// <summary>Whether a mesh without LODs goes into every level of a new group (off: it stays out of it).</summary>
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

        const string Tooltip = "A mesh without LOD levels of its own (no _LOD{N} suffix, no sibling of its name with one, in no " +
            "LODGroup below) when the new group has several levels. On: it goes into every level, drawn until the group culls. " +
            "Off: it stays out of the group, as it is, drawn at every distance.";

        /// <summary>The switch, drawn beside an Add LOD Group button.</summary>
        internal static void DrawCheck()
        {
            bool value = UiFields.Check("Meshes without LODs in every level", Tooltip, NoLodsInEveryLevel);
            if (value != NoLodsInEveryLevel) NoLodsInEveryLevel = value;
        }

        /// <summary>The log's words for the meshes without LODs a new group met: "" for none.</summary>
        internal static string Words(int withoutLods, bool inEveryLevel) => withoutLods == 0 ? ""
            : $", {withoutLods} mesh(es) without LODs " + (inEveryLevel ? "put in every level" : "left out");
    }
}
