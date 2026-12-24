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

        // Fills the plan with what LODGroups show in the place of the renderers that leave: the LODs of the same part that
        // stay, the first best, and the one that stands at its path once the write is done (a LOD deleted, a new one named as
        // it). A LODGroup over several models (a car: its body, doors and wheels) keeps a level while another of them has it,
        // and the part with no LOD there would be gone at that distance.
        static void StandIns(Plan plan, HashSet<Transform> removed, Dictionary<HierarchyNode, string> before, HierarchyPaths<HierarchyNode> after)
        {
            if (plan.dropped.Count == 0) return;
            var root = plan.model.transform;
            var namesAfter = after.Entries.Where(e => e.node.source != null)
                .ToDictionary(e => e.node.source, e => e.node.Ancestors().TakeWhile(n => n.parent != null || n == e.node).Select(n => n.name).Reverse().ToArray());
            var renderers = plan.model.GetComponentsInChildren<Renderer>(true);
            var lods = new PartLods(renderers.Select(r => (NamesTo(r.transform, root), namesAfter.TryGetValue(r.transform, out var names) ? names : null)));
            var pathBefore = before.ToDictionary(p => p.Key.source, p => p.Value);
            for (int k = 0; k < renderers.Length; k++)
            {
                var away = renderers[k];
                if (!removed.Contains(away.transform) || !(IdOf(away) is long id)) continue;
                plan.standIns[id] = lods.StandInsFor(k).Select(i => IdOf(renderers[i])).OfType<long>().ToArray();
                // Unity numbers an object by its path: a slot that names the one that left names the one there after the import.
                var follows = after.Find(pathBefore[away.transform])?.source;
                if (follows != null && follows.TryGetComponent<Renderer>(out var by) && by.GetType() == away.GetType() && IdOf(by) is long next)
                    plan.followedBy[id] = next;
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
        /// The renderers of a model by the part each is a LOD of, read from the names of the nodes down to it before a write
        /// and after it: which of those that stay may stand in for one that leaves.
        /// </summary>
        internal sealed class PartLods
        {
            static readonly StringComparer SameName = StringComparer.OrdinalIgnoreCase;

            // What the names down to a renderer say: the part it is of, its number and where it stands.
            sealed class Place
            {
                /// <summary>Its name and the path of its part, without the LOD endings: the nodes of a part's levels (Car_LOD0, Car_LOD1) are one.</summary>
                internal readonly string part, path;
                /// <summary>Its own name's number or, with none there, that of the nearest node above (Car_LOD1/Body); -1 without any.</summary>
                internal readonly int number = -1;
                readonly string[] names;

                internal Place(string[] nodes)
                {
                    // A node named by its number alone (LOD1) is read as one with an ending.
                    var read = Array.ConvertAll(nodes, name => "_" + name);
                    for (int i = read.Length - 1; i >= 0 && number < 0; i--) number = MeshNaming.LodIndex(read[i]);
                    names = Array.ConvertAll(read, MeshNaming.GroupKey);
                    part = names[names.Length - 1];
                    path = string.Join("/", names);
                }

                /// <summary>The number of the level it is, a name without one being the model's own mesh: LOD0.</summary>
                internal int Level => Math.Max(number, 0);

                /// <summary>How many nodes lie between the two, down from the one they are both under.</summary>
                internal int StepsTo(Place other)
                {
                    int least = Math.Min(names.Length, other.names.Length) - 1, same = 0;
                    while (same < least && SameName.Equals(names[same], other.names[same])) same++;
                    return names.Length + other.names.Length - 2 - 2 * same;
                }
            }

            // Of each renderer; null where it is not there, or is a collision mesh: named as the part it is of, and never drawn for it.
            readonly List<(Place before, Place after)> places;
            // The renderers by their part, before or after the write; the levels a part had at its path before.
            readonly ILookup<string, int> ofPart;
            readonly ILookup<string, int> levels;

            /// <param name="renderers">The names down to each renderer, before the write and after it (null: it leaves).</param>
            internal PartLods(IEnumerable<(string[] before, string[] after)> renderers)
            {
                places = renderers.Select(r => (PlaceOf(r.before), PlaceOf(r.after))).ToList();
                ofPart = places.SelectMany((p, k) => new[] { (part: p.before?.part, k), (part: p.after?.part, k) }).Where(p => p.part != null).Distinct()
                    .ToLookup(p => p.part, p => p.k, SameName);
                levels = places.Where(p => p.before != null).ToLookup(p => p.before.path, p => p.before.Level, SameName);
            }

            static Place PlaceOf(string[] names) => names == null || MeshNaming.IsCollision(names[names.Length - 1]) ? null : new Place(names);

            /// <summary>
            /// The renderers that stay which may stand in for renderer <paramref name="away"/>, the nearest first and the finer
            /// of two as near: the LODs of its part that stood at its place or stand there after the write, or those in the
            /// nearest place that has some. A LOD of the part goes by the number it had, however the write numbers it: that is
            /// how the levels stand. None for a part that leaves whole, also where another of its name stays: four wheels are
            /// each called Wheel_LOD1.
            /// </summary>
            internal IReadOnlyList<int> StandInsFor(int away)
            {
                var place = places[away].before;
                if (place == null) return Array.Empty<int>();
                var stay = ofPart[place.part].Where(k => places[k].after != null).ToList();
                var lods = stay.Where(k => Stood(k, place) || At(places[k].after, place)).ToList();
                if (lods.Count == 0)
                {
                    var elsewhere = stay.Where(k => (place.number >= 0 || Now(k, place).number >= 0) && !IsAnother(places[k].before, place))
                        .ToLookup(k => place.StepsTo(Now(k, place)));
                    if (elsewhere.Count == 0) return Array.Empty<int>();
                    lods = elsewhere[elsewhere.Min(group => group.Key)].ToList();
                }
                // Two objects that change names: the part's own LODs before those of the one that takes its name.
                return lods.OrderBy(k => !Stood(k, place) && HadLevels(places[k].before)).ThenBy(k => Math.Abs(Level(k, place) - place.Level))
                    .ThenBy(k => Math.Abs(places[k].after.Level - place.Level)).ThenBy(k => places[k].after.Level).ToArray();
            }

            static bool At(Place at, Place place) => at != null && SameName.Equals(at.path, place.path);

            bool Stood(int k, Place place) => At(places[k].before, place);

            static bool IsOf(Place at, Place place) => at != null && SameName.Equals(at.part, place.part);

            // Where it stands as a LOD of that part: after the write, or before it when the write gives it another part's name.
            Place Now(int k, Place place) => IsOf(places[k].after, place) ? places[k].after : places[k].before;

            // Its number among the part's levels: the one it had, or the one the write gives a mesh that joins them.
            int Level(int k, Place place) => (IsOf(places[k].before, place) && (Stood(k, place) || !At(places[k].after, place)) ? places[k].before : places[k].after).Level;

            // Whether it was a LOD of an object with levels of its own.
            bool HadLevels(Place before) => before != null && levels[before.path].Distinct().Skip(1).Any();

            // Two of a name whose places each had a level of the same number are two objects.
            bool IsAnother(Place kept, Place place) => IsOf(kept, place) && !At(kept, place) && levels[kept.path].Intersect(levels[place.path]).Any();
        }
    }
}
#endif
