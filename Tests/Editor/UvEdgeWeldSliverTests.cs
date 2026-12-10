using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// The UV2 pipeline's edge weld must never take a face away: a sliver triangle whose two corners sit within the
    /// weld's position tolerance has two edges to its third corner under one key, and welding them joined its own
    /// corners. Its file then had faces the working mesh did not, and the FBX save refused ("corners have no face").
    /// </summary>
    public class UvEdgeWeldSliverTests
    {
        static Mesh Build(string name, Vector3[] vertices, Vector2[] uv0, int[] triangles)
        {
            var mesh = new Mesh { name = name, vertices = vertices, uv = uv0 };
            mesh.triangles = triangles;
            return mesh;
        }

        static void AssertNoTriangleCollapsed(Mesh welded)
        {
            var t = welded.triangles;
            for (int i = 0; i < t.Length; i += 3)
                Assert.IsTrue(t[i] != t[i + 1] && t[i + 1] != t[i + 2] && t[i] != t[i + 2], $"triangle {i / 3} lost a corner");
        }

        [Test]
        public void ASliverKeepsItsThreeCorners()
        {
            // a and b 2e-6 apart, same UV0: inside the weld's tolerance, on one triangle with c.
            var a = new Vector3(0, 0, 0); var b = new Vector3(2e-6f, 0, 0); var c = new Vector3(0, 1, 0);
            var mesh = Build("Sliver", new[] { a, b, c }, new[] { Vector2.zero, Vector2.zero, Vector2.up }, new[] { 0, 1, 2 });
            Mesh welded = null;
            try
            {
                welded = Uv0Analyzer.UvEdgeWeld(mesh);
                Assert.AreEqual(3, welded.vertexCount);
                AssertNoTriangleCollapsed(welded);
            }
            finally
            {
                if (welded != null && welded != mesh) Object.DestroyImmediate(welded);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void AFalseSeamBesideASliverIsStillWelded()
        {
            // Two triangles over a false seam (duplicated corners, same UV0) and a sliver apart from them. The halves
            // lie side by side in UV: halves whose UV bounds overlap are read as instance copies and never welded.
            var vertices = new[]
            {
                new Vector3(0, 0.5f, 0), new Vector3(1, 0, 0), new Vector3(1, 1, 0),     // 0..2: left
                new Vector3(1, 0, 0), new Vector3(2, 0.5f, 0), new Vector3(1, 1, 0),     // 3..5: right, 3 and 5 duplicate 1 and 2
                new Vector3(0, 3, 0), new Vector3(2e-6f, 3, 0), new Vector3(1, 4, 0),   // 6..8: a sliver apart from them
            };
            var uv0 = new[]
            {
                new Vector2(0, 0.5f), new Vector2(1, 0), new Vector2(1, 1),
                new Vector2(1, 0), new Vector2(2, 0.5f), new Vector2(1, 1),
                new Vector2(0, 3), new Vector2(0, 3), new Vector2(1, 4),
            };
            var mesh = Build("Seam and sliver", vertices, uv0, new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 });
            Mesh welded = null;
            try
            {
                welded = Uv0Analyzer.UvEdgeWeld(mesh);
                Assert.AreNotSame(mesh, welded, "The false seam is welded.");
                Assert.AreEqual(7, welded.vertexCount, "Only the seam's two duplicated corners are joined.");
                Assert.AreEqual(9, welded.triangles.Length);
                AssertNoTriangleCollapsed(welded);
            }
            finally
            {
                if (welded != null && welded != mesh) Object.DestroyImmediate(welded);
                Object.DestroyImmediate(mesh);
            }
        }
    }
}
