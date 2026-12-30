using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    // The Baking tab's Adjust box over a baked result: the same values as the library's steps one after the other, worked
    // out off the main thread, the last settings asked for in the end, and nothing of older settings applied or saved.
    public sealed class VertexAOAdjustmentTests
    {
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        const int WaitMilliseconds = 20000;
        const float Eps = 1e-6f;
        readonly List<Object> owned = new List<Object>();
        readonly List<Dictionary<Mesh, float[]>> given = new List<Dictionary<Mesh, float[]>>();
        readonly List<Exception> failures = new List<Exception>();
        VertexAOAdjustment adjustment;

        [TearDown]
        public void TearDown()
        {
            adjustment?.Drop();
            adjustment = null;
            foreach (var o in owned)
                if (o != null) Object.DestroyImmediate(o);
            owned.Clear();
            given.Clear();
            failures.Clear();
        }

        // A square of cells x cells quads, one metre wide.
        Mesh Square(int cells)
        {
            int side = cells + 1;
            var points = new List<Vector3>();
            var corners = new List<int>();
            for (int y = 0; y < side; y++)
                for (int x = 0; x < side; x++) points.Add(new Vector3((float)x / cells, 0f, (float)y / cells));
            for (int y = 0; y < cells; y++)
                for (int x = 0; x < cells; x++)
                {
                    int at = y * side + x;
                    corners.AddRange(new[] { at, at + side, at + 1, at + 1, at + side, at + side + 1 });
                }
            var mesh = new Mesh { vertices = points.ToArray(), triangles = corners.ToArray(), normals = points.Select(_ => Vector3.up).ToArray(),
                uv = points.Select(p => new Vector2(p.x, p.z)).ToArray() };
            owned.Add(mesh);
            return mesh;
        }

        static float[] Baked(Mesh mesh, int seed)
        {
            var random = new System.Random(seed);
            return Enumerable.Range(0, mesh.vertexCount).Select(_ => (float)random.NextDouble()).ToArray();
        }

        static readonly Vector3 Scale = new Vector3(2f, 1f, 2f);

        VertexAOAdjustment Over(Dictionary<Mesh, float[]> raw, Dictionary<Mesh, float[]> faces = null)
        {
            var order = raw.Keys.ToList();
            return adjustment = new VertexAOAdjustment(raw, faces,
                meshes => meshes.Select(mesh => (VertexAOPlace?)new VertexAOPlace(Matrix4x4.Scale(Scale), Scale, order.IndexOf(mesh))).ToArray(),
                given.Add, failures.Add);
        }

        // The editor's ticks, until the last settings asked for are answered.
        static void Finish(VertexAOAdjustment at)
        {
            var step = typeof(VertexAOAdjustment).GetMethod("Step", Private);
            Assert.IsTrue(SpinWait.SpinUntil(() =>
            {
                step.Invoke(at, new object[] { long.MaxValue });
                return !at.Pending;
            }, WaitMilliseconds), "the adjustment never came");
        }

        static VertexAOAdjustSettings Everything => new VertexAOAdjustSettings
        {
            faceArea = .5f, surfacePasses = 2, surfaceStrength = .5f, crossHardEdges = true, crossUvSeams = true,
            spacePasses = 2, spaceStrength = .5f, spaceRadius = .3f, brightness = .1f, contrast = 1.2f, matchLods = true,
        };

        // The library's steps in one go, as the values are defined.
        static float[][] Expected(IReadOnlyList<Mesh> meshes, IReadOnlyList<float[]> raw, IReadOnlyList<float[]> faces, VertexAOAdjustSettings by)
        {
            var values = meshes.Select((mesh, i) =>
            {
                var own = VertexChannels.Blend(raw[i], faces?[i], by.faceArea);
                own = VertexSmoothing.Edges(own, mesh.triangles, mesh.vertexCount, by.surfacePasses, by.surfaceStrength,
                    mesh.vertices, mesh.normals, mesh.uv, by.crossHardEdges, by.crossUvSeams);
                own = VertexSmoothing.Space(own, mesh.vertices.Select(p => Vector3.Scale(p, Scale)).ToArray(), by.spacePasses, by.spaceStrength, by.spaceRadius);
                own = (float[])own.Clone();
                VertexChannels.Levels(own, by.brightness, by.contrast);
                return own;
            }).ToArray();
            if (by.matchLods)
                VertexLodMatch.Apply(VertexLodMatch.Map(meshes.Select((mesh, i) => VertexPaintMesh.Read(mesh, Matrix4x4.Scale(Scale), i, i)).ToList()), values);
            return values;
        }

        Dictionary<Mesh, float[]> Latest => given[given.Count - 1];

        static void AssertValues(float[] expected, float[] values)
        {
            Assert.AreEqual(expected.Length, values.Length);
            for (int i = 0; i < expected.Length; i++) Assert.AreEqual(expected[i], values[i], Eps, "vertex " + i);
        }

        [Test]
        public void TheValuesAreThoseOfTheStepsOneAfterTheOther()
        {
            Mesh[] meshes = { Square(6), Square(3) };
            float[][] raw = { Baked(meshes[0], 1), Baked(meshes[1], 2) }, faces = { Baked(meshes[0], 3), Baked(meshes[1], 4) };
            var at = Over(meshes.Zip(raw, (mesh, own) => (mesh, own)).ToDictionary(p => p.mesh, p => p.own),
                meshes.Zip(faces, (mesh, own) => (mesh, own)).ToDictionary(p => p.mesh, p => p.own));
            at.Ask(Everything);
            Assert.IsTrue(at.Pending, "a smoothing is worked out in the ticks after, not in the slider's event");
            Assert.IsEmpty(given);
            Finish(at);
            Assert.IsEmpty(failures);
            var expected = Expected(meshes, raw, faces, Everything);
            for (int m = 0; m < meshes.Length; m++) AssertValues(expected[m], Latest[meshes[m]]);
        }

        [Test]
        public void BrightnessOverSmoothedValuesIsThereAtOnceAndSmoothsNothingAgain()
        {
            var mesh = Square(6);
            var raw = Baked(mesh, 1);
            var at = Over(new Dictionary<Mesh, float[]> { { mesh, raw } });
            var by = Everything;
            at.Ask(by);
            Finish(at);
            int before = given.Count;
            var first = Latest;
            by.brightness = -.2f;
            by.contrast = .7f;
            at.Ask(by);
            Assert.IsFalse(at.Pending);
            Assert.AreEqual(before + 1, given.Count);
            Assert.AreNotSame(first, Latest, "a save under way knows its values by the dictionary");
            AssertValues(Expected(new[] { mesh }, new[] { raw }, null, by)[0], Latest[mesh]);

            by.spaceRadius = .5f;
            at.Ask(by);
            Assert.IsTrue(at.Pending, "another radius smooths anew");
        }

        [Test]
        public void TheLastSettingsAskedForWin()
        {
            var mesh = Square(6);
            var raw = Baked(mesh, 1);
            var at = Over(new Dictionary<Mesh, float[]> { { mesh, raw } });
            var step = typeof(VertexAOAdjustment).GetMethod("Step", Private);
            var by = Everything;
            for (int i = 1; i <= 5; i++)
            {
                by.surfacePasses = i;
                at.Ask(by);
                step.Invoke(at, new object[] { long.MaxValue });
            }
            Finish(at);
            AssertValues(Expected(new[] { mesh }, new[] { raw }, null, by)[0], Latest[mesh]);
        }

        [Test]
        public void AFailureIsSaidAndTheNextSettingsTryAgain()
        {
            var mesh = Square(2);
            bool fails = true;
            var at = adjustment = new VertexAOAdjustment(new Dictionary<Mesh, float[]> { { mesh, Baked(mesh, 1) } }, null,
                meshes => fails ? throw new InvalidOperationException("no places") : meshes.Select(_ => (VertexAOPlace?)null).ToArray(), given.Add, failures.Add);
            at.Ask(Everything);
            Assert.IsTrue(at.Failed);
            Assert.IsFalse(at.Pending);
            Assert.AreEqual(1, failures.Count);
            fails = false;
            at.Ask(Everything);
            Assert.IsFalse(at.Failed);
            Finish(at);
            Assert.AreEqual(1, given.Count);
        }

        // From the slider to the save, in the tab: the values shown before are not written for the ones asked for since.
        [Test]
        public void NothingIsAppliedOrSavedUntilTheAdjustmentIsThere()
        {
            var mesh = Square(6);
            var raw = Baked(mesh, 1);
            var part = new GameObject("Baked part");
            owned.Add(part);
            part.AddComponent<MeshFilter>().sharedMesh = mesh;
            var context = new UvToolContext();
            context.MeshEntries.Add(new MeshEntry { originalMesh = mesh, fbxMesh = mesh, meshFilter = part.GetComponent<MeshFilter>(),
                renderer = part.AddComponent<MeshRenderer>(), include = true });
            var tool = new VertexColorBakingTool();
            var clones = new List<Mesh>();
            T Get<T>(string field) => (T)typeof(VertexColorBakingTool).GetField(field, Private).GetValue(tool);
            void Set(string field, object value) => typeof(VertexColorBakingTool).GetField(field, Private).SetValue(tool, value);
            void Call(string method, params object[] with) => typeof(VertexColorBakingTool).GetMethod(method, Private).Invoke(tool, with);
            try
            {
                Set("ctx", context); Set("bakeKind", VertexColorBakingTool.BakeKind.AO); Set("channelType", 0); Set("channelComp", 0);
                Set("bakedRawAO", new Dictionary<Mesh, float[]> { { mesh, raw } });
                Call("AdjustResult");
                var asBaked = Get<Dictionary<Mesh, float[]>>("bakedFinalAO");
                AssertValues(raw, asBaked[mesh]);

                Set("topoBlurIter", 3);
                Call("AdjustChanged");
                Assert.AreSame(asBaked, Get<Dictionary<Mesh, float[]>>("bakedFinalAO"), "the values from before are still shown");
                StringAssert.StartsWith("Wait for the adjustment", tool.SaveBlockedBy);
                Assert.IsFalse(tool.CanExportFbx);
                Call("ApplyToMesh");
                Assert.IsEmpty(mesh.colors32, "the values of the settings before were written");

                Finish(Get<VertexAOAdjustment>("aoAdjustment"));
                var by = new VertexAOAdjustSettings { surfacePasses = 3, surfaceStrength = Get<float>("topoBlurStr"), crossHardEdges = true, crossUvSeams = true, contrast = 1f };
                var smoothed = Expected(new[] { mesh }, new[] { raw }, null, by)[0];
                var saved = tool.SaveEntries(clones).Single().originalMesh.colors32;
                for (int i = 0; i < smoothed.Length; i++) Assert.That(saved[i].r, Is.EqualTo(smoothed[i] * 255f).Within(1f), "vertex " + i);
            }
            finally
            {
                Call("ClearResults");
                foreach (var clone in clones) Object.DestroyImmediate(clone);
            }
        }
    }
}
