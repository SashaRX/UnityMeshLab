using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeDraftChecksTests
    {
        private static readonly Matrix4x4[] Worlds =
        {
            Matrix4x4.identity,
            Matrix4x4.TRS(new Vector3(10f, 1f, -5f), Quaternion.Euler(0f, 37f, 0f), Vector3.one),
        };

        [Test]
        public void WithoutARunOnlyDuplicatesAreFound()
        {
            var positions = new[] { new Vector3(0f, 1f, 0f), new Vector3(0f, 1.005f, 0f), new Vector3(3f, 1f, 0f) };
            var issues = ProbeDraftChecks.Issues(positions, null, null);

            Assert.AreEqual(1, issues.Count);
            Assert.AreEqual(ProbeDraftIssueKind.Duplicate, issues[1].kind);
        }

        [TestCaseSource(nameof(Worlds))]
        public void EachProbeGetsItsOwnProblem(Matrix4x4 world)
        {
            var (scene, space, geometry) = Analyse(world);
            var positions = new[]
            {
                scene.At(new Vector3(2.8f, 1.2f, 1.6f)),   // the open middle of room A
                scene.At(new Vector3(3.5f, 1f, .55f)),     // inside the wardrobe
                scene.At(new Vector3(.02f, 1.2f, 1.5f)),   // 2 cm off the west wall
                scene.At(new Vector3(2f, 1f, -.35f)),      // behind the south wall, outside the building
            };
            var issues = ProbeDraftChecks.Issues(positions, space, geometry);

            Assert.IsFalse(issues.ContainsKey(0), issues.TryGetValue(0, out var free) ? free.text : null);
            Assert.AreEqual(ProbeDraftIssueKind.InsideModel, issues[1].kind);
            Assert.AreEqual(ProbeDraftIssueKind.TooClose, issues[2].kind);
            Assert.AreEqual(ProbeDraftIssueKind.Unreachable, issues[3].kind);
        }

        [TestCaseSource(nameof(Worlds))]
        public void TheCalculationsOwnProbesAreNotCalledUnreachable(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.Rooms(world);
            var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A" }, scene.WorldBounds(.3f), ProbeSpaceSettings.Prone(), CancellationToken.None);
            var candidates = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None, out var geometry);
            var positions = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).Select(candidate => candidate.position).ToList();
            var issues = ProbeDraftChecks.Issues(positions, space, geometry);

            Assert.IsNotEmpty(positions);
            Assert.IsFalse(issues.Values.Any(issue => issue.kind == ProbeDraftIssueKind.Unreachable),
                string.Join("\n", issues.Where(pair => pair.Value.kind == ProbeDraftIssueKind.Unreachable).Select(pair => positions[pair.Key].ToString("F3"))));
        }

        [Test]
        public void AProbeOutsideTheAnalysedRegionIsNotJudged()
        {
            var (scene, space, geometry) = Analyse(Matrix4x4.identity);
            var issues = ProbeDraftChecks.Issues(new[] { scene.At(new Vector3(50f, 1f, 50f)) }, space, geometry);

            Assert.IsEmpty(issues);
        }

        [Test]
        public void TheDraftIsMeasuredWithTheNeighboursContextProbes()
        {
            var probes = new List<ProbeDraftEntry> { new ProbeDraftEntry { position = Vector3.one, zone = "Area_A", purpose = ProbeCandidatePurpose.Coverage } };
            var calculated = new List<ProbeCandidate>
            {
                new ProbeCandidate { position = Vector3.zero, status = ProbeCandidateStatus.Accepted },
                new ProbeCandidate { position = Vector3.up, status = ProbeCandidateStatus.Context },
                new ProbeCandidate { position = Vector3.right, status = ProbeCandidateStatus.Rejected },
            };
            var set = ProbeDraftChecks.AsCandidates(probes, calculated);

            Assert.AreEqual(2, set.Count);
            Assert.AreEqual(Vector3.one, set[0].position);
            Assert.AreEqual(ProbeCandidateStatus.Accepted, set[0].status);
            Assert.AreEqual("Area_A", set[0].zone);
            Assert.AreEqual(ProbeCandidateStatus.Context, set[1].status);
            Assert.AreEqual(1, ProbeDraftChecks.AsCandidates(probes, null).Count);
        }

        private static (ProbeTestGeometry scene, ProbeSpaceAnalysis space, ProbeGeometryIndex geometry) Analyse(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.Rooms(world);
            var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A" }, scene.WorldBounds(.3f), ProbeSpaceSettings.Prone(), CancellationToken.None);
            ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None, out var geometry);
            return (scene, space, geometry);
        }
    }
}
