using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeLayoutTests
    {
        private static readonly Matrix4x4[] Worlds =
        {
            Matrix4x4.identity,
            Matrix4x4.TRS(new Vector3(10f, 1f, -5f), Quaternion.Euler(0f, 37f, 0f), Vector3.one),
        };

        [TestCaseSource(nameof(Worlds))]
        public void SupportsSurviveLayoutAndOnlyEdgeMiddlesMerge(Matrix4x4 world)
        {
            var (scene, space, candidates, geometry) = Generate(world, "Area_A");
            var supports = Accepted(candidates).Where(candidate => candidate.zone == "Area_A" && candidate.purpose != ProbeCandidatePurpose.FurnitureEdge).ToList();
            var settings = new ProbeLayoutSettings();
            var report = ProbeLayout.Run(space, geometry, scene.Sources, candidates, new ProbeCandidateSettings(), settings, Lightmapping.Tetrahedralize);

            // spec §8: no needed support goes — corners, openings, protrusions, furniture corners. Only the final optimisation may
            // take one, and a support only where another at least as important marks the same spot.
            Assert.IsNotEmpty(supports);
            var lost = supports.Where(candidate => candidate.status != ProbeCandidateStatus.Accepted).ToList();
            Assert.IsTrue(lost.All(candidate => candidate.check.StartsWith("Optimisation")), string.Join("\n", lost.Select(candidate => $"{candidate.purpose}: {candidate.check}")));
            Assert.IsTrue(lost.Where(candidate => candidate.check.StartsWith("Optimisation: the same place")).All(candidate => candidates.Any(other =>
                other != candidate && other.status == ProbeCandidateStatus.Accepted && (other.position - candidate.position).magnitude < settings.ClusterRadius)),
                "every support taken for marking the same spot has a kept one near it");
            // Only the selected zone and the far side of its openings are the result; the neighbour's own probes are context.
            Assert.IsTrue(Accepted(candidates).All(candidate => candidate.zone == "Area_A" || candidates[candidate.pair].zone == "Area_A"));
            Assert.AreEqual(report.Context, candidates.Count(candidate => candidate.status == ProbeCandidateStatus.Context));

            var kept = Accepted(candidates).Where(candidate => !Added(candidate)).ToList();
            for (int i = 0; i < kept.Count; i++)
            for (int j = i + 1; j < kept.Count; j++)
            {
                var delta = kept[i].position - kept[j].position;
                bool compatible = kept[i].zone == kept[j].zone && Mathf.Abs(delta.y) <= settings.MergeHeightBand
                    && new Vector2(delta.x, delta.z).magnitude <= settings.MergeRadius && geometry.Visible(kept[i].position, kept[j].position);
                Assert.IsFalse(compatible && kept[j].purpose == ProbeCandidatePurpose.FurnitureEdge, $"{kept[i].reason} / {kept[j].reason}");
            }
        }

        // The user: probes must not stand in rows. Five furniture floor corners in a row along a flat wall (a stand-in for what
        // lines up along walls): the optimisation keeps the ends and whatever the light needs, not every one.
        [TestCaseSource(nameof(Worlds))]
        public void RowAlongAFlatWallIsOptimisedAway(Matrix4x4 world)
        {
            var (scene, space, candidates, geometry) = Generate(world, "Area_A");
            var row = Enumerable.Range(0, 5).Select(i => new ProbeCandidate
            {
                position = scene.At(new Vector3(.6f + i * .5f, 1.2f, .15f)), found = scene.At(new Vector3(.6f + i * .5f, 1.2f, .15f)), zone = "Area_A",
                purpose = ProbeCandidatePurpose.FurnitureLow, status = ProbeCandidateStatus.Accepted, reason = "test row",
            }).ToList();
            candidates.AddRange(row);
            var report = ProbeLayout.Run(space, geometry, scene.Sources, candidates, new ProbeCandidateSettings(), new ProbeLayoutSettings(), Lightmapping.Tetrahedralize);

            Assert.LessOrEqual(row.Count(probe => probe.status == ProbeCandidateStatus.Accepted), 2,
                string.Join("\n", row.Select(probe => $"{probe.status} {probe.check}")));
            Assert.GreaterOrEqual(report.Optimized, 3);
            Assert.IsTrue(row.Where(probe => probe.status == ProbeCandidateStatus.Rejected).All(probe => probe.check.StartsWith("Optimisation")));
        }

        [TestCaseSource(nameof(Worlds))]
        public void UsePointsAreCoveredAndIsolatedAfterLayout(Matrix4x4 world)
        {
            var (scene, space, candidates, geometry) = Generate(world, "Area_A", "Area_B");
            var settings = new ProbeLayoutSettings();
            var report = ProbeLayout.Run(space, geometry, scene.Sources, candidates, new ProbeCandidateSettings(), settings, Lightmapping.Tetrahedralize);

            Assert.Greater(report.Points.Count, 0);
            Assert.AreEqual(0, report.Outside, string.Join("\n", report.Notes));
            Assert.LessOrEqual(report.MaxLeak, settings.LeakThreshold, $"{report.Leaking} use points leak; " + string.Join("\n", report.Notes));
        }

        // Sasha, 2026-12-18: probes on a stairwell's steps, the check's isolation columns for leaks of 0.15 to 0.3 under the
        // flight above. Past the structure placement the room's check meets only a heavy leak: the rest is measured, reported
        // and left to the blend.
        [TestCaseSource(nameof(Worlds))]
        public void ALeakUnderTheFixThresholdGetsNoIsolationProbes(Matrix4x4 world)
        {
            var (scene, space, candidates, geometry) = Generate(world, "Area_A", "Area_B");
            var settings = new ProbeLayoutSettings { FixLeak = 2f };
            var report = ProbeLayout.Run(space, geometry, scene.Sources, candidates, new ProbeCandidateSettings(), settings, Lightmapping.Tetrahedralize);

            Assert.IsFalse(candidates.Any(candidate => candidate.purpose == ProbeCandidatePurpose.Isolation), string.Join("\n", report.Notes));
            Assert.AreEqual(0, report.AddedIsolation);
        }

        // The threshold itself at the structure placement's settings: a light leak (.2, as under the stair's flight) is left
        // to the blend, a heavy one (.3, past a quarter of the light) is fixed, coverage always is; the old way fixes both leaks.
        [Test]
        public void TheStructuresCheckFixesOnlyHeavyLeaks()
        {
            var structure = new ProbeRunSettings { StructurePlacement = true }.Layout();
            Assert.IsFalse(structure.Fixes(true, .2f));
            Assert.IsTrue(structure.Fixes(true, .3f));
            Assert.IsTrue(structure.Fixes(true, .6f));
            Assert.IsTrue(structure.Fixes(false, 0f));
            var old = new ProbeRunSettings().Layout();
            Assert.IsTrue(old.Fixes(true, .2f) && old.Fixes(true, .6f));
            Assert.IsFalse(old.Fixes(true, .05f));
        }

        [Test]
        public void BarycentricWeightsSumToOneInside()
        {
            var tetrahedron = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward };
            Assert.IsTrue(ProbeLayout.Barycentric(tetrahedron, new Vector3(.2f, .2f, .2f), out var weights));
            Assert.AreEqual(1f, weights.x + weights.y + weights.z + weights.w, 1e-5f);
            Assert.IsFalse(ProbeLayout.Barycentric(tetrahedron, new Vector3(1f, 1f, 1f), out _));
        }

        private static bool Added(ProbeCandidate candidate) =>
            candidate.purpose == ProbeCandidatePurpose.Coverage || candidate.purpose == ProbeCandidatePurpose.Isolation;

        private static IEnumerable<ProbeCandidate> Accepted(List<ProbeCandidate> candidates) =>
            candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted);

        private static (ProbeTestGeometry scene, ProbeSpaceAnalysis space, List<ProbeCandidate> candidates, ProbeGeometryIndex geometry) Generate(Matrix4x4 world, params string[] zones)
        {
            var scene = ProbeTestGeometry.Rooms(world);
            var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, zones, scene.WorldBounds(.3f), ProbeSpaceSettings.Prone(), CancellationToken.None);
            var candidates = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None, out var geometry);
            return (scene, space, candidates, geometry);
        }

        [Test]
        public void ClearGlassSeparatesNoLight()
        {
            var glass = new ProbeGeometrySource { kind = ProbeGeometryClass.Glass };
            var wall = new ProbeGeometrySource { kind = ProbeGeometryClass.Architecture };
            var sofa = new ProbeGeometrySource { kind = ProbeGeometryClass.Furniture };
            var isolating = new ProbeLayoutSettings();
            var clear = new ProbeLayoutSettings { GlassIsolates = false };
            Assert.IsTrue(ProbeLayout.Separates(glass, isolating));
            Assert.IsFalse(ProbeLayout.Separates(glass, clear));
            Assert.IsTrue(ProbeLayout.Separates(wall, clear));
            Assert.IsFalse(ProbeLayout.Separates(sofa, isolating));
        }
    }
}
