// HiddenMeshVariants.cs — the meshes no place sees taken out of their prefabs without touching the prefabs: for each
// prefab a Prefab Variant named <Prefab>_removeInvisible is saved beside it, without those renderers (their objects, where
// nothing else is on them) and with its LODGroups listing what is left, and the scene's instances of the prefab that hide
// the same meshes are swapped to it. One variant serves every instance with the same meshes hidden; another set of them
// gets a variant of its own (_removeInvisible_2). The Visibility tab's "Make Prefabs Without Them" runs it as two jobs: a
// look at the prefabs (Look), so its question can say what will be saved, then a variant a step (Save).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class HiddenMeshVariants
    {
        internal const string Suffix = "_removeInvisible";
        // A name that already ends with the suffix (and its number) keeps one.
        static readonly Regex Suffixed = new Regex(Regex.Escape(Suffix) + @"(?:_\d+)?$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        // Names tried for one prefab's variants before giving up: Fence_removeInvisible, Fence_removeInvisible_2, …
        const int MostNames = 200;

        /// <summary>One variant to save: a prefab, its renderers to take out, the scene's instances that hide exactly those.</summary>
        internal sealed class Item
        {
            // The prefab asset's root and its path (a model's .fbx too: a variant of a model is a prefab).
            public GameObject source;
            public string sourcePath;
            // The asset's own renderers to remove.
            public readonly HashSet<Renderer> remove = new HashSet<Renderer>();
            // The scene's outermost instances of the prefab that hide exactly those.
            public readonly List<GameObject> instances = new List<GameObject>();
            // The look found its variant beside the prefab, saved before: that one is used, and nothing new is written.
            public bool savedBefore;
        }

        /// <summary>What a run did, for the tab's status and the log.</summary>
        internal sealed class Report
        {
            // Variants saved, and existing ones of the same prefab without the same meshes that were used as they are.
            public int saved, reused;
            // Scene instances swapped to a variant, and the renderers that are gone from them (not the ones only turned off).
            public int instances, renderers;
            // Hidden renderers left alone: in no prefab (a scene's own object, an object added to an instance), or in one of a
            // package, where nothing can be saved beside it.
            public int notInPrefab, inPackage;
            // Renderers another component needs: left in the variant, turned off.
            public int turnedOff;
            // Undo steps the swaps make: one a prefab, more where the user worked in the editor meanwhile.
            public int undoSteps;
            public readonly List<string> paths = new List<string>();
            public readonly List<string> problems = new List<string>();

            /// <summary>An instance swapped to a variant that lost <paramref name="removed"/> renderers, <paramref name="turnedOff"/> of them only turned off; <paramref name="undoStep"/>: the first of an Undo step.</summary>
            public void Swapped(int removed, int turnedOff, bool undoStep)
            {
                instances++;
                renderers += Math.Max(0, removed - turnedOff);
                if (undoStep) undoSteps++;
            }

            public string Words()
            {
                var words = new List<string>();
                if (saved + reused == 0) words.Add("No prefab variant was saved.");
                else
                {
                    string made = saved > 0 ? $"Saved {saved} prefab variant(s)" : "Saved no new variant";
                    if (reused > 0) made += $", used {reused} saved before";
                    words.Add($"{made}: {renderers} hidden mesh(es) gone from {instances} object(s) of the open scenes. Save the scene to keep it so; Undo puts the old prefabs back there{(undoSteps > 1 ? $", in {undoSteps} steps" : "")}.");
                }
                if (turnedOff > 0) words.Add($"{turnedOff} renderer(s) another component needs stay in their variants, turned off.");
                string left = LeftWords();
                if (left != null) words.Add(left);
                if (problems.Count > 0) words.Add($"{problems.Count} prefab(s) failed, see the Console.");
                if (saved + reused > 0) words.Add("Press Calculate to judge the level as it is now.");
                return string.Join(" ", words);
            }

            /// <summary>The hidden meshes no variant can go without, and what to do with them; null when there are none.</summary>
            internal string LeftWords()
            {
                if (notInPrefab + inPackage == 0) return null;
                var where = new List<string>();
                if (notInPrefab > 0) where.Add($"{notInPrefab} in no prefab");
                if (inPackage > 0) where.Add($"{inPackage} in a prefab of a package");
                return $"{notInPrefab + inPackage} hidden mesh(es) stay ({string.Join(", ", where)}): turn them off instead.";
            }
        }

        /// <summary>What a run would save, from a look at the hidden renderers' prefabs that changes nothing.</summary>
        internal sealed class Plan
        {
            public readonly Report report = new Report();
            public List<Item> items = new List<Item>();

            /// <summary>The variants to be saved; the other items use one saved before.</summary>
            public int New => items.Count(item => !item.savedBefore);

            public string LeftWords() => report.LeftWords();

            /// <summary>What the run would do, as the question before it: which files it saves, if any, and where they go.</summary>
            public string Question()
            {
                int made = New, used = items.Count - made, instances = items.Sum(item => item.instances.Count);
                string where = $"for {instances:N0} object(s) of the open scenes?";
                string what = made == 0 ? $"Use {used:N0} prefab(s) saved before, without the meshes of the never seen objects, {where} No new file is saved."
                    : used == 0 ? $"Save {made:N0} new prefab(s) without the meshes of the never seen objects, and use them {where}"
                    : $"Save {made:N0} new prefab(s) without the meshes of the never seen objects, and use them and {used:N0} saved before {where}";
                return what + "\n\nEach is a Prefab Variant named <Prefab>" + Suffix + " beside its prefab. The prefabs themselves do not change. " +
                    "Undo puts the old prefabs back into the scene" + (made > 0 ? "; the new files stay in the project." : ".");
            }
        }

        /// <summary>
        /// The hidden renderers sorted by prefab into the plan, a few a step; nothing changes. Those in a package's prefab
        /// are counted and left out. Each value yielded is the progress, 0 to 1. Main thread.
        /// </summary>
        internal static IEnumerator<float> Look(IReadOnlyList<Renderer> hidden, Plan plan)
        {
            var perInstance = new Dictionary<GameObject, HashSet<Renderer>>();
            for (int i = 0; i < hidden.Count; i++)
            {
                Sort(hidden[i], perInstance, plan.report);
                if ((i & 31) == 31) yield return (float)i / hidden.Count;
            }
            using (var join = ItemsSteps(perInstance, plan.items))
                while (join.MoveNext()) yield return 1f;
            foreach (var item in plan.items.Where(item => !InAssets(item)))
                plan.report.inPackage += item.remove.Count * item.instances.Count;
            plan.items.RemoveAll(item => !InAssets(item));
            // A step of its own for each: the prefabs that may be its variant are loaded.
            foreach (var item in plan.items)
            {
                yield return 1f;
                item.savedBefore = SavedBefore(item);
            }
        }

        // Whether the item's variant is there already. No name left for one is the save's to report.
        static bool SavedBefore(Item item)
        {
            try
            {
                PathFor(item, out var variant, out _);
                return variant != null;
            }
            catch (InvalidOperationException) { return false; }
        }

        static bool InAssets(Item item) => item.sourcePath.StartsWith("Assets/", StringComparison.Ordinal);

        /// <summary>
        /// The plan's variants saved and their instances swapped, a prefab a step and then each of its instances: a level may
        /// hold hundreds of one. Stopped between two, the report counts what was swapped. Each value yielded is the
        /// progress, 0 to 1. Main thread.
        /// </summary>
        internal static IEnumerator<float> Save(Plan plan)
        {
            var items = plan.items;
            var report = plan.report;
            for (int i = 0; i < items.Count; i++)
            {
                // A step of its own for each variant: a prefab's save is one call Unity cannot split.
                yield return (float)i / items.Count;
                var item = items[i];
                GameObject variant;
                int turnedOff;
                try { variant = Make(item, report, out turnedOff); }
                catch (Exception e)
                {
                    Failed(report, item, e);
                    continue;
                }
                using var swap = VariantExportPipeline.UseVariantSteps(item.instances, variant, undoStep => report.Swapped(item.remove.Count, turnedOff, undoStep));
                while (true)
                {
                    try { if (!swap.MoveNext()) break; }
                    catch (Exception e)
                    {
                        Failed(report, item, e);
                        break;
                    }
                    yield return (i + swap.Current) / items.Count;
                }
            }
        }

        static void Failed(Report report, Item item, Exception e)
        {
            report.problems.Add($"'{item.sourcePath}': {e.Message}");
            UvtLog.Error($"[Visibility] No variant of '{item.sourcePath}' without its hidden meshes: {e.Message}");
        }

        /// <summary>
        /// A hidden renderer of the scene under its outermost prefab instance, as the prefab asset's own renderer. One in no
        /// prefab (or added to an instance, or of a prefab whose asset is missing) is counted and left.
        /// </summary>
        internal static void Sort(Renderer renderer, Dictionary<GameObject, HashSet<Renderer>> perInstance, Report report)
        {
            if (renderer == null) return;
            var root = PrefabUtility.GetOutermostPrefabInstanceRoot(renderer.gameObject);
            var inAsset = root != null && PrefabUtility.GetPrefabInstanceStatus(root) == PrefabInstanceStatus.Connected
                ? PrefabUtility.GetCorrespondingObjectFromSource(renderer) : null;
            string path = inAsset != null ? AssetDatabase.GetAssetPath(inAsset) : null;
            if (string.IsNullOrEmpty(path) || path != PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root))
            {
                report.notInPrefab++;
                return;
            }
            if (!perInstance.TryGetValue(root, out var own))
            {
                own = new HashSet<Renderer>();
                perInstance.Add(root, own);
            }
            own.Add(inAsset);
        }

        // The instances joined where they are of one prefab and hide the same renderers of it, a variant each, into items: an
        // instance a step.
        static IEnumerator<float> ItemsSteps(Dictionary<GameObject, HashSet<Renderer>> perInstance, List<Item> items)
        {
            var byKey = new Dictionary<string, Item>();
            int seen = 0;
            foreach (var pair in perInstance)
            {
                if (seen > 0) yield return (float)seen / perInstance.Count;
                seen++;
                var root = pair.Key;
                if (root == null) continue;
                var source = PrefabUtility.GetCorrespondingObjectFromSource(root);
                if (source == null) continue;
                string sourcePath = AssetDatabase.GetAssetPath(source);
                string key = sourcePath + "|" + string.Join(",", pair.Value.Select(Identity).OrderBy(id => id, StringComparer.Ordinal));
                if (!byKey.TryGetValue(key, out var item))
                {
                    item = new Item { source = source.transform.root.gameObject, sourcePath = sourcePath };
                    item.remove.UnionWith(pair.Value);
                    byKey.Add(key, item);
                    items.Add(item);
                }
                item.instances.Add(root);
            }
        }

        // An asset object's id inside its file.
        static string Identity(UnityEngine.Object inAsset) =>
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(inAsset, out string _, out long id) ? id.ToString() : inAsset.GetInstanceID().ToString();

        // One item's variant, found or saved, with how many of its renderers it keeps turned off.
        static GameObject Make(Item item, Report report, out int turnedOff)
        {
            if (!InAssets(item))
                throw new InvalidOperationException("the prefab is in a package, where no variant can be saved beside it.");
            // A variant used again may hold some of these renderers turned off, as the one saved here may: counted either way.
            string path = PathFor(item, out var variant, out turnedOff);
            if (variant != null) report.reused++;
            else
            {
                variant = Build(item, path, out turnedOff);
                report.saved++;
                UvtLog.Info($"[Visibility] Saved '{path}': '{item.sourcePath}' without {item.remove.Count - turnedOff} hidden mesh(es).");
            }
            report.turnedOff += turnedOff;
            report.paths.Add(path);
            return variant;
        }

        /// <summary>
        /// Where the item's variant is saved: beside its prefab, under the prefab's name with the suffix. A file of that name
        /// is never overwritten: one that is this prefab's variant without exactly these renderers is the variant
        /// (<paramref name="existing"/>, with <paramref name="turnedOff"/> of them kept in it turned off), any other moves
        /// the name on to _removeInvisible_2, _3, …
        /// </summary>
        internal static string PathFor(Item item, out GameObject existing, out int turnedOff)
        {
            turnedOff = 0;
            string folder = Path.GetDirectoryName(item.sourcePath).Replace('\\', '/');
            string stem = Stem(Path.GetFileNameWithoutExtension(item.sourcePath));
            for (int n = 1; n <= MostNames; n++)
            {
                string path = $"{folder}/{stem}{(n == 1 ? "" : "_" + n)}.prefab";
                var at = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (at == null)
                {
                    // A file the asset database does not know as a prefab is not this run's to replace either.
                    if (File.Exists(path)) continue;
                    existing = null;
                    return path;
                }
                if (Without(at, item, out turnedOff)) { existing = at; return path; }
            }
            throw new InvalidOperationException($"'{folder}' already holds {MostNames} files named '{stem}'.");
        }

        /// <summary>A prefab's name with the suffix, once: "Fence" and "Fence_removeInvisible_2" both give "Fence_removeInvisible".</summary>
        internal static string Stem(string prefabName) => Suffixed.Replace(prefabName ?? "", "") + Suffix;

        // Whether a prefab asset is the item's prefab's variant with exactly the item's renderers gone: taken out, or kept
        // and turned off (one another component needs: Remove), which turnedOff counts; one turned off that a LODGroup of
        // the asset still lists is not gone (Strip takes it out of the levels first). A renderer that stays is on or off as
        // the prefab has it, so a variant that turned it off is not this item's.
        static bool Without(GameObject asset, Item item, out int turnedOff)
        {
            turnedOff = 0;
            if (PrefabUtility.GetCorrespondingObjectFromSource(asset) != item.source) return false;
            // The prefab's own renderers the asset still holds, each with the asset's one.
            var present = new Dictionary<Renderer, Renderer>();
            foreach (var renderer in asset.GetComponentsInChildren<Renderer>(true))
            {
                var from = PrefabUtility.GetCorrespondingObjectFromSource(renderer);
                if (from != null) present[from] = renderer;
            }
            var listed = new HashSet<Renderer>(asset.GetComponentsInChildren<LODGroup>(true)
                .SelectMany(group => group.GetLODs())
                .SelectMany(lod => lod.renderers ?? Array.Empty<Renderer>())
                .Where(renderer => renderer != null));
            int off = 0;
            foreach (var renderer in item.source.GetComponentsInChildren<Renderer>(true))
            {
                bool held = present.TryGetValue(renderer, out var kept);
                if (!item.remove.Contains(renderer))
                {
                    if (!held || kept.enabled != renderer.enabled) return false;
                }
                else if (held)
                {
                    if (kept.enabled || listed.Contains(kept)) return false;
                    off++;
                }
            }
            turnedOff = off;
            return true;
        }

        /// <summary>
        /// Saves the item's variant at <paramref name="path"/>: an instance of the prefab, its hidden renderers taken out
        /// (Strip), saved as a new asset, which makes it a Prefab Variant of the prefab. The prefab does not change.
        /// </summary>
        /// <param name="turnedOff">The renderers that could not be removed and were turned off instead.</param>
        internal static GameObject Build(Item item, string path, out int turnedOff)
        {
            var instance = PrefabUtility.InstantiatePrefab(item.source) as GameObject;
            if (instance == null) throw new InvalidOperationException("PrefabUtility.InstantiatePrefab returned null.");
            try
            {
                var hidden = instance.GetComponentsInChildren<Renderer>(true)
                    .Where(renderer => item.remove.Contains(PrefabUtility.GetCorrespondingObjectFromSource(renderer)))
                    .ToList();
                if (hidden.Count == 0) throw new InvalidOperationException("none of the hidden meshes was found in the prefab.");
                turnedOff = Strip(instance, hidden);
                var saved = PrefabUtility.SaveAsPrefabAsset(instance, path, out bool success);
                if (!success || saved == null) throw new InvalidOperationException($"'{path}' could not be saved.");
                return saved;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(instance);
            }
        }

        /// <summary>
        /// Takes the renderers out of the hierarchy under <paramref name="root"/>: first out of every LODGroup that lists
        /// them, so none is left pointing at a missing renderer (a level left empty goes, and the last level kept takes the
        /// height the model was culled at: LodGroupUtility.TransitionsAfterRemoval; a LODGroup left with nothing loses its
        /// component), then the renderer and its MeshFilter, and its GameObject when nothing else is on or under it.
        /// Colliders, scripts and children stay. Returns the renderers another component needs: those are turned off instead.
        /// </summary>
        internal static int Strip(GameObject root, IReadOnlyCollection<Renderer> hidden)
        {
            var gone = new HashSet<Renderer>(hidden);
            foreach (var group in root.GetComponentsInChildren<LODGroup>(true)) Relist(group, gone);
            int turnedOff = 0;
            foreach (var renderer in hidden.Where(renderer => renderer != null))
                if (!Remove(root, renderer)) turnedOff++;
            return turnedOff;
        }

        // A LODGroup's levels without the renderers that go. A LODGroup that lists none of them is left as it is, and so is
        // its size: the levels that stay switch at the distances they did.
        static void Relist(LODGroup group, HashSet<Renderer> gone)
        {
            var lods = group.GetLODs();
            var heights = new float[lods.Length];
            var kept = new bool[lods.Length];
            var remaining = new Renderer[lods.Length][];
            bool touched = false, anyLeft = false;
            for (int i = 0; i < lods.Length; i++)
            {
                heights[i] = lods[i].screenRelativeTransitionHeight;
                var listed = lods[i].renderers ?? Array.Empty<Renderer>();
                bool lost = listed.Any(gone.Contains);
                // A level that loses a renderer drops its missing ones with it; one that loses none stays as written.
                remaining[i] = lost ? listed.Where(r => r != null && !gone.Contains(r)).ToArray() : listed;
                kept[i] = !lost || remaining[i].Length > 0;
                touched |= lost;
                anyLeft |= remaining[i].Any(r => r != null);
            }
            if (!touched) return;
            if (!anyLeft)
            {
                UnityEngine.Object.DestroyImmediate(group);
                return;
            }
            var keptHeights = LodGroupUtility.TransitionsAfterRemoval(heights, kept);
            var relisted = new List<LOD>(keptHeights.Length);
            for (int i = 0; i < lods.Length; i++)
                if (kept[i])
                    relisted.Add(new LOD(keptHeights[relisted.Count], remaining[i]) { fadeTransitionWidth = lods[i].fadeTransitionWidth });
            group.SetLODs(relisted.ToArray());
            if (PrefabUtility.IsPartOfPrefabInstance(group)) PrefabUtility.RecordPrefabInstancePropertyModifications(group);
        }

        // False when the renderer could not be removed (a component that needs it) and was turned off instead.
        static bool Remove(GameObject root, Renderer renderer)
        {
            var go = renderer.gameObject;
            var filter = renderer is MeshRenderer ? go.GetComponent<MeshFilter>() : null;
            // Asked first, so Unity does not log an error for a renderer it refuses to destroy; one it still refuses (a
            // built-in component's need, which no attribute tells) is turned off the same way.
            if (!NeededByAnother(renderer)) UnityEngine.Object.DestroyImmediate(renderer);
            if (renderer != null)
            {
                renderer.enabled = false;
                if (PrefabUtility.IsPartOfPrefabInstance(renderer)) PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
                return false;
            }
            // Its filter goes with it, unless a component beside it needs one: Unity would refuse and log an error.
            if (filter != null && !NeededByAnother(filter)) UnityEngine.Object.DestroyImmediate(filter);
            // Nothing but its Transform, and nothing under it: the object was the mesh.
            if (go != root && go.transform.childCount == 0 && go.GetComponents<Component>().Length == 1)
                UnityEngine.Object.DestroyImmediate(go);
            return true;
        }

        // Whether a component beside this one declares it needs one of its kind ([RequireComponent]).
        static bool NeededByAnother(Component component)
        {
            var kind = component.GetType();
            foreach (var other in component.GetComponents<Component>())
            {
                if (other == null || other == component) continue;
                foreach (RequireComponent need in other.GetType().GetCustomAttributes(typeof(RequireComponent), true))
                    if (Needs(need.m_Type0, kind) || Needs(need.m_Type1, kind) || Needs(need.m_Type2, kind)) return true;
            }
            return false;
        }

        static bool Needs(Type required, Type kind) => required != null && required.IsAssignableFrom(kind);
    }
}
