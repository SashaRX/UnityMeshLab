// UvTransferSelectedOnlyTests.cs — Make Selected Only of UV2 Transfer: the button stands on the Setup page of a model of
// several meshes, names the mesh it takes, and a press makes the lightmap UVs of that mesh and its LODs while the others
// keep what they have, with Atlas per mesh on and off, on triangles and on the quads of a Keep Quads import.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    public sealed class UvTransferSelectedOnlyTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        readonly List<Object> owned = new List<Object>();
        Object[] selection;
        UvToolContext ctx;
        UvTransferWorkflow workflow;

        [SetUp]
        public void KeepTheSelection()
        {
            selection = Selection.objects;
            Selection.objects = Array.Empty<Object>();
        }

        [TearDown]
        public void Cleanup()
        {
            Selection.objects = selection;
            if (ctx != null)
                foreach (var entry in ctx.MeshEntries)
                {
                    owned.Add(entry.repackedMesh);
                    owned.Add(entry.transferredMesh);
                    owned.Add(entry.originalMesh);
                }
            foreach (var o in owned) if (o) Object.DestroyImmediate(o);
            owned.Clear();
            ctx = null;
        }

        // A box of six faces, each an island of its own in UV0.
        Mesh Box(string name, bool quads, float size)
        {
            var positions = new List<Vector3>();
            var uv = new List<Vector2>();
            var corners = new[] { new Vector3(-1, -1, 1), new Vector3(1, -1, 1), new Vector3(1, 1, 1), new Vector3(-1, 1, 1) };
            var faces = new[] { Quaternion.identity, Quaternion.Euler(0, 90, 0), Quaternion.Euler(0, 180, 0), Quaternion.Euler(0, 270, 0),
                Quaternion.Euler(90, 0, 0), Quaternion.Euler(-90, 0, 0) };
            for (int f = 0; f < faces.Length; f++)
                foreach (var corner in corners)
                {
                    positions.Add(faces[f] * corner * size);
                    uv.Add(new Vector2((f % 3 + .5f + corner.x * .4f) / 3f, (f / 3 + .5f + corner.y * .4f) / 2f));
                }
            var mesh = new Mesh { name = name };
            mesh.SetVertices(positions);
            mesh.SetUVs(0, uv);
            if (quads) mesh.SetIndices(Enumerable.Range(0, positions.Count).ToArray(), MeshTopology.Quads, 0);
            else mesh.SetTriangles(Enumerable.Range(0, faces.Length).SelectMany(f => new[] { 0, 1, 2, 0, 2, 3 }.Select(i => f * 4 + i)).ToArray(), 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            owned.Add(mesh);
            return mesh;
        }

        MeshRenderer Part(Transform parent, string name, bool quads, float size)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = Box(name, quads, size);
            return go.AddComponent<MeshRenderer>();
        }

        // Each part with a LOD0 and a LOD1 under one LODGroup.
        void Model(bool atlasPerMesh, bool quads, params string[] parts)
        {
            var root = new GameObject("Selected only test");
            owned.Add(root);
            var levels = Enumerable.Range(0, 2).Select(lod => parts.Select((part, i) =>
                (Renderer)Part(root.transform, part + "_LOD" + lod, quads, 1f + i)).ToArray()).ToArray();
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.5f, levels[0]), new LOD(.1f, levels[1]) });
            ctx = new UvToolContext();
            ctx.Refresh(group);
            ctx.RepackPerMesh = atlasPerMesh;
            ctx.RepackResolutionMode = ResolutionMode.Manual;
            ctx.AtlasResolution = 128;
            workflow = new UvTransferWorkflow();
            typeof(UvTransferWorkflow).GetField("ctx", Private).SetValue(workflow, ctx);
        }

        MeshEntry Entry(string part, int lod) => ctx.MeshEntries.Single(e => e.renderer.name == part + "_LOD" + lod);

        object Call(string method, params object[] args) => typeof(UvTransferWorkflow).GetMethod(method, Private).Invoke(workflow, args);

        List<string> Selected() => (List<string>)Call("SelectedMeshes");

        UiStage Stage(int n) => (UiStage)Call("Stage", n);

        string ResultWords() => (((UiState state, string words, string tooltip))Call("RunResult")).words;

        bool SourceMissing() => (bool)typeof(UvTransferWorkflow).GetProperty("SourceMissing", Private).GetValue(workflow);

        static IEnumerator Await(Task run)
        {
            while (!run.IsCompleted) yield return null;
            run.GetAwaiter().GetResult();
        }

        static void AssertUnitUv2(Mesh mesh)
        {
            var uv2 = mesh.uv2;
            Assert.AreEqual(mesh.vertexCount, uv2.Length, mesh.name + " has a lightmap UV");
            Assert.IsTrue(uv2.All(p => p.x >= 0 && p.x <= 1 && p.y >= 0 && p.y <= 1), mesh.name + " stays in the unit square");
        }

        [Test]
        public void TheSelectedMeshesAreTheTickedOnesAmongThemWithAnyLodSelected()
        {
            MeshEntry Part(string key, int lod, bool include = true) => new MeshEntry { meshGroupKey = key, lodIndex = lod, include = include };
            MeshEntry door0 = Part("Door", 0), door1 = Part("Door", 1), wall0 = Part("Wall", 0), roof0 = Part("Roof", 0, include: false);
            var model = new[] { door0, door1, wall0, roof0 };
            List<string> Keys(params MeshEntry[] selected) => UvTransferWorkflow.SelectedMeshKeys(model, selected.Contains);

            CollectionAssert.AreEqual(new[] { "Door" }, Keys(door1), "a LOD stands for its mesh");
            CollectionAssert.AreEqual(new[] { "Door", "Wall" }, Keys(wall0, door0));
            CollectionAssert.AreEqual(new[] { "Wall" }, Keys(wall0, roof0), "one without a tick keeps its UV2");
            CollectionAssert.AreEqual(new[] { "Roof" }, Keys(roof0), "named, for the button to say what to tick");
            CollectionAssert.IsEmpty(Keys());
            Assert.IsNull(UvTransferWorkflow.SelectedMeshKeys(new[] { door0, door1 }, _ => true), "a model of one mesh has no others");
        }

        [Test]
        public void TheMeshPickedInTheListComesBeforeTheHierarchysSelection()
        {
            Model(false, false, "Door", "Wall");
            CollectionAssert.IsEmpty(Selected());
            Selection.objects = new Object[] { Entry("Wall", 1).renderer.gameObject };
            // What the tab does when Unity tells of the selection, a moment later than here.
            Call("ForgetSelectedObjects");
            CollectionAssert.AreEqual(new[] { "Wall" }, Selected());
            ctx.IsolatedMeshGroupKey = "Door";
            CollectionAssert.AreEqual(new[] { "Door" }, Selected());
        }

        [Test]
        public void TheButtonIsOffWithTheReasonUntilAMeshCanBeMade()
        {
            Model(false, false, "Door", "Wall");
            string Blocked() => (string)Call("SelectedOnlyBlockedBy", Selected());
            StringAssert.StartsWith("No mesh is selected.", Blocked());
            ctx.IsolatedMeshGroupKey = "Door";
            Assert.IsNull(Blocked());
            Entry("Door", 0).include = false;
            StringAssert.StartsWith("LOD0 of Door is not ticked", Blocked());
        }

        [Test]
        public void WithRepackOffTheSelectedMeshNeedsALayoutOfItsOwnAndNoOther()
        {
            Model(false, false, "Door", "Wall");
            typeof(UvTransferWorkflow).GetField("stageRunRepack", Private).SetValue(workflow, false);
            var door = Entry("Door", 0);
            var file = door.Baseline ? door.Baseline : door.originalMesh;
            file.uv2 = file.uv;
            string Blocked() => (string)Call("SelectedOnlyBlockedBy", Selected());
            ctx.IsolatedMeshGroupKey = "Door";
            Assert.IsNull(Blocked(), "Wall, which has none, is not in the run");
            Entry("Door", 1).include = false;
            StringAssert.Contains("no other LOD of Door is ticked", Blocked());
            Entry("Door", 1).include = true;
            ctx.IsolatedMeshGroupKey = "Wall";
            StringAssert.Contains("LOD0 of Wall has no lightmap UV of its own", Blocked());
        }

        [UnityTest]
        public IEnumerator TheOtherMeshesKeepTheUv2TheyHave([Values(false, true)] bool atlasPerMesh, [Values(false, true)] bool quads)
        {
            Model(atlasPerMesh, quads, "Door", "Wall");
            var topology = quads ? MeshTopology.Quads : MeshTopology.Triangles;
            yield return Await((Task)Call("ExecRunPipelineAsync"));
            Mesh wall0 = Entry("Wall", 0).repackedMesh, wall1 = Entry("Wall", 1).transferredMesh;
            Mesh door0 = Entry("Door", 0).repackedMesh, door1 = Entry("Door", 1).transferredMesh;
            Assert.IsTrue(wall0 && wall1 && door0 && door1, "the whole model is made first");

            ctx.IsolatedMeshGroupKey = "Door";
            yield return Await((Task)Call("ExecRunSelectedAsync", Selected()));

            Assert.IsFalse(door0 || door1, "the selected mesh is made anew, its LODs with it");
            foreach (var mesh in new[] { Entry("Door", 0).repackedMesh, Entry("Door", 1).transferredMesh })
            {
                Assert.IsTrue(mesh);
                AssertUnitUv2(mesh);
                Assert.AreEqual(topology, mesh.GetTopology(0), "the faces stay what they were");
            }
            Assert.IsTrue(wall0 && wall1, "the other mesh's UV2, not saved, is still there");
            Assert.AreSame(wall0, Entry("Wall", 0).repackedMesh);
            Assert.AreSame(wall1, Entry("Wall", 1).transferredMesh);
            Assert.IsTrue(ctx.MeshEntries.All(e => e.include), "the ticks are as they were");
            Assert.IsTrue(ctx.HasRepack && ctx.HasTransfer);
            StringAssert.StartsWith("New UV2 made for 2 LODs.", ResultWords());
        }

        [UnityTest]
        public IEnumerator AMeshThatWasNotToBeMadeIsNoFaultOfTheResult([Values(false, true)] bool atlasPerMesh)
        {
            Model(atlasPerMesh, false, "Door", "Wall");
            ctx.IsolatedMeshGroupKey = "Door";
            yield return Await((Task)Call("ExecRunSelectedAsync", Selected()));

            Assert.IsTrue(Entry("Door", 0).repackedMesh && Entry("Door", 1).transferredMesh);
            Assert.IsFalse(Entry("Wall", 0).HasNewUv2 || Entry("Wall", 1).HasNewUv2);
            StringAssert.StartsWith("New UV2 made for 2 LODs.", ResultWords(), "neither out of date nor a mesh left out");
            Assert.AreEqual(UiState.Ok, Stage(4).State);
            Assert.AreEqual(UiState.Ok, Stage(5).State);
            Assert.IsFalse(SourceMissing(), "Check & Save shows the result");

            // After a run over the whole model a mesh without a UV2 is one left out again.
            yield return Await((Task)Call("ExecRunPipelineAsync"));
            var wall = Entry("Wall", 1);
            Assert.IsTrue(wall.transferredMesh);
            Object.DestroyImmediate(wall.transferredMesh);
            wall.transferredMesh = null;
            Assert.AreEqual(UiState.Warning, Stage(5).State);
            StringAssert.Contains("Wall_LOD1", ResultWords());
        }

        [UnityTest]
        public IEnumerator AMeshMadeInPartIsStillNamedAfterARunOverAnother()
        {
            Model(false, false, "Door", "Wall");
            yield return Await((Task)Call("ExecRunPipelineAsync"));
            var door = Entry("Door", 1);
            Assert.IsTrue(door.transferredMesh);
            Object.DestroyImmediate(door.transferredMesh);
            door.transferredMesh = null;

            ctx.IsolatedMeshGroupKey = "Wall";
            yield return Await((Task)Call("ExecRunSelectedAsync", Selected()));

            Assert.AreEqual(UiState.Warning, Stage(5).State);
            StringAssert.Contains("Door_LOD1", ResultWords(), "its LOD0 is new and would be saved without it");
        }

        [UnityTest]
        public IEnumerator ALodOfTheAtlasBeforeStaysOutOfDateAfterARunOverAnotherMesh()
        {
            Model(false, false, "Door", "Wall");
            yield return Await((Task)Call("ExecRunPipelineAsync"));
            ctx.IsolatedMeshGroupKey = "Wall";
            ctx.AtlasResolution = 256;
            yield return Await((Task)Call("ExecRunSelectedAsync", Selected()));
            Assert.AreEqual(UiState.Ok, Stage(5).State, "Door keeps the whole result of the settings before");

            System.Func<Task> repack = () => (Task)Call("ExecRepackOnlyAsync");
            yield return Await((Task)Call("RunStageRecorded", 4, repack));
            Assert.AreEqual(UiState.Stale, Stage(5).State);
            yield return Await((Task)Call("ExecRunSelectedAsync", Selected()));
            Assert.AreEqual(UiState.Stale, Stage(5).State, "LOD0 of Door lies in the new atlas, its LOD1 in the one before");
        }

        [UnityTest]
        public IEnumerator AMeshWithoutOtherLodsIsMadeWhole()
        {
            Model(false, false, "Handle", "Wall", "Door");
            Entry("Handle", 1).include = false;
            yield return Await((Task)Call("ExecRunPipelineAsync"));
            ctx.IsolatedMeshGroupKey = "Handle";
            yield return Await((Task)Call("ExecRunSelectedAsync", Selected()));

            Assert.IsTrue(Entry("Handle", 0).repackedMesh);
            Assert.IsTrue(Entry("Wall", 1).transferredMesh);
            StringAssert.StartsWith("New UV2 made for 2 LODs.", ResultWords(), "no Transfer was needed, so none is missing");
            ctx.LodsShareLod0Lightmap = !ctx.LodsShareLod0Lightmap;
            Assert.AreEqual(UiState.Stale, Stage(5).State, "Wall_LOD1 was made for the other choice");
            yield return Await((Task)Call("ExecRunSelectedAsync", Selected()));
            Assert.AreEqual(UiState.Stale, Stage(5).State, "a run that made no Transfer leaves it so");
            ctx.LodsShareLod0Lightmap = !ctx.LodsShareLod0Lightmap;
            yield return Await((Task)Call("ExecRunSelectedAsync", Selected()));
            Assert.AreEqual(UiState.Ok, Stage(5).State, "Wall_LOD1 holds what this choice makes");
            Entry("Door", 1).include = false;
            yield return Await((Task)Call("ExecRunSelectedAsync", Selected()));
            Assert.AreEqual(UiState.Ok, Stage(5).State, "a LOD without a tick is no other setting");
        }

        [UnityTest]
        public IEnumerator ALodNamedUnlikeItsSourceIsOutOfDateOnceTheSourceIsMadeAlone()
        {
            Model(false, false, "Lamp");
            var lod1 = Entry("Lamp", 1);
            lod1.meshGroupKey = "LampSimple";
            yield return Await((Task)Call("ExecRunPipelineAsync"));
            Assert.IsTrue(lod1.transferredMesh, "made from the only LOD0 there is");
            Assert.AreEqual(UiState.Ok, Stage(5).State);
            ctx.IsolatedMeshGroupKey = "Lamp";
            yield return Await((Task)Call("ExecRunSelectedAsync", Selected()));

            Assert.IsTrue(lod1.transferredMesh);
            Assert.AreEqual(UiState.Stale, Stage(5).State, "it lies in the atlas before");
        }

        static UiLandmark? Button(string label)
        {
            string key = UiLandmarks.Key(label);
            return UiLandmarks.Shown.Where(mark => mark.Key == key).Select(mark => (UiLandmark?)mark).FirstOrDefault();
        }

        [UnityTest]
        public IEnumerator TheButtonStandsUnderTheMainOneAndAPressMakesTheSelectedMesh([Values(false, true)] bool atlasPerMesh)
        {
            Model(atlasPerMesh, false, "Door", "Wall");
            var window = ScriptableObject.CreateInstance<SidebarWindow>();
            try
            {
                window.draw = workflow.OnDrawSidebar;
                window.ShowUtility();
                window.position = new Rect(0, 0, 420, 900);
                yield return null;
                window.Paint();
                var main = Button("Make Lightmap UVs");
                var selected = Button(UvTransferWorkflow.MakeSelectedOnly);
                Assert.IsTrue(main.HasValue, "the main button");
                Assert.IsTrue(selected.HasValue, "the button for the selected mesh stands there before one is selected");
                Assert.IsFalse(selected.Value.Enabled);
                Assert.Greater(selected.Value.Rect.yMin, main.Value.Rect.yMin);

                ctx.IsolatedMeshGroupKey = "Door";
                window.Paint();
                selected = Button(UvTransferWorkflow.MakeSelectedOnly);
                Assert.AreEqual("Make Selected Only (Door)", selected.Value.Label);
                Assert.IsTrue(selected.Value.Enabled);
                Assert.IsTrue(selected.Value.OnScreen, "in view, where a press reaches it: " + selected.Value.Rect);

                window.Click(selected.Value.Rect.center);
                bool InFlight() => ((IUvToolBusy)workflow).Busy;
                Assert.IsTrue(InFlight(), "the press starts the run; heard at " + window.heard + ", the button at " + selected.Value.Rect);
                window.Paint();
                Assert.IsFalse(Button(UvTransferWorkflow.MakeSelectedOnly).Value.Enabled, "off while it runs");
                while (InFlight()) yield return null;
                Assert.IsTrue(Entry("Door", 0).repackedMesh && Entry("Door", 1).transferredMesh);
                Assert.IsFalse(Entry("Wall", 0).HasNewUv2 || Entry("Wall", 1).HasNewUv2);
            }
            finally { window.Close(); }
        }

        [UnityTest]
        public IEnumerator AModelOfOneMeshHasNoSuchButton()
        {
            Model(false, false, "Door");
            var window = ScriptableObject.CreateInstance<SidebarWindow>();
            try
            {
                window.draw = workflow.OnDrawSidebar;
                window.ShowUtility();
                window.position = new Rect(0, 0, 420, 900);
                yield return null;
                window.Paint();
                Assert.IsTrue(Button("Make Lightmap UVs").HasValue);
                Assert.IsFalse(Button(UvTransferWorkflow.MakeSelectedOnly).HasValue);
            }
            finally { window.Close(); }
        }

        public sealed class SidebarWindow : EditorWindow
        {
            internal Action draw;
            // Where the last mouse event reached the controls.
            internal Vector2 heard;

            void OnGUI()
            {
                if (Event.current.isMouse) heard = Event.current.mousePosition;
                var whole = new Rect(0, 0, position.width, position.height);
                UiLandmarks.Begin(true, whole);
                UiLandmarks.DrawnByWindow(false);
                try { draw?.Invoke(); }
                finally { UiLandmarks.End(); }
            }

            void OnDisable() => UiLandmarks.Begin(false, default);

            void Send(EventType type, Vector2 at) =>
                SendEvent(new Event { type = type, mousePosition = at, button = 0, clickCount = type == EventType.MouseMove ? 0 : 1 });

            internal void Paint()
            {
                SendEvent(new Event { type = EventType.Layout });
                SendEvent(new Event { type = EventType.Repaint });
            }

            internal void Click(Vector2 at)
            {
                // The window's own frame moves a position on its way to the controls: a move of the mouse tells by how much.
                wantsMouseMove = true;
                Send(EventType.MouseMove, at);
                at += at - heard;
                Send(EventType.MouseDown, at);
                Send(EventType.MouseUp, at);
            }
        }
    }
}
