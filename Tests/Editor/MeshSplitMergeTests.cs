using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.MeshLab.Tests
{
    // Editor-only (Unity objects): runs in the Unity test runner, not the console harness.
    public class MeshSplitMergeTests
    {
        readonly List<Object> created = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in created) if (o) Object.DestroyImmediate(o);
            created.Clear();
        }

        static Mesh Quad(float x0, int submeshes)
        {
            var m = new Mesh { name = "Quad" };
            m.vertices = new[] { new Vector3(x0, 0, 0), new Vector3(x0 + 1, 0, 0), new Vector3(x0 + 1, 1, 0), new Vector3(x0, 1, 0) };
            m.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
            m.tangents = new[] { new Vector4(1, 0, 0, 1), new Vector4(1, 0, 0, 1), new Vector4(1, 0, 0, 1), new Vector4(1, 0, 0, 1) };
            m.colors = new[] { Color.red, Color.green, Color.blue, Color.white };
            m.uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
            m.uv2 = new[] { Vector2.one * 0.5f, Vector2.one * 0.5f, Vector2.one * 0.5f, Vector2.one * 0.5f };
            m.subMeshCount = submeshes;
            if (submeshes == 1) m.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0);
            else { m.SetTriangles(new[] { 0, 1, 2 }, 0); m.SetTriangles(new[] { 0, 2, 3 }, 1); }
            return m;
        }

        static int Width(Mesh mesh, VertexAttribute channel) => mesh.GetVertexAttributeDimension(channel);

        [Test]
        public void ExtractSubmeshes_CompactsVerticesAndKeepsEveryAttribute()
        {
            var source = Quad(0, 2); created.Add(source);
            source.SetUVs(2, new[] { Vector3.right, Vector3.up, Vector3.forward, Vector3.one });
            source.SetUVs(3, new[] { Vector4.zero, Vector4.zero, Vector4.zero, Vector4.one });
            var part = MeshSplitMerge.ExtractSubmeshes(source, new[] { 1 }); created.Add(part);
            Assert.AreEqual((2, 3, 4), (Width(part, VertexAttribute.TexCoord1), Width(part, VertexAttribute.TexCoord2), Width(part, VertexAttribute.TexCoord3)));
            var wide = new List<Vector4>();
            part.GetUVs(3, wide);
            CollectionAssert.AreEqual(new[] { Vector4.zero, Vector4.zero, Vector4.one }, wide);
            Assert.AreEqual(3, part.vertexCount);
            Assert.AreEqual(3, part.normals.Length); Assert.AreEqual(3, part.tangents.Length); Assert.AreEqual(3, part.colors.Length);
            Assert.AreEqual(3, part.uv.Length); Assert.AreEqual(3, part.uv2.Length);
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, part.GetTriangles(0));
            Assert.AreEqual(Color.red, part.colors[0]); Assert.AreEqual(Color.blue, part.colors[1]); Assert.AreEqual(Color.white, part.colors[2]);
        }

        [Test]
        public void Combine_MirroredPartFlipsWindingAndHandedness()
        {
            var a = Quad(0, 1); created.Add(a);
            var b = Quad(2, 1); created.Add(b);
            var mirror = Matrix4x4.Scale(new Vector3(-1, 1, 1));
            var merged = MeshSplitMerge.Combine(new List<(Mesh, Matrix4x4)> { (a, Matrix4x4.identity), (b, mirror) }, "M"); created.Add(merged);
            var tris = merged.triangles;
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 0, 2, 3 }, new List<int>(tris).GetRange(0, 6), "the first part keeps its winding");
            CollectionAssert.AreEqual(new[] { 4, 6, 5, 4, 7, 6 }, new List<int>(tris).GetRange(6, 6), "the mirrored part is re-wound");
            Assert.AreEqual(1f, merged.tangents[0].w);
            Assert.AreEqual(-1f, merged.tangents[4].w, "handedness flips with the mirror");
            Assert.AreEqual(Vector3.back, merged.normals[4], "a mirror across X leaves a -Z normal alone");
            Assert.AreEqual(-3f, merged.vertices[5].x, 1e-5f);
        }

        [Test]
        public void SplitAndMerge_RoundTripThroughALodGroup()
        {
            var root = new GameObject("Asset"); created.Add(root);
            var lodGroup = root.AddComponent<LODGroup>();
            var mat = new Material(Shader.Find("Standard")) { name = "Surface" }; created.Add(mat);
            var go = new GameObject("Asset_LOD0"); created.Add(go);
            go.transform.SetParent(root.transform, false);
            var mesh = Quad(0, 2); created.Add(mesh);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>(); mr.sharedMaterials = new[] { mat, mat };
            go.layer = 5;
            go.tag = "Finish";
            lodGroup.SetLODs(new[] { new LOD(0.1f, new Renderer[] { mr }) });
            var attachment = new GameObject("Attachment"); created.Add(attachment);
            attachment.transform.SetParent(go.transform, false);

            var hub = ScriptableObject.CreateInstance<UvToolHub>(); created.Add(hub);
            var ctx = (UvToolContext)typeof(UvToolHub).GetField("ctx",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(hub);
            ctx.Refresh(lodGroup);
            var report = MeshSplitMerge.Scan(ctx);
            Assert.AreEqual(1, report.split.Count); Assert.AreEqual(0, report.merge.Count);

            Assert.AreEqual(1, MeshSplitMerge.SplitByMaterial(ctx, report.split, "test split"));
            Assert.AreEqual(2, lodGroup.GetLODs()[0].renderers.Length, "both children took the source's LOD slot");
            Assert.IsTrue(go != null && go.GetComponent<MeshRenderer>() == null, "a source with children stays as a bare container");
            Assert.AreSame(go.transform, attachment.transform.parent, "its child is kept");
            foreach (var r in lodGroup.GetLODs()[0].renderers)
                Assert.AreEqual((5, "Finish"), (r.gameObject.layer, r.gameObject.tag), "a part is found and drawn where its source was");
            Object.DestroyImmediate(go);
            foreach (var r in lodGroup.GetLODs()[0].renderers) { created.Add(r.gameObject); created.Add(r.GetComponent<MeshFilter>().sharedMesh); Assert.That(r.name, Does.EndWith("_LOD0")); }

            ctx.Refresh(lodGroup);
            report = MeshSplitMerge.Scan(ctx);
            Assert.AreEqual(0, report.split.Count); Assert.AreEqual(1, report.merge.Count); Assert.AreEqual(2, report.merge[0].entries.Count);
            UnityEditor.Undo.FlushUndoRecordObjects();
            UnityEditor.Undo.IncrementCurrentGroup(); // Separate the two simulated user actions.
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "test merge"));
            var renderers = lodGroup.GetLODs()[0].renderers;
            Assert.AreEqual(1, renderers.Length);
            var merged = renderers[0].GetComponent<MeshFilter>().sharedMesh; created.Add(merged);
            Assert.AreEqual("Asset_Surface_LOD0", renderers[0].name, "Merge preserves the first split renderer base and its material qualifier");
            Assert.AreEqual(6, merged.vertexCount); Assert.AreEqual(6, merged.triangles.Length);
            Assert.AreEqual(6, merged.tangents.Length); Assert.AreEqual(6, merged.colors.Length); Assert.AreEqual(6, merged.uv2.Length, "UV2 survives the merge");
            ctx.Refresh(lodGroup);
            Assert.AreSame(merged, renderers[0].GetComponent<MeshFilter>().sharedMesh,
                "the hub's real restore callback preserves merged geometry on every refresh");
            UnityEditor.Undo.FlushUndoRecordObjects();
            UnityEditor.Undo.PerformUndo();
            Assert.AreEqual(2, lodGroup.GetLODs()[0].renderers.Length);
            Assert.IsTrue(merged == null, "Undo also removes the generated merge mesh");
        }

        // A crate whose LODGroup is on the object that draws LOD0, a layout of its own: its mesh, and a child in LOD0 or LOD1.
        UvToolContext CrateThatDrawsLod0(int submeshes, string child, out LODGroup group)
        {
            var root = new GameObject("Crate"); created.Add(root);
            var mat = new Material(Shader.Find("Standard")) { name = "Surface" }; created.Add(mat);
            Renderer Draw(GameObject go, float x, int parts)
            {
                var mesh = Quad(x, parts); created.Add(mesh);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = go.AddComponent<MeshRenderer>();
                renderer.sharedMaterials = parts == 1 ? new[] { mat } : new[] { mat, mat };
                return renderer;
            }
            var own = Draw(root, 0, submeshes);
            var go = new GameObject(child);
            go.transform.SetParent(root.transform, false);
            var other = Draw(go, 2, 1);
            group = root.AddComponent<LODGroup>();
            group.SetLODs(MeshNaming.LodIndex(child) == 0
                ? new[] { new LOD(0.1f, new[] { own, other }) }
                : new[] { new LOD(0.5f, new[] { own }), new LOD(0.1f, new[] { other }) });
            var ctx = new UvToolContext();
            ctx.Refresh(group);
            return ctx;
        }

        [Test]
        public void SplitOfTheLodGroupsOwnMeshKeepsItsPartsInsideTheModel()
        {
            var ctx = CrateThatDrawsLod0(2, "Crate_LOD1", out var group);
            group.transform.position = new Vector3(3, 0, 0);

            Assert.AreEqual(1, MeshSplitMerge.SplitByMaterial(ctx, MeshSplitMerge.Scan(ctx).split, "test split"));

            Assert.AreSame(group, ctx.LodGroup, "the model is still shown by its LODGroup");
            Assert.IsNull(group.GetComponent<MeshRenderer>());
            var parts = group.GetLODs()[0].renderers;
            Assert.AreEqual(2, parts.Length);
            foreach (var part in parts)
            {
                created.Add(part.GetComponent<MeshFilter>().sharedMesh);
                Assert.AreSame(group.transform, part.transform.parent, "a part outside the model stays behind when it is moved");
                Assert.AreEqual(new Vector3(3, 0, 0), part.transform.position);
            }
            Assert.AreEqual(3, ctx.MeshEntries.Count, "the two parts and LOD1");
            var issues = new List<CleanupScene.Issue>();
            CleanupScene.Scan(group.transform, group, issues);
            Assert.IsEmpty(issues.ConvertAll(i => CleanupFindings.Line(i)), "the parts are named for their level, and the split makes no fault for Scene to find");
        }

        [Test]
        public void AMergeTakesTheFilesMeshOfAnObjectWhoseOwnIsGone()
        {
            var ctx = CrateThatDrawsLod0(1, "Lid_LOD0", out var group);
            var report = MeshSplitMerge.Scan(ctx);
            var first = report.merge[0].entries[0];
            first.fbxMesh = first.originalMesh;
            first.originalMesh = new Mesh();
            Object.DestroyImmediate(first.originalMesh);

            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "test merge"), "both objects have a mesh to merge");

            var merged = group.GetComponent<MeshFilter>().sharedMesh; created.Add(merged);
            Assert.AreEqual(8, merged.vertexCount, "the first object's mesh is in the merge");
        }

        [Test]
        public void MergeIntoTheLodGroupsOwnObjectKeepsTheModelsName()
        {
            var ctx = CrateThatDrawsLod0(1, "Lid_LOD0", out var group);
            var report = MeshSplitMerge.Scan(ctx);
            Assert.AreSame(group.transform, report.merge[0].entries[0].renderer.transform, "the LODGroup's own object is the one kept");
            Assert.AreEqual(("Crate", "Crate_LOD0"), MeshSplitMerge.MergedNames(ctx, report.merge[0]));

            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "test merge"));

            var merged = group.GetComponent<MeshFilter>().sharedMesh; created.Add(merged);
            Assert.AreEqual(8, merged.vertexCount);
            Assert.AreEqual("Crate", group.name, "the root's name is the whole model's");
            Assert.AreEqual("Crate_LOD0", merged.name);
            var issues = new List<CleanupScene.Issue>();
            CleanupScene.Scan(group.transform, group, issues);
            Assert.IsFalse(issues.Exists(i => i.kind == CleanupScene.Issue.Kind.InvalidRootName), "the merge makes no fault for Scene to find");
        }
    }
}
