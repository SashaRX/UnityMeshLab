using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Unity.Collections;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab.Tests
{
    public class SessionIdsTests
    {
        readonly List<Object> made = new List<Object>();

        GameObject Make(string name)
        {
            var go = new GameObject(name);
            made.Add(go);
            return go;
        }

        [TearDown]
        public void DestroyMade()
        {
            foreach (var one in made) if (one != null) Object.DestroyImmediate(one);
            made.Clear();
        }

        [Test]
        public void ANumberIsOneObjects()
        {
            GameObject a = Make("a"), b = Make("b");
            Assert.AreNotEqual(0, a.SessionId());
            Assert.AreEqual(a.SessionId(), a.SessionId());
            Assert.AreNotEqual(a.SessionId(), b.SessionId());
            Assert.AreNotEqual(a.SessionId(), a.transform.SessionId(), "a component is an object of its own");
            Assert.AreSame(a, SessionIds.ToObject(a.SessionId()));
            Assert.AreSame(b.transform, SessionIds.ToObject(b.transform.SessionId()));
        }

        // Work that ran on knows an object by its number after the object was deleted, and finds nothing under it.
        [Test]
        public void ADestroyedObjectKeepsItsNumber()
        {
            var gone = Make("gone");
            int number = gone.SessionId();
            Object.DestroyImmediate(gone);
            Assert.AreEqual(number, gone.SessionId());
            Assert.IsTrue(SessionIds.ToObject(number) == null);
            Assert.AreNotEqual(number, Make("after it").SessionId());
        }

        [Test]
        public void ZeroIsNoObject()
        {
            Assert.IsTrue(SessionIds.ToObject(0) == null);
            var collider = Make("no mesh").AddComponent<MeshCollider>();
            using (var of = new SerializedObject(collider)) Assert.AreEqual(0, of.FindProperty("m_Mesh").ReferenceId());
        }

        [Test]
        public void AReferenceHasTheNumberOfItsObject()
        {
            var mesh = new Mesh();
            made.Add(mesh);
            var collider = Make("mesh").AddComponent<MeshCollider>();
            collider.sharedMesh = mesh;
            using (var of = new SerializedObject(collider)) Assert.AreEqual(mesh.SessionId(), of.FindProperty("m_Mesh").ReferenceId());
        }

        [Test]
        public void EachSceneHasItsNumber()
        {
            Scene one = EditorSceneManager.NewPreviewScene(), two = EditorSceneManager.NewPreviewScene();
            try
            {
                Assert.AreNotEqual(0, one.SessionId());
                Assert.AreEqual(one.SessionId(), one.SessionId());
                Assert.AreNotEqual(one.SessionId(), two.SessionId());
                Assert.AreEqual(0, default(Scene).SessionId());
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(one);
                EditorSceneManager.ClosePreviewScene(two);
            }
        }

        [Test]
        public void AChangeNamesObjectsByTheSameNumbers()
        {
            GameObject moved = Make("moved"), before = Make("before"), after = Make("after");
            int Id(Object of) => of.SessionId();
            var builder = new ObjectChangeEventStream.Builder(Allocator.Temp);
            try
            {
                var parent = new ChangeGameObjectParentEventArgs(SessionIds.UnityId(Id(moved)), moved.scene, SessionIds.UnityId(Id(before)), moved.scene, SessionIds.UnityId(Id(after)));
                builder.PushChangeGameObjectParentEvent(ref parent);
                var stream = builder.ToStream(Allocator.Temp);
                try
                {
                    stream.GetChangeGameObjectParentEvent(0, out var read);
                    Assert.AreEqual(Id(moved), read.SessionId());
                    Assert.AreEqual(Id(before), read.PreviousParentId());
                }
                finally { stream.Dispose(); }
            }
            finally { builder.Dispose(); }
        }

        // CI's Unity takes these calls, a newer one refuses them with an error and the package does not compile there.
        [Test]
        public void OnlySessionIdsAsksUnityForANumber()
        {
            string root = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(UvToolHub).Assembly).resolvedPath;
            // A handle is a scene's, whatever the variable is called, but for the two of our own.
            var unitysNumber = new Regex(@"[iI]nstanceID|\.\s*\w*[iI]nstanceIds?\b|(?<!\b(this|region)\s*)\.\s*handle\b");
            var found = new[] { "Editor", "Tests" }
                .SelectMany(folder => Directory.GetFiles(Path.Combine(root, folder), "*.cs", SearchOption.AllDirectories))
                .Where(file => Path.GetFileName(file) != "SessionIds.cs" && Path.GetFileName(file) != "SessionIdsTests.cs")
                .SelectMany(file => File.ReadLines(file).Where(line => unitysNumber.IsMatch(line)).Select(line => Path.GetFileName(file) + ": " + line.Trim()));
            CollectionAssert.IsEmpty(found, "Unity 6.4 and newer have no such number: use SessionIds");
        }

#if UNITY_6000_4_OR_NEWER
        const string Key = "SashaRX.UnityMeshLab.SessionIdsTests";

        // A pivot draft and the group of a probe draft are found again by number after the scripts reload.
        [Test]
        public void NumbersOutliveAReload()
        {
            try
            {
                var table = new SessionIds.Table(Key);
                ulong[] ids = { ulong.MaxValue, 1, 0x1_0000_0001 };
                int first = table.Number(ids[0]);
                Assert.Greater(first, 0);
                for (int i = 0; i < ids.Length; i++) Assert.AreEqual(first + i, table.Number(ids[i]));
                table.Keep();

                var reloaded = new SessionIds.Table(Key);
                for (int i = ids.Length - 1; i >= 0; i--)
                {
                    Assert.AreEqual(ids[i], reloaded.Id(first + i));
                    Assert.AreEqual(first + i, reloaded.Number(ids[i]));
                }
                Assert.AreEqual(first + 3, reloaded.Number(2), "a new object gets a number nobody has");
                Assert.AreEqual(0, reloaded.Number(0));
                foreach (int nobodys in new[] { 0, -1, first - 1, first + 4, int.MinValue, int.MaxValue }) Assert.AreEqual(0ul, reloaded.Id(nobodys));
            }
            finally { Forget(); }
        }

        // A tab lets go of its meshes and a window writes its draft after the tables were kept.
        [Test]
        public void ANumberGivenAfterTheTableWasKeptOutlivesTheReloadToo()
        {
            try
            {
                var table = new SessionIds.Table(Key);
                int first = table.Number(5);
                table.Keep();
                Assert.AreEqual(first + 1, table.Number(ulong.MaxValue));
                Assert.AreEqual(first + 2, table.Number(7));

                var reloaded = new SessionIds.Table(Key);
                Assert.AreEqual(first, reloaded.Number(5));
                Assert.AreEqual(ulong.MaxValue, reloaded.Id(first + 1));
                Assert.AreEqual(first + 2, reloaded.Number(7));
                Assert.AreEqual(first + 3, reloaded.Number(8));

                reloaded.Keep();
                Assert.AreEqual(first + 4, reloaded.Number(9));
                var again = new SessionIds.Table(Key);
                ulong[] ids = { 5, ulong.MaxValue, 7, 8, 9 };
                for (int i = 0; i < ids.Length; i++) Assert.AreEqual(ids[i], again.Id(first + i));
                Assert.AreEqual(first + ids.Length, again.Number(10));
            }
            finally { Forget(); }
        }

        // An empty new table cannot resolve numbers from a previous table.
        [Test]
        public void ANumberOfAnEarlierSessionIsNobodys()
        {
            Forget();
            int earlier = new SessionIds.Table(Key).Number(1);
            Assert.AreEqual(0ul, new SessionIds.Table(Key).Id(earlier));
        }

        // Force the overlap instead of relying on two random starts being different.
        [Test]
        public void TheSameNumberCanNameAnotherObjectInAnotherSession()
        {
            Forget();
            try
            {
                int earlier = new SessionIds.Table(Key).Number(1);
                SessionState.SetInt(Key + ".First", earlier);
                var now = new SessionIds.Table(Key);
                Assert.AreEqual(0ul, now.Id(earlier));
                Assert.AreEqual(earlier, now.Number(2));
                Assert.AreEqual(2ul, now.Id(earlier));
            }
            finally { Forget(); }
        }

        static void Forget()
        {
            // Also erases what is stored by itself.
            new SessionIds.Table(Key).Keep();
            SessionState.EraseString(Key);
            SessionState.EraseInt(Key + ".First");
            SessionState.EraseInt(Key + ".Late");
        }
#endif
    }
}
