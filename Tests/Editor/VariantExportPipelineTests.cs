// VariantExportPipelineTests.cs — Bake & Export Variants paints copies of the meshes,
// marked as a written colour channel, and never the scene or asset meshes.
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class VariantExportPipelineTests
    {
        readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void DestroyOwned()
        {
            foreach (var o in owned) if (o != null) Object.DestroyImmediate(o);
            owned.Clear();
        }

        Mesh Quad(string name, Color color)
        {
            var mesh = new Mesh { name = name };
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, new Vector3(1, 1, 0) };
            mesh.triangles = new[] { 0, 2, 1, 1, 2, 3 };
            mesh.colors32 = Enumerable.Repeat((Color32)color, 4).ToArray();
            owned.Add(mesh);
            return mesh;
        }

        MeshEntry Entry(string node, Mesh mesh)
        {
            var go = new GameObject(node);
            owned.Add(go);
            var filter = go.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            return new MeshEntry { renderer = go.AddComponent<MeshRenderer>(), meshFilter = filter, originalMesh = mesh, fbxMesh = mesh };
        }

        [Test]
        public void PaintedCopies_PaintCopiesMarkedAsWrittenColours()
        {
            var body = Quad("Body", Color.blue);
            var entry = Entry("Body", body);
            // A mesh made in memory is dirty from the start: only a new change counts.
            int dirtyCount = EditorUtility.GetDirtyCount(body);
            var meshes = new List<Mesh>();

            var copies = VariantExportPipeline.PaintedCopies(new[] { entry }, Color.red, meshes);
            owned.AddRange(meshes);

            var copy = copies.Single();
            Assert.AreSame(meshes.Single(), copy.originalMesh, "The painted mesh is the caller's to destroy.");
            Assert.AreNotSame(body, copy.originalMesh, "The entry's own mesh is never painted.");
            Assert.AreSame(body, copy.fbxMesh, "The copy still names the file's mesh.");
            Assert.AreEqual("Body", copy.originalMesh.name, "The save finds the file's mesh by name.");
            Assert.AreEqual(HideFlags.HideAndDontSave, copy.originalMesh.hideFlags);
            Assert.IsTrue((copy.writtenChannels & FbxExportIntent.VertexColors) != 0,
                "Without the mark a Read/Write-disabled import counts as unedited and nothing is written.");
            CollectionAssert.AreEqual(Enumerable.Repeat((Color32)Color.red, 4).ToArray(), copy.originalMesh.colors32);
            CollectionAssert.AreEqual(Enumerable.Repeat((Color32)Color.blue, 4).ToArray(), body.colors32, "The scene mesh keeps its colours.");
            Assert.AreEqual(dirtyCount, EditorUtility.GetDirtyCount(body), "The scene mesh is not changed.");
            Assert.AreEqual(FbxExportIntent.None, entry.writtenChannels, "The scene entry is left as it was.");
            Assert.AreSame(body, entry.originalMesh);
        }

        [Test]
        public void PaintedCopies_StartFromTheWorkingMesh()
        {
            var entry = Entry("Body", Quad("Body", Color.blue));
            var repacked = Quad("Body", Color.green);
            entry.repackedMesh = repacked;
            var meshes = new List<Mesh>();

            var copy = VariantExportPipeline.PaintedCopies(new[] { entry }, Color.red, meshes).Single();
            owned.AddRange(meshes);

            Assert.IsNull(copy.repackedMesh);
            Assert.IsNull(copy.transferredMesh);
            Assert.AreEqual(repacked.vertexCount, copy.originalMesh.vertexCount);
            CollectionAssert.AreEqual(Enumerable.Repeat((Color32)Color.green, 4).ToArray(), repacked.colors32);
        }

        [Test]
        public void PaintedCopies_LeaveOutCollisionExcludedAndEmptyEntries()
        {
            var collision = Entry("Body_COL", Quad("Body_COL", Color.blue));
            var excluded = Entry("Lid", Quad("Lid", Color.blue));
            excluded.include = false;
            var empty = Entry("Empty", new Mesh { name = "Empty" });
            owned.Add(empty.originalMesh);
            var noRenderer = new MeshEntry { originalMesh = Quad("Loose", Color.blue) };
            var meshes = new List<Mesh>();

            var copies = VariantExportPipeline.PaintedCopies(new[] { collision, excluded, empty, noRenderer, null }, Color.red, meshes);
            owned.AddRange(meshes);

            Assert.IsEmpty(copies);
            Assert.IsEmpty(meshes, "Nothing is copied for an entry that is left out.");
        }

        // A prefab placed inside another (a bus stop in a street prefab), as the user selects it in a scene.
        sealed class NestedPrefabs : System.IDisposable
        {
            public readonly string folder = "Assets/MeshLabVariantTest_" + System.Guid.NewGuid().ToString("N");
            public GameObject inner, outer, sceneOuter, sceneInnerChild;
            public Mesh oldMesh, newMesh;
            public string oldMeshPath, newMeshPath;

            public NestedPrefabs()
            {
                AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
                // An asset's main object takes the file's name: both meshes are "Body", as the file's mesh and the
                // variant's are, so each sits in a folder of its own.
                AssetDatabase.CreateFolder(folder, "Old");
                AssetDatabase.CreateFolder(folder, "New");
                oldMesh = new Mesh { name = "Body", vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 2, 1 } };
                oldMeshPath = folder + "/Old/Body.asset";
                AssetDatabase.CreateAsset(oldMesh, oldMeshPath);
                newMesh = new Mesh { name = "Body", vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 2, 1 } };
                newMeshPath = folder + "/New/Body.asset";
                AssetDatabase.CreateAsset(newMesh, newMeshPath);

                var innerGo = new GameObject("BusStop");
                var part = new GameObject("Tubes");
                part.transform.SetParent(innerGo.transform, false);
                part.AddComponent<MeshFilter>().sharedMesh = oldMesh;
                part.AddComponent<MeshRenderer>();
                inner = PrefabUtility.SaveAsPrefabAsset(innerGo, folder + "/BusStop.prefab");
                Object.DestroyImmediate(innerGo);

                var outerGo = new GameObject("Street");
                var placed = (GameObject)PrefabUtility.InstantiatePrefab(inner);
                placed.transform.SetParent(outerGo.transform, false);
                outer = PrefabUtility.SaveAsPrefabAsset(outerGo, folder + "/Street.prefab");
                Object.DestroyImmediate(outerGo);

                sceneOuter = (GameObject)PrefabUtility.InstantiatePrefab(outer);
                sceneInnerChild = sceneOuter.transform.Find("BusStop/Tubes").gameObject;
            }

            public void Dispose()
            {
                if (sceneOuter != null) Object.DestroyImmediate(sceneOuter);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void SourcePrefabOf_ANestedPrefabsPartGivesThatPrefabsOwnAsset()
        {
            using (var p = new NestedPrefabs())
            {
                Assert.AreSame(p.inner, VariantExportPipeline.SourcePrefabOf(p.sceneInnerChild),
                    "The nearest prefab's own asset root, not an object inside the street prefab.");
                Assert.AreSame(p.outer, VariantExportPipeline.SourcePrefabOf(p.sceneOuter));
                var loose = new GameObject("Loose");
                owned.Add(loose);
                Assert.IsNull(VariantExportPipeline.SourcePrefabOf(loose));
                Assert.IsNull(VariantExportPipeline.SourcePrefabOf(null));
            }
        }

        [Test]
        public void BuildPrefabClone_TakesTheAssetRootOfAnObjectInsideIt()
        {
            using (var p = new NestedPrefabs())
            {
                // The object the old lookup handed over: the bus stop as it stands inside the street asset.
                var insideOuter = p.outer.transform.Find("BusStop").gameObject;
                string output = p.folder + "/Street_Gray.prefab";

                Assert.DoesNotThrow(() => VariantExportPipeline.BuildPrefabClone(insideOuter, p.oldMeshPath, p.newMeshPath, output),
                    "Unpack needs a prefab instance root; an object inside an asset must not reach it.");

                var saved = AssetDatabase.LoadAssetAtPath<GameObject>(output);
                Assert.IsNotNull(saved);
                Assert.AreSame(p.newMesh, saved.transform.Find("BusStop/Tubes").GetComponent<MeshFilter>().sharedMesh);
                Assert.IsFalse(PrefabUtility.IsPartOfVariantPrefab(saved), "A clone, not a variant of the source.");
            }
        }

        [Test]
        public void BuildPrefabClone_MovesTheSourceFilesCollidersAndLeavesOtherFilesMeshes()
        {
            using (var p = new NestedPrefabs())
            {
                // The game's prefab: a MeshCollider on the file's mesh beside the renderer, and a part from another file
                // whose mesh has the same name.
                AssetDatabase.CreateFolder(p.folder, "Other");
                var otherMesh = new Mesh { name = "Body", vertices = new[] { Vector3.zero, Vector3.forward, Vector3.up }, triangles = new[] { 0, 2, 1 } };
                AssetDatabase.CreateAsset(otherMesh, p.folder + "/Other/Body.asset");
                var contents = PrefabUtility.LoadPrefabContents(p.folder + "/BusStop.prefab");
                contents.transform.Find("Tubes").gameObject.AddComponent<MeshCollider>().sharedMesh = p.oldMesh;
                var bench = new GameObject("Bench");
                bench.transform.SetParent(contents.transform, false);
                bench.AddComponent<MeshFilter>().sharedMesh = otherMesh;
                bench.AddComponent<MeshRenderer>();
                bench.AddComponent<MeshCollider>().sharedMesh = otherMesh;
                PrefabUtility.SaveAsPrefabAsset(contents, p.folder + "/BusStop.prefab");
                PrefabUtility.UnloadPrefabContents(contents);
                string output = p.folder + "/BusStop_Gray.prefab";

                VariantExportPipeline.BuildPrefabClone(AssetDatabase.LoadAssetAtPath<GameObject>(p.folder + "/BusStop.prefab"),
                    p.oldMeshPath, p.newMeshPath, output);

                var saved = AssetDatabase.LoadAssetAtPath<GameObject>(output);
                Assert.AreSame(p.newMesh, saved.transform.Find("Tubes").GetComponent<MeshFilter>().sharedMesh);
                Assert.AreSame(p.newMesh, saved.transform.Find("Tubes").GetComponent<MeshCollider>().sharedMesh,
                    "A collider on the source file's mesh takes the variant's: the clone does not reference the source file.");
                Assert.AreSame(otherMesh, saved.transform.Find("Bench").GetComponent<MeshFilter>().sharedMesh,
                    "A mesh of another file keeps its reference, though its name is the same.");
                Assert.AreSame(otherMesh, saved.transform.Find("Bench").GetComponent<MeshCollider>().sharedMesh);
            }
        }

        [Test]
        public void ResolveSourcePrefab_InHierarchyModeIsTheRootsPrefabNotTheContexts()
        {
            using (var p = new NestedPrefabs())
            {
                // The tab's context still shows an earlier selection: another prefab's object.
                var earlierGo = new GameObject("Earlier");
                var earlier = PrefabUtility.SaveAsPrefabAsset(earlierGo, p.folder + "/Earlier.prefab");
                Object.DestroyImmediate(earlierGo);
                var earlierInstance = (GameObject)PrefabUtility.InstantiatePrefab(earlier);
                owned.Add(earlierInstance);
                var context = new UvToolContext();
                context.MeshEntries.Add(new MeshEntry { renderer = earlierInstance.AddComponent<MeshRenderer>() });
                var tool = new VertexColorBakingTool();
                tool.OnActivate(context, null);
                try
                {
                    Assert.AreSame(earlier, tool.ResolveSourcePrefab(), "Without Hierarchy mode: the model the context shows.");
                    const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                    typeof(VertexColorBakingTool).GetField("hierarchyMode", Private).SetValue(tool, true);
                    typeof(VertexColorBakingTool).GetField("hierarchyRoot", Private).SetValue(tool, p.sceneOuter.transform.Find("BusStop").gameObject);
                    Assert.AreSame(p.inner, tool.ResolveSourcePrefab(), "Hierarchy mode: the prefab of the root that is painted.");
                }
                finally { tool.OnDeactivate(); }
            }
        }
    }
}
