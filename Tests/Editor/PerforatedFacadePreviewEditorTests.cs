using System;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using D = SashaRX.UnityMeshLab.PerforatedFacadeProxyDiagnostic;
using W = SashaRX.UnityMeshLab.PerforatedFacadePreviewWindow;
namespace SashaRX.UnityMeshLab.Tests
{
    // Only run in an isolated real Unity Editor. No existing scene/project is opened.
    [Category("RequiresUnityEditor")]
    public class PerforatedFacadePreviewEditorTests
    {
        static object Get(object o, string n) => o.GetType().GetField(n, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(o);
        static void Set(object o, string n, object v) => o.GetType().GetField(n, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(o, v);
        static void Call(object o, string n, params object[] a) => o.GetType().GetMethod(n, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(o, a);
        static bool Busy(W w) => (bool)typeof(W).GetProperty("Busy", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(w);
        static void Complete(W w) { var end = DateTime.UtcNow.AddSeconds(15); while (Busy(w) && DateTime.UtcNow < end) { Thread.Sleep(5); Call(w, "OnInspectorUpdate"); } Assert.That(Busy(w), Is.False); }
        GameObject root; Mesh source; W window;
        [SetUp] public void SetUp()
        {
            source = new Mesh { name = "Facade preview donor fixture" };
            source.vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1,1,0), Vector3.up };
            source.triangles = new[] { 0,1,2,0,2,3 }; source.RecalculateBounds();
            root = new GameObject("Facade preview fixture"); root.AddComponent<MeshFilter>().sharedMesh = source; root.AddComponent<MeshRenderer>();
            window = ScriptableObject.CreateInstance<W>(); Set(window,"source",root);
        }
        [TearDown] public void TearDown() { if (window) UnityEngine.Object.DestroyImmediate(window); if (root) UnityEngine.Object.DestroyImmediate(root); if (source) UnityEngine.Object.DestroyImmediate(source); }
        void Capture() { window.geometryOnlyEnabled = true; Call(window,"BeginCapture"); Assert.That(Get(window,"request"),Is.Not.Null,Get(window,"status") as string); }
        void Generate() { Call(window,"BeginGeneration"); Complete(window); Assert.That(Get(window,"result"),Is.Not.Null,Get(window,"status") as string); }
        [Test] public void DefaultsRequireExplicitGeometryHierarchyAndReceiverOptIns()
        {
            Assert.That(window.geometryOnlyEnabled,Is.False); Assert.That(window.includeHierarchy,Is.False); Assert.That(window.enableWindowReceivers,Is.False);
            Call(window,"BeginCapture"); Assert.That(Get(window,"request"),Is.Null);
            foreach (string field in new[]{"geometryOnlyEnabled","includeHierarchy","enableWindowReceivers"})
                Assert.That(typeof(W).GetField(field,BindingFlags.Instance|BindingFlags.NonPublic).GetCustomAttribute<NonSerializedAttribute>(),Is.Not.Null);
        }
        [Test] public void CaptureGenerateCloseNeverMutatesAuthoredSourceOrScene()
        {
            var points=source.vertices; var indices=source.triangles; int dirty=EditorUtility.GetDirtyCount(source); bool sceneDirty=root.scene.isDirty;
            root.transform.SetPositionAndRotation(new Vector3(7,8,9), Quaternion.Euler(10,20,30)); root.transform.localScale=new Vector3(-1,1,1);
            var transform=root.transform.localToWorldMatrix; Capture(); Generate();
            var result=(D.Result)Get(window,"result"); Assert.That(result.MayPublish,Is.False); Assert.That(result.BakeAvailable,Is.False);
            Assert.That(source.vertices,Is.EqualTo(points)); Assert.That(source.triangles,Is.EqualTo(indices)); Assert.That(EditorUtility.GetDirtyCount(source),Is.EqualTo(dirty));
            Assert.That(root.GetComponent<MeshFilter>().sharedMesh,Is.SameAs(source)); Assert.That(root.transform.localToWorldMatrix,Is.EqualTo(transform)); Assert.That(root.scene.isDirty,Is.EqualTo(sceneDirty));
            var owned=(Mesh)Get(window,"sourceMesh"); var b=(Mesh)Get(window,"baseMesh"); var g=(Mesh)Get(window,"generatedMesh");
            Assert.That(owned,Is.Not.SameAs(source)); Assert.That(owned.hideFlags,Is.EqualTo(HideFlags.HideAndDontSave));
            UnityEngine.Object.DestroyImmediate(window); window=null;
            Assert.That(owned==null && b==null && g==null,Is.True); Assert.That(source,Is.Not.Null);
        }
        [Test] public void SourceBaseAndReceiverShareFrozenCoordinatesAndIdentityTransform()
        {
            Capture(); Generate(); var result=(D.Result)Get(window,"result");
            var a=(Mesh)Get(window,"sourceMesh"); var b=(Mesh)Get(window,"baseMesh"); var g=(Mesh)Get(window,"generatedMesh");
            Assert.That(a.vertices,Is.EqualTo(b.vertices)); Assert.That(b.vertices,Is.EqualTo(g.vertices));
            Assert.That(a.triangles,Is.EqualTo(result.CopySourceIndices())); Assert.That(b.triangles,Is.EqualTo(result.CopyBaseIndices())); Assert.That(g.triangles,Is.EqualTo(result.CopyGeneratedIndices()));
            foreach(string f in new[]{"sourceItems","baseItems","generatedItems"}) Assert.That(((MeshViewport3D.Item[])Get(window,f))[0].matrix,Is.EqualTo(Matrix4x4.identity));
        }
        [Test] public void RepeatedGenerationDestroysOldGeneratedResourcesButKeepsSourceAndCamera()
        {
            Capture(); Generate(); var a=Get(window,"sourceMesh"); var b=(Mesh)Get(window,"baseMesh"); var g=(Mesh)Get(window,"generatedMesh"); var viewport=Get(window,"viewport");
            Generate(); Assert.That(b==null && g==null,Is.True); Assert.That(Get(window,"sourceMesh"),Is.SameAs(a)); Assert.That(Get(window,"viewport"),Is.SameAs(viewport));
        }
        [Test] public void HierarchyCaptureRequiresOptInAndRetainsAllStaticDonors()
        {
            var child=new GameObject("Child donor"); child.transform.SetParent(root.transform,false); child.AddComponent<MeshFilter>().sharedMesh=source; child.AddComponent<MeshRenderer>().enabled=false; child.SetActive(false);
            Capture(); Assert.That(((D.Request)Get(window,"request")).SourceTriangles,Is.EqualTo(2));
            window.includeHierarchy=true; Call(window,"SettingsChanged"); Capture(); Assert.That(((D.Request)Get(window,"request")).SourceTriangles,Is.EqualTo(4));
        }
        [Test] public void SkinnedInputIsRejectedWithoutPoseMutation()
        {
            root.AddComponent<SkinnedMeshRenderer>().sharedMesh=source; window.includeHierarchy=true;
            window.geometryOnlyEnabled=true; Call(window,"BeginCapture"); Assert.That(Get(window,"request"),Is.Null); Assert.That((string)Get(window,"status"),Does.Contain("Skinned"));
        }
        [Test] public void NonTriangleInputIsRejectedRatherThanSilentlyOmitted()
        {
            source.SetIndices(new[]{0,1},MeshTopology.Lines,0); window.geometryOnlyEnabled=true; Call(window,"BeginCapture"); Assert.That(Get(window,"request"),Is.Null); Assert.That((string)Get(window,"status"),Does.Contain("triangle"));
        }
        [Test] public void SourceEditDiscardsFrozenResultWhileLeavingEditedSourceUntouched()
        {
            Capture(); Generate(); var p=source.vertices; p[0]=Vector3.one*9; source.vertices=p; Call(window,"OnInspectorUpdate");
            Assert.That(Get(window,"request"),Is.Null); Assert.That(Get(window,"result"),Is.Null); Assert.That((Mesh)Get(window,"sourceMesh")==null,Is.True); Assert.That(source.vertices[0],Is.EqualTo(Vector3.one*9));
        }
        [Test] public void ChangedTransformInvalidatesWithoutResettingTransform()
        {
            Capture(); Generate(); root.transform.position=Vector3.one*5; Call(window,"OnInspectorUpdate"); Assert.That(Get(window,"result"),Is.Null); Assert.That(root.transform.position,Is.EqualTo(Vector3.one*5));
        }
        [Test] public void SettingsSelectionAndCancelDiscardOutput()
        {
            Capture(); Generate(); Call(window,"SettingsChanged"); Assert.That(Get(window,"request"),Is.Null);
            Capture(); Generate(); Call(window,"OnSelectionChange"); Assert.That(Get(window,"result"),Is.Null);
            Capture(); Call(window,"BeginGeneration"); Call(window,"CancelPreview"); Complete(window); Assert.That(Get(window,"result"),Is.Null); Assert.That(Get(window,"request"),Is.Null);
        }
        [Test] public void DestroyedOwnerCannotLeaveAStalePreview()
        {
            Capture(); Generate(); UnityEngine.Object.DestroyImmediate(root); root=null; Call(window,"OnInspectorUpdate"); Assert.That(Get(window,"result"),Is.Null); Assert.That(source,Is.Not.Null);
        }
        [Test] public void CloseDuringGenerationReleasesWorkAndReopenRequiresFreshOptIn()
        {
            Capture(); Call(window,"BeginGeneration"); var work=(StructureProxyPreviewWork<D.Result>)Get(window,"generationWork"); UnityEngine.Object.DestroyImmediate(window);
            Assert.That(work.IsRunning,Is.False); Assert.That(work.TryTake(out _,out _),Is.False);
            window=ScriptableObject.CreateInstance<W>(); Assert.That(window.geometryOnlyEnabled,Is.False); Assert.That(Get(window,"request"),Is.Null);
        }
        [Test] public void IndependentGeometryFingerprintRejectsChangesEvenWhenDirtyMarkerMatches()
        {
            Capture(); Generate(); var points=source.vertices; points[0]=new Vector3(.125f,0,0); source.vertices=points;
            var stamps=(Array)Get(window,"stamps"); foreach(var stamp in stamps) Set(stamp,"Dirty",EditorUtility.GetDirtyCount(source));
            Call(window,"BeginGeneration"); Assert.That(Get(window,"request"),Is.Null); Assert.That(Get(window,"result"),Is.Null); Assert.That(source.vertices[0],Is.EqualTo(points[0]));
        }
        [Test] public void SourceChangeDuringGenerationCannotPublish()
        {
            Capture(); Call(window,"BeginGeneration"); var points=source.vertices; points[1]=Vector3.one*4; source.vertices=points; Complete(window);
            Assert.That(Get(window,"request"),Is.Null); Assert.That(Get(window,"result"),Is.Null); Assert.That((Mesh)Get(window,"generatedMesh")==null,Is.True);
        }
        [Test] public void BeforeReloadCancelsWorkAndDisposesAllOwnedPreviewMeshes()
        {
            Capture(); Generate(); var owned=(Mesh)Get(window,"sourceMesh"); var b=(Mesh)Get(window,"baseMesh"); var g=(Mesh)Get(window,"generatedMesh");
            Call(window,"BeginGeneration"); var work=(StructureProxyPreviewWork<D.Result>)Get(window,"generationWork"); Call(window,"OnBeforeReload");
            Assert.That(work.IsRunning,Is.False); Assert.That(work.TryTake(out _,out _),Is.False); Assert.That(owned==null && b==null && g==null,Is.True); Assert.That(Get(window,"request"),Is.Null); Assert.That(source,Is.Not.Null);
        }
        [Test] public void ScaledRootIsRejectedBeforeReadbackWithoutChangingSource()
        {
            var points=source.vertices; var indices=source.triangles; int dirty=EditorUtility.GetDirtyCount(source);
            root.transform.localScale=new Vector3(-2,3,.5f); var matrix=root.transform.localToWorldMatrix;
            window.geometryOnlyEnabled=true; Call(window,"BeginCapture");
            Assert.That(Get(window,"request"),Is.Null); Assert.That((Mesh)Get(window,"sourceMesh")==null,Is.True); Assert.That((string)Get(window,"status"),Does.Contain("unit"));
            Assert.That(root.transform.localToWorldMatrix,Is.EqualTo(matrix)); Assert.That(source.vertices,Is.EqualTo(points)); Assert.That(source.triangles,Is.EqualTo(indices)); Assert.That(EditorUtility.GetDirtyCount(source),Is.EqualTo(dirty));
        }
        [Test] public void AncestorScaleAndRootRotationShearIsRejectedWithoutChangingHierarchy()
        {
            var parent=new GameObject("Metric guard parent");
            try {
                parent.transform.localScale=new Vector3(2,1,1); root.transform.SetParent(parent.transform,false); root.transform.localRotation=Quaternion.Euler(0,0,45);
                var matrix=root.transform.localToWorldMatrix; window.geometryOnlyEnabled=true; Call(window,"BeginCapture");
                Assert.That(Get(window,"request"),Is.Null); Assert.That((string)Get(window,"status"),Does.Contain("unit"));
                Assert.That(root.transform.parent,Is.SameAs(parent.transform)); Assert.That(root.transform.localToWorldMatrix,Is.EqualTo(matrix));
            }
            finally { root.transform.SetParent(null,false); UnityEngine.Object.DestroyImmediate(parent); }
        }
        [Test] public void RigidRootPreservesNonuniformChildScaleInFrozenCoordinates()
        {
            root.transform.SetPositionAndRotation(new Vector3(7,8,9),Quaternion.Euler(10,20,30)); root.transform.localScale=new Vector3(-1,1,1);
            var child=new GameObject("Scaled child donor"); child.transform.SetParent(root.transform,false); child.transform.localPosition=new Vector3(3,4,5);
            child.transform.localRotation=Quaternion.Euler(13,27,9); child.transform.localScale=new Vector3(-2,3,.5f);
            child.AddComponent<MeshFilter>().sharedMesh=source; child.AddComponent<MeshRenderer>(); var matrix=child.transform.localToWorldMatrix;
            window.includeHierarchy=true; Capture(); Generate();
            var frozen=((Mesh)Get(window,"sourceMesh")).vertices; var points=source.vertices;
            Assert.That(frozen.Length,Is.EqualTo(points.Length*2));
            for(int i=0;i<points.Length;++i) {
                var expected=child.transform.localPosition + child.transform.localRotation*Vector3.Scale(child.transform.localScale,points[i]);
                Assert.That(Vector3.Distance(frozen[points.Length+i],expected),Is.LessThan(0.00001f));
            }
            Assert.That(child.transform.localToWorldMatrix,Is.EqualTo(matrix)); Assert.That(child.GetComponent<MeshFilter>().sharedMesh,Is.SameAs(source));
        }
    }
}



