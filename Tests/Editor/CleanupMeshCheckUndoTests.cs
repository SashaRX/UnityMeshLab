using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    // Exercise Unity's actual Undo stack and the hub's subscribed OnUndoRedo callback.
    // Calling Cleanup.OnRefresh directly would hide a missing hub invalidation.
    public sealed class CleanupMeshCheckUndoTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        static readonly Type CheckType = typeof(CleanupTool).GetNestedType("MeshCheck", BindingFlags.NonPublic);
        readonly List<Object> owned = new List<Object>();
        readonly Dictionary<string, string> preferences = new Dictionary<string, string>();
        string folder;
        Object previousSelection;
        UvToolHub hub;
        UvToolContext context;
        CleanupTool tool;
        Mesh source;
        MeshFilter filter;

        static object Get(object target, string field) => target.GetType().GetField(field, Private).GetValue(target);
        static object Call(object target, string method, params object[] args)
            => target.GetType().GetMethod(method, Private).Invoke(target, args);
        static object Check(string row) => Enum.Parse(CheckType, row);
        void Run(string row, bool fix) => Call(tool, "RunMeshRow", Check(row), fix);
        string State(string row) => Call(tool, "StateOf", Check(row)).ToString();
        void Show(string row) => Call(tool, "SetShownCheck", Check(row));
        MeshEntry Entry => context.MeshEntries.Single();

        [SetUp]
        public void RememberEditorState()
        {
            previousSelection = Selection.activeObject;
            RememberPreference("Hub");
            // Prevent another test's saved preview mode from affecting this fixture.
            EditorPrefs.DeleteKey(MeshLabWindowPreferences.Key("Hub"));
            string name = "__MeshLabCleanupMeshCheckUndo_" + Guid.NewGuid().ToString("N");
            folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", name));
        }

        void RememberPreference(string name)
        {
            string key = MeshLabWindowPreferences.Key(name);
            if (!preferences.ContainsKey(key))
                preferences.Add(key, EditorPrefs.HasKey(key) ? EditorPrefs.GetString(key) : null);
        }

        [TearDown]
        public void Cleanup()
        {
            // Redo can restore a native mesh under a new managed wrapper; retain the live one.
            if (filter && filter.sharedMesh && filter.sharedMesh != source)
                owned.Add(filter.sharedMesh);
            if (hub) Object.DestroyImmediate(hub);
            hub = null;
            Selection.activeObject = previousSelection;
            foreach (var item in owned)
                if (item && !AssetDatabase.Contains(item)) Object.DestroyImmediate(item);
            owned.Clear();
            if (!string.IsNullOrEmpty(folder)) AssetDatabase.DeleteAsset(folder);
            Undo.ClearAll();
            foreach (var preference in preferences)
                if (preference.Value == null) EditorPrefs.DeleteKey(preference.Key);
                else EditorPrefs.SetString(preference.Key, preference.Value);
            preferences.Clear();
        }

        void OpenFixture(bool standalone)
        {
            // Every vertex starts referenced. Removing the second, collinear face leaves
            // vertices 3,4,5 unused while the Unused row still holds its previous OK result.
            source = new Mesh {
                name = "CleanupUndoFixture",
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up,
                    new Vector3(2, 0, 0), new Vector3(3, 0, 0), new Vector3(4, 0, 0) },
                triangles = new[] { 0, 1, 2, 3, 4, 5 },
                uv = new[] { Vector2.zero, Vector2.right, Vector2.up,
                    new Vector2(.2f, .2f), new Vector2(.3f, .3f), new Vector2(.4f, .4f) }
            };
            source.uv2 = source.uv.Select(uv => uv * .5f + Vector2.one * .1f).ToArray();
            source.normals = Enumerable.Repeat(Vector3.forward, 6).ToArray();
            source.tangents = Enumerable.Repeat(new Vector4(1, 0, 0, 1), 6).ToArray();
            source.colors = Enumerable.Range(0, 6).Select(i => new Color(i / 6f, .4f, .7f, 1)).ToArray();
            owned.Add(source); // Also dispose it if asset creation fails.
            AssetDatabase.CreateAsset(source, folder + "/Fixture.asset");
            var go = new GameObject("CleanupUndoFixture_LOD0");
            owned.Add(go);
            filter = go.AddComponent<MeshFilter>();
            filter.sharedMesh = source;
            var renderer = go.AddComponent<MeshRenderer>();

            hub = ScriptableObject.CreateInstance<UvToolHub>();
            context = (UvToolContext)Get(hub, "ctx");
            var tools = (List<IUvTool>)Get(hub, "tools");
            foreach (var available in tools) RememberPreference("Fill." + available.ToolId);
            RememberPreference("Fill.cleanup");
            tool = tools.OfType<CleanupTool>().FirstOrDefault();
            if (tool == null)
            {
                // Module preferences must not silently skip this regression.
                tool = new CleanupTool();
                tools.Add(tool);
            }
            Call(hub, "SwitchTool", tools.IndexOf(tool));
            if (standalone) context.RefreshStandalone(renderer);
            else
            {
                var group = go.AddComponent<LODGroup>();
                group.SetLODs(new[] { new LOD(.5f, new Renderer[] { renderer }) });
                context.Refresh(group);
            }
            Undo.ClearAll();
            Call(tool, "ScanMesh");
            Assert.AreEqual("Checked", State("Unused"));
            Assert.IsFalse((bool)Call(tool, "HasIssues", Check("Unused")));
        }

        Mesh RemoveDegenerateFace()
        {
            Undo.IncrementCurrentGroup();
            Run("Degenerate", true);
            Undo.FlushUndoRecordObjects();
            var edited = filter.sharedMesh;
            owned.Add(edited);
            Assert.AreNotSame(source, edited, "asset geometry is edited in a scene clone");
            Assert.AreSame(edited, Entry.originalMesh);
            Assert.AreSame(edited, Entry.sceneEditMesh);
            Assert.AreEqual(6, edited.vertexCount);
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, edited.triangles);
            Assert.AreEqual("Stale", State("Unused"));
            return edited;
        }

        void AssertInvalidatedByUndo()
        {
            Assert.IsNull(Get(tool, "meshReport"), "the real hub Undo/Redo callback clears the report");
            Assert.IsNull(Get(tool, "shownCheck"), "Undo/Redo clears the active highlight");
            Assert.IsEmpty((IList)Get(tool, "shownShapes"), "no old vertex indices survive Undo/Redo");
            foreach (string row in Enum.GetNames(CheckType)) Assert.AreEqual("NotChecked", State(row), row);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void StaleCheckLeavesGeometryDirtyStateAndUndoHistoryUntouched(bool standalone)
        {
            OpenFixture(standalone);
            var original = TransferMeshSnapshot.Capture(source);
            var edited = RemoveDegenerateFace();
            var afterFix = TransferMeshSnapshot.Capture(edited);
            var entry = Entry;
            Undo.IncrementCurrentGroup(); // The next GUI action has its own group, even if empty.
            int group = Undo.GetCurrentGroup();
            string groupName = Undo.GetCurrentGroupName();
            int sourceDirty = EditorUtility.GetDirtyCount(source);
            int editedDirty = EditorUtility.GetDirtyCount(edited);
            int filterDirty = EditorUtility.GetDirtyCount(filter);

            Run("Unused", false);
            Show("Unused");
            Run("Unused", false); // Repeated Check with an active highlight is also read-only.
            Undo.FlushUndoRecordObjects();

            Assert.AreEqual("Checked", State("Unused"));
            Assert.IsTrue((bool)Call(tool, "CanFix", Check("Unused")));
            Assert.AreSame(entry, Entry);
            Assert.AreSame(edited, filter.sharedMesh);
            Assert.AreSame(edited, entry.originalMesh);
            Assert.AreSame(edited, entry.sceneEditMesh);
            Assert.AreSame(source, entry.fbxMesh);
            CollectionAssert.AreEqual(original, TransferMeshSnapshot.Capture(source));
            CollectionAssert.AreEqual(afterFix, TransferMeshSnapshot.Capture(edited));
            Assert.AreEqual(sourceDirty, EditorUtility.GetDirtyCount(source));
            Assert.AreEqual(editedDirty, EditorUtility.GetDirtyCount(edited));
            Assert.AreEqual(filterDirty, EditorUtility.GetDirtyCount(filter));
            Assert.AreEqual(group, Undo.GetCurrentGroup());
            Assert.AreEqual(groupName, Undo.GetCurrentGroupName());
            Assert.IsNotEmpty((IList)Get(tool, "shownShapes"));

            // Check added no operation: one Undo reaches the preceding explicit face fix.
            Undo.PerformUndo();
            Assert.AreSame(source, filter.sharedMesh);
            Assert.AreSame(source, Entry.originalMesh);
            Assert.IsNull(Entry.sceneEditMesh);
            AssertInvalidatedByUndo();
            CollectionAssert.AreEqual(original, TransferMeshSnapshot.Capture(source));

            // A fresh read/highlight after Undo must also preserve the redo stack.
            Run("Degenerate", false);
            Show("Degenerate");
            Assert.IsNotEmpty((IList)Get(tool, "shownShapes"));
            Undo.PerformRedo();
            var redone = filter.sharedMesh;
            owned.Add(redone);
            Assert.AreNotSame(source, redone);
            Assert.AreSame(source, Entry.fbxMesh);
            Assert.AreEqual(redone.GetInstanceID(), Entry.sceneEditMesh.GetInstanceID());
            CollectionAssert.AreEqual(afterFix, TransferMeshSnapshot.Capture(redone));
            CollectionAssert.AreEqual(original, TransferMeshSnapshot.Capture(source));
            AssertInvalidatedByUndo();
        }

        // Ctrl+Z in the middle of a long fix: the meshes it holds are of the model before the Undo, so it must not go on.
        [TestCase(false)]
        [TestCase(true)]
        public void UndoStopsTheRunInFlight(bool standalone)
        {
            OpenFixture(standalone);
            RemoveDegenerateFace();
            static IEnumerator<float> Waiting()
            {
                for (int step = 0; step < 1000; step++)
                {
                    UiJob.RestOfFrame();
                    yield return 0f;
                }
            }
            var job = new UiJob("Cleanup test").InSlices("Waiting", Waiting);
            Call(tool, "RunMeshJob", job, "Test");
            try
            {
                job.Advance();
                Assert.IsTrue(tool.Busy);

                Undo.PerformUndo();
                Assert.AreSame(source, filter.sharedMesh);
                AssertInvalidatedByUndo();
                job.Advance();
                Assert.IsFalse(tool.Busy, "the run stopped with the model it worked on");
            }
            finally
            {
                job.Cancel();
                job.Advance();
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ExplicitUnusedFixHasItsOwnUndoStepAndRedoRestoresCompaction(bool standalone)
        {
            OpenFixture(standalone);
            var original = TransferMeshSnapshot.Capture(source);
            var edited = RemoveDegenerateFace();
            var beforeCompaction = TransferMeshSnapshot.Capture(edited);
            Run("Unused", false);
            Show("Unused");
            Assert.IsNotEmpty((IList)Get(tool, "shownShapes"));

            Undo.IncrementCurrentGroup();
            Run("Unused", true);
            Undo.FlushUndoRecordObjects();
            Assert.AreEqual(3, edited.vertexCount);
            var compacted = TransferMeshSnapshot.Capture(edited);
            Assert.AreEqual("Checked", State("Unused"));
            Assert.IsFalse((bool)Call(tool, "HasIssues", Check("Unused")));
            Assert.IsNull(Get(tool, "shownCheck"));
            Assert.IsEmpty((IList)Get(tool, "shownShapes"));

            Undo.PerformUndo();
            Assert.AreNotSame(source, filter.sharedMesh, "only the explicit vertex fix is undone");
            CollectionAssert.AreEqual(beforeCompaction, TransferMeshSnapshot.Capture(filter.sharedMesh));
            AssertInvalidatedByUndo();
            Run("Unused", false);
            Show("Unused");
            Assert.IsNotEmpty((IList)Get(tool, "shownShapes"));

            Undo.PerformRedo();
            CollectionAssert.AreEqual(compacted, TransferMeshSnapshot.Capture(filter.sharedMesh));
            AssertInvalidatedByUndo();

            Undo.PerformUndo();
            CollectionAssert.AreEqual(beforeCompaction, TransferMeshSnapshot.Capture(filter.sharedMesh));
            Undo.PerformUndo();
            Assert.AreSame(source, filter.sharedMesh, "the next Undo reaches the independent face fix");
            CollectionAssert.AreEqual(original, TransferMeshSnapshot.Capture(source));
            AssertInvalidatedByUndo();
        }
    }
}
