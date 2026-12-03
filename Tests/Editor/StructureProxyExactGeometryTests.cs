using System;
using System.Numerics;
using System.Threading;
using NUnit.Framework;
using Q = SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;
namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyExactGeometryTests
    {
        [Test] public void Float32IsConvertedWithoutDecimalRoundTrip()
        {
            var q = Q.FromFloat(1f / 3f);
            Assert.AreEqual(new BigInteger(11184811), q.Numerator);
            Assert.AreEqual(new BigInteger(33554432), q.Denominator);
        }
        [Test] public void SubnormalFloatAndCancellationRemainExact()
        {
            var q = Q.FromFloat(float.Epsilon);
            Assert.AreEqual(BigInteger.One, q.Numerator);
            Assert.AreEqual(BigInteger.One << 149, q.Denominator);
            Assert.AreEqual(Q.Zero, q - q);
            Assert.AreEqual(Q.One, q / q);
        }
        [Test] public void RationalArithmeticAndOrderAreExact()
        {
            Q a = 1, b = 3;
            Assert.AreEqual(Q.One, a / b + a / b + a / b);
            Assert.IsTrue(a / b < Q.FromFloat(1f / 3f));
            Assert.AreEqual(Q.One, (-a) * (-a));
            Assert.AreEqual(Q.Zero, default(Q));
        }
        [Test] public void NonfiniteInputAndZeroDivisionReject()
        {
            Assert.Throws<StructureProxyExactGeometry.ProofRejectedException>(() => Q.FromFloat(float.NaN));
            Assert.Throws<StructureProxyExactGeometry.ProofRejectedException>(() => Q.FromDouble(double.PositiveInfinity));
            Assert.Throws<StructureProxyExactGeometry.ProofRejectedException>(() => { var q = Q.One / Q.Zero; });
        }
        [Test] public void WorkBudgetAndCancellationReject()
        {
            var work = new StructureProxyExactGeometry.WorkBudget(1, CancellationToken.None);
            work.Step();
            Assert.Throws<StructureProxyExactGeometry.ProofRejectedException>(() => work.Step());
            var cancelled = new StructureProxyExactGeometry.WorkBudget(100, new CancellationToken(true));
            Assert.Throws<StructureProxyExactGeometry.ProofRejectedException>(() => cancelled.Step());
        }
        [Test] public void IntegerGrowthHasAHardBound()
        {
            Assert.Throws<StructureProxyExactGeometry.ProofRejectedException>(() => {
                Q value = 2;
                for (int i = 0; i < 20; ++i) value = value * value;
            });
        }
    }
}
