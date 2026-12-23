// VertexAOGpuBakeTests.cs — the GPU bake in its own parts (VertexAOBaker.GpuAOBakeJob): the face-area correction comes with
// the answers, a mesh keeps what it had, and a cancel ends the job from every part of it without a callback.

using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.UnityMeshLab.Tests
{
    public class VertexAOGpuBakeTests
    {
        const double Patience = 60;

        readonly List<Mesh> made = new List<Mesh>();

        Mesh Primitive(PrimitiveType type)
        {
            var go = GameObject.CreatePrimitive(type);
            try
            {
                var mesh = UnityEngine.Object.Instantiate(go.GetComponent<MeshFilter>().sharedMesh);
                made.Add(mesh);
                return mesh;
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        static VertexAOSettings Settings() => new VertexAOSettings
        {
            sampleCount = 64, maxRadius = 3f, intensity = 1f, groundPlane = true, groundOffset = 0.01f,
            backfaceCulling = true, cosineWeighted = true, useGPU = true,
        };

        [SetUp]
        public void NeedsAGpu()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback) Assert.Ignore("GPU readback unavailable");
        }

        [TearDown]
        public void DestroyMeshes()
        {
            foreach (var mesh in made)
                if (mesh != null) UnityEngine.Object.DestroyImmediate(mesh);
            made.Clear();
        }

        [UnityTest]
        public IEnumerator TheAnswersComeWithTheFaceAreaCorrection()
        {
            var plane = Primitive(PrimitiveType.Plane);
            var cube = Primitive(PrimitiveType.Cube);
            var bare = Primitive(PrimitiveType.Cube);
            bare.normals = null;
            var targets = new List<(Mesh mesh, Matrix4x4 transform)>
            {
                (plane, Matrix4x4.identity),
                (cube, Matrix4x4.Translate(new Vector3(0f, 0.5f, 0f))),
                (bare, Matrix4x4.Translate(new Vector3(2f, 0.5f, 0f))),
            };
            var occluders = new List<(Mesh mesh, Matrix4x4 transform)>
            {
                (Primitive(PrimitiveType.Cube), Matrix4x4.TRS(new Vector3(1.2f, 0.6f, 0.3f), Quaternion.Euler(0f, 30f, 0f), new Vector3(0.5f, 1.2f, 0.5f))),
            };
            var settings = Settings();
            Dictionary<Mesh, float[]> raw = null;
            string error = null;
            int completions = 0;
            var job = VertexAOBaker.StartGPUBake(targets, occluders, settings, result => { raw = result; completions++; }, message => error = message);
            Assert.IsNotNull(job);
            double from = EditorApplication.timeSinceStartup;
            while (job.IsRunning && EditorApplication.timeSinceStartup - from < Patience) yield return null;
            job.Cancel();

            Assert.IsNull(error);
            Assert.AreEqual(1, completions);
            Assert.AreEqual(3, raw.Count);
            Assert.AreEqual(0, bare.normals.Length, "a mesh without normals stays without them");
            var expected = VertexAOBaker.ApplyFaceAreaCorrection(raw, targets, occluders, settings);
            bool changed = false;
            foreach (var mesh in new[] { plane, cube, bare })
            {
                Assert.AreEqual(mesh.vertexCount, raw[mesh].Length);
                Assert.AreEqual(expected[mesh].Length, job.Corrected[mesh].Length);
                for (int v = 0; v < raw[mesh].Length; v++)
                {
                    Assert.AreEqual(expected[mesh][v], job.Corrected[mesh][v], 1e-5f, "corrected, vertex " + v);
                    changed |= Math.Abs(raw[mesh][v] - job.Corrected[mesh][v]) > 1e-4f;
                }
            }
            Assert.IsTrue(changed, "the correction changed something, or the comparison says nothing");
        }

        [UnityTest]
        public IEnumerator ACancelEndsTheBakeFromEveryPart(
            [Values("Compiling", "Reading meshes", "Preparing", "Handing", "Baking", "Reading back", "Correcting")] string part)
        {
            // Before the rays nothing is in flight: the caller may destroy its meshes right after the cancel.
            bool atOnce = part == "Compiling" || part == "Reading meshes" || part == "Handing";
            var plane = Primitive(PrimitiveType.Plane);
            int callbacks = 0;
            var job = VertexAOBaker.StartGPUBake(new List<(Mesh, Matrix4x4)> { (plane, Matrix4x4.identity) }, Settings(),
                _ => callbacks++, _ => callbacks++);
            Assert.IsNotNull(job);
            bool cancelled = false, overAtOnce = false;

            // Heard after each step of the job, so that no part of it passes unseen.
            void CancelAtThePart()
            {
                if (cancelled || !job.IsRunning || !job.StatusText.StartsWith(part, StringComparison.Ordinal)) return;
                cancelled = true;
                job.Cancel();
                overAtOnce = !job.IsRunning;
                if (overAtOnce) UnityEngine.Object.DestroyImmediate(plane);
            }

            EditorApplication.update += CancelAtThePart;
            try
            {
                CancelAtThePart();
                double from = EditorApplication.timeSinceStartup;
                while (job.IsRunning && EditorApplication.timeSinceStartup - from < Patience) yield return null;
                for (int i = 0; i < 3; i++) yield return null;
            }
            finally
            {
                EditorApplication.update -= CancelAtThePart;
                job.Cancel();
            }
            Assert.IsTrue(cancelled, "the bake never said it was at: " + part);
            Assert.IsFalse(job.IsRunning);
            Assert.AreEqual(atOnce, overAtOnce);
            Assert.AreEqual(0, callbacks);
        }
    }
}
