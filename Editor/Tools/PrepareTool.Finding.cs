// PrepareTool.Finding.cs — a mesh finding of the Prepare tab drawn on the model in the Scene view: the faces, edges or
// vertices it is about (FindingGeometry), over everything else, with the view framed on them. Only an object in a scene
// has a place there; the selection is left as it is, since the tab's runs go by it.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class PrepareTool
    {
        string shownKey;
        Transform shownNode;
        SkinnedMeshRenderer shownSkin;   // its pose is read again at each repaint: bones and animation previews move it
        FindingShape shownShape;
        string shownLabel;
        const int MaxDrawn = 4000;

        void HideFinding()
        {
            shownKey = null; shownNode = null; shownShape = null; shownLabel = null; shownSkin = null;
            SceneView.RepaintAll();
            Repaint();
        }

        const string OnlyInAScene = "Only for an object in a scene: put the model in a scene, select that object and preview it.";

        // Points out the node the finding is about in the Hierarchy and draws the finding on it.
        void ShowFinding(string key, PrepareTarget target, PrepareLine line)
        {
            HideFinding();
            var node = SubjectNode(target, line.subject);
            if (node == null || !node.scene.IsValid()) return;
            EditorGUIUtility.PingObject(node);
            var mesh = SubjectMesh(node, line.subject, out var skinned);
            if (mesh == null) return;
            var requirements = PrepareRunner.Chain(target).Recipe?.requirements;
            var readable = MeshAccess.Readable(mesh, out bool isCopy);
            FindingShape shape;
            try { shape = FindingGeometry.Build(line.check, readable, requirements); }
            finally { if (isCopy) UnityEngine.Object.DestroyImmediate(readable); }
            if (shape == null || shape.IsEmpty)
            {
                UvtLog.Info($"[{PrepareRunner.Tag}] {line.subject}: nothing of '{line.check}' is left on the mesh to draw; run Preview again");
                return;
            }
            if (skinned != null) Pose(shape, skinned);
            shownKey = key; shownNode = node.transform; shownShape = shape; shownSkin = skinned;
            shownLabel = $"{line.check}: {line.message}";
            Frame(shownNode, shape);
            SceneView.RepaintAll();
            Repaint();
        }

        // The mesh a finding is about: the node's render mesh or a collider's (a collision mesh is
        // checked too), the one the subject names when the node carries several.
        static Mesh SubjectMesh(GameObject node, string subject, out SkinnedMeshRenderer skinned)
        {
            skinned = null;
            var meshes = new List<Mesh>();
            if (node.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null) meshes.Add(filter.sharedMesh);
            if (node.TryGetComponent(out SkinnedMeshRenderer renderer) && renderer.sharedMesh != null) meshes.Add(renderer.sharedMesh);
            meshes.AddRange(node.GetComponents<MeshCollider>().Select(c => c.sharedMesh).Where(m => m != null));
            if (meshes.Count == 0) return null;
            // 'path' (mesh 'Name'): the second quoted name; without it the mesh is named as its node.
            var quoted = (subject ?? "").Split('\'');
            string name = quoted.Length > 3 ? quoted[3] : node.name;
            var mesh = meshes.FirstOrDefault(m => m.name == name) ?? meshes[0];
            if (renderer != null && renderer.sharedMesh == mesh) skinned = renderer;
            return mesh;
        }

        // A skinned mesh is drawn where it is rendered: its vertices in the current pose, not in
        // the bind pose its shared mesh holds. The bake keeps the vertex order.
        static void Pose(FindingShape shape, SkinnedMeshRenderer skinned)
        {
            var baked = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                skinned.BakeMesh(baked, true);
                if (baked.vertexCount == shape.positions.Length) shape.positions = baked.vertices;
            }
            finally { UnityEngine.Object.DestroyImmediate(baked); }
        }

        static void Frame(Transform node, FindingShape shape)
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null) return;
            bool any = false;
            var bounds = new Bounds();
            foreach (int i in shape.Vertices())
            {
                var p = node.TransformPoint(shape.positions[i]);
                if (any) bounds.Encapsulate(p);
                else { bounds = new Bounds(p, Vector3.zero); any = true; }
            }
            if (!any) return;
            // A single vertex or a sliver frames to nothing: keep some of the model around it.
            float room = Mathf.Max(bounds.size.magnitude, .25f);
            bounds.Expand(room);
            view.Frame(bounds, false);
        }

        void DrawFinding()
        {
            if (shownShape == null) return;
            if (shownNode == null) { HideFinding(); return; }
            var shape = shownShape;
            if (shownSkin != null) Pose(shape, shownSkin);
            var zTest = Handles.zTest;
            var color = Handles.color;
            Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
            Vector3 P(int i) => shownNode.TransformPoint(shape.positions[i]);
            Handles.color = PreparePalette.FindingFill;
            for (int t = 0; t + 2 < shape.triangles.Count && t < MaxDrawn * 3; t += 3)
                Handles.DrawAAConvexPolygon(P(shape.triangles[t]), P(shape.triangles[t + 1]), P(shape.triangles[t + 2]));
            Handles.color = PreparePalette.FindingLine;
            for (int t = 0; t + 2 < shape.triangles.Count && t < MaxDrawn * 3; t += 3)
                Handles.DrawAAPolyLine(2f, P(shape.triangles[t]), P(shape.triangles[t + 1]), P(shape.triangles[t + 2]), P(shape.triangles[t]));
            for (int e = 0; e + 1 < shape.edges.Count && e < MaxDrawn * 2; e += 2)
                Handles.DrawAAPolyLine(4f, P(shape.edges[e]), P(shape.edges[e + 1]));
            for (int k = 0; k < shape.points.Count && k < MaxDrawn; ++k)
            {
                var p = P(shape.points[k]);
                Handles.DotHandleCap(0, p, Quaternion.identity, HandleUtility.GetHandleSize(p) * .04f, EventType.Repaint);
            }
            Handles.Label(shownNode.position, shownLabel, EditorStyles.whiteBoldLabel);
            Handles.color = color;
            Handles.zTest = zTest;
        }

        static GameObject SubjectNode(PrepareTarget target, string subject)
        {
            var root = target.SceneObject;
            if (root == null) return null;
            string path = PrepareHelp.SubjectPath(subject);
            if (string.IsNullOrEmpty(path) || path == root.name) return root;
            var node = root.transform.Find(path);
            // A part (a LOD chain's subject) is named by its group key: its first node.
            if (node == null)
                node = root.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t != root.transform && MeshNaming.GroupKey(t.name) == path);
            return node != null ? node.gameObject : root;
        }
    }
}
