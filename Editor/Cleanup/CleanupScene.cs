// CleanupScene: the hierarchy checks of the Cleanup tab and their fixes, apart from the tab:
// LOD objects the LODGroup does not use, a LODGroup the _LOD{n} names would rebuild otherwise,
// a LOD0 without its suffix, a mesh on the root, a collision mesh without a collider, and names
// with a suffix or characters that do not belong.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class CleanupScene
    {
        internal struct Issue
        {
            public enum Kind { OrphanedLod, LodGroupMismatch, MissingLod0Suffix, RootHasMesh, MissingCollider, InvalidRootName, InvalidChars }
            public Kind kind;
            public GameObject gameObject;
            public string description;
        }

        /// <summary>
        /// Appends the hierarchy issues of the model under <paramref name="root"/>. Without a
        /// <paramref name="lodGroup"/> there are no LODs to check: the collider and the names are.
        /// </summary>
        internal static void Scan(Transform root, LODGroup lodGroup, List<Issue> issues)
        {
            // Without a LODGroup there are no LODs to check: the collider and the names are.
            bool hasLodGroup = lodGroup != null;

            // Build set of GameObjects referenced by LODGroup
            var referenced = new HashSet<GameObject>();
            var lods = hasLodGroup ? lodGroup.GetLODs() : Array.Empty<LOD>();
            foreach (var lod in lods)
            {
                if (lod.renderers == null) continue;
                foreach (var r in lod.renderers)
                    if (r != null) referenced.Add(r.gameObject);
            }

            // Gather collision object names to exclude from orphan check
            var colObjects = MeshHygieneUtility.FindCollisionObjects(root);
            var colSet = new HashSet<GameObject>(colObjects);

            // Try to get FBX prefab children for comparison
            HashSet<string> prefabChildNames = null;
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                var prefabSource = PrefabUtility.GetCorrespondingObjectFromSource(r.gameObject);
                if (prefabSource != null && prefabSource.transform.parent != null)
                {
                    var prefabRoot = prefabSource.transform.root;
                    prefabChildNames = new HashSet<string>();
                    for (int i = 0; i < prefabRoot.childCount; i++)
                        prefabChildNames.Add(prefabRoot.GetChild(i).name);
                    break;
                }
            }

            // Check for orphaned LOD objects
            for (int i = 0; hasLodGroup && i < root.childCount; i++)
            {
                var child = root.GetChild(i);
                if (colSet.Contains(child.gameObject)) continue;
                if (referenced.Contains(child.gameObject)) continue;

                // Must have a Renderer to be considered orphaned LOD
                if (child.GetComponent<Renderer>() == null) continue;

                // Check if name has LOD suffix
                bool hasLodSuffix = MeshNaming.HasLodSuffix(child.name);

                // If prefab available, check if this child doesn't exist in prefab
                bool orphanedFromPrefab = prefabChildNames != null && !prefabChildNames.Contains(child.name);

                if (hasLodSuffix || orphanedFromPrefab)
                {
                    issues.Add(new Issue
                    {
                        kind = Issue.Kind.OrphanedLod,
                        gameObject = child.gameObject,
                        description = $"{child.name}: not referenced by LODGroup" +
                            (orphanedFromPrefab ? " (not in FBX prefab)" : "")
                    });
                }
            }

            // Check if LODGroup can be rebuilt from hierarchy naming
            var lodChildren = new Dictionary<int, List<Renderer>>();
            for (int i = 0; hasLodGroup && i < root.childCount; i++)
            {
                var child = root.GetChild(i);
                if (colSet.Contains(child.gameObject)) continue;

                if (!MeshHygieneUtility.TryParseLodIndex(child.name, out int lodIdx)) continue;
                var r = child.GetComponent<Renderer>();
                if (r == null) continue;

                if (!lodChildren.ContainsKey(lodIdx))
                    lodChildren[lodIdx] = new List<Renderer>();
                lodChildren[lodIdx].Add(r);
            }

            if (lodChildren.Count > 0)
            {
                // Compare with current LODGroup
                bool mismatch = false;
                if (lodChildren.Count != lods.Length)
                    mismatch = true;
                else
                {
                    foreach (var kvp in lodChildren)
                    {
                        if (kvp.Key >= lods.Length) { mismatch = true; break; }
                        var lodRenderers = lods[kvp.Key].renderers;
                        if (lodRenderers == null) { mismatch = true; break; }
                        var currentSet = new HashSet<Renderer>(lodRenderers.Where(r => r != null));
                        foreach (var r in kvp.Value)
                        {
                            if (!currentSet.Contains(r)) { mismatch = true; break; }
                        }
                        if (mismatch) break;
                    }
                }

                if (mismatch)
                {
                    issues.Add(new Issue
                    {
                        kind = Issue.Kind.LodGroupMismatch,
                        gameObject = lodGroup.gameObject,
                        description = $"LODGroup can be rebuilt from hierarchy ({lodChildren.Count} LOD level(s) detected)"
                    });
                }
            }

            // Check for LOD0 renderers without _LOD0 suffix
            // (only if other LODs exist with _LOD1, _LOD2 etc.)
            if (lodChildren.Count > 0)
            {
                var currentLods = lodGroup.GetLODs();
                if (currentLods.Length > 1 && currentLods[0].renderers != null)
                {
                    foreach (var r in currentLods[0].renderers)
                    {
                        if (r == null) continue;
                        bool hasLodSuffix = MeshNaming.HasLodSuffix(r.name);
                        if (!hasLodSuffix)
                        {
                            issues.Add(new Issue
                            {
                                kind = Issue.Kind.MissingLod0Suffix,
                                gameObject = r.gameObject,
                                description = $"{r.name}: LOD0 renderer missing _LOD0 suffix"
                            });
                        }
                    }
                }
            }

            // Check if root has MeshFilter (should be empty pivot)
            var rootMf = root.GetComponent<MeshFilter>();
            var rootSmr = root.GetComponent<SkinnedMeshRenderer>();
            bool rootHasRenderableMesh =
                (rootMf != null && rootMf.sharedMesh != null) ||
                (rootSmr != null && rootSmr.sharedMesh != null);
            if (hasLodGroup && rootHasRenderableMesh && !LodHierarchy.RootRendererIsLod0(root.gameObject, lods))
            {
                issues.Add(new Issue
                {
                    kind = Issue.Kind.RootHasMesh,
                    gameObject = root.gameObject,
                    description = $"{root.name}: root has mesh — should be empty pivot with LODGroup only"
                });
            }

            // Check if collision mesh exists but neither the root nor a collision node has a
            // collider (a collision node off the root's placement carries its own, and so does a hull)
            if (colObjects.Count > 0 && !LodHierarchy.HasCollisionCollider(root.gameObject))
            {
                issues.Add(new Issue
                {
                    kind = Issue.Kind.MissingCollider,
                    gameObject = root.gameObject,
                    description = $"{root.name}: has collision mesh but no collider"
                });
            }

            // Check if root name has _LOD/_COL/_Collider suffix (should be clean base name)
            if (hasLodGroup && MeshHygieneUtility.HasLodOrColSuffix(root.name))
            {
                issues.Add(new Issue
                {
                    kind = Issue.Kind.InvalidRootName,
                    gameObject = root.gameObject,
                    description = $"{root.name}: root name has LOD/COL suffix — should be base name"
                });
            }

            // Check root + direct children for invalid characters (dots, cyrillic, etc.)
            if (MeshHygieneUtility.HasInvalidChars(root.name))
            {
                issues.Add(new Issue
                {
                    kind = Issue.Kind.InvalidChars,
                    gameObject = root.gameObject,
                    description = $"{root.name}: name contains invalid characters (dots, cyrillic, etc.)"
                });
            }
            for (int i = 0; i < root.childCount; i++)
            {
                var child = root.GetChild(i);
                if (MeshHygieneUtility.HasInvalidChars(child.name))
                {
                    issues.Add(new Issue
                    {
                        kind = Issue.Kind.InvalidChars,
                        gameObject = child.gameObject,
                        description = $"{child.name}: name contains invalid characters"
                    });
                }
            }        }

        /// <summary>Whether <paramref name="lodGroup"/> holds, level by level, the renderers its children's _LOD{n} names give it.</summary>
        internal static bool LodsMatchNames(LODGroup lodGroup)
        {
            if (lodGroup == null) return true;
            var byName = LodHierarchy.CollectByName(lodGroup.transform, false);
            var lods = lodGroup.GetLODs();
            int levels = byName.Count == 0 ? 0 : byName.Keys.Max() + 1;
            int used = lods.Length;
            while (used > 0 && (lods[used - 1].renderers == null || lods[used - 1].renderers.All(r => r == null))) used--;
            if (levels != used) return false;
            for (int i = 0; i < levels; i++)
            {
                var expected = byName.TryGetValue(i, out var list) ? new HashSet<Renderer>(list) : new HashSet<Renderer>();
                var actual = new HashSet<Renderer>((lods[i].renderers ?? Array.Empty<Renderer>()).Where(r => r != null));
                if (!expected.SetEquals(actual)) return false;
            }
            return true;
        }

        /// <summary>Whether <paramref name="lodGroup"/> shows a renderer on <paramref name="go"/> or under it.</summary>
        internal static bool UsedBy(LODGroup lodGroup, GameObject go)
        {
            if (lodGroup == null || go == null) return false;
            return lodGroup.GetLODs().SelectMany(lod => lod.renderers ?? Array.Empty<Renderer>())
                .Any(renderer => renderer != null && renderer.transform.IsChildOf(go.transform));
        }

        /// <summary>
        /// The scene fixes on the objects <paramref name="map"/> gives for the issues' (the scene's own, or a
        /// prefab's loaded contents'); an issue whose object has no counterpart there is left. True when anything changed.
        /// </summary>
        internal static bool Fix(List<Issue> sceneIssues, Func<GameObject, GameObject> map, LODGroup lodGroup)
        {
            var at = new SceneFixTargets(sceneIssues, map);
            bool changed = false;
            changed |= Rename(at.Of(Issue.Kind.InvalidChars), MeshHygieneUtility.SanitizeName, "Sanitize Name", "Sanitized");
            changed |= Rename(at.Of(Issue.Kind.InvalidRootName), MeshNaming.GroupKey, "Strip Root Suffix", "Cleaned root name");
            changed |= RemoveOrphans(at.Pairs(Issue.Kind.OrphanedLod), lodGroup);
            var movedRoots = MoveRootMeshes(at.Of(Issue.Kind.RootHasMesh), lodGroup);
            changed |= movedRoots.Count > 0;
            changed |= AddLod0Suffixes(at.Of(Issue.Kind.MissingLod0Suffix).Where(go => !movedRoots.Contains(go)));

            // The scan compared the instance's LODGroup with the instance's names; the level written to may
            // already match its own (the instance renamed or overrode it): its authored transitions stay then.
            bool needsRebuild = movedRoots.Count > 0 ||
                                sceneIssues.Any(i => i.kind == Issue.Kind.LodGroupMismatch) && !LodsMatchNames(lodGroup);
            if (needsRebuild && lodGroup != null)
            {
                RebuildLodGroupFromHierarchy(lodGroup);
                changed = true;
            }

            foreach (var go in at.Of(Issue.Kind.MissingCollider))
            {
                LodHierarchy.AddColliderFromCollisionMesh(go);
                changed = true;
            }
            return changed;
        }

        /// <summary>The objects of the level written to that the scan's issues of a kind name; an issue whose object is not there is left with a warning.</summary>
        sealed class SceneFixTargets
        {
            readonly List<Issue> issues;
            readonly Func<GameObject, GameObject> map;

            internal SceneFixTargets(List<Issue> issues, Func<GameObject, GameObject> map) { this.issues = issues; this.map = map; }

            internal List<GameObject> Of(Issue.Kind kind) => issues.Where(i => i.kind == kind && i.gameObject != null)
                .Select(Mapped).Where(go => go != null).ToList();

            /// <summary>Each object the scan named with the one it maps to at the level written to.</summary>
            internal List<KeyValuePair<GameObject, GameObject>> Pairs(Issue.Kind kind) => issues.Where(i => i.kind == kind && i.gameObject != null)
                .Select(i => new KeyValuePair<GameObject, GameObject>(i.gameObject, Mapped(i))).Where(p => p.Value != null).ToList();

            GameObject Mapped(Issue issue)
            {
                var go = map(issue.gameObject);
                if (go == null) UvtLog.Warn($"[Cleanup] '{issue.gameObject.name}' is not in the level Fix Scene writes to (the instance added it): left as it is.");
                return go;
            }
        }

        /// <summary>Names each object as <paramref name="rename"/> gives it from its own name (the level written to's, not the scan's).</summary>
        static bool Rename(IEnumerable<GameObject> targets, Func<string, string> rename, string undoLabel, string logWord)
        {
            bool changed = false;
            foreach (var go in targets)
            {
                string renamed = rename(go.name);
                if (string.IsNullOrEmpty(renamed) || renamed == go.name) continue;
                Undo.RecordObject(go, undoLabel);
                UvtLog.Info($"{logWord}: {go.name} → {renamed}");
                go.name = renamed;
                changed = true;
            }
            return changed;
        }

        /// <summary>
        /// Why an object the scan found orphaned on the instance is not one at the level written to, or null when it is:
        /// the scan's own exclusions (a collision node by name, a renderer of the LODGroup) are judged again on the
        /// object there, whose name the instance may have overridden.
        /// </summary>
        internal static string OrphanKeptBecause(LODGroup lodGroup, GameObject scanned, GameObject go)
        {
            if (go == null) return null;
            if (MeshNaming.IsCollision(go.name)) return "is a collision node";
            if (go.GetComponent<Renderer>() == null) return "has no renderer";
            // The scan finds orphans only under a LODGroup: a level without one (the instance added it) has none.
            if (lodGroup == null) return "has no LODGroup over it";
            if (UsedBy(lodGroup, go)) return "is used by the LODGroup";
            // Without a LOD suffix the scan calls a child orphaned only when the prefab it comes from has no child of
            // its name. At another level than the one scanned the object is that prefab's own child: it is kept.
            if (go != scanned && !MeshNaming.HasLodSuffix(go.name)) return "is the prefab's own child with no LOD suffix";
            return null;
        }

        /// <summary>
        /// Removes the orphans. The scan read the instance's LODGroup; the level written to may use the object (an
        /// instance whose LODGroup override left a renderer out): what that level's LODGroup holds is kept.
        /// </summary>
        static bool RemoveOrphans(IEnumerable<KeyValuePair<GameObject, GameObject>> targets, LODGroup lodGroup)
        {
            bool changed = false;
            foreach (var pair in targets)
            {
                var go = pair.Value;
                string keptBecause = OrphanKeptBecause(lodGroup, pair.Key, go);
                if (keptBecause != null)
                {
                    UvtLog.Warn($"[Cleanup] '{go.name}' {keptBecause} at the level Fix Scene writes to: kept (only the instance's override made it look orphaned).");
                    continue;
                }
                UvtLog.Info($"Removed orphaned object: {go.name}");
                EditTargetWrite.Destroy(go);
                changed = true;
            }
            return changed;
        }

        /// <summary>Moves each root's mesh to an LOD0 child (restructures the hierarchy); returns the roots moved.</summary>
        internal static HashSet<GameObject> MoveRootMeshes(IEnumerable<GameObject> targets, LODGroup lodGroup)
        {
            var moved = new HashSet<GameObject>();
            if (lodGroup == null) return moved;
            foreach (var go in targets)
            {
                if (LodHierarchy.RootRendererIsLod0(go, lodGroup.GetLODs()))
                {
                    UvtLog.Info($"Skipped root mesh move for '{go.name}': root renderer is already used as LOD0.");
                    continue;
                }
                // The instance may hold a root mesh its prefab does not (an added override): the level
                // written to has nothing to move then, and its LODGroup is not rebuilt for it.
                var rootMf = go.GetComponent<MeshFilter>();
                if (rootMf == null || rootMf.sharedMesh == null)
                {
                    UvtLog.Warn($"Skipped root mesh move for '{go.name}': the level written to has no mesh on its root.");
                    continue;
                }
                int lodCount = LodHierarchy.MoveRootMeshToChild(go);
                UvtLog.Info($"Moved root mesh to child, sorted {lodCount} LOD(s) by polycount.");
                moved.Add(go);
            }
            return moved;
        }

        /// <summary>
        /// Adds _LOD0 to each renderer's name. The scan read the instance's name: the level written to may already
        /// carry the suffix (the instance overrides its name), and it is never added twice.
        /// </summary>
        static bool AddLod0Suffixes(IEnumerable<GameObject> targets)
        {
            bool changed = false;
            foreach (var go in targets)
            {
                // A root whose mesh was moved has no renderer left: its new child is already _LOD0.
                if (go.GetComponent<MeshRenderer>() == null && go.GetComponent<SkinnedMeshRenderer>() == null) continue;
                if (MeshHygieneUtility.HasLodOrColSuffix(go.name))
                {
                    UvtLog.Warn($"[Cleanup] '{go.name}' already has its suffix in the level Fix Scene writes to: only the instance's name override lacks it.");
                    continue;
                }
                string newName = go.name + "_LOD0";
                Undo.RecordObject(go, "Add _LOD0 Suffix");
                UvtLog.Info($"Renamed: {go.name} → {newName}");
                go.name = newName;
                changed = true;
            }
            return changed;
        }

        // Direct children named _LOD{n}: one slot per index up to the highest (gaps stay
        // empty), the distances kept while the level count is the same, else each half of the one before.
        static void RebuildLodGroupFromHierarchy(LODGroup lodGroup)
        {
            int levels = LodHierarchy.RebuildFromNames(lodGroup, recursive: false, keepEmptySlots: true, LodHierarchy.Transitions.Halving, keepDistances: true);
            if (levels > 0) UvtLog.Info($"Rebuilt LODGroup with {levels} LOD level(s).");
        }
    }
}
