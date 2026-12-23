// VertexAOGpuBakeTests.cs — the GPU bake in its own parts (VertexAOBaker.GpuAOBakeJob): its answers are the CPU's, the
// face-area correction comes with them, a mesh keeps what it had, and a cancel ends the job from every part of it without a
// callback and gives back what it held.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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

        static object Field(VertexAOBaker.GpuAOBakeJob job, string name) =>
            typeof(VertexAOBaker.GpuAOBakeJob).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(job);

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
            // Its top is far larger than its sides and is dark at the corners alone: what the correction is for.
            var slab = Primitive(PrimitiveType.Cube);
            var targets = new List<(Mesh mesh, Matrix4x4 transform)>
            {
                (plane, Matrix4x4.identity),
                (cube, Matrix4x4.Translate(new Vector3(0f, 0.5f, 0f))),
                (bare, Matrix4x4.Translate(new Vector3(2f, 0.5f, 0f))),
                (slab, Matrix4x4.TRS(new Vector3(0f, 2f, 0f), Quaternion.identity, new Vector3(4f, 0.1f, 4f))),
            };
            var occluders = new List<(Mesh mesh, Matrix4x4 transform)>
            {
                (Primitive(PrimitiveType.Cube), Matrix4x4.TRS(new Vector3(1.2f, 0.6f, 0.3f), Quaternion.Euler(0f, 30f, 0f), new Vector3(0.5f, 1.2f, 0.5f))),
            };
            foreach (float x in new[] { -2f, 2f })
                foreach (float z in new[] { -2f, 2f })
                    occluders.Add((occluders[0].mesh, Matrix4x4.TRS(new Vector3(x, 2.05f, z), Quaternion.identity, Vector3.one * 0.4f)));
            // A corner stands inside its box: only a box that is met from within darkens it.
            var settings = Settings();
            settings.backfaceCulling = false;
            // The two turn a vertex's rays by another angle each: with the tab's own 256 a few rays that differ weigh little.
            settings.sampleCount = 256;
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
            Assert.AreEqual(4, raw.Count);
            var cpu = VertexAOBaker.BakeMultiMesh(targets, occluders, settings);
            Assert.AreEqual(0, bare.normals.Length, "a mesh without normals stays without them");
            var expected = VertexAOBaker.ApplyFaceAreaCorrection(raw, targets, occluders, settings);
            bool changed = false;
            foreach (var mesh in new[] { plane, cube, bare, slab })
            {
                Assert.AreEqual(mesh.vertexCount, raw[mesh].Length);
                var apart = raw[mesh].Zip(cpu[mesh], (gpu, processor) => Mathf.Abs(gpu - processor)).ToList();
                Assert.Less(apart.Average(), 0.03f, "the GPU's answers against the CPU's, on average");
                Assert.Less(apart.Max(), 0.12f, "the GPU's answers against the CPU's, at most");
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
        public IEnumerator AMeshWithReadWriteOffIsCorrectedAsOneThatMayBeRead()
        {
            // Its top is dark at the corners alone, where the four small cubes stand.
            var slab = Primitive(PrimitiveType.Cube);
            var targets = new List<(Mesh mesh, Matrix4x4 transform)> { (slab, Matrix4x4.TRS(Vector3.up * 2f, Quaternion.identity, new Vector3(4f, 0.1f, 4f))) };
            var occluders = new List<(Mesh mesh, Matrix4x4 transform)>();
            var corner = Primitive(PrimitiveType.Cube);
            foreach (float x in new[] { -2f, 2f })
                foreach (float z in new[] { -2f, 2f })
                    occluders.Add((corner, Matrix4x4.TRS(new Vector3(x, 2.05f, z), Quaternion.identity, Vector3.one * 0.4f)));
            var settings = Settings();
            settings.backfaceCulling = false;
            float[] read = null;
            foreach (bool readWrite in new[] { true, false })
            {
                if (!readWrite) slab.UploadMeshData(true);
                Assert.AreEqual(readWrite, slab.isReadable);
                Dictionary<Mesh, float[]> raw = null;
                string error = null;
                var job = VertexAOBaker.StartGPUBake(targets, occluders, settings, result => raw = result, message => error = message);
                double from = EditorApplication.timeSinceStartup;
                while (job.IsRunning && EditorApplication.timeSinceStartup - from < Patience) yield return null;
                job.Cancel();
                Assert.IsNull(error);
                Assert.IsNotNull(raw, "the bake was not over in time");
                float[] corrected = job.Corrected[slab];
                Assert.IsTrue(raw[slab].Zip(corrected, (before, after) => Mathf.Abs(before - after)).Any(apart => apart > 1e-4f), "the correction changed something");
                if (readWrite) read = corrected;
                else Assert.That(corrected, Is.EqualTo(read).Within(1e-4f));
            }
        }

        [UnityTest]
        public IEnumerator ACancelEndsTheBakeFromEveryPart(
            [Values("Compiling", "Reading meshes", "Preparing", "Handing", "Baking", "Reading back", "Correcting")] string part)
        {
            // Before the rays nothing is in flight: the caller may destroy its meshes right after the cancel.
            bool atOnce = part == "Compiling" || part == "Reading meshes" || part == "Handing";
            var plane = Primitive(PrimitiveType.Plane);
            int callbacks = 0;
            // Four batches of rays, so that a cancel can meet the bake with one on its way.
            var settings = Settings();
            settings.sampleCount = 256;
            var job = VertexAOBaker.StartGPUBake(new List<(Mesh, Matrix4x4)> { (plane, Matrix4x4.identity) }, settings,
                _ => callbacks++, _ => callbacks++);
            Assert.IsNotNull(job);
            bool cancelled = false, overAtOnce = false;

            // Heard after each step of the job, so that no part of it passes unseen.
            void CancelAtThePart()
            {
                if (cancelled || !job.IsRunning || !job.StatusText.StartsWith(part, StringComparison.Ordinal)) return;
                if (part == "Baking" && job.Progress <= 0f) return;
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
            Assert.AreEqual(part == "Baking", Field(job, "hasCancellationBarrier"), "a batch on its way is waited for");
            foreach (string held in new[] { "slots", "gpuBvh", "dirBuf" })
                Assert.IsNull(Field(job, held), held + " is given back");
            Assert.IsFalse((bool)Field(job, "reloadLocked"), "scripts may reload again");
        }
    }
}
