using System.Collections;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class CleanupToolTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        static object Get(object target, string field) => target.GetType().GetField(field, Private).GetValue(target);

        // Mesh Lab turns Keep Quads on for a file it writes: counted by three indices a face, a quad was one and a third.
        [Test]
        public void AQuadCountsAsTwoTrianglesAndALineAsNone()
        {
            var mesh = new Mesh();
            try
            {
                mesh.vertices = new Vector3[8];
                mesh.subMeshCount = 3;
                mesh.SetIndices(new[] { 0, 1, 2, 3, 4, 5, 6, 7 }, MeshTopology.Quads, 0);
                mesh.SetIndices(new[] { 0, 1, 2, 2, 3, 0, 4, 5, 6 }, MeshTopology.Triangles, 1);
                mesh.SetIndices(new[] { 0, 1, 1, 2, 2, 3 }, MeshTopology.Lines, 2);
                Assert.AreEqual(4 + 3, MeshHygieneUtility.GetTriangleCount(mesh));
                Assert.AreEqual(0, MeshHygieneUtility.GetTriangleCount(null));
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        /// <summary>
        /// A Read/Write-disabled mesh is scanned and fixed through a readable copy: the scan
        /// skipped it and reported "No mesh issues found", so no fix button appeared.
        /// </summary>
        [Test]
        public void MeshScanFindsAndRemovesAnUnusedVertexOfAnUnreadableMesh()
        {
            string folder = "Assets/__MeshLabCleanupTests_" + System.Guid.NewGuid().ToString("N");
            var go = new GameObject("Part");
            Mesh edited = null;
            try
            {
                var mesh = new Mesh { name = "Part" };
                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.one, Vector3.up, new Vector3(2, 2, 2) };
                mesh.uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up, Vector2.one };
                mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
                AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
                AssetDatabase.CreateAsset(mesh, folder + "/Part.asset");
                mesh.UploadMeshData(true);
                Assert.IsFalse(mesh.isReadable);

                var filter = go.AddComponent<MeshFilter>();
                filter.sharedMesh = mesh;
                var ctx = new UvToolContext { StandaloneMesh = true };
                ctx.MeshEntries.Add(new MeshEntry { renderer = go.AddComponent<MeshRenderer>(), meshFilter = filter, originalMesh = mesh, fbxMesh = mesh });
                var tool = new CleanupTool();
                tool.OnActivate(ctx, null);
                typeof(CleanupTool).GetMethod("ScanMesh", Private).Invoke(tool, null);
                var report = Get(tool, "meshReport");
                var unused = (IList)Get(report, "unusedVertEntries");
                Assert.AreEqual(1, unused.Count, "the unreadable mesh is checked");
                Assert.AreEqual(1, Get(unused[0], "count"));
                Assert.IsEmpty((IList)Get(report, "unreadMeshes"));

                // The fix runs a mesh a step, as the row's job runs it: every step taken here.
                var fixing = (IEnumerator)typeof(CleanupTool).GetMethod("FixMeshRemoveUnusedVertices", Private).Invoke(tool, null);
                while (fixing.MoveNext()) { }
                edited = filter.sharedMesh;
                Assert.AreNotSame(mesh, edited, "the asset mesh is edited in a scene copy");
                Assert.IsTrue(edited.isReadable);
                Assert.AreEqual(4, edited.vertexCount);
                Assert.AreEqual(5, mesh.vertexCount, "the asset keeps its vertices");
            }
            finally
            {
                Object.DestroyImmediate(go);
                if (edited) Object.DestroyImmediate(edited);
                AssetDatabase.DeleteAsset(folder);
            }
        }
    }
}
