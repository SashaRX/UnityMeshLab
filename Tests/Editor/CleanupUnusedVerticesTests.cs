using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    // Cleanup takes away the vertices nothing uses, and nothing else of the mesh: a quad stays a quad, a wire keeps its
    // points, and the vertices that stay take as much memory as before.
    public sealed class CleanupUnusedVerticesTests
    {
        const BindingFlags Private = BindingFlags.Static | BindingFlags.NonPublic;
        Mesh mesh;

        [SetUp]
        public void Open() => mesh = new Mesh { name = "UnusedVertices" };

        [TearDown]
        public void Close() => Object.DestroyImmediate(mesh);

        static object Call(string method, params object[] args) => typeof(CleanupTool).GetMethod(method, Private).Invoke(null, args);

        static object Check(string row) => Enum.Parse(typeof(CleanupTool).GetNestedType("MeshCheck", BindingFlags.NonPublic), row);

        // The corners of two quads side by side, vertex 0 used by neither.
        static readonly Vector3[] TwoQuads =
        {
            new Vector3(9, 9, 9), Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up, new Vector3(2, 0, 0), new Vector3(2, 1, 0),
        };

        Vector3[] Corners(int submesh)
        {
            var vertices = mesh.vertices;
            return mesh.GetIndices(submesh).Select(i => vertices[i]).ToArray();
        }

        [Test]
        public void AQuadStaysAQuad()
        {
            mesh.vertices = TwoQuads;
            mesh.SetIndices(new[] { 1, 2, 3, 4, 2, 5, 6, 3 }, MeshTopology.Quads, 0);
            var corners = Corners(0);
            Assert.AreEqual(1, MeshHygieneUtility.CountUnusedVertices(mesh));

            Assert.AreEqual(1, MeshHygieneUtility.CompactVertices(mesh));

            Assert.AreEqual(6, mesh.vertexCount);
            Assert.AreEqual(MeshTopology.Quads, mesh.GetTopology(0));
            CollectionAssert.AreEqual(corners, Corners(0));
            Assert.AreEqual(new Bounds(new Vector3(1, .5f, 0), new Vector3(2, 1, 0)), mesh.bounds);
            Assert.AreEqual(0, MeshHygieneUtility.CompactVertices(mesh), "nothing is left to remove");
        }

        [Test]
        public void AWireKeepsItsVertices()
        {
            mesh.vertices = TwoQuads;
            mesh.subMeshCount = 2;
            mesh.SetIndices(new[] { 1, 2, 3 }, MeshTopology.Triangles, 0);
            mesh.SetIndices(new[] { 4, 5, 5, 6 }, MeshTopology.Lines, 1);
            var wire = Corners(1);
            Assert.AreEqual(1, MeshHygieneUtility.CountUnusedVertices(mesh));
            var shown = ((Func<CancellationToken, FindingShape>)Call("ReadShape", Check("Unused"), mesh))(CancellationToken.None);
            CollectionAssert.AreEqual(new[] { 0 }, shown.points, "Show draws what the fix removes");

            Assert.AreEqual(1, MeshHygieneUtility.CompactVertices(mesh));

            Assert.AreEqual(2, mesh.subMeshCount);
            Assert.AreEqual(MeshTopology.Lines, mesh.GetTopology(1));
            CollectionAssert.AreEqual(wire, Corners(1));
        }

        [Test]
        public void EveryAttributeKeepsItsFormat()
        {
            int count = TwoQuads.Length;
            mesh.vertices = TwoQuads;
            mesh.normals = Enumerable.Repeat(Vector3.back, count).ToArray();
            mesh.colors32 = Enumerable.Range(0, count).Select(i => new Color32((byte)i, 50, 100, 200)).ToArray();
            mesh.uv = TwoQuads.Select(v => new Vector2(v.x, v.y)).ToArray();
            mesh.SetUVs(2, TwoQuads.Select(v => new Vector4(v.x, v.y, v.z, 7f)).ToList());
            mesh.SetIndices(new[] { 1, 2, 3, 4, 2, 5, 6, 3 }, MeshTopology.Quads, 0);
            var layout = mesh.GetVertexAttributes();
            var strides = Enumerable.Range(0, mesh.vertexBufferCount).Select(s => mesh.GetVertexBufferStride(s)).ToArray();

            Assert.AreEqual(1, MeshHygieneUtility.CompactVertices(mesh));

            CollectionAssert.AreEqual(layout, mesh.GetVertexAttributes());
            CollectionAssert.AreEqual(strides, Enumerable.Range(0, mesh.vertexBufferCount).Select(s => mesh.GetVertexBufferStride(s)).ToArray());
            Assert.AreEqual(VertexAttributeFormat.UNorm8, mesh.GetVertexAttributeFormat(VertexAttribute.Color));
            Assert.AreEqual(2, mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord0));
            // The vertices stay in the order the faces name them in.
            var kept = new[] { 1, 2, 3, 4, 5, 6 };
            CollectionAssert.AreEqual(kept.Select(i => TwoQuads[i]), mesh.vertices);
            CollectionAssert.AreEqual(kept, mesh.colors32.Select(c => (int)c.r));
            CollectionAssert.AreEqual(kept.Select(i => new Vector2(TwoQuads[i].x, TwoQuads[i].y)), mesh.uv);
        }

        [Test]
        public void BonesFollowTheirVertices()
        {
            mesh.vertices = new[] { Vector3.one, Vector3.zero, Vector3.right, Vector3.up };
            mesh.triangles = new[] { 1, 2, 3 };
            using (var counts = new NativeArray<byte>(new byte[] { 2, 1, 2, 1 }, Allocator.Temp))
            using (var weights = new NativeArray<BoneWeight1>(new[]
            {
                Bone(0, .5f), Bone(1, .5f), Bone(1, 1f), Bone(2, .75f), Bone(0, .25f), Bone(2, 1f),
            }, Allocator.Temp))
                mesh.SetBoneWeights(counts, weights);
            mesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.Translate(Vector3.up), Matrix4x4.Translate(Vector3.left) };

            Assert.AreEqual(1, MeshHygieneUtility.CompactVertices(mesh));

            CollectionAssert.AreEqual(new byte[] { 1, 2, 1 }, mesh.GetBonesPerVertex().ToArray());
            CollectionAssert.AreEqual(new[] { 1, 2, 0, 2 }, mesh.GetAllBoneWeights().ToArray().Select(w => w.boneIndex));
            CollectionAssert.AreEqual(new[] { Matrix4x4.identity, Matrix4x4.Translate(Vector3.up), Matrix4x4.Translate(Vector3.left) }, mesh.bindposes);
        }

        static BoneWeight1 Bone(int index, float weight) => new BoneWeight1 { boneIndex = index, weight = weight };

        [Test]
        public void AMeshWithoutFacesLosesEveryVertex()
        {
            mesh.vertices = TwoQuads;
            Assert.AreEqual(TwoQuads.Length, MeshHygieneUtility.CompactVertices(mesh));
            Assert.AreEqual(0, mesh.vertexCount);
        }

        // The weld, then the optimizer that runs after it.
        [Test]
        public void AWeldKeepsQuads()
        {
            mesh.vertices = new[] { TwoQuads[1], TwoQuads[2], TwoQuads[3], TwoQuads[4], TwoQuads[2], TwoQuads[5], TwoQuads[6], TwoQuads[3] };
            mesh.normals = Enumerable.Repeat(Vector3.back, 8).ToArray();
            mesh.uv = mesh.vertices.Select(v => new Vector2(v.x, v.y)).ToArray();
            mesh.SetIndices(new[] { 0, 1, 2, 3, 4, 5, 6, 7 }, MeshTopology.Quads, 0);

            var weld = Call("Weld", mesh, WeldMode.Strict, null);
            Assert.IsNotNull(weld);
            Assert.IsNotNull(Call("OptimizeWelded", mesh, weld));

            Assert.AreEqual(6, mesh.vertexCount);
            Assert.AreEqual(MeshTopology.Quads, mesh.GetTopology(0));
        }

        [TestCase(MeshTopology.Triangles, false)]
        [TestCase(MeshTopology.Quads, false)]
        [TestCase(MeshTopology.Lines, true)]
        public void OptimizeLeavesAMeshWithAWireAlone(MeshTopology second, bool kept)
        {
            mesh.vertices = new Vector3[12];
            mesh.subMeshCount = 2;
            mesh.SetIndices(new[] { 0, 1, 2 }, MeshTopology.Triangles, 0);
            mesh.SetIndices(Enumerable.Range(0, 12).ToArray(), second, 1);
            Assert.AreEqual(kept, Call("KeptFromOptimizer", new MeshEntry { originalMesh = mesh }));
        }
    }
}
