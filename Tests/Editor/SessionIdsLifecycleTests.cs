// Exercise the editor's real tables and objects, including lookups made while assemblies unload.
#if UNITY_6000_4_OR_NEWER
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
{
    public sealed class SessionIdsLifecycleTests
    {
        const string Key = "SashaRX.UnityMeshLab.LifecycleTests.";
        const string Prefix = "Assets/__MeshLabIdTest_";
        static string Folder => SessionState.GetString(Key + "Folder", "");
        static Scene Fixture => SceneManager.GetSceneByPath(Folder + "/Ids.unity");

        static GameObject Open()
        {
            string name = "__MeshLabIdTest_" + System.Guid.NewGuid().ToString("N");
            string folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", name));
            Assert.AreEqual("Assets/" + name, folder);
            SessionState.SetString(Key + "Folder", folder);
            SessionState.SetInt(Key + "Active", SceneManager.GetActiveScene().SessionId());
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            Assert.IsTrue(SceneManager.SetActiveScene(scene));
            var root = new GameObject("Subject");
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, folder + "/Ids.unity"));
            return root;
        }

        [TearDown]
        public void Cleanup()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= NumberLate;
            if (Folder.StartsWith(Prefix, System.StringComparison.Ordinal))
            {
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    var previous = SceneManager.GetSceneAt(i);
                    if (previous.isLoaded && previous.SessionId() == SessionState.GetInt(Key + "Active", 0))
                        SceneManager.SetActiveScene(previous);
                }
                var scene = Fixture;
                if (scene.IsValid() && scene.isLoaded) EditorSceneManager.CloseScene(scene, true);
                AssetDatabase.DeleteAsset(Folder);
            }
            SessionState.EraseString(Key + "Folder");
            foreach (string field in new[] { "Root", "Scene", "Late", "Active" }) SessionState.EraseInt(Key + field);
        }

        static void NumberLate()
        {
            var root = Fixture.GetRootGameObjects().Single();
            SessionState.SetInt(Key + "Late", root.transform.SessionId());
        }

        static bool pending;

        static void CheckRecovered()
        {
            Assert.IsFalse(pending, "The static field must have been reset by a real reload.");
            var scene = Fixture;
            Assert.IsTrue(scene.IsValid() && scene.isLoaded);
            var root = scene.GetRootGameObjects().Single();
            Assert.AreEqual(SessionState.GetInt(Key + "Scene", 0), scene.SessionId());
            int early = SessionState.GetInt(Key + "Root", 0);
            int late = SessionState.GetInt(Key + "Late", 0);
            Assert.AreNotEqual(0, late);
            Assert.AreSame(root, SessionIds.ToObject(early));
            Assert.AreSame(root.transform, SessionIds.ToObject(late));
            Assert.AreEqual(early, root.SessionId());
            Assert.AreEqual(late, root.transform.SessionId());
        }

        [UnityTest]
        public IEnumerator ObjectAndSceneSurviveTwoReloads()
        {
            var root = Open();
            SessionState.SetInt(Key + "Root", root.SessionId());
            SessionState.SetInt(Key + "Scene", root.scene.SessionId());
            // Register after SessionIds' own callback. First ask for the Transform as the domain unloads.
            AssemblyReloadEvents.beforeAssemblyReload += NumberLate;
            pending = true;
            EditorUtility.RequestScriptReload();
            yield return new WaitForDomainReload();
            CheckRecovered();

            pending = true;
            EditorUtility.RequestScriptReload();
            yield return new WaitForDomainReload();
            CheckRecovered();
        }

        [Test]
        public void UndoRedoAndSceneCloseDoNotRedirectANumber()
        {
            var go = Open();
            int number = go.SessionId();
            int sceneNumber = go.scene.SessionId();
            Undo.IncrementCurrentGroup();
            Undo.DestroyObjectImmediate(go);
            Undo.IncrementCurrentGroup();
            Assert.IsTrue(SessionIds.ToObject(number) == null);
            Undo.PerformUndo();
            var back = Fixture.GetRootGameObjects().Single();
            Assert.AreEqual(number, back.SessionId());
            Assert.AreSame(back, SessionIds.ToObject(number));
            Undo.PerformRedo();
            Assert.IsTrue(SessionIds.ToObject(number) == null);
            Assert.AreEqual(0, Fixture.rootCount);
            Undo.PerformUndo();
            Assert.AreEqual(sceneNumber, Fixture.SessionId());
            Assert.IsTrue(EditorSceneManager.CloseScene(Fixture, true));
            Assert.IsTrue(SessionIds.ToObject(number) == null);

            var reopened = EditorSceneManager.OpenScene(Folder + "/Ids.unity", OpenSceneMode.Additive);
            var restored = reopened.GetRootGameObjects().Single();
            Assert.AreSame(restored, SessionIds.ToObject(restored.SessionId()));
            Assert.AreEqual(reopened.SessionId(), restored.scene.SessionId());
            Assert.AreNotEqual(0, reopened.SessionId());
            var old = SessionIds.ToObject(number);
            Assert.IsTrue(old == null || old == restored);
        }

        [UnityTest]
        public IEnumerator PrefabUpdateNamesBothInstancesAndKeepsTheOverride()
        {
            var source = Open();
            source.AddComponent<BoxCollider>();
            string path = Folder + "/Box.prefab";
            var asset = PrefabUtility.SaveAsPrefabAsset(source, path);
            var a = (GameObject)PrefabUtility.InstantiatePrefab(asset, Fixture);
            var b = (GameObject)PrefabUtility.InstantiatePrefab(asset, Fixture);
            int first = a.SessionId(), second = b.SessionId();
            Assert.AreNotEqual(first, second);
            Assert.AreNotEqual(asset.SessionId(), first);
            var box = a.GetComponent<BoxCollider>();
            int component = box.SessionId();
            Undo.IncrementCurrentGroup();
            Undo.RecordObject(box, "Resize one box");
            box.size = Vector3.one * 2;
            PrefabUtility.RecordPrefabInstancePropertyModifications(box);
            Undo.FlushUndoRecordObjects();
            Undo.IncrementCurrentGroup();
            Undo.PerformUndo();
            Assert.AreEqual(Vector3.one, box.size);
            Undo.PerformRedo();
            Assert.AreEqual(Vector3.one * 2, box.size);
            Assert.AreSame(box, SessionIds.ToObject(component));

            bool sawA = false, sawB = false;
            void Read(ref ObjectChangeEventStream stream)
            {
                for (int i = 0; i < stream.length; i++)
                {
                    if (stream.GetEventType(i) != ObjectChangeKind.UpdatePrefabInstances) continue;
                    stream.GetUpdatePrefabInstancesEvent(i, out var change);
                    if (change.scene != Fixture) continue;
                    var updated = change.UpdatedIds();
                    for (int n = 0; n < updated.Length; n++)
                    {
                        sawA |= updated[n] == first;
                        sawB |= updated[n] == second;
                    }
                }
            }
            yield return null;
            ObjectChangeEvents.changesPublished += Read;
            try
            {
                using (var edit = new PrefabUtility.EditPrefabContentsScope(path))
                {
                    Assert.IsTrue(EditorSceneManager.IsPreviewScene(edit.prefabContentsRoot.scene));
                    Assert.AreNotEqual(Fixture.SessionId(), edit.prefabContentsRoot.scene.SessionId());
                    edit.prefabContentsRoot.GetComponent<BoxCollider>().center = Vector3.right;
                }
                double end = EditorApplication.timeSinceStartup + 15;
                while (!(sawA && sawB) && EditorApplication.timeSinceStartup < end) yield return null;
                Assert.IsTrue(sawA && sawB, $"Prefab events for both roots: {sawA}, {sawB}");
                Assert.AreSame(a, SessionIds.ToObject(first));
                Assert.AreSame(b, SessionIds.ToObject(second));
                Assert.AreEqual(Vector3.right, a.GetComponent<BoxCollider>().center);
                Assert.AreEqual(Vector3.right, b.GetComponent<BoxCollider>().center);
                Assert.AreEqual(Vector3.one * 2, a.GetComponent<BoxCollider>().size);
                Assert.AreEqual(Vector3.one, b.GetComponent<BoxCollider>().size);
                Assert.AreEqual(Vector3.one, AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<BoxCollider>().size);
            }
            finally { ObjectChangeEvents.changesPublished -= Read; }
        }
    }
}
#endif
