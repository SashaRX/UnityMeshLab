// PrefabBuilderTool.Levels.cs — the level LOD Setup's names and LOD levels are written to.
//
// Applied names and the LODGroup's levels (add, remove, move a renderer) are hierarchy and component
// edits: on a scene instance they go by default to its nearest prefab, or to the instance's overrides
// where the user picks it (EditOperation, EditTargetWrite). LOD distances are dragged on sliders and
// change the instance only; Normalize and Remake make meshes, which stay scene copies until the FBX
// is saved, and change the instance only too.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab
{
    public partial class PrefabBuilderTool
    {
        internal static readonly EditOperation StructureOperation =
            new EditOperation("PrefabBuilder.Structure", "Names & LOD levels", EditLevel.Instance, EditLevel.Prefab);

        /// <summary>A slider dragged every frame: written to the instance, never a prefab saved per frame.</summary>
        internal static readonly EditOperation TransitionsOperation =
            new EditOperation("PrefabBuilder.Transitions", "LOD distances", EditLevel.Instance);

        /// <summary>Bakes the children's placement into scene copies of their meshes: a prefab cannot hold those.</summary>
        internal static readonly EditOperation NormalizeOperation =
            new EditOperation("PrefabBuilder.Normalize", "Normalize", EditLevel.Instance);

        /// <summary>
        /// Runs <paramref name="edit"/> at the level Names &amp; LOD levels writes to, then refreshes the tab. A prefab
        /// written to whose objects the instance overrides leaves those overrides showing: the user is told which.
        /// </summary>
        bool WriteStructure(string undoLabel, IEnumerable<Object> touched, EditTargetWrite.Edit edit)
        {
            var chain = ctx.EditTarget;
            var target = EditTargetChoice.Target(StructureOperation, chain);
            var sceneRoot = chain.Instance?.Root ?? ctx.ShownRoot;
            bool changed;
            try { changed = EditTargetWrite.Run(target, sceneRoot, undoLabel, edit); }
            catch (Exception ex)
            {
                UvtLog.Error($"[LOD Setup] {undoLabel} could not write to {UiEditTarget.Describe(target)}: {ex.Message}");
                return false;
            }
            if (changed && target != null && target.Level == EditLevel.Prefab && !target.OpenInPrefabMode)
                WarnOverridden(chain.Instance?.Root, touched, undoLabel);
            if (changed)
            {
                // What the checks found was for the model before.
                buildIssues = null;
                ReadAgain(ctx.RefreshShown);
                requestRepaint?.Invoke();
            }
            return changed;
        }

        /// <summary>Names the touched objects whose instance overrides still win over what was saved in the prefab.</summary>
        static void WarnOverridden(GameObject instanceRoot, IEnumerable<Object> touched, string undoLabel)
        {
            if (instanceRoot == null || touched == null) return;
            var overridden = new HashSet<Object>(PrefabUtility.GetObjectOverrides(instanceRoot, false).Select(o => o.instanceObject));
            var shown = touched.Where(t => t != null && overridden.Contains(t)).Select(t => t.name).Distinct().ToList();
            if (shown.Count > 0)
                UvtLog.Warn($"[LOD Setup] {undoLabel}: saved in the prefab, but the instance overrides {string.Join(", ", shown)}: " +
                            "it shows its own value until that override is reverted.");
        }

        /// <summary>
        /// Each object of <paramref name="names"/> renamed at the level <paramref name="map"/> reaches;
        /// <paramref name="written"/> takes the ones that have their name there now.
        /// </summary>
        internal static bool RenameMapped(IEnumerable<KeyValuePair<GameObject, string>> names, Func<GameObject, GameObject> map,
            ICollection<GameObject> written = null)
        {
            bool changed = false;
            foreach (var pair in names)
            {
                var go = map(pair.Key);
                if (go == null)
                {
                    UvtLog.Warn($"[LOD Setup] '{pair.Key.name}' is not in the level written to (the instance added it): not renamed.");
                    continue;
                }
                if (string.IsNullOrEmpty(pair.Value))
                {
                    UvtLog.Warn($"[LOD Setup] '{pair.Key.name}' keeps its name: the one typed is empty.");
                    continue;
                }
                written?.Add(pair.Key);
                if (go.name == pair.Value)
                {
                    if (go != pair.Key)
                        UvtLog.Warn($"[LOD Setup] '{pair.Key.name}' has the name {pair.Value} in the prefab already, and the instance overrides it: " +
                                    "it shows its own name until that override is reverted.");
                    continue;
                }
                Undo.RecordObject(go, "Rename");
                UvtLog.Info($"Renamed: {go.name} -> {pair.Value}");
                go.name = pair.Value;
                LodHierarchy.RecordInstanceOverride(go);
                changed = true;
            }
            return changed;
        }

        /// <summary>
        /// An empty level added after the last; the model is never hidden sooner than before
        /// (<see cref="LodGroupUtility.WithAddedLevel"/>). False when the group holds the most levels already.
        /// </summary>
        internal static bool AddLevel(LODGroup lodGroup)
        {
            if (lodGroup == null) return false;
            var lods = lodGroup.GetLODs();
            if (lods.Length >= MeshHygieneUtility.MaxLodLevels)
            {
                UvtLog.Warn($"LODGroup already has {lods.Length} levels — a LODGroup holds at most {MeshHygieneUtility.MaxLodLevels}, " +
                            "and _LOD suffixes past that are not recognised.");
                return false;
            }
            var newLods = LodGroupUtility.WithAddedLevel(lods);
            LodGroupUtility.ApplyLods(lodGroup, newLods);
            UvtLog.Info($"Added LOD{lods.Length}, hidden below {UiNumber.Of(newLods[lods.Length].screenRelativeTransitionHeight * 100, "0.#")} % of the screen.");
            return true;
        }

        /// <summary>
        /// Level <paramref name="index"/> removed, its renderers put into the level before it (LOD0's into the next): in no
        /// level they would be drawn at every distance over the others. The model is hidden where it was before. <paramref name="shownCount"/> is how many levels the tab showed: a level
        /// written to with another count (the instance overrides its levels) is left, since its index names another level.
        /// </summary>
        internal static bool RemoveLevel(LODGroup lodGroup, int index, int shownCount)
        {
            if (lodGroup == null) return false;
            var lods = lodGroup.GetLODs();
            if (lods.Length != shownCount)
            {
                UvtLog.Warn($"[LOD Setup] The LODGroup written to has {lods.Length} levels, the instance {shownCount}: LOD{index} not removed there.");
                return false;
            }
            if (index < 0 || index >= lods.Length || lods.Length <= 1) return false;
            var moved = (lods[index].renderers ?? Array.Empty<Renderer>()).Where(r => r != null).ToArray();
            int to = index > 0 ? index - 1 : 1;
            lods[to].renderers = (lods[to].renderers ?? Array.Empty<Renderer>()).Union(moved).ToArray();
            LodGroupUtility.ApplyLods(lodGroup, LodGroupUtility.WithoutLevel(lods, index));
            lodGroup.RecalculateBounds();
            // The levels after a removed LOD0 move up by one.
            int now = index > 0 ? index - 1 : 0;
            UvtLog.Info(moved.Length == 0 ? $"Removed LOD{index}."
                : $"Removed LOD{index}: {string.Join(", ", moved.Select(r => r.name))} now in LOD{now}.");
            return true;
        }

        /// <summary>
        /// <paramref name="renderer"/> moved to level <paramref name="toLod"/>, taken out of whichever level of this group holds
        /// it (the level written to may hold it elsewhere than the instance showed).
        /// </summary>
        internal static bool MoveRenderer(LODGroup lodGroup, Renderer renderer, int toLod)
        {
            if (lodGroup == null || renderer == null) return false;
            var lods = lodGroup.GetLODs();
            if (toLod < 0 || toLod >= lods.Length)
            {
                UvtLog.Warn($"[LOD Setup] The LODGroup written to has no LOD{toLod}: '{renderer.name}' not moved.");
                return false;
            }
            int from = Array.FindIndex(lods, l => l.renderers != null && l.renderers.Contains(renderer));
            if (from == toLod) return false;
            for (int i = 0; i < lods.Length; i++)
                lods[i].renderers = (lods[i].renderers ?? Array.Empty<Renderer>()).Where(r => r != renderer).ToArray();
            lods[toLod].renderers = lods[toLod].renderers.Append(renderer).ToArray();
            LodGroupUtility.ApplyLods(lodGroup, lods);
            UvtLog.Info($"Moved {renderer.name}: {(from < 0 ? "no LOD" : "LOD" + from)} -> LOD{toLod}");
            return true;
        }

        static LODGroup MappedLodGroup(Func<GameObject, GameObject> map, LODGroup shown)
        {
            var go = shown != null ? map(shown.gameObject) : null;
            var mapped = go != null ? go.GetComponent<LODGroup>() : null;
            if (shown != null && mapped == null)
                UvtLog.Warn($"[LOD Setup] The level written to has no LODGroup on '{shown.name}' (the instance added it).");
            return mapped;
        }

        static Renderer MappedRenderer(Func<GameObject, GameObject> map, Renderer shown)
        {
            var go = shown != null ? map(shown.gameObject) : null;
            var mapped = go != null ? go.GetComponent<Renderer>() : null;
            if (shown != null && mapped == null)
                UvtLog.Warn($"[LOD Setup] '{shown.name}' has no renderer at the level written to (the instance added it).");
            return mapped;
        }
    }
}
