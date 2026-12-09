// FbxModelScale.cs — bakes the scale a prefab (or a scene) gives a model into the model's FBX
// (reStruct's Bake Scale on the root): the meshes' points and the nodes' translations grow by that
// scale, and the prefab that held the model scaled holds it at the model's own scale, what it added
// to the model (child objects, colliders, a LODGroup) resized to stand as before. Nothing changes on
// screen. Refused where anything else uses the model in a way the new size would change.

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Fbx;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static partial class FbxNodeRename
    {
        /// <summary>
        /// Bakes the scale the scene instance <paramref name="instance"/> of the model at <paramref name="modelPath"/>
        /// shows into the FBX: every mesh's points and every node's translation below the root grow by it, and the
        /// prefab or scene holding the model at that scale holds it at the model's own scale again, what it added to
        /// the model resized with it. Refused for a scale that differs along its axes, one set at more than one
        /// level, a model used anywhere else (another prefab or scene, or a mesh of it shown elsewhere), a scene or
        /// prefab that places a node of the model or adds to it outside the holder, skinned meshes, sidecar data,
        /// and a holder whose additions could not be resized (a MeshCollider with a mesh of its own).
        /// </summary>
        internal static Outcome BakeModelScale(string modelPath, Transform instance)
        {
            var outcome = new Outcome();
            var plan = new Plan { modelPath = modelPath };
            outcome.refusal = ModelRefusal(modelPath, null) ?? OpenWorkRefusal(modelPath);
            Holder holder = null;
            if (outcome.Done)
            {
                plan.model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
                outcome.refusal = ModelScaleRefusal(plan, instance, out holder);
            }
            if (!outcome.Done) return outcome;
            var root = plan.model.transform;
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t == root) continue;
                string p = CollisionHierarchyAnalyzer.RelativePath(root, t);
                plan.nodes.Add(new Node { transform = t, oldName = t.name, newName = t.name, oldPath = p, newPath = p });
                plan.paths[p] = p;
            }
            plan.modelScale = holder.factor;
            plan.inputs = $"holder {holder.file} {(holder.scene ? holder.sceneObject.ToString() : holder.path)} {holder.scale.x:R},{holder.scale.y:R},{holder.scale.z:R} {holder.factor:R}";
            // After the write and its import (also when a job runs the write in its stages): the holder takes the model's own scale.
            plan.afterImport = () =>
            {
                int before = outcome.warnings.Count;
                try { Rescale(holder, outcome.warnings); }
                catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException)
                {
                    // The FBX is written already: the bake is reported as failed, with what is left to do by hand.
                    outcome.refusal = $"the FBX is scaled by {holder.factor:0.####}, but '{holder.file}' could not be set back to the model's own scale ({ex.Message}): set its scale to ({holder.scale.x:G9}, {holder.scale.y:G9}, {holder.scale.z:G9}) by hand, and resize what it added";
                    UvtLog.Error($"[FBX Rename] '{modelPath}': {outcome.refusal}");
                    return;
                }
                foreach (string warning in outcome.warnings.Skip(before)) UvtLog.Warn($"[FBX Rename] '{modelPath}': {warning}");
                UvtLog.Info($"[FBX Rename] '{modelPath}': its scale {holder.factor:0.####} baked in; '{holder.file}' holds it at its own scale");
            };
            return Run(plan, outcome);
        }

        // Where the model is held at the scale that is baked: the file (a prefab asset or the instance's scene), the
        // model's instance root in it (by its path below the prefab's root; the scene object itself in a scene), and the factor.
        sealed class Holder
        {
            internal string file;
            internal bool scene;
            internal GlobalObjectId sceneObject;
            internal string path;
            internal float factor;
            internal Vector3 scale;
        }

        static string ModelScaleRefusal(Plan plan, Transform instance, out Holder holder)
        {
            holder = null;
            if (instance == null) return "pick an instance of the model in a scene";
            if (plan.model.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length > 0) return "the model has skinned meshes, whose bones and bind poses would need the scale too";
            // The instance and each prefab level it comes through, down to the model's root.
            var chain = new List<Transform> { instance };
            for (var at = PrefabUtility.GetCorrespondingObjectFromSource(instance); at != null; at = PrefabUtility.GetCorrespondingObjectFromSource(at))
                chain.Add(at);
            if (chain[chain.Count - 1] != plan.model.transform) return "the picked object is not an instance of the model's root";
            var held = chain[chain.Count - 2];
            var scale = held.localScale;
            var different = chain.Take(chain.Count - 1).FirstOrDefault(t => Vector3.Distance(t.localScale, scale) > 1e-5f * Math.Max(1, scale.magnitude));
            if (different != null)
                return $"the scale is set at more than one level ('{FileOf(held)}' and '{FileOf(different)}'); keep it in one of them first";
            var own = plan.model.transform.localScale;
            if (Math.Abs(own.x) < 1e-9f || Math.Abs(own.y) < 1e-9f || Math.Abs(own.z) < 1e-9f) return "the model's root is scaled to zero in the FBX";
            float factor = scale.x / own.x;
            if (factor <= 0 || Math.Abs(scale.y / own.y - factor) > 1e-5f * factor || Math.Abs(scale.z / own.z - factor) > 1e-5f * factor)
                return $"the model is scaled ({scale.x:0.####}, {scale.y:0.####}, {scale.z:0.####}) differently along its axes or mirrored; only one scale for all three can be baked";
            if (Math.Abs(factor - 1) < 1e-6f) return "the model is shown at its own scale: nothing to bake";
            holder = new Holder { file = FileOf(held), scene = chain.Count == 2, factor = factor, scale = own };
            if (holder.scene) holder.sceneObject = GlobalObjectId.GetGlobalObjectIdSlow(held);
            else holder.path = CollisionHierarchyAnalyzer.RelativePath(held.root, held);
            string file = holder.file;

            var data = SidecarStore.Load(plan.modelPath);
            if (data != null && (data.entries.Count > 0 || data.collisionEntries.Count > 0))
                return "the sidecar keeps UV2 or collision for the model's meshes, made for their points as they stand now";
            AssetDatabase.SaveAssets();
            var users = FileIdRebind.DirectUsers(plan.modelPath).Where(f => f != file).ToList();
            if (users.Count > 0)
                return $"{users.Count} other scene/prefab file(s) use the model or its meshes ({string.Join(", ", users.Take(3))}): it would grow there. Bake where it is used once";
            string guid = AssetDatabase.AssetPathToGUID(plan.modelPath);
            var rootIds = Ids(new UnityEngine.Object[] { plan.model.transform });
            var rescaled = FileIdRebind.ScaleOverrides(guid, rootIds).Where(f => f != file).ToList();
            if (rescaled.Count > 0)
                return $"{rescaled.Count} scene/prefab file(s) set the model's scale again ({string.Join(", ", rescaled.Take(3))}); keep it in '{holder.file}' alone first";
            var nodes = plan.model.GetComponentsInChildren<Transform>(true).Where(t => t != plan.model.transform).ToList();
            var placed = FileIdRebind.PlacementOverrides(guid, Ids(nodes.Cast<UnityEngine.Object>()));
            if (placed.Count > 0)
                return $"{placed.Count} scene/prefab file(s) place a node of the model themselves ({string.Join(", ", placed.Take(3))}): those values would not grow with it. Revert them first";
            var everything = plan.model.GetComponentsInChildren<Transform>(true).SelectMany(t => Objects(t).Select(o => o.obj)).Where(o => !(o is Mesh));
            var added = FileIdRebind.AddedTo(guid, Ids(everything)).Where(f => f != file).ToList();
            if (added.Count > 0)
                return $"{added.Count} scene/prefab file(s) add to the model outside '{holder.file}' ({string.Join(", ", added.Take(3))}): what they add would not be resized. Remove those first";
            return ForeignMeshRefusal(instance, plan.modelPath) ?? HolderRefusal(holder, plan.model) ?? DownstreamRefusal(holder, plan.model);
        }

        // The picked instance shows what every level sets: a node of the model that shows or collides with a mesh
        // of another file would shrink with the instance while its mesh stays the size it is.
        static string ForeignMeshRefusal(Transform instance, string modelPath)
        {
            foreach (var t in instance.GetComponentsInChildren<Transform>(true))
            {
                // Only the model's own components: what a level added is resized with its object, or refused by the holder's check.
                bool Own(Component c) => AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromOriginalSource(c)) == modelPath;
                var filter = t.GetComponent<MeshFilter>();
                if (filter != null && filter.sharedMesh != null && Own(filter)
                    && AssetDatabase.GetAssetPath(filter.sharedMesh) != modelPath)
                    return $"'{t.name}' shows the mesh '{filter.sharedMesh.name}' of another file, which would not grow with the model. Revert that override first";
                foreach (var collider in t.GetComponents<MeshCollider>())
                    if (collider.sharedMesh != null && Own(collider)
                        && AssetDatabase.GetAssetPath(collider.sharedMesh) != modelPath)
                        return $"'{t.name}' collides with the mesh '{collider.sharedMesh.name}' of another file, which would not grow with the model. Revert that override first";
            }
            return null;
        }

        static List<long> Ids(IEnumerable<UnityEngine.Object> objects)
        {
            var ids = new List<long>();
            foreach (var obj in objects)
                if (obj != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out _, out long id)) ids.Add(id);
            return ids;
        }

        static string FileOf(Transform t)
        {
            string path = AssetDatabase.GetAssetPath(t);
            return string.IsNullOrEmpty(path) ? t.gameObject.scene.path : path;
        }


        // The held instance must be the model's only use in its file (another would grow with the file, nothing
        // set back), and what the holder added to it must be resizable: a MeshCollider with a mesh of its own would not grow.
        static string HolderRefusal(Holder holder, GameObject model)
        {
            string why = null;
            string modelPath = AssetDatabase.GetAssetPath(model);
            WithHolder(holder, (root, all) =>
            {
                foreach (var t in all.SelectMany(g => g.GetComponentsInChildren<Transform>(true)))
                {
                    if (t == root || t.IsChildOf(root)) continue;
                    if (PrefabUtility.GetCorrespondingObjectFromOriginalSource(t) == model.transform)
                    {
                        why = $"'{holder.file}' holds the model a second time ('{t.name}'), which would grow with the file; bake where it is held once";
                        return false;
                    }
                    var filter = t.GetComponent<MeshFilter>();
                    if ((filter != null && AssetDatabase.GetAssetPath(filter.sharedMesh) == modelPath)
                        || t.GetComponents<MeshCollider>().Any(c => AssetDatabase.GetAssetPath(c.sharedMesh) == modelPath))
                    {
                        why = $"'{t.name}' in '{holder.file}' shows a mesh of the model outside its instance; it would grow there";
                        return false;
                    }
                }
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                {
                    if (!InAddedObject(root, t)) continue;
                    var filter = t.GetComponent<MeshFilter>();
                    if ((filter != null && AssetDatabase.GetAssetPath(filter.sharedMesh) == modelPath)
                        || t.GetComponents<MeshCollider>().Any(c => AssetDatabase.GetAssetPath(c.sharedMesh) == modelPath))
                    {
                        why = $"'{t.name}', added in '{holder.file}', shows a mesh of the model: it would grow twice (with the file and with its resized object)";
                        return false;
                    }
                }
                foreach (var collider in root.GetComponentsInChildren<MeshCollider>(true))
                    if (PrefabUtility.IsAddedComponentOverride(collider) && collider.sharedMesh != null
                        && AssetDatabase.GetAssetPath(collider.sharedMesh) != modelPath)
                    {
                        why = $"'{collider.name}' has a MeshCollider with the mesh '{collider.sharedMesh.name}', which is not the model's and would not grow";
                        return false;
                    }
                // A MeshFilter the holder added on a node of the model shows its mesh in the node's space, which shrinks.
                foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
                    if (PrefabUtility.IsAddedComponentOverride(filter) && !InAddedObject(root, filter.transform) && filter.sharedMesh != null
                        && AssetDatabase.GetAssetPath(filter.sharedMesh) != modelPath)
                    {
                        why = $"'{filter.name}' has a MeshFilter added in '{holder.file}' with the mesh '{filter.sharedMesh.name}', which is not the model's and would not grow";
                        return false;
                    }
                return false;
            });
            return why;
        }

        // A holder prefab's own additions (the objects and components the bake resizes) must not be set again or
        // referred to downstream (a scene or prefab built on the holder): those values would not be resized with them.
        static string DownstreamRefusal(Holder holder, GameObject model)
        {
            if (holder.scene) return null;
            var objects = new List<string>();
            var components = new List<(string path, Type type, int index)>();
            WithHolder(holder, (root, _) =>
            {
                CollectAdded(root, root, objects, components);
                return false;
            });
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(holder.file);
            var held = CollisionHierarchyAnalyzer.Find(asset.transform, holder.path);
            if (held == null) return null;
            // The model's own MeshFilters and MeshColliders too: a file built on the holder that gives one another
            // file's mesh would shrink it with the holder's scale while the model's meshes grow.
            var watched = held.GetComponentsInChildren<Component>(true)
                .Where(c => (c is MeshFilter || c is MeshCollider)
                    && AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromOriginalSource(c)) == AssetDatabase.GetAssetPath(model))
                .Cast<UnityEngine.Object>().ToList();
            foreach (string path in objects)
            {
                var t = CollisionHierarchyAnalyzer.Find(held, path);
                if (t == null) continue;
                foreach (var c in t.GetComponentsInChildren<Component>(true)) { watched.Add(c); watched.Add(c.gameObject); }
            }
            foreach (var (path, type, index) in components)
            {
                var t = CollisionHierarchyAnalyzer.Find(held, path);
                var of = t != null ? t.GetComponents(type) : Array.Empty<Component>();
                if (index < of.Length) watched.Add(of[index]);
            }
            var users = FileIdRebind.References(AssetDatabase.AssetPathToGUID(holder.file), Ids(watched));
            return users.Count > 0
                ? $"{users.Count} scene/prefab file(s) set or refer to what '{holder.file}' added to the model, or to the model's meshes there, ({string.Join(", ", users.Take(3))}): those values would not be resized. Revert them first"
                : null;
        }

        static void CollectAdded(Transform root, Transform node, List<string> objects, List<(string, Type, int)> components)
        {
            string path = CollisionHierarchyAnalyzer.RelativePath(root, node);
            var counts = new Dictionary<Type, int>();
            foreach (var component in node.GetComponents<Component>())
            {
                if (component == null) continue;
                var type = component.GetType();
                counts.TryGetValue(type, out int index);
                counts[type] = index + 1;
                if (!(component is Transform) && PrefabUtility.IsAddedComponentOverride(component)) components.Add((path, type, index));
            }
            foreach (Transform child in node)
            {
                if (PrefabUtility.IsAddedGameObjectOverride(child.gameObject)) objects.Add(CollisionHierarchyAnalyzer.RelativePath(root, child));
                else CollectAdded(root, child, objects, components);
            }
        }


        // Whether t is an object the holder added to the model, or below one (what Rescale resizes as a whole).
        static bool InAddedObject(Transform root, Transform t)
        {
            for (var at = t; at != null && at != root; at = at.parent)
                if (PrefabUtility.IsAddedGameObjectOverride(at.gameObject)) return true;
            return false;
        }

        // Runs edit on the holder's instance root of the model, with the root objects of the holder's file;
        // saves the holder when edit says it changed it.
        static void WithHolder(Holder holder, Func<Transform, GameObject[], bool> edit)
        {
            if (holder.scene)
            {
                // Found again by its ID: the reimport and the rebind may have reloaded the scene since the check.
                var held = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(holder.sceneObject) as Transform
                    ?? throw new InvalidOperationException($"the scaled instance was not found again in '{holder.file}'");
                if (edit(held, held.gameObject.scene.GetRootGameObjects()))
                {
                    EditorSceneManager.MarkSceneDirty(held.gameObject.scene);
                    if (!EditorSceneManager.SaveScene(held.gameObject.scene))
                        throw new InvalidOperationException($"the scene '{holder.file}' could not be saved");
                }
                return;
            }
            var contents = PrefabUtility.LoadPrefabContents(holder.file);
            try
            {
                var root = CollisionHierarchyAnalyzer.Find(contents.transform, holder.path);
                if (root == null) throw new InvalidOperationException($"'{holder.path}' was not found in '{holder.file}'");
                if (edit(root, new[] { contents }))
                {
                    var asset = PrefabUtility.SaveAsPrefabAsset(contents, holder.file, out bool saved);
                    if (asset == null || !saved) throw new InvalidOperationException($"the prefab '{holder.file}' could not be saved");
                }
            }
            finally { PrefabUtility.UnloadPrefabContents(contents); }
        }

        // The holder holds the model at its own scale; what it added grows by the factor, standing where it stood.
        static void Rescale(Holder holder, List<string> warnings)
        {
            float k = holder.factor;
            WithHolder(holder, (root, _) =>
            {
                if (holder.scene) Undo.RecordObject(root, "Bake Scale");
                root.localScale = holder.scale;
                // The instance's scale is an override of the model's: recorded, or the reload would bring the old one back.
                PrefabUtility.RecordPrefabInstancePropertyModifications(root);
                RescaleBelow(root, k, warnings, holder.scene);
                return true;
            });
        }

        static void RescaleBelow(Transform node, float k, List<string> warnings, bool undo)
        {
            foreach (var component in node.GetComponents<Component>())
                if (component != null && !(component is Transform) && PrefabUtility.IsAddedComponentOverride(component))
                    RescaleComponent(component, k, warnings, undo);
            foreach (Transform child in node)
            {
                if (PrefabUtility.IsAddedGameObjectOverride(child.gameObject))
                {
                    // An added object stands in its parent's space, which shrinks by the factor: it grows back, its children with it.
                    if (undo) Undo.RecordObject(child, "Bake Scale");
                    child.localPosition *= k;
                    child.localScale *= k;
                    // An added prefab instance keeps its values as overrides: recorded, or the reload would bring the old ones back.
                    if (PrefabUtility.IsPartOfPrefabInstance(child)) PrefabUtility.RecordPrefabInstancePropertyModifications(child);
                    continue;
                }
                RescaleBelow(child, k, warnings, undo);
            }
        }

        static void RescaleComponent(Component component, float k, List<string> warnings, bool undo)
        {
            if (undo) Undo.RecordObject(component, "Bake Scale");
            switch (component)
            {
                case BoxCollider box: box.center *= k; box.size *= k; break;
                case SphereCollider sphere: sphere.center *= k; sphere.radius *= k; break;
                case CapsuleCollider capsule: capsule.center *= k; capsule.radius *= k; capsule.height *= k; break;
                case LODGroup group: group.localReferencePoint *= k; group.size *= k; break;
                case MeshCollider _: break; // the model's own mesh, which grows with the file
                default:
                    warnings.Add($"'{component.name}': its {component.GetType().Name} keeps its values; check any size or distance in it");
                    break;
            }
        }

        // Every node's translation below the root and every mesh's points grow by the plan's factor: the model as it
        // was, scaled about its root. One factor for all three axes commutes with every turn and scale in between.
        static void ScaleModel(FbxNode root, Plan plan)
        {
            double k = plan.modelScale;
            const FbxNode.EPivotSet pivot = FbxNode.EPivotSet.eSourcePivot;
            var meshes = new HashSet<FbxMesh>();
            // The import's root is the model's root object: its own translation is where the model stands, kept;
            // its mesh and everything below grow.
            var pending = new Stack<FbxNode>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                var node = pending.Pop();
                string name = node.GetName();
                if (!Zero(node.GetRotationOffset(pivot)) || !Zero(node.GetRotationPivot(pivot)) || !Zero(node.GetScalingOffset(pivot)) || !Zero(node.GetScalingPivot(pivot)))
                    throw new FbxStructureRefusalException($"'{name}' has pivots or offsets, which the scale would move");
                if (FbxStructureEdit.HasTransformCurves(node))
                    throw new FbxStructureRefusalException($"'{name}' has transform curves, whose positions would not grow");
                if (node != root)
                {
                    var t = node.LclTranslation.Get();
                    node.LclTranslation.Set(new FbxDouble3(t.X * k, t.Y * k, t.Z * k));
                }
                var g = node.GetGeometricTranslation(pivot);
                node.SetGeometricTranslation(pivot, new FbxVector4(g.X * k, g.Y * k, g.Z * k, g.W));
                var mesh = node.GetMesh();
                if (mesh != null && meshes.Add(mesh))
                {
                    if (FbxStructureEdit.HasDeformers(mesh)) throw new FbxStructureRefusalException($"'{name}' is skinned or deformed");
                    for (int i = 0; i < mesh.GetControlPointsCount(); i++)
                    {
                        var p = mesh.GetControlPointAt(i);
                        mesh.SetControlPointAt(new FbxVector4(p.X * k, p.Y * k, p.Z * k, p.W), i);
                    }
                }
                for (int i = 0; i < node.GetChildCount(); i++) pending.Push(node.GetChild(i));
            }
            plan.removedWords = $"the model scaled by {k:0.####} in the file";
        }

        static bool Zero(FbxVector4 v) => Math.Abs(v.X) < 1e-12 && Math.Abs(v.Y) < 1e-12 && Math.Abs(v.Z) < 1e-12;
    }
}
#endif
