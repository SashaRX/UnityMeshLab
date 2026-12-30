// VertexAOCpuBakeTests.cs — the CPU bake in a job's parts (VertexAOBaker.CpuBake): the worker parts
// touch no Unity object, and the answers are those of BakeMultiMesh and ApplyFaceAreaCorrection.

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public class VertexAOCpuBakeTests
    {
        static Mesh Primitive(PrimitiveType type)
        {
            var go = GameObject.CreatePrimitive(type);
            try { return Object.Instantiate(go.GetComponent<MeshFilter>().sharedMesh); }
            finally { Object.DestroyImmediate(go); }
        }

        [TestCase(AOBakeType.AmbientOcclusion)]
        [TestCase(AOBakeType.Thickness)]
        public void WorkerPartsGiveTheAnswersOfTheMainThreadBake(AOBakeType type)
        {
            var plane = Primitive(PrimitiveType.Plane);
            var cube = Primitive(PrimitiveType.Cube);
            var occluder = Primitive(PrimitiveType.Cube);
            try
            {
                var targets = new List<(Mesh, Matrix4x4)>
                {
                    (plane, Matrix4x4.identity),
                    (cube, Matrix4x4.TRS(new Vector3(0f, 0.5f, 0f), Quaternion.identity, Vector3.one)),
                };
                var occluders = new List<(Mesh, Matrix4x4)>
                {
                    (occluder, Matrix4x4.TRS(new Vector3(1.2f, 0.6f, 0.3f), Quaternion.Euler(0f, 30f, 0f), new Vector3(0.5f, 1.2f, 0.5f))),
                };
                var settings = new VertexAOSettings
                {
                    sampleCount = 64, maxRadius = 3f, intensity = 1f, groundPlane = type == AOBakeType.AmbientOcclusion, groundOffset = 0.01f,
                    backfaceCulling = true, cosineWeighted = true, bakeType = type, useGPU = false,
                };

                var expectedRaw = VertexAOBaker.BakeMultiMesh(targets, occluders, settings);
                var expectedFace = VertexAOBaker.ApplyFaceAreaCorrection(expectedRaw, targets, occluders, settings);

                var bake = VertexAOBaker.CpuBake.Read(targets, occluders, settings);
                Assert.AreEqual(plane.vertexCount + cube.vertexCount, bake.VertexCount);
                // On a worker: a Unity object read there would throw.
                Assert.IsTrue(Task.Run(() => bake.Bake(() => false) && bake.Correct(() => false)).Result);
                var raw = bake.Raw();
                var face = bake.Face();

                Assert.AreEqual(2, raw.Count);
                foreach (var mesh in new[] { plane, cube })
                {
                    CollectionAssert.AreEqual(expectedRaw[mesh], raw[mesh], mesh.name + " raw");
                    // The correction sums weights from parallel faces: the order of the sums may differ in the last bits.
                    Assert.AreEqual(expectedFace[mesh].Length, face[mesh].Length);
                    for (int v = 0; v < face[mesh].Length; v++)
                        Assert.AreEqual(expectedFace[mesh][v], face[mesh][v], 1e-5f, mesh.name + " corrected, vertex " + v);
                }
            }
            finally
            {
                Object.DestroyImmediate(plane);
                Object.DestroyImmediate(cube);
                Object.DestroyImmediate(occluder);
            }
        }

        // What VertexAORayTrace.compute makes of the same indices: v * 2654435761u % 360u.
        [TestCase(0, 0u)]
        [TestCase(1, 241u)]
        [TestCase(2, 226u)]
        [TestCase(65536, 208u)]
        public void AVertexTurnsItsRaysAsTheShaderDoes(int vertex, uint degrees) => Assert.AreEqual(degrees, VertexAOBaker.JitterDegrees(vertex));

        [TestCase(AOBakeType.AmbientOcclusion)]
        [TestCase(AOBakeType.Thickness)]
        public void AnUnevenScaleBakesLikeTheSameShapeWithoutIt(AOBakeType type)
        {
            // A roof of two slopes on its base: flat once scaled, so its normals point nearly up.
            var roof = new Mesh
            {
                vertices = new[]
                {
                    new Vector3(-1f, 0f, -1f), new Vector3(-1f, 0f, 1f), new Vector3(0f, 1f, -1f), new Vector3(0f, 1f, 1f),
                    new Vector3(1f, 0f, -1f), new Vector3(1f, 0f, 1f), new Vector3(0f, 1f, -1f), new Vector3(0f, 1f, 1f),
                    new Vector3(-1f, 0f, -1f), new Vector3(-1f, 0f, 1f), new Vector3(1f, 0f, -1f), new Vector3(1f, 0f, 1f),
                },
                normals = new[] { new Vector3(-1f, 1f, 0f), new Vector3(1f, 1f, 0f), Vector3.down }
                    .SelectMany(normal => Enumerable.Repeat(normal.normalized, 4)).ToArray(),
                triangles = new[] { 0, 1, 2, 2, 1, 3, 4, 6, 5, 5, 6, 7, 8, 10, 9, 9, 10, 11 },
            };
            var flat = Object.Instantiate(roof);
            try
            {
                var scale = Matrix4x4.Scale(new Vector3(1f, .1f, 1f));
                MeshTransform.BakeMatrix(flat, scale);
                var settings = new VertexAOSettings { sampleCount = 256, maxRadius = 3f, bakeType = type, useGPU = false };
                float[] Bake(Mesh mesh, Matrix4x4 placed) => VertexAOBaker.BakeMultiMesh(new List<(Mesh, Matrix4x4)> { (mesh, placed) }, settings)[mesh];
                var expected = Bake(flat, Matrix4x4.identity);
                // A ray or two along the slopes may go the other way.
                Assert.That(Bake(roof, scale), Is.EqualTo(expected).Within(.02f));
                Assert.Greater(expected.Max() - expected.Min(), .1f, "every vertex alike says nothing");
            }
            finally { Object.DestroyImmediate(roof); Object.DestroyImmediate(flat); }
        }

        [Test]
        public void AMirroredWallDarkensTheFloorAsTheSameWallDoes()
        {
            var floor = Primitive(PrimitiveType.Plane);
            var wall = Primitive(PrimitiveType.Cube);
            try
            {
                // A box is its own mirror image: the wall stands in the same place either way.
                float[] Floor(float width) => VertexAOBaker.BakeMultiMesh(
                    new List<(Mesh, Matrix4x4)> { (floor, Matrix4x4.Scale(Vector3.one * .2f)) },
                    new List<(Mesh, Matrix4x4)> { (wall, Matrix4x4.TRS(new Vector3(.53f, .5f, .07f), Quaternion.identity, new Vector3(width, 1f, 3f))) },
                    new VertexAOSettings { sampleCount = 256, maxRadius = 3f, groundPlane = false, backfaceCulling = true, useGPU = false })[floor];
                var expected = Floor(.2f);
                Assert.Less(expected.Min(), .8f, "the wall darkens the floor");
                Assert.That(Floor(-.2f), Is.EqualTo(expected).Within(.01f));
            }
            finally { Object.DestroyImmediate(floor); Object.DestroyImmediate(wall); }
        }

        // A square of 4 m in the plane x = at, its front towards +x or towards -x.
        static Mesh Wall(float at, bool frontToPlusX) => new Mesh
        {
            vertices = new[] { new Vector3(at, -2f, -2f), new Vector3(at, 2f, -2f), new Vector3(at, 2f, 2f), new Vector3(at, -2f, 2f) },
            normals = Enumerable.Repeat(frontToPlusX ? Vector3.right : Vector3.left, 4).ToArray(),
            triangles = frontToPlusX ? new[] { 0, 1, 2, 0, 2, 3 } : new[] { 0, 2, 1, 0, 3, 2 },
        };

        // A back face is taken for open: what stands behind it, or in the same place with its front this way, darkens as if it
        // were not there. A bake before a wall that faces it, and before the same wall with a back face in front, or on it.
        [Test]
        public void AnIgnoredBackFaceHidesNothing([Values(false, true)] bool native, [Values(.5f, 1f)] float backAt, [Values(false, true)] bool backFirst)
        {
            if (native && !TriangleRays.NativeAvailable) Assert.Ignore("The meshlab-rays plugin is not in this package.");
            var target = Wall(0f, frontToPlusX: true);
            var wall = Wall(1f, frontToPlusX: false);
            var back = Wall(backAt, frontToPlusX: true);
            bool useNative = TriangleRays.UseNative;
            try
            {
                TriangleRays.UseNative = native;
                float[] Before(params Mesh[] walls) => VertexAOBaker.BakeMultiMesh(
                    new List<(Mesh, Matrix4x4)> { (target, Matrix4x4.Scale(Vector3.one * .1f)) },
                    walls.Select(mesh => (mesh, Matrix4x4.identity)).ToList(),
                    new VertexAOSettings { sampleCount = 256, maxRadius = 3f, groundPlane = false, backfaceCulling = true, useGPU = false })[target];
                var expected = Before(wall);
                Assert.Less(expected.Max(), .8f, "the wall darkens what stands before it");
                Assert.That(backFirst ? Before(back, wall) : Before(wall, back), Is.EqualTo(expected).Within(1e-4f));
                Assert.That(Before(back), Is.EqualTo(new[] { 1f, 1f, 1f, 1f }).Within(1e-4f), "a back face alone darkens nothing");
            }
            finally
            {
                TriangleRays.UseNative = useNative;
                foreach (var mesh in new[] { target, wall, back }) Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void ASmallObjectKeepsTheShadowWhereItStandsWhenBakedWithItsRoom()
        {
            // 20 m of floor, and a box of 10 cm a centimetre over it: by the floor's size the rays would pass what is within 4 cm.
            var floor = Primitive(PrimitiveType.Plane);
            var mug = Primitive(PrimitiveType.Cube);
            try
            {
                var room = (floor, Matrix4x4.Scale(Vector3.one * 2f));
                var small = (mug, Matrix4x4.TRS(new Vector3(.3f, .06f, .2f), Quaternion.identity, Vector3.one * .1f));
                var settings = new VertexAOSettings { sampleCount = 256, maxRadius = 1f, groundPlane = false, useGPU = false };
                var alone = VertexAOBaker.BakeMultiMesh(new List<(Mesh, Matrix4x4)> { small }, new List<(Mesh, Matrix4x4)> { room }, settings)[mug];
                Assert.Less(alone.Min(), .3f, "the floor darkens the bottom of the box");
                var together = VertexAOBaker.BakeMultiMesh(new List<(Mesh, Matrix4x4)> { room, small }, settings)[mug];
                Assert.That(together, Is.EqualTo(alone).Within(.01f));
            }
            finally { Object.DestroyImmediate(floor); Object.DestroyImmediate(mug); }
        }

        // A triangle of area 50 with four of area 0.5 beside it, all in the ground plane and facing up: open to the sky.
        const int SmallFaces = 4;
        const float LargeWeight = 100f;

        static (Vector3[] verts, int[] tris) OpenFaces()
        {
            var verts = new List<Vector3> { Vector3.zero, new Vector3(0f, 0f, 10f), new Vector3(10f, 0f, 0f) };
            for (int i = 0; i < SmallFaces; i++)
            {
                var at = new Vector3(20f + 2f * i, 0f, 0f);
                verts.AddRange(new[] { at, at + Vector3.forward, at + Vector3.right });
            }
            return (verts.ToArray(), Enumerable.Range(0, verts.Count).ToArray());
        }

        // The corners of the large face, then those of the small ones.
        static float[] Answers(float large, float small)
        {
            var ao = new float[3 + 3 * SmallFaces];
            for (int i = 0; i < ao.Length; i++) ao[i] = i < 3 ? large : small;
            return ao;
        }

        [TestCase(1f, 1f, false)]
        [TestCase(1f, 0f, false)] // dark, but no larger than the others
        [TestCase(0f, 1f, true)]
        public void RaysAreCastFromDarkLargeFacesAlone(float large, float small, bool needed)
        {
            var (verts, tris) = OpenFaces();
            var ao = Answers(large, small);
            Assert.AreEqual(needed, VertexAOBaker.HasFaceToCorrect(ao, verts, tris, Matrix4x4.identity));
            if (needed) return;
            // No tree at all: a ray cast would throw.
            var same = VertexAOBaker.FaceAreaCorrection(ao, verts, tris, Matrix4x4.identity, null, MeshGeometry.SphereDirections(16),
                100f, .01f, new VertexAOSettings { groundPlane = false }, float.NegativeInfinity, () => false);
            CollectionAssert.AreEqual(ao, same);
            Assert.AreNotSame(ao, same);
        }

        [TestCase(true, 1f)]
        [TestCase(false, 1f)]
        [TestCase(true, -1f)] // mirrored: still open upwards, with the ground under it
        public void ADarkLargeFaceInTheOpenIsLightened(bool readWrite, float width)
        {
            var (verts, tris) = OpenFaces();
            var mesh = new Mesh { vertices = verts, triangles = tris, normals = Enumerable.Repeat(Vector3.up, verts.Length).ToArray() };
            if (!readWrite) mesh.UploadMeshData(true);
            try
            {
                var raw = new Dictionary<Mesh, float[]> { { mesh, Answers(large: 0f, small: 1f) } };
                var face = VertexAOBaker.ApplyFaceAreaCorrection(raw, new List<(Mesh, Matrix4x4)> { (mesh, Matrix4x4.Scale(new Vector3(width, 1f, 1f))) }, null,
                    new VertexAOSettings { sampleCount = 64, groundPlane = true, groundOffset = .5f, useGPU = false })[mesh];
                // The face itself is open, 1, and is blended in by its area against the median's.
                Assert.That(face, Is.EqualTo(Answers(large: LargeWeight / (LargeWeight + 1f), small: 1f)).Within(1e-5f));
                CollectionAssert.AreEqual(Answers(large: 0f, small: 1f), raw[mesh], "the answers given stay as they are");
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void ADarkLargeFaceOfAThicknessIsThick()
        {
            var (verts, tris) = OpenFaces();
            var mesh = new Mesh { vertices = verts, triangles = tris, normals = Enumerable.Repeat(Vector3.up, verts.Length).ToArray() };
            try
            {
                var raw = new Dictionary<Mesh, float[]> { { mesh, Answers(large: 0f, small: 1f) } };
                var face = VertexAOBaker.ApplyFaceAreaCorrection(raw, new List<(Mesh, Matrix4x4)> { (mesh, Matrix4x4.identity) }, null,
                    new VertexAOSettings { sampleCount = 64, bakeType = AOBakeType.Thickness, useGPU = false })[mesh];
                CollectionAssert.AreEqual(raw[mesh], face);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void AStoppedBakeSaysSo()
        {
            var cube = Primitive(PrimitiveType.Cube);
            try
            {
                var targets = new List<(Mesh, Matrix4x4)> { (cube, Matrix4x4.identity) };
                var bake = VertexAOBaker.CpuBake.Read(targets, null, new VertexAOSettings { sampleCount = 16, intensity = 1f, useGPU = false });
                Assert.IsFalse(bake.Bake(() => true));
            }
            finally { Object.DestroyImmediate(cube); }
        }
    }
}
