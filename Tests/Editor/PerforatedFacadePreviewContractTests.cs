using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using W = SashaRX.UnityMeshLab.PerforatedFacadePreviewWindow;
namespace SashaRX.UnityMeshLab.Tests
{
    public class PerforatedFacadePreviewContractTests
    {
        [Test] public void WindowHasExplicitDiagnosticMenu()
        {
            Assert.That(typeof(W).BaseType, Is.EqualTo(typeof(EditorWindow)));
            var menus=typeof(W).GetMethods(BindingFlags.Static|BindingFlags.NonPublic).SelectMany(m=>m.GetCustomAttributes<MenuItem>()).Select(a=>a.menuItem);
            Assert.That(menus, Does.Contain("Tools/Mesh Lab/Diagnostics/Perforated Facade Preview"));
        }
        [Test] public void OptInsCannotSurviveSerialization()
        {
            foreach(string field in new[]{"geometryOnlyEnabled","includeHierarchy","enableWindowReceivers"}) {
                var f=typeof(W).GetField(field,BindingFlags.Instance|BindingFlags.NonPublic);
                Assert.That(f.GetCustomAttribute<NonSerializedAttribute>(),Is.Not.Null);
                Assert.That(f.GetCustomAttributes().Any(a=>a.GetType().Name=="SerializeField"),Is.False);
            }
        }
        [Test] public void MainThreadCaptureIsBoundedBeforeManagedWork()
        {
            Assert.That(W.MaximumCaptureVertices,Is.InRange(1,1500000)); Assert.That(W.MaximumCaptureFaces,Is.InRange(1,500000));
            Assert.That(W.MaximumCaptureRenderers,Is.InRange(1,4096)); Assert.That(W.MaximumCaptureNodes,Is.InRange(1,4096)); Assert.That(W.MaximumCaptureDepth,Is.InRange(1,128)); Assert.That(W.MaximumSeconds,Is.InRange(1,120));
        }
        [Test] public void BackgroundWorkAcceptsOnlyManagedDiagnosticResult()
        {
            var f=typeof(W).GetField("generationWork",BindingFlags.Instance|BindingFlags.NonPublic);
            Assert.That(f.FieldType,Is.EqualTo(typeof(StructureProxyPreviewWork<PerforatedFacadeProxyDiagnostic.Result>)));
            var start=f.FieldType.GetMethod("Start",BindingFlags.Instance|BindingFlags.NonPublic);
            Assert.That(start.GetParameters().Select(p=>p.ParameterType),Is.EquivalentTo(new[]{typeof(Func<System.Threading.CancellationToken,PerforatedFacadeProxyDiagnostic.Result>),typeof(int)}));
        }
        [Test] public void MeshFactoryCannotOwnAnAuthoredMesh()
        {
            var f=typeof(W).GetMethod("CreateMesh",BindingFlags.Static|BindingFlags.NonPublic);
            Assert.That(f.GetParameters().Any(p=>p.ParameterType==typeof(UnityEngine.Mesh)),Is.False);
        }
        static void RequireMetric(UnityEngine.Matrix4x4 matrix)
        {
            var method=typeof(W).GetMethod("RequireRigidUnitMetric",BindingFlags.Static|BindingFlags.NonPublic);
            Assert.That(method,Is.Not.Null,"Root-world metric guard is required before source capture.");
            try { method.Invoke(null,new object[]{matrix}); } catch(TargetInvocationException e) { throw e.InnerException; }
        }
        [Test] public void RigidRootMetricAcceptsTranslationRotationAndUnitReflection()
        {
            var matrix=UnityEngine.Matrix4x4.identity; matrix.m03=7; matrix.m13=8; matrix.m23=9; RequireMetric(matrix);
            matrix.m00=0; matrix.m01=-1; matrix.m10=1; matrix.m11=0; RequireMetric(matrix);
            matrix.m22=-1; RequireMetric(matrix);
        }
        [Test] public void RootMetricRejectsUniformNonuniformAndCollapsedScale()
        {
            foreach(float scale in new[]{2f,.5f,-2f,0f,1.0001f}) {
                var matrix=UnityEngine.Matrix4x4.identity; matrix.m00=scale;
                Assert.Throws<InvalidOperationException>(()=>RequireMetric(matrix));
            }
        }
        [Test] public void RootMetricRejectsShearAndNonAffineTransforms()
        {
            var matrix=UnityEngine.Matrix4x4.identity; matrix.m01=.25f; Assert.Throws<InvalidOperationException>(()=>RequireMetric(matrix));
            matrix=UnityEngine.Matrix4x4.identity; matrix.m30=.1f; Assert.Throws<InvalidOperationException>(()=>RequireMetric(matrix));
            matrix=UnityEngine.Matrix4x4.identity; matrix.m33=2; Assert.Throws<InvalidOperationException>(()=>RequireMetric(matrix));
        }
        [Test] public void RootMetricRejectsNonFiniteValuesInEveryMatrixEntry()
        {
            for(int i=0;i<16;++i) foreach(float invalid in new[]{float.NaN,float.PositiveInfinity,float.NegativeInfinity}) {
                var matrix=UnityEngine.Matrix4x4.identity; matrix[i]=invalid;
                Assert.Throws<InvalidOperationException>(()=>RequireMetric(matrix));
            }
        }
    }
}



