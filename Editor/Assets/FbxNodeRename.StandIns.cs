// FbxNodeRename.StandIns.cs — what a LODGroup shows in the place of a renderer that leaves the model: another LOD of the
// same part, or the renderer that takes the place of the one that left in the same write. The rebind puts it into the
// groups of scenes and prefabs (FileIdRebind.Lods.cs).

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static partial class FbxNodeRename
    {
        static long? IdOf(UnityEngine.Object obj)
            => AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out _, out long id) ? id : (long?)null;

        // The renderers that leave, each with those that may show its part in its place, the first best: what its node is
        // merged into, else the LODs of the same part that stay. A LODGroup over several models (a car: its body, doors and
        // wheels) keeps a level while another of them has it, and the part with no LOD there would be gone at that distance.
        // A part that leaves whole has none.
        static IEnumerable<(Renderer away, IEnumerable<Renderer> lods)> StandIns(Plan plan, HashSet<Transform> gone)
        {
            var root = plan.model.transform;
            var stays = new Dictionary<(Transform owner, string name), List<Renderer>>(LodHierarchy.SamePart);
            var leaves = new List<Renderer>();
            foreach (var renderer in plan.model.GetComponentsInChildren<Renderer>(true))
            {
                // Named as the part it is of, and never drawn for it.
                if (MeshNaming.IsCollision(renderer.name)) continue;
                if (gone.Contains(renderer.transform)) { leaves.Add(renderer); continue; }
                var part = LodHierarchy.PartOf(renderer.transform, root);
                if (!stays.TryGetValue(part, out var lods)) stays[part] = lods = new List<Renderer>();
                lods.Add(renderer);
            }
            var into = plan.mergeInto != null ? plan.mergeInto.GetComponent<Renderer>() : null;
            foreach (var away in leaves)
            {
                if (into != null) yield return (away, new[] { into });
                else if (stays.TryGetValue(LodHierarchy.PartOf(away.transform, root), out var lods))
                    yield return (away, NearestLods(NamesTo(away.transform, root), lods.Select(r => NamesTo(r.transform, root)).ToList()).Select(k => lods[k]));
            }
        }

        // The names below the root down to the node, the root's own for the root.
        static string[] NamesTo(Transform node, Transform root)
        {
            var names = new List<string> { node.name };
            for (var t = node.parent; node != root && t != null && t != root; t = t.parent) names.Add(t.name);
            names.Reverse();
            return names.ToArray();
        }

        /// <summary>
        /// Of the renderers <paramref name="kept"/>, all named as LODs of one part, those that are LODs of the one
        /// <paramref name="away"/>, the nearest first and the finer of two as near; each by the names of the nodes down to it.
        /// Those under the same parent come alone where there are any: four wheels are each called Wheel_LOD1. The number is
        /// its own name's or, with none there, that of the nearest node above (Car_LOD1/Body); two without any are no LODs of
        /// one another.
        /// </summary>
        internal static IEnumerable<int> NearestLods(IReadOnlyList<string> away, IReadOnlyList<IReadOnlyList<string>> kept)
        {
            int lod = LodAlong(away);
            var lods = Enumerable.Range(0, kept.Count).Where(k => lod >= 0 || LodAlong(kept[k]) >= 0).ToLookup(k => StepsBetween(away, kept[k]));
            if (lods.Count == 0) return Array.Empty<int>();
            // A name without a number is the model's own mesh: LOD0.
            int Level(int k) => Math.Max(LodAlong(kept[k]), 0);
            return lods[lods.Min(group => group.Key)].OrderBy(k => Math.Abs(Level(k) - Math.Max(lod, 0))).ThenBy(Level).ToArray();
        }

        // A node named by its number alone (LOD1) is read as one with an ending.
        static string AsEnding(string name) => "_" + name;

        static int LodAlong(IReadOnlyList<string> names)
        {
            for (int i = names.Count - 1; i >= 0; i--)
                if (MeshNaming.LodIndex(AsEnding(names[i])) is int lod && lod >= 0) return lod;
            return -1;
        }

        // How many nodes lie between the parents of the two, those of a part's levels (Car_LOD0, Car_LOD1) being one.
        static int StepsBetween(IReadOnlyList<string> a, IReadOnlyList<string> b)
        {
            int above = Math.Min(a.Count, b.Count) - 1, same = 0;
            while (same < above && string.Equals(MeshNaming.GroupKey(AsEnding(a[same])), MeshNaming.GroupKey(AsEnding(b[same])), StringComparison.OrdinalIgnoreCase)) same++;
            return a.Count + b.Count - 2 - 2 * same;
        }

        // The removed renderers at whose path another stands once the write is done (a LOD deleted and a new one named as it):
        // Unity numbers an object by its path, so a group's slot that names the old one names the new one after the import.
        static void FollowedBy(Plan plan, HashSet<Transform> removed, Dictionary<HierarchyNode, string> before, HierarchyPaths<HierarchyNode> after)
        {
            if (plan.dropped.Count == 0) return;
            foreach (var pair in before.Where(p => removed.Contains(p.Key.source)))
            {
                var follows = after.Find(pair.Value)?.source;
                if (follows != null && pair.Key.source.TryGetComponent<Renderer>(out var away) && follows.TryGetComponent<Renderer>(out var by)
                    && by.GetType() == away.GetType() && IdOf(away) is long id && IdOf(by) is long next) plan.followedBy[id] = next;
            }
        }
    }
}
#endif
