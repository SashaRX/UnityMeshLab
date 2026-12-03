using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyPreviewWindowContractTests
    {
        [Test] public void DiagnosticWindowHasAnExplicitToolsMenuEntry()
        {
            var window = typeof(StructureProxyPreviewWork<>).Assembly.GetType("SashaRX.UnityMeshLab.StructureProxyPreviewWindow");
            Assert.That(window, Is.Not.Null);
            Assert.That(window.BaseType, Is.EqualTo(typeof(EditorWindow)));
            var menus = window.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .SelectMany(m => m.GetCustomAttributes<MenuItem>()).Select(a => a.menuItem);
            Assert.That(menus, Does.Contain("Tools/Mesh Lab/Diagnostics/Open-sheet Proxy Preview"));
        }
        [Test] public void ComparisonNeverFallsBackToSourceWhenGeneratedWasRequested()
        {
            Assert.That(StructureProxyPreviewMeshes.DrawSource(StructureProxyPreviewView.Generated), Is.False);
            Assert.That(StructureProxyPreviewMeshes.DrawGenerated(StructureProxyPreviewView.Generated, false), Is.False);
            Assert.That(StructureProxyPreviewMeshes.DrawGenerated(StructureProxyPreviewView.Generated, true), Is.True);
            Assert.That(StructureProxyPreviewMeshes.DrawSource(StructureProxyPreviewView.Source), Is.True);
            Assert.That(StructureProxyPreviewMeshes.DrawGenerated(StructureProxyPreviewView.Source, true), Is.False);
        }
        [Test] public void OptInAndSingleSheetDeclarationAreNeverSerializedAcrossReloads()
        {
            foreach (var name in new[] { "geometryOnlyEnabled", "declaredSingleSheet" }) {
                var field = typeof(StructureProxyPreviewWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(field, Is.Not.Null); Assert.That(field.GetCustomAttribute<NonSerializedAttribute>(), Is.Not.Null);
                Assert.That(field.GetCustomAttributes().Any(a => a.GetType().Name == "SerializeField"), Is.False);
            }
        }
        [Test] public void OwnedPreviewMeshFactoryNeverAcceptsAnAuthoredMesh()
        {
            foreach (var method in typeof(StructureProxyPreviewMeshes).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => !m.IsPrivate))
                Assert.That(method.GetParameters().Any(p => p.ParameterType == typeof(UnityEngine.Mesh)), Is.False, method.Name);
        }
        [Test] public void WorkerHasNoWindowCallbackOrUnityObjectInputs()
        {
            var start = typeof(StructureProxyPreviewWork<int>).GetMethod("Start", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(start.GetParameters().Select(p => p.ParameterType), Is.EquivalentTo(new[] { typeof(Func<System.Threading.CancellationToken, int>), typeof(int) }));
        }
    }
}
