using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    // The second pass lays a room out on the probes round it instead of on the whole level's (ProbeSurround): the same probes
    // come out, whatever the layout adds and takes out. The tetrahedra are the test's own, exact for probes in no regular
    // order, so the two are told apart by the probes left out and by nothing else.
    public sealed class ProbeSurroundTests
    {
        private static readonly Matrix4x4[] Worlds =
        {
            Matrix4x4.identity,
            Matrix4x4.TRS(new Vector3(10f, 1f, -5f), Quaternion.Euler(0f, 37f, 0f), Vector3.one),
        };

        // around: the level's probes stand on every side of the room, or on one side only, so that it reaches out of their hull.
        [Test]
        public void ARoomRefinedOnTheProbesRoundItIsTheOneRefinedOnTheWholeSet([ValueSource(nameof(Worlds))] Matrix4x4 world, [Values] bool around)
        {
            var scene = ProbeTestGeometry.Rooms(world);
            var geometry = scene.Build();
            var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None);
            var level = Level(scene, space, around);

            var (whole, wholeReport, _) = Refined(space, geometry, scene, level, int.MaxValue);
            var (near, nearReport, sizes) = Refined(space, geometry, scene, level, 1);

            Assert.AreEqual(level.Count, sizes[0], "the whole set once");
            Assert.Less(sizes.Skip(1).Max(), level.Count * 2 / 3, "then the probes round the room alone");
            CollectionAssert.AreEqual(whole.Select(Said), near.Select(Said));
            Assert.AreNotEqual(level.Count, whole.Count, "the layout changed the room");
            Assert.AreEqual((wholeReport.Outside, wholeReport.Leaking, wholeReport.Thinned, wholeReport.Optimized, wholeReport.AddedCoverage, wholeReport.AddedIsolation, wholeReport.Context),
                (nearReport.Outside, nearReport.Leaking, nearReport.Thinned, nearReport.Optimized, nearReport.AddedCoverage, nearReport.AddedIsolation, nearReport.Context));
            for (int i = 0; i < wholeReport.Points.Count; i++)
            {
                Assert.AreEqual(wholeReport.Points[i].inside, nearReport.Points[i].inside);
                Assert.AreEqual(wholeReport.Points[i].leak, nearReport.Points[i].leak, 1e-3f);
            }
        }

        [Test]
        public void UnityRoomLayoutComparison([ValueSource(nameof(Worlds))] Matrix4x4 world, [Values] bool around)
        {
            var scene = ProbeTestGeometry.Rooms(world);
            var geometry = scene.Build();
            var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None);
            var level = Level(scene, space, around);
            var (global, globalReport, globalSizes) = Refined(space, geometry, scene, level, int.MaxValue, UnityEditor.Lightmapping.Tetrahedralize);
            var (local, localReport, localSizes) = Refined(space, geometry, scene, level, 1, UnityEditor.Lightmapping.Tetrahedralize);
            // Both layouts are judged on their complete final set. Alternative diagonals of cospherical points are allowed.
            var settings = new ProbeLayoutSettings();
            var globalFinal = ProbeLayout.MeasureAt(globalReport.Points, geometry, scene.Sources, globalReport.DoorLeaves,
                ProbeLayout.Prepare(global, settings, UnityEditor.Lightmapping.Tetrahedralize), settings);
            var localFinal = ProbeLayout.MeasureAt(globalReport.Points, geometry, scene.Sources, globalReport.DoorLeaves,
                ProbeLayout.Prepare(local, settings, UnityEditor.Lightmapping.Tetrahedralize), settings);
            TestContext.WriteLine($"Unity {Application.unityVersion}; around={around}; world={world}; "
                + $"global probes={global.Count}, outside={globalFinal.Outside}, leaking={globalFinal.Leaking}, tetra calls={globalSizes.Count}; "
                + $"local probes={local.Count}, outside={localFinal.Outside}, leaking={localFinal.Leaking}, tetra calls={localSizes.Count}; "
                + $"same layout={global.Select(Said).SequenceEqual(local.Select(Said))}");
            Assert.LessOrEqual(localFinal.Outside, globalFinal.Outside, "global final coverage must not regress");
            Assert.LessOrEqual(localFinal.Leaking, globalFinal.Leaking, "global final isolation must not regress");
        }

        // The rule itself: probes put into the box and taken out of it again and again, and every place of the box stands in the
        // same tetrahedron of the probes round it as of all of them, or in none of both.
        [Test]
        public void WhateverChangesInTheBoxItsPlacesStandInTheSameTetrahedra([Values(0f, 9f, 14f)] float along, [Values(1, 2, 3, 4)] int seed)
            => CheckChanges(along, seed, Exact);

        [Test]
        public void UnityLocalAndGlobalTetrahedraAgreeAwayFromFaces([Values(0f, 9f, 14f)] float along, [Values(1, 2)] int seed)
            => CheckChanges(along, seed, UnityEditor.Lightmapping.Tetrahedralize);

        private static void CheckChanges(float along, int seed, ProbeLayout.Tetrahedralizer tetrahedralize)
        {
            var random = new System.Random(seed);
            float Next(float from, float to) => from + (float)random.NextDouble() * (to - from);
            // A level of two storeys, 20 m each way, and a box in its middle, at its edge or half out of it.
            var grid = new ProbeVoxelGrid(new Bounds(Vector3.zero, Vector3.one), Quaternion.Euler(0f, 30f, 0f), .5f, 1000);
            var box = new Bounds(new Vector3(along, 0f, 1f), new Vector3(5f, 7f, 4f));
            Vector3 InBox() => grid.ToWorldDirection(box.min + Vector3.Scale(box.size, new Vector3(Next(0f, 1f), Next(0f, 1f), Next(0f, 1f))));
            var whole = Enumerable.Range(0, 160).Select(_ => Probe(grid.ToWorldDirection(new Vector3(Next(-10f, 10f), Next(-3f, 3f), Next(-10f, 10f))), "Level", ProbeCandidatePurpose.Corner)).ToList();
            var near = ProbeSurround.Of(ProbeLayout.Hull.Build(whole, tetrahedralize), whole, grid, box);
            var part = whole.Where(near.Contains).ToList();
            Assert.Less(part.Count, whole.Count);

            for (int change = 0; change < 24; change++)
            {
                var own = part.Where(probe => box.Contains(grid.ToLocal(probe.position))).ToList();
                if (own.Count > 0 && random.Next(2) == 0)
                {
                    var gone = own[random.Next(own.Count)];
                    whole.Remove(gone);
                    part.Remove(gone);
                }
                else
                {
                    var put = Probe(InBox(), "Room", ProbeCandidatePurpose.Corner);
                    whole.Add(put);
                    part.Add(put);
                }
                var all = ProbeLayout.Hull.Build(whole, tetrahedralize);
                var few = ProbeLayout.Hull.Build(part, tetrahedralize);
                for (int i = 0; i < 100; i++)
                {
                    var place = InBox();
                    int one = all.Find(place, out var weights), other = few.Find(place, out _);
                    // On a face two tetrahedra hold it, and the first in the list answers.
                    if (one >= 0 && Mathf.Min(Mathf.Min(weights.x, weights.y), Mathf.Min(weights.z, weights.w)) < 1e-3f)
                        continue;
                    Assert.AreEqual(one >= 0, other >= 0, $"change {change}: {place:F3} inside");
                    if (one >= 0)
                        CollectionAssert.AreEquivalent(all.Vertices[one], few.Vertices[other], $"change {change}: {place:F3}");
                }
            }
        }

        // Four probes of one height on one circle, as in any square room: the hundredth of a millimetre they are off by decides
        // whether the sphere through them bulges up to the box or down away from it. Their tetrahedron counts either way.
        [Test]
        public void AFlatTetrahedronCountsWhicheverWayItsSphereBulges([Values(1e-5f, -1e-5f)] float off)
        {
            var grid = new ProbeVoxelGrid(new Bounds(Vector3.zero, Vector3.one), Quaternion.identity, .5f, 1000);
            var box = new Bounds(new Vector3(0f, 4.5f, 0f), Vector3.one);
            var flat = new[] { new Vector3(5f, 0f, 0f), new Vector3(0f, 0f, 5f), new Vector3(-5f, 0f, 0f), new Vector3(0f, 1e-5f, -5f - off) };
            // One round the whole box, so that no place of it is outside the probes.
            var round = new[] { new Vector3(-60f, -20f, -60f), new Vector3(60f, -20f, -60f), new Vector3(0f, -20f, 80f), new Vector3(0f, 90f, 0f) };
            var probes = flat.Concat(round).Select(position => Probe(position, "Level", ProbeCandidatePurpose.Corner)).ToList();
            var hull = ProbeLayout.Hull.Build(probes, Enumerable.Range(0, 8).ToArray(), flat.Concat(round).ToArray());

            CollectionAssert.IsSubsetOf(probes.Take(4), ProbeSurround.Of(hull, probes, grid, box));
        }

        private static void Exact(Vector3[] positions, out int[] indices, out Vector3[] corners)
        {
            indices = Delaunay(positions);
            corners = positions;
        }

        private static string Said(ProbeCandidate probe) => $"{probe.zone} {probe.purpose} {probe.position:F5}";

        private static (List<ProbeCandidate> probes, ProbeLayoutReport report, List<int> sizes) Refined(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry,
            ProbeTestGeometry scene, List<ProbeCandidate> level, int surroundFrom, ProbeLayout.Tetrahedralizer tetrahedralize = null)
        {
            var probes = new List<ProbeCandidate>(level);
            var report = new ProbeLayoutReport();
            var sizes = new List<int>();
            var room = ProbeLayout.ReadRoom(space, geometry, scene.Sources, new ProbeLayoutSettings { SurroundFrom = surroundFrom });
            foreach (string _ in ProbeAssembly.RefineRoom("Area_A", room, probes, new ProbeCandidateSettings(), (Vector3[] positions, out int[] indices, out Vector3[] corners) =>
                     {
                         sizes.Add(positions.Length);
                         (tetrahedralize ?? Exact)(positions, out indices, out corners);
                     }, report))
            {
                // The steps do the work as they are enumerated.
            }
            return (probes, report, sizes);
        }

        // The room's own probes as its calculation leaves them, a few the layout may take out, and a level of others.
        private static List<ProbeCandidate> Level(ProbeTestGeometry scene, ProbeSpaceAnalysis space, bool around)
        {
            var random = new System.Random(5);
            float Next(float from, float to) => from + (float)random.NextDouble() * (to - from);
            var level = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None)
                .Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).ToList();
            foreach (var probe in level)
                probe.pair = -1;
            for (int i = 0; i < 12; i++)
                level.Add(Probe(scene.At(new Vector3(Next(.4f, 3.6f), Next(.4f, 2.3f), Next(.4f, 2.6f))), "Area_A", ProbeCandidatePurpose.Coverage));
            for (int i = 0; i < 260; i++)
            {
                var place = new Vector3(Next(around ? -20f : 8f, 28f), Next(-6f, 9f), Next(-20f, 20f));
                if (place.x < -1f || place.x > 9f || Mathf.Abs(place.z - 1.5f) > 3f || place.y < -1f || place.y > 4f)
                    level.Add(Probe(scene.At(place), "Area_Far", ProbeCandidatePurpose.CornerLow));
            }
            return level;
        }

        private static ProbeCandidate Probe(Vector3 position, string zone, ProbeCandidatePurpose purpose) =>
            new ProbeCandidate { position = position, found = position, zone = zone, purpose = purpose, status = ProbeCandidateStatus.Accepted };

        // The Delaunay tetrahedra of points in general position, a point put in at a time (Bowyer-Watson) from one large
        // tetrahedron, the same for every set.
        private static int[] Delaunay(Vector3[] points)
        {
            const double far = 1e5;
            int n = points.Length;
            var at = points.Select(point => (x: (double)point.x, y: (double)point.y, z: (double)point.z))
                .Concat(new[] { (-far, -far, -far), (far, far, -far), (far, -far, far), (-far, far, far) }).ToArray();
            var tetrahedra = new List<Sphere> { new Sphere(at, n, n + 1, n + 2, n + 3) };
            var faces = new Dictionary<(int, int, int), (int, int, int)>();
            for (int p = 0; p < n; p++)
            {
                faces.Clear();
                for (int t = tetrahedra.Count - 1; t >= 0; t--)
                {
                    var hit = tetrahedra[t];
                    if (!hit.Holds(at[p]))
                        continue;
                    foreach (var face in hit.Faces())
                    {
                        var key = Sorted(face);
                        if (!faces.Remove(key))
                            faces.Add(key, face);
                    }
                    tetrahedra[t] = tetrahedra[tetrahedra.Count - 1];
                    tetrahedra.RemoveAt(tetrahedra.Count - 1);
                }
                foreach (var (a, b, c) in faces.Values)
                    tetrahedra.Add(new Sphere(at, a, b, c, p));
            }
            return tetrahedra.Where(tetrahedron => tetrahedron.Corners.All(corner => corner < n)).SelectMany(tetrahedron => tetrahedron.Corners).ToArray();
        }

        private static (int, int, int) Sorted((int a, int b, int c) face)
        {
            var corners = new[] { face.a, face.b, face.c };
            Array.Sort(corners);
            return (corners[0], corners[1], corners[2]);
        }

        // Four points and the sphere through them.
        private readonly struct Sphere
        {
            public Sphere((double x, double y, double z)[] at, int a, int b, int c, int d)
            {
                Corners = new[] { a, b, c, d };
                var o = at[d];
                var (u, v, w) = (Less(at[a], o), Less(at[b], o), Less(at[c], o));
                var (vw, wu, uv) = (Cross(v, w), Cross(w, u), Cross(u, v));
                double twice = 2 * Dot(u, vw), uu = Dot(u, u), vv = Dot(v, v), ww = Dot(w, w);
                var middle = (x: (uu * vw.x + vv * wu.x + ww * uv.x) / twice, y: (uu * vw.y + vv * wu.y + ww * uv.y) / twice, z: (uu * vw.z + vv * wu.z + ww * uv.z) / twice);
                _centre = (o.x + middle.x, o.y + middle.y, o.z + middle.z);
                _squared = Dot(middle, middle);
            }

            public int[] Corners { get; }
            private readonly (double x, double y, double z) _centre;
            private readonly double _squared;

            public bool Holds((double x, double y, double z) point)
            {
                var from = Less(point, _centre);
                return Dot(from, from) < _squared;
            }

            public IEnumerable<(int, int, int)> Faces()
            {
                yield return (Corners[0], Corners[1], Corners[2]);
                yield return (Corners[0], Corners[1], Corners[3]);
                yield return (Corners[0], Corners[2], Corners[3]);
                yield return (Corners[1], Corners[2], Corners[3]);
            }

            private static (double x, double y, double z) Less((double x, double y, double z) a, (double x, double y, double z) b) => (a.x - b.x, a.y - b.y, a.z - b.z);

            private static double Dot((double x, double y, double z) a, (double x, double y, double z) b) => a.x * b.x + a.y * b.y + a.z * b.z;

            private static (double x, double y, double z) Cross((double x, double y, double z) a, (double x, double y, double z) b) =>
                (a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);
        }
    }
}
