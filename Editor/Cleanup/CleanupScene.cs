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
        internal struct Issue : ICleanupFinding
        {
            public enum Kind { OrphanedLod, LodGroupMismatch, MissingLod0Suffix, RootHasMesh, MissingCollider, InvalidRootName, InvalidChars }
            public Kind kind;
            public GameObject gameObject;
            public string description;
            /// <summary>What Fix does about it; null when no fix exists (<see cref="ICleanupFinding.Repair"/>).</summary>
            public string repair;

            public string Description => description;
            public string Key => kind + ":" + CleanupFindings.KeyOf(gameObject);
            public string Repair => repair;
            public bool LeftOut { get; set; }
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

            // The children the prefab has at this very place: the object with the LODGroup is not always the prefab's root.
            // Null when it is no part of a prefab: there is nothing to compare its children with.
            var inPrefab = PrefabUtility.GetCorrespondingObjectFromSource(root);
            var prefabChildNames = inPrefab != null ? new HashSet<string>(inPrefab.Cast<Transform>().Select(child => child.name)) : null;

            // The parts the LODGroup shows: only a further LOD of one of those is a leftover.
            var shownParts = LodHierarchy.PartsShown(lodGroup);

            // The levels as the _LOD names would fill them. What the LODGroup shows without a number in its name, the
            // root's own mesh as LOD0 among it, belongs to the level it is in (LodHierarchy.LevelsByName).
            var byNames = LodHierarchy.LevelsByName(lodGroup, false);

            // Check for orphaned LOD objects
            for (int i = 0; hasLodGroup && i < root.childCount; i++)
            {
                var child = root.GetChild(i);
                if (colSet.Contains(child.gameObject)) continue;
                if (referenced.Contains(child.gameObject)) continue;

                // Must have a Renderer to be considered orphaned LOD
                var childRenderer = child.GetComponent<Renderer>();
                if (childRenderer == null) continue;

                // Check if name has LOD suffix
                bool hasLodSuffix = MeshNaming.HasLodSuffix(child.name);

                // If prefab available, check if this child doesn't exist in prefab
                bool orphanedFromPrefab = prefabChildNames != null && !prefabChildNames.Contains(child.name) && !IsChildOf(inPrefab, child);

                if (hasLodSuffix || orphanedFromPrefab)
                {
                    bool drawn = childRenderer.enabled && child.gameObject.activeInHierarchy;
                    // A part the LODGroup shows nothing of was left out of it on purpose (a LODGroup made by the names leaves
                    // out a part with fewer LODs) or forgotten: this may be all there is of it, so Fix never deletes it.
                    bool leftover = orphanedFromPrefab || shownParts.Contains(LodHierarchy.PartOf(child, root));
                    // Deleting is the user's word: such a line starts without its tick.
                    bool placed = leftover && IsMissingLod(child, root, referenced) && byNames.Values.Any(level => level.Contains(childRenderer));
                    string deletes = (placed ? "puts it into its level with the LODGroup's own line, and " : "") + "deletes it only with a tick here";
                    issues.Add(new Issue
                    {
                        kind = Issue.Kind.OrphanedLod,
                        gameObject = child.gameObject,
                        description = $"{child.name}: in no level of the LODGroup, " +
                            (drawn ? "so it is drawn at every distance" : "and turned off") +
                            (orphanedFromPrefab ? " (the prefab has no such object)" : ""),
                        repair = leftover ? deletes : null,
                        LeftOut = leftover,
                    });
                }
            }

            // Whether the _LOD names would fill the levels otherwise.
            if (byNames.Count > 0 && !Matches(lods, byNames))
            {
                issues.Add(new Issue
                {
                    kind = Issue.Kind.LodGroupMismatch,
                    gameObject = lodGroup.gameObject,
                    description = $"{lodGroup.name}: the LODGroup's levels are not what the _LOD names say ({LevelCount(byNames.Count)} by the names)",
                    repair = byNames.Count == lods.Length
                        ? "fills the levels by the names, the distances stay"
                        : "fills the levels by the names and sets new distances",
                });
            }

            // LOD0 without the _LOD0 suffix beside other levels that have theirs. Not the root: its name is the whole
            // model's, and its own mesh as LOD0 is a layout of its own.
            if (byNames.Count > 0 && lods.Length > 1 && lods[0].renderers != null)
            {
                foreach (var r in lods[0].renderers)
                {
                    if (r == null || r.transform == root || MeshNaming.HasLodSuffix(r.name)) continue;
                    issues.Add(new Issue
                    {
                        kind = Issue.Kind.MissingLod0Suffix,
                        gameObject = r.gameObject,
                        description = $"{r.name}: in LOD0 without _LOD0 in its name",
                        repair = $"renames it to {r.name}_LOD0",
                    });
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
                    description = $"{root.name}: the object with the LODGroup draws a mesh itself, which no level hides",
                    // Only a MeshFilter's mesh can move: a skinned one belongs to its bones.
                    repair = rootMf != null && rootMf.sharedMesh != null ? "moves the mesh to a new child with _LOD0 in its name, shown at LOD0 alone, and fills the levels by the names" : null,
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
                    description = $"{root.name}: has a collision mesh and no collider",
                    repair = "adds a MeshCollider",
                });
            }

            // Check if root name has _LOD/_COL/_Collider suffix (should be clean base name)
            if (hasLodGroup && MeshHygieneUtility.HasLodOrColSuffix(root.name))
            {
                string baseName = MeshNaming.GroupKey(root.name);
                issues.Add(new Issue
                {
                    kind = Issue.Kind.InvalidRootName,
                    gameObject = root.gameObject,
                    description = $"{root.name}: the whole model has the name of one level or of a collision mesh",
                    repair = string.IsNullOrEmpty(baseName) || baseName == root.name ? null : $"renames it to {baseName}",
                });
            }

            // Check root + direct children for characters an FBX node or an asset file may not keep
            CheckName(root.gameObject, issues);
            for (int i = 0; i < root.childCount; i++) CheckName(root.GetChild(i).gameObject, issues);
        }

        // Whether the prefab has the child, under whatever name: the scene may have given it another one, and so does this
        // row's own fix of a name.
        static bool IsChildOf(Transform inPrefab, Transform child)
        {
            var source = PrefabUtility.GetCorrespondingObjectFromSource(child);
            return source != null && source.parent == inPrefab;
        }

        // An object in no level that is a LOD of its part the LODGroup shows no mesh for (one without a number is LOD0): the
        // LODGroup's own line puts it into its level, so deleting it waits for the user's tick.
        static bool IsMissingLod(Transform child, Transform root, HashSet<GameObject> referenced)
        {
            int level = MeshNaming.LodIndex(child.name);
            var part = LodHierarchy.PartOf(child, root);
            return level >= 0 && !referenced.Any(go => Mathf.Max(0, MeshNaming.LodIndex(go.name)) == level
                && LodHierarchy.SamePart.Equals(LodHierarchy.PartOf(go.transform, root), part));
        }

        static void CheckName(GameObject go, List<Issue> issues)
        {
            if (!MeshHygieneUtility.HasInvalidChars(WithoutCopyNumber(go.name))) return;
            issues.Add(new Issue
            {
                kind = Issue.Kind.InvalidChars,
                gameObject = go,
                description = $"{go.name}: the name has characters other than A–Z, a–z, 0–9 and _",
                repair = $"renames it to {MeshHygieneUtility.SanitizeNodeName(go.name)}",
            });
        }

        /// <summary>
        /// The name without the number Unity gives a copy ("Crate (1)" → "Crate"): every second object placed in a scene
        /// has one, and it is no fault of the model.
        /// </summary>
        internal static string WithoutCopyNumber(string name)
        {
            if (string.IsNullOrEmpty(name) || name[name.Length - 1] != ')') return name;
            int open = name.LastIndexOf(" (", StringComparison.Ordinal);
            if (open <= 0 || open + 2 >= name.Length - 1) return name;
            for (int i = open + 2; i < name.Length - 1; i++)
                if (name[i] < '0' || name[i] > '9') return name;
            return name.Substring(0, open);
        }

        static string LevelCount(int levels) => levels == 1 ? "1 level" : levels + " levels";

        /// <summary>
        /// Whether <paramref name="lodGroup"/> holds, level by level, the renderers the _LOD{n} names of its children give it
        /// and nothing more than belongs there (<see cref="LodHierarchy.LevelsByName"/>); true when nothing is named.
        /// </summary>
        internal static bool LodsMatchNames(LODGroup lodGroup)
        {
            if (lodGroup == null) return true;
            var byNames = LodHierarchy.LevelsByName(lodGroup, false);
            return byNames.Count == 0 || Matches(lodGroup.GetLODs(), byNames);
        }

        // Levels left empty after the last one used are no difference: they show nothing. A number no object has may be an
        // empty level of the group or none at all (a LODGroup made by the names closes the gaps up).
        static bool Matches(LOD[] lods, SortedDictionary<int, List<Renderer>> byNames)
        {
            var shown = lods.Select(lod => new HashSet<Renderer>((lod.renderers ?? Array.Empty<Renderer>()).Where(r => r != null))).ToList();
            while (shown.Count > 0 && shown[shown.Count - 1].Count == 0) shown.RemoveAt(shown.Count - 1);
            bool Same(IEnumerable<IEnumerable<Renderer>> levels)
            {
                var expected = levels.ToList();
                return expected.Count == shown.Count && !expected.Where((level, i) => !shown[i].SetEquals(level)).Any();
            }
            return Same(byNames.Values)
                || Same(Enumerable.Range(0, byNames.Keys.Max() + 1).Select(i => byNames.TryGetValue(i, out var level) ? level : Enumerable.Empty<Renderer>()));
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
            changed |= Rename(at.Of(Issue.Kind.InvalidChars), MeshHygieneUtility.SanitizeNodeName, "Sanitize Name", "Sanitized");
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
                MeshHygieneUtility.RecordOverride(go);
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
                var child = LodHierarchy.MoveRootMeshToChild(go);
                UvtLog.Info($"Moved the mesh of '{go.name}' to its new child {child.name}.");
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
                MeshHygieneUtility.RecordOverride(go);
                changed = true;
            }
            return changed;
        }

        // Direct children named _LOD{n}, with what the levels show already: a level per index an object has, the
        // distances kept while the level count is the same, else new ones (LodHierarchy.Transition).
        static void RebuildLodGroupFromHierarchy(LODGroup lodGroup)
        {
            int levels = LodHierarchy.RebuildFromNames(lodGroup, recursive: false, keepDistances: true);
            if (levels > 0) UvtLog.Info($"Rebuilt LODGroup with {levels} LOD level(s).");
        }
    }
}
