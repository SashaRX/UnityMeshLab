using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    // The triangles of a run in the pieces its rendered views are drawn in: split on a worker, so checked without a GPU.
    public sealed class VisibilityPiecesTests
    {
        // count triangles along x, each of three vertices of its own, but every second one shares its first with the one before.
        static VisibilityScene Row(int count, int seed)
        {
            var random = new System.Random(seed);
            var vertices = new List<Vector3>();
            var occluders = new List<int>();
            for (int f = 0; f < count; f++)
            {
                float x = random.Next(0, 1000), y = (float)random.NextDouble(), z = (float)random.NextDouble() * 5f;
                int first = vertices.Count;
                vertices.Add(new Vector3(x, y, z));
                vertices.Add(new Vector3(x + .5f, y, z));
                vertices.Add(new Vector3(x, y + .5f, z));
                occluders.Add(f % 2 == 1 ? first - 3 : first);
                occluders.Add(first + 1);
                occluders.Add(first + 2);
            }
            var scene = new VisibilityScene { vertices = vertices.ToArray(), occluders = occluders.ToArray() };
            int middle = vertices.Count / 2;
            scene.targets.Add(new VisibilityTarget { name = "first", vertexStart = 0, vertexEnd = 6 });
            scene.targets.Add(new VisibilityTarget { name = "second", vertexStart = middle, vertexEnd = middle + 9 });
            return scene;
        }

        static List<VisibilityPieces.Piece> All(VisibilityPieces pieces)
        {
            var all = new List<VisibilityPieces.Piece>();
            while (pieces.Count > 0) all.Add(pieces.Take());
            return all;
        }

        static string Corner(Vector3 p, float number, Vector2 uv) => FormattableString.Invariant($"{p.x:R},{p.y:R},{p.z:R}#{number}@{uv.x:R},{uv.y:R}");

        static string Face(int mask, IEnumerable<string> corners) => mask + ": " + string.Join(" ", corners);

        static float Number(VisibilityScene scene, int vertex) =>
            1 + scene.targets.FindIndex(t => vertex >= t.vertexStart && vertex < t.vertexEnd);

        // Every triangle as a view draws it: its mask, and each corner's place, its object's number and its mask's UV.
        static List<string> Drawn(IEnumerable<VisibilityPieces.Piece> pieces)
        {
            var faces = new List<string>();
            foreach (var piece in pieces)
                for (int i = 0; i < piece.Indices.Length; i += 3)
                    faces.Add(Face(piece.Mask, piece.Indices.Skip(i).Take(3)
                        .Select(v => Corner(piece.Positions[v], piece.Numbers[v].x, piece.MaskUvs != null ? piece.MaskUvs[v] : Vector2.zero))));
            return faces;
        }

        static List<string> Blocking(VisibilityScene scene)
        {
            var faces = new List<string>();
            for (int f = 0; f < scene.occluders.Length / 3; f++)
                faces.Add(Face(scene.clip != null ? scene.clip.maskOf[f] : -1, scene.occluders.Skip(f * 3).Take(3)
                    .Select(v => Corner(scene.vertices[v], Number(scene, v), scene.clip != null ? scene.clip.uvs[v] : Vector2.zero))));
            return faces;
        }

        [Test]
        public void EveryBlockingTriangleIsDrawnOnceWithItsObjectsNumber()
        {
            var scene = Row(301, 7);
            var pieces = All(VisibilityPieces.Of(scene, 0f, CancellationToken.None, 20));

            Assert.IsTrue(pieces.TrueForAll(p => p.Indices.Length / 3 <= 20 && p.Mask < 0 && p.MaskUvs == null));
            Assert.Greater(pieces.Count, 301 / 20);
            CollectionAssert.AreEquivalent(Blocking(scene), Drawn(pieces));
        }

        [Test]
        public void ThePiecesFollowTheLongestSideAndHoldOnlyTheirOwnVertices()
        {
            var pieces = All(VisibilityPieces.Of(Row(64, 3), 0f, CancellationToken.None, 8));

            Assert.AreEqual(8, pieces.Count);
            float reached = float.MinValue;
            foreach (var piece in pieces)
            {
                var centres = Enumerable.Range(0, piece.Indices.Length / 3)
                    .Select(f => (piece.Positions[piece.Indices[f * 3]].x + piece.Positions[piece.Indices[f * 3 + 1]].x + piece.Positions[piece.Indices[f * 3 + 2]].x) / 3f).ToList();
                Assert.GreaterOrEqual(centres.Min(), reached, "The pieces run along the row.");
                reached = centres.Max();
                CollectionAssert.AreEquivalent(Enumerable.Range(0, piece.Positions.Length), piece.Indices.Distinct(), "No vertex but the piece's own.");
            }
        }

        [Test]
        public void TheTrianglesOfEachMaskStandApartTheSolidFirst()
        {
            var scene = Row(90, 11);
            scene.clip = new TriangleAlphaClip
            {
                maskOf = Enumerable.Range(0, 90).Select(f => f % 3 - 1).ToArray(),
                uvs = Enumerable.Range(0, scene.vertices.Length).Select(v => new Vector2(v, -v)).ToArray(),
            };

            var pieces = All(VisibilityPieces.Of(scene, 0f, CancellationToken.None, 10));

            CollectionAssert.AreEqual(new[] { -1, 0, 1 }, pieces.Select(p => p.Mask).Distinct(), "A mask's pieces come one after another.");
            CollectionAssert.AreEqual(pieces.Select(p => p.Mask).OrderBy(m => m), pieces.Select(p => p.Mask));
            CollectionAssert.AreEquivalent(Blocking(scene), Drawn(pieces));
        }

        [Test]
        public void WithoutALimitAViewReachesAcrossTheScene()
        {
            var scene = Row(10, 5);
            var bounds = new Bounds(scene.vertices[0], Vector3.zero);
            foreach (var v in scene.vertices) bounds.Encapsulate(v);
            Assert.AreEqual(bounds.size.magnitude, VisibilityPieces.Of(scene, 0f).Reach);
            Assert.AreEqual(25f, VisibilityPieces.Of(scene, 25f).Reach);
            Assert.AreEqual(0, VisibilityPieces.Of(new VisibilityScene { vertices = new Vector3[0], occluders = new int[0] }, 0f).Count);
        }

        [TestCase(0, 0.0, 1, Description = "none timed yet")]
        [TestCase(4, .008, 4)]
        [TestCase(4, .002, 16)]
        [TestCase(1, .0001, 4, Description = "a small batch says little of a large one")]
        [TestCase(16, 0.0, 32, Description = "never more than a buffer holds")]
        [TestCase(32, .064, 4)]
        [TestCase(32, 5.0, 1, Description = "always one, however slow")]
        public void ABatchHoldsTheEyesThatFitTheTime(int timedEyes, double timedSeconds, int eyes) =>
            Assert.AreEqual(eyes, VisibilityRaster.Fit(timedEyes, timedSeconds, .008));

        [Test]
        public void ACancelStopsTheSplitting()
        {
            using (var cancel = new CancellationTokenSource())
            {
                cancel.Cancel();
                Assert.Throws<OperationCanceledException>(() => VisibilityPieces.Of(Row(4, 1), 10f, cancel.Token));
            }
        }
    }
}
