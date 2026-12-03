using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Immutable correspondence for two complete captured source owners. This is not a
    /// classification, finite coverage, support-claim refinement, replacement or protection proof.
    /// Captures do not contain original asset face counts; uncaptured trailing asset faces cannot
    /// be inferred. Any consumer must independently certify its per-instance operation and validate
    /// InputFingerprint when consuming the certificate against a potentially different capture.</summary>
    internal static class StructureProxyRepeatedSourceEvidence
    {
        const double FloatRoundoff = 1.0 / 16777216.0;
        const double CaptureGamma = 8 * FloatRoundoff / (1 - 8 * FloatRoundoff);

        internal sealed class Certificate
        {
            internal int SourceOwnerId { get; }
            internal int ReferenceOwnerId { get; }
            internal string SourceMeshId { get; }
            internal string GeometrySignature { get; }
            internal string InputFingerprint { get; }
            internal Matrix4x4 SourceLocalToCapture { get; }
            internal Matrix4x4 ReferenceLocalToCapture { get; }
            // Rounded diagnostic mapping. It does not certify any transformed output geometry.
            internal Matrix4x4 SourceToReferenceCapture { get; }
            internal IReadOnlyList<int> LocalTriangleIds { get; }
            internal IReadOnlyList<int> SourceInputTriangleIndices { get; }
            internal IReadOnlyList<int> ReferenceInputTriangleIndices { get; }
            internal IReadOnlyList<int> SourceTriangleIds { get; }
            internal IReadOnlyList<int> ReferenceSourceTriangleIds { get; }
            internal double MaximumLocalResidual { get; }
            internal double MaximumCaptureResidual { get; }
            internal double MaximumLocalUncertainty { get; }
            internal double SourceDeterminant { get; }
            internal double ReferenceDeterminant { get; }
            internal int SourceOrientationParity { get; }
            internal int ReferenceOrientationParity { get; }
            internal IReadOnlyList<double> SourceAxisScales { get; }
            internal IReadOnlyList<double> ReferenceAxisScales { get; }
            internal double SourceScaleAnisotropy { get; }
            internal double ReferenceScaleAnisotropy { get; }

            Certificate(StructureProxyInput input, int source, int reference, Pair pair, string fingerprint)
            {
                SourceOwnerId = source; ReferenceOwnerId = reference; InputFingerprint = fingerprint;
                SourceMeshId = input.Owners[source].SourceMeshId; GeometrySignature = input.Owners[source].GeometrySignature;
                SourceLocalToCapture = input.Owners[source].LocalToCapture; ReferenceLocalToCapture = input.Owners[reference].LocalToCapture;
                SourceToReferenceCapture = Mapping(pair.Source, pair.Reference);
                LocalTriangleIds = Array.AsReadOnly(pair.LocalIds);
                SourceInputTriangleIndices = Array.AsReadOnly(pair.SourceFaces); ReferenceInputTriangleIndices = Array.AsReadOnly(pair.ReferenceFaces);
                SourceTriangleIds = Array.AsReadOnly(pair.SourceIds); ReferenceSourceTriangleIds = Array.AsReadOnly(pair.ReferenceIds);
                MaximumLocalResidual = pair.LocalResidual; MaximumCaptureResidual = pair.CaptureResidual; MaximumLocalUncertainty = pair.Uncertainty;
                SourceDeterminant = pair.Source.Determinant; ReferenceDeterminant = pair.Reference.Determinant;
                SourceOrientationParity = Math.Sign(SourceDeterminant); ReferenceOrientationParity = Math.Sign(ReferenceDeterminant);
                SourceAxisScales = Array.AsReadOnly((double[])pair.Source.AxisScales.Clone()); ReferenceAxisScales = Array.AsReadOnly((double[])pair.Reference.AxisScales.Clone());
                SourceScaleAnisotropy = Anisotropy(pair.Source.AxisScales); ReferenceScaleAnisotropy = Anisotropy(pair.Reference.AxisScales);
            }

            // The only construction route always performs the complete source validation.
            internal static bool TryCreate(StructureProxyInput input, int source, int reference, int maximumWork,
                CancellationToken token, out Certificate certificate, out Report report)
            {
                token.ThrowIfCancellationRequested(); certificate = null; report = new Report(); var work = new Work(maximumWork, token);
                try {
                    Require(maximumWork > 0, "A positive source correspondence work budget is required.");
                    DescribeTransforms(input, source, reference, report);
                    var pair = VerifyPair(input, source, reference, work);
                    var fingerprint = Fingerprint(input, work);
                    token.ThrowIfCancellationRequested();
                    certificate = new Certificate(input, source, reference, pair, fingerprint);
                    report.Passed = true; report.Reason = "Complete captured-owner source correspondence only; no coverage, replacement, claim-refinement or protection authority.";
                    return true;
                } catch (Rejected ex) { report.Reason = ex.Message; return false; }
                finally { report.Work = work.Used; }
            }
        }

        internal sealed class Report
        {
            internal bool Passed;
            internal string Reason;
            internal int Work;
            internal double? SourceDeterminant, ReferenceDeterminant, SourceScaleAnisotropy, ReferenceScaleAnisotropy;
            internal int SourceOrientationParity, ReferenceOrientationParity;
            internal double[] SourceAxisScales, ReferenceAxisScales;
        }

        sealed class Pair
        {
            internal Instance Source, Reference;
            internal int[] LocalIds, SourceFaces, ReferenceFaces, SourceIds, ReferenceIds;
            internal double LocalResidual, CaptureResidual, Uncertainty;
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
                Require(Used < limit, "Repeated source evidence work budget exhausted.");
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
            internal double Condition, Determinant;
            internal readonly double[] AxisScales = new double[3];
        }

        internal static bool TryCertify(StructureProxyInput input, int sourceOwnerId, int referenceOwnerId, int maximumWork,
            CancellationToken token, out Certificate certificate, out Report report) =>
            Certificate.TryCreate(input, sourceOwnerId, referenceOwnerId, maximumWork, token, out certificate, out report);

        internal static bool TryValidateInputBinding(StructureProxyInput input, Certificate certificate, int maximumWork,
            CancellationToken token, out Report report)
        {
            token.ThrowIfCancellationRequested(); report = new Report(); var work = new Work(maximumWork, token);
            try {
                Require(maximumWork > 0 && certificate != null, "A certificate and positive binding-verification budget are required.");
                Require(string.Equals(Fingerprint(input, work), certificate.InputFingerprint, StringComparison.Ordinal), "Certificate is stale or belongs to a different captured input.");
                report.Passed = true; report.Reason = "Full captured geometry, owner and provenance fingerprint matches."; return true;
            } catch (Rejected ex) { report.Reason = ex.Message; return false; }
            finally { report.Work = work.Used; }
        }

        static Pair VerifyPair(StructureProxyInput input, int source, int reference, Work work)
        {
            ValidateShape(input);
            Require(source >= 0 && reference >= 0 && source < input.Owners.Length && reference < input.Owners.Length && source != reference, "Two distinct valid source owners are required.");
            var first = input.Owners[source]; var second = input.Owners[reference];
            Require(!string.IsNullOrWhiteSpace(first.SourceMeshId) && first.SourceMeshId != "missing" && ValidSignature(first.GeometrySignature) &&
                string.Equals(first.SourceMeshId, second.SourceMeshId, StringComparison.Ordinal) && string.Equals(first.GeometrySignature, second.GeometrySignature, StringComparison.Ordinal),
                "Exact authored mesh identity and complete local geometry hash must match.");
            var a = ReadTransform(first.LocalToCapture); var b = ReadTransform(second.LocalToCapture); var stable = new HashSet<int>();
            for (int f = 0; f < input.FaceOwners.Length; f++) {
                work.Take(); int id = input.SourceTriangleIds[f], owner = input.FaceOwners[f];
                Require(id >= 0 && stable.Add(id) && owner >= 0 && owner < input.Owners.Length, "Invalid or duplicate stable source identity.");
                if (owner == source || owner == reference) ReadFace(input, f, owner == source ? a : b, work);
            }
            Require(a.Faces.Count > 0 && a.Faces.Count == b.Faces.Count, "Complete captured owner face counts differ or are empty.");
            double scale = Math.Min(LocalDiagonal(a), LocalDiagonal(b)); Require(Finite(scale) && scale > 0, "Degenerate source extent.");
            var result = new Pair { Source = a, Reference = b, LocalIds = new int[a.Faces.Count], SourceFaces = new int[a.Faces.Count],
                ReferenceFaces = new int[a.Faces.Count], SourceIds = new int[a.Faces.Count], ReferenceIds = new int[a.Faces.Count] };
            int ordinal = 0;
            foreach (var face in a.Faces) {
                work.Take(); Require(face.Key == ordinal && b.Faces.TryGetValue(face.Key, out _), "Captured local face correspondence has a gap or mismatch.");
                int other = b.Faces[face.Key];
                for (int corner = 0; corner < 3; corner++) {
                    work.Take(); var p = a.Local[face.Key][corner]; var q = b.Local[face.Key][corner];
                    var uncertaintyA = LocalUncertainty(a, p); var uncertaintyB = LocalUncertainty(b, q); double sum = 0;
                    for (int axis = 0; axis < 3; axis++) {
                        double distance = Math.Abs(p[axis] - q[axis]), allowance = uncertaintyA[axis] + uncertaintyB[axis];
                        Require(Finite(allowance) && allowance <= scale * .00001 && distance <= allowance, "Ordered source corners disagree or capture precision is insufficient.");
                        result.Uncertainty = Math.Max(result.Uncertainty, allowance); sum += distance * distance;
                    }
                    result.LocalResidual = Math.Max(result.LocalResidual, Math.Sqrt(sum));
                    result.CaptureResidual = Math.Max(result.CaptureResidual, CaptureResidual(b, p, input.Positions[input.Indices[other * 3 + corner]]));
                    result.CaptureResidual = Math.Max(result.CaptureResidual, CaptureResidual(a, q, input.Positions[input.Indices[face.Value * 3 + corner]]));
                }
                result.LocalIds[ordinal] = face.Key; result.SourceFaces[ordinal] = face.Value; result.ReferenceFaces[ordinal] = other;
                result.SourceIds[ordinal] = input.SourceTriangleIds[face.Value]; result.ReferenceIds[ordinal] = input.SourceTriangleIds[other]; ordinal++;
            }
            return result;
        }

        static bool ValidSignature(string signature)
        {
            if (signature == null || signature.Length != 32) return false;
            foreach (char c in signature) if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))) return false;
            return true;
        }
        static double Anisotropy(double[] scales) => Math.Max(scales[0], Math.Max(scales[1], scales[2])) / Math.Min(scales[0], Math.Min(scales[1], scales[2]));
        static void DescribeTransforms(StructureProxyInput input, int source, int reference, Report report)
        {
            if (input?.Owners == null || source < 0 || reference < 0 || source >= input.Owners.Length || reference >= input.Owners.Length) return;
            (double? determinant, int parity, double[] scales, double? anisotropy) Describe(Matrix4x4 matrix)
            {
                double determinant = (double)matrix.m00 * ((double)matrix.m11 * matrix.m22 - (double)matrix.m12 * matrix.m21) -
                    (double)matrix.m01 * ((double)matrix.m10 * matrix.m22 - (double)matrix.m12 * matrix.m20) +
                    (double)matrix.m02 * ((double)matrix.m10 * matrix.m21 - (double)matrix.m11 * matrix.m20);
                var scales = new double[3]; bool validScales = true;
                for (int col = 0; col < 3; col++) {
                    for (int row = 0; row < 3; row++) scales[col] += (double)matrix[row, col] * matrix[row, col];
                    scales[col] = Math.Sqrt(scales[col]); validScales &= Finite(scales[col]);
                }
                double anisotropy = validScales ? Anisotropy(scales) : double.NaN;
                return (Finite(determinant) ? (double?)determinant : null, Finite(determinant) ? Math.Sign(determinant) : 0,
                    validScales ? scales : null, Finite(anisotropy) ? (double?)anisotropy : null);
            }
            var a = Describe(input.Owners[source].LocalToCapture); var b = Describe(input.Owners[reference].LocalToCapture);
            report.SourceDeterminant = a.determinant; report.SourceOrientationParity = a.parity; report.SourceAxisScales = a.scales; report.SourceScaleAnisotropy = a.anisotropy;
            report.ReferenceDeterminant = b.determinant; report.ReferenceOrientationParity = b.parity; report.ReferenceAxisScales = b.scales; report.ReferenceScaleAnisotropy = b.anisotropy;
        }
        static void ValidateShape(StructureProxyInput input)
        {
            Require(input?.Positions != null && input.Indices != null && input.Indices.Length % 3 == 0 && input.Owners != null, "Missing captured source geometry or owners.");
            int count = input.Indices.Length / 3;
            Require(input.FaceOwners?.Length == count && input.SourceTriangleIds?.Length == count && input.FaceLocalTriangleIds?.Length == count &&
                (input.FaceMaterials == null || input.FaceMaterials.Length == count), "Complete source, owner and local face arrays are required.");
        }

        // Versioned SHA256 binds all capture arrays (including unused vertices), every owner record,
        // optional materials/hierarchy and Up. It is deliberately independent of object identity.
        static string Fingerprint(StructureProxyInput input, Work work)
        {
            ValidateShape(input);
            using (var hash = SHA256.Create())
            using (var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write))
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, true)) {
                void Number(float value) { Require(Finite(value), "Nonfinite capture data cannot be fingerprinted."); writer.Write(value); }
                void Point(Vector3 value) { Number(value.x); Number(value.y); Number(value.z); }
                void Text(string value) { writer.Write(value != null); if (value != null) writer.Write(value); }
                void Integers(int[] values) { writer.Write(values == null ? -1 : values.Length); if (values != null) foreach (int value in values) { work.Take(); writer.Write(value); } }
                writer.Write("structure-repeated-capture-v1"); Point(input.Up); writer.Write(input.Positions.Length);
                foreach (var point in input.Positions) { work.Take(); Point(point); }
                writer.Write(input.Indices.Length);
                foreach (int index in input.Indices) { work.Take(); Require(index >= 0 && index < input.Positions.Length, "Invalid captured vertex index."); writer.Write(index); }
                Integers(input.FaceOwners); Integers(input.FaceMaterials); Integers(input.SourceTriangleIds); Integers(input.FaceLocalTriangleIds);
                writer.Write(input.Owners.Length);
                foreach (var owner in input.Owners) {
                    work.Take(); writer.Write(owner.NodeId); Point(owner.LocalBounds.center); Point(owner.LocalBounds.extents);
                    for (int row = 0; row < 4; row++) for (int col = 0; col < 4; col++) Number(owner.LocalToCapture[row, col]);
                    Text(owner.SourceMeshId); Text(owner.GeometrySignature);
                }
                writer.Write(input.Nodes == null ? -1 : input.Nodes.Length);
                if (input.Nodes != null) foreach (var node in input.Nodes) { work.Take(); writer.Write(node.ParentId); writer.Write(node.SiblingIndex); Text(node.RelativePath); }
                writer.Flush(); stream.FlushFinalBlock(); return BitConverter.ToString(hash.Hash).Replace("-", "").ToLowerInvariant();
            }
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
            Require(Finite(determinant) && determinant > 0, "Singular or reflected source transform: reflected orientation is unsupported by this certificate, not evidence of damaged geometry.");
            result.Determinant = determinant;
            for (int col = 0; col < 3; col++) result.AxisScales[col] = Math.Sqrt(m[0, col] * m[0, col] + m[1, col] * m[1, col] + m[2, col] * m[2, col]);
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
