// VertexAOEmbreeOwnershipTests.cs — the native ray scenes of the Vertex AO CPU bake are freed by their owner, whatever
// way the bake ends (done, run again, stopped, thrown), and Embree keeps the AO and the Thickness the managed tree gives.
// Where the plugin ships (Windows, Linux) it must load: a fallback to the managed tree is a failure there, never a pass.

using System;
using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    public class VertexAOEmbreeOwnershipTests
    {
        static Mesh Primitive(PrimitiveType type)
        {
            var go = GameObject.CreatePrimitive(type);
            try { return Object.Instantiate(go.GetComponent<MeshFilter>().sharedMesh); }
            finally { Object.DestroyImmediate(go); }
        }

        static bool PluginShips => Application.platform == RuntimePlatform.WindowsEditor || Application.platform == RuntimePlatform.LinuxEditor;

        // Where the plugin ships it must answer: a test of the native path that ran on the managed tree would pass for nothing.
        static void RequireNative()
        {
            if (TriangleRays.NativeAvailable) return;
            if (PluginShips) Assert.Fail("meshlab-rays did not load (missing, or not ABI " + NativeRays.ExpectedVersion + ").");
            Assert.Ignore("meshlab-rays does not ship for " + Application.platform + ".");
        }

        // Scenes left to finalizers by earlier tests are counted out first, so a count compared after holds only this test's.
        static int SettledLiveScenes()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            return NativeRays.LiveScenes;
        }

        sealed class Scene : IDisposable
        {
            public readonly List<(Mesh, Matrix4x4)> targets, occluders;
            readonly Mesh[] meshes;

            public Scene()
            {
                var plane = Primitive(PrimitiveType.Plane);
                var cube = Primitive(PrimitiveType.Cube);
                var occluder = Primitive(PrimitiveType.Cube);
                meshes = new[] { plane, cube, occluder };
                targets = new List<(Mesh, Matrix4x4)>
                {
                    (plane, Matrix4x4.identity),
                    (cube, Matrix4x4.TRS(new Vector3(0f, 0.5f, 0f), Quaternion.identity, Vector3.one)),
                };
                occluders = new List<(Mesh, Matrix4x4)>
                {
                    (occluder, Matrix4x4.TRS(new Vector3(1.2f, 0.6f, 0.3f), Quaternion.Euler(0f, 30f, 0f), new Vector3(0.5f, 1.2f, 0.5f))),
                };
            }

            public IEnumerable<Mesh> Targets { get { yield return meshes[0]; yield return meshes[1]; } }

            public void Dispose()
            {
                foreach (var mesh in meshes) Object.DestroyImmediate(mesh);
            }
        }

        static VertexAOSettings Settings(AOBakeType type) => new VertexAOSettings
        {
            sampleCount = 64, maxRadius = 3f, intensity = 1f, groundPlane = type == AOBakeType.AmbientOcclusion, groundOffset = 0.01f,
            backfaceCulling = true, cosineWeighted = true, bakeType = type, useGPU = false,
        };

        [Test]
        public void ThePluginLoadsWhereItShips()
        {
            if (!PluginShips) Assert.Ignore("meshlab-rays does not ship for " + Application.platform + ".");
            Assert.IsTrue(TriangleRays.NativeAvailable, "meshlab-rays did not load: the bakes would fall back to the managed tree.");
            Assert.AreEqual(4, NativeRays.ExpectedVersion, "this side speaks ABI 4 (#786 cutout holes, #788 allowed triangles, facing filters for Remesh & Bake).");
        }

        [TestCase(AOBakeType.AmbientOcclusion)]
        [TestCase(AOBakeType.Thickness)]
        public void BakeMultiMeshFreesItsScene(AOBakeType type)
        {
            RequireNative();
            using var scene = new Scene();
            int before = SettledLiveScenes();
            var raw = VertexAOBaker.BakeMultiMesh(scene.targets, scene.occluders, Settings(type));
            Assert.AreEqual(2, raw.Count);
            Assert.AreEqual(before, NativeRays.LiveScenes, "the bake's scene is freed when it returns");
            var face = VertexAOBaker.ApplyFaceAreaCorrection(raw, scene.targets, scene.occluders, Settings(type));
            Assert.AreEqual(2, face.Count);
            Assert.AreEqual(before, NativeRays.LiveScenes, "the correction's scene is freed when it returns");
        }

        [Test]
        public void ABakeRunAgainFreesTheTreeBefore()
        {
            RequireNative();
            using var scene = new Scene();
            int before = SettledLiveScenes();
            var bake = VertexAOBaker.CpuBake.Read(scene.targets, scene.occluders, Settings(AOBakeType.AmbientOcclusion));
            try
            {
                for (int run = 0; run < 3; run++)
                {
                    Assert.IsTrue(bake.Bake(() => false));
                    Assert.AreEqual(before + 1, NativeRays.LiveScenes, "run " + run + " holds one scene");
                }
                Assert.IsTrue(bake.Correct(() => false));
            }
            finally { bake.Release(); }
            Assert.AreEqual(before, NativeRays.LiveScenes);
            bake.Release();
            Assert.AreEqual(before, NativeRays.LiveScenes, "a second Release does nothing");
        }

        [Test]
        public void AStoppedBakeFreesItsTree()
        {
            RequireNative();
            using var scene = new Scene();
            int before = SettledLiveScenes();
            var bake = VertexAOBaker.CpuBake.Read(scene.targets, scene.occluders, Settings(AOBakeType.AmbientOcclusion));
            // Stopped once the scene stands: a stop before it, while the triangles are put together, has nothing to free.
            try { Assert.IsFalse(bake.Bake(() => NativeRays.LiveScenes > before)); }
            finally { bake.Release(); }
            Assert.AreEqual(before, NativeRays.LiveScenes);
        }

        [Test]
        public void ABakeThatThrowsFreesItsTree()
        {
            RequireNative();
            using var scene = new Scene();
            int before = SettledLiveScenes();
            var bake = VertexAOBaker.CpuBake.Read(scene.targets, scene.occluders, Settings(AOBakeType.Thickness));
            try { Assert.Catch<Exception>(() => bake.Bake(() => NativeRays.LiveScenes > before ? throw new InvalidOperationException("stop failed") : false)); }
            finally { bake.Release(); }
            Assert.AreEqual(before, NativeRays.LiveScenes);
        }

        [Test]
        public void ACancelDuringTheNativeBuildFreesTheScene()
        {
            RequireNative();
            int before = SettledLiveScenes();
            var vertices = new[] { Vector3.zero, Vector3.right, Vector3.forward };
            var triangles = new[] { 0, 1, 2 };
            using var source = new CancellationTokenSource();
            var hook = TriangleRays.AfterNativeCreate;
            TriangleRays.AfterNativeCreate = () => source.Cancel();
            try { Assert.Catch<OperationCanceledException>(() => TriangleRays.Build(vertices, triangles, source.Token)); }
            finally { TriangleRays.AfterNativeCreate = hook; }
            Assert.AreEqual(before, NativeRays.LiveScenes, "the scene made before the cancel is freed by Build");
        }

        // The answers of Embree and of the managed tree differ only where a ray meets an edge or a corner exactly.
        [TestCase(AOBakeType.AmbientOcclusion)]
        [TestCase(AOBakeType.Thickness)]
        public void EmbreeKeepsTheBake(AOBakeType type)
        {
            RequireNative();
            using var scene = new Scene();
            var settings = Settings(type);
            bool useNative = TriangleRays.UseNative;
            Dictionary<Mesh, float[]> managedRaw, managedFace, embreeRaw, embreeFace;
            try
            {
                TriangleRays.UseNative = false;
                managedRaw = VertexAOBaker.BakeMultiMesh(scene.targets, scene.occluders, settings);
                managedFace = VertexAOBaker.ApplyFaceAreaCorrection(managedRaw, scene.targets, scene.occluders, settings);
                TriangleRays.UseNative = true;
                embreeRaw = VertexAOBaker.BakeMultiMesh(scene.targets, scene.occluders, settings);
                embreeFace = VertexAOBaker.ApplyFaceAreaCorrection(embreeRaw, scene.targets, scene.occluders, settings);
            }
            finally { TriangleRays.UseNative = useNative; }
            foreach (var mesh in scene.Targets)
            {
                Same(managedRaw[mesh], embreeRaw[mesh], mesh.name + " " + type + " raw");
                Same(managedFace[mesh], embreeFace[mesh], mesh.name + " " + type + " corrected");
            }
        }

        static void Same(float[] expected, float[] actual, string what)
        {
            Assert.AreEqual(expected.Length, actual.Length, what);
            double sum = 0;
            float worst = 0;
            for (int i = 0; i < expected.Length; i++)
            {
                float d = Mathf.Abs(expected[i] - actual[i]);
                sum += d;
                worst = Mathf.Max(worst, d);
            }
            Assert.Less(sum / Math.Max(1, expected.Length), 1e-3, what + ": mean difference");
            Assert.Less(worst, .05f, what + ": largest difference (a ray or two of 64 on an edge)");
        }
    }
}
