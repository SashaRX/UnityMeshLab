// Deterministic invalidation-boundary tests complement the staged FBX tests' actual editor event delivery.
// Scenes, components, SerializedObjects and references are real Unity objects. Only the event stream is built
// explicitly, so a global invalidation or array resize lands at precisely the suspended iterator under test.
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Unity.Collections;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab.Tests
{
    // No [NonParallelizable]: Unity's test framework ships NUnit 3.5, which has no such attribute; EditMode runs one test at a time.
    public sealed class FbxSceneGenerationTests
    {
        const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const string AbsentModel = "Assets/__MeshLabGeneration_Model.fbx";
        readonly List<Scene> scenes = new List<Scene>();
        string folder;

        [TearDown]
        public void Cleanup()
        {
            foreach (var scene in scenes)
                if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
            scenes.Clear();
            if (folder != null) AssetDatabase.DeleteAsset(folder);
            folder = null;
        }

        Scene NewScene()
        {
            var scene = EditorSceneManager.NewPreviewScene();
            scenes.Add(scene);
            return scene;
        }

        static GameObject In(Scene scene, string name)
        {
            var go = new GameObject(name);
            SceneManager.MoveGameObjectToScene(go, scene);
            return go;
        }

        [Test]
        public void AnAssetChangeCannotReuseTheGenerationOfAnEarlierSceneChange()
        {
            var scene = NewScene();
            using var project = new ProjectProbe(AbsentModel);
            project.LocalChange(scene);
            int walkStartedAt = project.Generation(scene);

            project.AssetChange();

            Assert.Greater(project.Generation(scene), walkStartedAt,
                "A local count of one followed by a global change must not become the same combined generation.");
            int firstGlobal = project.Generation(scene);
            project.AssetChange();
            Assert.Greater(project.Generation(scene), firstGlobal, "Every global change cancels earlier walks.");
        }

        [Test]
        public void GlobalInvalidationPreservesEveryScenesLocalGeneration()
        {
            var first = NewScene();
            var second = NewScene();
            using var project = new ProjectProbe(AbsentModel);
            project.LocalChange(first);
            project.LocalChange(second);
            project.LocalChange(second);
            int firstBefore = project.Generation(first), secondBefore = project.Generation(second);

            project.AssetChange();

            int firstAdvance = project.Generation(first) - firstBefore;
            int secondAdvance = project.Generation(second) - secondBefore;
            Assert.Greater(firstAdvance, 0);
            Assert.AreEqual(firstAdvance, secondAdvance,
                "A global invalidation adds one shared generation; it must not erase different local histories.");
        }

        [Test]
        public void ALocalStructureChangeInvalidatesOnlyItsOwnScene()
        {
            var changed = NewScene();
            var untouched = NewScene();
            using var project = new ProjectProbe(AbsentModel);
            project.RememberNegative(changed);
            project.RememberNegative(untouched);
            int before = project.Generation(untouched);

            project.LocalChange(changed);

            Assert.IsNull(project.Answer(changed), "A structural edit needs a fresh walk of that scene.");
            Assert.That(project.Answer(untouched), Is.False, "Another scene's completed answer stays valid.");
            Assert.AreEqual(before, project.Generation(untouched));
        }

        [Test]
        public void AMoveBetweenScenesInvalidatesBothSceneAnswers()
        {
            var previous = NewScene();
            var next = NewScene();
            var moved = In(previous, "Moved");
            using var project = new ProjectProbe(AbsentModel);
            project.RememberNegative(previous);
            project.RememberNegative(next);
            SceneManager.MoveGameObjectToScene(moved, next);

            project.Publish((ref ObjectChangeEventStream.Builder builder) =>
            {
                var change = new ChangeGameObjectParentEventArgs(SessionIds.UnityId(moved.SessionId()), previous, SessionIds.UnityId(0), next, SessionIds.UnityId(0));
                builder.PushChangeGameObjectParentEvent(ref change);
            });

            Assert.IsNull(project.Answer(previous));
            Assert.IsNull(project.Answer(next));
            Assert.Greater(project.Generation(previous), 0);
            Assert.Greater(project.Generation(next), 0);
        }

        [Test]
        public void AChangedSerializedArrayRetiresOnlyItsActiveIterator()
        {
            var scene = NewScene();
            var fixture = ReferenceArray(scene);
            var mesh = PersistentMesh(out string modelPath);
            using var project = new ProjectProbe(modelPath);
            using var walk = new WalkProbe(fixture.transform, modelPath);
            project.SetActiveWalk(walk.Value);
            walk.UntilProperty("slots.Array.data[0].marker");

            using (var serialized = new SerializedObject(fixture))
            {
                serialized.Update();
                var slots = serialized.FindProperty("slots");
                slots.arraySize = 1;
                slots.GetArrayElementAtIndex(0).FindPropertyRelative("asset").objectReferenceValue = mesh;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            project.PropertyChange(fixture);

            Assert.DoesNotThrow(() => walk.Step());
            Assert.AreEqual(1, walk.Seen,
                "The changed component's suspended cursor must be retired before traversing the old array again.");
            walk.Finish();
            project.SetActiveWalk(null);
            project.RememberNegative(scene); // The interrupted object's fresh inspection is still pending.

            Assert.That(project.Answer(scene), Is.True,
                "The queued object must be inspected with a new SerializedObject before the negative answer is used.");
            Assert.AreSame(mesh, fixture.slots.Single().asset);
        }

        [Test]
        public void AnUnrelatedPropertyChangeDoesNotRetireTheActiveSerializedIterator()
        {
            var scene = NewScene();
            var fixture = ReferenceArray(scene);
            var unrelated = In(scene, "Unrelated");
            using var project = new ProjectProbe(AbsentModel);
            using var walk = new WalkProbe(fixture.transform, AbsentModel);
            project.SetActiveWalk(walk.Value);
            walk.UntilProperty("slots.Array.data[0].marker");
            var cursor = walk.Cursor;

            unrelated.transform.localPosition = Vector3.one;
            project.PropertyChange(unrelated.transform);
            walk.Step();

            Assert.AreEqual(0, walk.Seen, "An unrelated edit must not skip the array still being inspected.");
            Assert.AreSame(cursor, walk.Cursor, "The unchanged component keeps its current iterator.");
            StringAssert.StartsWith("slots.Array.data[1]", walk.Cursor.propertyPath);
            walk.Finish();
            Assert.IsFalse(walk.Holds);
            project.SetActiveWalk(null);
        }

        static FbxReferenceFixture ReferenceArray(Scene scene)
        {
            var fixture = In(scene, "References").AddComponent<FbxReferenceFixture>();
            fixture.slots = Enumerable.Range(0, 32)
                .Select(i => new FbxReferenceFixture.Slot { marker = i }).ToArray();
            return fixture;
        }

        Mesh PersistentMesh(out string modelPath)
        {
            folder = "Assets/MeshLabGenerations_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            modelPath = folder + "/Referenced.asset";
            var mesh = new Mesh
            {
                name = "Reference",
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up },
                triangles = new[] { 0, 1, 2 }
            };
            AssetDatabase.CreateAsset(mesh, modelPath);
            AssetDatabase.SaveAssets();
            return mesh;
        }

        delegate void Push(ref ObjectChangeEventStream.Builder builder);

        sealed class ProjectProbe : IDisposable
        {
            static readonly Type Type = typeof(FbxNodeRename).GetNestedType("Project", BindingFlags.NonPublic);
            readonly object project;

            internal ProjectProbe(string path)
                => project = Activator.CreateInstance(Type, Members, null, new object[] { path }, null);

            object Call(string method, params object[] arguments)
                => Type.GetMethod(method, Members).Invoke(project, arguments);

            internal int Generation(Scene scene) => (int)Call("ChangesIn", scene);
            internal bool? Answer(Scene scene) => (bool?)Call("Answer", scene);
            internal void RememberNegative(Scene scene)
                => ((Dictionary<int, bool>)Type.GetField("scenes", Members).GetValue(project))[scene.SessionId()] = false;

            internal void SetActiveWalk(object walk)
            {
                // Older heads had no per-component cursor guard. Keep the test runnable there: their event handler
                // cannot retire the active cursor, and the progress assertion above must fail instead.
                Type.GetField("checking", Members)?.SetValue(project, walk);
            }

            internal void LocalChange(Scene scene) => Publish((ref ObjectChangeEventStream.Builder builder) =>
            {
                var change = new ChangeSceneEventArgs(scene);
                builder.PushChangeSceneEvent(ref change);
            });

            internal void AssetChange() => Publish((ref ObjectChangeEventStream.Builder builder) =>
            {
                var change = new ChangeAssetObjectPropertiesEventArgs(default, SessionIds.UnityId(0), default);
                builder.PushChangeAssetObjectPropertiesEvent(ref change);
            });

            internal void PropertyChange(Component component) => Publish((ref ObjectChangeEventStream.Builder builder) =>
            {
                var change = new ChangeGameObjectOrComponentPropertiesEventArgs(SessionIds.UnityId(component.SessionId()), component.gameObject.scene);
                builder.PushChangeGameObjectOrComponentPropertiesEvent(ref change);
            });

            internal void Publish(Push push)
            {
                var builder = new ObjectChangeEventStream.Builder(Allocator.Temp);
                try
                {
                    push(ref builder);
                    var stream = builder.ToStream(Allocator.Temp);
                    try { Call("Changed", stream); }
                    finally { stream.Dispose(); }
                }
                finally { builder.Dispose(); }
            }

            public void Dispose() => ((IDisposable)project).Dispose();
        }

        sealed class WalkProbe : IDisposable
        {
            static readonly Type Type = typeof(FbxNodeRename).GetNestedType("SceneWalk", BindingFlags.NonPublic);
            internal readonly object Value;
            readonly Stopwatch clock = Stopwatch.StartNew();

            internal WalkProbe(Transform target, string modelPath)
                => Value = Activator.CreateInstance(Type, Members, null, new object[] { new[] { target }, modelPath }, null);

            // A deadline already passed yields at every property, independently of CPU speed or scene size.
            internal bool Step() => (bool)Type.GetMethod("Step", Members).Invoke(Value, new object[] { clock, -1d });
            internal int Seen => (int)Type.GetField("seen", Members).GetValue(Value);
            internal bool Holds => (bool)Type.GetField("holds", Members).GetValue(Value);
            internal SerializedProperty Cursor => FindCursor(Type.GetField("scan", Members).GetValue(Value));

            internal void UntilProperty(string path)
            {
                for (int i = 0; i < 512 && Step(); i++)
                    if (Cursor?.propertyPath == path) return;
                Assert.Fail("The walk did not suspend inside the real serialized array at " + path);
            }

            internal void Finish()
            {
                for (int i = 0; i < 2048; i++)
                    if (!Step()) return;
                Assert.Fail("The small scene walk did not finish.");
            }

            static SerializedProperty FindCursor(object iterator)
            {
                if (iterator == null) return null;
                var values = iterator.GetType().GetFields(Members).Select(f => f.GetValue(iterator)).ToArray();
                var property = values.OfType<SerializedProperty>().FirstOrDefault();
                if (property != null) return property;
                foreach (var child in values.OfType<IEnumerator<bool>>())
                {
                    property = FindCursor(child);
                    if (property != null) return property;
                }
                return null;
            }

            public void Dispose() => ((IDisposable)Value).Dispose();
        }
    }
}
#endif
