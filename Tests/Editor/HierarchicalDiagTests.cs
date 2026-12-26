using System;
using System.Collections;
using System.IO;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>
    /// The hierarchical probe: each face of a finer LOD against the faces and shells of the deepest one, the shells the
    /// ones HierarchicalRepack finds.
    /// </summary>
    public class HierarchicalDiagTests
    {
        static HierarchicalRepack.SourceLod Lod(Vector3[] vertices, params int[] triangles)
            => new HierarchicalRepack.SourceLod { worldVerts = vertices, shapeVerts = vertices, tris = triangles, uv0 = new Vector2[0] };

        [Test]
        public void AFaceWithoutAreaIsNoParentAndIsNotCounted()
        {
            // A wall away from the origin, and three points in a line: a collapsed face takes the normal up.
            var deepest = new HierarchicalDiag.DeepestLod(Lod(new[]
            {
                new Vector3(5, 0, 0), new Vector3(5, 1, 0), new Vector3(5, 1, 1), new Vector3(5, 0, 1),
                Vector3.zero, new Vector3(.1f, 0, 0), new Vector3(.2f, 0, 0),
            }, 0, 1, 2, 0, 2, 3, 4, 5, 6));
            Assert.IsTrue(deepest.Any);

            // A floor beside the origin with a collapsed face between its two.
            var records = deepest.Match("Wall", 0, Lod(new[] { Vector3.zero, Vector3.forward, new Vector3(1, 0, 1), Vector3.right },
                0, 1, 2, 0, 0, 1, 0, 2, 3));
            Assert.AreEqual(2, records.Count, "a face without area has no place in the shares");
            Assert.AreEqual(0, records[0].faceIndex);
            Assert.AreEqual(2, records[1].faceIndex, "a face keeps its number in the mesh");
            foreach (var record in records)
            {
                Assert.AreEqual("Wall", record.groupKey);
                Assert.That(record.parentFaceIndex, Is.InRange(0, 1), "the wall's faces are the only parents");
                Assert.AreEqual(0, record.parentShellIndex);
                Assert.That(record.shellAreaRatio, Is.EqualTo(.5f).Within(1e-5f));
                Assert.That(record.faceAreaRatio, Is.EqualTo(1f).Within(1e-5f));
                Assert.That(record.shellAngleDeg, Is.EqualTo(90f).Within(1e-3f));
            }
        }

        [Test]
        public void ADeepestLodOfCollapsedFacesHasNoParent()
            => Assert.IsFalse(new HierarchicalDiag.DeepestLod(Lod(new[] { Vector3.zero, Vector3.right, Vector3.right * 2 }, 0, 1, 2)).Any);

        [Test]
        public void AShellGoesOnAcrossASeamOfTheMesh()
        {
            // Two squares side by side that share their edge in space but not its vertices, as at a UV seam.
            var deepest = new HierarchicalDiag.DeepestLod(Lod(new[]
            {
                Vector3.zero, Vector3.forward, new Vector3(1, 0, 1), Vector3.right,
                Vector3.right, new Vector3(1, 0, 1), new Vector3(2, 0, 1), new Vector3(2, 0, 0),
            }, 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7));
            var record = deepest.Match("Floor", 1, Lod(new[] { Vector3.up, Vector3.up + Vector3.forward, new Vector3(1, 1, 1) }, 0, 1, 2))[0];
            Assert.AreEqual(1, record.lodIndex);
            Assert.That(record.shellAreaRatio, Is.EqualTo(.25f).Within(1e-5f), "one shell of both squares");
            Assert.That(record.shellAngleDeg, Is.EqualTo(0f).Within(.1f));
            Assert.That(record.shellPerpDistanceNorm, Is.EqualTo(1f / Mathf.Sqrt(5f)).Within(1e-5f), "its height over the shell, in diagonals of the mesh");
        }

        [Test]
        public void TheRecordsStandInTheOrderOfTheFacesWithTheFirstOfEqualParents()
        {
            var coarse = Sheet(4);
            var fine = Sheet(24);
            int compared = 0;
            var records = new HierarchicalDiag.DeepestLod(coarse).Match("Sheet", 0, fine, default, () => Interlocked.Increment(ref compared));
            Assert.AreEqual(fine.tris.Length / 3, records.Count);
            Assert.AreEqual(records.Count, compared);
            for (int f = 0; f < records.Count; f++)
            {
                int parent = -1;
                float nearest = float.MaxValue;
                for (int g = 0; g < coarse.tris.Length / 3; g++)
                {
                    float distance = (Centroid(fine, f) - Centroid(coarse, g)).sqrMagnitude;
                    if (distance < nearest) { nearest = distance; parent = g; }
                }
                Assert.AreEqual(f, records[f].faceIndex);
                Assert.AreEqual(parent, records[f].parentFaceIndex, "face " + f);
            }
        }

        [Test]
        public void ACancelEndsTheComparison()
        {
            var deepest = new HierarchicalDiag.DeepestLod(Sheet(2));
            Assert.That(() => deepest.Match("Sheet", 0, Sheet(4), new CancellationToken(true)), Throws.InstanceOf<OperationCanceledException>());
        }

        [UnityTest]
        public IEnumerator AProbeWritesARowForEachFaceOfTheFinerLods()
        {
            string folder = Path.Combine(Path.GetTempPath(), "MeshLabProbe_" + Guid.NewGuid().ToString("N"));
            var root = new GameObject("ProbedGroup");
            var fine = MeshOf(Sheet(3));
            var coarse = MeshOf(Sheet(1));
            try
            {
                var group = root.AddComponent<LODGroup>();
                group.SetLODs(new[] { Level(root, "Part_LOD0", fine, .5f), Level(root, "Part_LOD1", coarse, .1f) });
                string written = null;
                float progress = 0f;
                using (var steps = HierarchicalDiag.Probing(group, folder, path => written = path))
                    while (steps.MoveNext())
                    {
                        Assert.That(steps.Current, Is.InRange(progress, 1f), "the progress never goes back");
                        progress = steps.Current;
                        yield return null;
                    }
                Assert.AreEqual(Path.Combine(folder, "probe.csv"), written);
                var lines = File.ReadAllLines(written);
                Assert.AreEqual(1 + 18, lines.Length);
                for (int f = 0; f < 18; f++) StringAssert.StartsWith($"Part,0,{f},", lines[1 + f]);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(fine);
                UnityEngine.Object.DestroyImmediate(coarse);
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        [Test]
        public void AProbeOfOneLevelSaysWhatItNeedsAndWritesNothing()
        {
            string folder = Path.Combine(Path.GetTempPath(), "MeshLabProbe_" + Guid.NewGuid().ToString("N"));
            var root = new GameObject("OneLevel");
            var mesh = MeshOf(Sheet(1));
            try
            {
                var group = root.AddComponent<LODGroup>();
                group.SetLODs(new[] { Level(root, "Part_LOD0", mesh, .5f) });
                using (var steps = HierarchicalDiag.Probing(group, folder, _ => Assert.Fail("there is no report")))
                    StringAssert.Contains("2 LOD levels", Assert.Throws<InvalidOperationException>(() => steps.MoveNext()).Message);
                Assert.IsFalse(Directory.Exists(folder));
            }
            finally { UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(mesh); }
        }

        // A floor over the unit square of cells by cells squares, two faces each.
        static HierarchicalRepack.SourceLod Sheet(int cells)
        {
            int row = cells + 1;
            var vertices = new Vector3[row * row];
            for (int i = 0; i < vertices.Length; i++) vertices[i] = new Vector3(i % row, 0, i / row) / cells;
            var triangles = new int[cells * cells * 6];
            for (int cell = 0, t = 0; cell < cells * cells; cell++)
            {
                int corner = cell / cells * row + cell % cells;
                foreach (int vertex in new[] { corner, corner + row, corner + row + 1, corner, corner + row + 1, corner + 1 })
                    triangles[t++] = vertex;
            }
            return Lod(vertices, triangles);
        }

        static Vector3 Centroid(HierarchicalRepack.SourceLod lod, int face)
            => (lod.worldVerts[lod.tris[face * 3]] + lod.worldVerts[lod.tris[face * 3 + 1]] + lod.worldVerts[lod.tris[face * 3 + 2]]) / 3f;

        static Mesh MeshOf(HierarchicalRepack.SourceLod lod)
            => new Mesh { vertices = lod.worldVerts, triangles = lod.tris };

        static LOD Level(GameObject root, string name, Mesh mesh, float height)
        {
            var child = new GameObject(name);
            child.transform.SetParent(root.transform, false);
            child.AddComponent<MeshFilter>().sharedMesh = mesh;
            return new LOD(height, new Renderer[] { child.AddComponent<MeshRenderer>() });
        }
    }
}
