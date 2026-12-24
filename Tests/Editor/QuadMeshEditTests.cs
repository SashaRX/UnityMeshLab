using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>What edits a mesh leaves the quads of a model imported with Keep Quads quads.</summary>
    public class QuadMeshEditTests
    {
        readonly List<Object> created = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in created) if (o) Object.DestroyImmediate(o);
            created.Clear();
        }

        T Keep<T>(T made) where T : Object { created.Add(made); return made; }

        Mesh QuadsAndTriangle() => Keep(MeshFacesTests.QuadsAndTriangle());

        // Every face by its corners' positions, in order.
        static List<string> Faces(Mesh mesh, int submesh)
        {
            int corners = mesh.GetTopology(submesh) == MeshTopology.Quads ? 4 : 3;
            var positions = mesh.vertices; var indices = mesh.GetIndices(submesh);
            return Enumerable.Range(0, indices.Length / corners)
                .Select(f => string.Join(" ", Enumerable.Range(0, corners).Select(k => positions[indices[f * corners + k]].ToString("F3")))).ToList();
        }

        [Test]
        public void OptimizeMeshJoinsVerticesAndKeepsTheQuads()
        {
            const int side = 6;
            var mesh = Keep(new Mesh { name = "Grid" });
            var positions = new List<Vector3>();
            for (int y = 0; y < side; y++)
                for (int x = 0; x < side; x++)
                    positions.AddRange(new[] { new Vector3(x, y, 0), new Vector3(x + 1, y, 0), new Vector3(x + 1, y + 1, 0), new Vector3(x, y + 1, 0) });
            int triangle = positions.Count;
            positions.AddRange(new[] { new Vector3(9, 0, 0), new Vector3(10, 0, 0), new Vector3(9, 1, 0) });
            mesh.SetVertices(positions);
            mesh.uv = positions.Select(p => new Vector2(p.x, p.y)).ToArray();
            mesh.normals = positions.Select(_ => Vector3.back).ToArray();
            mesh.subMeshCount = 2;
            mesh.SetIndices(Enumerable.Range(0, triangle).ToArray(), MeshTopology.Quads, 0);
            mesh.SetIndices(new[] { triangle, triangle + 1, triangle + 2 }, MeshTopology.Triangles, 1);
            var before = Faces(mesh, 0);

            var result = MeshOptimizer.Optimize(mesh);

            Assert.IsTrue(result.ok, result.error);
            Assert.AreEqual((side + 1) * (side + 1) + 3, mesh.vertexCount, "the corners of neighbouring quads are joined");
            Assert.AreEqual(MeshTopology.Quads, mesh.GetTopology(0));
            Assert.AreEqual(MeshTopology.Triangles, mesh.GetTopology(1));
            CollectionAssert.AreEquivalent(before, Faces(mesh, 0));
        }

        [Test]
        public void OptimizeMeshLeavesAMeshWithLinesAsItIs()
        {
            var mesh = QuadsAndTriangle();
            mesh.SetIndices(new[] { 8, 9, 9, 10 }, MeshTopology.Lines, 1);
            var result = MeshOptimizer.Optimize(mesh);
            Assert.IsFalse(result.ok);
            StringAssert.Contains("lines or points", result.error);
            Assert.AreEqual(MeshTopology.Lines, mesh.GetTopology(1));
            Assert.AreEqual(8, mesh.GetIndexCount(0));
        }

        [Test]
        public void UnusedVerticesGoAndTheQuadsStay()
        {
            var mesh = QuadsAndTriangle();
            mesh.SetIndices(new[] { 4, 5, 6, 7 }, MeshTopology.Quads, 0);
            var before = Faces(mesh, 0);
            Assert.AreEqual(4, MeshHygieneUtility.CompactVertices(mesh));
            Assert.AreEqual(7, mesh.vertexCount);
            Assert.AreEqual(MeshTopology.Quads, mesh.GetTopology(0));
            CollectionAssert.AreEqual(before, Faces(mesh, 0));
            Assert.AreEqual(MeshTopology.Triangles, mesh.GetTopology(1));
        }

        [Test]
        public void ARepeatedQuadIsFoundWhicheverCornerItStartsFrom()
        {
            var mesh = QuadsAndTriangle();
            // The second is the first from its next corner, the third is the first turned over.
            mesh.SetIndices(new[] { 0, 1, 2, 3, 1, 2, 3, 0, 3, 2, 1, 0, 4, 5, 6, 7 }, MeshTopology.Quads, 0);
            Assert.AreEqual(2, MeshHygieneUtility.CountDuplicateFaces(mesh), "one quad, two triangles");
            Assert.AreEqual(2, MeshHygieneUtility.RemoveDuplicateFaces(mesh));
            Assert.AreEqual(MeshTopology.Quads, mesh.GetTopology(0));
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 3, 2, 1, 0, 4, 5, 6, 7 }, mesh.GetIndices(0));
            Assert.AreEqual(0, MeshHygieneUtility.CountDuplicateFaces(mesh));
        }

        [Test]
        public void MergedPartsKeepTheirQuadsApartFromTheirTriangles()
        {
            var a = QuadsAndTriangle(); var b = QuadsAndTriangle();
            var merged = Keep(MeshSplitMerge.Combine(new List<(Mesh, Matrix4x4)> {
                (a, Matrix4x4.identity), (b, Matrix4x4.Scale(new Vector3(-1, 1, 1))) }, "M"));
            Assert.AreEqual(2, merged.subMeshCount);
            Assert.AreEqual(MeshTopology.Quads, merged.GetTopology(0));
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 11, 14, 13, 12, 15, 18, 17, 16 }, merged.GetIndices(0));
            Assert.AreEqual(MeshTopology.Triangles, merged.GetTopology(1));
            CollectionAssert.AreEqual(new[] { 8, 9, 10, 19, 21, 20 }, merged.GetIndices(1));
        }

        [Test]
        public void TheQuadsAndTrianglesOfOneMaterialAreOnePart()
        {
            var a = Keep(new Material(Shader.Find("Hidden/Internal-Colored")) { name = "A" });
            var b = Keep(new Material(a) { name = "B" });
            var mesh = QuadsAndTriangle();
            CollectionAssert.AreEqual(new[] { 0, 1 }, SubmeshTopology.MaterialParts(mesh, new[] { a, a }).Single());
            Assert.AreEqual(2, SubmeshTopology.MaterialParts(mesh, new[] { a, b }).Count);
            Assert.AreEqual(2, SubmeshTopology.MaterialParts(mesh, new Material[] { null, null }).Count);
            mesh.SetIndices(mesh.GetTriangles(0), MeshTopology.Triangles, 0);
            Assert.AreEqual(2, SubmeshTopology.MaterialParts(mesh, new[] { a, a }).Count, "two submeshes of triangles are the author's own");
        }

        [Test]
        public void SplitTakesTheQuadsAndTrianglesOfAMaterialTogetherAndMergeTakesThemBack()
        {
            var a = Keep(new Material(Shader.Find("Hidden/Internal-Colored")) { name = "A" });
            var b = Keep(new Material(a) { name = "B" });
            var root = Keep(new GameObject("Asset"));
            var group = root.AddComponent<LODGroup>();
            var go = Keep(new GameObject("Asset_LOD0"));
            go.transform.SetParent(root.transform, false);
            var mesh = QuadsAndTriangle();
            mesh.subMeshCount = 3;
            mesh.SetIndices(new[] { 0, 1, 2, 3 }, MeshTopology.Quads, 0);
            mesh.SetIndices(new[] { 8, 9, 10 }, MeshTopology.Triangles, 1);
            mesh.SetIndices(new[] { 4, 5, 6, 7 }, MeshTopology.Quads, 2);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>(); renderer.sharedMaterials = new[] { a, a, b };
            group.SetLODs(new[] { new LOD(.1f, new Renderer[] { renderer }) });
            var hub = Keep(ScriptableObject.CreateInstance<UvToolHub>());
            var ctx = (UvToolContext)typeof(UvToolHub).GetField("ctx",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(hub);

            ctx.Refresh(group);
            Assert.AreEqual(1, MeshSplitMerge.SplitByMaterial(ctx, MeshSplitMerge.Scan(ctx).split, "test split"));
            var parts = group.GetLODs()[0].renderers;
            foreach (var part in parts) { Keep(part.gameObject); Keep(part.GetComponent<MeshFilter>().sharedMesh); }
            CollectionAssert.AreEquivalent(new[] { "Asset_A_LOD0", "Asset_B_LOD0" }, parts.Select(p => p.name));
            var first = parts.Single(p => p.name == "Asset_A_LOD0");
            CollectionAssert.AreEqual(new[] { a, a }, first.sharedMaterials);
            var made = first.GetComponent<MeshFilter>().sharedMesh;
            Assert.AreEqual(MeshTopology.Quads, made.GetTopology(0)); Assert.AreEqual(MeshTopology.Triangles, made.GetTopology(1));
            Assert.AreEqual(7, made.vertexCount);

            parts.Single(p => p.name == "Asset_B_LOD0").sharedMaterial = a;
            ctx.Refresh(group);
            var scan = MeshSplitMerge.Scan(ctx);
            Assert.AreEqual(0, scan.split.Count, "one material: nothing to split");
            Assert.AreEqual(1, scan.merge.Count);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, scan.merge, "test merge"));
            var merged = group.GetLODs()[0].renderers.Single();
            var result = Keep(merged.GetComponent<MeshFilter>().sharedMesh);
            CollectionAssert.AreEqual(new[] { a, a }, merged.sharedMaterials);
            Assert.AreEqual(8, result.GetIndexCount(0)); Assert.AreEqual(MeshTopology.Quads, result.GetTopology(0));
            Assert.AreEqual(3, result.GetIndexCount(1)); Assert.AreEqual(MeshTopology.Triangles, result.GetTopology(1));
        }

        MeshEntry Entry(int lod, Mesh mesh, params Material[] materials)
        {
            var go = Keep(new GameObject("Box_LOD" + lod));
            var filter = go.AddComponent<MeshFilter>(); filter.sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>(); renderer.sharedMaterials = materials;
            return new MeshEntry { renderer = renderer, meshFilter = filter, originalMesh = mesh, lodIndex = lod, meshGroupKey = "Box" };
        }

        [Test]
        public void MaterialsCompareByPartAndOnlySubmeshesOfOneKindJoin()
        {
            var a = Keep(new Material(Shader.Find("Hidden/Internal-Colored")) { name = "A" });
            var b = Keep(new Material(a) { name = "B" });
            var full = QuadsAndTriangle();
            full.subMeshCount = 3; full.SetIndices(new[] { 8, 9, 10 }, MeshTopology.Triangles, 2);
            var triangles = Keep(new Mesh { name = "Box_LOD1", vertices = full.vertices, subMeshCount = 2 });
            triangles.SetTriangles(new[] { 0, 1, 2 }, 0); triangles.SetTriangles(new[] { 8, 9, 10 }, 1);
            var lod0 = Entry(0, full, a, a, b);
            var issues = new List<CleanupMaterials.Issue>();
            CleanupMaterials.Scan(new[] { lod0, Entry(1, triangles, a, b) }, issues);
            Assert.AreEqual(0, issues.Count, string.Join("; ", issues.Select(i => i.description)));

            CleanupMaterials.Scan(new[] { lod0, Entry(1, triangles, null, a) }, issues);
            Assert.AreSame(a, issues.Single(i => i.kind == CleanupMaterials.Issue.Kind.NullSlot).suggested);
            Assert.AreSame(b, issues.Single(i => i.kind == CleanupMaterials.Issue.Kind.MismatchedMaterial).suggested, "the second material of LOD0, not its second slot");

            full.SetIndices(new[] { 4, 5, 6, 7 }, MeshTopology.Quads, 0);
            full.SetIndices(new[] { 0, 1, 2, 3 }, MeshTopology.Quads, 2);
            lod0.renderer.sharedMaterials = new[] { a, a, a };
            issues.Clear();
            CleanupMaterials.Scan(new[] { lod0 }, issues);
            Assert.AreEqual(2, issues.Single().submeshIndex, "the triangles are no double of the quads, the second quads are");
            CleanupMaterials.Fix(issues);
            var joined = Keep(lod0.meshFilter.sharedMesh);
            Assert.AreEqual(2, joined.subMeshCount);
            Assert.AreEqual(MeshTopology.Quads, joined.GetTopology(0)); Assert.AreEqual(8, joined.GetIndexCount(0));
            Assert.AreEqual(MeshTopology.Triangles, joined.GetTopology(1)); Assert.AreEqual(3, joined.GetIndexCount(1));
            CollectionAssert.AreEqual(new[] { a, a }, lod0.renderer.sharedMaterials);
        }

        [Test]
        public void RecordedFacesFitAnImportOfTheSameLayoutOnly()
        {
            var topology = SubmeshTopology.Capture(QuadsAndTriangle());
            Assert.IsTrue(topology.HasLayout(new[] { 12, 3 }));
            Assert.IsFalse(topology.HasLayout(new[] { 8, 3 }));
            Assert.IsFalse(topology.HasLayout(new[] { 15 }));
        }
    }
}
