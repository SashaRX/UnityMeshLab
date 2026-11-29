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
            Assert.That(findings[0].reason, Does.StartWith("black"));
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
    }
}
