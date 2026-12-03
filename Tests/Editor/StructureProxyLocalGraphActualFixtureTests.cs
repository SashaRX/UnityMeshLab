// Generated from an immutable raw-float32 local operation fixture. No source mesh mutation.
using NUnit.Framework;
using Graph = SashaRX.UnityMeshLab.StructureProxyLocalGraphCertificate;
using F = SashaRX.UnityMeshLab.StructureProxyLocalGraphCertificate.Float3;
namespace SashaRX.UnityMeshLab.Tests
{
    public partial class StructureProxyLocalGraphCertificateTests
    {
        internal static Graph.Request ActualStep(float allowed = .06f)
        {
            var points = new[] { new F(Bits(1092886229u),Bits(1092098014u),Bits(3251640894u)),
                new F(Bits(1092903210u),Bits(1092046364u),Bits(3251677800u)),
                new F(Bits(1092929087u),Bits(1091996971u),Bits(3251658626u)),
                new F(Bits(1092945732u),Bits(1091993234u),Bits(3251644158u)),
                new F(Bits(1092979704u),Bits(1092027879u),Bits(3251655836u)),
                new F(Bits(1093002055u),Bits(1092071763u),Bits(3251595304u)) };
            return new Graph.Request(points, new[] { 4,0,5,1,0,4,1,4,2,4,3,2,3,4,5 }, new[] { 0,5,3,2,1,0,0,3,2 }, new F(Bits(3194084825u),Bits(1063302143u),Bits(3201942867u)), new F(Bits(1058114214u),Bits(1055959148u),Bits(1059903417u)), 1, allowed,
                "owner 1437 component 8; immediate pre-operation 159 from 208-step replay; fixture SHA256 ba8bac5a8d42c9ac1dba3d703eabd2f669043a9a5f46c5b9289a177e5d3b6383",
                "operation 159 old 5 faces to new 3 faces; captured source float32 vertex bits; geometry only");
        }
        [Test] public void ActualStep159FiveToThreeFacesHasNonzeroContinuousBound()
        {
            var result = Pass(ActualStep()); Assert.That(result.MaximumSquaredDistance.Sign, Is.EqualTo(1));
            Assert.That(result.MaximumSquaredDistance.ToDouble(), Is.GreaterThan(.0558 * .0558));
            Assert.That(result.MaximumSquaredDistance.ToDouble(), Is.LessThan(.056 * .056));
        }
        [Test] public void ActualStep159Rejects55MillimeterBudget() => Reject(ActualStep(.055f), "exceeds policy");
    }
}
