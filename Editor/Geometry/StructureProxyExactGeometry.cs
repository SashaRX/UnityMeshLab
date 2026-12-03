using System;
using System.Numerics;
using System.Threading;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Small exact arithmetic shared by bounded profile proofs. No geometric epsilon.
    /// Inputs retain their IEEE binary value; unsupported growth rejects rather than rounding.</summary>
    internal static class StructureProxyExactGeometry
    {
        internal sealed class ProofRejectedException : Exception
        {
            internal ProofRejectedException(string message) : base(message) { }
        }

        internal sealed class WorkBudget
        {
            readonly int limit;
            readonly CancellationToken token;
            internal int Used { get; private set; }
            internal WorkBudget(int limit, CancellationToken token)
            {
                if (limit < 0) throw new ProofRejectedException("Negative exact-proof work budget.");
                this.limit = limit; this.token = token;
            }
            internal void Step(int count = 1)
            {
                if (token.IsCancellationRequested) throw new ProofRejectedException("Exact proof cancelled.");
                if (count < 0 || Used > limit - count) throw new ProofRejectedException("Exact-proof work budget exhausted.");
                Used += count;
            }
        }

        internal readonly struct Rational : IEquatable<Rational>, IComparable<Rational>
        {
            const int MaximumBits = 4096;
            readonly BigInteger numerator, denominator;
            internal BigInteger Numerator => numerator;
            // The default struct denotes zero, including in newly allocated arrays.
            internal BigInteger Denominator => denominator.IsZero ? BigInteger.One : denominator;
            internal int Sign => numerator.Sign;
            internal bool IsZero => numerator.IsZero;
            internal static Rational Zero => default;
            internal static Rational One => new Rational(BigInteger.One, BigInteger.One);

            internal Rational(BigInteger numerator, BigInteger denominator)
            {
                if (denominator.IsZero) throw new ProofRejectedException("Exact division by zero.");
                CheckSize(numerator); CheckSize(denominator);
                if (denominator.Sign < 0) { numerator = -numerator; denominator = -denominator; }
                if (numerator.IsZero) { this.numerator = BigInteger.Zero; this.denominator = BigInteger.One; return; }
                var divisor = BigInteger.GreatestCommonDivisor(BigInteger.Abs(numerator), denominator);
                this.numerator = numerator / divisor; this.denominator = denominator / divisor;
            }
            static void CheckSize(BigInteger value)
            {
                var bytes = BigInteger.Abs(value).ToByteArray();
                int last = bytes.Length - 1;
                while (last > 0 && bytes[last] == 0) --last;
                int bits = last * 8; byte top = bytes[last];
                while (top != 0) { ++bits; top >>= 1; }
                if (bits > MaximumBits) throw new ProofRejectedException("Exact-proof integer bit budget exhausted.");
            }
            internal static Rational FromFloat(float value)
            {
                int bits = BitConverter.ToInt32(BitConverter.GetBytes(value), 0);
                int exponent = (bits >> 23) & 255;
                if (exponent == 255) throw new ProofRejectedException("Nonfinite exact-proof coordinate.");
                int mantissa = bits & 0x7fffff;
                int shift = exponent == 0 ? -149 : exponent - 150;
                if (exponent != 0) mantissa |= 0x800000;
                BigInteger n = (bits & int.MinValue) == 0 ? mantissa : -mantissa;
                return shift >= 0 ? new Rational(n << shift, BigInteger.One) : new Rational(n, BigInteger.One << -shift);
            }
            internal static Rational FromDouble(double value)
            {
                long bits = BitConverter.DoubleToInt64Bits(value);
                int exponent = (int)((bits >> 52) & 2047);
                if (exponent == 2047) throw new ProofRejectedException("Nonfinite exact-proof coordinate.");
                long mantissa = bits & 0x000fffffffffffffL;
                int shift = exponent == 0 ? -1074 : exponent - 1075;
                if (exponent != 0) mantissa |= 0x0010000000000000L;
                BigInteger n = bits >= 0 ? mantissa : -mantissa;
                return shift >= 0 ? new Rational(n << shift, BigInteger.One) : new Rational(n, BigInteger.One << -shift);
            }
            public static implicit operator Rational(int value) => new Rational(value, BigInteger.One);
            public static Rational operator +(Rational a, Rational b)
            {
                var divisor = BigInteger.GreatestCommonDivisor(a.Denominator, b.Denominator);
                var x = a.Denominator / divisor; var y = b.Denominator / divisor;
                return new Rational(a.numerator * y + b.numerator * x, x * b.Denominator);
            }
            public static Rational operator -(Rational a, Rational b) => a + -b;
            public static Rational operator -(Rational a) => new Rational(-a.numerator, a.Denominator);
            public static Rational operator *(Rational a, Rational b)
            {
                var x = BigInteger.GreatestCommonDivisor(BigInteger.Abs(a.numerator), b.Denominator);
                var y = BigInteger.GreatestCommonDivisor(BigInteger.Abs(b.numerator), a.Denominator);
                return new Rational((a.numerator / x) * (b.numerator / y), (a.Denominator / y) * (b.Denominator / x));
            }
            public static Rational operator /(Rational a, Rational b)
            {
                if (b.IsZero) throw new ProofRejectedException("Exact division by zero.");
                return a * new Rational(b.Denominator, b.numerator);
            }
            public int CompareTo(Rational other)
            {
                var a = numerator * other.Denominator; var b = other.numerator * Denominator;
                CheckSize(a); CheckSize(b); return a.CompareTo(b);
            }
            public bool Equals(Rational other) => numerator == other.numerator && Denominator == other.Denominator;
            public override bool Equals(object obj) => obj is Rational other && Equals(other);
            public override int GetHashCode() => unchecked(numerator.GetHashCode() * 397 ^ Denominator.GetHashCode());
            public static bool operator ==(Rational a, Rational b) => a.Equals(b);
            public static bool operator !=(Rational a, Rational b) => !a.Equals(b);
            public static bool operator <(Rational a, Rational b) => a.CompareTo(b) < 0;
            public static bool operator >(Rational a, Rational b) => a.CompareTo(b) > 0;
            public static bool operator <=(Rational a, Rational b) => a.CompareTo(b) <= 0;
            public static bool operator >=(Rational a, Rational b) => a.CompareTo(b) >= 0;
            internal double ToDouble() => (double)numerator / (double)Denominator;
            public override string ToString() => Denominator.IsOne ? numerator.ToString() : numerator + "/" + Denominator;
        }
    }
}
