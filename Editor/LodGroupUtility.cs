// LodGroupUtility.cs — Prefab-aware LODGroup rebuild + transition normalization.
// Shared by LodGenerationTool and PrefabBuilderTool so both end up with a clean
// component state after generation / edit (recreates the component instead of
// mutating in place, which sidesteps stale override tracking on prefab
// instances) and monotonically-decreasing transition heights.

using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal static class LodGroupUtility
    {
        /// <summary>
        /// Destroy the current LODGroup (if any), re-add a fresh one, copy the
        /// preserved settings, and assign <paramref name="newLods"/>. Returns
        /// the new component.
        ///
        /// Doing destroy+add instead of in-place <c>SetLODs</c> avoids two
        /// common prefab-instance headaches:
        ///   1) Old LOD slot overrides layered on fresh geometry produce
        ///      phantom renderers after re-import.
        ///   2) Re-serialization of a mutated LODGroup with stale renderer
        ///      refs sometimes hides prefab children on next domain reload.
        /// Undo.DestroyObjectImmediate + Undo.AddComponent tracks the swap as
        /// removed-then-added overrides, which the prefab system handles.
        /// </summary>
        internal static LODGroup Rebuild(GameObject root, LOD[] newLods)
        {
            if (root == null) return null;

            // Preserve user-facing LODGroup settings so the rebuild is
            // transparent.
            var old = root.GetComponent<LODGroup>();
            // A LODGroup that belongs to a prefab cannot be removed from its instance: it takes the
            // levels in place, as an override, and the instance stays a prefab instance.
            if (old != null && OwnedByPrefab(old))
            {
                ApplyLods(old, newLods);
                return old;
            }
            var size = 1f;
            var fadeMode = LODFadeMode.None;
            var animateCrossFading = false;
            var localReferencePoint = Vector3.zero;
            bool wasEnabled = true;
            if (old != null)
            {
                size = old.size;
                fadeMode = old.fadeMode;
                animateCrossFading = old.animateCrossFading;
                localReferencePoint = old.localReferencePoint;
                wasEnabled = old.enabled;
                Undo.DestroyObjectImmediate(old);
            }

            var lg = Undo.AddComponent<LODGroup>(root);
            lg.size = size;
            lg.fadeMode = fadeMode;
            lg.animateCrossFading = animateCrossFading;
            lg.localReferencePoint = localReferencePoint;
            lg.enabled = wasEnabled;

            if (newLods != null && newLods.Length > 0)
                lg.SetLODs(NormalizeTransitions(newLods));

            // Mark LODGroup settings as modified so prefab-instance overrides
            // for size / fade / lods are persisted.
            if (PrefabUtility.IsPartOfPrefabInstance(lg))
                PrefabUtility.RecordPrefabInstancePropertyModifications(lg);

            return lg;
        }

        /// <summary>An object or component of a prefab instance that comes from the prefab (not added to the instance): it cannot be destroyed there.</summary>
        internal static bool OwnedByPrefab(Object target)
        {
            if (target == null || !PrefabUtility.IsPartOfPrefabInstance(target)) return false;
            if (target is GameObject go) return !PrefabUtility.IsAddedGameObjectOverride(go);
            return target is Component component && !PrefabUtility.IsAddedComponentOverride(component);
        }

        /// <summary>
        /// Takes a level's object out of the scene: destroyed with Undo, or, where it comes from a
        /// prefab and cannot be destroyed in the instance, switched off with Undo and named in the log.
        /// </summary>
        internal static void RemoveLevelObject(GameObject go)
        {
            if (go == null) return;
            if (!OwnedByPrefab(go)) { Undo.DestroyObjectImmediate(go); return; }
            Undo.RecordObject(go, "Turn Off LOD Object");
            go.SetActive(false);
            PrefabUtility.RecordPrefabInstancePropertyModifications(go);
            UvtLog.Warn($"[LOD] '{go.name}' comes from the prefab and stays in it, switched off: remove it in the prefab if it is no longer needed.");
        }

        /// <summary>
        /// Apply <paramref name="newLods"/> to <paramref name="lg"/> in-place,
        /// normalising transitions. Use when the LODGroup component doesn't
        /// need to be recreated (e.g. transition-only edits).
        /// </summary>
        internal static void ApplyLods(LODGroup lg, LOD[] newLods)
        {
            if (lg == null || newLods == null) return;
            Undo.RecordObject(lg, "Update LODs");
            lg.SetLODs(NormalizeTransitions(newLods));
            if (PrefabUtility.IsPartOfPrefabInstance(lg))
                PrefabUtility.RecordPrefabInstancePropertyModifications(lg);
        }

        /// <summary>
        /// Returns a LOD[] copy with strictly decreasing transition heights.
        /// Unity requires LOD[i].screenRelativeTransitionHeight &gt;
        /// LOD[i+1].screenRelativeTransitionHeight; out-of-order entries cause
        /// silent LOD flicker or the wrong mesh rendering. Preserves the
        /// first value and nudges later ones down when needed. Only the heights
        /// change: a level keeps its cross-fade width.
        /// </summary>
        internal static LOD[] NormalizeTransitions(LOD[] lods)
        {
            if (lods == null || lods.Length == 0) return lods;
            var copy = new LOD[lods.Length];
            System.Array.Copy(lods, copy, lods.Length);

            // Clamp the first into (0,1].
            if (copy[0].screenRelativeTransitionHeight <= 0f || copy[0].screenRelativeTransitionHeight > 1f)
                copy[0].screenRelativeTransitionHeight = Mathf.Clamp(copy[0].screenRelativeTransitionHeight, 0.01f, 1f);

            const float minStep = 0.001f;
            for (int i = 1; i < copy.Length; i++)
            {
                float prev = copy[i - 1].screenRelativeTransitionHeight;
                float h = copy[i].screenRelativeTransitionHeight;
                if (h >= prev - minStep)
                {
                    // Pull the current entry below the previous by at least
                    // minStep. Falling back to half of prev when the current
                    // value was absurd (>=prev) or missing.
                    h = h < prev - minStep ? h : Mathf.Max(prev * 0.5f, minStep);
                    copy[i].screenRelativeTransitionHeight = h;
                }
                // Clamp lower bound.
                if (copy[i].screenRelativeTransitionHeight < minStep)
                    copy[i].screenRelativeTransitionHeight = minStep;
            }
            return copy;
        }
        internal static List<(GameObject go, int lodIndex)> FindLodSiblings(GameObject go)
        {
            if (go == null) return null;
            if (!MeshNaming.HasLodSuffix(go.name))
                return FindNamedLodChildren(go.transform, null);
            // An invalid suffix cannot become an index in the LODGroup.
            if (!MeshNaming.TryParseLod(go.name, out string baseName, out _)) return null;
            return FindNamedLodChildren(go.transform.parent, baseName);
        }

        internal static bool HasAmbiguousLodChains(GameObject root)
        {
            if (root == null || MeshNaming.HasLodSuffix(root.name)) return false;
            var names = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < root.transform.childCount; ++i)
                if (MeshNaming.TryParseLod(root.transform.GetChild(i).name, out var name, out _)) names.Add(name);
            return names.Count > 1;
        }

        static List<(GameObject go, int lodIndex)> FindNamedLodChildren(Transform parent, string baseName)
        {
            if (parent == null) return null;
            var results = new List<(GameObject, int)>();
            string chain = baseName;
            for (int i = 0; i < parent.childCount; i++)
            {
                var child = parent.GetChild(i).gameObject;
                if (!MeshNaming.TryParseLod(child.name, out string childBase, out int lodIndex)) continue;
                if (baseName != null && !string.Equals(childBase, baseName, System.StringComparison.OrdinalIgnoreCase)) continue;
                if (chain != null && baseName == null && !string.Equals(childBase, chain, System.StringComparison.OrdinalIgnoreCase)) return null;
                chain = childBase;
                results.Add((child, lodIndex));
            }
            results.Sort((a, b) => a.Item2.CompareTo(b.Item2));
            return results.Count > 0 ? results : null;
        }

        internal static LODGroup CreateLodGroupStatic(List<(GameObject go, int lodIndex)> siblings)
            => LodHierarchy.CreateFromSiblings(siblings);

        internal static void NormalizeSingleLodTransitionForGeneration(List<LOD> lods, int startLod)
        {
            if (startLod != 1 || lods.Count != 1 ||
                !Mathf.Approximately(lods[0].screenRelativeTransitionHeight, 0.01f))
                return;

            var lod = lods[0];
            lod.screenRelativeTransitionHeight = 0.5f;
            lods[0] = lod;
        }

        /// <summary>
        /// The transition heights after <paramref name="added"/> levels are appended to a
        /// LODGroup. A LODGroup's last height is where the model is culled, so the last
        /// appended level takes <paramref name="cull"/>, the group's last height before the
        /// run; left at half the level before it, the model disappeared at that size (0.5 /
        /// 0.25 / 0.125: gone under an eighth of the screen). The level that was last becomes
        /// a switch between levels: at least half the height before it, or the new level
        /// shows only below the old cull. Levels in between halve. A single existing level is
        /// taken as given (<see cref="NormalizeSingleLodTransitionForGeneration"/> sets it).
        /// </summary>
        internal static float[] AppendedTransitions(float[] existing, float cull, int added)
        {
            int count = existing.Length;
            var heights = new float[count + Mathf.Max(0, added)];
            System.Array.Copy(existing, heights, count);
            if (added <= 0) return heights;
            if (count > 1) heights[count - 1] = Mathf.Max(existing[count - 1], existing[count - 2] * 0.5f);
            for (int i = count; i < heights.Length; i++)
                heights[i] = i == 0 ? 0.5f : heights[i - 1] * 0.5f;
            if (count > 0 && cull > 0) heights[heights.Length - 1] = Mathf.Min(heights[heights.Length - 1], cull);
            return heights;
        }

        /// <summary>
        /// <paramref name="lods"/> with an empty level after the last one, at the heights of <see cref="AppendedTransitions"/>:
        /// it ends where the model was hidden, or lower where that is half of the level before it or more, and the level that
        /// was last becomes a switch between levels.
        /// </summary>
        internal static LOD[] WithAddedLevel(LOD[] lods)
        {
            var levels = new List<LOD>(lods);
            float hidden = lods.Length > 0 ? lods[lods.Length - 1].screenRelativeTransitionHeight : 0f;
            NormalizeSingleLodTransitionForGeneration(levels, lods.Length);
            var heights = AppendedTransitions(levels.Select(lod => lod.screenRelativeTransitionHeight).ToArray(), hidden, 1);
            levels.Add(new LOD(0f, System.Array.Empty<Renderer>()));
            return AtHeights(levels, heights);
        }

        /// <summary>
        /// <paramref name="lods"/> without the level at <paramref name="index"/>, at the heights of
        /// <see cref="TransitionsAfterRemoval"/>: the model is hidden where it was.
        /// </summary>
        internal static LOD[] WithoutLevel(LOD[] lods, int index)
        {
            var heights = TransitionsAfterRemoval(lods.Select(lod => lod.screenRelativeTransitionHeight).ToArray(),
                lods.Select((_, i) => i != index).ToArray());
            return AtHeights(lods.Where((_, i) => i != index), heights);
        }

        static LOD[] AtHeights(IEnumerable<LOD> lods, float[] heights)
        {
            var levels = lods.ToArray();
            for (int i = 0; i < levels.Length; i++) levels[i].screenRelativeTransitionHeight = heights[i];
            return levels;
        }

        /// <summary>
        /// The transition heights of the levels kept when others are removed. When the last
        /// level goes, the last one kept takes its height: that was where the model is
        /// culled, and the kept level's own height was only a switch to the level removed.
        /// </summary>
        internal static float[] TransitionsAfterRemoval(float[] heights, bool[] kept)
        {
            var remaining = new List<float>();
            for (int i = 0; i < heights.Length; i++)
                if (kept[i]) remaining.Add(heights[i]);
            int last = heights.Length - 1;
            if (remaining.Count > 0 && last >= 0 && !kept[last])
                remaining[remaining.Count - 1] = Mathf.Min(remaining[remaining.Count - 1], heights[last]);
            return remaining.ToArray();
        }

        /// <summary>
        /// The loaded MeshFilters showing each of <paramref name="meshes"/>, found in one walk over them all; a mesh none
        /// shows is left out, and so are hidden don't-save objects (previews).
        /// </summary>
        internal static Dictionary<Mesh, List<MeshFilter>> FiltersShowing(ICollection<Mesh> meshes)
        {
            var showing = new Dictionary<Mesh, List<MeshFilter>>();
            if (meshes.Count == 0) return showing;
            foreach (var filter in Resources.FindObjectsOfTypeAll<MeshFilter>())
            {
                var mesh = filter.sharedMesh;
                if (mesh == null || !meshes.Contains(mesh) || (filter.hideFlags & HideFlags.DontSave) != 0) continue;
                if (!showing.TryGetValue(mesh, out var filters))
                {
                    filters = new List<MeshFilter>();
                    showing.Add(mesh, filters);
                }
                filters.Add(filter);
            }
            return showing;
        }

        /// <summary>Whether a loaded MeshFilter or SkinnedMeshRenderer other than <paramref name="except"/> shows <paramref name="mesh"/>.</summary>
        internal static bool IsMeshReferenced(Mesh mesh, Component except = null)
        {
            foreach (var (user, shown) in LoadedMeshUsers())
                if (user != except && shown == mesh) return true;
            return false;
        }

        /// <summary>Every loaded MeshFilter and SkinnedMeshRenderer with the mesh it shows (null for none); a question about
        /// many meshes asks <see cref="MeshUsers"/>, which walks them once.</summary>
        internal static IEnumerable<(Component user, Mesh mesh)> LoadedMeshUsers()
        {
            foreach (var filter in Resources.FindObjectsOfTypeAll<MeshFilter>()) yield return (filter, filter.sharedMesh);
            foreach (var renderer in Resources.FindObjectsOfTypeAll<SkinnedMeshRenderer>()) yield return (renderer, renderer.sharedMesh);
        }

        /// <summary>
        /// After generated LODs were written into the FBX and it was reimported: every LOD slot
        /// holding a generated scene object takes the imported renderer of the same name under
        /// the group instead (transitions kept), and those generated objects are destroyed. A
        /// generated object with no imported counterpart (the scene object is not an instance
        /// of the model, or its file is rebuilt later) or several keeps its slot. Returns the
        /// renderers adopted.
        /// </summary>
        internal static int AdoptImportedLods(UvToolContext ctx)
        {
            if (ctx?.LodGroup == null || ctx.GeneratedLodObjects.Count == 0) return 0;
            var generated = new HashSet<GameObject>();
            foreach (var go in ctx.GeneratedLodObjects)
                if (go != null) generated.Add(go);
            // Counterparts by name; a name more than one imported renderer carries is ambiguous.
            var imported = new Dictionary<string, Renderer>();
            var ambiguous = new HashSet<string>();
            foreach (var r in ctx.LodGroup.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || generated.Contains(r.gameObject)) continue;
                if (imported.ContainsKey(r.name)) ambiguous.Add(r.name);
                else imported[r.name] = r;
            }

            var lods = ctx.LodGroup.GetLODs();
            int adopted = 0;
            var replaced = new HashSet<GameObject>();
            foreach (var lod in lods)
            {
                if (lod.renderers == null) continue;
                for (int i = 0; i < lod.renderers.Length; i++)
                {
                    var r = lod.renderers[i];
                    if (r == null || !generated.Contains(r.gameObject)) continue;
                    // The save names the level's node after its mesh: a level of the object holding the
                    // group is named after that object instead (LodPipelineOps.LevelObjectName).
                    string key = CounterpartName(r, imported);
                    if (!imported.TryGetValue(key, out var written) || ambiguous.Contains(key))
                    {
                        UvtLog.Warn(ambiguous.Contains(key)
                            ? $"[LOD] Several imported renderers under '{ctx.LodGroup.name}' are named '{key}'; its generated LOD object stays."
                            : $"[LOD] '{r.name}' has no imported counterpart under '{ctx.LodGroup.name}'; its generated LOD object stays.");
                        continue;
                    }
                    lod.renderers[i] = written;
                    KeepMaterials(r, written);
                    Reactivate(written.gameObject);
                    replaced.Add(r.gameObject);
                    adopted++;
                }
            }
            if (adopted == 0) return 0;
            int undoGroup = Undo.GetCurrentGroup();
            Undo.RecordObject(ctx.LodGroup, "Adopt Written LODs");
            ctx.LodGroup.SetLODs(lods);
            ctx.LodGroup.RecalculateBounds();
            if (PrefabUtility.IsPartOfPrefabInstance(ctx.LodGroup))
                PrefabUtility.RecordPrefabInstancePropertyModifications(ctx.LodGroup);
            // Only the objects no slot holds any more go; the rest stay generated.
            foreach (var lod in lods)
                foreach (var r in lod.renderers ?? System.Array.Empty<Renderer>())
                    if (r != null) replaced.Remove(r.gameObject);
            DestroyGeneratedLodObjects(ctx, replaced);
            ctx.GeneratedLodObjects.RemoveAll(replaced.Contains);
            Undo.CollapseUndoOperations(undoGroup);
            return adopted;
        }

        // The name of a generated level's imported renderer: its own name, else its mesh's (the node's name).
        static string CounterpartName(Renderer generated, Dictionary<string, Renderer> imported)
        {
            if (imported.ContainsKey(generated.name)) return generated.name;
            var filter = generated.GetComponent<MeshFilter>();
            string meshName = filter != null && filter.sharedMesh != null ? filter.sharedMesh.name : null;
            return !string.IsNullOrEmpty(meshName) && imported.ContainsKey(meshName) ? meshName : generated.name;
        }

        // A level object switched off by RemoveLevelObject (a prefab's, kept in the instance) shows again
        // once its imported node takes the slot back: the override would survive the reimport.
        static void Reactivate(GameObject go)
        {
            if (go.activeSelf) return;
            Undo.RecordObject(go, "Adopt Written LODs");
            go.SetActive(true);
            if (PrefabUtility.IsPartOfPrefabInstance(go))
                PrefabUtility.RecordPrefabInstancePropertyModifications(go);
        }

        // The imported renderer shows what the generated one did: materials the import does not
        // give it (material import off, or a slot the save could not map) stay as an override.
        static void KeepMaterials(Renderer generated, Renderer imported)
        {
            // Not a visible preview's material: the imported renderer has no backup to restore it from.
            var materials = PreviewMaterials.Original(generated, forAssetWrite: true);
            if (materials.SequenceEqual(imported.sharedMaterials)) return;
            Undo.RecordObject(imported, "Adopt Written LODs");
            imported.sharedMaterials = materials;
            if (PrefabUtility.IsPartOfPrefabInstance(imported))
                PrefabUtility.RecordPrefabInstancePropertyModifications(imported);
        }

        internal static void ClearGeneratedLods(UvToolContext ctx)
        {
            if (ctx.GeneratedLodObjects.Count == 0) return;
            int undoGroup = Undo.GetCurrentGroup();
            RemoveGeneratedLodSlots(ctx);
            DestroyGeneratedLodObjects(ctx);
            Undo.CollapseUndoOperations(undoGroup);
            ctx.GeneratedLodObjects.Clear();
            if (ctx.LodGroup != null) ctx.Refresh(ctx.LodGroup);
        }

        /// <summary>
        /// Before a run makes levels again: <paramref name="objects"/>, generated ones, leave the group, which keeps
        /// <paramref name="kept"/> (their slots empty), and are destroyed. The context is not read again: the source's
        /// entries stay with their edited working channels, which also key the already validated preflight data.
        /// </summary>
        internal static void TakeOutGenerated(UvToolContext ctx, HashSet<GameObject> objects, LOD[] kept)
        {
            Undo.RecordObject(ctx.LodGroup, "Clear Generated LODs");
            ctx.LodGroup.SetLODs(kept);
            if (PrefabUtility.IsPartOfPrefabInstance(ctx.LodGroup))
                PrefabUtility.RecordPrefabInstancePropertyModifications(ctx.LodGroup);
            // The run may take this component away next (Rebuild): its levels are on the Undo stack before that.
            Undo.FlushUndoRecordObjects();
            DestroyGeneratedLodObjects(ctx, objects);
            ctx.GeneratedLodObjects.RemoveAll(go => go == null || objects.Contains(go));
            ctx.MeshEntries.RemoveAll(entry => entry.renderer == null);
            ctx.ClearAllCaches();
        }

        static void RemoveGeneratedLodSlots(UvToolContext ctx)
        {
            if (ctx.LodGroup == null) return;
            var generatedSet = new HashSet<GameObject>();
            foreach (var go in ctx.GeneratedLodObjects)
                if (go != null) generatedSet.Add(go);
            if (generatedSet.Count == 0) return;
            var lods = ctx.LodGroup.GetLODs();
            var heights = new float[lods.Length];
            var kept = new bool[lods.Length];
            var remaining = new List<Renderer>[lods.Length];
            for (int i = 0; i < lods.Length; i++)
            {
                heights[i] = lods[i].screenRelativeTransitionHeight;
                remaining[i] = RemainingLodRenderers(lods[i], generatedSet);
                kept[i] = remaining[i].Count > 0;
            }
            // The last level's height is where the model is culled: it stays with the group.
            var keptHeights = TransitionsAfterRemoval(heights, kept);
            var cleanedLods = new List<LOD>();
            for (int i = 0; i < lods.Length; i++)
                if (kept[i])
                    cleanedLods.Add(new LOD(keptHeights[cleanedLods.Count], remaining[i].ToArray()) { fadeTransitionWidth = lods[i].fadeTransitionWidth });
            Undo.RecordObject(ctx.LodGroup, "Clear Generated LODs");
            ctx.LodGroup.SetLODs(cleanedLods.ToArray());
            if (PrefabUtility.IsPartOfPrefabInstance(ctx.LodGroup))
                PrefabUtility.RecordPrefabInstancePropertyModifications(ctx.LodGroup);
        }

        static List<Renderer> RemainingLodRenderers(LOD lod, HashSet<GameObject> generatedSet)
        {
            var remaining = new List<Renderer>();
            if (lod.renderers == null) return remaining;
            foreach (var renderer in lod.renderers)
                if (renderer != null && !generatedSet.Contains(renderer.gameObject)) remaining.Add(renderer);
            return remaining;
        }

        /// <summary>
        /// The mesh a run made for a generated object, in no file: the one noted for it, or the one the object shows where
        /// that is gone (an Undo of a remake took the remade mesh away and brought the one before back). Null for an object
        /// no run made and once its mesh is in a file.
        /// </summary>
        internal static Mesh GeneratedMesh(UvToolContext ctx, GameObject go)
        {
            if (!ctx.GeneratedLodMeshes.TryGetValue(go, out var mesh)) return null;
            if (!mesh && go && go.TryGetComponent(out MeshFilter filter)) mesh = filter.sharedMesh;
            return mesh && !EditorUtility.IsPersistent(mesh) ? mesh : null;
        }

        static void DestroyGeneratedLodObjects(UvToolContext ctx) => DestroyGeneratedLodObjects(ctx, ctx.GeneratedLodObjects);

        static void DestroyGeneratedLodObjects(UvToolContext ctx, IEnumerable<GameObject> objects)
        {
            var ownedMeshes = new HashSet<Mesh>();
            foreach (var go in objects)
            {
                var made = GeneratedMesh(ctx, go);
                if (made != null) ownedMeshes.Add(made);
                ctx.GeneratedLodMeshes.Remove(go);
                RemoveLevelObject(go);
            }
            DestroyUnshown(ownedMeshes);
        }

        /// <summary>
        /// Takes away those of <paramref name="meshes"/> that no loaded object shows, through Undo: an Undo of the step
        /// brings them back on their renderers. The loaded objects are gone through once, however many meshes there are.
        /// </summary>
        internal static void DestroyUnshown(IReadOnlyCollection<Mesh> meshes)
        {
            if (meshes.Count == 0) return;
            var shown = new HashSet<Mesh>(LoadedMeshUsers().Select(user => user.mesh));
            foreach (var mesh in meshes)
                if (!shown.Contains(mesh)) Undo.DestroyObjectImmediate(mesh);
        }
    }
}
