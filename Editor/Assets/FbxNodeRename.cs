// FbxNodeRename.cs — renames objects and dummies (nodes) of a model's FBX, and keeps what uses
// the model in step: the meshes keep their IDs through the importer's name table, the scenes and
// prefabs that override or extend the model's objects are rebound to the objects' new IDs (Unity
// numbers a model's objects by their place in its hierarchy, so a rename moves a node and all
// below it), and the sidecar's names and paths follow. The one rename every tool uses (Prefab
// Builder among them): never rename a node in a tool's own FBX write.

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Fbx;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    internal static class FbxNodeRename
    {
        const int MeshClass = 43;
        const string MeshKind = "Mesh";
        const string First = "first", Second = "second";

        /// <summary>A node to rename: its path below the model root, as <see cref="CollisionHierarchyAnalyzer.RelativePath"/> writes it, and its new name.</summary>
        internal readonly struct Change
        {
            internal readonly string path;
            internal readonly string name;
            internal Change(string path, string name) { this.path = path; this.name = name; }
        }

        /// <summary>What a rename did: the refusal when it did not happen, else the files rebound to the moved objects and what could not follow.</summary>
        internal sealed class Outcome
        {
            internal string refusal;
            internal int renamed;
            internal readonly List<string> rebound = new List<string>();
            internal readonly List<string> warnings = new List<string>();
            internal bool Done => refusal == null;
        }

        // A node of the model as the rename changes it.
        sealed class Node
        {
            internal Transform transform;
            internal string oldPath, newPath, oldName, newName;
        }

        // The model, its nodes old and new, and the meshes that take a node's new name.
        sealed class Plan
        {
            internal string modelPath;
            internal GameObject model;
            internal readonly List<Node> nodes = new List<Node>();
            internal readonly List<Node> changed = new List<Node>();
            /// <summary>The meshes the import named otherwise, old name to new (told by the first import).</summary>
            internal readonly Dictionary<string, string> meshNames = new Dictionary<string, string>(StringComparer.Ordinal);
            internal readonly Dictionary<string, string> paths = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        /// <summary>Why <paramref name="name"/> cannot name a node; null when it can.</summary>
        internal static string NameProblem(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "a name cannot be empty";
            if (name.Trim() != name) return $"'{name}' begins or ends with a space";
            if (name.IndexOf('/') >= 0) return $"'{name}' holds '/', which Unity reads as a path";
            if (name.Any(char.IsControl)) return $"'{name}' holds a control character";
            return null;
        }

        /// <summary>Why <paramref name="changes"/> cannot be made to the model at <paramref name="modelPath"/>; null when they can.</summary>
        internal static string Refusal(string modelPath, IReadOnlyList<Change> changes)
        {
            MakePlan(modelPath, changes, out string refusal);
            return refusal ?? OpenWorkRefusal(modelPath);
        }

        /// <summary>
        /// Renames the nodes of the model at <paramref name="modelPath"/> that <paramref name="changes"/>
        /// name, in its FBX, and rebinds the project's uses of the model to the renamed objects.
        /// </summary>
        internal static Outcome Apply(string modelPath, IReadOnlyList<Change> changes)
        {
            var outcome = new Outcome();
            var plan = MakePlan(modelPath, changes, out outcome.refusal);
            outcome.refusal ??= OpenWorkRefusal(modelPath);
            if (!outcome.Done || plan.changed.Count == 0) return outcome;

            // The rebind rewrites the saved files and reimports them: an asset's unsaved edits go
            // to its file first, or the reimport would drop them (scenes and Prefab Mode are refused above).
            AssetDatabase.SaveAssets();
            var oldIds = ObjectIds(plan);
            var newPaths = plan.nodes.ToDictionary(n => n.transform, n => n.newPath);
            var oldMeshes = NodeMeshes(plan.model, t => newPaths[t]);
            try { WriteFile(plan); }
            catch (Exception ex) when (ex is FbxStructureRefusalException || ex is InvalidOperationException || ex is System.IO.IOException)
            {
                outcome.refusal = ex.Message;
                return outcome;
            }
            outcome.renamed = plan.changed.Count;
            // The sidecar's node paths are read by the import (collision placed at the root): they follow first.
            RenameInSidecar(plan, null);
            var importer = (ModelImporter)AssetImporter.GetAtPath(modelPath);
            importer.SaveAndReimport();
            // Unity names a mesh after a node that shows it: which meshes took a new name is told by the import.
            // They get their IDs back through the name table, and the sidecar's entries follow, in one more import.
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
            var meshes = RenamedMeshes(oldMeshes, NodeMeshes(model, t => CollisionHierarchyAnalyzer.RelativePath(model.transform, t)));
            if (meshes.Count > 0)
            {
                plan.meshNames.Clear();
                foreach (var m in meshes.Values) plan.meshNames[m.oldName] = m.newName;
                RenameInSidecar(plan, plan.meshNames);
                KeepMeshIds(importer, meshes);
                importer.SaveAndReimport();
            }

            var moved = MovedIds(modelPath, oldIds, outcome.warnings);
            outcome.rebound.AddRange(FileIdRebind.Apply(AssetDatabase.AssetPathToGUID(modelPath), moved, outcome.warnings));
            foreach (string file in outcome.rebound) AssetDatabase.ImportAsset(file, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            ReloadScenes(outcome.rebound);
            UvtLog.Info($"[FBX Rename] '{modelPath}': {string.Join(", ", plan.changed.Select(n => $"'{n.oldName}' -> '{n.newName}'"))}; " +
                $"{outcome.rebound.Count} scene/prefab file(s) rebound");
            foreach (string warning in outcome.warnings) UvtLog.Warn($"[FBX Rename] '{modelPath}': {warning}");
            return outcome;
        }

        // ── Plan ──

        static Plan MakePlan(string modelPath, IReadOnlyList<Change> changes, out string refusal)
        {
            var plan = new Plan { modelPath = modelPath };
            refusal = ModelRefusal(modelPath, changes);
            if (refusal != null) return plan;
            plan.model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
            var names = new Dictionary<Transform, string>();
            foreach (var change in changes)
            {
                refusal = ChangeRefusal(plan.model.transform, change, names);
                if (refusal != null) return plan;
            }
            foreach (var t in plan.model.GetComponentsInChildren<Transform>(true))
            {
                if (t == plan.model.transform) continue;
                var node = new Node
                {
                    transform = t, oldName = t.name, newName = names.TryGetValue(t, out string n) ? n : t.name,
                    oldPath = CollisionHierarchyAnalyzer.RelativePath(plan.model.transform, t),
                    newPath = NewPath(plan.model.transform, t, names),
                };
                plan.nodes.Add(node);
                plan.paths[node.oldPath] = node.newPath;
                if (node.newName == node.oldName) continue;
                plan.changed.Add(node);
            }
            refusal = SiblingRefusal(names);
            return plan;
        }

        static string ModelRefusal(string modelPath, IReadOnlyList<Change> changes)
        {
            if (changes == null || changes.Count == 0) return "no node to rename";
            if (string.IsNullOrEmpty(modelPath) || !modelPath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase))
                return $"'{modelPath}' is not an FBX";
            if (!(AssetImporter.GetAtPath(modelPath) is ModelImporter) || AssetDatabase.LoadAssetAtPath<GameObject>(modelPath) == null)
                return $"'{modelPath}' is not an imported model";
            if (!modelPath.StartsWith("Assets/", StringComparison.Ordinal)) return $"'{modelPath}' is not in the project's Assets folder";
            if (!FileIdRebind.ProjectIsText)
                return "the project does not save its assets as text (Project Settings > Editor > Asset Serialization: Force Text), " +
                    "so the scenes and prefabs that use the model could not follow the rename";
            var binary = FileIdRebind.BinaryDependents(modelPath);
            if (binary.Count > 0)
                return $"{binary.Count} scene/prefab file(s) that use the model are saved as binary ({string.Join(", ", binary.Take(3))}); " +
                    "they could not follow the rename. Reserialize them as text first";
            return null;
        }

        static string ChangeRefusal(Transform root, Change change, Dictionary<Transform, string> names)
        {
            if (string.IsNullOrEmpty(change.path) || change.path == ".")
                return "the model's root takes the file's name; rename the file instead";
            var node = CollisionHierarchyAnalyzer.Find(root, change.path);
            if (node == null) return $"'{CollisionHierarchyAnalyzer.NodeName(change.path)}' is not a node of the model";
            if (names.ContainsKey(node)) return $"'{node.name}' is renamed twice";
            string problem = NameProblem(change.name);
            if (problem != null) return problem;
            names[node] = change.name;
            return null;
        }

        // Two children of one parent named alike could not be told apart by their path.
        static string SiblingRefusal(Dictionary<Transform, string> names)
        {
            foreach (var parent in names.Keys.Select(t => t.parent).Distinct())
            {
                var clash = parent.Cast<Transform>()
                    .GroupBy(c => names.TryGetValue(c, out string n) ? n : c.name, StringComparer.Ordinal)
                    .FirstOrDefault(g => g.Count() > 1 && g.Any(names.ContainsKey));
                if (clash != null) return $"'{parent.name}' would have two children named '{clash.Key}'";
            }
            return null;
        }

        static string NewPath(Transform root, Transform node, Dictionary<Transform, string> names)
        {
            var parts = new List<string>();
            for (; node != null && node != root; node = node.parent)
            {
                string name = names.TryGetValue(node, out string n) ? n : node.name;
                int ordinal = 0;
                for (int i = 0; i < node.GetSiblingIndex(); i++)
                {
                    var sibling = node.parent.GetChild(i);
                    if ((names.TryGetValue(sibling, out string s) ? s : sibling.name) == name) ordinal++;
                }
                parts.Add(CollisionHierarchyAnalyzer.PathPart(name, ordinal));
            }
            parts.Reverse();
            return string.Join("/", parts);
        }

        // A scene or prefab that holds the model and is open with unsaved changes would lose its
        // overrides of the renamed objects: its file is rebound, but what is open is not.
        static string OpenWorkRefusal(string modelPath)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded || !(scene.isDirty || string.IsNullOrEmpty(scene.path)) || !HoldsModel(scene, modelPath)) continue;
                return string.IsNullOrEmpty(scene.path)
                    ? "an unsaved scene holds the model; save it first"
                    : $"the scene '{scene.name}' holds the model and has unsaved changes; save it first";
            }
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null && AssetDatabase.GetDependencies(stage.assetPath, true).Contains(modelPath, StringComparer.OrdinalIgnoreCase))
                return $"the prefab '{System.IO.Path.GetFileNameWithoutExtension(stage.assetPath)}' that uses the model is open; close it first";
            return null;
        }

        // Whether the scene uses the model: an object of it referenced from the scene, or an
        // instance of it or of a prefab built on it.
        static bool HoldsModel(Scene scene, string modelPath)
        {
            var prefabs = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            bool Uses(string asset)
            {
                if (string.IsNullOrEmpty(asset)) return false;
                if (string.Equals(asset, modelPath, StringComparison.OrdinalIgnoreCase)) return true;
                if (!prefabs.TryGetValue(asset, out bool uses))
                    prefabs[asset] = uses = AssetDatabase.GetDependencies(asset, true).Contains(modelPath, StringComparer.OrdinalIgnoreCase);
                return uses;
            }
            var roots = scene.GetRootGameObjects();
            if (roots.SelectMany(r => r.GetComponentsInChildren<Transform>(true)).Select(t => t.gameObject)
                .Where(PrefabUtility.IsAnyPrefabInstanceRoot)
                .Any(g => Uses(AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromSource(g)))))
                return true;
            return EditorUtility.CollectDependencies(roots).Where(o => o != null && EditorUtility.IsPersistent(o))
                .Any(o => Uses(AssetDatabase.GetAssetPath(o)));
        }

        // ── IDs ──

        // Each object of the model by its node's new path and its kind, with its ID now.
        static Dictionary<(string path, string kind), long> ObjectIds(Plan plan)
        {
            var ids = new Dictionary<(string, string), long>();
            foreach (var node in plan.nodes)
                foreach (var (kind, obj) in Objects(node.transform))
                    if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out _, out long id)) ids[(node.newPath, kind)] = id;
            return ids;
        }

        // A node's GameObject and components, each by its type and its place among the components of that type.
        static IEnumerable<(string kind, UnityEngine.Object obj)> Objects(Transform node)
        {
            yield return ("GameObject", node.gameObject);
            var mesh = node.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh
                : node.TryGetComponent<SkinnedMeshRenderer>(out var skinned) ? skinned.sharedMesh : null;
            if (mesh != null && EditorUtility.IsPersistent(mesh)) yield return (MeshKind, mesh);
            var seen = new Dictionary<Type, int>();
            foreach (var component in node.GetComponents<Component>())
            {
                if (component == null) continue;
                var type = component.GetType();
                seen.TryGetValue(type, out int index);
                seen[type] = index + 1;
                yield return ($"{type.FullName}#{index}", component);
            }
        }

        // The name of each mesh the nodes show, by its ID.
        // Each mesh a node shows, by the node's path: its ID and name.
        static Dictionary<string, (long id, string name)> NodeMeshes(GameObject model, Func<Transform, string> pathOf)
        {
            var meshes = new Dictionary<string, (long, string)>(StringComparer.Ordinal);
            foreach (var t in model.GetComponentsInChildren<Transform>(true).Where(t => t != model.transform))
            {
                var mesh = Objects(t).Where(o => o.kind == MeshKind).Select(o => o.obj).FirstOrDefault();
                if (mesh != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out _, out long id)) meshes[pathOf(t)] = (id, mesh.name);
            }
            return meshes;
        }

        // The model's objects whose IDs the import changed, old ID to new.
        static Dictionary<long, long> MovedIds(string modelPath, Dictionary<(string path, string kind), long> oldIds, List<string> warnings)
        {
            var moved = new Dictionary<long, long>();
            var now = CurrentIds(AssetDatabase.LoadAssetAtPath<GameObject>(modelPath));
            foreach (var pair in oldIds)
            {
                if (!now.TryGetValue(pair.Key, out long id))
                    warnings.Add($"'{CollisionHierarchyAnalyzer.NodeName(pair.Key.path)}' ({pair.Key.kind.Split('#')[0]}) is not in the import any more; what used it is left as it was");
                else if (id != pair.Value) moved[pair.Value] = id;
            }
            return moved;
        }

        // The meshes the import named otherwise, by their old ID: their old and new names.
        static Dictionary<long, (string oldName, string newName)> RenamedMeshes(Dictionary<string, (long id, string name)> before,
            Dictionary<string, (long id, string name)> after)
        {
            var renamed = new Dictionary<long, (string, string)>();
            foreach (var pair in before)
                if (after.TryGetValue(pair.Key, out var now) && now.name != pair.Value.name && !renamed.ContainsKey(pair.Value.id))
                    renamed[pair.Value.id] = (pair.Value.name, now.name);
            return renamed;
        }

        // Each object of the model by its node's path and its kind, with its ID.
        static Dictionary<(string path, string kind), long> CurrentIds(GameObject model)
        {
            var ids = new Dictionary<(string, string), long>();
            foreach (var t in model.GetComponentsInChildren<Transform>(true).Where(t => t != model.transform))
            {
                string path = CollisionHierarchyAnalyzer.RelativePath(model.transform, t);
                foreach (var (kind, obj) in Objects(t))
                    if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out _, out long id)) ids[(path, kind)] = id;
            }
            return ids;
        }

        // The importer gives a mesh the ID its name table holds for the mesh's name: the renamed
        // meshes keep theirs, and everything that uses one (also in binary assets) keeps it.
        static void KeepMeshIds(ModelImporter importer, Dictionary<long, (string oldName, string newName)> meshes)
        {
            var table = new SerializedObject(importer).FindProperty("m_InternalIDToNameTable");
            if (table == null) return;
            foreach (var pair in meshes)
            {
                for (int i = table.arraySize - 1; i >= 0; i--)
                {
                    var entry = table.GetArrayElementAtIndex(i);
                    var key = entry.FindPropertyRelative(First);
                    if (key.FindPropertyRelative(First).intValue == MeshClass &&
                        (key.FindPropertyRelative(Second).longValue == pair.Key || entry.FindPropertyRelative(Second).stringValue == pair.Value.newName))
                        table.DeleteArrayElementAtIndex(i);
                }
                table.arraySize++;
                var added = table.GetArrayElementAtIndex(table.arraySize - 1);
                added.FindPropertyRelative(First).FindPropertyRelative(First).intValue = MeshClass;
                added.FindPropertyRelative(First).FindPropertyRelative(Second).longValue = pair.Key;
                added.FindPropertyRelative(Second).stringValue = pair.Value.newName;
            }
            table.serializedObject.ApplyModifiedPropertiesWithoutUndo();
        }

        // ── The file ──

        static void WriteFile(Plan plan)
        {
            var importer = (ModelImporter)AssetImporter.GetAtPath(plan.modelPath);
            using var document = FbxSourceDocument.Load(AssetFilePath.Physical(plan.modelPath));
            var root = ImportRoot(document.Scene, importer.preserveHierarchy);
            // Every node is found before any is renamed: a path names the nodes above it by their old names.
            var found = plan.changed.Select(n => (node: n, fbx: FbxNodeAt(root, n.oldPath)
                ?? throw new FbxStructureRefusalException($"'{n.oldName}' was not found in the FBX at the place the import shows it"))).ToList();
            foreach (var (node, fbx) in found)
            {
                var mesh = fbx.GetMesh();
                // The mesh takes the new name only where it is this node's own and named after it.
                if (mesh != null && mesh.GetName() == node.oldName && mesh.GetNodeCount() == 1)
                    mesh.SetName(node.newName);
                fbx.SetName(node.newName);
            }
            document.SaveAtomic(AssetFilePath.Physical(plan.modelPath));
        }

        // Unity imports the FBX's only top-level node as the model root, unless the importer keeps the hierarchy.
        internal static FbxNode ImportRoot(FbxScene scene, bool preserveHierarchy)
        {
            var root = scene.GetRootNode();
            return !preserveHierarchy && root.GetChildCount() == 1 ? root.GetChild(0) : root;
        }

        internal static FbxNode FbxNodeAt(FbxNode root, string path)
        {
            var node = root;
            foreach (string part in path.Split('/'))
            {
                FbxNode next = null;
                var seen = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < node.GetChildCount() && next == null; i++)
                {
                    var child = node.GetChild(i);
                    seen.TryGetValue(child.GetName(), out int ordinal);
                    seen[child.GetName()] = ordinal + 1;
                    if (CollisionHierarchyAnalyzer.PathPart(child.GetName(), ordinal) == part) next = child;
                }
                if (next == null) return null;
                node = next;
            }
            return node;
        }

        // ── Sidecar ──

        // The sidecar names meshes by name and nodes by path: both follow, before the import reads them.
        // With meshNames, the mesh names follow (after the import told them); without, the node paths.
        static bool RenameInSidecar(Plan plan, Dictionary<string, string> meshNames)
        {
            var data = SidecarStore.Load(plan.modelPath);
            if (data == null) return false;
            bool changed = meshNames != null ? RenameMeshes(data, meshNames) : RenamePaths(data, plan);
            if (changed) SidecarStore.Save(data);
            return changed;
        }

        static bool RenameMeshes(Uv2DataAsset data, Dictionary<string, string> meshNames)
        {
            bool changed = false;
            foreach (var entry in data.entries)
                changed |= Rename(ref entry.meshName, meshNames);
            foreach (var entry in data.collisionEntries)
            {
                string source = entry.sourceMeshName;
                if (!Rename(ref entry.sourceMeshName, meshNames)) continue;
                if (MeshNaming.GroupKey(source) == entry.meshGroupKey) entry.meshGroupKey = MeshNaming.GroupKey(entry.sourceMeshName);
                changed = true;
            }
            return changed;
        }

        static bool RenamePaths(Uv2DataAsset data, Plan plan)
        {
            bool changed = false;
            foreach (var entry in data.collisionEntries)
            {
                changed |= Rename(ref entry.sourceHierarchyPath, plan.paths);
                changed |= RenameDocumentPath(ref entry.sourceDocumentHierarchyPath, plan.paths);
            }
            for (int i = 0; i < (data.collisionAtRoot?.Count ?? 0); i++)
            {
                string path = data.collisionAtRoot[i];
                if (Rename(ref path, plan.paths)) { data.collisionAtRoot[i] = path; changed = true; }
            }
            return changed;
        }

        static bool Rename(ref string value, Dictionary<string, string> map)
        {
            if (value == null || !map.TryGetValue(value, out string renamed) || renamed == value) return false;
            value = renamed;
            return true;
        }

        // A document path may begin with the top-level node the import leaves out.
        internal static bool RenameDocumentPath(ref string path, Dictionary<string, string> paths)
        {
            if (string.IsNullOrEmpty(path)) return false;
            // A path the import knows is its own: renamed or not, it never takes the fallback below.
            if (paths.ContainsKey(path)) return Rename(ref path, paths);
            int slash = path.IndexOf('/');
            if (slash < 0) return false;
            string rest = path.Substring(slash + 1);
            if (!Rename(ref rest, paths)) return false;
            path = path.Substring(0, slash + 1) + rest;
            return true;
        }

        // ── Open scenes ──

        // A loaded scene whose file was rebound is opened again from that file (it had no unsaved changes).
        static void ReloadScenes(List<string> rebound)
        {
            var files = new HashSet<string>(rebound, StringComparer.OrdinalIgnoreCase);
            for (int i = SceneManager.sceneCount - 1; i >= 0; i--)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded || !files.Contains(scene.path)) continue;
                string path = scene.path;
                bool active = SceneManager.GetActiveScene() == scene;
                if (SceneManager.sceneCount == 1) { EditorSceneManager.OpenScene(path, OpenSceneMode.Single); continue; }
                EditorSceneManager.CloseScene(scene, true);
                var opened = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                if (active) SceneManager.SetActiveScene(opened);
            }
        }
    }
}
#endif
