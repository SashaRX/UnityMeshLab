using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    public class PreviewEncodingBudgetTests
    {
        static readonly FieldInfo Drawing = typeof(MeshViewport3D).GetField("drawing", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly FieldInfo CacheField = typeof(MeshViewport3D).GetField("encodedCache", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly MethodInfo EncodeMethod = typeof(MeshViewport3D).GetMethod("Encoded", BindingFlags.Instance | BindingFlags.NonPublic);

        static Dictionary<long, Mesh> Cache(MeshViewport3D view) => (Dictionary<long, Mesh>)CacheField.GetValue(view);

        static Mesh Encode(MeshViewport3D view, Mesh mesh, bool drawing, MeshViewport3D.Shading mode = MeshViewport3D.Shading.Normals)
        {
            Drawing.SetValue(view, drawing);
            try { return (Mesh)EncodeMethod.Invoke(view, new object[] { mesh, mode }); }
            finally { Drawing.SetValue(view, false); }
        }

        static IEnumerator WaitForEncodings(MeshViewport3D view)
        {
            double deadline = EditorApplication.timeSinceStartup + 10;
            while (view.PendingEncodings > 0 && EditorApplication.timeSinceStartup < deadline) yield return null;
            Assert.AreEqual(0, view.PendingEncodings, "Queued encodings must progress without another GUI draw.");
        }

        static Mesh Triangle() => new Mesh
        {
            name = "Encoding fixture " + Guid.NewGuid().ToString("N"), hideFlags = HideFlags.HideAndDontSave,
            vertices = new[] { Vector3.zero, Vector3.right, Vector3.up },
            normals = new[] { Vector3.forward, Vector3.forward, Vector3.forward },
            triangles = new[] { 0, 1, 2 }
        };

        static int NativeEncodings(Mesh source) => Resources.FindObjectsOfTypeAll<Mesh>().Count(mesh => mesh.name == source.name + "_Normals");

        static void Cleanup(MeshViewport3D view, params Mesh[] meshes)
        {
            view.Dispose();
            UiDestroyLater.DestroyAll();
            foreach (var mesh in meshes) if (mesh) Object.DestroyImmediate(mesh);
        }

        [UnityTest]
        public IEnumerator DrawingDefersColdEncodingsAndReusesOneCompletedCopy()
        {
            var warm = Triangle(); var cold = Triangle();
            var view = new MeshViewport3D(); int repaints = 0;
            view.RequestRepaint = () => ++repaints;
            try
            {
                var ready = Encode(view, warm, false);
                for (int i = 0; i < 1000; i++) Assert.AreSame(ready, Encode(view, warm, true));
                Assert.IsNull(Encode(view, cold, true), "A GUI request cannot allocate its own preview clone.");
                Assert.IsNull(Encode(view, cold, true));
                Assert.AreEqual(1, view.PendingEncodings, "Repeated draws coalesce by source and mode.");
                Assert.AreEqual(0, NativeEncodings(cold));
                Assert.AreEqual(0, repaints);
                yield return WaitForEncodings(view);
                var encoded = Encode(view, cold, true);
                Assert.IsTrue(encoded);
                Assert.AreSame(encoded, Encode(view, cold, true));
                Assert.AreEqual(1, NativeEncodings(cold));
                CollectionAssert.AreEqual(cold.vertices, encoded.vertices);
                CollectionAssert.AreEqual(MeshViewport3D.EncodeColors(cold, MeshViewport3D.Shading.Normals), encoded.colors32);
                Assert.IsEmpty(cold.colors32, "The preview must not write colors into the source mesh.");
                Assert.Greater(repaints, 0);
            }
            finally { Cleanup(view, warm, cold); }
        }

        [UnityTest]
        public IEnumerator InvalidatingThenRequeueingTheSameKeyCannotPublishTheOldRequest()
        {
            var mesh = Triangle(); var view = new MeshViewport3D();
            try
            {
                Assert.IsNull(Encode(view, mesh, true));
                view.InvalidateMesh(mesh);
                Assert.AreEqual(0, view.PendingEncodings);
                mesh.normals = new[] { Vector3.right, Vector3.right, Vector3.right };
                Assert.IsNull(Encode(view, mesh, true));
                yield return WaitForEncodings(view);
                var encoded = Encode(view, mesh, true);
                Assert.IsTrue(encoded);
                Assert.AreEqual(1, Cache(view).Count);
                Assert.AreEqual(1, NativeEncodings(mesh), "A cancelled queue entry cannot create a second copy for the replacement request.");
                CollectionAssert.AreEqual(MeshViewport3D.EncodeColors(mesh, MeshViewport3D.Shading.Normals), encoded.colors32);
            }
            finally { Cleanup(view, mesh); }
        }

        [UnityTest]
        public IEnumerator ManyInvalidatedSourcesLeaveOnlyTheKeptEncodingPending()
        {
            var gone = new List<Mesh>();
            for (int i = 0; i <= VertexChannels.FewMeshes; i++) gone.Add(Triangle());
            var kept = Triangle(); var view = new MeshViewport3D();
            try
            {
                foreach (var mesh in gone) Assert.IsNull(Encode(view, mesh, true));
                Assert.IsNull(Encode(view, kept, true));
                VertexChannels.RaiseChanged(gone);
                Assert.AreEqual(1, view.PendingEncodings);
                yield return WaitForEncodings(view);
                Assert.IsTrue(Encode(view, kept, true));
                Assert.AreEqual(1, Cache(view).Count);
                foreach (var mesh in gone) Assert.AreEqual(0, NativeEncodings(mesh));
            }
            finally { Cleanup(view, gone.Append(kept).ToArray()); }
        }

        [UnityTest]
        public IEnumerator ClosingTheViewportDropsPendingEncodingsWithoutAllocatingOrRepainting()
        {
            var mesh = Triangle(); var view = new MeshViewport3D(); int repaints = 0;
            view.RequestRepaint = () => ++repaints;
            try
            {
                Assert.IsNull(Encode(view, mesh, true));
                view.Dispose();
                Assert.AreEqual(0, view.PendingEncodings);
                for (int frame = 0; frame < 3; frame++) yield return null;
                Assert.AreEqual(0, NativeEncodings(mesh));
                Assert.IsEmpty(Cache(view));
                Assert.AreEqual(0, repaints);
            }
            finally { Cleanup(view, mesh); }
        }

        [UnityTest]
        public IEnumerator RepaintCanInvalidateAndScheduleAReplacementWithoutLosingIt()
        {
            var first = Triangle(); var replacement = Triangle(); var view = new MeshViewport3D();
            bool replaced = false;
            view.RequestRepaint = () =>
            {
                if (replaced) return;
                replaced = true;
                view.InvalidateCaches();
                Assert.IsNull(Encode(view, replacement, true));
            };
            try
            {
                Assert.IsNull(Encode(view, first, true));
                yield return WaitForEncodings(view);
                Assert.IsTrue(replaced);
                Assert.IsTrue(Encode(view, replacement, true));
                Assert.AreEqual(1, Cache(view).Count);
                UiDestroyLater.DestroyAll();
                Assert.AreEqual(0, NativeEncodings(first));
                Assert.AreEqual(1, NativeEncodings(replacement));
            }
            finally { Cleanup(view, first, replacement); }
        }

        [Test]
        public void DirectEncodingStaysImmediateAndExistingVertexColorsNeedNoCopy()
        {
            var mesh = Triangle(); var view = new MeshViewport3D();
            try
            {
                Assert.IsNull(Encode(view, mesh, true));
                var direct = Encode(view, mesh, false);
                Assert.IsTrue(direct);
                Assert.AreEqual(0, view.PendingEncodings, "A direct request supersedes its queued equivalent.");
                Assert.AreSame(direct, Encode(view, mesh, true));
                mesh.colors32 = new[] { new Color32(10, 20, 30, 255), new Color32(40, 50, 60, 255), new Color32(70, 80, 90, 255) };
                Assert.AreSame(mesh, Encode(view, mesh, true, MeshViewport3D.Shading.VertexColors));
                Assert.AreEqual(0, view.PendingEncodings);
            }
            finally { Cleanup(view, mesh); }
        }
    }
}
