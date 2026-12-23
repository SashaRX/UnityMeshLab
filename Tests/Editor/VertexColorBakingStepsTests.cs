using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    // The Baking tab reads a root's meshes and checks what the colour layers paint in the editor ticks after a change,
    // never in a frame: the steps give what the one call gave.
    public sealed class VertexColorBakingStepsTests
    {
        const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
        static void Set(object target, string name, object value) => target.GetType().GetField(name, Fields).SetValue(target, value);
        static T Get<T>(object target, string name) => (T)target.GetType().GetField(name, Fields).GetValue(target);
        static void Call(object target, string name, params object[] arguments) => target.GetType().GetMethod(name, Fields).Invoke(target, arguments);

        sealed class FailedRead : IEnumerator<bool>
        {
            internal bool disposed;
            public bool Current => true;
            object IEnumerator.Current => Current;
            public bool MoveNext() => throw new InvalidOperationException("Injected Baking read failure");
            public void Reset() => throw new NotSupportedException();
            public void Dispose() { disposed = true; }
        }

        static UiPreviewScheduler.Work ScheduledCallback(VertexColorBakingTool tool, UiPreviewScheduler.Pump pump, string callback, string field)
        {
            var advance = (Func<long, UiPreviewScheduler.Result>)Delegate.CreateDelegate(typeof(Func<long, UiPreviewScheduler.Result>),
                tool, tool.GetType().GetMethod(callback, Fields));
            // The pump's test clock counts turns; the client still uses the real Stopwatch for its own loop.
            var work = new UiPreviewScheduler.Work(pump, until => advance(long.MaxValue));
            Set(tool, field, work);
            return work;
        }

        static IEnumerator<bool> CompletedRead(Action completed)
        {
            yield return true;
            completed();
        }

        static void ExpectReadFailure()
            => LogAssert.Expect(LogType.Error, "[MeshLab][General] Preview: Injected Baking read failure");

        readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in owned) if (o != null) Object.DestroyImmediate(o);
            owned.Clear();
        }

        GameObject Part(string name, Transform parent, bool mesh = true)
        {
            var go = new GameObject(name);
            owned.Add(go);
            if (parent != null) go.transform.SetParent(parent, false);
            if (mesh)
            {
                var source = Object.Instantiate(Resources.GetBuiltinResource<Mesh>("Cube.fbx"));
                owned.Add(source);
                go.AddComponent<MeshFilter>().sharedMesh = source;
                go.AddComponent<MeshRenderer>();
            }
            return go;
        }

        static void RunToEnd(IEnumerator<bool> steps)
        {
            int guard = 0;
            while (steps.MoveNext()) Assert.Less(++guard, 100000);
        }

        [Test]
        public void TheRootsMeshesReadInStepsAreTheActiveRenderersInHierarchyOrder()
        {
            var root = Part("Root", null, false);
            var a = Part("A", root.transform);
            var a1 = Part("A1", a.transform);
            var off = Part("Off", root.transform);
            Part("UnderOff", off.transform);
            off.SetActive(false);
            Part("Wall_COL", root.transform);
            var disabled = Part("Disabled", root.transform);
            disabled.GetComponent<MeshRenderer>().enabled = false;
            Part("Empty", root.transform, false);
            for (int i = 0; i < 70; i++) Part("Many" + i, root.transform);

            var tool = new VertexColorBakingTool();
            Set(tool, "hierarchyMode", true);
            RunToEnd(tool.ReadHierarchySteps(root));

            var read = Get<List<MeshEntry>>(tool, "hierarchyEntries").Select(e => e.renderer).ToList();
            var expected = root.GetComponentsInChildren<MeshRenderer>(true)
                .Where(r => r.enabled && r.gameObject.activeInHierarchy && !MeshHygieneUtility.IsCollisionNodeName(r.name)).ToList();
            CollectionAssert.AreEqual(expected, read);
            Assert.AreSame(a.GetComponent<MeshRenderer>(), read[0]);
            Assert.AreSame(a1.GetComponent<MeshRenderer>(), read[1]);
            Assert.AreSame(root, Get<GameObject>(tool, "hierarchyRoot"));
            Assert.IsTrue(Get<bool>(tool, "hierarchyEntriesBuilt"));
        }

        [Test]
        public void ASelectionOfOnlySkinnedMeshesIsKnownForWhatItIs()
        {
            var root = Part("Hero", null, false);
            Part("Body", root.transform, false).AddComponent<SkinnedMeshRenderer>();
            var tool = new VertexColorBakingTool();
            var before = Selection.activeGameObject;
            try
            {
                Selection.activeGameObject = root;
                Call(tool, "LookForSkinned");
                Assert.AreEqual("Hero", Get<string>(tool, "skinnedOnly"));
                Part("Sword", root.transform);
                Call(tool, "LookForSkinned");
                Assert.IsNull(Get<string>(tool, "skinnedOnly"), "It has a mesh without bones");

                Set(tool, "hierarchyMode", true);
                RunToEnd(tool.ReadHierarchySteps(root));
                Assert.IsNull(Get<string>(tool, "skinnedOnly"), "The sword is listed");
                root.transform.Find("Sword").gameObject.SetActive(false);
                RunToEnd(tool.ReadHierarchySteps(root));
                Assert.AreEqual("Hero", Get<string>(tool, "skinnedOnly"));
            }
            finally { Selection.activeGameObject = before; }
        }

        [Test]
        public void IncludeTicksChangedWhileTheRootIsReadAreKept()
        {
            var root = Part("Root", null, false);
            for (int i = 0; i < 70; i++) Part("Many" + i, root.transform);
            var tool = new VertexColorBakingTool();
            Set(tool, "hierarchyMode", true);
            RunToEnd(tool.ReadHierarchySteps(root));
            var list = Get<List<MeshEntry>>(tool, "hierarchyEntries");
            list[0].include = false;

            var again = tool.ReadHierarchySteps(root);
            Assert.IsTrue(again.MoveNext(), "The read takes more than one step");
            list[0].include = true;
            list[5].include = false;
            RunToEnd(again);
            var read = Get<List<MeshEntry>>(tool, "hierarchyEntries");
            Assert.IsTrue(read[0].include, "A tick set back on during the read stays on");
            Assert.IsFalse(read[5].include, "A tick cleared during the read stays cleared");
            Assert.AreEqual(1, read.Count(e => !e.include));
        }

        [Test]
        public void ReturningToTheListedRootDropsTheReadOfAnother()
        {
            var a = Part("A", null, false);
            Part("A0", a.transform);
            var b = Part("B", null, false);
            for (int i = 0; i < 70; i++) Part("B" + i, b.transform);
            var tool = new VertexColorBakingTool();
            Set(tool, "hierarchyMode", true);
            void Call(string method) => tool.GetType().GetMethod(method, Fields).Invoke(tool, null);
            try
            {
                Selection.activeGameObject = a;
                Call("RefreshHierarchyEntriesIfNeeded");
                RunToEnd(Get<IEnumerator<bool>>(tool, "hierarchyRead"));
                Call("StopHierarchyRead");
                Assert.AreSame(a, Get<GameObject>(tool, "hierarchyRoot"));

                Selection.activeGameObject = b;
                Call("RefreshHierarchyEntriesIfNeeded");
                var read = Get<IEnumerator<bool>>(tool, "hierarchyRead");
                Assert.IsNotNull(read);
                Assert.IsTrue(read.MoveNext(), "B takes more than one step");

                Selection.activeGameObject = a;
                Call("RefreshHierarchyEntriesIfNeeded");
                Assert.IsNull(Get<IEnumerator<bool>>(tool, "hierarchyRead"), "B's read is dropped");
                Assert.AreSame(a, Get<GameObject>(tool, "hierarchyRoot"));
                Assert.AreEqual(1, Get<List<MeshEntry>>(tool, "hierarchyEntries").Count);
            }
            finally
            {
                Call("StopHierarchyRead");
                Selection.activeGameObject = null;
            }
        }

        [Test]
        public void TheCheckOfWhatTheLayersPaintKeepsTheModelUntilAMeshChanges()
        {
            var root = Part("Root", null, false);
            var a = Part("A", root.transform);
            Part("B", root.transform);
            var context = new UvToolContext();
            var tool = new VertexColorBakingTool();
            Set(tool, "ctx", context);
            Set(tool, "bakeKind", VertexColorBakingTool.BakeKind.Layers);
            Set(tool, "hierarchyMode", true);
            try
            {
                RunToEnd(tool.ReadHierarchySteps(root));
                tool.CheckLayerTargetsNow();
                Assert.AreEqual(2, Get<List<MeshEntry>>(tool, "layerTargets").Count);
                var model = tool.ReadLayerModel();
                Set(tool, "layerModel", model);

                tool.CheckLayerTargetsNow();
                Assert.AreSame(model, Get<VertexPaintModel>(tool, "layerModel"), "Nothing changed: the model read stays");

                var mesh = a.GetComponent<MeshFilter>().sharedMesh;
                mesh.colors = Enumerable.Repeat(Color.red, mesh.vertexCount).ToArray();
                EditorUtility.SetDirty(mesh);
                tool.CheckLayerTargetsNow();
                Assert.IsNull(Get<VertexPaintModel>(tool, "layerModel"), "A mesh edited: read again");

                Set(tool, "layerModel", tool.ReadLayerModel());
                Get<List<MeshEntry>>(tool, "hierarchyEntries")[1].include = false;
                tool.CheckLayerTargetsNow();
                Assert.AreEqual(1, Get<List<MeshEntry>>(tool, "layerTargets").Count, "A mesh left out is not painted");
                Assert.IsNull(Get<VertexPaintModel>(tool, "layerModel"));
            }
            finally { tool.GetType().GetMethod("ForgetLayers", Fields).Invoke(tool, null); }
        }

        [Test]
        public void FailedHierarchyReadIsDisposedAndTheNextSourceCanBeScheduled()
        {
            var root = Part("Recovered root", null, false);
            Part("A", root.transform); Part("B", root.transform);
            var tool = new VertexColorBakingTool();
            Set(tool, "shown", true); Set(tool, "hierarchyMode", true);
            long clock = 0;
            var pump = new UiPreviewScheduler.Pump(() => clock++, 1000);
            var work = ScheduledCallback(tool, pump, "AdvanceHierarchyRead", "hierarchyReadWork");
            var failed = new FailedRead();
            var level = UvtLog.Current; var categories = UvtLog.EnabledCategories;
            try
            {
                UvtLog.Current = UvtLog.Level.Error; UvtLog.EnabledCategories |= UvtLog.Category.General;
                Call(tool, "StartHierarchyRead", root); Set(tool, "hierarchyRead", failed);
                ExpectReadFailure(); pump.Tick();
                Assert.IsTrue(failed.disposed); Assert.IsNull(Get<IEnumerator<bool>>(tool, "hierarchyRead"));
                Assert.IsFalse(work.IsScheduled); Assert.IsFalse(Get<bool>(tool, "hierarchyEntriesBuilt"));
                Call(tool, "StartHierarchyRead", root);
                Assert.IsTrue(work.IsScheduled, "A failed callback must not leave a separate hooked flag blocking replacement work.");
                pump.Tick();
                Assert.IsFalse(work.IsScheduled); Assert.AreEqual(0, pump.Pending);
                Assert.AreEqual(2, Get<List<MeshEntry>>(tool, "hierarchyEntries").Count);
                Assert.AreSame(root, Get<GameObject>(tool, "hierarchyRoot"));
            }
            finally
            {
                Call(tool, "StopHierarchyRead"); pump.Tick();
                UvtLog.Current = level; UvtLog.EnabledCategories = categories;
            }
        }

        [Test]
        public void FailedLayerReadIsDisposedAndAnEditCanScheduleAReplacement()
        {
            var tool = new VertexColorBakingTool();
            Set(tool, "shown", true); Set(tool, "bakeKind", VertexColorBakingTool.BakeKind.Layers);
            long clock = 0;
            var pump = new UiPreviewScheduler.Pump(() => clock++, 1000);
            var work = ScheduledCallback(tool, pump, "LayerUpdate", "layerUpdateWork");
            var failed = new FailedRead(); bool completed = false;
            var level = UvtLog.Current; var categories = UvtLog.EnabledCategories;
            try
            {
                UvtLog.Current = UvtLog.Level.Error; UvtLog.EnabledCategories |= UvtLog.Category.General;
                Call(tool, "RequestLayers"); Set(tool, "layerRead", failed);
                ExpectReadFailure(); pump.Tick();
                Assert.IsTrue(failed.disposed); Assert.IsNull(Get<IEnumerator<bool>>(tool, "layerRead"));
                Assert.IsFalse(work.IsScheduled); Assert.IsTrue(Get<bool>(tool, "layerFailed"));
                Call(tool, "RequestLayers"); Set(tool, "layerRead", CompletedRead(() => completed = true));
                Assert.IsTrue(work.IsScheduled);
                for (int i = 0; i < 4 && work.IsScheduled; i++) pump.Tick();
                Assert.IsTrue(completed); Assert.IsFalse(work.IsScheduled);
                Assert.IsNull(Get<IEnumerator<bool>>(tool, "layerRead")); Assert.AreEqual(0, pump.Pending);
            }
            finally
            {
                Call(tool, "ForgetLayers"); pump.Tick();
                UvtLog.Current = level; UvtLog.EnabledCategories = categories;
            }
        }

        [Test]
        public void FailedLayerReadRetiresAnAlreadyRunningWorkerWithoutPublishingItsColors()
        {
            var tool = new VertexColorBakingTool();
            Set(tool, "shown", true); Set(tool, "bakeKind", VertexColorBakingTool.BakeKind.Layers);
            long clock = 0;
            var pump = new UiPreviewScheduler.Pump(() => clock++, 1000);
            var work = ScheduledCallback(tool, pump, "LayerUpdate", "layerUpdateWork");
            var completion = new TaskCompletionSource<Color[][]>();
            using var cancellation = new CancellationTokenSource();
            var token = cancellation.Token;
            Set(tool, "layerTask", completion.Task); Set(tool, "layerCancel", cancellation);
            Set(tool, "layerTaskTargets", Get<List<MeshEntry>>(tool, "layerTargets"));
            Set(tool, "layerRead", new FailedRead());
            var level = UvtLog.Current; var categories = UvtLog.EnabledCategories;
            try
            {
                UvtLog.Current = UvtLog.Level.Error; UvtLog.EnabledCategories |= UvtLog.Category.General;
                Call(tool, "HookLayerUpdate"); ExpectReadFailure(); pump.Tick();
                Assert.IsTrue(token.IsCancellationRequested); Assert.IsTrue(work.IsScheduled);
                completion.SetResult(Array.Empty<Color[]>()); // a worker can complete just before observing cancellation
                pump.Tick();
                Assert.IsFalse(work.IsScheduled); Assert.IsNull(Get<Task<Color[][]>>(tool, "layerTask"));
                Assert.IsNull(Get<Color[][]>(tool, "layerColors")); Assert.AreEqual(0, pump.Pending);
                Assert.Throws<ObjectDisposedException>(() => cancellation.Cancel());
            }
            finally
            {
                Call(tool, "ForgetLayers"); pump.Tick();
                UvtLog.Current = level; UvtLog.EnabledCategories = categories;
            }
        }
    }
}
