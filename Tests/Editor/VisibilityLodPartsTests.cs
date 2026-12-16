using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    // A LODGroup whose first LOD holds meshes of several names is judged a part per name (VisibilityScene.Listing.Parts):
    // a fence's back panel gets a verdict of its own, with its meshes of the same name in the later LODs, and what the parts
    // share (a mesh merged from them) goes only when every part does.
    public sealed class VisibilityLodPartsTests
    {
        const int FixtureLayer = 31;
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        readonly List<Object> owned = new List<Object>();
        Mesh mesh;
        GameObject fence;
        Renderer body0, front0, back0, body1, back1, merged2;

        [SetUp]
        public void CreateFence()
        {
            mesh = new Mesh { name = "Visibility parts quad" };
            mesh.vertices = new[] { new Vector3(-1, -1, 0), new Vector3(-1, 1, 0), new Vector3(1, 1, 0), new Vector3(1, -1, 0) };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            owned.Add(mesh);
            fence = new GameObject("Concrete_Fence_A_6") { layer = FixtureLayer };
            owned.Add(fence);
            body0 = Part("Fence_LOD0");
            front0 = Part("Fence_Front_LOD0");
            back0 = Part("Fence_Back_LOD0");
            body1 = Part("Fence_LOD1");
            back1 = Part("fence_back_LOD1");
            merged2 = Part("Fence_Merged_LOD2");
            fence.AddComponent<LODGroup>().SetLODs(new[]
            {
                new LOD(.5f, new[] { body0, front0, back0 }),
                new LOD(.2f, new[] { body1, back1 }),
                new LOD(.05f, new[] { merged2 }),
            });
        }

        [TearDown]
        public void DestroyFence()
        {
            foreach (var item in owned)
                if (item != null) Object.DestroyImmediate(item);
            owned.Clear();
        }

        Renderer Part(string name, GameObject under = null)
        {
            var go = new GameObject(name) { layer = FixtureLayer };
            go.transform.SetParent((under ?? fence).transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            return go.AddComponent<MeshRenderer>();
        }

        static VisibilitySettings Settings(bool parts = true) => new VisibilitySettings { layers = 1 << FixtureLayer, lodParts = parts };

        // The open scenes' objects on the fixture's layer, as a run lists them.
        static List<VisibilityScene.Listed> Listed(VisibilitySettings settings)
        {
            var listing = new VisibilityScene.Listing(settings);
            var run = listing.Run(null);
            while (run.MoveNext()) { }
            return listing.Result;
        }

        [Test]
        public void SeveralNamesInTheFirstLodAreAPartEach()
        {
            var listed = Listed(Settings());

            Assert.AreEqual(3, listed.Count, "Fence, Fence_Front and Fence_Back are a part each.");
            Assert.AreSame(body0.gameObject, listed[0].gameObject);
            Assert.AreSame(front0.gameObject, listed[1].gameObject);
            Assert.AreSame(back0.gameObject, listed[2].gameObject);
            foreach (var part in listed)
            {
                Assert.AreSame(fence, part.group);
                Assert.AreEqual(3, part.groupParts);
                CollectionAssert.AreEqual(new[] { merged2 }, part.groupRest, "The merged mesh of the last LOD is no part's.");
            }
            CollectionAssert.AreEqual(new[] { body0 }, listed[0].judged);
            CollectionAssert.AreEqual(new[] { body0, body1 }, listed[0].all);
            CollectionAssert.AreEqual(new[] { front0 }, listed[1].all, "The front has no mesh in the later LODs.");
            CollectionAssert.AreEqual(new[] { back0 }, listed[2].judged, "A part is judged by its first LOD's mesh.");
            CollectionAssert.AreEqual(new[] { back0, back1 }, listed[2].all, "The same name in a later LOD is the part's, whatever its case.");
        }

        [Test]
        public void OneNameInTheFirstLodStaysOneObject()
        {
            fence.GetComponent<LODGroup>().SetLODs(new[] { new LOD(.5f, new[] { body0 }), new LOD(.2f, new[] { body1, back1 }) });
            // The renderers no LOD lists now are objects of their own: off, they are not listed.
            foreach (var r in new[] { front0, back0, merged2 }) r.enabled = false;

            var listed = Listed(Settings());

            Assert.AreEqual(1, listed.Count);
            Assert.AreSame(fence, listed[0].gameObject);
            Assert.IsNull(listed[0].group);
            CollectionAssert.AreEqual(new[] { body0, body1, back1 }, listed[0].all);
        }

        [Test]
        public void PartsOffKeepsTheLodGroupWhole()
        {
            var listed = Listed(Settings(parts: false));

            Assert.AreEqual(1, listed.Count);
            Assert.AreSame(fence, listed[0].gameObject);
            Assert.AreEqual(6, listed[0].all.Length);
            CollectionAssert.AreEqual(new[] { body0, front0, back0 }, listed[0].judged);
        }

        // ---- The tab: a part turns off alone, and what the parts share only with the last of them.

        static VisibilityResult Result(VisibilityScene.Listed part) => new VisibilityResult
        {
            target = new VisibilityTarget
            {
                gameObject = part.gameObject, renderers = part.all, judged = part.judged, group = part.group,
                groupRest = part.groupRest, groupParts = part.groupParts,
            },
            state = VisibilityState.Hidden, samples = 32,
        };

        static void Toggle(VisibilityTool tool, bool on, params VisibilityResult[] which) =>
            typeof(VisibilityTool).GetMethod("SetRenderers", Private).Invoke(tool, new object[] { which, on, "Visibility parts test" });

        VisibilityTool Tool(out List<VisibilityResult> results)
        {
            results = Listed(Settings()).Select(Result).ToList();
            var tool = new VisibilityTool();
            typeof(VisibilityTool).GetField("results", Private).SetValue(tool, results);
            return tool;
        }

        void ForgetUndo()
        {
            foreach (var r in new[] { body0, front0, back0, body1, back1, merged2 }) Undo.ClearUndo(r);
        }

        [Test]
        public void ALaterLodMeshSelectedFindsItsPart()
        {
            var results = Listed(Settings()).Select(Result).ToList();

            var held = VisibilityTool.HeldAt(VisibilityTool.ByObject(results), back1.transform);

            CollectionAssert.AreEqual(new[] { results[2] }, held, "The back's mesh of the next LOD is the back's.");
        }

        [Test]
        public void ALaterLodMeshUnderAnotherPartsObjectStillFindsItsOwnPart()
        {
            // The back's next LOD sits under the body's object, which is an object of the list itself and holds no mesh of
            // the back: the walk goes on to the LODGroup's root.
            back1.transform.SetParent(body0.transform, false);
            var results = Listed(Settings()).Select(Result).ToList();

            var held = VisibilityTool.HeldAt(VisibilityTool.ByObject(results), back1.transform);

            CollectionAssert.AreEqual(new[] { results[2] }, held);
        }

        [Test]
        public void APartTurnsOffAloneInEveryLod()
        {
            var tool = Tool(out var results);
            try
            {
                Toggle(tool, false, results[2]);

                Assert.IsFalse(back0.enabled);
                Assert.IsFalse(back1.enabled, "The back's mesh of the next LOD goes with it.");
                foreach (var r in new[] { body0, front0, body1, merged2 }) Assert.IsTrue(r.enabled, r.name + " stays on.");
            }
            finally { ForgetUndo(); }
        }

        [Test]
        public void WhatThePartsShareGoesWithTheLastPartAndComesBackWithAny()
        {
            var tool = Tool(out var results);
            try
            {
                Toggle(tool, false, results[0], results[1]);
                Assert.IsTrue(merged2.enabled, "The back is still shown: the merged mesh stays.");

                Toggle(tool, false, results[2]);
                Assert.IsFalse(merged2.enabled, "Every part is off: the merged mesh shows nothing of its own.");

                Toggle(tool, true, results[1]);
                Assert.IsTrue(front0.enabled);
                Assert.IsTrue(merged2.enabled, "A part shown again shows the merged mesh too.");
                Assert.IsFalse(back0.enabled, "The other parts stay off.");
            }
            finally { ForgetUndo(); }
        }

        [Test]
        public void AllPartsTurnedOffTogetherTakeWhatTheyShare()
        {
            var tool = Tool(out var results);
            try
            {
                Toggle(tool, false, results.ToArray());

                foreach (var r in new[] { body0, front0, back0, body1, back1, merged2 }) Assert.IsFalse(r.enabled, r.name);
            }
            finally { ForgetUndo(); }
        }
    }
}
