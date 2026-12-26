using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    // Places denser at the walking's edges, sparser in the open (VisibilityPlaces).
    public sealed class VisibilityPlacesTests
    {
        // The walkable cells of a 1 m grid at height y as triangles, two a cell.
        private static (Vector3[] vertices, int[] indices) Walk(bool[,] walkable, float y = 0f)
        {
            var vertices = new List<Vector3>();
            var indices = new List<int>();
            for (int z = 0; z < walkable.GetLength(0); z++)
                for (int x = 0; x < walkable.GetLength(1); x++)
                {
                    if (!walkable[z, x]) continue;
                    int first = vertices.Count;
                    vertices.Add(new Vector3(x, y, z));
                    vertices.Add(new Vector3(x + 1, y, z));
                    vertices.Add(new Vector3(x + 1, y, z + 1));
                    vertices.Add(new Vector3(x, y, z + 1));
                    indices.AddRange(new[] { first, first + 2, first + 1, first, first + 3, first + 2 });
                }
            return (vertices.ToArray(), indices.ToArray());
        }

        private static bool[,] Open(int size)
        {
            var walkable = new bool[size, size];
            for (int z = 0; z < size; z++)
                for (int x = 0; x < size; x++)
                    walkable[z, x] = true;
            return walkable;
        }

        private static void Block(bool[,] walkable, int x0, int z0, int x1, int z1)
        {
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                    walkable[z, x] = false;
        }

        private static VisibilitySettings Denser(float open, float edge) =>
            new VisibilitySettings { viewpointSpacing = open, denserAtEdges = true, edgeSpacing = edge, maxViewpoints = 100000 };

        private static float Nearest(Vector3 p, Vector3[] places) =>
            places.Min(q => new Vector2(q.x - p.x, q.z - p.z).magnitude);

        [Test]
        public void OneGridWhenNotDenserAtEdges()
        {
            var (vertices, indices) = Walk(Open(20));
            var settings = new VisibilitySettings { viewpointSpacing = 2f, denserAtEdges = false, maxViewpoints = 100000 };

            var layout = VisibilityPlaces.Place(vertices, indices, settings);

            CollectionAssert.AreEqual(VisibilityScene.GridOnTriangles(vertices, indices, 2f, 100000), layout.places);
            Assert.AreEqual(2f, layout.spacing);
            Assert.AreEqual(2f, layout.edgeSpacing);
            Assert.IsFalse(layout.widened);
        }

        [Test]
        public void PlacesCrowdAPillarAndThinOutInTheOpen()
        {
            var walkable = Open(40);
            Block(walkable, 19, 19, 20, 20);
            var (vertices, indices) = Walk(walkable);

            var layout = VisibilityPlaces.Place(vertices, indices, Denser(4f, 1f));

            Assert.AreEqual(40 * 40 - 4, layout.floor.Length, "Every cell of the 1 m grid is a floor.");
            int coarse = VisibilityScene.GridOnTriangles(vertices, indices, 4f, 100000).Length;
            TestContext.Out.WriteLine($"{layout.places.Length} places; a 1 m grid {layout.floor.Length}, a 4 m grid {coarse}.");
            Assert.Less(layout.places.Length, layout.floor.Length / 3);
            Assert.Greater(layout.places.Length, coarse);
            // Every place of the fine grid has one kept within the spacing in the open; at the pillar's sides, within the edge spacing.
            foreach (var p in layout.floor)
                Assert.LessOrEqual(Nearest(p, layout.places), 4f + 1e-4f, p.ToString());
            foreach (var p in layout.floor.Where(p => p.x > 17.9f && p.x < 22.1f && p.z > 17.9f && p.z < 22.1f))
                Assert.LessOrEqual(Nearest(p, layout.places), 1f + 1e-4f, p.ToString());
            int nearPillar = layout.places.Count(p => p.x >= 16f && p.x <= 24f && p.z >= 16f && p.z <= 24f);
            int inTheOpen = layout.places.Count(p => p.x >= 6f && p.x <= 14f && p.z >= 26f && p.z <= 34f);
            Assert.Greater(nearPillar, inTheOpen * 3);
        }

        [Test]
        public void TheTrianglesOrderDoesNotChangeThePlaces()
        {
            var walkable = Open(24);
            Block(walkable, 5, 5, 9, 6);
            Block(walkable, 14, 10, 15, 20);
            var (vertices, indices) = Walk(walkable);
            var reversed = new int[indices.Length];
            for (int t = 0; t < indices.Length / 3; t++)
                for (int k = 0; k < 3; k++)
                    reversed[(indices.Length / 3 - 1 - t) * 3 + k] = indices[t * 3 + k];

            var forward = VisibilityPlaces.Place(vertices, indices, Denser(3f, 1f));
            var backward = VisibilityPlaces.Place(vertices, reversed, Denser(3f, 1f));

            CollectionAssert.AreEquivalent(forward.places, backward.places);
        }

        [Test]
        public void TwoStoreysKeepTheirPlacesAndTheirFloors()
        {
            var (lower, lowerIndices) = Walk(Open(12));
            var (upper, upperIndices) = Walk(Open(12), 3f);
            var vertices = lower.Concat(upper).ToArray();
            var indices = lowerIndices.Concat(upperIndices.Select(i => i + lower.Length)).ToArray();

            var layout = VisibilityPlaces.Place(vertices, indices, Denser(4f, 1f));

            Assert.AreEqual(layout.places.Count(p => p.y < 1f), layout.places.Count(p => p.y > 2f), "Both storeys get the same places.");
            Assert.AreEqual(2 * 12 * 12, layout.floor.Length);
            // An object between the storeys stands on the lower one: not sunk under the ground, whichever places were kept.
            var between = new Bounds(new Vector3(6f, 1.5f, 6f), Vector3.one);
            Assert.IsFalse(VisibilityAnalysis.Under(between, new VisibilityEyeGrid(layout.floor), layout.edgeSpacing * .5f));
        }

        [Test]
        public void SpacingWidensToFitTheLimit()
        {
            var (vertices, indices) = Walk(Open(30));
            var settings = Denser(2f, .5f);
            settings.maxViewpoints = 200;

            var layout = VisibilityPlaces.Place(vertices, indices, settings);

            Assert.IsTrue(layout.widened);
            Assert.LessOrEqual(layout.places.Length, 200);
            Assert.Greater(layout.edgeSpacing, .5f);
            Assert.AreEqual(4f, layout.spacing / layout.edgeSpacing, 1e-3f);
        }

        // A 30 m yard: a closed room (never seen), a room with a window (seen through it), a crate behind a free-standing wall
        // and one in the open. The places denser at the edges find what a 1 m grid finds, from far fewer places.
        [Test]
        public void DenserPlacesFindWhatAFineGridFinds()
        {
            var walkable = Open(30);
            var vertices = new List<Vector3>();
            var occluders = new List<int>();
            void Wall(Vector3 min, Vector3 max) => occluders.AddRange(VisibilityBlockerCacheTests.Box(vertices, min, max));

            // Room A, closed.
            Block(walkable, 2, 2, 8, 8);
            Wall(new Vector3(2f, 0f, 1.9f), new Vector3(8f, 3f, 2.1f));
            Wall(new Vector3(2f, 0f, 7.9f), new Vector3(8f, 3f, 8.1f));
            Wall(new Vector3(1.9f, 0f, 2f), new Vector3(2.1f, 3f, 8f));
            Wall(new Vector3(7.9f, 0f, 2f), new Vector3(8.1f, 3f, 8f));
            // Room B, a window in its north wall.
            Block(walkable, 20, 2, 26, 8);
            Wall(new Vector3(20f, 0f, 1.9f), new Vector3(26f, 3f, 2.1f));
            Wall(new Vector3(19.9f, 0f, 2f), new Vector3(20.1f, 3f, 8f));
            Wall(new Vector3(25.9f, 0f, 2f), new Vector3(26.1f, 3f, 8f));
            Wall(new Vector3(20f, 0f, 7.9f), new Vector3(22.5f, 3f, 8.1f));
            Wall(new Vector3(23.5f, 0f, 7.9f), new Vector3(26f, 3f, 8.1f));
            Wall(new Vector3(22.5f, 0f, 7.9f), new Vector3(23.5f, .5f, 8.1f));
            Wall(new Vector3(22.5f, 2f, 7.9f), new Vector3(23.5f, 3f, 8.1f));
            // A free-standing wall.
            Block(walkable, 10, 14, 19, 14);
            Wall(new Vector3(10f, 0f, 14f), new Vector3(20f, 3f, 14.2f));
            var (walkVertices, walkIndices) = Walk(walkable);

            var scene = new VisibilityScene();
            void Crate(string name, Vector3 centre)
            {
                int first = vertices.Count;
                var triangles = VisibilityBlockerCacheTests.Box(vertices, centre - Vector3.one * .5f, centre + Vector3.one * .5f);
                scene.targets.Add(new VisibilityTarget
                {
                    name = name, path = name, triangles = triangles, triangleCount = triangles.Length / 3,
                    bounds = new Bounds(centre, Vector3.one), renderers = new Renderer[0], vertexStart = first, vertexEnd = vertices.Count,
                });
            }
            Crate("closed room", new Vector3(5f, .5f, 5f));
            Crate("room with a window", new Vector3(23f, .5f, 5f));
            Crate("behind the wall", new Vector3(15f, .5f, 13.2f));
            Crate("in the open", new Vector3(8f, .5f, 22f));
            scene.vertices = vertices.ToArray();
            scene.occluders = occluders.ToArray();
            var settings = new VisibilitySettings { maxDistance = 100f };

            var fine = VisibilityScene.GridOnTriangles(walkVertices, walkIndices, 1f, 100000);
            var denser = VisibilityPlaces.Place(walkVertices, walkIndices, Denser(4f, 1f));
            var (fineResults, fineRays, fineMs) = Judge(scene, fine, null, 1f, settings);
            var (denserResults, denserRays, denserMs) = Judge(scene, denser.places, denser.floor, 1f, settings);

            TestContext.Out.WriteLine($"1 m grid: {fine.Length} places, {fineRays:N0} rays, {fineMs} ms; denser at edges: {denser.places.Length} places, " +
                $"{denserRays:N0} rays, {denserMs} ms.");
            Assert.Less(denser.places.Length, fine.Length / 2);
            for (int i = 0; i < fineResults.Count; i++)
            {
                TestContext.Out.WriteLine($"{fineResults[i].target.name}: {fineResults[i].state} {fineResults[i].seen}/{fineResults[i].samples}, " +
                    $"denser {denserResults[i].state} {denserResults[i].seen}/{denserResults[i].samples}");
                // Never seen is the finding; the share seen of a seen object may differ by a point or two.
                Assert.AreEqual(fineResults[i].state == VisibilityState.Hidden, denserResults[i].state == VisibilityState.Hidden, fineResults[i].target.name);
            }
            Assert.AreEqual(VisibilityState.Hidden, denserResults[0].state);
            Assert.AreNotEqual(VisibilityState.Hidden, denserResults[1].state);
            Assert.AreEqual(VisibilityState.Visible, denserResults[3].state);
        }

        private static (List<VisibilityResult>, long, long) Judge(VisibilityScene scene, Vector3[] ground, Vector3[] floor, float floorSpacing,
            VisibilitySettings settings)
        {
            scene.ground = ground;
            scene.floor = floor;
            scene.floorSpacing = floorSpacing;
            scene.spacingUsed = floorSpacing;
            var progress = new VisibilityProgress();
            var clock = Stopwatch.StartNew();
            var results = VisibilityAnalysis.Run(scene, settings, progress, CancellationToken.None);
            return (results, progress.rays, clock.ElapsedMilliseconds);
        }
    }
}
