using System;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using D = SashaRX.UnityMeshLab.StructureProxyOpenSheetGeometryDiagnostic;
namespace SashaRX.UnityMeshLab.Tests
{
    // These exercise actual Unity Mesh/EditorWindow ownership and require a real Editor.
    // The standalone managed harness explicitly does not execute them.
    public class StructureProxyPreviewEditorTests
    {
        static Mesh Tent()
        {
            var mesh = new Mesh { name = "Preview lifetime fixture" };
            mesh.vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1,1,0), Vector3.up, new Vector3(.5f,.5f,.125f) };
            mesh.triangles = new[] { 0,1,4,1,2,4,2,3,4,3,0,4 }; mesh.RecalculateBounds(); return mesh;
        }
        static object Get(object obj, string field) => obj.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(obj);
        static void Set(object obj, string field, object value) => obj.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(obj, value);
        static void Call(object obj, string method, params object[] args) => obj.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(obj, args);
        static bool Busy(object window) => (bool)window.GetType().GetProperty("Busy", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
        static void Complete(object window)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (Busy(window) && DateTime.UtcNow < deadline) { Thread.Sleep(5); Call(window,"OnInspectorUpdate"); }
            Assert.That(Busy(window), Is.False, "Diagnostic did not finish within the test timeout.");
        }
        static void Capture(StructureProxyPreviewWindow window, UnityEngine.Object source)
        {
            window.geometryOnlyEnabled = true; Set(window,"source",source); Call(window,"BeginCapture"); Complete(window);
            Assert.That(Get(window,"catalog"), Is.Not.Null, Get(window,"status") as string);
            Call(window,"SelectDomain",0); window.declaredSingleSheet = true;
            Set(window,"allowedDistance",.25f); Set(window,"targetTriangles",2);
        }
        [Test, Category("RequiresUnityEditor")]
        public void WindowStartsDisabledAndDoesNotModifyOrDestroySharedSource()
        {
            var original = Tent(); var go = new GameObject("Protected source fixture");
            var filter = go.AddComponent<MeshFilter>(); filter.sharedMesh = original;
            var window = ScriptableObject.CreateInstance<StructureProxyPreviewWindow>();
            try {
                Assert.That(window.geometryOnlyEnabled, Is.False); Assert.That(window.declaredSingleSheet, Is.False);
                int dirty = EditorUtility.GetDirtyCount(original); bool sceneDirty = go.scene.isDirty;
                var vertices = original.vertices; var indices = original.triangles;
                Capture(window, filter); Call(window,"BeginGeneration"); Complete(window);
                Assert.That(((D.Result)Get(window,"result")).HasGeometry, Is.True, Get(window,"status") as string);
                var owned = (StructureProxyPreviewMeshes)Get(window,"meshes");
                Assert.That(owned.Source, Is.Not.SameAs(original)); Assert.That(owned.Generated, Is.Not.SameAs(original));
                Assert.That(owned.Source.hideFlags, Is.EqualTo(HideFlags.HideAndDontSave));
                Assert.That(filter.sharedMesh, Is.SameAs(original)); Assert.That(original.vertices, Is.EqualTo(vertices));
                Assert.That(original.triangles, Is.EqualTo(indices)); Assert.That(EditorUtility.GetDirtyCount(original), Is.EqualTo(dirty));
                Assert.That(go.scene.isDirty, Is.EqualTo(sceneDirty));
                Call(window,"OnDisable"); Assert.That(original, Is.Not.Null); Assert.That(filter.sharedMesh, Is.SameAs(original));
                Assert.That(owned.Source == null && owned.Generated == null, Is.True);
            }
            finally { UnityEngine.Object.DestroyImmediate(window); UnityEngine.Object.DestroyImmediate(go); UnityEngine.Object.DestroyImmediate(original); }
        }
        [Test, Category("RequiresUnityEditor")]
        public void RepeatedGenerationReleasesOldMeshesAndKeepsComparisonMatrixIdentical()
        {
            var original = Tent(); var window = ScriptableObject.CreateInstance<StructureProxyPreviewWindow>();
            try {
                Capture(window, original); Call(window,"BeginGeneration"); Complete(window);
                var owned = (StructureProxyPreviewMeshes)Get(window,"meshes"); var old = owned.Generated;
                var source = owned.Source; Call(window,"BeginGeneration"); Complete(window);
                Assert.That(old == null, Is.True); Assert.That(owned.Source, Is.SameAs(source)); Assert.That(owned.Generated, Is.Not.Null);
                var a = owned.Items(StructureProxyPreviewView.Source, true, false); var b = owned.Items(StructureProxyPreviewView.Generated, true, true);
                Assert.That(a[0].matrix, Is.EqualTo(b[0].matrix)); Assert.That(a[0].matrix, Is.EqualTo(Matrix4x4.identity));
                Assert.That(a[0].mesh, Is.SameAs(source)); Assert.That(b[0].mesh, Is.SameAs(owned.Generated));
                Assert.That(b[0].WireOnly, Is.True); Assert.That(a[0].WireOnly, Is.False);
                Assert.That(owned.Items(StructureProxyPreviewView.Generated, false, false), Is.Empty);
            }
            finally { UnityEngine.Object.DestroyImmediate(window); UnityEngine.Object.DestroyImmediate(original); }
        }
        [Test, Category("RequiresUnityEditor")]
        public void ChangedSourceGeometryCannotPublishStaleGeneratedMesh()
        {
            var original = Tent(); var window = ScriptableObject.CreateInstance<StructureProxyPreviewWindow>();
            try {
                Capture(window, original); Call(window,"BeginGeneration");
                var vertices = original.vertices; vertices[0] = new Vector3(7,8,9); original.vertices = vertices;
                Complete(window);
                Assert.That(Get(window,"result"), Is.Null); Assert.That(((StructureProxyPreviewMeshes)Get(window,"meshes")).Generated == null, Is.True);
                Assert.That(original.vertices[0], Is.EqualTo(new Vector3(7,8,9)));
            }
            finally { UnityEngine.Object.DestroyImmediate(window); UnityEngine.Object.DestroyImmediate(original); }
        }
        [Test, Category("RequiresUnityEditor")]
        public void SelectionChangeCancelsAndClearsExistingPreview()
        {
            var original = Tent(); var window = ScriptableObject.CreateInstance<StructureProxyPreviewWindow>();
            try {
                Capture(window, original); Call(window,"BeginGeneration"); Call(window,"OnSelectionChange"); Complete(window);
                Assert.That(Get(window,"result"), Is.Null); Assert.That(Get(window,"catalog"), Is.Null);
                Assert.That(window.declaredSingleSheet, Is.False); Assert.That(original.vertexCount, Is.EqualTo(5));
            }
            finally { UnityEngine.Object.DestroyImmediate(window); UnityEngine.Object.DestroyImmediate(original); }
        }
        [Test, Category("RequiresUnityEditor")]
        public void SameCountsAndDirtyMarkerCannotBypassSourceHashBeforeAnotherRun()
        {
            var original = Tent(); var window = ScriptableObject.CreateInstance<StructureProxyPreviewWindow>();
            try {
                Capture(window, original); Call(window,"BeginGeneration"); Complete(window);
                var owned = (StructureProxyPreviewMeshes)Get(window,"meshes"); var frozen = owned.Source.vertices;
                var vertices = original.vertices; vertices[4].x = .4f; original.vertices = vertices;
                // Deliberately make the cheap dirty marker indistinguishable from the captured one.
                Set(window,"capturedDirtyCount",EditorUtility.GetDirtyCount(original));
                Assert.That(owned.Source.vertices, Is.EqualTo(frozen));
                Call(window,"BeginGeneration");
                Assert.That(Get(window,"catalog"), Is.Null); Assert.That(Get(window,"result"), Is.Null);
                Assert.That(owned.Source == null && owned.Generated == null, Is.True);
                Assert.That(original.vertices[4].x, Is.EqualTo(.4f));
            }
            finally { UnityEngine.Object.DestroyImmediate(window); UnityEngine.Object.DestroyImmediate(original); }
        }
        [Test, Category("RequiresUnityEditor")]
        public void DeletedSelectedOwnerInvalidatesWithoutTouchingItsSurvivingMesh()
        {
            var original = Tent(); var go = new GameObject("Deleted preview owner");
            var filter = go.AddComponent<MeshFilter>(); filter.sharedMesh = original;
            var window = ScriptableObject.CreateInstance<StructureProxyPreviewWindow>();
            try {
                Capture(window, filter); UnityEngine.Object.DestroyImmediate(go); go = null;
                Assert.DoesNotThrow(() => Call(window,"OnInspectorUpdate"));
                Assert.That(Get(window,"catalog"), Is.Null); Assert.That(Get(window,"result"), Is.Null);
                Assert.That(original.vertexCount, Is.EqualTo(5));
            }
            finally { UnityEngine.Object.DestroyImmediate(window); if (go) UnityEngine.Object.DestroyImmediate(go); UnityEngine.Object.DestroyImmediate(original); }
        }
        [Test, Category("RequiresUnityEditor")]
        public void ClosingDuringGenerationCancelsWithoutDestroyingOriginal()
        {
            var original = Tent(); var window = ScriptableObject.CreateInstance<StructureProxyPreviewWindow>();
            try {
                Capture(window, original); Call(window,"BeginGeneration");
                var work = (StructureProxyPreviewWork<D.Result>)Get(window,"generationWork");
                UnityEngine.Object.DestroyImmediate(window); window = null;
                Assert.That(work.IsRunning, Is.False); Assert.That(work.TryTake(out _, out _), Is.False);
                Assert.That(original.vertexCount, Is.EqualTo(5));
            }
            finally { if (window) UnityEngine.Object.DestroyImmediate(window); UnityEngine.Object.DestroyImmediate(original); }
        }
    }
}
