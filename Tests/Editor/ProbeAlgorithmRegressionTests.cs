using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    public sealed class ProbeAlgorithmRegressionTests
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        private static object Call(Type type, string name, params object[] args) => type.GetMethod(name, Flags).Invoke(null, args);
        private static ProbeGeometryIndex EmptyGeometry() => new ProbeGeometryIndex(Array.Empty<ProbeTriangle>(), CancellationToken.None);

        [Test]
        public void A1_SeparateOpenDoorDoesNotRemoveClosedLeafBarrier()
        {
            var (model, space, leaf) = TwoOpenings();
            Assert.That(space.Portals, Has.Count.EqualTo(1));
            Assert.That(space.ShellPortals, Has.Count.EqualTo(2));
            var barrier = ProbeLayout.BarrierOf(space, model.Sources, new ProbeLayoutSettings(), out var doorLeaves).Accepts;
            Assert.That(barrier(leaf), Is.True, "The other doorway does not open this leaf.");
            CollectionAssert.Contains(doorLeaves, "ClosedLeaf");
        }

        // Level_Plan 2026-12-22: a hill, the asphalt, curbs and benches were taken as door leaves, so walls for the light,
        // because their box touched an opening closed for the player. A leaf stands round the opening's middle and fits it.
        [Test]
        public void A1_AnObjectWhoseBoxOnlyTouchesAClosedOpeningIsNoLeaf()
        {
            var model = new ProbeTestGeometry(Matrix4x4.identity);
            int ground = model.Source("A", false, "Asphalt", 4f, .25f);
            model.Box(new Vector3(1, -.3f, 3), new Vector3(5, -.05f, 6), ground);
            int bench = model.Source("A", false, "Bench", 1.5f, .5f);
            model.Box(new Vector3(2.5f, 0, 4.6f), new Vector3(2.9f, .5f, 6.1f), bench);
            var (_, space, leaf) = TwoOpenings(model);
            var barrier = ProbeLayout.BarrierOf(space, model.Sources, new ProbeLayoutSettings(), out var doorLeaves).Accepts;
            Assert.That(barrier(leaf), Is.True, "The leaf across the closed opening still closes it.");
            Assert.That(barrier(ground), Is.False, "The ground under the opening is no leaf.");
            Assert.That(barrier(bench), Is.False, "A bench beside the opening is no leaf.");
            CollectionAssert.AreEquivalent(new[] { "ClosedLeaf" }, doorLeaves);
        }

        [Test]
        public void A1_SeparateOpenDoorDoesNotHideClosedOpeningFromCandidateGeneration()
        {
            var (model, space, _) = TwoOpenings();
            var probes = new List<ProbeCandidate>();
            Call(typeof(ProbeCandidateGenerator), "AddPortalPairs", space, model.Build(), model.Sources, new ProbeCandidateSettings(), probes,
                new HashSet<(string group, Vector3 center)>(), new ProbeGroupSpans(model.Triangles, model.Sources), CancellationToken.None);
            Assert.That(probes.Any(p => p.status == ProbeCandidateStatus.Rejected && p.reason.Contains("ClosedLeaf")), Is.True);
            Assert.That(probes.Any(p => p.status == ProbeCandidateStatus.Accepted && p.position.z > 3.5f), Is.False, "Closed leaf gets no pairs.");
            Assert.That(probes.Any(p => p.status == ProbeCandidateStatus.Accepted && p.position.z < 2.5f), Is.True, "Open door keeps its pairs.");
        }

        // The real scene's corners: one physical corner found as two clusters 0.45 m apart (a threshold, a trim), an other end
        // 0.27 m from the voxels' end, a corner 0.4 m from the jamb of a door in it. One room, one end: one probe; the other end,
        // another room and a corner a metre on stay.
        [Test]
        public void OneCornerOfARoomIsOneVerticalOfProbes()
        {
            ProbeCandidate At(float x, float y, float z, ProbeCandidatePurpose purpose, string zone = "A") =>
                new ProbeCandidate { position = new Vector3(x, y, z), found = new Vector3(x, y, z), zone = zone, purpose = purpose, status = ProbeCandidateStatus.Accepted };
            var probes = new List<ProbeCandidate>
            {
                At(5f, .15f, 5f, ProbeCandidatePurpose.PortalLow),
                At(0f, .15f, 0f, ProbeCandidatePurpose.CornerLow),
                At(.45f, .3f, 0f, ProbeCandidatePurpose.CornerLow),
                At(0f, 2.55f, 0f, ProbeCandidatePurpose.CornerHigh),
                At(0f, 2.55f, .27f, ProbeCandidatePurpose.CornerHigh),
                At(5.4f, .15f, 5f, ProbeCandidatePurpose.CornerLow),
                At(.3f, .15f, 0f, ProbeCandidatePurpose.CornerLow, "B"),
                At(1.2f, .15f, 0f, ProbeCandidatePurpose.CornerLow),
            };
            ProbeCandidateGenerator.JoinCorners(EmptyGeometry(), probes, new ProbeCandidateSettings(), new ProbeSourceFilter(_ => true));
            CollectionAssert.AreEqual(new[] { true, true, false, true, false, false, true, true },
                probes.Select(probe => probe.status == ProbeCandidateStatus.Accepted).ToArray(),
                string.Join("\n", probes.Select(probe => $"{probe.purpose} {probe.position} {probe.status} {probe.check}")));
            StringAssert.Contains("jamb", probes[5].check);
        }

        [TestCase((int)ProbeCandidateStatus.Ambiguous)]
        [TestCase((int)ProbeCandidateStatus.Context)]
        public void A2_NonAcceptedCandidateDoesNotRemoveAcceptedPortalPair(int blocker)
        {
            var probes = new List<ProbeCandidate> { Probe(Vector3.zero, "A", (ProbeCandidateStatus)blocker), Probe(Vector3.right * .1f), Probe(Vector3.right * 2, "B") };
            probes[1].pair = 2;
            probes[2].pair = 1;
            ProbeCandidateGenerator.ApplySpacing(EmptyGeometry(), probes, new ProbeCandidateSettings());
            Assert.That(probes[1].status, Is.EqualTo(ProbeCandidateStatus.Accepted));
            Assert.That(probes[2].status, Is.EqualTo(ProbeCandidateStatus.Accepted));
        }

        [TestCase((int)ProbeCandidateStatus.Ambiguous)]
        [TestCase((int)ProbeCandidateStatus.Context)]
        public void A2_NonAcceptedCandidateDoesNotOccupyDuplicatePosition(int blocker)
        {
            var probes = new List<ProbeCandidate> { Probe(Vector3.zero, "A", (ProbeCandidateStatus)blocker), Probe(Vector3.zero) };
            Call(typeof(ProbeCandidateGenerator), "MarkDuplicates", probes, new ProbeCandidateSettings());
            Assert.That(probes[1].status, Is.EqualTo(ProbeCandidateStatus.Accepted));
        }

        [Test]
        public void A3_RefinementKeepsOwnProbeReachableThroughAdjacentCell()
        {
            var space = EmptySpace(5, 4, 5);
            int cell = space.Grid.Index(2, 1, 2);
            space.State[cell] = 0;
            var probes = new List<ProbeCandidate> { Probe(space.Grid.Center(cell)) };
            var report = Refine(space, probes, new ProbeLayoutSettings { Iterations = 0, MaxAdded = 0 });
            Assert.That(report.Foreign, Is.Zero);
            Assert.That(probes, Has.Count.EqualTo(1));
        }

        [Test]
        public void A3_ReachableCellOfAnotherRoomDoesNotValidateOwnProbe()
        {
            var space = EmptySpace(5, 4, 5);
            int cell = space.Grid.Index(2, 1, 2);
            space.ReachZone[cell] = 1;
            var probes = new List<ProbeCandidate> { Probe(space.Grid.Center(cell)) };
            var report = Refine(space, probes, new ProbeLayoutSettings { Iterations = 0, MaxAdded = 0 });
            Assert.That(report.Foreign, Is.EqualTo(1));
            Assert.That(probes, Is.Empty);
        }

        [Test]
        public void A5_RefinementKeepsNewProbeWhoseCellBelongsToNeighbour()
        {
            var space = EmptySpace(5, 4, 5);
            space.State[space.Grid.Index(2, 1, 2)] |= (byte)ProbeCellStates.ReachableStanding;
            space.ReachZone[space.Grid.Index(2, 2, 2)] = 1;
            var probes = new List<ProbeCandidate>();
            var report = Refine(space, probes, new ProbeLayoutSettings { Iterations = 1, MaxAdded = 1, UseHeights = new[] { 1.5f }, UseSpacing = 1f });
            Assert.That(report.AddedCoverage, Is.EqualTo(1), "A use point of A must be repaired even over a B cell.");
            Assert.That(report.Iterations, Is.EqualTo(1), "The rounds made, also when none ended the checks early.");
            Assert.That(probes, Has.Count.EqualTo(1));
            Assert.That(probes[0].zone, Is.EqualTo("A"));
        }

        [TestCase(7, 3)]
        [TestCase(11, 4)]
        [TestCase(13, 8)]
        public void A6_EachLayerIsAssignedToTheSlabThatActuallyWritesIt(int height, int slabs)
        {
            var grid = new ProbeVoxelGrid(new Bounds(new Vector3(1, height / 2f, 1), new Vector3(2, height, 2)), 1f, 1000);
            for (int layer = 0; layer < height; layer++)
            {
                int owner = (int)Call(typeof(ProbeVoxelizer), "SlabOf", grid, slabs, layer);
                Assert.That(layer, Is.InRange(owner * height / slabs, (owner + 1) * height / slabs - 1), $"layer {layer}, slab {owner}");
            }
        }

        [Test]
        public void A6_RasterizationIsIdenticalAcrossSlabCounts()
        {
            var grid = new ProbeVoxelGrid(new Bounds(new Vector3(1, 6.5f, 1), new Vector3(2, 13, 2)), 1f, 1000);
            var triangles = Enumerable.Range(0, 14).Select(y => new ProbeTriangle(new Vector3(.2f, y, .2f), new Vector3(1.8f, y, .2f), new Vector3(.2f, y, 1.8f), Vector3.up, 0, true)).ToArray();
            var baseline = RasterWithSlabs(grid, triangles, 1);
            foreach (int slabs in new[] { 2, 3, 4, 8, 13 }) CollectionAssert.AreEqual(baseline, RasterWithSlabs(grid, triangles, slabs), $"slabs={slabs}");
        }

        // Only the cells a triangle's plane can pass are tested; the cells marked are those the box test takes over the whole
        // grid: on slanted, upright and level triangles, on slivers, far from the origin and in a turned grid.
        [TestCase(0f, 0f)]
        [TestCase(0f, 900f)]
        [TestCase(31f, 0f)]
        public void RasterizationMarksWhatTheBoxTestTakesOverTheWholeGrid(float turned, float away)
        {
            var random = new System.Random(487);
            float At(float size) => (float)(random.NextDouble() * 1.2 - .1) * size;
            Vector3 Corner() => new Vector3(At(4f) + away, At(3f), At(3.5f) - away);
            var rotation = Quaternion.Euler(0f, turned, 0f);
            var bounds = new Bounds(new Vector3(2f + away, 1.5f, 1.75f - away), new Vector3(4f, 3f, 3.5f));
            int marked = 0;
            for (int i = 0; i < 90; i++)
            {
                Vector3 a = Corner(), b = Corner(), c = Corner();
                switch (i % 6)
                {
                    case 1: c = a + (b - a) * .4f + Vector3.up * .002f; break;
                    case 2: c = Vector3.Lerp(a, b, .3f); break;
                    case 3: b.y = c.y = a.y; break;
                    case 4: b.x = a.x; c.x = a.x; break;
                    case 5: b.y = a.y; b.z = a.z; break;
                }
                var triangle = new ProbeTriangle(rotation * a, rotation * b, rotation * c, Vector3.up, 0, true);
                var grid = new ProbeVoxelGrid(bounds, rotation, .1f, 1000000);
                var mask = new byte[grid.Count];
                ProbeVoxelizer.RasterizeMask(grid, new[] { triangle }, mask, CancellationToken.None);

                Vector3 la = grid.ToLocal(triangle.a), lb = grid.ToLocal(triangle.b), lc = grid.ToLocal(triangle.c);
                for (int cell = 0; cell < grid.Count; cell++)
                {
                    grid.Coordinates(cell, out int x, out int y, out int z);
                    bool touched = ProbeVoxelizer.TriangleOverlapsBox(grid.LocalCenter(x, y, z), .05f + 1e-4f, la, lb, lc);
                    if (touched != (mask[cell] != 0))
                        Assert.Fail($"triangle {i}, cell {x} {y} {z}: the box test says {touched}");
                    if (touched)
                        marked++;
                }
            }
            Assert.Greater(marked, 10000, "the fixture has to cross the grid");
        }

        [Test]
        public void A7_ConvexMeshColliderUsesTransformedLocalBox()
        {
            Assert.That(SceneManager.GetActiveScene().path, Is.Empty);
            var go = new GameObject("ConvexColliderFixture");
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right * 2, Vector3.up * 3, Vector3.forward * 4 }, triangles = new[] { 0, 2, 1, 0, 1, 3, 0, 3, 2, 1, 2, 3 } };
            try
            {
                mesh.RecalculateBounds();
                go.transform.SetPositionAndRotation(new Vector3(12, 0, 8), Quaternion.Euler(0, 37, 0));
                var collider = go.AddComponent<MeshCollider>();
                collider.sharedMesh = mesh;
                collider.convex = true;
                var capture = ProbeColliderCapture.Capture(go.scene, new Bounds(go.transform.position, Vector3.one * 30), null, go.layer);
                var expected = new List<ProbeTriangle>();
                ProbeColliderCapture.AddBox(expected, mesh.bounds.center, mesh.bounds.size, go.transform.localToWorldMatrix);
                Assert.That(capture.Triangles, Has.Length.EqualTo(12));
                CollectionAssert.AreEquivalent(expected.SelectMany(t => new[] { t.a, t.b, t.c }), capture.Triangles.SelectMany(t => new[] { t.a, t.b, t.c }));
            }
            finally { Object.DestroyImmediate(go); Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void A8_FloorAndCeilingRejectArchitectureStartingCell()
        {
            var space = EmptySpace(3, 3, 3);
            int cell = space.Grid.Index(1, 1, 1);
            space.Grid.Solid[cell] = (byte)ProbeGeometryClass.Architecture;
            Assert.That(ProbeCandidateGenerator.LocalFloorAndCeiling(space, space.Grid.Center(cell), out _, out _), Is.False);
        }

        [Test]
        public void A9_ProtrusionClustersDoNotWrapAcrossOppositeGridEdges()
        {
            var space = EmptySpace(8, 3, 8);
            var shell = new bool[space.Grid.Count];
            typeof(ProbeSpaceAnalysis).GetProperty("Shell").SetValue(space, shell);
            for (int z = 0; z < 8; z++) for (int x = 0; x < 8; x++)
            {
                space.Grid.Solid[space.Grid.Index(x, 0, z)] = (byte)ProbeGeometryClass.Architecture;
                space.Grid.Solid[space.Grid.Index(x, 2, z)] = (byte)ProbeGeometryClass.Architecture;
                shell[space.Grid.Index(x, 1, z)] = (x <= 2 && z >= 2 && z <= 4) || (x >= 5 && z <= 2);
            }
            var probes = new List<ProbeCandidate>();
            Call(typeof(ProbeCandidateGenerator), "AddProtrusions", space, new ProbeCandidateSettings { ProtrusionRadius = 1, ConvexShare = .99f, SliceHeight = 1 }, probes, CancellationToken.None);
            Assert.That(probes, Has.Count.EqualTo(4), "Two distant patches each need low/high probes.");
        }

        private static ProbeSpaceAnalysis EmptySpace(int x, int y, int z)
        {
            var size = new Vector3(x, y, z);
            var grid = new ProbeVoxelGrid(new Bounds(size * .5f, size), 1f, 10000);
            var zones = new List<ProbeSpaceZone> { new ProbeSpaceZone { name = "A", selected = true, bounds = new Bounds(size * .5f, size) }, new ProbeSpaceZone { name = "B" } };
            var space = (ProbeSpaceAnalysis)Activator.CreateInstance(typeof(ProbeSpaceAnalysis), Flags, null, new object[] { grid, zones }, null);
            Array.Fill(space.State, (byte)(ProbeCellStates.Free | ProbeCellStates.Reachable));
            Array.Fill(space.ReachZone, (short)0);
            return space;
        }

        private static ProbeCandidate Probe(Vector3 point, string zone = "A", ProbeCandidateStatus status = ProbeCandidateStatus.Accepted) =>
            new ProbeCandidate { position = point, found = point, zone = zone, status = status, purpose = ProbeCandidatePurpose.PortalLow };

        private static ProbeLayoutReport Refine(ProbeSpaceAnalysis space, List<ProbeCandidate> probes, ProbeLayoutSettings settings)
        {
            var report = new ProbeLayoutReport();
            var room = ProbeLayout.ReadRoom(space, EmptyGeometry(), Array.Empty<ProbeGeometrySource>(), settings);
            foreach (string _ in ProbeAssembly.RefineRoom("A", room, probes, new ProbeCandidateSettings(), Lightmapping.Tetrahedralize, report))
            {
                // The steps do the work as they are enumerated.
            }
            return report;
        }

        private static bool[] RasterWithSlabs(ProbeVoxelGrid grid, ProbeTriangle[] triangles, int slabs)
        {
            // Exercise the production bucket boundaries and Cover implementation with explicit worker partition counts.
            var result = new bool[grid.Count];
            for (int slab = 0; slab < slabs; slab++) for (int i = 0; i < triangles.Length; i++)
            {
                int lo = Mathf.FloorToInt((triangles[i].Bounds.min.y - grid.Origin.y) / grid.CellSize) - 1;
                int hi = Mathf.FloorToInt((triangles[i].Bounds.max.y - grid.Origin.y) / grid.CellSize) + 1;
                int first = (int)Call(typeof(ProbeVoxelizer), "SlabOf", grid, slabs, lo), last = (int)Call(typeof(ProbeVoxelizer), "SlabOf", grid, slabs, hi);
                if (slab >= first && slab <= last)
                    Call(typeof(ProbeVoxelizer), "Cover", grid, i, triangles[i], slab * grid.SizeY / slabs, (slab + 1) * grid.SizeY / slabs - 1, (Action<int, int>)((_, cell) => result[cell] = true));
            }
            return result;
        }

        private static (ProbeTestGeometry model, ProbeSpaceAnalysis space, int leaf) TwoOpenings(ProbeTestGeometry model = null)
        {
            model ??= new ProbeTestGeometry(Matrix4x4.identity);
            int a = model.Source("A", true, "ShellA", 6, 3), b = model.Source("B", true, "ShellB", 6, 3);
            for (int side = 0; side < 2; side++)
            {
                float x = side * 3f; int source = side == 0 ? a : b;
                model.Box(new Vector3(x, -.2f, 0), new Vector3(x + 3, 0, 6), source);
                model.Box(new Vector3(x, 2.5f, 0), new Vector3(x + 3, 2.7f, 6), source);
                model.Box(new Vector3(x, 0, -.2f), new Vector3(x + 3, 2.5f, 0), source);
                model.Box(new Vector3(x, 0, 6), new Vector3(x + 3, 2.5f, 6.2f), source);
            }
            model.Box(new Vector3(-.2f, 0, 0), new Vector3(0, 2.5f, 6), a);
            model.Box(new Vector3(6, 0, 0), new Vector3(6.2f, 2.5f, 6), b);
            foreach (var span in new[] { (0f, 1f), (2f, 4f), (5f, 6f) }) model.Box(new Vector3(2.95f, 0, span.Item1), new Vector3(3.05f, 2.5f, span.Item2), a);
            foreach (float z in new[] { 1f, 4f }) model.Box(new Vector3(2.95f, 2.1f, z), new Vector3(3.05f, 2.5f, z + 1), a);
            int leaf = model.Source("A", false, "ClosedLeaf", 2.1f, .1f);
            model.Box(new Vector3(2.95f, 0, 4), new Vector3(3.05f, 2.1f, 5), leaf);
            var space = ProbeSpaceAnalysis.Run(model.Triangles, model.Sources, model.Triangles, new[] { "A", "B" }, model.WorldBounds(.3f), new ProbeSpaceSettings { CellSize = .1f }, CancellationToken.None);
            return (model, space, leaf);
        }
    }
}
