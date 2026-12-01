using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeBakedCheckTests
    {
        private static readonly Vector3[] Positions =
        {
            new Vector3(0f, 0f, 0f), new Vector3(1f, 0f, 0f), new Vector3(0f, 1f, 0f), new Vector3(0f, 0f, 1f), new Vector3(1f, 1f, 1f),
        };

        // Two tetrahedra sharing the face 1-2-3: probe 0 and probe 4 are not neighbours.
        private static void TwoTetrahedra(Vector3[] positions, out int[] indices, out Vector3[] outPositions)
        {
            indices = new[] { 0, 1, 2, 3, 1, 2, 3, 4 };
            outPositions = positions;
        }

        private static SphericalHarmonicsL2 Lit(float value)
        {
            var sh = new SphericalHarmonicsL2();
            for (int channel = 0; channel < 3; channel++)
                sh[channel, 0] = value;
            return sh;
        }

        [Test]
        public void EvenlyLitProbesHaveNoFindings()
        {
            var findings = BakedProbeCheck.Run(Positions, Positions.Select(_ => Lit(1f)).ToArray(), TwoTetrahedra);

            Assert.That(findings, Is.Empty);
        }

        [Test]
        public void BlackProbeIsFound()
        {
            var baked = Positions.Select(_ => Lit(1f)).ToArray();
            baked[4] = Lit(0f);

            var findings = BakedProbeCheck.Run(Positions, baked, TwoTetrahedra);

            Assert.That(findings.Select(finding => finding.index), Is.EqualTo(new[] { 4 }));
            Assert.That(findings[0].kind, Is.EqualTo(BakedProbeCheck.Darkness.Zero));
            Assert.That(findings[0].reason, Does.StartWith("exactly 0 0 0"));
        }

        [Test]
        public void ProbeFarDarkerThanItsNeighboursIsFound()
        {
            var baked = Positions.Select(_ => Lit(1f)).ToArray();
            baked[0] = Lit(.05f);

            var findings = BakedProbeCheck.Run(Positions, baked, TwoTetrahedra);

            Assert.That(findings.Select(finding => finding.index), Is.EqualTo(new[] { 0 }));
            Assert.That(findings[0].neighbours, Is.EqualTo(1f).Within(1e-5f));
            Assert.That(findings[0].reason, Does.Contain("20 times darker"));
        }

        [Test]
        public void ProbeALittleDarkerIsNotFound()
        {
            var baked = Positions.Select(_ => Lit(1f)).ToArray();
            baked[0] = Lit(.5f);

            Assert.That(BakedProbeCheck.Run(Positions, baked, TwoTetrahedra), Is.Empty);
        }

        [Test]
        public void MeasuredOnceJudgedAtAnotherThreshold()
        {
            var baked = Positions.Select(_ => Lit(1f)).ToArray();
            baked[0] = Lit(.5f);
            var measured = BakedProbeCheck.Measure(Positions, baked, TwoTetrahedra);

            Assert.That(measured.Count, Is.EqualTo(Positions.Length));
            Assert.That(measured.All(probe => probe.reason == null));
            Assert.That(BakedProbeCheck.Judge(measured), Is.Empty);
            var twice = BakedProbeCheck.Judge(measured, darkRatio: .6f);
            Assert.That(twice.Select(finding => finding.index), Is.EqualTo(new[] { 0 }));
            Assert.That(twice[0].reason, Does.Contain("2 times darker"));
            Assert.That(measured[0].reason, Is.Null, "judging leaves the measured probes alone");
        }

        [Test]
        public void FindingIsFiledUnderTheSmallestRoomAroundIt()
        {
            var baked = Positions.Select(_ => Lit(0f)).ToArray();
            var findings = BakedProbeCheck.Run(Positions, baked, TwoTetrahedra);
            var zones = new[]
            {
                ("Area_Hall", new Bounds(new Vector3(.5f, .5f, .5f), new Vector3(3f, 3f, 3f))),
                ("Area_Closet", new Bounds(Vector3.zero, new Vector3(.4f, .4f, .4f))),
            };

            BakedProbeCheck.MapToZones(findings, zones);

            Assert.That(findings.Single(finding => finding.index == 0).zone, Is.EqualTo("Area_Closet"));
            Assert.That(findings.Single(finding => finding.index == 4).zone, Is.EqualTo("Area_Hall"));
            BakedProbeCheck.MapToZones(findings, new (string, Bounds)[0]);
            Assert.That(findings.All(finding => finding.zone == null));
        }

        [Test]
        public void ExactlyZeroIsToldFromBlackAndFromDarker()
        {
            var baked = Positions.Select(_ => Lit(1f)).ToArray();
            baked[0] = Lit(.05f);
            baked[3] = Lit(1e-4f);
            baked[4] = new SphericalHarmonicsL2();

            var findings = BakedProbeCheck.Run(Positions, baked, TwoTetrahedra).ToDictionary(finding => finding.index);

            Assert.That(findings.Keys, Is.EquivalentTo(new[] { 0, 3, 4 }));
            Assert.That(findings[4].kind, Is.EqualTo(BakedProbeCheck.Darkness.Zero));
            Assert.That(findings[3].kind, Is.EqualTo(BakedProbeCheck.Darkness.Black));
            Assert.That(findings[0].kind, Is.EqualTo(BakedProbeCheck.Darkness.Darker));
            // A probe lit from one side only is not zero, however dark on average.
            var oneSide = new SphericalHarmonicsL2();
            oneSide[0, 1] = .5f;
            Assert.That(BakedProbeCheck.IsZero(oneSide), Is.False);
        }
    }
}
