using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    [Category("ProbeStairAcceptance")]
    public sealed class ProbeOutlineStairAcceptanceTests
    {
        [TestCase(0, 1)]
        [TestCase(1, 1)]
        [TestCase(1, 2)]
        [TestCase(1, 3)]
        [TestCase(2, 3)]
        [TestCase(3, 4)]
        [TestCase(1, 8)]
        [TestCase(3, 7)]
        [TestCase(5, 13)]
        [TestCase(13, 17)]
        public void ALongStraightFlightHasOnlyItsFourEndCorners(int rise, int run)
        {
            const int length = 24;
            const int width = 4;
            AssertFlight(Flight(length, width, rise, run, 0), length, width, rise, run, 0, false);
        }

        // Sweep primitive slopes, every raster phase and both signs; exchange axes for angles above 45 degrees.
        // Keep the 0.3 m / 0.5 m production outline tolerance and assert actual end positions, not just a corner count.
        [TestCase(2, false)]
        [TestCase(3, true)]
        [TestCase(4, false)]
        [TestCase(7, true)]
        public void StraightFlightsAcrossAnglesAndGridPhases(int width, bool swap)
        {
            const int length = 32;
            for (int run = 1; run <= 19; run++)
                for (int rise = 0; rise <= run; rise++)
                {
                    if (Gcd(rise, run) != 1)
                        continue;
                    for (int phase = 0; phase < run; phase++)
                        foreach (int sign in new[] { -1, 1 })
                        {
                            var cells = Flight(length, width, rise * sign, run, phase);
                            if (swap)
                                cells = new HashSet<Vector2Int>(cells.Select(p => new Vector2Int(p.y - 53, p.x + 17)));
                            AssertFlight(cells, length, width, rise * sign, run, phase, swap);
                        }
                }
        }

        [TestCase(2, 3)]
        [TestCase(3, 4)]
        [TestCase(-7, 11)]
        public void LoopStartAndWindingDoNotChangeDiagonalEndPositions(int rise, int run)
        {
            var cells = Flight(32, 4, rise, run, 1);
            var loop = ProbeOutline.Loops(cells.Contains, cells).Single();
            var canonical = new HashSet<Vector2Int>(ProbeOutline.Destair(loop));
            for (int shift = 0; shift < loop.Count; shift++)
            {
                var rotated = loop.Skip(shift).Concat(loop.Take(shift)).ToList();
                CollectionAssert.AreEquivalent(canonical, ProbeOutline.Destair(rotated), "cyclic start " + shift);
                rotated.Reverse();
                CollectionAssert.AreEquivalent(canonical, ProbeOutline.Destair(rotated), "reversed " + shift);
                Assert.Less(ProbeOutline.Area(ProbeOutline.Simplify(ProbeOutline.Destair(rotated), .6f)), 0f);
            }
        }

        [Test]
        public void ANotchOneCellWideIsNotAStairStep()
        {
            var cells = Rectangle(0, 0, 8, 6);
            cells.Remove(new Vector2Int(4, 5));
            var loop = ProbeOutline.Loops(cells.Contains, cells).Single();
            var corners = ProbeOutline.Vertices(ProbeOutline.Simplify(ProbeOutline.Destair(loop), .3f), 30f, 1f);
            Assert.AreEqual(8, corners.Count);
            CollectionAssert.AreEquivalent(new[] { new Vector2(4, 5), new Vector2(5, 5) },
                corners.Where(c => c.turn < 0f).Select(c => c.point));
        }

        [Test]
        public void ARealNotchOnADiagonalIsNotFlattenedWithItsRasterSteps()
        {
            var cells = Flight(40, 5, 1, 3, 0);
            cells.Remove(new Vector2Int(16, 9));
            var loop = ProbeOutline.Loops(cells.Contains, cells).Single();
            var straightened = ProbeOutline.Destair(loop);
            Assert.Contains(new Vector2Int(16, 9), straightened, "The missing cell is a real concavity.");
            var corners = ProbeOutline.Vertices(ProbeOutline.Simplify(straightened, .3f), 30f, 1f);
            Assert.IsTrue(corners.Any(c => c.point == new Vector2(16, 9) && c.turn < 0f));
        }

        [Test]
        public void ARealMonotoneBendIsNotStraightenedAcrossItsLanding()
        {
            var cells = new HashSet<Vector2Int>();
            for (int x = 0; x < 48; x++)
            {
                int z = x < 24 ? x / 8 : 3 + x - 24;
                for (int dz = 0; dz < 6; dz++)
                    cells.Add(new Vector2Int(x, z + dz));
            }
            var corners = RoomCorners(ProbeOutline.Loops(cells.Contains, cells).Single());
            Assert.AreEqual(6, corners.Count, "Four flight ends plus two real bends.");
            Assert.IsTrue(corners.Any(c => Mathf.Abs(c.point.x - 24) <= 1 && c.turn > 30f), "outside bend");
            Assert.IsTrue(corners.Any(c => Mathf.Abs(c.point.x - 24) <= 1 && c.turn < -30f), "inside bend");
        }

        [Test]
        public void DiagonalHoleKeepsItsWindingAndFourConcaveCorners()
        {
            var room = Rectangle(0, 0, 36, 34);
            var hole = Flight(24, 4, 2, 3, 0);
            room.ExceptWith(hole.Select(p => new Vector2Int(p.x + 5, p.y + 4)));
            var loops = ProbeOutline.Loops(room.Contains, room);
            Assert.AreEqual(2, loops.Count);
            var corners = loops.Select(RoomCorners).ToList();
            var outer = corners.Single(c => c.All(v => !v.hole));
            var inner = corners.Single(c => c.All(v => v.hole));
            Assert.AreEqual(4, outer.Count);
            Assert.AreEqual(4, inner.Count);
            Assert.IsTrue(inner.All(c => c.turn < 0f));
            CollectionAssert.AreEquivalent(new[] { new Vector2(5, 4), new Vector2(5, 8),
                new Vector2(29, 19), new Vector2(29, 23) }, inner.Select(c => c.point));
        }

        [Test]
        public void AFreeStandingWallRetainsBothSlitEnds()
        {
            var yard = Rectangle(0, 0, 8, 8);
            bool Wall(Vector2Int a, Vector2Int b) => Mathf.Min(a.x, b.x) == 2 && Mathf.Max(a.x, b.x) == 3
                && a.y == b.y && a.y >= 2 && a.y <= 5;
            var loops = ProbeOutline.Loops(yard.Contains, Wall, yard);
            Assert.AreEqual(2, loops.Count);
            var ends = loops.SelectMany(l => ProbeOutline.Vertices(ProbeOutline.Simplify(ProbeOutline.Destair(l), .3f), 30f, 1f))
                .Where(v => v.point.x > 1f && v.point.x < 5f && v.point.y > 1f && v.point.y < 7f).ToList();
            Assert.AreEqual(2, ends.Count);
            Assert.IsTrue(ends.Any(v => v.point == new Vector2(3, 2) && v.inward.y < -.9f));
            Assert.IsTrue(ends.Any(v => v.point == new Vector2(3, 6) && v.inward.y > .9f));
        }

        [Test]
        public void AnIrregularTwoCellFlightDoesNotCrossItselfWhenStraightened()
        {
            // Reproduced by a deterministic stress sweep of narrow, irregular runs. Two independently valid
            // raster lines crossed one another near the four-cell widening without the topology guard.
            int[] bottom = { 0, -1, -1, -1, -1, -1, -1, 0, 0, 0, 1, 1, 1, 2, 2, 3, 3, 3, 3, 3, 4, 4, 4, 4, 4, 5, 5, 5 };
            var cells = new HashSet<Vector2Int>();
            for (int x = 0; x < bottom.Length; x++)
                for (int dz = 0; dz < (x == 0 ? 3 : x == 10 ? 4 : 2); dz++)
                    cells.Add(new Vector2Int(x, bottom[x] + dz));
            var loop = ProbeOutline.Loops(cells.Contains, cells).Single();
            var polygon = ProbeOutline.Destair(loop);
            Assert.IsFalse(HasCrossing(loop), "The input boundary is simple.");
            Assert.IsFalse(HasCrossing(polygon), "The digital lines must not introduce a self-crossing.");
            Assert.Greater(ProbeOutline.Area(polygon.Select(p => (Vector2)p).ToList()), 0f);
        }

        // Independent all-pairs segment intersection check for the small regression fixture.
        private static bool HasCrossing(IReadOnlyList<Vector2Int> p)
        {
            for (int i = 0; i < p.Count; i++)
                for (int j = i + 2; j < p.Count; j++)
                {
                    if (i == 0 && j == p.Count - 1)
                        continue;
                    var a = p[i];
                    var b = p[(i + 1) % p.Count];
                    var c = p[j];
                    var d = p[(j + 1) % p.Count];
                    if (Math.Max(a.x, b.x) < Math.Min(c.x, d.x) || Math.Max(c.x, d.x) < Math.Min(a.x, b.x)
                        || Math.Max(a.y, b.y) < Math.Min(c.y, d.y) || Math.Max(c.y, d.y) < Math.Min(a.y, b.y))
                        continue;
                    if (Side(a, b, c) * Side(a, b, d) <= 0 && Side(c, d, a) * Side(c, d, b) <= 0)
                        return true;
                }
            return false;
        }

        private static int Side(Vector2Int a, Vector2Int b, Vector2Int c)
            => Math.Sign((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x));

        // Perpendicular end caps, not just vertical column bands. Sample the real rectangle at cell centres.
        [TestCase(15f)]
        [TestCase(26.565f)]
        [TestCase(30f)]
        [TestCase(33.690f)]
        [TestCase(36.870f)]
        [TestCase(45f)]
        [TestCase(53.130f)]
        [TestCase(56.310f)]
        [TestCase(60f)]
        [TestCase(63.435f)]
        [TestCase(75f)]
        public void RotatedRectanglesHaveNoMidFlightCorners(float yaw) => AssertRotatedRectangle(yaw, true);

        [Test]
        public void RotatedRectanglesAcrossTheFullAngleSweepHaveNoMissingOrMidFlightCorners()
        {
            // A grid can leave two nearby turns at a short near-axis end cap. Unlike a spurious corner halfway
            // along a flight, these are within raster uncertainty of the same physical corner. Require every
            // physical corner and reject all remote vertices, but don't erase an ambiguous cap just to get four.
            for (int yaw = 1; yaw < 90; yaw++)
                AssertRotatedRectangle(yaw, false);
        }

        private static void AssertRotatedRectangle(float yaw, bool exactlyFour)
        {
            const int length = 20, width = 6;
            float angle = yaw * Mathf.Deg2Rad;
            var forward = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            var across = new Vector2(-forward.y, forward.x);
            foreach (float phase in new[] { 0f, .25f, .5f })
            {
                var origin = new Vector2(phase, phase);
                var cells = new HashSet<Vector2Int>();
                for (int x = -width - 1; x <= length + 1; x++)
                    for (int z = -1; z <= length + width + 1; z++)
                    {
                        var p = new Vector2(x + .5f, z + .5f) - origin;
                        float u = Vector2.Dot(p, forward), v = Vector2.Dot(p, across);
                        if (u >= 0f && u < length && v >= 0f && v < width)
                            cells.Add(new Vector2Int(x, z));
                    }
                var corners = RoomCorners(ProbeOutline.Loops(cells.Contains, cells).Single());
                var expected = new[] { origin, origin + forward * length, origin + across * width,
                    origin + forward * length + across * width };
                string detail = $"yaw {yaw}, phase {phase}: " + string.Join("; ", corners.Select(c => c.point));
                if (exactlyFour)
                    Assert.AreEqual(4, corners.Count, detail);
                else
                    Assert.That(corners.Count, Is.InRange(4, 5), detail);
                foreach (var end in expected)
                    Assert.IsTrue(corners.Any(c => Vector2.Distance(c.point, end) <= 1.5f), detail + " missing " + end);
                Assert.IsTrue(corners.All(c => expected.Any(end => Vector2.Distance(c.point, end) <= 1.5f)),
                    detail + " unexpected mid-flight corner");
                Assert.IsTrue(corners.All(c => c.turn > 0f), detail);
            }
        }

        private static List<ProbeOutline.Vertex> RoomCorners(List<Vector2Int> loop)
        {
            var settings = ProbeRoomStructure.Structure(0f);
            float cellSize = ProbeRoomStructure.Air().CellSize;
            return ProbeOutline.Vertices(ProbeOutline.Simplify(ProbeOutline.Destair(loop), settings.OutlineTolerance / cellSize),
                settings.MinTurn, settings.MinFace / cellSize);
        }

        private static HashSet<Vector2Int> Flight(int length, int width, int rise, int run, int phase)
        {
            var cells = new HashSet<Vector2Int>();
            for (int x = 0; x < length; x++)
            {
                int z = (int)Math.Floor((x * rise + phase) / (double)run);
                for (int dz = 0; dz < width; dz++)
                    cells.Add(new Vector2Int(x, z + dz));
            }
            return cells;
        }

        private static HashSet<Vector2Int> Rectangle(int x, int z, int length, int width)
        {
            var cells = new HashSet<Vector2Int>();
            for (int dx = 0; dx < length; dx++)
                for (int dz = 0; dz < width; dz++)
                    cells.Add(new Vector2Int(x + dx, z + dz));
            return cells;
        }

        private static int Gcd(int a, int b)
        {
            while (b != 0)
                (a, b) = (b, a % b);
            return a;
        }

        private static void AssertFlight(HashSet<Vector2Int> cells, int length, int width, int rise, int run, int phase, bool swap)
        {
            string detail = $"{rise}:{run}, phase {phase}, width {width}, swap {swap}";
            var loops = ProbeOutline.Loops(cells.Contains, cells);
            Assert.AreEqual(1, loops.Count, detail);
            var corners = RoomCorners(loops.Single());
            detail += ": " + string.Join("; ", corners.Select(c => c.point));
            int bottom = (int)Math.Floor(phase / (double)run);
            int top = (int)Math.Floor(((length - 1) * rise + phase) / (double)run);
            var expected = new[] { new Vector2(0, bottom), new Vector2(0, bottom + width),
                new Vector2(length, top), new Vector2(length, top + width) };
            if (swap)
                expected = expected.Select(p => new Vector2(p.y - 53, p.x + 17)).ToArray();
            Assert.AreEqual(4, corners.Count, detail);
            CollectionAssert.AreEquivalent(expected, corners.Select(c => c.point), detail);
            Assert.IsTrue(corners.All(c => c.turn > 0f), detail);
        }
    }
}
