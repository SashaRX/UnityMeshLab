// AddLodGroupOptions.cs — how making a LODGroup by name treats a mesh with fewer LOD levels than the group (none at all,
// or a chain that ends early: Slat_LOD0/1 beside Frame_LOD0/1/2): left out of the group, or its last level carried
// into every level it misses. One per-user switch (EditorPrefs), shared by UV2 Transfer's Setup, LOD Gen, LOD Setup and
// Cleanup; and the Add LODGroup button of the last two, a LODGroup of the meshes their screen has counted.

using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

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

        // What a new LODGroup takes by the names, on both buttons that make one: they differ in the LODGroups further down.
        const string ByNameTooltip = "The meshes named _LOD{N} go to LOD N, one of the same name without the ending to LOD0. ";
        internal const string SwitchedOffTooltip = "Meshes that are switched off go in too and are switched on. ";
        const string LevelsTooltip = "A part with fewer LODs than the others follows the switch \"" + Label + "\". Without such names all the " +
            "meshes are one level. The model is hidden only when it is lower than 1 % of the screen. Collision meshes stay as they are. ";

        /// <summary>Add LODGroup of LOD Setup and Cleanup (<see cref="AddTo"/>).</summary>
        internal const string AddTooltip = ByNameTooltip + "Their LODs that are switched off go in too and are switched on. " + LevelsTooltip +
            "A LODGroup further down stays with its meshes; Create LODGroup in LOD Gen takes them into the new one. One Undo step.";

        /// <summary>Create LODGroup of LOD Gen (<see cref="LodHierarchy.CreateByName(GameObject, bool, out int, out int, out int)"/>).</summary>
        internal const string CreateTooltip = ByNameTooltip + SwitchedOffTooltip + LevelsTooltip +
            "A LODGroup further down is replaced by the new one: its meshes are parts with the LODs they have there. Add LODGroup in LOD Setup leaves it as it is. One Undo step.";

        /// <summary>What Create LODGroup does to the LODGroups below the selected object, said over the button: "" for none.</summary>
        internal static string ReplacedWords(int groupsBelow)
        {
            if (groupsBelow == 0) return "";
            return groupsBelow == 1
                ? " The LODGroup below it is replaced by the new one, which takes its meshes as parts. Add LODGroup in LOD Setup leaves it as it is."
                : $" The {UiNumber.Count(groupsBelow)} LODGroups below it are replaced by the new one, which takes their meshes as parts. Add LODGroup in LOD Setup leaves them as they are.";
        }

        /// <summary>
        /// Add LODGroup: a LODGroup on <paramref name="model"/> of the meshes a model without one is counted by
        /// (<see cref="UvToolContext.StandaloneRenderers"/>) and of their LODs that are switched off, each at the level its
        /// name says. Null, and nothing changed, when it has none; <paramref name="words"/> says what the group holds, leaves
        /// out and switched on.
        /// </summary>
        internal static LODGroup AddTo(GameObject model, out string words)
        {
            bool inEveryLevel = NoLodsInEveryLevel;
            var counted = UvToolContext.StandaloneRenderers(model);
            var switchedOff = SwitchedOffLods(model, counted);
            var lodGroup = LodHierarchy.CreateByName(model, counted.Concat(switchedOff), inEveryLevel, out int levels,
                out int withoutLods, out int shortChains, out int chainsLeftOut, out int turnedOff);
            words = "";
            if (lodGroup == null) return null;
            int on = switchedOff.Count(r => r.enabled && r.gameObject.activeInHierarchy);
            words = $"{levels} level{(levels == 1 ? "" : "s")}" + Words(withoutLods, shortChains, chainsLeftOut, turnedOff, inEveryLevel)
                + (on == 0 ? "" : $", {on} LOD object{(on == 1 ? "" : "s")} switched on");
            return lodGroup;
        }

        // The further LODs of the counted meshes that are switched off, as they are kept while no LODGroup hides them.
        static List<MeshRenderer> SwitchedOffLods(GameObject model, List<MeshRenderer> counted)
        {
            if (counted.Count == 0) return new List<MeshRenderer>();
            var root = model.transform;
            var drawn = counted.ToLookup(r => LodHierarchy.PartOf(r.transform, root), LodHierarchy.SamePart);
            return model.GetComponentsInChildren<MeshRenderer>(true).Where(r => MeshNaming.LodIndex(r.name) >= 0
                && !(r.enabled && r.gameObject.activeInHierarchy) && IsFurtherLod(r.transform, drawn[LodHierarchy.PartOf(r.transform, root)], root)
                && UvToolContext.IsStandaloneMesh(r, root)).ToList();
        }

        // A LOD its part is not drawn at: a copy of a drawn one stays off, or both would be drawn. A mesh without a number is
        // the LOD0 of those beside it alone, as LodHierarchy.CreateByName takes it, or of all when it is the root's own.
        static bool IsFurtherLod(Transform lod, IEnumerable<MeshRenderer> drawn, Transform root)
        {
            var levels = drawn.Where(r => MeshNaming.LodIndex(r.name) >= 0 || r.transform == root || r.transform.parent == lod.parent)
                .Select(r => Mathf.Max(0, MeshNaming.LodIndex(r.name))).ToList();
            return levels.Count > 0 && !levels.Contains(MeshNaming.LodIndex(lod.name));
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

        static string Parts(int count) => count == 1 ? "1 part" : $"{UiNumber.Count(count)} parts";
    }
}
