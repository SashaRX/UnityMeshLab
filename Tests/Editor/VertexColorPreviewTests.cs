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
    // The Baking tab's result on the model: copies of the meshes with its colours in them, put there a few a tick, and
    // the model's own meshes and materials back in one call, but for what was assigned over them.
    public sealed class VertexColorPreviewTests
    {
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        readonly List<Object> owned = new List<Object>();
        VertexColorPreview preview;
        Material unlit;

        [SetUp]
        public void SetUp()
        {
            unlit = Own(new Material(Shader.Find("Hidden/Internal-Colored")));
            preview = new VertexColorPreview("Test", () => unlit, () => { }, () => { });
        }

        [TearDown]
        public void TearDown()
        {
            preview.Restore();
            UiDestroyLater.DestroyAll();
            foreach (var o in owned)
                if (o != null) Object.DestroyImmediate(o);
            owned.Clear();
        }

        T Own<T>(T made) where T : Object { owned.Add(made); return made; }

        Mesh Plane() => Own(new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.forward }, triangles = new[] { 0, 2, 1 } });

        MeshRenderer Shown(Mesh mesh)
        {
            var part = Own(new GameObject("Part"));
            part.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = part.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = Own(new Material(Shader.Find("Hidden/Internal-Colored")));
            return renderer;
        }

        static MeshFilter FilterOf(Renderer renderer) => renderer.GetComponent<MeshFilter>();

        static VertexColorPreview.Target Target(MeshRenderer renderer, Mesh source, Object colorsOf, Color32 color, Action painted = null)
            => new VertexColorPreview.Target(FilterOf(renderer), renderer, source, colorsOf, copy =>
            {
                copy.colors32 = Enumerable.Repeat(color, copy.vertexCount).ToArray();
                painted?.Invoke();
            });

        // The ticks after the first slice, all of them.
        void Finish() => typeof(VertexColorPreview).GetMethod("Step", Private).Invoke(preview, new object[] { long.MaxValue });

        void Show(params VertexColorPreview.Target[] targets)
        {
            preview.Show(targets.ToList());
            Finish();
        }

        [Test]
        public void ObjectsWithOneResultWearOneCopyAndEachGetsItsOwnMeshBack()
        {
            Mesh baked = Plane(), working = Plane();
            MeshRenderer first = Shown(baked), second = Shown(working);
            Material own = first.sharedMaterial;
            int painted = 0;
            Show(Target(first, baked, baked, Color.red, () => painted++), Target(second, baked, baked, Color.red, () => painted++));
            var copy = FilterOf(first).sharedMesh;
            Assert.AreNotSame(baked, copy);
            Assert.AreSame(copy, FilterOf(second).sharedMesh, "a copy per object");
            Assert.AreEqual(1, painted);
            Assert.AreSame(unlit, first.sharedMaterial);
            Assert.IsTrue(preview.TryGetOwn(FilterOf(second), copy, out var under));
            Assert.AreSame(working, under);

            preview.Restore();
            Assert.IsFalse(preview.On);
            Assert.AreSame(baked, FilterOf(first).sharedMesh);
            Assert.AreSame(working, FilterOf(second).sharedMesh, "the mesh it showed, not the one the colours were made for");
            Assert.AreSame(own, first.sharedMaterial);
            UiDestroyLater.DestroyAll();
            Assert.IsTrue(copy == null, "the copy is destroyed after it");
        }

        [Test]
        public void ObjectsWithColoursOfTheirOwnWearACopyEach()
        {
            var mesh = Plane();
            MeshRenderer first = Shown(mesh), second = Shown(mesh);
            Show(Target(first, mesh, FilterOf(first), Color.red), Target(second, mesh, FilterOf(second), Color.green));
            Assert.AreEqual((Color32)Color.red, FilterOf(first).sharedMesh.colors32[0]);
            Assert.AreEqual((Color32)Color.green, FilterOf(second).sharedMesh.colors32[0]);
        }

        [Test]
        public void NewColoursGoIntoTheCopyThatStandsThereAndAnObjectLeftOutGetsItsMeshBack()
        {
            Mesh kept = Plane(), left = Plane();
            MeshRenderer first = Shown(kept), second = Shown(left);
            Show(Target(first, kept, kept, Color.red), Target(second, left, left, Color.red));
            var copy = FilterOf(first).sharedMesh;
            Show(Target(first, kept, kept, Color.green));
            Assert.AreSame(copy, FilterOf(first).sharedMesh, "the mesh was copied again for new colours");
            Assert.AreEqual((Color32)Color.green, copy.colors32[0]);
            Assert.AreSame(left, FilterOf(second).sharedMesh);
            Assert.AreNotSame(unlit, second.sharedMaterial);
        }

        [Test]
        public void WhatWasAssignedMeanwhileStaysAndADestroyedCopyLeavesTheModelsOwn()
        {
            Mesh mesh = Plane(), other = Plane(), assigned = Plane();
            MeshRenderer first = Shown(mesh), second = Shown(other);
            var targets = new[] { Target(first, mesh, mesh, Color.red), Target(second, other, other, Color.red) };
            Show(targets);
            FilterOf(first).sharedMesh = assigned;
            Object.DestroyImmediate(FilterOf(second).sharedMesh);
            Show(targets);
            Assert.AreSame(assigned, FilterOf(first).sharedMesh, "new colours took the filter back");
            Assert.IsTrue(FilterOf(second).sharedMesh != null, "the preview is made again where its copy went");
            Object.DestroyImmediate(FilterOf(second).sharedMesh);
            preview.Restore();
            Assert.AreSame(assigned, FilterOf(first).sharedMesh, "an assignment made while the preview stood is lost");
            Assert.AreSame(other, FilterOf(second).sharedMesh);
        }

        [Test]
        public void ColoursThatChangeWithEveryTickReachEveryObject()
        {
            var painted = new HashSet<int>();
            var targets = Enumerable.Range(0, 3).Select(i =>
            {
                var mesh = Plane();
                // Longer than a slice: one object each time it is asked for.
                return Target(Shown(mesh), mesh, mesh, Color.red, () => { painted.Add(i); SpinWait.SpinUntil(() => false, 3); });
            }).ToList();
            for (int i = 0; i < 3; i++) preview.Show(targets);
            CollectionAssert.AreEquivalent(new[] { 0, 1, 2 }, painted, "the first ones were painted over and over");
        }

        [Test]
        public void AFailureLeavesTheModelAsItWas()
        {
            Mesh mesh = Plane(), other = Plane();
            MeshRenderer first = Shown(mesh), second = Shown(other);
            var failing = Target(second, other, other, Color.red, () => throw new InvalidOperationException("no colours"));
            Assert.Throws<InvalidOperationException>(() =>
            {
                preview.Show(new List<VertexColorPreview.Target> { Target(first, mesh, mesh, Color.red), failing });
                try { Finish(); }
                catch (TargetInvocationException wrapped) { throw wrapped.InnerException; }
            });
            Assert.AreSame(mesh, FilterOf(first).sharedMesh);
            Assert.AreSame(other, FilterOf(second).sharedMesh);
            Assert.IsFalse(preview.On);
        }

        // The colour layers' half of the tab, from its colours to the filters and back.
        [Test]
        public void TheLayersColoursStandOnTheModelAndComeBackAfterASave()
        {
            var mesh = Plane();
            var renderer = Shown(mesh);
            var filter = FilterOf(renderer);
            var tool = new VertexColorBakingTool();
            void Set(string field, object value) => typeof(VertexColorBakingTool).GetField(field, Private).SetValue(tool, value);
            Set("shown", true); Set("layerInUse", true); Set("bakeKind", VertexColorBakingTool.BakeKind.Layers);
            Set("layerTargets", new List<MeshEntry> { new MeshEntry { originalMesh = mesh, meshFilter = filter, renderer = renderer } });
            Set("layerColors", new[] { new[] { Color.red, Color.red, Color.red } });
            try
            {
                typeof(VertexColorBakingTool).GetMethod("ShowLayerPreview", Private).Invoke(tool, null);
                Assert.AreEqual((Color32)Color.red, filter.sharedMesh.colors32[0]);
                Assert.AreSame(mesh, typeof(VertexColorBakingTool).GetMethod("ModelMeshOf", Private).Invoke(tool, new object[] { filter }),
                    "the hierarchy's list reads the model's mesh");
                PreviewMeshSwaps.RestoreAll(true);
                Assert.AreSame(mesh, filter.sharedMesh);
                UiLater.Tick();
                UiLater.Tick();
                Assert.AreNotSame(mesh, filter.sharedMesh);
            }
            finally { tool.RestorePreview(); }
            Assert.AreSame(mesh, filter.sharedMesh);
        }
    }
}
