using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Evidence for refining an overbroad preservation AABB, never a deletion decision.
    /// Exact authored identity, all captured owner faces and ordered local triangle correspondence
    /// must agree. The caller must independently prove finite discardable facade/backing geometry
    /// for BOTH complete instances, then restrict any exemption to its individually classified
    /// current triangles. A repeated mesh alone says nothing about fractures or facade policy.</summary>
    internal static class StructureProxyRepeatedOrnamentEvidence
    {
        // A bound on arithmetic representation, not a geometric simplification tolerance.
        const double FloatRoundoff = 1.0 / 16777216.0;
        const double CaptureGamma = 8 * FloatRoundoff / (1 - 8 * FloatRoundoff);

        internal sealed class Evidence
        {
            internal bool Passed;
            internal string Reason;
            internal int Work, ProtectedOwnerId, WitnessOwnerId;
            internal int[] LocalTriangleIds = Array.Empty<int>();
            internal int[] ProtectedInputTriangleIndices = Array.Empty<int>(), WitnessInputTriangleIndices = Array.Empty<int>();
            internal int[] ProtectedSourceTriangleIds = Array.Empty<int>(), WitnessSourceTriangleIds = Array.Empty<int>();
            internal double MaximumLocalResidual, MaximumCaptureResidual;
            internal string SourceMeshId, GeometrySignature;
            // Diagnostic mapping only. Verification uses double arithmetic, not this rounded matrix.
            internal Matrix4x4 CaptureMapping;
        }

        sealed class Rejected : Exception { internal Rejected(string message) : base(message) { } }
        sealed class Work
        {
            internal int Used;
            readonly int limit;
            readonly CancellationToken token;
            internal Work(int maximum, CancellationToken cancellation) { limit = maximum; token = cancellation; }
            internal void Take()
            {
                token.ThrowIfCancellationRequested();
                Require(Used < limit, "Repeated ornament evidence work budget exhausted.");
                Used++;
            }
        }
        sealed class Instance
        {
            internal readonly SortedDictionary<int, int> Faces = new SortedDictionary<int, int>();
            internal readonly double[,] Matrix = new double[3, 4], Inverse = new double[3, 3];
            internal readonly double[] Minimum = { double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity };
            internal readonly double[] Maximum = { double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity };
            internal readonly double[] LocalMinimum = { double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity };
            internal readonly double[] LocalMaximum = { double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity };
            internal readonly Dictionary<int, double[][]> Local = new Dictionary<int, double[][]>();
            internal double Condition;
        }

        internal static bool TryCertify(StructureProxyInput input, int protectedOwnerId, int witnessOwnerId,
            StructureProxyRegion[] regions, Func<int, bool> isDiscardableFacadeOrnament, int maximumWork,
            CancellationToken token, out Evidence evidence)
        {
            token.ThrowIfCancellationRequested();
            evidence = new Evidence { ProtectedOwnerId = protectedOwnerId, WitnessOwnerId = witnessOwnerId };
            var work = new Work(maximumWork, token);
            try {
                Require(maximumWork > 0 && isDiscardableFacadeOrnament != null, "A positive work budget and both-instance finite facade classifier are required.");
                Require(input?.Positions != null && input.Indices != null && input.Indices.Length % 3 == 0 && input.Owners != null, "Missing source geometry or owners.");
                int count = input.Indices.Length / 3;
                Require(input.FaceOwners?.Length == count && input.SourceTriangleIds?.Length == count && input.FaceLocalTriangleIds?.Length == count, "Complete source, owner and local face correspondence is required.");
                Require(protectedOwnerId >= 0 && witnessOwnerId >= 0 && protectedOwnerId < input.Owners.Length && witnessOwnerId < input.Owners.Length && protectedOwnerId != witnessOwnerId, "Two distinct valid source owners are required.");
                var original = input.Owners[protectedOwnerId]; var witness = input.Owners[witnessOwnerId];
                Require(!string.IsNullOrWhiteSpace(original.SourceMeshId) && !string.IsNullOrWhiteSpace(original.GeometrySignature) &&
                    string.Equals(original.SourceMeshId, witness.SourceMeshId, StringComparison.Ordinal) &&
                    string.Equals(original.GeometrySignature, witness.GeometrySignature, StringComparison.Ordinal), "Exact nonempty source mesh and complete local geometry identity must match.");
                var a = ReadTransform(original.LocalToCapture); var b = ReadTransform(witness.LocalToCapture);
                var sourceIds = new HashSet<int>();
                for (int f = 0; f < count; f++) {
                    work.Take(); int owner = input.FaceOwners[f], id = input.SourceTriangleIds[f];
                    Require(id >= 0 && sourceIds.Add(id) && owner >= 0 && owner < input.Owners.Length, "Invalid or duplicated stable source identity.");
                    if (owner != protectedOwnerId && owner != witnessOwnerId) continue;
                    ReadFace(input, f, owner == protectedOwnerId ? a : b, work);
                }
                Require(a.Faces.Count > 0 && a.Faces.Count == b.Faces.Count, "Complete captured owner face counts differ or are empty.");
                ValidateProtection(a, b, regions, work);
                double localScale = Math.Min(LocalDiagonal(a), LocalDiagonal(b));
                Require(Finite(localScale) && localScale > 0, "Degenerate local source extent.");
                var localIds = new int[a.Faces.Count]; var af = new int[a.Faces.Count]; var bf = new int[a.Faces.Count];
                var sourceA = new int[a.Faces.Count]; var sourceB = new int[a.Faces.Count];
                double localResidual = 0, captureResidual = 0; int index = 0;
                foreach (var pair in a.Faces) {
                    work.Take(); Require(b.Faces.TryGetValue(pair.Key, out int other), "Local source face sets do not agree.");
                    for (int corner = 0; corner < 3; corner++) {
                        work.Take(); var p = a.Local[pair.Key][corner]; var q = b.Local[pair.Key][corner];
                        var errorA = LocalUncertainty(a, p); var errorB = LocalUncertainty(b, q);
                        double distanceSquared = 0;
                        for (int axis = 0; axis < 3; axis++) {
                            double difference = Math.Abs(p[axis] - q[axis]), allowance = errorA[axis] + errorB[axis];
                            // Large coordinates or ill-conditioned transforms must not turn roundoff
                            // into a permissive shape match. Reject uncertain captures outright.
                            Require(Finite(allowance) && allowance <= localScale * .00001 && difference <= allowance,
                                "Ordered source corners disagree or capture precision is insufficient.");
                            distanceSquared += difference * difference;
                        }
                        localResidual = Math.Max(localResidual, Math.Sqrt(distanceSquared));
                        captureResidual = Math.Max(captureResidual, CaptureResidual(b, p, input.Positions[input.Indices[other * 3 + corner]]));
                        captureResidual = Math.Max(captureResidual, CaptureResidual(a, q, input.Positions[input.Indices[pair.Value * 3 + corner]]));
                    }
                    localIds[index] = pair.Key; af[index] = pair.Value; bf[index] = other;
                    sourceA[index] = input.SourceTriangleIds[pair.Value]; sourceB[index] = input.SourceTriangleIds[other]; index++;
                }
                work.Take(); Require(isDiscardableFacadeOrnament(protectedOwnerId), "Protected instance lacks an independent finite discardable-facade proof.");
                work.Take(); Require(isDiscardableFacadeOrnament(witnessOwnerId), "Unprotected witness lacks an independent finite discardable-facade proof.");
                token.ThrowIfCancellationRequested();
                evidence.CaptureMapping = Mapping(a, b);
                evidence.SourceMeshId = original.SourceMeshId; evidence.GeometrySignature = original.GeometrySignature;
                evidence.LocalTriangleIds = localIds; evidence.ProtectedInputTriangleIndices = af; evidence.WitnessInputTriangleIndices = bf;
                evidence.ProtectedSourceTriangleIds = sourceA; evidence.WitnessSourceTriangleIds = sourceB;
                evidence.MaximumLocalResidual = localResidual; evidence.MaximumCaptureResidual = captureResidual;
                evidence.Passed = true;
                evidence.Reason = "Exact repeated source identity and complete captured face correspondence; both instances independently classified as finite discardable facade ornament. Only classified current triangles may receive an exemption.";
                return true;
            } catch (Rejected ex) { evidence.Reason = ex.Message; return false; }
            finally { evidence.Work = work.Used; }
        }

        static Instance ReadTransform(Matrix4x4 value)
        {
            for (int row = 0; row < 4; row++) for (int col = 0; col < 4; col++)
                Require(Finite(value[row, col]), "Nonfinite source instance transform.");
            Require(value.m30 == 0 && value.m31 == 0 && value.m32 == 0 && value.m33 == 1, "An affine source transform is required.");
            var result = new Instance(); var m = result.Matrix; var inverse = result.Inverse;
            for (int row = 0; row < 3; row++) for (int col = 0; col < 4; col++) m[row, col] = value[row, col];
            double determinant = m[0, 0] * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1]) -
                m[0, 1] * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0]) + m[0, 2] * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]);
            Require(Finite(determinant) && determinant > 0, "Proper nonsingular source transforms are required; mirrored correspondence is not certified.");
            for (int row = 0; row < 3; row++) for (int col = 0; col < 3; col++) {
                int r1 = (col + 1) % 3, r2 = (col + 2) % 3, c1 = (row + 1) % 3, c2 = (row + 2) % 3;
                inverse[row, col] = (m[r1, c1] * m[r2, c2] - m[r1, c2] * m[r2, c1]) / determinant;
                Require(Finite(inverse[row, col]), "Unbounded source inverse transform.");
            }
            double norm = 0, inverseNorm = 0;
            for (int row = 0; row < 3; row++) {
                double sum = 0, inverseSum = 0;
                for (int col = 0; col < 3; col++) {
                    sum += Math.Abs(m[row, col]); inverseSum += Math.Abs(inverse[row, col]);
                    double product = 0; for (int k = 0; k < 3; k++) product += m[row, k] * inverse[k, col];
                    Require(Math.Abs(product - (row == col ? 1 : 0)) <= 1e-10, "Source inverse transform is numerically unreliable.");
                }
                norm = Math.Max(norm, sum); inverseNorm = Math.Max(inverseNorm, inverseSum);
            }
            result.Condition = norm * inverseNorm;
            Require(Finite(result.Condition) && result.Condition <= 1e6, "Ill-conditioned source instance transform.");
            return result;
        }

        static void ReadFace(StructureProxyInput input, int face, Instance instance, Work work)
        {
            int id = input.FaceLocalTriangleIds[face];
            Require(id >= 0 && !instance.Faces.ContainsKey(id), "Invalid or duplicated local triangle identity.");
            instance.Faces.Add(id, face); var points = new double[3][];
            for (int corner = 0; corner < 3; corner++) {
                work.Take(); int vertex = input.Indices[face * 3 + corner];
                Require(vertex >= 0 && vertex < input.Positions.Length, "Invalid source vertex index.");
                var p = input.Positions[vertex]; var local = new double[3];
                for (int axis = 0; axis < 3; axis++) {
                    Require(Finite(p[axis]), "Nonfinite source coordinate.");
                    instance.Minimum[axis] = Math.Min(instance.Minimum[axis], p[axis]);
                    instance.Maximum[axis] = Math.Max(instance.Maximum[axis], p[axis]);
                    for (int k = 0; k < 3; k++) local[axis] += instance.Inverse[axis, k] * ((double)p[k] - instance.Matrix[k, 3]);
                    Require(Finite(local[axis]), "Nonfinite local source coordinate.");
                    instance.LocalMinimum[axis] = Math.Min(instance.LocalMinimum[axis], local[axis]);
                    instance.LocalMaximum[axis] = Math.Max(instance.LocalMaximum[axis], local[axis]);
                }
                points[corner] = local;
            }
            instance.Local.Add(id, points);
        }

        static void ValidateProtection(Instance original, Instance witness, StructureProxyRegion[] regions, Work work)
        {
            bool protectedOriginal = false;
            if (regions != null) foreach (var region in regions) {
                work.Take(); if (!region.ProtectBoundary && !region.ProtectOpenings && !region.ExcludeGeometry) continue;
                var min = region.Bounds.min; var max = region.Bounds.max;
                for (int axis = 0; axis < 3; axis++) Require(Finite(min[axis]) && Finite(max[axis]) && min[axis] <= max[axis], "Invalid protection region.");
                Require(!Intersects(witness, min, max), "The complete witness source owner intersects protection or exclusion.");
                if (!Intersects(original, min, max)) continue;
                Require(!region.ExcludeGeometry, "Explicit source exclusion cannot be refined by repeated ornament evidence.");
                protectedOriginal = true;
            }
            Require(protectedOriginal, "The original source owner does not intersect a preservation region.");
        }

        static bool Intersects(Instance instance, Vector3 minimum, Vector3 maximum)
        {
            for (int axis = 0; axis < 3; axis++) if (instance.Maximum[axis] < minimum[axis] || instance.Minimum[axis] > maximum[axis]) return false;
            return true;
        }

        static double LocalDiagonal(Instance instance)
        {
            double sum = 0; for (int axis = 0; axis < 3; axis++) { double d = instance.LocalMaximum[axis] - instance.LocalMinimum[axis]; sum += d * d; }
            return Math.Sqrt(sum);
        }

        static double[] LocalUncertainty(Instance instance, double[] local)
        {
            var capture = new double[3]; var result = new double[3];
            for (int row = 0; row < 3; row++) {
                double magnitude = Math.Abs(instance.Matrix[row, 3]);
                for (int col = 0; col < 3; col++) magnitude += Math.Abs(instance.Matrix[row, col] * local[col]);
                capture[row] = CaptureGamma * magnitude + 8 * (double)float.Epsilon;
            }
            for (int row = 0; row < 3; row++) {
                for (int col = 0; col < 3; col++) result[row] += Math.Abs(instance.Inverse[row, col]) * capture[col];
                // Double inverse/reconstruction roundoff is bounded separately from capture float arithmetic.
                result[row] = (result[row] + Math.Abs(local[row]) * instance.Condition * 1e-14) / (1 - CaptureGamma * instance.Condition);
            }
            return result;
        }

        static double CaptureResidual(Instance instance, double[] local, Vector3 captured)
        {
            double sum = 0;
            for (int row = 0; row < 3; row++) {
                double p = instance.Matrix[row, 3]; for (int col = 0; col < 3; col++) p += instance.Matrix[row, col] * local[col];
                double d = p - captured[row]; sum += d * d;
            }
            Require(Finite(sum), "Unbounded capture correspondence residual.");
            return Math.Sqrt(sum);
        }

        static Matrix4x4 Mapping(Instance original, Instance witness)
        {
            var result = Matrix4x4.identity;
            for (int row = 0; row < 3; row++) {
                double translation = witness.Matrix[row, 3];
                for (int col = 0; col < 3; col++) {
                    double value = 0; for (int k = 0; k < 3; k++) value += witness.Matrix[row, k] * original.Inverse[k, col];
                    result[row, col] = (float)value; translation -= value * original.Matrix[col, 3];
                    Require(Finite(result[row, col]), "Unrepresentable diagnostic capture mapping.");
                }
                result[row, 3] = (float)translation; Require(Finite(result[row, 3]), "Unrepresentable diagnostic capture mapping.");
            }
            return result;
        }

        static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        static void Require(bool condition, string reason) { if (!condition) throw new Rejected(reason); }
    }
}
