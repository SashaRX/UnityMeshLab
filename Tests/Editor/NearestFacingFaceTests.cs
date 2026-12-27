using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>
    /// The nearest face facing a direction is the one a scan of the list takes, to the last bit of
    /// its distance, and the first of the list where faces are equally near.
    /// </summary>
    public sealed class NearestFacingFaceTests
    {
        const float FacingDot = .3f;

        // A sheet of quads bent over an edge, its faces in no order. A point on an edge or a corner
        // is as near to every face around it.
        static (Vector3[] a, Vector3[] b, Vector3[] c, Vector3[] normals) BentSheet(int cells, float size, Vector3 offset, System.Random random)
        {
            Vector3 At(int x, int y) => offset + size * (x <= cells / 2 ? new Vector3(x, y, 0) : new Vector3(cells / 2, y, x - cells / 2));
            var faces = new List<(Vector3 a, Vector3 b, Vector3 c)>();
            for (int y = 0; y < cells; y++)
                for (int x = 0; x < cells; x++)
                {
                    faces.Add((At(x, y), At(x + 1, y), At(x, y + 1)));
                    faces.Add((At(x + 1, y), At(x + 1, y + 1), At(x, y + 1)));
                }
            faces = faces.OrderBy(_ => random.Next()).ToList();
            return (faces.Select(f => f.a).ToArray(), faces.Select(f => f.b).ToArray(), faces.Select(f => f.c).ToArray(),
                faces.Select(f => Vector3.Cross(f.b - f.a, f.c - f.a).normalized).ToArray());
        }

        [TestCase(1f, 0f)]
        [TestCase(.01f, 30f)]
        [TestCase(250f, 0f)]
        public void AmongEquallyNearFacesTheFirstOfTheListIsTaken(float size, float offset)
        {
            var random = new System.Random(3);
            var origin = Vector3.one * offset;
            var (a, b, c, normals) = BentSheet(8, size, origin, random);
            var all = Enumerable.Range(0, a.Length).ToArray();
            // Beside the whole mesh every second face, three faces, and one side of the bend with a few faces of the other
            var fewOfOneSide = all.Where(f => Mathf.Abs(normals[f].z) > .5f).Concat(all.Where(f => Mathf.Abs(normals[f].x) > .5f).Take(12)).ToArray();
            foreach (var listed in new[] { all, all.Where(f => f % 2 == 0).ToArray(), new[] { 5, 2, 9 }, fewOfOneSide })
            {
                var search = new NearestFacingFace(listed, a, b, c, normals);
                int ties = 0;
                for (int query = 0; query < 600; query++)
                {
                    int near = random.Next(a.Length);
                    // On a corner, on the middle of an edge, or off the surface
                    Vector3 point = (query % 3) switch
                    {
                        0 => b[near],
                        1 => (b[near] + c[near]) * .5f,
                        _ => a[near] + new Vector3((float)random.NextDouble(), (float)random.NextDouble(), (float)random.NextDouble()) * size,
                    };
                    Vector3 facing = query % 5 == 0 ? new Vector3(-1, 0, 1).normalized : normals[near];
                    int first = -1, equal = 0;
                    float nearest = float.MaxValue;
                    Vector3 weights = default;
                    foreach (int face in listed)
                    {
                        if (Vector3.Dot(normals[face], facing) < FacingDot) continue;
                        float distSq = (TriangleBvh.ClosestPointOnTriangle(point, a[face], b[face], c[face], out var barycentric) - point).sqrMagnitude;
                        if (distSq <= nearest) equal = distSq < nearest ? 1 : equal + 1;
                        if (distSq < nearest) { nearest = distSq; first = face; weights = barycentric; }
                    }
                    if (equal > 1) ties++;
                    var hit = search.Find(point, facing, FacingDot);
                    Assert.AreEqual(first, hit.face, $"query {query}");
                    Assert.AreEqual(nearest, hit.distSq);
                    if (first >= 0) Assert.AreEqual(weights, hit.barycentric);
                }
                if (listed.Length > 3) Assert.Greater(ties, 100, "the queries meet equally near faces");
            }
        }

        [Test]
        public void NoFaceIsTakenWhereNoneFacesTheDirection()
        {
            var (a, b, c, normals) = BentSheet(6, 1, Vector3.zero, new System.Random(1));
            foreach (int count in new[] { 4, a.Length })
            {
                var search = new NearestFacingFace(Enumerable.Range(0, count).ToArray(), a, b, c, normals);
                Assert.AreEqual(-1, search.Find(Vector3.one, new Vector3(0, 1, 0), FacingDot).face);
            }
        }

        [Test]
        public void FacesMeasuredByTheirMiddlesAreFoundAsPoints()
        {
            var random = new System.Random(8);
            var (a, b, c, normals) = BentSheet(8, 1, Vector3.zero, random);
            var middles = a.Select((corner, i) => (corner + b[i] + c[i]) / 3f).ToArray();
            var search = new NearestFacingFace(Enumerable.Range(0, a.Length).ToArray(), middles, middles, middles, normals);
            for (int query = 0; query < 300; query++)
            {
                int near = random.Next(a.Length);
                Vector3 point = query % 2 == 0 ? (b[near] + c[near]) * .5f : a[near];
                int first = -1;
                float nearest = float.MaxValue;
                for (int face = 0; face < a.Length; face++)
                {
                    float distSq = (point - middles[face]).sqrMagnitude;
                    if (distSq >= nearest || Vector3.Dot(normals[face], normals[near]) < FacingDot) continue;
                    nearest = distSq; first = face;
                }
                Assert.AreEqual(first, search.Find(point, normals[near], FacingDot).face, $"query {query}");
            }
        }
    }
}
