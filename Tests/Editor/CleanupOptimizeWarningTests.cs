#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System.IO;
using System.Linq;
using Autodesk.Fbx;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // Optimize Mesh reorders and merges a mesh's vertices in the scene; a save of an FBX writes
    // channels and keeps the file's own vertices. Cleanup says so for a mesh imported from an
    // FBX, and only for one. The file keeps its material slots as well, so Cleanup takes none off such a mesh.
    public sealed class CleanupOptimizeWarningTests
    {
        string folder;

        [SetUp]
        public void CreateFolder()
            => folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", "__MeshLabOptimizeWarning_" + System.Guid.NewGuid().ToString("N")));

        [TearDown]
        public void Cleanup() { if (!string.IsNullOrEmpty(folder)) AssetDatabase.DeleteAsset(folder); }

        static void CreateFbx(string path)
        {
            using var manager = FbxManager.Create();
            using var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
            manager.SetIOSettings(io);
            using var scene = FbxScene.Create(manager, "Fixture");
            var node = FbxNode.Create(scene, "Triangle");
            var mesh = FbxMesh.Create(scene, "Triangle");
            mesh.InitControlPoints(3);
            mesh.SetControlPointAt(new FbxVector4(0, 0, 0), 0);
            mesh.SetControlPointAt(new FbxVector4(100, 0, 0), 1);
            mesh.SetControlPointAt(new FbxVector4(0, 100, 0), 2);
            mesh.BeginPolygon(); mesh.AddPolygon(0); mesh.AddPolygon(1); mesh.AddPolygon(2); mesh.EndPolygon();
            node.SetNodeAttribute(mesh);
            scene.GetRootNode().AddChild(node);
            using var exporter = FbxExporter.Create(manager, "Test");
            Assert.IsTrue(exporter.Initialize(Path.GetFullPath(path), -1, io));
            Assert.IsTrue(exporter.Export(scene));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        }

        [Test]
        public void OnlyAMeshImportedFromAnFbxIsFlagged()
        {
            string fbx = folder + "/Triangle.fbx";
            CreateFbx(fbx);
            var imported = AssetDatabase.LoadAllAssetsAtPath(fbx).OfType<Mesh>().First();
            Assert.IsTrue(MeshHygieneUtility.FromFbx(new MeshEntry { fbxMesh = imported }), "a mesh of an FBX keeps the file's vertices on save");

            string obj = folder + "/Triangle.obj";
            File.WriteAllText(obj, "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
            AssetDatabase.ImportAsset(obj, ImportAssetOptions.ForceSynchronousImport);
            var fromObj = AssetDatabase.LoadAllAssetsAtPath(obj).OfType<Mesh>().First();
            Assert.IsFalse(MeshHygieneUtility.FromFbx(new MeshEntry { fbxMesh = fromObj }), "an OBJ is a model file, but no FBX a save writes");

            var stored = new Mesh { name = "Stored" };
            AssetDatabase.CreateAsset(stored, folder + "/Stored.asset");
            Assert.IsFalse(MeshHygieneUtility.FromFbx(new MeshEntry { fbxMesh = stored }), "a mesh asset is saved as it is");

            var loose = new Mesh { name = "Loose" };
            try { Assert.IsFalse(MeshHygieneUtility.FromFbx(new MeshEntry { fbxMesh = loose }), "a scene mesh has no file"); }
            finally { Object.DestroyImmediate(loose); }
            Assert.IsFalse(MeshHygieneUtility.FromFbx(new MeshEntry()));
            Assert.IsFalse(MeshHygieneUtility.FromFbx(null));
        }

        // A save refuses the whole file when the model shows fewer material slots than the FBX has: no fix may take one off.
        [TestCase(true)]
        [TestCase(false)]
        public void AnEmptySubmeshIsRemovedOnlyWhereNoFbxKeepsItsSlot(bool ofAnFbx)
        {
            string fbx = folder + "/Triangle.fbx";
            CreateFbx(fbx);
            var imported = AssetDatabase.LoadAllAssetsAtPath(fbx).OfType<Mesh>().First();
            var shown = new Mesh { name = imported.name, vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };
            shown.subMeshCount = 2;
            var go = new GameObject("Triangle");
            var tool = new CleanupTool();
            try
            {
                var filter = go.AddComponent<MeshFilter>();
                filter.sharedMesh = shown;
                var context = new UvToolContext { StandaloneMesh = true };
                context.MeshEntries.Add(new MeshEntry
                {
                    renderer = go.AddComponent<MeshRenderer>(), meshFilter = filter, originalMesh = shown,
                    fbxMesh = ofAnFbx ? imported : shown, sceneEditMesh = ofAnFbx ? shown : null,
                });
                tool.OnActivate(context, null);
                tool.RunMeshRow(CleanupTool.MeshCheck.EmptySubmeshes, false);

                var row = tool.MeshRow(CleanupTool.MeshCheck.EmptySubmeshes);
                Assert.AreEqual(1, row.Found);
                Assert.AreEqual(!ofAnFbx, row.Fixable);
            }
            finally
            {
                tool.OnDeactivate();
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(shown);
            }
        }
    }
}
#endif
