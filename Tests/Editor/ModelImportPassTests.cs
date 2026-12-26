// ModelImportPassTests.cs — a lone model is imported in the editor's own process, several where the project has it, and the
// session's import mode is put back whatever the import did.
using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>What each pass of the asset database imported and deleted, while one is held.</summary>
    internal sealed class ImportPassWatch : AssetPostprocessor
    {
        static Watch current;

        internal static Watch Begin() => current = new Watch();

        internal sealed class Watch : IDisposable
        {
            internal readonly List<(string[] imported, string[] deleted)> passes = new List<(string[] imported, string[] deleted)>();
            public void Dispose() => current = null;
        }

        static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
            => current?.passes.Add((importedAssets, deletedAssets));
    }

    public class ModelImportPassTests
    {
        const AssetDatabase.RefreshImportMode Workers = AssetDatabase.RefreshImportMode.OutOfProcessPerQueue;
        AssetDatabase.RefreshImportMode before;

        [SetUp]
        public void WithParallelImport()
        {
            before = AssetDatabase.ActiveRefreshImportMode;
            AssetDatabase.ActiveRefreshImportMode = Workers;
            Assume.That(AssetDatabase.ActiveRefreshImportMode, Is.EqualTo(Workers), "This editor takes no other import mode.");
        }

        [TearDown]
        public void PutBack() => AssetDatabase.ActiveRefreshImportMode = before;

        [TestCase(0, false)] [TestCase(1, true)] [TestCase(2, false)]
        public void OnlyALoneModelIsImportedInTheEditor(int models, bool inEditor)
        {
            var during = Workers;
            ModelImportPass.Run("a test", models, () => during = AssetDatabase.ActiveRefreshImportMode);
            Assert.AreEqual(inEditor ? AssetDatabase.RefreshImportMode.InProcess : Workers, during);
            Assert.AreEqual(Workers, AssetDatabase.ActiveRefreshImportMode);
        }

        [Test]
        public void AFailedInnerPassDoesNotRestoreWorkersBeforeTheOuterPassEnds()
        {
            var project = EditorSettings.refreshImportMode;
            using (ModelImportPass.InEditor())
            {
                Assert.Throws<InvalidOperationException>(() =>
                    ModelImportPass.Run("inner", 1, () => throw new InvalidOperationException()));
                Assert.AreEqual(AssetDatabase.RefreshImportMode.InProcess, AssetDatabase.ActiveRefreshImportMode);
            }
            Assert.AreEqual(Workers, AssetDatabase.ActiveRefreshImportMode);
            Assert.AreEqual(project, EditorSettings.refreshImportMode);
        }

        [Test]
        public void AFailedImportPutsTheModeBackToo()
        {
            Assert.Throws<InvalidOperationException>(() => ModelImportPass.Run("a test", 1, () => throw new InvalidOperationException()));
            Assert.AreEqual(Workers, AssetDatabase.ActiveRefreshImportMode);
        }
    }
}
