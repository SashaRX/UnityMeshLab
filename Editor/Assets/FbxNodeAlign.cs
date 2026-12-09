// FbxNodeAlign.cs — turns a node of a model's FBX onto the least box of its mesh (reStruct's Align
// to Box): the node's axes take the box's, its mesh's points turn back, so the mesh is square with
// its node. Kept in place, nothing moves in the scene (its children stay where they stand); turned
// to the model's axes, the part itself turns to stand square with the model (its children with it).
// Written through the rename pipeline, so the model's objects keep their IDs.

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Fbx;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static partial class FbxNodeRename
    {
        /// <summary>
        /// Turns the node at <paramref name="path"/> of the model at <paramref name="modelPath"/> onto the least
        /// box of its mesh, in its FBX: the node's rotation takes the box's turn and its mesh's points (with
        /// their normals, tangents and binormals) turn back, so the mesh stands square with its node. Without
        /// <paramref name="toWorld"/> the part stays where it is and its children keep their places; with it,
        /// the node turns so that its axes are the model's, the part standing square with the model, its
        /// children turning with it. Refused for the root, a skinned or shared mesh, a node scaled differently
        /// along its axes, an animated one, one with pivots, offsets or pre- or post-rotation, where the sidecar
        /// keeps data for its mesh, and where a scene or prefab sets or adds what the turn would move.
        /// </summary>
        internal static Outcome AlignToBox(string modelPath, string path, bool toWorld)
        {
            var outcome = new Outcome();
            var plan = new Plan { modelPath = modelPath, alignToWorld = toWorld };
            outcome.refusal = ModelRefusal(modelPath, null);
            if (outcome.Done)
            {
                plan.model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
                var root = plan.model.transform;
                var node = string.IsNullOrEmpty(path) || path == "." ? null : CollisionHierarchyAnalyzer.Find(root, path);
                outcome.refusal = node == null ? "pick a node below the model's root: the root stands for the file" : AlignRefusal(plan, node, toWorld);
                plan.aligned = node;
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

        // Why the node cannot be turned onto its box: what it shows, the sidecar, and what scenes and prefabs set on it.
        static string AlignRefusal(Plan plan, Transform node, bool toWorld) => FrameRefusal(plan, node, toWorld, "turn", needsMesh: true);

        // Why the node's own space cannot change (a turn, a scale baked into its points) with nothing moving in the
        // scene, or, with sceneChanges, with the node itself changing on screen; change words what happens ("turn").
        static string FrameRefusal(Plan plan, Transform node, bool sceneChanges, string change, bool needsMesh)
        {
            if (node.GetComponent<SkinnedMeshRenderer>() != null) return $"'{node.name}' is skinned: its mesh follows its bones";
            var mesh = node.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
            if (mesh == null && needsMesh) return $"'{node.name}' shows no mesh of its own";
            // A bone's place is bound into the skinned meshes that use it: a change of its space would deform them.
            var skinned = plan.model.GetComponentsInChildren<SkinnedMeshRenderer>(true).FirstOrDefault(r => r.rootBone == node || (r.bones?.Contains(node) ?? false));
            if (skinned != null) return $"'{node.name}' is a bone of the skinned mesh '{skinned.name}', which its {change} would deform";
            if (mesh != null)
            {
                var other = plan.model.GetComponentsInChildren<MeshFilter>(true).FirstOrDefault(f => f.transform != node && f.sharedMesh == mesh);
                if (other != null) return $"'{other.name}' shows the mesh of '{node.name}' too, and its points would {change} with it";
            }
            if (sceneChanges && MeshNaming.LodIndex(node.name) >= 0)
                return $"'{node.name}' is a LOD level: changed alone it would part from its other levels. Keep its place instead, or change their parent";
            var data = SidecarStore.Load(plan.modelPath);
            if (mesh != null && data != null && (data.entries.Any(e => e.meshName == mesh.name) || data.collisionEntries.Any(e => e.sourceMeshName == mesh.name)))
                return $"the sidecar keeps UV2 or collision of '{mesh.name}', made for its points as they stand now";
            // The files are read as saved: unsaved references would be written by Run's save after this check.
            AssetDatabase.SaveAssets();
            string guid = AssetDatabase.AssetPathToGUID(plan.modelPath);
            // The mesh's points change: whatever shows or collides with it elsewhere (another MeshFilter, a MeshCollider,
            // an instance's own mesh set on this node's filter) would not take the node's change with them.
            var drawn = new List<long>();
            foreach (var obj in new UnityEngine.Object[] { mesh, filter })
                if (obj != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out _, out long id)) drawn.Add(id);
            var users = FileIdRebind.References(guid, drawn);
            if (users.Count > 0)
                return $"{users.Count} scene/prefab file(s) refer to the mesh of '{node.name}' or set its filter ({string.Join(", ", users.Take(3))}): " +
                    $"its points {change}, which they would not follow. Revert or remove those first";
            if (sceneChanges)
            {
                // The part changes on screen: what an instance adds changes with it, but a placement of its own would not follow.
                var placed = AssetDatabase.TryGetGUIDAndLocalFileIdentifier(node, out _, out long nodeId)
                    ? FileIdRebind.PlacementOverrides(guid, new[] { nodeId }) : new List<string>();
                return placed.Count == 0 ? null
                    : $"{placed.Count} scene/prefab file(s) override the place of '{node.name}' ({string.Join(", ", placed.Take(3))}): " +
                      $"the {change} would not reach it there. Revert those overrides first";
            }
            // Kept in place, the node's own space still changes: whatever an instance sets or adds on it would change with it,
            // and a child's placed by an instance would no longer stand where the file now keeps it.
            var ids = new List<long>();
            foreach (var obj in new UnityEngine.Object[] { node.gameObject, node })
                if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out _, out long id)) ids.Add(id);
            var files = FileIdRebind.References(guid, ids);
            if (files.Count > 0)
                return $"{files.Count} scene/prefab file(s) override, add to or refer to '{node.name}' ({string.Join(", ", files.Take(3))}): " +
                    $"what they set or added would {change} with its new space. Revert or remove those first";
            var children = new List<long>();
            foreach (Transform child in node)
                if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(child, out _, out long id)) children.Add(id);
            var moved = FileIdRebind.PlacementOverrides(guid, children);
            return moved.Count == 0 ? null
                : $"{moved.Count} scene/prefab file(s) override the place of a child of '{node.name}' ({string.Join(", ", moved.Take(3))}): " +
                  $"its values change with the {change}, and the override would put it elsewhere. Revert those overrides first";
        }

        // The node's rotation takes the turn onto its mesh's least box, found here in the file's own space; the
        // points turn back. Kept in place, its children take the turn back too; turned to the model's axes, the
        // node's axes become the model's and the children keep their values, turning with it.
        static void AlignNode(FbxNode root, Plan plan)
        {
            string path = CollisionHierarchyAnalyzer.RelativePath(plan.model.transform, plan.aligned);
            var node = FbxNodeAt(root, path)
                ?? throw new FbxStructureRefusalException($"'{plan.aligned.name}' was not found in the FBX at the place the import shows it");
            string name = node.GetName();
            var mesh = AlignedMesh(node);

            var parent = node.GetParent();
            var parentGlobal = parent != null ? FbxPolygonCopy.Affine.Of(parent.EvaluateGlobalTransform()) : FbxPolygonCopy.Affine.Identity();
            var global = FbxPolygonCopy.Affine.Of(node.EvaluateGlobalTransform());
            // The file's default inherit type takes a parent's scale after the child's turn: a product of matrices
            // only where that scale is alike along every axis. A node scaled unevenly would shear under a turn of its own.
            if (!Conformal(global.linear))
                throw new FbxStructureRefusalException($"'{name}' is scaled differently along its axes: turned inside that scale its mesh would shear");
            if (parent != null && !Conformal(parentGlobal.linear))
                throw new FbxStructureRefusalException($"'{parent.GetName()}' is scaled differently along its axes, which '{name}' would inherit otherwise once turned");
            // Under the default inherit type a parent's mirror comes after the child's own turn, not as a product of
            // matrices: the turn would land mirrored. So for the node's parent, and for the node over its own children.
            if (parent != null && Determinant(parentGlobal.linear) <= 0)
                throw new FbxStructureRefusalException($"'{parent.GetName()}' is mirrored, which '{name}' would inherit otherwise once turned");
            if (!plan.alignToWorld && node.GetChildCount() > 0 && Determinant(global.linear) <= 0)
                throw new FbxStructureRefusalException($"'{name}' is mirrored, which its children would inherit otherwise once it turns");
            if (plan.alignToWorld && Determinant(global.linear) <= 0)
                throw new FbxStructureRefusalException($"'{name}' is mirrored: turned to the model's axes it would show its other side");
            const FbxNode.EPivotSet pivot = FbxNode.EPivotSet.eSourcePivot;
            var geometric = FbxPolygonCopy.Affine.Of(new FbxAMatrix(node.GetGeometricTranslation(pivot), node.GetGeometricRotation(pivot), node.GetGeometricScaling(pivot)));
            var ungeometric = Inverse(geometric) ?? throw new FbxStructureRefusalException($"'{name}' has a geometric scaling of zero");
            var children = Enumerable.Range(0, node.GetChildCount()).Select(node.GetChild).ToList();
            if (!plan.alignToWorld) RequirePlaceableChildren(name, children);

            // The box in the node's space: the mesh's points after the geometric transform.
            var box = MinimalBox.Of(NodePoints(mesh, geometric), FanTriangles(mesh));
            var nodeLinear = Normalized(global.linear);
            var model = FbxPolygonCopy.Affine.Of(root.EvaluateGlobalTransform());
            var turn = Turn(box.axes, plan.alignToWorld ? nodeLinear : null, Normalized(model.linear));
            var turnAffine = new FbxPolygonCopy.Affine();
            Array.Copy(turn, turnAffine.linear, 9);
            var newGlobal = plan.alignToWorld ? ModelAxesAt(global, model) : FbxPolygonCopy.Affine.Then(turnAffine, global);
            double angle = Angle(turn);
            if (!plan.alignToWorld && angle < .01)
                throw new FbxStructureRefusalException($"'{name}' is square with its least box already: nothing to turn");
            if (plan.alignToWorld && angle < .01 && Same(newGlobal, global))
                throw new FbxStructureRefusalException($"'{name}' stands square with the model's axes already: nothing to turn");

            var parentInverse = Inverse(parentGlobal) ?? throw new FbxStructureRefusalException($"'{parent?.GetName()}' is scaled to zero in the FBX");
            var local = Local(name, FbxPolygonCopy.Affine.Then(newGlobal, parentInverse));
            var newInverse = Inverse(newGlobal) ?? throw new FbxStructureRefusalException($"'{name}' is scaled to zero in the FBX");
            var childLocals = new List<(FbxNode child, (FbxVector4 t, FbxVector4 r, FbxVector4 s) values)>();
            if (!plan.alignToWorld)
                foreach (var child in children)
                    childLocals.Add((child, Local(child.GetName(), FbxPolygonCopy.Affine.Then(FbxPolygonCopy.Affine.Of(child.EvaluateGlobalTransform()), newInverse))));

            // The points turn back inside the node: through the geometric transform into the node's space, back by the turn, out again.
            var inverseTurn = new FbxPolygonCopy.Affine();
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++) inverseTurn.linear[r * 3 + c] = turn[c * 3 + r];
            TurnMesh(mesh, FbxPolygonCopy.Affine.Then(FbxPolygonCopy.Affine.Then(geometric, inverseTurn), ungeometric));
            Set(node, local);
            foreach (var (child, values) in childLocals) Set(child, values);
            plan.removedWords = plan.alignToWorld
                ? $"'{name}' turned to the model's axes, its mesh square with them"
                : $"'{name}' turned {angle:0.##}° onto its least box, its mesh square with it and nothing moved in the scene";
        }

        // The node's mesh, refused where the node's transform or its mesh cannot take a turn of its own.
        static FbxMesh AlignedMesh(FbxNode node)
        {
            string name = node.GetName();
            string why = PlacementRefusal(node);
            if (why != null) throw new FbxStructureRefusalException($"'{name}' {why}; its axes cannot be turned");
            for (var at = node; at != null; at = at.GetParent())
                if (FbxStructureEdit.HasTransformAnimation(at))
                    throw new FbxStructureRefusalException($"'{name}': '{at.GetName()}' is animated; a turn written for the pose the file stands in would not hold");
            var mesh = node.GetMesh() ?? throw new FbxStructureRefusalException($"'{name}' shows no mesh in the FBX");
            if (mesh.GetNodeCount() != 1) throw new FbxStructureRefusalException($"the mesh of '{name}' is shown by {mesh.GetNodeCount()} nodes");
            if (FbxStructureEdit.HasDeformers(mesh)) throw new FbxStructureRefusalException($"'{name}' is skinned or deformed");
            return mesh;
        }

        // Children that keep their place take new values: each must be a translation, rotation and scaling alone.
        static void RequirePlaceableChildren(string name, List<FbxNode> children)
        {
            foreach (var child in children)
            {
                string why = PlacementRefusal(child);
                if (why != null) throw new FbxStructureRefusalException($"'{child.GetName()}', a child of '{name}', {why}; it could not keep its place");
            }
        }

        // The model's axes at the node's uniform scale, the node where it stands.
        static FbxPolygonCopy.Affine ModelAxesAt(FbxPolygonCopy.Affine global, FbxPolygonCopy.Affine model)
        {
            var placed = new FbxPolygonCopy.Affine();
            double scale = Math.Sqrt(global.linear[0] * global.linear[0] + global.linear[3] * global.linear[3] + global.linear[6] * global.linear[6]);
            var axes = Normalized(model.linear);
            for (int i = 0; i < 9; i++) placed.linear[i] = axes[i] * scale;
            Array.Copy(global.translation, placed.translation, 3);
            return placed;
        }

        // A place as a translation, an XYZ rotation and a scaling the SDK gives back as that place, or a refusal.
        static (FbxVector4 t, FbxVector4 r, FbxVector4 s) Local(string name, FbxPolygonCopy.Affine local)
        {
            if (!Decompose(local.linear, out var scaling, out var euler))
                throw new FbxStructureRefusalException($"'{name}' would need a shear (a turn inside a scale that differs along its axes)");
            var t = new FbxVector4(local.translation[0], local.translation[1], local.translation[2], 1);
            var r = new FbxVector4(euler[0], euler[1], euler[2], 0);
            var s = new FbxVector4(scaling[0], scaling[1], scaling[2], 0);
            if (!Same(FbxPolygonCopy.Affine.Of(new FbxAMatrix(t, r, s)), local))
                throw new FbxStructureRefusalException($"'{name}': its turned place could not be written as a translation, rotation and scaling");
            return (t, r, s);
        }

        static void Set(FbxNode node, (FbxVector4 t, FbxVector4 r, FbxVector4 s) values)
        {
            node.LclTranslation.Set(new FbxDouble3(values.t.X, values.t.Y, values.t.Z));
            node.LclRotation.Set(new FbxDouble3(values.r.X, values.r.Y, values.r.Z));
            node.LclScaling.Set(new FbxDouble3(values.s.X, values.s.Y, values.s.Z));
        }

        static Vector3[] NodePoints(FbxMesh mesh, FbxPolygonCopy.Affine geometric)
        {
            var raw = FbxStructureEdit.ControlPoints(mesh);
            var points = new Vector3[raw.Length / 3];
            var v = new double[3];
            for (int i = 0; i < points.Length; i++)
            {
                v[0] = raw[i * 3]; v[1] = raw[i * 3 + 1]; v[2] = raw[i * 3 + 2];
                geometric.Point(v);
                points[i] = new Vector3((float)v[0], (float)v[1], (float)v[2]);
            }
            return points;
        }

        // The polygons as fans of control points: what the box's flat directions are weighed by.
        static int[] FanTriangles(FbxMesh mesh)
        {
            var triangles = new List<int>();
            for (int p = 0; p < mesh.GetPolygonCount(); p++)
            {
                int size = mesh.GetPolygonSize(p);
                for (int c = 1; c + 1 < size; c++)
                {
                    triangles.Add(mesh.GetPolygonVertex(p, 0));
                    triangles.Add(mesh.GetPolygonVertex(p, c));
                    triangles.Add(mesh.GetPolygonVertex(p, c + 1));
                }
            }
            return triangles.ToArray();
        }

        /// <summary>
        /// The turn (a rotation, row by row, its columns the box's axes) that takes the node's axes onto the box's,
        /// the box's axes given the places that turn the least: against the node's own axes (<paramref name="node"/>
        /// null), else the part's turn in the scene against the model's axes (<paramref name="node"/> and
        /// <paramref name="model"/> the global rotations).
        /// </summary>
        internal static double[] Turn(Vector3[] axes, double[] node, double[] model)
        {
            double[] best = null;
            double bestScore = double.MinValue;
            int[][] orders = { new[] { 0, 1, 2 }, new[] { 0, 2, 1 }, new[] { 1, 0, 2 }, new[] { 1, 2, 0 }, new[] { 2, 0, 1 }, new[] { 2, 1, 0 } };
            foreach (var order in orders)
                for (int signs = 0; signs < 8; signs++)
                {
                    var m = new double[9];
                    for (int c = 0; c < 3; c++)
                    {
                        var axis = axes[order[c]] * ((signs >> c & 1) == 0 ? 1 : -1);
                        m[c] = axis.x; m[3 + c] = axis.y; m[6 + c] = axis.z;
                    }
                    if (Determinant(m) <= 0) continue;
                    double score = Score(m, node, model);
                    if (score > bestScore + 1e-9)
                    {
                        bestScore = score;
                        best = m;
                    }
                }
            return best;
        }

        // How near the turn's columns stand to the node's axes (node null), or, turned by the node, to the model's.
        static double Score(double[] m, double[] node, double[] model)
        {
            double score = 0;
            for (int c = 0; c < 3; c++)
            {
                double x = m[c], y = m[3 + c], z = m[6 + c];
                if (node == null)
                {
                    score += m[c * 4];
                    continue;
                }
                double sx = node[0] * x + node[1] * y + node[2] * z;
                double sy = node[3] * x + node[4] * y + node[5] * z;
                double sz = node[6] * x + node[7] * y + node[8] * z;
                score += model[c] * sx + model[3 + c] * sy + model[6 + c] * sz;
            }
            return score;
        }

        // A rotation's angle in degrees.
        static double Angle(double[] rotation)
        {
            double cos = (rotation[0] + rotation[4] + rotation[8] - 1) / 2;
            return Math.Acos(Math.Max(-1, Math.Min(1, cos))) * 180 / Math.PI;
        }

        // The columns at unit length: a conformal map's turn (and mirror).
        static double[] Normalized(double[] m)
        {
            var n = (double[])m.Clone();
            for (int c = 0; c < 3; c++)
            {
                double length = Math.Sqrt(m[c] * m[c] + m[3 + c] * m[3 + c] + m[6 + c] * m[6 + c]);
                if (length <= 0) continue;
                n[c] /= length; n[3 + c] /= length; n[6 + c] /= length;
            }
            return n;
        }

        // Every control point by the map, and every layer's normals (by its inverse transpose), tangents and binormals.
        static void TurnMesh(FbxMesh mesh, FbxPolygonCopy.Affine map)
        {
            var v = new double[3];
            for (int i = 0; i < mesh.GetControlPointsCount(); i++)
            {
                var p = mesh.GetControlPointAt(i);
                v[0] = p.X; v[1] = p.Y; v[2] = p.Z;
                map.Point(v);
                mesh.SetControlPointAt(new FbxVector4(v[0], v[1], v[2], p.W), i);
            }
            var inverse = map.Inverse().linear;
            var normalMap = new FbxPolygonCopy.Affine();
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++) normalMap.linear[r * 3 + c] = inverse[c * 3 + r];
            for (int l = 0; l < mesh.GetLayerCount(); l++)
            {
                var layer = mesh.GetLayer(l);
                if (layer == null) continue;
                TurnVectors(layer.GetNormals(), normalMap);
                TurnVectors(layer.GetTangents(), map);
                TurnVectors(layer.GetBinormals(), map);
            }
        }

        static void TurnVectors(FbxLayerElementTemplateFbxVector4 element, FbxPolygonCopy.Affine map)
        {
            if (element == null) return;
            var direct = element.GetDirectArray();
            var v = new double[3];
            for (int i = 0; i < direct.GetCount(); i++)
            {
                var value = direct.GetAt(i);
                v[0] = value.X; v[1] = value.Y; v[2] = value.Z;
                map.Direction(v);
                direct.SetAt(i, new FbxVector4(v[0], v[1], v[2], value.W));
            }
        }
    }
}
#endif
