// VertexAOCpuBakeTests.cs — the CPU bake in a job's parts (VertexAOBaker.CpuBake): the worker parts
// touch no Unity object, and the answers are those of BakeMultiMesh and ApplyFaceAreaCorrection.

using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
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
