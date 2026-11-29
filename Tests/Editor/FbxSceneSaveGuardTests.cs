#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.IO;
using System.Linq;
using Autodesk.Fbx;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    public class FbxSceneSaveGuardTests
    {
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
            mesh.BeginPolygon();
            mesh.AddPolygon(0);
            mesh.AddPolygon(1);
            mesh.AddPolygon(2);
            mesh.EndPolygon();
            node.SetNodeAttribute(mesh);
            scene.GetRootNode().AddChild(node);

            using var exporter = FbxExporter.Create(manager, "Test");
            Assert.IsTrue(exporter.Initialize(Path.GetFullPath(path), -1, io));
            Assert.IsTrue(exporter.Export(scene));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SavingScene_UsesImportedFbxForFilterAndCollider_AndKeepsEditsInMemory(bool prefabInstance)
        {
            var originalScene = SceneManager.GetActiveScene();
            bool useInitialScene = string.IsNullOrEmpty(originalScene.path);
            if (useInitialScene && originalScene.isDirty) Assert.Ignore("Save the untitled scene before running this test.");
            string name = "__MeshLab_FbxOnly_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", name);
            string folder = "Assets/" + name;
            var scene = useInitialScene ? originalScene : EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            GameObject go = null, other = null;
            Mesh renderEdit = null, colliderEdit = null;
            Scene loaded = default;
            try
            {
                string modelPath = folder + "/Triangle.fbx";
                CreateFbx(modelPath);
                var originalFbx = File.ReadAllBytes(modelPath);
                var source = AssetDatabase.LoadAllAssetsAtPath(modelPath).OfType<Mesh>().Single();
                go = new GameObject("Mesh");
                SceneManager.MoveGameObjectToScene(go, scene);
                go.AddComponent<MeshFilter>().sharedMesh = source;
                go.AddComponent<MeshCollider>().sharedMesh = source;
                if (prefabInstance)
                {
                    var prefab = PrefabUtility.SaveAsPrefabAsset(go, folder + "/Container.prefab");
                    Object.DestroyImmediate(go);
                    go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                }

                var filter = go.GetComponent<MeshFilter>();
                var collider = go.GetComponent<MeshCollider>();
                other = new GameObject("Other edit");
                SceneManager.MoveGameObjectToScene(other, scene);
                other.transform.position = new Vector3(2, 3, 4);
                renderEdit = Object.Instantiate(source);
                colliderEdit = Object.Instantiate(source);
                SceneEditRegistry.Register(filter, source, renderEdit);
                FbxSceneSaveGuard.TrackCollider(collider, source, colliderEdit);
                filter.sharedMesh = renderEdit;
                collider.sharedMesh = colliderEdit;
                if (prefabInstance)
                {
                    PrefabUtility.RecordPrefabInstancePropertyModifications(filter);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(collider);
                }

                string scenePath = folder + "/Scene.unity";
                Assert.IsTrue(EditorSceneManager.SaveScene(scene, scenePath, useInitialScene));
                FbxSceneSaveGuard.Resume();
                Assert.AreSame(renderEdit, filter.sharedMesh);
                Assert.AreSame(colliderEdit, collider.sharedMesh);

                loaded = EditorSceneManager.OpenPreviewScene(scenePath);
                var saved = loaded.GetRootGameObjects().Single(o => o.GetComponent<MeshFilter>() != null && o.GetComponent<MeshCollider>() != null);
                Assert.AreSame(source, saved.GetComponent<MeshFilter>().sharedMesh);
                Assert.AreSame(source, saved.GetComponent<MeshCollider>().sharedMesh);
                Assert.AreEqual(new Vector3(2, 3, 4), loaded.GetRootGameObjects().Single(o => o.name == "Other edit").transform.position);
                Assert.IsEmpty(Directory.GetFiles(folder, "*.asset"));
                CollectionAssert.AreEqual(originalFbx, File.ReadAllBytes(modelPath));
            }
            finally
            {
                FbxSceneSaveGuard.Resume();
                if (loaded.IsValid()) EditorSceneManager.ClosePreviewScene(loaded);
                if (!useInitialScene) EditorSceneManager.CloseScene(scene, true);
                else { if (go != null) Object.DestroyImmediate(go); if (other != null) Object.DestroyImmediate(other); }
                if (renderEdit != null) Object.DestroyImmediate(renderEdit);
                if (colliderEdit != null) Object.DestroyImmediate(colliderEdit);
                AssetDatabase.DeleteAsset(folder);
            }
        }
    }
}
#endif
