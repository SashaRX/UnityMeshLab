// FbxNodeScale.cs — bakes a node's scaling into its mesh in a model's FBX (reStruct's Bake Scale):
// the node's scaling becomes 1 and its mesh's points take the size instead, so the part shows as it
// did; its children keep their places. Written through the rename pipeline, so the model's objects
// keep their IDs.

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Linq;
using Autodesk.Fbx;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static partial class FbxNodeRename
    {
        /// <summary>
        /// Bakes the scaling of the node at <paramref name="path"/> of the model at <paramref name="modelPath"/> into
        /// its mesh, in its FBX: the node's scaling becomes 1, its mesh's points (with their normals, tangents and
        /// binormals) take the size, and its children take new values that keep them where they stand. Nothing
        /// moves or changes size in the scene. Refused for the root, a node already at scale 1, a mirrored one
        /// (its faces would turn inside out), a skinned, shared or animated mesh, pivots, offsets or pre- or
        /// post-rotation, a parent scaled differently along its axes or mirrored, sidecar data for the mesh, and
        /// where a scene or prefab sets, adds to or places what the bake would change.
        /// </summary>
        internal static Outcome BakeScale(string modelPath, string path)
        {
            var outcome = new Outcome();
            var plan = new Plan { modelPath = modelPath };
            outcome.refusal = ModelRefusal(modelPath, null);
            if (outcome.Done)
            {
                plan.model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
                var root = plan.model.transform;
                var node = string.IsNullOrEmpty(path) || path == "." ? null : CollisionHierarchyAnalyzer.Find(root, path);
                outcome.refusal = node == null ? "pick a node below the model's root: the root's scale is the prefab's"
                    : IsUnit(node.localScale) ? $"'{node.name}' is at scale 1 already: nothing to bake"
                    : FrameRefusal(plan, node, false, "change size", needsMesh: false);
                plan.scaled = node;
                if (outcome.Done)
                    foreach (var t in root.GetComponentsInChildren<Transform>(true))
                    {
                        if (t == root) continue;
                        string p = CollisionHierarchyAnalyzer.RelativePath(root, t);
                        plan.nodes.Add(new Node { transform = t, oldName = t.name, newName = t.name, oldPath = p, newPath = p });
                        plan.paths[p] = p;
                    }
            }
            outcome.refusal ??= OpenWorkRefusal(modelPath);
            if (!outcome.Done) return outcome;
            return Run(plan, outcome);
        }

        static bool IsUnit(Vector3 scale) => Mathf.Abs(scale.x - 1) < 1e-6f && Mathf.Abs(scale.y - 1) < 1e-6f && Mathf.Abs(scale.z - 1) < 1e-6f;

        // The node's scaling set to 1, its points scaled where it stood, its children given values that keep their places.
        static void ScaleNode(FbxNode root, Plan plan)
        {
            string path = CollisionHierarchyAnalyzer.RelativePath(plan.model.transform, plan.scaled);
            var node = FbxNodeAt(root, path)
                ?? throw new FbxStructureRefusalException($"'{plan.scaled.name}' was not found in the FBX at the place the import shows it");
            string name = node.GetName();
            var mesh = ScaledMesh(node);
            var scaling = node.LclScaling.Get();
            if (Math.Abs(scaling.X - 1) < 1e-9 && Math.Abs(scaling.Y - 1) < 1e-9 && Math.Abs(scaling.Z - 1) < 1e-9)
                throw new FbxStructureRefusalException($"'{name}' has a scaling of 1 in the FBX: nothing to bake");
            if (scaling.X <= 0 || scaling.Y <= 0 || scaling.Z <= 0)
                throw new FbxStructureRefusalException($"'{name}' is mirrored or scaled to zero: baked into its points it would turn its faces inside out");

            var parent = node.GetParent();
            var parentGlobal = parent != null ? FbxPolygonCopy.Affine.Of(parent.EvaluateGlobalTransform()) : FbxPolygonCopy.Affine.Identity();
            if (parent != null && (!Conformal(parentGlobal.linear) || Determinant(parentGlobal.linear) <= 0))
                throw new FbxStructureRefusalException($"'{parent.GetName()}' is scaled differently along its axes or mirrored, which '{name}' would inherit otherwise at scale 1");
            var global = FbxPolygonCopy.Affine.Of(node.EvaluateGlobalTransform());
            var translation = node.LclTranslation.Get();
            var rotation = node.LclRotation.Get();
            var t = new FbxVector4(translation.X, translation.Y, translation.Z, 1);
            var r = new FbxVector4(rotation.X, rotation.Y, rotation.Z, 0);
            // The node's place as a product of matrices must be the one the SDK evaluates, or the bake would move it.
            var placed = FbxPolygonCopy.Affine.Then(FbxPolygonCopy.Affine.Of(new FbxAMatrix(t, r, new FbxVector4(scaling.X, scaling.Y, scaling.Z, 0))), parentGlobal);
            if (!Same(placed, global))
                throw new FbxStructureRefusalException($"'{name}': its place in the FBX is more than its translation, rotation and scaling under its parent");
            var newGlobal = FbxPolygonCopy.Affine.Then(FbxPolygonCopy.Affine.Of(new FbxAMatrix(t, r, new FbxVector4(1, 1, 1, 0))), parentGlobal);
            var newInverse = Inverse(newGlobal) ?? throw new FbxStructureRefusalException($"'{name}' is scaled to zero in the FBX");

            var children = Enumerable.Range(0, node.GetChildCount()).Select(node.GetChild).ToList();
            RequirePlaceableChildren(name, children);
            var childLocals = children.Select(child =>
                (child, values: Local(child.GetName(), FbxPolygonCopy.Affine.Then(FbxPolygonCopy.Affine.Of(child.EvaluateGlobalTransform()), newInverse)))).ToList();
            // A grandchild that does not inherit its parent's scale (Rrs) undoes that parent's own scaling: a child
            // taking a new scaling here would resize it.
            foreach (var (child, values) in childLocals)
            {
                var old = child.LclScaling.Get();
                bool rescaled = Math.Abs(old.X - values.s.X) > 1e-9 * Math.Max(1, Math.Abs(values.s.X))
                    || Math.Abs(old.Y - values.s.Y) > 1e-9 * Math.Max(1, Math.Abs(values.s.Y))
                    || Math.Abs(old.Z - values.s.Z) > 1e-9 * Math.Max(1, Math.Abs(values.s.Z));
                if (!rescaled) continue;
                for (int i = 0; i < child.GetChildCount(); i++)
                    if (child.GetChild(i).InheritType.Get() == FbxTransform.EInheritType.eInheritRrs)
                        throw new FbxStructureRefusalException($"'{child.GetName()}' takes the scaling of '{name}', and its child '{child.GetChild(i).GetName()}', which does not inherit its parent's scale, would change size");
            }

            if (mesh != null)
            {
                const FbxNode.EPivotSet pivot = FbxNode.EPivotSet.eSourcePivot;
                var geometric = FbxPolygonCopy.Affine.Of(new FbxAMatrix(node.GetGeometricTranslation(pivot), node.GetGeometricRotation(pivot), node.GetGeometricScaling(pivot)));
                var ungeometric = Inverse(geometric) ?? throw new FbxStructureRefusalException($"'{name}' has a geometric scaling of zero");
                // Into the scene where the node shows them, back through the node at scale 1, out of the geometric transform.
                TurnMesh(mesh, FbxPolygonCopy.Affine.Then(FbxPolygonCopy.Affine.Then(FbxPolygonCopy.Affine.Then(geometric, global), newInverse), ungeometric));
            }
            node.LclScaling.Set(new FbxDouble3(1, 1, 1));
            foreach (var (child, values) in childLocals) Set(child, values);
            plan.removedWords = $"the scaling ({scaling.X:0.####}, {scaling.Y:0.####}, {scaling.Z:0.####}) of '{name}' baked into " +
                (mesh != null ? "its mesh" : "its children's places") + "; nothing changed in the scene";
        }

        // The node's mesh, if any, refused where its transform or its mesh cannot take the bake.
        static FbxMesh ScaledMesh(FbxNode node)
        {
            string name = node.GetName();
            string why = PlacementRefusal(node);
            if (why != null) throw new FbxStructureRefusalException($"'{name}' {why}; its scaling cannot be baked");
            for (var at = node; at != null; at = at.GetParent())
                if (FbxStructureEdit.HasTransformAnimation(at))
                    throw new FbxStructureRefusalException($"'{name}': '{at.GetName()}' is animated; a bake for the pose the file stands in would not hold");
            var mesh = node.GetMesh();
            if (mesh == null) return null;
            if (mesh.GetNodeCount() != 1) throw new FbxStructureRefusalException($"the mesh of '{name}' is shown by {mesh.GetNodeCount()} nodes");
            if (FbxStructureEdit.HasDeformers(mesh)) throw new FbxStructureRefusalException($"'{name}' is skinned or deformed");
            return mesh;
        }
    }
}
#endif
