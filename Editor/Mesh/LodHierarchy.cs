// LodHierarchy.cs — a LODGroup read from and written to its hierarchy: the LOD
// renderers a root's children name, the LOD array built from them, a group created
// from renderers, detected siblings or every renderer by its name, the compaction of
// a LOD array, a root mesh moved into a LOD0 child, and the root MeshCollider fed
// from a collision child. The Cleanup,
// LOD Setup and LOD Generation tabs and the tool context each carried their
// own; this is the one implementation.
// LodGroupUtility stays the component-level half (recreate, apply, transitions).
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class LodHierarchy
    {
        const string CreateByNameUndo = "Create LODGroup by name";

        // ── reading the hierarchy ──

        /// <summary>
        /// The renderers under <paramref name="root"/> whose node names carry a LOD index,
        /// per index: the root's direct children only, or every renderer below the root
        /// (meshes inside group containers) when <paramref name="recursive"/>. Collision
        /// objects and what a LODGroup further down shows are skipped; the root itself is
        /// never included.
        /// </summary>
        internal static SortedDictionary<int, List<Renderer>> CollectByName(Transform root, bool recursive)
        {
            var byIndex = new SortedDictionary<int, List<Renderer>>();
            if (root == null) return byIndex;
            var colSet = new HashSet<GameObject>(MeshHygieneUtility.FindCollisionObjects(root));
            var elsewhere = ShownFurtherDown(root);

            void Add(Renderer r)
            {
                if (r == null || r.transform == root || colSet.Contains(r.gameObject) || elsewhere.Contains(r)) return;
                if (!MeshNaming.TryParseLod(r.gameObject.name, out _, out int lodIdx)) return;
                if (!byIndex.TryGetValue(lodIdx, out var list)) byIndex[lodIdx] = list = new List<Renderer>();
                list.Add(r);
            }

            if (recursive)
                foreach (var r in root.GetComponentsInChildren<Renderer>(true)) Add(r);
            else
                for (int i = 0; i < root.childCount; i++) Add(root.GetChild(i).GetComponent<Renderer>());
            return byIndex;
        }

        static IEnumerable<Renderer> Shown(LODGroup lodGroup) =>
            lodGroup.GetLODs().SelectMany(lod => lod.renderers ?? Array.Empty<Renderer>()).Where(r => r != null);

        // What the LODGroups below the root show: a renderer is never in two groups, the later one would win over the other.
        static HashSet<Renderer> ShownFurtherDown(Transform root) =>
            new HashSet<Renderer>(root.GetComponentsInChildren<LODGroup>(true).Where(group => group.transform != root).SelectMany(Shown));

        /// <summary>
        /// The part of the model under <paramref name="root"/> an object is a LOD of: its name without the LOD ending, within
        /// the model or LODGroup it is placed in (two placed models may each have a Body). Compared by <see cref="SamePart"/>.
        /// </summary>
        internal static (Transform owner, string name) PartOf(Transform t, Transform root) =>
            (OwnerOf(t, root), MeshNaming.GroupKey(t.name) ?? "");

        internal static readonly IEqualityComparer<(Transform owner, string name)> SamePart = new OwnerNameComparer();

        /// <summary>The parts (<see cref="PartOf"/>) <paramref name="lodGroup"/> shows anything of, at any level.</summary>
        internal static HashSet<(Transform owner, string name)> PartsShown(LODGroup lodGroup)
        {
            var parts = new HashSet<(Transform owner, string name)>(SamePart);
            if (lodGroup != null) parts.UnionWith(Shown(lodGroup).Select(r => PartOf(r.transform, lodGroup.transform)));
            return parts;
        }

        /// <summary>
        /// The LOD array for a name map: one slot per index present, gaps closed up (in an empty level the model
        /// would not be drawn at all); the distances of <see cref="Transition"/>. Empty for an empty map.
        /// </summary>
        internal static LOD[] LodsFromNames(SortedDictionary<int, List<Renderer>> byIndex)
        {
            if (byIndex == null || byIndex.Count == 0) return Array.Empty<LOD>();
            return byIndex.Values.Select((renderers, i) => new LOD(Transition(i, byIndex.Count), renderers.ToArray())).ToArray();
        }

        /// <summary>The share of the screen's height under which a model with a new LODGroup is not drawn at all.</summary>
        internal const float HiddenBelow = 0.01f;

        /// <summary>
        /// The transition height of slot <paramref name="index"/> of <paramref name="count"/> new ones, the one rule for a
        /// LODGroup that is made or gets another number of levels: each half of the one before (0.5, 0.25, 0.125 …), and the
        /// last, where the model is hidden, at <see cref="HiddenBelow"/> as LOD Gen leaves it: a half there would hide a model
        /// of two levels at a quarter of the screen.
        /// </summary>
        internal static float Transition(int index, int count)
        {
            float halved = Mathf.Pow(0.5f, index + 1);
            return index < count - 1 ? halved : Mathf.Min(halved, HiddenBelow);
        }

        /// <summary>
        /// The levels of <paramref name="lodGroup"/> as the names below it give them (<see cref="CollectByName"/>), and with them
        /// every renderer the group shows that the names give no level: the root's own mesh, a LOD0 without its suffix, a mesh
        /// deeper down. Such a renderer keeps the level it is in, and so does the last LOD of a part shown at the levels the part
        /// has no LOD for. By the names alone those levels would lose what they show. A part the group shows nothing of is in the
        /// map only where it belongs to its levels (<see cref="JoinsLevels"/>). Empty when nothing is named.
        /// </summary>
        internal static SortedDictionary<int, List<Renderer>> LevelsByName(LODGroup lodGroup, bool recursive)
        {
            var byIndex = new SortedDictionary<int, List<Renderer>>();
            if (lodGroup == null) return byIndex;
            var root = lodGroup.transform;
            var shown = PartsShown(lodGroup);
            var own = new Dictionary<Renderer, int>();
            var chains = new List<SortedDictionary<int, List<Renderer>>>();
            var chainOf = new Dictionary<(Transform, string), SortedDictionary<int, List<Renderer>>>(SamePart);
            foreach (var kv in CollectByName(root, recursive))
                foreach (var r in kv.Value)
                {
                    own[r] = kv.Key;
                    var part = PartOf(r.transform, root);
                    Add(ChainOf(chains, chainOf, part), kv.Key, r);
                    if (shown.Contains(part)) Add(byIndex, kv.Key, r);
                }
            if (own.Count == 0) return byIndex;

            AddKept(lodGroup, own, chainOf, byIndex);
            var levels = new SortedSet<int>(byIndex.Keys);
            foreach (var chain in chainOf.Where(kv => !shown.Contains(kv.Key)).Select(kv => kv.Value).Where(chain => JoinsLevels(chain, levels, root)))
                foreach (var kv in chain) AddAll(byIndex, kv.Key, kv.Value);
            return byIndex;
        }

        // What the group shows elsewhere than its name says, or without a number: it keeps the level it is in.
        static void AddKept(LODGroup lodGroup, Dictionary<Renderer, int> own,
            Dictionary<(Transform, string), SortedDictionary<int, List<Renderer>>> chainOf, SortedDictionary<int, List<Renderer>> byIndex)
        {
            var root = lodGroup.transform;
            var lods = lodGroup.GetLODs();
            var numbers = SlotNumbers(lods, own, root);
            for (int i = 0; i < lods.Length; i++)
                foreach (var r in (lods[i].renderers ?? Array.Empty<Renderer>()).Where(r => r != null))
                {
                    int level = numbers[i];
                    // Named for a level: elsewhere only as the last LOD its part has, carried on to the levels after it.
                    if (own.TryGetValue(r, out int named)
                        && (level <= named || chainOf[PartOf(r.transform, root)].Keys.Any(n => n > named && n <= level))) continue;
                    if (!byIndex.TryGetValue(level, out var at) || !at.Contains(r)) Add(byIndex, level, r);
                }
        }

        /// <summary>
        /// Whether a part a group shows nothing of goes into its <paramref name="levels"/> by its names. Not when it is short of
        /// them (<see cref="LodChainLevels.IsShort"/>): Add LODGroup leaves it out to be drawn at every distance, and it would be
        /// gone at the levels it misses. Nor when all of it is switched off, a variant kept beside the model. A group that shows
        /// nothing yet takes everything.
        /// </summary>
        static bool JoinsLevels(SortedDictionary<int, List<Renderer>> chain, SortedSet<int> levels, Transform root) =>
            levels.Count == 0 || (!LodChainLevels.IsShort(chain, levels) && chain.Values.Any(at => at.Exists(r => IsOn(r, root))));

        // The number each slot of a group has by the names of what it shows: a group made with the gaps closed up holds
        // LOD2 in its second slot, and a mesh without a number beside it belongs to LOD2 as well. The slot's own place when
        // the names say nothing or contradict the order.
        static int[] SlotNumbers(LOD[] lods, Dictionary<Renderer, int> own, Transform root)
        {
            var plain = Enumerable.Range(0, lods.Length).ToArray();
            var numbers = new int[lods.Length];
            int last = -1;
            for (int i = 0; i < lods.Length; i++)
            {
                var named = (lods[i].renderers ?? Array.Empty<Renderer>()).Where(r => r != null && own.ContainsKey(r)).ToList();
                // Two LODs of one part in a slot: the group is not what its names say, so they do not number it.
                if (named.GroupBy(r => PartOf(r.transform, root), SamePart)
                    .Any(part => part.Select(r => own[r]).Distinct().Count() > 1)) return plain;
                numbers[i] = named.Count > 0 ? named.Max(r => own[r]) : Mathf.Max(i, last + 1);
                if (numbers[i] <= last || numbers[i] >= MeshHygieneUtility.MaxLodLevels) return plain;
                last = numbers[i];
            }
            return numbers;
        }

        // ── writing the group ──

        /// <summary>
        /// Rebuilds <paramref name="lodGroup"/>'s LOD array from the names under its root, what it shows
        /// without a number in its name kept (see <see cref="LevelsByName"/> and <see cref="LodsFromNames"/>),
        /// with Undo and recalculated bounds. A group that already has as many levels keeps their distances with
        /// <paramref name="keepDistances"/>: they are the user's, and only a new count needs new ones
        /// (<see cref="Transition"/>). What goes in switched off is switched on where its part would be gone else.
        /// Returns the number of LOD levels set; 0 when no LOD-named renderer was found and the group was left alone.
        /// </summary>
        internal static int RebuildFromNames(LODGroup lodGroup, bool recursive, string undoLabel = "Rebuild LODGroup",
            bool keepDistances = false)
        {
            if (lodGroup == null) return 0;
            var lods = LodsFromNames(LevelsByName(lodGroup, recursive));
            if (lods.Length == 0) return 0;
            var before = keepDistances ? lodGroup.GetLODs() : Array.Empty<LOD>();
            if (before.Length == lods.Length)
                for (int i = 0; i < lods.Length; i++)
                {
                    lods[i].screenRelativeTransitionHeight = before[i].screenRelativeTransitionHeight;
                    lods[i].fadeTransitionWidth = before[i].fadeTransitionWidth;
                }
            ShowAll(GoneUnlessShown(lodGroup, lods), lodGroup.transform, undoLabel);
            Undo.RecordObject(lodGroup, undoLabel);
            lodGroup.SetLODs(lods);
            lodGroup.RecalculateBounds();
            return lods.Length;
        }

        // Of the renderers new to a group with these levels, those switched off where nothing else is drawn of their part, which
        // is drawn at another level. A copy of a mesh that is drawn at its level stays off, or both would be drawn there.
        static List<Renderer> GoneUnlessShown(LODGroup lodGroup, LOD[] lods)
        {
            var root = lodGroup.transform;
            var inGroup = new HashSet<Renderer>(Shown(lodGroup));
            var drawn = lods.Select(lod => new HashSet<(Transform owner, string name)>(
                lod.renderers.Where(r => IsOn(r, root)).Select(r => PartOf(r.transform, root)), SamePart)).ToList();
            var anywhere = new HashSet<(Transform owner, string name)>(drawn.SelectMany(parts => parts), SamePart);
            return lods.SelectMany((lod, i) => lod.renderers.Where(r => !inGroup.Contains(r) && !IsOn(r, root)
                && anywhere.Contains(PartOf(r.transform, root)) && !drawn[i].Contains(PartOf(r.transform, root)))).ToList();
        }

        /// <summary>
        /// Gives <paramref name="root"/> a LODGroup (a LODGroup it already has is reused,
        /// since a GameObject holds at most one) with every renderer below it as LOD0 at
        /// <paramref name="transition"/>. With <paramref name="requireRenderers"/> nothing is
        /// added and null returned when there is no renderer; otherwise the group is added
        /// empty. <paramref name="rendererCount"/> tells how many went in.
        /// </summary>
        internal static LODGroup CreateFromRenderers(GameObject root, float transition, bool requireRenderers, out int rendererCount)
        {
            rendererCount = 0;
            if (root == null) return null;
            var renderers = root.GetComponentsInChildren<Renderer>();
            rendererCount = renderers.Length;
            if (requireRenderers && renderers.Length == 0) return null;

            var lodGroup = GroupOn(root);
            if (renderers.Length > 0)
            {
                lodGroup.SetLODs(new[] { new LOD(transition, renderers) });
                lodGroup.RecalculateBounds();
            }
            return lodGroup;
        }

        /// <summary>
        /// Gathers every renderer below <paramref name="root"/> (its own included, collision
        /// objects left out) into one LODGroup on it: a renderer whose node name carries a
        /// LOD index goes to that level; one without a suffix goes to the levels a LODGroup
        /// below had it in, or to LOD0 when it is the root's own or a sibling of the same
        /// name carries a LOD suffix (Body beside Body_LOD1). The renderers of one name without
        /// its suffix are a chain; any other renderer has no LOD levels of its own. A chain
        /// shorter than the group (Slat_LOD0/1 beside Frame_LOD0/1/2) and a mesh without LODs
        /// follow <paramref name="noLodsInEveryLevel"/> alike (<see cref="LodChainLevels.Fill"/>):
        /// on, its last level goes into every level it misses; off, it stays out of the group,
        /// its first level drawn at every distance and its other levels turned off
        /// (<paramref name="withoutLods"/> counts the meshes without LODs). With one level
        /// everything goes in that level, whatever its index. One slot per index found (gaps
        /// close up) at the distances of <see cref="Transition"/>: a single level never culls.
        /// LODGroups further down are removed, one on the root is reused, and the renderers
        /// that go in are enabled with their objects activated. One Undo step. Null, and
        /// nothing changed, when there is no renderer.
        /// </summary>
        internal static LODGroup CreateByName(GameObject root, bool noLodsInEveryLevel, out int levels, out int removedGroups,
            out int withoutLods) => CreateByName(root, noLodsInEveryLevel, out levels, out removedGroups, out withoutLods, out _, out _, out _);

        /// <inheritdoc cref="CreateByName(GameObject, bool, out int, out int, out int)"/>
        internal static LODGroup CreateByName(GameObject root, bool noLodsInEveryLevel, out int levels, out int removedGroups,
            out int withoutLods, out int shortChains, out int turnedOff) =>
            CreateByName(root, noLodsInEveryLevel, out levels, out removedGroups, out withoutLods, out shortChains, out _, out turnedOff);

        /// <inheritdoc cref="CreateByName(GameObject, bool, out int, out int, out int)"/>
        /// <param name="shortChains">LOD chains shorter than the group (meshes without LODs not counted).</param>
        /// <param name="chainsLeftOut">Of those, the ones left out of the group (0 when they kept their levels).</param>
        /// <param name="turnedOff">Renderers of short chains left out that were turned off.</param>
        internal static LODGroup CreateByName(GameObject root, bool noLodsInEveryLevel, out int levels, out int removedGroups,
            out int withoutLods, out int shortChains, out int chainsLeftOut, out int turnedOff)
        {
            levels = removedGroups = withoutLods = shortChains = chainsLeftOut = turnedOff = 0;
            if (root == null) return null;
            var colSet = new HashSet<GameObject>(MeshHygieneUtility.FindCollisionObjects(root.transform));
            var renderers = new List<Renderer>();
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                if (!colSet.Contains(r.gameObject) && !MeshNaming.IsCollision(r.gameObject.name)) renderers.Add(r);
            return Gather(root, renderers, true, noLodsInEveryLevel, out levels, out removedGroups, out withoutLods, out shortChains,
                out chainsLeftOut, out turnedOff);
        }

        /// <summary>
        /// As <see cref="CreateByName(GameObject, bool, out int, out int, out int)"/>, of <paramref name="take"/> alone: the
        /// LODGroups further down stay, with whatever they show, and nothing else under <paramref name="root"/> is touched.
        /// For a tab that has told the user which meshes the group will hold.
        /// </summary>
        internal static LODGroup CreateByName(GameObject root, IEnumerable<Renderer> take, bool noLodsInEveryLevel, out int levels,
            out int withoutLods, out int shortChains, out int chainsLeftOut, out int turnedOff)
        {
            levels = withoutLods = shortChains = chainsLeftOut = turnedOff = 0;
            if (root == null || take == null) return null;
            var elsewhere = ShownFurtherDown(root.transform);
            var renderers = take.Where(r => r != null && !elsewhere.Contains(r)).ToList();
            return Gather(root, renderers, false, noLodsInEveryLevel, out levels, out _, out withoutLods, out shortChains,
                out chainsLeftOut, out turnedOff);
        }

        static LODGroup Gather(GameObject root, List<Renderer> renderers, bool replaceNested, bool noLodsInEveryLevel, out int levels,
            out int removedGroups, out int withoutLods, out int shortChains, out int chainsLeftOut, out int turnedOff)
        {
            levels = removedGroups = 0;
            var chains = ChainsOf(root, renderers, out var noLods);
            var plan = LodChainLevels.Fill(chains, noLods, noLodsInEveryLevel);
            var byIndex = plan.levels;
            withoutLods = plan.withoutLods;
            shortChains = plan.shortChains - plan.withoutLods;
            chainsLeftOut = plan.chainsLeftOut;
            turnedOff = plan.turnedOff.Count;
            if (byIndex.Count == 0) return null;

            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(CreateByNameUndo);
            if (replaceNested)
                foreach (var nested in root.GetComponentsInChildren<LODGroup>(true))
                    if (nested.gameObject != root) { Undo.DestroyObjectImmediate(nested); removedGroups++; }
            // A short chain left out is drawn as its first level alone, at every distance, never twice.
            ShowAll(byIndex.Values.SelectMany(list => list).Concat(plan.leftOut), root.transform, CreateByNameUndo);
            foreach (var r in plan.turnedOff) Hide(r);

            var lods = LodsFromNames(byIndex);
            var lodGroup = GroupOn(root);
            lodGroup.fadeMode = LODFadeMode.CrossFade;
            lodGroup.animateCrossFading = false;
            lodGroup.SetLODs(lods);
            lodGroup.RecalculateBounds();
            Undo.CollapseUndoOperations(undoGroup);
            levels = lods.Length;
            return lodGroup;
        }

        // The levels a LODGroup below gives a renderer (one it is replaced by keeps them), and that group.
        static Dictionary<Renderer, List<int>> NestedLevels(GameObject root, Dictionary<Renderer, LODGroup> nestedGroup)
        {
            var nestedLevels = new Dictionary<Renderer, List<int>>();
            foreach (var nested in root.GetComponentsInChildren<LODGroup>(true))
            {
                if (nested.gameObject == root) continue;
                var nestedLods = nested.GetLODs();
                for (int i = 0; i < nestedLods.Length; i++)
                {
                    foreach (var r in nestedLods[i].renderers.Where(r => r != null)) NoteLevel(nestedLevels, nestedGroup, r, nested, i);
                }
            }
            return nestedLevels;
        }

        static void NoteLevel(Dictionary<Renderer, List<int>> nestedLevels, Dictionary<Renderer, LODGroup> nestedGroup,
            Renderer r, LODGroup nested, int level)
        {
            if (!nestedLevels.TryGetValue(r, out var at))
            {
                at = new List<int>();
                nestedLevels[r] = at;
                nestedGroup[r] = nested;
            }
            if (!at.Contains(level)) at.Add(level);
        }

        // Each renderer's chain, by LOD index: its name without the LOD suffix (Slat_LOD0 and both Slat_LOD1 one
        // chain), or the LODGroup below that placed it; the rest have no LODs (noLods).
        static List<SortedDictionary<int, List<Renderer>>> ChainsOf(GameObject root, List<Renderer> renderers, out List<Renderer> noLods)
        {
            var nestedGroup = new Dictionary<Renderer, LODGroup>();
            var nestedLevels = NestedLevels(root, nestedGroup);
            // Names of LOD chains by parent: an unsuffixed Body beside Body_LOD1 is its LOD0.
            var named = new HashSet<(Transform, string)>(renderers.Where(r => IsLodNamed(r, root))
                .Select(r => (r.transform.parent, MeshNaming.GroupKey(r.gameObject.name))), SamePart);
            // A replaced group whose renderers are not all named _LOD{N} (Door_LOD0 beside DoorFar) is one chain:
            // its names cannot say which renderers stand for one another.
            var groupIsChain = new HashSet<LODGroup>(nestedGroup.Where(kv => !IsLodNamed(kv.Key, root)).Select(kv => kv.Value));

            var chains = new List<SortedDictionary<int, List<Renderer>>>();
            // By part (PartOf): two prefab instances' Body_LOD0 are two chains, while a model's level containers
            // (LOD0/Body_LOD0, LOD1/Body_LOD1) and its LODs placed as models of their own still make one.
            var chainByName = new Dictionary<(Transform, string), SortedDictionary<int, List<Renderer>>>(SamePart);
            var chainByGroup = new Dictionary<LODGroup, SortedDictionary<int, List<Renderer>>>();
            noLods = new List<Renderer>();
            foreach (var r in renderers)
            {
                nestedGroup.TryGetValue(r, out var g);
                var byName = PartOf(r.transform, root.transform);
                if (groupIsChain.Contains(g))
                    AddAt(ChainOf(chains, chainByGroup, g), nestedLevels[r], r); // the replaced group's own levels
                else if (IsLodNamed(r, root))
                {
                    MeshNaming.TryParseLod(r.gameObject.name, out _, out int lod);
                    Add(ChainOf(chains, chainByName, byName), lod, r);
                }
                else if (r.transform != root.transform && nestedLevels.TryGetValue(r, out var at))
                    AddAt(ChainOf(chains, chainByGroup, g), at, r);
                else if (r.transform == root.transform || named.Contains((r.transform.parent, byName.name)))
                    Add(ChainOf(chains, chainByName, byName), 0, r);
                else
                    noLods.Add(r);
            }
            return chains;
        }

        // The chain under a key, a new one (added to chains) when there is none.
        static SortedDictionary<int, List<Renderer>> ChainOf<TKey>(List<SortedDictionary<int, List<Renderer>>> chains,
            Dictionary<TKey, SortedDictionary<int, List<Renderer>>> by, TKey key)
        {
            if (by.TryGetValue(key, out var c)) return c;
            c = new SortedDictionary<int, List<Renderer>>();
            by[key] = c;
            chains.Add(c);
            return c;
        }

        static void AddAt(SortedDictionary<int, List<Renderer>> chain, List<int> levels, Renderer r)
        {
            foreach (int i in levels) Add(chain, i, r);
        }

        // The object a renderer's LOD chain belongs to: the nearest prefab instance root or LODGroup from its own
        // object up to, not including, the root (a model of its own under the root), else the root. A placed model
        // that is one LOD alone (Crate_LOD1.fbx beside Crate_LOD0.fbx) belongs to what is above it, with the others.
        static Transform OwnerOf(Transform t, Transform root)
        {
            if (t == root) return root;
            if (IsOwner(t) && (t.GetComponent<LODGroup>() != null || HoldsItsLods(t))) return t;
            for (var p = t.parent; p != null && p != root; p = p.parent)
                if (IsOwner(p)) return p;
            return root;
        }

        // A mesh with further LODs of its name below it: Body_LOD0 with Body_LOD1 as its child.
        static bool HoldsItsLods(Transform t)
        {
            string name = MeshNaming.GroupKey(t.name);
            return t.GetComponentsInChildren<Renderer>(true).Any(r => r.transform != t && MeshNaming.LodIndex(r.name) >= 0
                && string.Equals(MeshNaming.GroupKey(r.name), name, StringComparison.OrdinalIgnoreCase));
        }

        static bool IsOwner(Transform t) => PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject) || t.GetComponent<LODGroup>() != null;

        sealed class OwnerNameComparer : IEqualityComparer<(Transform owner, string name)>
        {
            public bool Equals((Transform owner, string name) a, (Transform owner, string name) b) =>
                a.owner == b.owner && StringComparer.OrdinalIgnoreCase.Equals(a.name, b.name);

            public int GetHashCode((Transform owner, string name) k) =>
                (k.owner != null ? k.owner.GetInstanceID() : 0) * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(k.name ?? "");
        }

        // A renderer below the root whose node name carries a LOD index.
        static bool IsLodNamed(Renderer r, GameObject root) =>
            r.transform != root.transform && MeshNaming.TryParseLod(r.gameObject.name, out _, out _);

        // A renderer of a short chain left out, past its first level: off, so the chain is never drawn twice.
        static void Hide(Renderer renderer, string undoLabel = CreateByNameUndo)
        {
            if (!renderer.enabled) return;
            Undo.RecordObject(renderer, undoLabel);
            renderer.enabled = false;
            RecordInstanceOverride(renderer);
        }

        static void Add(SortedDictionary<int, List<Renderer>> byIndex, int index, Renderer r)
        {
            if (!byIndex.TryGetValue(index, out var list)) byIndex[index] = list = new List<Renderer>();
            list.Add(r);
        }

        static void AddAll(SortedDictionary<int, List<Renderer>> byIndex, int index, IEnumerable<Renderer> renderers)
        {
            foreach (var r in renderers) Add(byIndex, index, r);
        }

        // Drawn but for what is above the root: enabled, with every object from its own to below the root active.
        static bool IsOn(Renderer renderer, Transform root) => renderer.enabled && ActiveBelow(renderer.transform, root);

        // A renderer going into the group, or the first level of a short chain left out of it,
        // is drawn: enabled, with its object and every object between it and the root active.
        static void Show(Renderer renderer, Transform root, string undoLabel)
        {
            if (!renderer.enabled)
            {
                Undo.RecordObject(renderer, undoLabel);
                renderer.enabled = true;
                RecordInstanceOverride(renderer);
            }
            for (var t = renderer.transform; t != null && t != root; t = t.parent)
                if (!t.gameObject.activeSelf)
                {
                    Undo.RecordObject(t.gameObject, undoLabel);
                    t.gameObject.SetActive(true);
                    RecordInstanceOverride(t.gameObject);
                }
        }

        // Show for all that goes into a group at once. A collision mesh that was not drawn is not drawn after: one filed under
        // an object that was off, on by itself, would come into view with the level Show switches on, and is switched off.
        static void ShowAll(IEnumerable<Renderer> renderers, Transform root, string undoLabel)
        {
            var shown = renderers.ToList();
            List<Renderer> hidden = null;
            // Only an object switched on brings what hangs under it into view.
            if (shown.Any(r => !ActiveBelow(r.transform, root)))
            {
                var asked = new HashSet<Renderer>(shown);
                hidden = root.GetComponentsInChildren<Renderer>(true)
                    .Where(r => !asked.Contains(r) && IsCollisionBelow(r.transform, root) && !IsOn(r, root)).ToList();
            }
            foreach (var r in shown) Show(r, root, undoLabel);
            if (hidden == null) return;
            foreach (var r in hidden)
                if (IsOn(r, root)) Hide(r, undoLabel);
        }

        // Every object from this one to below the root is active.
        static bool ActiveBelow(Transform from, Transform root)
        {
            for (var t = from; t != null && t != root; t = t.parent)
                if (!t.gameObject.activeSelf) return false;
            return true;
        }

        // A collision object below the root, by its own name or by a collision node it hangs under ("Door_COL/Hull1").
        static bool IsCollisionBelow(Transform node, Transform root)
        {
            for (var t = node; t != null && t != root; t = t.parent)
                if (MeshNaming.IsCollision(t.name)) return true;
            return false;
        }

        /// <summary>
        /// Adds a LODGroup to the parent of detected LOD siblings (<c>Foo_LOD0</c>,
        /// <c>Foo_LOD2</c> …), one slot per sibling in list order (gaps close up), the
        /// distances of <see cref="Transition"/>, each sibling's renderers in its slot
        /// (<see cref="SiblingRenderers"/>), those switched off switched on. One Undo step.
        /// </summary>
        internal static LODGroup CreateFromSiblings(List<(GameObject go, int lodIndex)> siblings)
        {
            if (siblings == null || siblings.Count == 0 || siblings[0].go == null || siblings[0].go.transform.parent == null) return null;
            var lodRoot = siblings[0].go.transform.parent.gameObject;
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(CreateByNameUndo);
            var lods = new LOD[siblings.Count];
            for (int i = 0; i < siblings.Count; i++)
            {
                var sibling = siblings[i].go;
                lods[i] = new LOD(Transition(i, siblings.Count), SiblingRenderers(sibling));
                // A collision mesh under a level that was off was not drawn: with the level on it still is not.
                ShowAll(lods[i].renderers, lodRoot.transform, CreateByNameUndo);
            }
            var lodGroup = GroupOn(lodRoot);
            lodGroup.SetLODs(lods);
            lodGroup.RecalculateBounds();
            Undo.CollapseUndoOperations(undoGroup);
            return lodGroup;
        }

        /// <summary>
        /// What <see cref="CreateFromSiblings"/> puts into the level of <paramref name="sibling"/>: its renderers, switched
        /// off or not, collision meshes left out.
        /// </summary>
        internal static Renderer[] SiblingRenderers(GameObject sibling) => sibling.GetComponentsInChildren<Renderer>(true)
            .Where(r => !UvToolContext.UnderCollisionNode(r.transform, sibling.transform)).ToArray();

        // One LODGroup per GameObject: AddComponent on a root that already has one returns
        // null (and logs), so the existing component is recorded for Undo and reused.
        static LODGroup GroupOn(GameObject root)
        {
            var existing = root.GetComponent<LODGroup>();
            if (existing == null) return Undo.AddComponent<LODGroup>(root);
            Undo.RecordObject(existing, "Create LODGroup");
            return existing;
        }

        /// <summary>
        /// Drops null renderers from every slot and, with <paramref name="removeEmptySlots"/>,
        /// the slots left empty (otherwise user-added empty levels survive). Writes back with
        /// Undo only when something changed. Returns whether it did.
        /// </summary>
        internal static bool Compact(LODGroup lodGroup, bool removeEmptySlots)
        {
            if (lodGroup == null) return false;
            var lods = lodGroup.GetLODs();
            var compacted = new List<LOD>();
            bool changed = false;
            foreach (var lod in lods)
            {
                var renderers = lod.renderers ?? Array.Empty<Renderer>();
                var valid = renderers.Where(r => r != null).ToArray();
                if (valid.Length != renderers.Length) changed = true;
                if (valid.Length == 0)
                {
                    if (removeEmptySlots) { changed = true; continue; }
                    compacted.Add(new LOD(lod.screenRelativeTransitionHeight, Array.Empty<Renderer>()));
                    continue;
                }
                compacted.Add(new LOD(lod.screenRelativeTransitionHeight, valid));
            }
            if (!changed) return false;
            Undo.RecordObject(lodGroup, "Compact LOD Array");
            lodGroup.SetLODs(compacted.ToArray());
            UvtLog.Info($"[Context] Compacted LOD array: {lods.Length} → {compacted.Count} slots.");
            return true;
        }

        // ── the root ──

        /// <summary>True when the root's own renderer sits in LOD0 (a root mesh that is the LOD0 by design, not a stray).</summary>
        internal static bool RootRendererIsLod0(GameObject root, LOD[] lods)
        {
            if (root == null || lods == null || lods.Length == 0) return false;
            var rootRenderer = root.GetComponent<Renderer>();
            if (rootRenderer == null) return false;
            var lod0 = lods[0].renderers;
            if (lod0 == null) return false;
            for (int i = 0; i < lod0.Length; i++)
                if (lod0[i] == rootRenderer) return true;
            return false;
        }

        /// <summary>
        /// Puts <paramref name="to"/> into every level <paramref name="lodGroup"/> shows <paramref name="from"/> at, in its place.
        /// With Undo; nothing changes when the group shows it at none.
        /// </summary>
        internal static void Replace(LODGroup lodGroup, Renderer from, Renderer to, string undoLabel)
        {
            var lods = lodGroup.GetLODs();
            var holding = lods.Select(lod => lod.renderers).Where(renderers => renderers != null && Array.IndexOf(renderers, from) >= 0).ToList();
            if (from == null || holding.Count == 0) return;
            foreach (var renderers in holding) renderers[Array.IndexOf(renderers, from)] = to;
            Undo.RecordObject(lodGroup, undoLabel);
            lodGroup.SetLODs(lods);
        }

        /// <summary>
        /// Moves the root's MeshFilter/MeshRenderer into a new child (materials, renderer
        /// settings and static flags carried over; a MeshCollider stays on the root, where
        /// the Node(Collider) → LOD children convention wants it), named after the root with
        /// _LOD0; a LODGroup on the root shows it at LOD0 from then on. The other children keep
        /// their names: which of them are levels and which are parts, their triangles do not say
        /// (LOD Setup's Normalize names a model's levels). Everything is recorded for Undo.
        /// Returns the child; null when the root has no mesh.
        /// </summary>
        internal static GameObject MoveRootMeshToChild(GameObject root)
        {
            if (root == null) return null;
            var rootMf = root.GetComponent<MeshFilter>();
            var rootMr = root.GetComponent<MeshRenderer>();
            if (rootMf == null || rootMf.sharedMesh == null) return null;

            var lod0Child = new GameObject(FreeLod0Name(root.transform));
            Undo.RegisterCreatedObjectUndo(lod0Child, "Move Root Mesh");
            lod0Child.transform.SetParent(root.transform, false);
            lod0Child.AddComponent<MeshFilter>().sharedMesh = rootMf.sharedMesh;
            if (rootMr != null)
            {
                var newMr = lod0Child.AddComponent<MeshRenderer>();
                // A visible preview's material is not the root's own: the child would keep it
                // after the preview restores the root, which this move destroys.
                newMr.sharedMaterials = PreviewMaterials.Original(rootMr, forAssetWrite: true);
                RendererSettings.Copy(rootMr, newMr, includeMaterials: false);
                GameObjectUtility.SetStaticEditorFlags(lod0Child, GameObjectUtility.GetStaticEditorFlags(root));
                Undo.DestroyObjectImmediate(rootMr);
            }
            Undo.DestroyObjectImmediate(rootMf);

            if (root.TryGetComponent(out LODGroup lodGroup)) JoinLod0(lodGroup, lod0Child.GetComponent<Renderer>());
            return lod0Child;
        }

        // The root's name with _LOD0, a number before it while a child is that part's LOD0 already: the two are not one mesh.
        static string FreeLod0Name(Transform root)
        {
            string baseName = BaseName(CleanupScene.WithoutCopyNumber(root.name)), part = baseName;
            int number = 1;
            while (HasLod0Child(root, part)) part = baseName + "_" + ++number;
            return MeshNaming.LodName(part, 0);
        }

        // A name without a number is LOD0 as well.
        static bool HasLod0Child(Transform root, string part) => root.Cast<Transform>().Any(child => MeshNaming.LodIndex(child.name) <= 0
            && !MeshNaming.IsCollision(child.name) && string.Equals(MeshNaming.GroupKey(child.name), part, StringComparison.OrdinalIgnoreCase));

        // The root's mesh goes into the group as LOD0 also when that shows only meshes further down: a rebuild by the names
        // would leave out a part it shows nothing of and with fewer LODs. A group whose first level shows LOD1s has no LOD0: it
        // gets one, with the meshes of that level that have no number, shown from the first level on as before.
        static void JoinLod0(LODGroup lodGroup, Renderer moved)
        {
            var lods = lodGroup.GetLODs();
            if (moved == null || lods.Length == 0 || PartsShown(lodGroup).Contains(PartOf(moved.transform, lodGroup.transform))) return;
            var shown = (lods[0].renderers ?? Array.Empty<Renderer>()).Where(r => r != null).ToList();
            int first = shown.Select(r => MeshNaming.LodIndex(r.name)).Where(level => level >= 0).DefaultIfEmpty(0).Min();
            if (first > 0 && lods.Length < MeshHygieneUtility.MaxLodLevels)
            {
                lods = lods.Prepend(new LOD(1f, shown.Where(r => MeshNaming.LodIndex(r.name) < 0).Prepend(moved).ToArray())).ToArray();
                for (int i = 0; i < lods.Length; i++) lods[i].screenRelativeTransitionHeight = Transition(i, lods.Length);
            }
            else lods[0].renderers = (lods[0].renderers ?? Array.Empty<Renderer>()).Append(moved).ToArray();
            Undo.RecordObject(lodGroup, "Move Root Mesh");
            lodGroup.SetLODs(lods);
        }

        /// <summary>The group key of a node name, sanitized; "Unnamed" when nothing is left.</summary>
        internal static string BaseName(string nodeName)
        {
            string baseName = MeshNaming.GroupKey(nodeName);
            if (string.IsNullOrEmpty(baseName)) baseName = nodeName;
            baseName = MeshHygieneUtility.SanitizeName(baseName);
            return string.IsNullOrEmpty(baseName) ? "Unnamed" : baseName;
        }

        // ── the collider ──

        /// <summary>How far a placement may lie from the root's: world metres for the position, matrix entries for rotation and scale.</summary>
        const float PlacementTolerance = 1e-4f;

        /// <summary>
        /// Where <paramref name="node"/> sits relative to <paramref name="root"/> when it is not
        /// at the root's placement (its position, rotation and scale there); null when it is.
        /// A mesh on the root's collider lands where it lies on the node only when this is null.
        /// </summary>
        internal static string OffsetFromRoot(Transform root, Transform node)
        {
            var m = root.worldToLocalMatrix * node.localToWorldMatrix;
            // The position apart, in world metres: a scaled root scales its local units.
            bool at = root.TransformVector(m.GetColumn(3)).magnitude <= PlacementTolerance;
            for (int r = 0; r < 3 && at; r++)
                for (int c = 0; c < 3 && at; c++)
                    at = Mathf.Abs(m[r, c] - (r == c ? 1f : 0f)) <= PlacementTolerance;
            if (at) return null;
            Vector3 p = m.GetColumn(3), e = m.rotation.eulerAngles, s = m.lossyScale;
            return $"position ({p.x:F3}, {p.y:F3}, {p.z:F3}), rotation ({e.x:F1}, {e.y:F1}, {e.z:F1}), scale ({s.x:F3}, {s.y:F3}, {s.z:F3})";
        }

        /// <summary>
        /// Whether the model has a collider that can collide: a MeshCollider with a mesh or a
        /// solid primitive (box, sphere, capsule) on the root, or an enabled one on an active
        /// collision node (a hull that is a box, a ball or a pill collides as that primitive).
        /// </summary>
        internal static bool HasCollisionCollider(GameObject root)
            => root != null && ((root.TryGetComponent(out MeshCollider own) && own.sharedMesh != null)
                || root.GetComponents<Collider>().Any(c => IsSolidPrimitive(c))
                || MeshHygieneUtility.FindCollisionObjects(root.transform).Any(o => o.activeInHierarchy
                    && ((o.TryGetComponent(out MeshCollider c) && c.enabled && c.sharedMesh != null)
                        || o.GetComponents<Collider>().Any(p => p.enabled && IsSolidPrimitive(p)))));

        /// <summary>A box, sphere or capsule collider that stops things (no trigger).</summary>
        static bool IsSolidPrimitive(Collider collider)
            => (collider is BoxCollider || collider is SphereCollider || collider is CapsuleCollider) && !collider.isTrigger;

        /// <summary>
        /// Gives the first collision child that carries a mesh a MeshCollider over it and
        /// disables that child's renderer: on the root when the child sits at the root's
        /// placement, else on the child itself, where its mesh lies (activated when it alone
        /// is inactive; skipped, with a warning, under an inactive node). A hull of a convex
        /// decomposition (<c>_COL_Hull{N}</c>) collides as a convex shape, and the other hulls
        /// of its container get theirs on their own nodes: one hull alone leaves the rest of
        /// the model open. Null when the root or an active collision child already has a
        /// collider, or no collision child carries a mesh it can take.
        /// </summary>
        internal static MeshCollider AddColliderFromCollisionMesh(GameObject root)
        {
            if (root == null || HasCollisionCollider(root)) return null;
            MeshCollider first = null;
            Transform hulls = null;
            foreach (var colObj in MeshHygieneUtility.FindCollisionObjects(root.transform))
            {
                bool hull = MeshNaming.ParseTags(colObj.name).Hull >= 0;
                if (first != null && !(hull && colObj.transform.parent == hulls)) continue;
                var collider = ColliderFromNode(root, colObj, hull, first == null);
                if (collider == null || first != null) continue;
                first = collider;
                if (!hull) return first;
                hulls = colObj.transform.parent;
            }
            return first;
        }

        // The collider of one collision node: on the root when it may go there and the node sits
        // at the root's placement, else on the node. Null when the node has no mesh or cannot collide.
        static MeshCollider ColliderFromNode(GameObject root, GameObject colObj, bool hull, bool mayGoOnRoot)
        {
            var mf = colObj.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) return null;
            string offset = OffsetFromRoot(root.transform, colObj.transform);
            bool onRoot = mayGoOnRoot && offset == null;
            if (!onRoot && !ActivateForCollider(root, colObj, offset != null)) return null;
            var host = onRoot ? root : colObj;
            var collider = host.GetComponent<MeshCollider>();
            bool added = collider == null;
            if (added) collider = Undo.AddComponent<MeshCollider>(host);
            else Undo.RecordObject(collider, "Assign Collision Mesh");
            collider.enabled = true;
            collider.sharedMesh = mf.sharedMesh;
            if (hull) collider.convex = true;
            if (!added) RecordInstanceOverride(collider);
            string kind = hull ? "convex MeshCollider" : "MeshCollider";
            if (onRoot) UvtLog.Info($"Added {kind} to {root.name} from {colObj.name}");
            else if (offset != null) UvtLog.Info($"Added {kind} to {colObj.name}: it sits off {root.name}'s placement ({offset}), so on the root its mesh would land elsewhere");
            else UvtLog.Info($"Added {kind} to {colObj.name}: a hull next to the one {root.name} collides with");
            var mr = colObj.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                Undo.RecordObject(mr, "Disable COL Renderer");
                mr.enabled = false;
            }
            return collider;
        }

        // A collider on an inactive node does not collide: a node that alone is inactive is
        // switched on; under an inactive node it is left, with a warning, and false is returned.
        static bool ActivateForCollider(GameObject root, GameObject colObj, bool offRoot)
        {
            if (colObj.activeInHierarchy) return true;
            var parent = colObj.transform.parent;
            if (parent != null && !parent.gameObject.activeInHierarchy)
            {
                UvtLog.Warn(offRoot
                    ? $"{colObj.name} sits off {root.name}'s placement under an inactive node, so a collider on it would not collide; "
                        + "activate that node, or bake its offset into the FBX."
                    : $"{colObj.name} is under an inactive node, so a collider on it would not collide; activate that node.");
                return false;
            }
            Undo.RecordObject(colObj, "Activate COL");
            colObj.SetActive(true);
            RecordInstanceOverride(colObj);
            return true;
        }

        // A change to an object of a prefab instance is kept as an override of that instance.
        static void RecordInstanceOverride(UnityEngine.Object target)
        {
            if (PrefabUtility.IsPartOfPrefabInstance(target)) PrefabUtility.RecordPrefabInstancePropertyModifications(target);
        }

        /// <summary>
        /// The root's MeshCollider (added when missing, recorded when present) set to
        /// <paramref name="mesh"/>. With the node the mesh comes from, refused (null, with a
        /// warning) when that node sits off the root's placement: on the root the mesh would
        /// land elsewhere. A hull's mesh (<c>_COL_Hull{N}</c>) makes the collider convex, as it
        /// does on its own node.
        /// </summary>
        internal static MeshCollider AssignCollider(GameObject root, Mesh mesh, Transform from = null)
        {
            if (root == null || mesh == null) return null;
            string offset = from != null ? OffsetFromRoot(root.transform, from) : null;
            if (offset != null)
            {
                UvtLog.Warn($"'{mesh.name}' was not put on {root.name}'s MeshCollider: '{from.name}' sits off the root's placement ({offset}), "
                    + "so the collider would land elsewhere. Give that node its own MeshCollider, or bake its transform into the mesh.");
                return null;
            }
            var mc = root.GetComponent<MeshCollider>();
            if (mc == null)
            {
                mc = Undo.AddComponent<MeshCollider>(root);
                UvtLog.Info($"Added MeshCollider to {root.name}");
            }
            else
            {
                Undo.RecordObject(mc, "Assign Collision Mesh");
            }
            mc.sharedMesh = mesh;
            if (from != null && MeshNaming.ParseTags(from.name).Hull >= 0) mc.convex = true;
            return mc;
        }
    }
}
