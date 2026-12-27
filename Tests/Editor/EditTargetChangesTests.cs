using System.Collections.Generic;
using NUnit.Framework;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    // What a batch of object changes does to the hub's Target fold: a drag publishes one every frame, and only a change
    // of the shown object may make the hub read its levels or count its overrides again.
    public sealed class EditTargetChangesTests
    {
        readonly List<GameObject> objects = new List<GameObject>();
        GameObject shown, part, elsewhere;

        [SetUp]
        public void CreateObjects()
        {
            shown = Make("Shown");
            part = Make("Part");
            part.transform.SetParent(shown.transform, false);
            elsewhere = Make("Elsewhere");
        }

        [TearDown]
        public void DestroyObjects()
        {
            foreach (var go in objects) if (go) Object.DestroyImmediate(go);
            objects.Clear();
        }

        GameObject Make(string name)
        {
            var go = new GameObject(name);
            objects.Add(go);
            return go;
        }

        static Scene Scene => SceneManager.GetActiveScene();

        // The builder is a struct: every push goes through the one the test made.
        delegate void Push(ref ObjectChangeEventStream.Builder builder);

        static EditTargetChanges.Effect Judge(GameObject shownRoot, Push push)
        {
            var builder = new ObjectChangeEventStream.Builder(Allocator.Temp);
            try
            {
                push(ref builder);
                var stream = builder.ToStream(Allocator.Temp);
                try { return EditTargetChanges.Of(ref stream, shownRoot); }
                finally { stream.Dispose(); }
            }
            finally { builder.Dispose(); }
        }

        static Push Moved(Object changed) => (ref ObjectChangeEventStream.Builder builder) =>
        {
            var args = new ChangeGameObjectOrComponentPropertiesEventArgs(SessionIds.UnityId(changed.SessionId()), Scene);
            builder.PushChangeGameObjectOrComponentPropertiesEvent(ref args);
        };

        [Test]
        public void DraggingAnotherObjectLeavesTheTargetAlone()
        {
            Assert.AreEqual(EditTargetChanges.Effect.None, Judge(shown, Moved(elsewhere.transform)));
        }

        [Test]
        public void DraggingAPartOfTheShownObjectCountsItsOverridesOnly()
        {
            Assert.AreEqual(EditTargetChanges.Effect.Overrides, Judge(shown, Moved(part.transform)));
            Assert.AreEqual(EditTargetChanges.Effect.Overrides, Judge(shown, Moved(shown)));
        }

        [Test]
        public void AMeshSetOnTheShownObjectReadsTheChainAgain()
        {
            var filter = part.AddComponent<MeshFilter>();
            Assert.AreEqual(EditTargetChanges.Effect.Chain, Judge(shown, Moved(filter)));
        }

        [Test]
        public void APartMovedOutOfTheShownObjectReadsTheChainAgain()
        {
            part.transform.SetParent(elsewhere.transform, false);
            Assert.AreEqual(EditTargetChanges.Effect.Chain, Judge(shown, (ref ObjectChangeEventStream.Builder builder) =>
            {
                var args = new ChangeGameObjectParentEventArgs(SessionIds.UnityId(part.SessionId()), Scene, SessionIds.UnityId(shown.SessionId()), Scene, SessionIds.UnityId(elsewhere.SessionId()));
                builder.PushChangeGameObjectParentEvent(ref args);
            }));
            Assert.AreEqual(EditTargetChanges.Effect.None, Judge(shown, (ref ObjectChangeEventStream.Builder builder) =>
            {
                var args = new ChangeGameObjectParentEventArgs(SessionIds.UnityId(part.SessionId()), Scene, SessionIds.UnityId(elsewhere.SessionId()), Scene, SessionIds.UnityId(0));
                builder.PushChangeGameObjectParentEvent(ref args);
            }), "moved from an object outside the shown one to the scene's root");
        }

        [Test]
        public void ADestroyedObjectReadsTheChainAgain()
        {
            Assert.AreEqual(EditTargetChanges.Effect.Chain, Judge(shown, (ref ObjectChangeEventStream.Builder builder) =>
            {
                var args = new DestroyGameObjectHierarchyEventArgs(SessionIds.UnityId(elsewhere.SessionId()), Scene);
                builder.PushDestroyGameObjectHierarchyEvent(ref args);
            }));
        }

        [Test]
        public void TheLargestEffectOfABatchStands()
        {
            Assert.AreEqual(EditTargetChanges.Effect.Overrides, Judge(shown, (ref ObjectChangeEventStream.Builder builder) =>
            {
                Moved(elsewhere.transform)(ref builder);
                Moved(part.transform)(ref builder);
                Moved(elsewhere)(ref builder);
            }));
        }

        [Test]
        public void NothingShownIsNeverTouched()
        {
            Assert.AreEqual(EditTargetChanges.Effect.None, Judge(null, Moved(part.transform)));
        }
    }
}
