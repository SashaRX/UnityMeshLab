using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyMeasuredProfileTests
    {
        // Entirely synthetic evidence: no Unity objects, scene paths, asset IDs or captured coordinates.
        // The underside has two rear-open bays. Each bay has a three-sided sloping rim whose
        // lower boundary meets one accepted support; PRIMARY retains only the roof. Support source
        // evidence is open at the top, while the accepted box hypothesis still has generated caps.
        sealed class Fixture
        {
            internal StructureProxyInput Input;
            internal StructureProxyResult Primary;
            internal StructureProxyInstancePrimitiveCandidate Owner;
            internal StructureProxyInstancePrimitiveCandidate[] Supports;
            internal int[] RoofFaces,EndFaces;
            internal Matrix4x4 CanonicalToCapture;
            internal StructureProxySettings Settings = new StructureProxySettings {
                ContourTolerance = .01f, PlaneDistanceTolerance = .01f
            };
        }

        sealed class Geometry
        {
            internal readonly List<Vector3> Positions = new List<Vector3>();
            internal readonly List<int> Indices = new List<int>();
            readonly Dictionary<Vector3, int> vertices = new Dictionary<Vector3, int>();
            readonly bool otherDiagonal;
            internal Geometry(bool otherDiagonal = false) { this.otherDiagonal = otherDiagonal; }
            internal int FaceCount => Indices.Count / 3;

            int Vertex(Vector3 p)
            {
                if (!vertices.TryGetValue(p, out int index)) {
                    index = Positions.Count; vertices.Add(p, index); Positions.Add(p);
                }
                return index;
            }

            void Triangle(Vector3 a, Vector3 b, Vector3 c, Vector3 outward)
            {
                if (Vector3.Dot(Vector3.Cross(b - a, c - a), outward) < 0) {
                    var saved = b; b = c; c = saved;
                }
                Indices.Add(Vertex(a)); Indices.Add(Vertex(b)); Indices.Add(Vertex(c));
            }

            internal void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 outward)
            {
                if (otherDiagonal) { Triangle(a, b, d, outward); Triangle(b, c, d, outward); }
                else { Triangle(a, b, c, outward); Triangle(a, c, d, outward); }
            }

            internal int[] Box(Vector3 min, Vector3 max, bool includeTop = true)
            {
                int start = FaceCount;
                var a = new Vector3(min.x, min.y, min.z); var b = new Vector3(max.x, min.y, min.z);
                var c = new Vector3(max.x, max.y, min.z); var d = new Vector3(min.x, max.y, min.z);
                var e = new Vector3(min.x, min.y, max.z); var f = new Vector3(max.x, min.y, max.z);
                var g = new Vector3(max.x, max.y, max.z); var h = new Vector3(min.x, max.y, max.z);
                Quad(a, b, c, d, Vector3.back); Quad(e, f, g, h, Vector3.forward);
                Quad(a, e, h, d, Vector3.left); Quad(b, f, g, c, Vector3.right);
                Quad(a, b, f, e, Vector3.down);
                if (includeTop) Quad(d, c, g, h, Vector3.up);
                return Enumerable.Range(start, FaceCount - start).ToArray();
            }
        }

        static Fixture CreateFixture(Matrix4x4? capture = null, bool otherDiagonal = false,
            bool permuteLocalAxes = false, bool closedSourceSupports = false, bool interiorReturns = false,bool slopedEnds=false,
            bool lowerSupport = false)
        {
            var source = new Geometry(otherDiagonal);
            float[] xs = { -3, -2.5f, -1.9f, 1.9f, 2.5f, 3 };
            float[] zs = { 0, .4f, .85f, 1 };
            int roofStart = source.FaceCount;
            for (int x = 0; x + 1 < xs.Length; ++x)
                for (int z = 0; z + 1 < zs.Length; ++z)
                    Horizontal(source, xs[x], xs[x + 1], zs[z], zs[z + 1], 4, Vector3.up);
            int[] roofFaces = Enumerable.Range(roofStart, source.FaceCount - roofStart).ToArray();
            for (int x = 0; x + 1 < xs.Length; ++x)
                for (int z = 0; z + 1 < zs.Length; ++z) {
                    if ((x == 1 || x == 3) && z < 2) continue;
                    Horizontal(source, xs[x], xs[x + 1], zs[z], zs[z + 1], 3, Vector3.down);
                }
            if (interiorReturns)
                foreach (float x in new[] { -1.9f, 1.9f })
                    source.Quad(new Vector3(x, 2.8f, 0), new Vector3(x, 3, 0),
                        new Vector3(x, 3, .4f), new Vector3(x, 2.8f, .4f), x < 0 ? Vector3.left : Vector3.right);
            for (int x = 0; x + 1 < xs.Length; ++x) {
                source.Quad(new Vector3(xs[x], 3, 1), new Vector3(xs[x + 1], 3, 1),
                    new Vector3(xs[x + 1], 4, 1), new Vector3(xs[x], 4, 1), Vector3.forward);
            }
            int endStart=source.FaceCount;
            for (int z = 0; z + 1 < zs.Length; ++z) {
                if(slopedEnds) {
                    foreach(float sign in new[]{-1f,1f}) {
                        var normal=new Vector3(sign,0,0);
                        source.Quad(new Vector3(sign*3,3,zs[z]),new Vector3(sign*3,3,zs[z+1]),
                            new Vector3(sign*3,3.5f,zs[z+1]),new Vector3(sign*3,3.5f,zs[z]),normal);
                        source.Quad(new Vector3(sign*3,3.5f,zs[z]),new Vector3(sign*3,3.5f,zs[z+1]),
                            new Vector3(sign*3.25f,3.9f,zs[z+1]),new Vector3(sign*3.25f,3.9f,zs[z]),normal);
                        source.Quad(new Vector3(sign*3.25f,3.9f,zs[z]),new Vector3(sign*3.25f,3.9f,zs[z+1]),
                            new Vector3(sign*3,4,zs[z+1]),new Vector3(sign*3,4,zs[z]),normal);
                    }
                    continue;
                }
                source.Quad(new Vector3(-3, 3, zs[z]), new Vector3(-3, 3, zs[z + 1]),
                    new Vector3(-3, 4, zs[z + 1]), new Vector3(-3, 4, zs[z]), Vector3.left);
                source.Quad(new Vector3(3, 3, zs[z]), new Vector3(3, 3, zs[z + 1]),
                    new Vector3(3, 4, zs[z + 1]), new Vector3(3, 4, zs[z]), Vector3.right);
            }
            int[] endFaces=Enumerable.Range(endStart,source.FaceCount-endStart).ToArray();
            AddRim(source, -2.5f, -1.9f, -2.4f, -2);
            AddRim(source, 1.9f, 2.5f, 2, 2.4f);
            int[] slabFaces = Enumerable.Range(0, source.FaceCount).ToArray();
            var supportMin = new[] { new Vector3(-2.4f, 0, .4f), new Vector3(2, 0, .4f) };
            var supportMax = new[] { new Vector3(-2, 2.9f, .75f), new Vector3(2.4f, 2.9f, .75f) };
            if (lowerSupport) {
                supportMin = supportMin.Concat(new[] { new Vector3(-.2f, 0, .4f) }).ToArray();
                supportMax = supportMax.Concat(new[] { new Vector3(.2f, 1, .75f) }).ToArray();
            }
            var supportFaces = Enumerable.Range(0, supportMin.Length).Select(i =>
                source.Box(supportMin[i], supportMax[i], closedSourceSupports || i == 2)).ToArray();

            Matrix4x4 instance = capture ?? Matrix4x4.identity;
            // (x,y,z) -> (y,z,x) is an orientation-preserving local-axis permutation.
            Matrix4x4 permutation = Matrix4x4.identity;
            if (permuteLocalAxes) {
                permutation.SetColumn(0, new Vector4(0, 0, 1, 0));
                permutation.SetColumn(1, new Vector4(1, 0, 0, 0));
                permutation.SetColumn(2, new Vector4(0, 1, 0, 0));
            }
            Matrix4x4 canonicalToCapture = instance * permutation;
            var input = new StructureProxyInput {
                Positions = source.Positions.Select(canonicalToCapture.MultiplyPoint3x4).ToArray(),
                Indices = source.Indices.ToArray(),
                FaceOwners = Enumerable.Repeat(0, source.FaceCount).ToArray(),
                FaceLocalTriangleIds = Enumerable.Range(0, source.FaceCount).ToArray(),
                SourceTriangleIds = Enumerable.Range(0, source.FaceCount).Select(i => 101 + i * 7).ToArray(),
                Owners = new[] { new StructureProxySourceOwner {
                    LocalToCapture = instance, SourceMeshId = "synthetic-owner", GeometrySignature = "array-fixture"
                } },
                Up = canonicalToCapture.MultiplyVector(Vector3.up).normalized
            };
            if (canonicalToCapture.determinant < 0) ReverseWinding(input.Indices);
            var fixture = new Fixture { Input = input, RoofFaces = roofFaces,EndFaces=endFaces,
                CanonicalToCapture = canonicalToCapture };
            fixture.Supports = supportFaces.Select((faces, i) => GeneratedSupport(input, faces,
                supportMin[i], supportMax[i], canonicalToCapture, otherDiagonal)).ToArray();
            var slab = Candidate(input, slabFaces); slab.IsMeasuredSlab = true;
            fixture.Owner = Candidate(input, Enumerable.Range(0, source.FaceCount).ToArray());
            fixture.Owner.Kind = "MeasuredStructuralParts";
            fixture.Owner.StructuralRole = "MeasuredStructuralAssembly";
            fixture.Owner.MeasuredParts = fixture.Supports.Concat(new[] { slab }).ToArray();
            foreach (var part in fixture.Owner.MeasuredParts.Concat(new[] { fixture.Owner })) {
                part.MeasuredLocalToCapture = instance;
                part.MeasuredUpAxis = permuteLocalAxes ? 0 : 1;
                part.MeasuredDepthAxis = permuteLocalAxes ? 1 : 2;
                part.MeasuredDepthSign = 1;
                part.MeasuredLocalErrorLimit = .01f;
            }
            var roof = new Geometry(); Horizontal(roof, -3, 3, 0, 1, 4, Vector3.up);
            int[] roofIndices = roof.Indices.ToArray();
            if (canonicalToCapture.determinant < 0) ReverseWinding(roofIndices);
            fixture.Primary = new StructureProxyResult {
                Positions = roof.Positions.Select(canonicalToCapture.MultiplyPoint3x4).ToArray(), Indices = roofIndices,
                TrianglePatchIds = new[] { "retained-roof", "retained-roof" },
                Patches = new[] { new StructureProxyPatchReport { Id = "retained-roof", OutputTriangles = 2,
                    Normal = canonicalToCapture.inverse.transpose.MultiplyVector(Vector3.up).normalized } },
                SourceTriangles = source.FaceCount, OmittedTriangles = source.FaceCount - roofFaces.Length,
                PersistentEvidence = new StructureProxyPersistentReport {
                    PatchOwnerIds = new[] { new[] { 0 } },
                    PatchSourceTriangleIds = new[] { roofFaces.Select(f => input.SourceTriangleIds[f]).ToArray() },
                    PatchReasons = new[] { "Retained synthetic roof" }
                }
            };
            return fixture;
        }

        static void Horizontal(Geometry geometry, float left, float right, float rear, float front,
            float height, Vector3 normal) => geometry.Quad(new Vector3(left, height, rear),
                new Vector3(right, height, rear), new Vector3(right, height, front),
                new Vector3(left, height, front), normal);

        static void AddRim(Geometry source, float highLeft, float highRight, float lowLeft, float lowRight)
        {
            source.Quad(new Vector3(highLeft, 3, .4f), new Vector3(highLeft, 3, .85f),
                new Vector3(lowLeft, 2.9f, .75f), new Vector3(lowLeft, 2.9f, .4f), Vector3.left + Vector3.down);
            source.Quad(new Vector3(highRight, 3, .4f), new Vector3(highRight, 3, .85f),
                new Vector3(lowRight, 2.9f, .75f), new Vector3(lowRight, 2.9f, .4f), Vector3.right + Vector3.down);
            source.Quad(new Vector3(highLeft, 3, .85f), new Vector3(highRight, 3, .85f),
                new Vector3(lowRight, 2.9f, .75f), new Vector3(lowLeft, 2.9f, .75f), Vector3.forward + Vector3.down);
        }

        static StructureProxyInstancePrimitiveCandidate Candidate(StructureProxyInput input, int[] faces)
        {
            var positions = new List<Vector3>(); var normals = new List<Vector3>();
            var indices = new List<int>();
            foreach (int face in faces) {
                var a = input.Positions[input.Indices[face * 3]];
                var b = input.Positions[input.Indices[face * 3 + 1]];
                var c = input.Positions[input.Indices[face * 3 + 2]];
                var normal = Vector3.Cross(b - a, c - a).normalized;
                foreach (var point in new[] { a, b, c }) {
                    indices.Add(positions.Count); positions.Add(point); normals.Add(normal);
                }
            }
            return new StructureProxyInstancePrimitiveCandidate {
                OwnerId = 0, Kind = "MeasuredPrism4", StructuralRole = "SubstantialVerticalSupport",
                Positions = positions.ToArray(), Normals = normals.ToArray(), Indices = indices.ToArray(),
                SourceTriangleIds = faces.Select(f => input.SourceTriangleIds[f]).ToArray(),
                InputTriangleIndices = (int[])faces.Clone(),
                TriangleInputTriangleIndices = faces.Select(f => new[] { f }).ToArray()
            };
        }

        static StructureProxyInstancePrimitiveCandidate GeneratedSupport(StructureProxyInput input, int[] faces,
            Vector3 min, Vector3 max, Matrix4x4 transform, bool otherDiagonal)
        {
            var support = Candidate(input, faces);
            if (faces.Length == 12) return support; // The closed-source negative fixture already contains its cap.
            var cap = new Geometry(otherDiagonal);
            Horizontal(cap, min.x, max.x, min.z, max.z, max.y, Vector3.up);
            var capPositions = cap.Positions.Select(transform.MultiplyPoint3x4).ToArray();
            var capIndices = cap.Indices.ToArray();
            if (transform.determinant < 0) ReverseWinding(capIndices);
            var positions = new List<Vector3>(support.Positions);
            var normals = new List<Vector3>(support.Normals);
            var indices = new List<int>(support.Indices);
            for (int i = 0; i < capIndices.Length; i += 3) {
                var a = capPositions[capIndices[i]];
                var b = capPositions[capIndices[i + 1]];
                var c = capPositions[capIndices[i + 2]];
                var normal = Vector3.Cross(b - a, c - a).normalized;
                foreach (var point in new[] { a, b, c }) {
                    indices.Add(positions.Count); positions.Add(point); normals.Add(normal);
                }
            }
            support.Positions = positions.ToArray(); support.Normals = normals.ToArray(); support.Indices = indices.ToArray();
            // A fitted cap has no invented source face ID. Its claim is the real support domain;
            // removing that generated face must not erase source claims still held by retained sides.
            support.TriangleInputTriangleIndices = support.TriangleInputTriangleIndices.Concat(
                Enumerable.Range(0, 2).Select(_ => (int[])faces.Clone())).ToArray();
            return support;
        }

        static void ReverseWinding(int[] indices)
        {
            for (int i = 0; i < indices.Length; i += 3) {
                int saved = indices[i + 1]; indices[i + 1] = indices[i + 2]; indices[i + 2] = saved;
            }
        }

        static Action Snapshot(Fixture fixture)
        {
            var checks = new List<Action>();
            Save(checks, fixture.Input.Positions, () => fixture.Input.Positions);
            Save(checks, fixture.Input.Indices, () => fixture.Input.Indices);
            Save(checks, fixture.Input.FaceOwners, () => fixture.Input.FaceOwners);
            Save(checks, fixture.Input.SourceTriangleIds, () => fixture.Input.SourceTriangleIds);
            Save(checks, fixture.Input.FaceLocalTriangleIds, () => fixture.Input.FaceLocalTriangleIds);
            Save(checks, fixture.Primary.Positions, () => fixture.Primary.Positions);
            Save(checks, fixture.Primary.Indices, () => fixture.Primary.Indices);
            Save(checks, fixture.Primary.TrianglePatchIds, () => fixture.Primary.TrianglePatchIds);
            if (fixture.Primary.PersistentEvidence != null) {
                foreach (var ids in fixture.Primary.PersistentEvidence.PatchSourceTriangleIds ?? Array.Empty<int[]>())
                    Save(checks, ids, () => ids);
                foreach (var ids in fixture.Primary.PersistentEvidence.PatchOwnerIds ?? Array.Empty<int[]>())
                    Save(checks, ids, () => ids);
            }
            foreach (var part in fixture.Owner.MeasuredParts.Concat(new[] { fixture.Owner })) {
                Save(checks, part.Positions, () => part.Positions); Save(checks, part.Normals, () => part.Normals);
                Save(checks, part.Indices, () => part.Indices);
                Save(checks, part.SourceTriangleIds, () => part.SourceTriangleIds);
                Save(checks, part.InputTriangleIndices, () => part.InputTriangleIndices);
                foreach (var ids in part.TriangleInputTriangleIndices ?? Array.Empty<int[]>()) Save(checks, ids, () => ids);
            }
            return () => { foreach (var check in checks) check(); };
        }

        static void Save<T>(List<Action> checks, T[] original, Func<T[]> current)
        {
            if (original == null) { checks.Add(() => Assert.IsNull(current())); return; }
            var copy = (T[])original.Clone();
            checks.Add(() => { Assert.AreSame(original, current(), "Input array identity changed.");
                CollectionAssert.AreEqual(copy, current(), "Input array contents changed."); });
        }

        static bool TryExtract(Fixture f, out StructureProxyMeasuredProfile.Extraction extraction,
            out string reason, CancellationToken token = default) => StructureProxyMeasuredProfile.TryExtract(
                f.Input, f.Primary, f.Owner, f.Supports, f.Settings, token, out extraction, out reason);

        static StructureProxyMeasuredProfile.Extraction Extract(Fixture f)
        {
            Assert.IsTrue(TryExtract(f, out var extraction, out string reason), reason);
            Assert.IsNotNull(extraction);
            return extraction;
        }

        static void RejectExtraction(Fixture f)
        {
            var unchanged = Snapshot(f);
            Assert.IsFalse(TryExtract(f, out var extraction, out string reason));
            Assert.IsNull(extraction, "A failed extraction must not publish partial contours.");
            Assert.IsNotEmpty(reason);
            unchanged();
        }

        static StructureProxyInstancePrimitiveCandidate Slab(Fixture f) =>
            f.Owner.MeasuredParts.Single(p => p.IsMeasuredSlab);

        static Vector3[] Canonical(Fixture f, IEnumerable<Vector3> points) =>
            points.Select(f.CanonicalToCapture.inverse.MultiplyPoint3x4).ToArray();

        static float ProjectedArea(Vector3[] loop)
        {
            float twiceArea = 0;
            for (int i = 0; i < loop.Length; ++i) {
                var a = loop[i]; var b = loop[(i + 1) % loop.Length];
                twiceArea += a.x * b.z - b.x * a.z;
            }
            return Mathf.Abs(twiceArea) * .5f;
        }

        static bool ContainsProjectedPoint(Vector3[] loop, float x, float z)
        {
            bool inside = false;
            for (int i = 0, j = loop.Length - 1; i < loop.Length; j = i++) {
                var a = loop[i]; var b = loop[j];
                if ((a.z > z) != (b.z > z) && x < (b.x - a.x) * (z - a.z) / (b.z - a.z) + a.x)
                    inside = !inside;
            }
            return inside;
        }

        static IEnumerable<Vector3> ExtractedPoints(StructureProxyMeasuredProfile.Extraction extraction) =>
            extraction.UndersideBoundary.Concat(extraction.FrontLowerBoundary)
                .Concat(extraction.UndersideFrontBoundary).Concat(extraction.RimHighChains.SelectMany(c => c))
                .Concat(extraction.RimSourceLowChains.SelectMany(c => c)).Concat(extraction.EndRearChains.SelectMany(c => c));

        [Test]
        public void ExtractsConcaveUndersideWithoutFillingRearOpenBays()
        {
            var f = CreateFixture(); var e = Extract(f);
            var loop = Canonical(f, e.UndersideBoundary);
            Assert.GreaterOrEqual(loop.Length, 12);
            Assert.That(ProjectedArea(loop), Is.EqualTo(6f - 2f * .6f * .85f).Within(.0001f));
            Assert.IsTrue(loop.All(p => Mathf.Abs(p.y - 3) < .0001f));
            Assert.IsTrue(ContainsProjectedPoint(loop, 0, .5f));
            Assert.IsTrue(ContainsProjectedPoint(loop, -2.2f, .95f));
            Assert.IsFalse(ContainsProjectedPoint(loop, -2.2f, .2f));
            Assert.IsFalse(ContainsProjectedPoint(loop, 2.2f, .2f));
            Assert.Greater(e.Work, 0); Assert.LessOrEqual(e.Work, f.Settings.MaxPlaneComparisons);
            Assert.IsNotEmpty(e.Diagnostic);
        }

        [Test]
        public void ExtractsTwoOpenFourCornerHighAndLowRimChains()
        {
            var f = CreateFixture(); var e = Extract(f);
            Assert.AreEqual(2, e.RimHighChains.Length); Assert.AreEqual(2, e.RimSourceLowChains.Length);
            CollectionAssert.AreEquivalent(new[] { 0, 1 }, e.RimSupportIndices);
            for (int i = 0; i < 2; ++i) {
                var high = Canonical(f, e.RimHighChains[i]); var low = Canonical(f, e.RimSourceLowChains[i]);
                Assert.AreEqual(4, high.Length); Assert.AreEqual(4, low.Length);
                Assert.IsTrue(high.All(p => Mathf.Abs(p.y - 3) < .0001f));
                Assert.IsTrue(low.All(p => Mathf.Abs(p.y - 2.9f) < .0001f));
                Assert.That(high[0].z, Is.EqualTo(.4f).Within(.0001f));
                Assert.That(high[3].z, Is.EqualTo(.4f).Within(.0001f));
                Assert.That(low[0].z, Is.EqualTo(.4f).Within(.0001f));
                Assert.That(low[3].z, Is.EqualTo(.4f).Within(.0001f));
                Assert.That(high.Max(p => p.z), Is.EqualTo(.85f).Within(.0001f));
                Assert.That(low.Max(p => p.z), Is.EqualTo(.75f).Within(.0001f));
                Assert.AreEqual(6, e.RimInputTriangleIndices[i].Length);
            }
        }

        [Test]
        public void ForwardBoundariesShareTheActualSourceUndersideEdge()
        {
            var f = CreateFixture(); var e = Extract(f);
            var lower = Canonical(f, e.FrontLowerBoundary); var front = Canonical(f, e.UndersideFrontBoundary);
            Assert.AreEqual(2, lower.Length); Assert.AreEqual(2, front.Length);
            CollectionAssert.AreEqual(lower, front);
            Assert.That(lower[0].x, Is.EqualTo(-3f).Within(.0001f));
            Assert.That(lower[1].x, Is.EqualTo(3f).Within(.0001f));
            Assert.IsTrue(lower.All(p => Mathf.Abs(p.y - 3) < .0001f && Mathf.Abs(p.z - 1) < .0001f));
        }

        [Test]
        public void OpenRearEndsRemainSourceBoundarySeedsRatherThanInventedWalls()
        {
            var f = CreateFixture(); var e = Extract(f);
            Assert.AreEqual(2, e.EndRearChains.Length);
            var ends = e.EndRearChains.SelectMany(c => Canonical(f, c)).ToArray();
            Assert.AreEqual(2, ends.Length, "This source has no sloping end extension beyond its rear seed.");
            CollectionAssert.AreEquivalent(new[] { new Vector3(-3, 3, 0), new Vector3(3, 3, 0) }, ends);
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void ExtractionChoosesOuterSideChainAttachedToUndersideFrontEndpoint(bool mirrored, bool otherDiagonal)
        {
            var transform = mirrored ? Matrix4x4.TRS(new Vector3(-4, 8, 2), Quaternion.Euler(11, 31, 7),
                new Vector3(-2, 1.3f, .7f)) : Matrix4x4.identity;
            var f = CreateFixture(transform, otherDiagonal, interiorReturns: true);
            var unchanged = Snapshot(f); var e = Extract(f);
            unchanged();
            Assert.AreEqual(2, e.EndRearChains.Length);
            var ends = e.EndRearChains.SelectMany(c => Canonical(f, c)).ToArray();
            Assert.AreEqual(2, ends.Length);
            foreach (var expected in new[] { new Vector3(-3, 3, 0), new Vector3(3, 3, 0) })
                Assert.IsTrue(ends.Any(p => Vector3.Distance(p, expected) < .0001f));
            var underside = Canonical(f, e.UndersideBoundary);
            foreach (float x in new[] { -1.9f, 1.9f }) {
                Assert.IsTrue(underside.Any(p => Vector3.Distance(p, new Vector3(x, 3, 0)) < .0001f));
                Assert.IsTrue(underside.Any(p => Vector3.Distance(p, new Vector3(x, 3, .4f)) < .0001f));
            }
            Assert.That(ProjectedArea(underside), Is.EqualTo(4.98f).Within(.0001f),
                "Choosing outer side chains must not remove the interior return boundaries from the underside.");
        }

        [Test]
        public void ExtractedDomainsNeverBorrowPrimaryOrAcceptedSupportClaims()
        {
            var f = CreateFixture(); var e = Extract(f);
            var forbidden = new HashSet<int>(f.RoofFaces.Concat(f.Supports.SelectMany(s => s.InputTriangleIndices)));
            var underside = new HashSet<int>(e.UndersideInputTriangleIndices);
            Assert.AreEqual(22, underside.Count);
            foreach (var faces in e.RimInputTriangleIndices.Concat(new[] { e.UndersideInputTriangleIndices })) {
                Assert.IsNotEmpty(faces); Assert.AreEqual(faces.Length, faces.Distinct().Count());
                Assert.IsFalse(faces.Any(forbidden.Contains));
                Assert.IsTrue(faces.All(t => t >= 0 && t < f.Input.Indices.Length / 3));
            }
            Assert.IsFalse(e.RimInputTriangleIndices.SelectMany(c => c).Any(underside.Contains));
            Assert.AreEqual(12, e.RimInputTriangleIndices.SelectMany(c => c).Distinct().Count());
        }

        [Test]
        public void SuccessfulExtractionKeepsEverySourcePrimaryAndSupportArrayUnchanged()
        {
            var f = CreateFixture(); var unchanged = Snapshot(f);
            Extract(f); unchanged();
            Assert.IsTrue(f.Supports.All(s => s.Indices.Length == 36), "Extraction cannot commit cap omissions.");
        }

        [Test]
        public void EveryExtractedCornerIsAnExactSourcePosition()
        {
            var f = CreateFixture(); var e = Extract(f);
            var source = new HashSet<Vector3>(f.Input.Positions);
            Assert.IsTrue(ExtractedPoints(e).All(source.Contains), "Recognition cannot synthesize construction vertices.");
        }

        [Test]
        public void RepeatedExtractionHasDeterministicBoundariesAndSourceDomains()
        {
            var f = CreateFixture(); var a = Extract(f); var b = Extract(f);
            CollectionAssert.AreEqual(a.UndersideBoundary, b.UndersideBoundary);
            CollectionAssert.AreEqual(a.UndersideInputTriangleIndices, b.UndersideInputTriangleIndices);
            CollectionAssert.AreEqual(a.RimSupportIndices, b.RimSupportIndices);
            for (int i = 0; i < a.RimHighChains.Length; ++i) {
                CollectionAssert.AreEqual(a.RimHighChains[i], b.RimHighChains[i]);
                CollectionAssert.AreEqual(a.RimSourceLowChains[i], b.RimSourceLowChains[i]);
                CollectionAssert.AreEqual(a.RimInputTriangleIndices[i], b.RimInputTriangleIndices[i]);
            }
        }

        [Test]
        public void AlternateSourceDiagonalsPreserveContoursAndOpenRimCorners()
        {
            var a = Extract(CreateFixture()); var b = Extract(CreateFixture(otherDiagonal: true));
            CollectionAssert.AreEquivalent(a.UndersideBoundary, b.UndersideBoundary);
            CollectionAssert.AreEquivalent(a.FrontLowerBoundary, b.FrontLowerBoundary);
            CollectionAssert.AreEquivalent(a.RimHighChains.SelectMany(c => c), b.RimHighChains.SelectMany(c => c));
            CollectionAssert.AreEquivalent(a.RimSourceLowChains.SelectMany(c => c), b.RimSourceLowChains.SelectMany(c => c));
            Assert.AreEqual(a.UndersideInputTriangleIndices.Length, b.UndersideInputTriangleIndices.Length);
        }

        [Test]
        public void RenamingOwnerAndStableSourceIdsDoesNotChangeRecognition()
        {
            var f = CreateFixture(); var reference = Extract(CreateFixture());
            f.Input.Owners[0].SourceMeshId = "nonsemantic-renamed-owner";
            f.Input.Owners[0].GeometrySignature = "unrelated-label";
            for (int i = 0; i < f.Input.SourceTriangleIds.Length; ++i) f.Input.SourceTriangleIds[i] = 50000 - i * 13;
            foreach (var part in f.Owner.MeasuredParts.Concat(new[] { f.Owner }))
                part.SourceTriangleIds = part.InputTriangleIndices.Select(t => f.Input.SourceTriangleIds[t]).ToArray();
            f.Primary.PersistentEvidence.PatchSourceTriangleIds[0] = f.RoofFaces.Select(t => f.Input.SourceTriangleIds[t]).ToArray();
            var e = Extract(f);
            CollectionAssert.AreEqual(reference.UndersideBoundary, e.UndersideBoundary);
            CollectionAssert.AreEqual(reference.UndersideInputTriangleIndices, e.UndersideInputTriangleIndices);
            CollectionAssert.AreEqual(reference.RimSupportIndices, e.RimSupportIndices);
        }

        [Test]
        public void SlabMeasuredAxesSupportLocalAxisPermutation()
        {
            var f = CreateFixture(permuteLocalAxes: true); var e = Extract(f);
            Assert.AreEqual(0, Slab(f).MeasuredUpAxis); Assert.AreEqual(1, Slab(f).MeasuredDepthAxis);
            Assert.That(ProjectedArea(Canonical(f, e.UndersideBoundary)), Is.EqualTo(4.98f).Within(.0001f));
            Assert.IsTrue(Canonical(f, e.RimSourceLowChains.SelectMany(c => c)).All(p => Mathf.Abs(p.y - 2.9f) < .0001f));
        }

        [Test]
        public void AggregateFrameMayBeUnsetWhenTheSingleMeasuredSlabHasAValidFrame()
        {
            var f = CreateFixture();
            f.Owner.MeasuredUpAxis = -1; f.Owner.MeasuredDepthAxis = -1; f.Owner.MeasuredDepthSign = 0;
            f.Owner.MeasuredLocalToCapture = default; f.Owner.MeasuredLocalErrorLimit = 0;
            var e = Extract(f);
            Assert.AreEqual(2, e.RimHighChains.Length);
            Assert.That(ProjectedArea(e.UndersideBoundary), Is.EqualTo(4.98f).Within(.0001f));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void CaptureTranslationRotationAndNonuniformMirrorPreserveLocalContours(int transformKind)
        {
            Matrix4x4 transform;
            switch (transformKind) {
                case 0: transform = Matrix4x4.Translate(new Vector3(17, -9, 23)); break;
                case 1: transform = Matrix4x4.TRS(new Vector3(3, 7, -4), Quaternion.Euler(23, 41, 13), Vector3.one); break;
                case 2: transform = Matrix4x4.TRS(new Vector3(-4, 8, 2), Quaternion.Euler(11, 31, 7), new Vector3(-2, 1.3f, .7f)); break;
                default: transform = Matrix4x4.TRS(new Vector3(2, -3, 5), Quaternion.Euler(19, -28, 5), new Vector3(.65f, 1.7f, 2.1f)); break;
            }
            var f = CreateFixture(transform); var unchanged = Snapshot(f); var e = Extract(f); unchanged();
            var loop = Canonical(f, e.UndersideBoundary);
            Assert.That(ProjectedArea(loop), Is.EqualTo(4.98f).Within(.001f));
            Assert.IsTrue(loop.All(p => Mathf.Abs(p.y - 3) < .001f));
            Assert.IsFalse(ContainsProjectedPoint(loop, -2.2f, .2f));
            Assert.IsFalse(ContainsProjectedPoint(loop, 2.2f, .2f));
            Assert.IsTrue(Canonical(f, e.RimSourceLowChains.SelectMany(c => c)).All(p => Mathf.Abs(p.y - 2.9f) < .001f));
        }

        [Test]
        public void ReorderedAcceptedSupportsRetainPassedArrayCorrespondence()
        {
            var f = CreateFixture(); Array.Reverse(f.Supports); var e = Extract(f);
            CollectionAssert.AreEquivalent(new[] { 0, 1 }, e.RimSupportIndices);
            for (int i = 0; i < e.RimHighChains.Length; ++i) {
                float highCenter = e.RimHighChains[i].Average(p => p.x);
                float supportCenter = f.Supports[e.RimSupportIndices[i]].Positions.Average(p => p.x);
                Assert.That(highCenter, Is.EqualTo(supportCenter).Within(.0001f));
            }
        }

        [TestCase(-1, 2, 1)]
        [TestCase(1, -1, 1)]
        [TestCase(1, 1, 1)]
        [TestCase(1, 2, 0)]
        public void InvalidSingleSlabFrameFailsEvenWhenAggregateFrameIsValid(int up, int depth, int sign)
        {
            var f = CreateFixture(); var slab = Slab(f);
            slab.MeasuredUpAxis = up; slab.MeasuredDepthAxis = depth; slab.MeasuredDepthSign = sign;
            RejectExtraction(f);
        }

        [Test]
        public void SingularSlabTransformFailsWithoutMutatingAnyInput()
        {
            var f = CreateFixture(); Slab(f).MeasuredLocalToCapture = Matrix4x4.Scale(new Vector3(1, 0, 1));
            RejectExtraction(f);
        }

        [Test]
        public void MultipleMeasuredSlabsMakeTheFrameAmbiguous()
        {
            var f = CreateFixture(); f.Supports[0].IsMeasuredSlab = true; RejectExtraction(f);
        }

        [Test]
        public void MissingMeasuredSlabDoesNotBorrowTheAggregateFrame()
        {
            var f = CreateFixture(); Slab(f).IsMeasuredSlab = false; RejectExtraction(f);
        }

        [Test]
        public void PrimaryWithoutSourceAttributionFailsClosed()
        {
            var f = CreateFixture(); f.Primary.PersistentEvidence.PatchSourceTriangleIds = null; RejectExtraction(f);
        }

        [Test]
        public void TruncatedSourceIdsFailBeforePublishingContours()
        {
            var f = CreateFixture(); f.Input.SourceTriangleIds = f.Input.SourceTriangleIds.Take(3).ToArray();
            RejectExtraction(f);
        }

        [Test]
        public void UnknownPrimarySourceClaimIsRejected()
        {
            var f = CreateFixture(); f.Primary.PersistentEvidence.PatchSourceTriangleIds[0][0] = int.MaxValue;
            RejectExtraction(f);
        }

        [Test]
        public void DuplicateStableSourceIdsAreAmbiguousAndRejected()
        {
            var f = CreateFixture(); f.Input.SourceTriangleIds[1] = f.Input.SourceTriangleIds[0]; RejectExtraction(f);
        }

        [Test]
        public void InvalidSupportSourceClaimCannotBorrowAnotherDomain()
        {
            var f = CreateFixture(); f.Supports[0].InputTriangleIndices[0] = f.Input.Indices.Length / 3 + 9;
            RejectExtraction(f);
        }

        [Test]
        public void ExhaustedWorkBudgetRejectsWithoutPublishingPartialContours()
        {
            var f = CreateFixture(); f.Settings.MaxPlaneComparisons = 1; RejectExtraction(f);
        }

        [Test]
        public void CancelledExtractionReturnsNoPartialResultAndDoesNotMutateInputs()
        {
            var f = CreateFixture(); var unchanged = Snapshot(f);
            using (var cancellation = new CancellationTokenSource()) {
                cancellation.Cancel();
                Assert.IsFalse(TryExtract(f, out var e, out string reason, cancellation.Token));
                Assert.IsNull(e); Assert.IsNotEmpty(reason);
            }
            unchanged();
        }

        [Test]
        public void NoAcceptedSupportsCannotSupplyRimCorrespondence()
        {
            var f = CreateFixture(); f.Supports = Array.Empty<StructureProxyInstancePrimitiveCandidate>();
            RejectExtraction(f);
        }

        [Test]
        public void ExtractionCannotBypassTheAtomicProofWorkBudget()
        {
            var f = CreateFixture(); var extraction = Extract(f); var unchanged = Snapshot(f);
            f.Settings.MaxPlaneComparisons = extraction.Work;
            Assert.IsFalse(StructureProxyMeasuredProfile.TryBuild(f.Input, f.Primary, f.Owner, f.Supports,
                f.Settings, CancellationToken.None, out var proposal, out string reason));
            Assert.IsNull(proposal); Assert.IsNotEmpty(reason);
            unchanged();
            Assert.IsTrue(f.Supports.All(s => s.Indices.Length == 36), "Staged extraction must not remove generated caps.");
        }

        static bool TryConstructDiagnostic(Fixture f, out StructureProxyMeasuredProfile.DiagnosticGeometry diagnostic,
            out string reason, CancellationToken token = default) => StructureProxyMeasuredProfile.TryConstructDiagnostic(
                f.Input, f.Primary, f.Owner, f.Supports, f.Settings, token, out diagnostic, out reason);

        static StructureProxyMeasuredProfile.DiagnosticGeometry ConstructDiagnostic(Fixture f)
        {
            Assert.IsTrue(TryConstructDiagnostic(f, out var diagnostic, out string reason), reason);
            Assert.IsNotNull(diagnostic); Assert.IsNotNull(diagnostic.Mesh); Assert.IsNotNull(diagnostic.Contours);
            Assert.IsNotNull(diagnostic.Domains);
            return diagnostic;
        }

        static int EdgeIncidence(StructureProxyInstancePrimitiveCandidate mesh, int a, int b)
        {
            int incidence = 0;
            for (int i = 0; i < mesh.Indices.Length; i += 3)
                for (int k = 0; k < 3; ++k) {
                    int start = mesh.Indices[i + k], end = mesh.Indices[i + (k + 1) % 3];
                    if ((start == a && end == b) || (start == b && end == a)) ++incidence;
                }
            return incidence;
        }

        [Test]
        public void DiagnosticConstructsOnlyTheConcaveUndersideAndTwoOpenRims()
        {
            var f = CreateFixture(); var d = ConstructDiagnostic(f);
            Assert.AreEqual("MeasuredProfileDiagnostic", d.Mesh.Kind);
            Assert.AreEqual(3, d.Domains.Length);
            Assert.AreEqual(1, d.Domains.Count(domain => domain.Kind == "underside"));
            Assert.AreEqual(2, d.Domains.Count(domain => domain.Kind == "rim"));
            Assert.AreEqual(d.Contours.UndersideBoundary.Length - 2 + 12, d.Mesh.Indices.Length / 3,
                "The simple underside uses n-2 triangles and the two three-sided rims use six each.");
            Assert.AreEqual(d.Mesh.Indices.Length, d.Domains.Sum(domain => domain.Indices.Length));
            var local = Canonical(f, d.Mesh.Positions);
            Assert.IsTrue(local.All(p => p.y >= 2.8999f && p.y <= 3.0001f),
                "This stage cannot construct roof, forward wall, or raised end geometry.");
        }

        [Test]
        public void DiagnosticStageIsExplicitlyPartialAndClaimsNoContinuousProof()
        {
            var d = ConstructDiagnostic(CreateFixture());
            Assert.AreEqual("underside-and-rims", d.Stage);
            Assert.IsFalse(d.Mesh.HasContinuousSurfaceErrorBound);
            Assert.IsTrue(d.Domains.All(domain => !domain.HasContinuousSurfaceErrorBound),
                "Constructed diagnostic geometry is not a continuous distance certificate.");
        }

        [Test]
        public void DiagnosticTrianglesCarryOnlyTheirOwnPhysicalSourceDomain()
        {
            var f = CreateFixture(); var d = ConstructDiagnostic(f);
            var expected = d.Contours.RimInputTriangleIndices.Concat(new[] { d.Contours.UndersideInputTriangleIndices }).ToArray();
            var forbidden = new HashSet<int>(f.RoofFaces.Concat(f.Supports.SelectMany(s => s.InputTriangleIndices)));
            foreach (var domain in d.Domains) {
                int[] own = domain.Kind == "underside" ? d.Contours.UndersideInputTriangleIndices :
                    d.Contours.RimInputTriangleIndices.Single(faces => new HashSet<int>(faces).SetEquals(domain.InputTriangleIndices));
                CollectionAssert.AreEquivalent(own, domain.InputTriangleIndices);
                Assert.AreEqual(domain.Indices.Length / 3, domain.TriangleInputTriangleIndices.Length);
                foreach (var claims in domain.TriangleInputTriangleIndices) CollectionAssert.AreEquivalent(own, claims);
                CollectionAssert.AreEquivalent(own.Select(t => f.Input.SourceTriangleIds[t]), domain.SourceTriangleIds);
            }
            Assert.AreEqual(d.Mesh.Indices.Length / 3, d.Mesh.TriangleInputTriangleIndices.Length);
            foreach (var claims in d.Mesh.TriangleInputTriangleIndices) {
                Assert.IsNotEmpty(claims); Assert.IsFalse(claims.Any(forbidden.Contains));
                Assert.IsTrue(expected.Any(own => new HashSet<int>(own).SetEquals(claims)),
                    "An aggregate triangle must retain one physical domain, not the union of all claims.");
            }
            CollectionAssert.AreEquivalent(expected.SelectMany(claims => claims).Distinct(), d.Mesh.InputTriangleIndices);
            CollectionAssert.AreEquivalent(d.Mesh.InputTriangleIndices.Select(t => f.Input.SourceTriangleIds[t]), d.Mesh.SourceTriangleIds);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DiagnosticHighChainsAreSharedIndexedSeamsWithTwoIncidentFaces(bool otherDiagonal)
        {
            var d = ConstructDiagnostic(CreateFixture(otherDiagonal: otherDiagonal));
            foreach (var chain in d.Contours.RimHighChains) {
                var vertices = chain.Select(point => {
                    var matches = Enumerable.Range(0, d.Mesh.Positions.Length).Where(i => d.Mesh.Positions[i].Equals(point)).ToArray();
                    Assert.AreEqual(1, matches.Length, "A seam corner must be one shared indexed vertex.");
                    return matches[0];
                }).ToArray();
                for (int i = 1; i < vertices.Length; ++i)
                    Assert.AreEqual(2, EdgeIncidence(d.Mesh, vertices[i - 1], vertices[i]),
                        "Every complete high-chain segment must join one underside triangle and one rim triangle.");
            }
        }

        [Test]
        public void DiagnosticLowerChainsUseExactAcceptedSupportTopCorners()
        {
            var f = CreateFixture(); var d = ConstructDiagnostic(f);
            var expected = f.Supports.SelectMany(s => s.Positions).Where(p => Mathf.Abs(p.y - 2.9f) < .0001f).Distinct().ToArray();
            var actual = d.Mesh.Positions.Where(p => p.y < 2.95f).Distinct().ToArray();
            Assert.AreEqual(8, expected.Length);
            CollectionAssert.AreEquivalent(expected, actual,
                "Diagnostic lower chains must use accepted support corners exactly, without speculative fitting.");
            foreach (var chain in d.Contours.RimSourceLowChains)
                foreach (var point in chain) CollectionAssert.Contains(actual, point);
        }

        [Test]
        public void DiagnosticLeavesTheRearRimsAndUndersideBaysOpen()
        {
            var f = CreateFixture(); var d = ConstructDiagnostic(f);
            var bvh = new TriangleBvh(d.Mesh.Positions, d.Mesh.Indices);
            foreach (float x in new[] { -2.2f, 2.2f }) {
                Assert.Less(bvh.Raycast(new Vector3(x, 3.2f, .2f), Vector3.down, .6f).triangleIndex, 0);
                Assert.Less(bvh.Raycast(new Vector3(x, 2.95f, .2f), Vector3.forward, .45f).triangleIndex, 0,
                    "There is no fourth rear cap face.");
                Assert.GreaterOrEqual(bvh.Raycast(new Vector3(x, 2.95f, 1), Vector3.back, .3f).triangleIndex, 0,
                    "The open rear must not be achieved by omitting the actual front rim.");
            }
        }

        [Test]
        public void DiagnosticConstructionDoesNotCommitCapOmissionsOrMutateInputs()
        {
            var f = CreateFixture(); var unchanged = Snapshot(f); var d = ConstructDiagnostic(f); unchanged();
            Assert.AreNotSame(f.Owner, d.Mesh);
            Assert.IsTrue(f.Supports.All(s => s.Indices.Length == 36));
            unchanged();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DiagnosticCaptureNormalsAndPositiveAreaSurviveNonuniformMirror(bool mirrored)
        {
            var transform = Matrix4x4.TRS(new Vector3(-4, 8, 2), Quaternion.Euler(11, 31, 7),
                new Vector3(mirrored ? -2 : 2, 1.3f, .7f));
            var f = CreateFixture(transform); var d = ConstructDiagnostic(f);
            Assert.AreEqual(d.Mesh.Positions.Length, d.Mesh.Normals.Length);
            foreach (var normal in d.Mesh.Normals) {
                Assert.IsFalse(float.IsNaN(normal.sqrMagnitude) || float.IsInfinity(normal.sqrMagnitude));
                Assert.That(normal.sqrMagnitude, Is.EqualTo(1f).Within(.0001f));
            }
            for (int t = 0; t < d.Mesh.Indices.Length / 3; ++t) {
                int a = d.Mesh.Indices[t * 3], b = d.Mesh.Indices[t * 3 + 1], c = d.Mesh.Indices[t * 3 + 2];
                var cross = Vector3.Cross(d.Mesh.Positions[b] - d.Mesh.Positions[a], d.Mesh.Positions[c] - d.Mesh.Positions[a]);
                Assert.Greater(cross.sqrMagnitude, 1e-12f, "Construction must not publish zero-area seam triangles.");
                var faceNormal = cross / Mathf.Sqrt(cross.sqrMagnitude);
                Assert.IsTrue(d.Mesh.TriangleInputTriangleIndices[t].Any(source => {
                    var p = f.Input.Positions[f.Input.Indices[source * 3]];
                    var q = f.Input.Positions[f.Input.Indices[source * 3 + 1]];
                    var r = f.Input.Positions[f.Input.Indices[source * 3 + 2]];
                    return Vector3.Dot(faceNormal, Vector3.Cross(q - p, r - p).normalized) > .999f;
                }), "Each diagnostic triangle must preserve a supporting source face's outward winding.");
                foreach (int vertex in new[] { a, b, c }) Assert.Greater(Vector3.Dot(faceNormal, d.Mesh.Normals[vertex]), 0f);
            }
        }

        [Test]
        public void DiagnosticContoursRetainRawBoundaryCountAndSourceSupportedSeamCorners()
        {
            var f = CreateFixture(interiorReturns: true); var d = ConstructDiagnostic(f);
            Assert.GreaterOrEqual(d.Contours.RawUndersideBoundaryEdges, d.Contours.UndersideBoundary.Length);
            Assert.IsTrue(ExtractedPoints(d.Contours).All(new HashSet<Vector3>(f.Input.Positions).Contains));
            foreach (var point in d.Contours.RimHighChains.SelectMany(chain => chain))
                CollectionAssert.Contains(d.Contours.UndersideBoundary, point,
                    "Contour cleanup must retain every rim attachment corner.");
        }

        [Test]
        public void DiagnosticExhaustedWorkBudgetPublishesNothingAndPreservesInputs()
        {
            var f = CreateFixture(); f.Settings.MaxPlaneComparisons = 1; var unchanged = Snapshot(f);
            Assert.IsFalse(TryConstructDiagnostic(f, out var diagnostic, out string reason));
            Assert.IsNull(diagnostic); Assert.IsNotEmpty(reason); unchanged();
        }

        [Test]
        public void DiagnosticCancellationPublishesNothingAndPreservesInputs()
        {
            var f = CreateFixture(); var unchanged = Snapshot(f);
            using (var cancellation = new CancellationTokenSource()) {
                cancellation.Cancel();
                Assert.IsFalse(TryConstructDiagnostic(f, out var diagnostic, out string reason, cancellation.Token));
                Assert.IsNull(diagnostic); Assert.IsNotEmpty(reason);
            }
            unchanged();
        }

        static StructureProxyMeasuredProfile.DiagnosticGeometry ConstructFullDiagnostic(Fixture f)
        {
            Assert.IsTrue(StructureProxyMeasuredProfile.TryConstructProfileDiagnostic(f.Input,f.Primary,f.Owner,f.Supports,
                f.Settings,CancellationToken.None,out var result,out string reason),reason);
            Assert.IsNotNull(result);return result;
        }

        [TestCase(false,false)]
        [TestCase(false,true)]
        [TestCase(true,false)]
        [TestCase(true,true)]
        public void FullDiagnosticLoftsToImmutableRoofWithoutInventingRearWall(bool mirror,bool otherDiagonal)
        {
            var transform=mirror?Matrix4x4.TRS(new Vector3(4,2,-3),Quaternion.Euler(7,21,5),new Vector3(-1.3f,1.7f,.8f)):Matrix4x4.identity;
            var f=CreateFixture(transform,otherDiagonal);var unchanged=Snapshot(f);var d=ConstructFullDiagnostic(f);
            Assert.AreEqual("profile-shell",d.Stage);Assert.IsFalse(d.Mesh.HasContinuousSurfaceErrorBound);
            CollectionAssert.IsSubsetOf(new[]{"underside","rim","front","left","right"},d.Domains.Select(x=>x.Kind).ToArray());
            Assert.AreEqual(4,d.RoofSupportedBoundary.Length);
            foreach(var p in d.RoofSupportedBoundary)CollectionAssert.Contains(f.Primary.Positions,p);
            for(int i=0;i<d.RoofSupportedBoundary.Length-1;i++) {
                int a=Array.IndexOf(d.Mesh.Positions,d.RoofSupportedBoundary[i]);
                int b=Array.IndexOf(d.Mesh.Positions,d.RoofSupportedBoundary[i+1]);
                Assert.GreaterOrEqual(a,0);Assert.GreaterOrEqual(b,0);
                Assert.AreEqual(1,EdgeIncidence(d.Mesh,a,b),"Each PRIMARY edge has one fresh incident face.");
            }
            var local=Canonical(f,d.Mesh.Positions);var bvh=new TriangleBvh(local,d.Mesh.Indices);
            Assert.Less(bvh.Raycast(new Vector3(0,3.5f,-.1f),Vector3.forward,.2f).triangleIndex,0);
            Assert.GreaterOrEqual(bvh.Raycast(new Vector3(0,3.5f,1.1f),Vector3.back,.2f).triangleIndex,0);
            Assert.IsTrue(d.Domains.All(x=>!x.HasContinuousSurfaceErrorBound));
            var forbidden=new HashSet<int>(f.RoofFaces.Concat(f.Supports.SelectMany(s=>s.InputTriangleIndices)));
            foreach(var claims in d.Mesh.TriangleInputTriangleIndices){Assert.IsNotEmpty(claims);Assert.IsFalse(claims.Any(forbidden.Contains));}
            unchanged();
            Assert.IsFalse(d.Mesh.HasContinuousSurfaceErrorBound);
        }

        [Test]
        public void FullDiagnosticPreservesEveryCollinearPrimaryRoofSeam()
        {
            var f=CreateFixture();
            f.Primary.Positions=new[]{new Vector3(-3,4,0),new Vector3(-3,4,1),new Vector3(1.9f,4,1),new Vector3(3,4,1),new Vector3(3,4,0)};
            f.Primary.Indices=new[]{0,1,2,0,2,3,0,3,4};
            f.Primary.TrianglePatchIds=Enumerable.Repeat("retained-roof",3).ToArray();f.Primary.Patches[0].OutputTriangles=3;
            var unchanged=Snapshot(f);var d=ConstructFullDiagnostic(f);
            Assert.AreEqual(5,d.RoofSupportedBoundary.Length);
            CollectionAssert.Contains(d.RoofSupportedBoundary,new Vector3(1.9f,4,1));
            for(int i=1;i<d.RoofSupportedBoundary.Length;i++) {
                int a=Array.IndexOf(d.Mesh.Positions,d.RoofSupportedBoundary[i-1]);
                int b=Array.IndexOf(d.Mesh.Positions,d.RoofSupportedBoundary[i]);
                Assert.AreEqual(1,EdgeIncidence(d.Mesh,a,b));
            }
            unchanged();
        }

        [Test]
        public void FullDiagnosticRejectsMissingImmutableRoofWithoutPublishingGeometry()
        {
            var f=CreateFixture();f.Primary.Patches[0].OutputTriangles=0;var unchanged=Snapshot(f);
            Assert.IsFalse(StructureProxyMeasuredProfile.TryConstructProfileDiagnostic(f.Input,f.Primary,f.Owner,f.Supports,
                f.Settings,CancellationToken.None,out var d,out string reason));
            Assert.IsNull(d);StringAssert.Contains("roof",reason);unchanged();
        }

        [Test]
        public void FullDiagnosticRejectsAmbiguousRoofPatchesWithoutChoosingByLabel()
        {
            var f=CreateFixture();f.Primary.Patches=f.Primary.Patches.Concat(new[]{new StructureProxyPatchReport{Id="another-roof",OutputTriangles=2}}).ToArray();
            f.Primary.PersistentEvidence.PatchSourceTriangleIds=f.Primary.PersistentEvidence.PatchSourceTriangleIds.Concat(new[]{(int[])f.Primary.PersistentEvidence.PatchSourceTriangleIds[0].Clone()}).ToArray();
            f.Primary.PersistentEvidence.PatchOwnerIds=f.Primary.PersistentEvidence.PatchOwnerIds.Concat(new[]{new[]{0}}).ToArray();
            var unchanged=Snapshot(f);
            Assert.IsFalse(StructureProxyMeasuredProfile.TryConstructProfileDiagnostic(f.Input,f.Primary,f.Owner,f.Supports,
                f.Settings,CancellationToken.None,out var d,out string reason));
            Assert.IsNull(d);StringAssert.Contains("ambiguous",reason);unchanged();
        }

        [Test]
        public void DiagnosticTriangulationRejectsCaptureFacingReversalFromFloatCancellation()
        {
            var a=new Vector3(9.783025741577148f,-41.783695220947266f,0);
            var b=new Vector3(-98.88545989990234f,30.14031219482422f,0);
            var d=new Vector3(-51.6627197265625f,-1.1148262023925781f,0);
            var c=new StructureProxyMeasuredProfile.Context{Settings=new StructureProxySettings(),L=0,U=1,Z=2,Sign=1,Orientation=-1};
            double x=-108.66848754882812,y=71.92401123046875,z=-7.19240119906317e-7,w=-1.0866848469959223e-6;
            c.M[0,0]=x;c.M[1,0]=y;c.M[2,1]=1;c.M[0,2]=z;c.M[1,2]=w;c.M[0,3]=a.x;c.M[1,3]=a.y;
            double determinant=x*w-y*z;
            c.Inv[0,0]=w/determinant;c.Inv[0,1]=-z/determinant;c.Inv[1,2]=1;
            c.Inv[2,0]=-y/determinant;c.Inv[2,1]=x/determinant;
            for(int i=0;i<3;i++)c.Inv[i,3]=-c.Inv[i,0]*a.x-c.Inv[i,1]*a.y;
            int ia=c.Vertex(a),ib=c.Vertex(b),id=c.Vertex(d);
            Assert.Less(Vector3.Cross(d-b,a-b).z,0,"The original cyclic source order faces -Z.");
            Assert.Greater(Vector3.Cross(b-a,d-a).z,0,"A different cyclic anchor incorrectly faces +Z in float arithmetic.");
            var method=typeof(StructureProxyMeasuredProfile).GetMethod("Triangulate",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic);
            var error=Assert.Throws<System.Reflection.TargetInvocationException>(()=>method.Invoke(null,new object[]{c,new[]{ib,id,ia},new StructureProxyMeasuredProfile.D(0,-1,0)}));
            Assert.IsInstanceOf<StructureProxyMeasuredProfile.Rejected>(error.InnerException);
        }

        [Test]
        public void DiagnosticProofCertifiesBothDirectionsWithoutPublishingAnAcceptedProfile()
        {
            var f=CreateFixture();Slab(f).MeasuredLocalErrorLimit=.2f;var unchanged=Snapshot(f);
            Assert.IsTrue(StructureProxyMeasuredProfile.TryCertifyProfileDiagnostic(f.Input,f.Primary,f.Owner,f.Supports,
                f.Settings,CancellationToken.None,out var proof,out string reason),reason);
            Assert.IsTrue(proof.Passed);Assert.AreEqual(proof.Geometry.Domains.Length,proof.Domains.Length);
            foreach(var domain in proof.Domains) {
                Assert.IsTrue(domain.LocalForward.Passed);Assert.IsTrue(domain.LocalReverse.Passed);
                Assert.IsTrue(domain.CaptureForward.Passed);Assert.IsTrue(domain.CaptureReverse.Passed);
                Assert.LessOrEqual(domain.LocalForwardUpperBound,proof.LocalErrorLimit);
                Assert.LessOrEqual(domain.LocalReverseUpperBound,proof.LocalErrorLimit);
                Assert.LessOrEqual(domain.CaptureForwardUpperBound,proof.CaptureErrorLimit);
                Assert.LessOrEqual(domain.CaptureReverseUpperBound,proof.CaptureErrorLimit);
            }
            Assert.IsFalse(proof.Geometry.Mesh.HasContinuousSurfaceErrorBound);
            Assert.IsTrue(proof.Geometry.Domains.All(x=>!x.HasContinuousSurfaceErrorBound));
            unchanged();
        }

        [Test]
        public void DiagnosticProofEnclosesMirroredTransformAndLocalFloatConversion()
        {
            var transform=Matrix4x4.TRS(new Vector3(-4,8,2),Quaternion.Euler(11,31,7),new Vector3(-2,1.3f,.7f));
            var f=CreateFixture(transform);Slab(f).MeasuredLocalErrorLimit=.2f;var unchanged=Snapshot(f);
            Assert.IsTrue(StructureProxyMeasuredProfile.TryCertifyProfileDiagnostic(f.Input,f.Primary,f.Owner,f.Supports,
                f.Settings,CancellationToken.None,out var proof,out string reason),reason);
            Assert.Greater(proof.TransformNormUpperBound,1.9);Assert.Greater(proof.CaptureErrorLimit,proof.LocalErrorLimit);
            Assert.IsTrue(proof.Domains.All(d=>d.LocalCoordinateUncertainty>0));
            Assert.IsTrue(proof.Domains.All(d=>d.LocalForwardUpperBound>=d.LocalForward.UpperBound+proof.NumericReserve));
            Assert.IsTrue(proof.Domains.All(d=>d.CaptureForward.Passed&&d.CaptureReverse.Passed));unchanged();
        }

        [Test]
        public void DiagnosticProofBudgetFailureReportsNoPartialGlobalCertificate()
        {
            var f=CreateFixture();Slab(f).MeasuredLocalErrorLimit=.2f;var geometry=ConstructFullDiagnostic(f);
            f.Settings.MaxPlaneComparisons=geometry.Contours.Work+50;var unchanged=Snapshot(f);
            Assert.IsFalse(StructureProxyMeasuredProfile.TryCertifyProfileDiagnostic(f.Input,f.Primary,f.Owner,f.Supports,
                f.Settings,CancellationToken.None,out var proof,out string reason));
            Assert.IsNotNull(proof);Assert.IsFalse(proof.Passed);Assert.IsNotEmpty(reason);
            Assert.LessOrEqual(proof.Work,f.Settings.MaxPlaneComparisons);
            Assert.IsTrue(proof.Domains.Any(d=>!d.Passed&&double.IsPositiveInfinity(d.LocalForwardUpperBound)));
            Assert.IsFalse(proof.Geometry.Mesh.HasContinuousSurfaceErrorBound);unchanged();
        }

        [Test]
        public void DiagnosticProofReportsUnclaimedOwnerFacesInsteadOfBorrowingThem()
        {
            var f=CreateFixture(interiorReturns:true);Slab(f).MeasuredLocalErrorLimit=.2f;
            Assert.IsTrue(StructureProxyMeasuredProfile.TryCertifyProfileDiagnostic(f.Input,f.Primary,f.Owner,f.Supports,
                f.Settings,CancellationToken.None,out var proof,out string reason),reason);
            Assert.AreEqual(4,proof.UnclaimedOwnerInputTriangleIndices.Length);
            var claimed=new HashSet<int>(proof.Geometry.Mesh.InputTriangleIndices);
            Assert.IsFalse(proof.UnclaimedOwnerInputTriangleIndices.Any(claimed.Contains));
        }

        [Test]
        public void DiagnosticProofCancellationDoesNotPublishAnyReport()
        {
            var f=CreateFixture();using(var cancellation=new CancellationTokenSource()) {
                cancellation.Cancel();
                Assert.IsFalse(StructureProxyMeasuredProfile.TryCertifyProfileDiagnostic(f.Input,f.Primary,f.Owner,f.Supports,
                    f.Settings,cancellation.Token,out var proof,out string reason));
                Assert.IsNull(proof);Assert.IsNotEmpty(reason);
            }
        }

        [Test]
        public void FullDiagnosticAttributesCompleteSlopingEndBandsByHorizontalBearing()
        {
            var f=CreateFixture(slopedEnds:true);Slab(f).MeasuredLocalErrorLimit=.3f;
            var d=ConstructFullDiagnostic(f);var ends=d.Domains.Where(x=>x.Kind=="left"||x.Kind=="right").ToArray();
            CollectionAssert.AreEquivalent(f.EndFaces,ends.SelectMany(x=>x.InputTriangleIndices));
            Assert.IsTrue(f.EndFaces.Any(t=> {
                var p=f.Input.Positions[f.Input.Indices[t*3]];var q=f.Input.Positions[f.Input.Indices[t*3+1]];var r=f.Input.Positions[f.Input.Indices[t*3+2]];
                var normal=Vector3.Cross(q-p,r-p).normalized;return Math.Abs(normal.x)<.8&&Math.Abs(normal.y)<.99;
            }),"The complete band must include genuine sloped faces rejected by an absolute lateral-normal threshold.");
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(0f)]
        public void DiagnosticProofRejectsPathologicalTransformWithoutFiniteSuccess(float scale)
        {
            var f=CreateFixture();var matrix=Matrix4x4.identity;matrix.m00=scale;Slab(f).MeasuredLocalToCapture=matrix;
            Assert.IsFalse(StructureProxyMeasuredProfile.TryCertifyProfileDiagnostic(f.Input,f.Primary,f.Owner,f.Supports,
                f.Settings,CancellationToken.None,out var proof,out string reason));
            Assert.IsNull(proof);Assert.IsNotEmpty(reason);
        }

        [Test]
        public void JointDiagnosticCertifiesDetachedSupportCopiesAndAllowedContacts()
        {
            var f = CreateFixture(); Slab(f).MeasuredLocalErrorLimit = .2f;
            Assert.IsTrue(StructureProxyMeasuredProfile.TryBuildJointDiagnostic(f.Input, f.Primary, f.Owner, f.Supports,
                f.Settings, CancellationToken.None, out var joint, out string reason), reason);
            Assert.IsNotNull(joint); Assert.IsNotNull(joint.Proof); Assert.IsTrue(joint.Proof.Passed);
            Assert.AreEqual(2, joint.Supports.Length); Assert.AreEqual(2, joint.SupportCertificates.Length);
            Assert.IsTrue(joint.SupportCertificates.All(c => c.Passed));
            Assert.IsNotNull(joint.PrimaryContacts); Assert.IsNotNull(joint.SupportContacts);
            Assert.IsTrue(joint.PrimaryContacts.Passed); Assert.IsTrue(joint.SupportContacts.Passed);
            Assert.Greater(joint.Work, joint.Proof.Work); Assert.LessOrEqual(joint.Work, f.Settings.MaxPlaneComparisons);
        }

        static StructureProxyMeasuredProfile.JointDiagnostic BuildJointDiagnostic(Fixture f)
        {
            Assert.IsTrue(StructureProxyMeasuredProfile.TryBuildJointDiagnostic(f.Input, f.Primary, f.Owner, f.Supports,
                f.Settings, CancellationToken.None, out var joint, out string reason), reason);
            Assert.IsNotNull(joint);
            return joint;
        }

        static Vector3[] TrianglePoints(StructureProxyInstancePrimitiveCandidate mesh, int triangle) =>
            Enumerable.Range(0, 3).Select(k => mesh.Positions[mesh.Indices[triangle * 3 + k]]).ToArray();

        static int[] TopTriangles(Fixture f, StructureProxyInstancePrimitiveCandidate support)
        {
            var local = Canonical(f, support.Positions); float top = local.Max(p => p.y);
            return Enumerable.Range(0, support.Indices.Length / 3).Where(t => Enumerable.Range(0, 3)
                .All(k => Mathf.Abs(local[support.Indices[t * 3 + k]].y - top) < .0001f)).ToArray();
        }

        static bool SameSegment(Vector3[] a, Vector3[] b) => a.Length == 2 && b.Length == 2 &&
            ((a[0].Equals(b[0]) && a[1].Equals(b[1])) || (a[0].Equals(b[1]) && a[1].Equals(b[0])));

        static IEnumerable<Vector3[]> ChainSegments(Vector3[] chain) =>
            Enumerable.Range(1, chain.Length - 1).Select(i => new[] { chain[i - 1], chain[i] });

        [TestCase(false)]
        [TestCase(true)]
        public void JointDiagnosticOmitsOnlyFourUpperCapTrianglesAndPreservesPassedIndexMapping(bool reverseSupports)
        {
            var f = CreateFixture(); Slab(f).MeasuredLocalErrorLimit = .2f;
            if (reverseSupports) Array.Reverse(f.Supports);
            var unchanged = Snapshot(f); var joint = BuildJointDiagnostic(f);
            Assert.AreEqual(2, joint.Omissions.Length);
            Assert.AreEqual(4, joint.Omissions.Sum(o => o.TriangleIndices.Length));
            CollectionAssert.AreEquivalent(new[] { 0, 1 }, joint.OriginalSupportPartIndices);
            CollectionAssert.AreEquivalent(new[] { 0, 1 }, joint.Omissions.Select(o => o.OriginalPartIndex));
            foreach (var omission in joint.Omissions) {
                var original = f.Supports[omission.OriginalPartIndex];
                var copy = joint.Supports[Array.IndexOf(joint.OriginalSupportPartIndices, omission.OriginalPartIndex)];
                Assert.AreNotSame(original, copy); Assert.AreNotSame(original.Indices, copy.Indices);
                CollectionAssert.AreEquivalent(TopTriangles(f, original), omission.TriangleIndices);
                CollectionAssert.AreEquivalent(omission.TriangleIndices.SelectMany(t =>
                    original.TriangleInputTriangleIndices[t]).Distinct(), omission.InputTriangleIndices);
                Assert.AreEqual(10, copy.Indices.Length / 3);
                var retained = Enumerable.Range(0, original.Indices.Length / 3).Except(omission.TriangleIndices).ToArray();
                foreach (int triangle in retained)
                    Assert.IsTrue(Enumerable.Range(0, copy.Indices.Length / 3).Any(t =>
                        new HashSet<Vector3>(TrianglePoints(original, triangle)).SetEquals(TrianglePoints(copy, t))),
                        "Removing a generated cap must not alter any retained side or bottom triangle.");
            }
            unchanged();
        }

        [Test]
        public void JointDiagnosticRetainsWholeOriginalSupportClaimsAndPerTriangleAttribution()
        {
            var f = CreateFixture(); Slab(f).MeasuredLocalErrorLimit = .2f; var joint = BuildJointDiagnostic(f);
            for (int i = 0; i < joint.Supports.Length; ++i) {
                var original = f.Supports[joint.OriginalSupportPartIndices[i]]; var copy = joint.Supports[i];
                CollectionAssert.AreEquivalent(original.InputTriangleIndices, copy.InputTriangleIndices);
                CollectionAssert.AreEquivalent(original.SourceTriangleIds, copy.SourceTriangleIds);
                Assert.AreEqual(copy.Indices.Length / 3, copy.TriangleInputTriangleIndices.Length);
                Assert.AreEqual(copy.Positions.Length, copy.Normals.Length);
                var allowed = new HashSet<int>(original.InputTriangleIndices);
                foreach (var claims in copy.TriangleInputTriangleIndices) {
                    Assert.IsNotEmpty(claims); Assert.IsTrue(claims.All(allowed.Contains));
                }
                CollectionAssert.AreEquivalent(original.InputTriangleIndices, copy.TriangleInputTriangleIndices.SelectMany(x => x).Distinct());
                CollectionAssert.AreEquivalent(copy.InputTriangleIndices.Select(t => f.Input.SourceTriangleIds[t]), copy.SourceTriangleIds);
            }
        }

        [Test]
        public void JointDiagnosticCertifiesBothDirectionsInLocalAndCaptureSpaceForEverySupport()
        {
            var f = CreateFixture(); Slab(f).MeasuredLocalErrorLimit = .2f; var joint = BuildJointDiagnostic(f);
            Assert.AreEqual(f.Supports.Length, joint.SupportCertificates.Length);
            foreach (var original in f.Supports) {
                var certificate = joint.SupportCertificates.Single(c =>
                    new HashSet<int>(original.InputTriangleIndices).SetEquals(c.InputTriangleIndices));
                Assert.IsTrue(certificate.Passed);
                Assert.IsTrue(certificate.LocalForward.Passed); Assert.IsTrue(certificate.LocalReverse.Passed);
                Assert.IsTrue(certificate.CaptureForward.Passed); Assert.IsTrue(certificate.CaptureReverse.Passed);
                Assert.Greater(certificate.LocalForward.Work, 0); Assert.Greater(certificate.LocalReverse.Work, 0);
                Assert.Greater(certificate.CaptureForward.Work, 0); Assert.Greater(certificate.CaptureReverse.Work, 0);
                Assert.LessOrEqual(certificate.LocalForwardUpperBound, joint.Proof.LocalErrorLimit);
                Assert.LessOrEqual(certificate.LocalReverseUpperBound, joint.Proof.LocalErrorLimit);
                Assert.LessOrEqual(certificate.CaptureForwardUpperBound, joint.Proof.CaptureErrorLimit);
                Assert.LessOrEqual(certificate.CaptureReverseUpperBound, joint.Proof.CaptureErrorLimit);
            }
        }

        [Test]
        public void JointDiagnosticKeepsLowerSupportGeometryAndTopCapUnchanged()
        {
            var f = CreateFixture(lowerSupport: true); Slab(f).MeasuredLocalErrorLimit = .2f;
            var unchanged = Snapshot(f); var joint = BuildJointDiagnostic(f);
            Assert.AreEqual(3, joint.Supports.Length);
            CollectionAssert.AreEquivalent(new[] { 0, 1, 2 }, joint.OriginalSupportPartIndices);
            Assert.IsFalse(joint.Omissions.Any(o => o.OriginalPartIndex == 2));
            Assert.AreEqual(4, joint.Omissions.Sum(o => o.TriangleIndices.Length));
            var lower = joint.Supports[Array.IndexOf(joint.OriginalSupportPartIndices, 2)];
            CollectionAssert.AreEqual(f.Supports[2].Positions, lower.Positions);
            CollectionAssert.AreEqual(f.Supports[2].Normals, lower.Normals);
            CollectionAssert.AreEqual(f.Supports[2].Indices, lower.Indices);
            CollectionAssert.AreEqual(f.Supports[2].InputTriangleIndices, lower.InputTriangleIndices);
            CollectionAssert.AreEqual(f.Supports[2].SourceTriangleIds, lower.SourceTriangleIds);
            Assert.AreEqual(12, lower.Indices.Length / 3); Assert.AreEqual(2, TopTriangles(f, lower).Length);
            unchanged();
        }

        [Test]
        public void JointDiagnosticAuthorizesOnlyThreeRoofAndSixSupportSeamSegments()
        {
            var f = CreateFixture(); Slab(f).MeasuredLocalErrorLimit = .2f; var joint = BuildJointDiagnostic(f);
            Assert.AreEqual(3, joint.AllowedPrimarySeams.Length); Assert.AreEqual(6, joint.AllowedSupportSeams.Length);
            Assert.IsTrue(joint.AllowedPrimarySeams.Concat(joint.AllowedSupportSeams).All(s => s.Length == 2));
            foreach (var segment in ChainSegments(joint.Proof.Geometry.RoofSupportedBoundary))
                Assert.IsTrue(joint.AllowedPrimarySeams.Any(allowed => SameSegment(allowed, segment)));
            foreach (var segment in joint.Proof.Geometry.Contours.RimSourceLowChains.SelectMany(ChainSegments))
                Assert.IsTrue(joint.AllowedSupportSeams.Any(allowed => SameSegment(allowed, segment)));
            foreach (var seam in joint.AllowedPrimarySeams)
                Assert.IsTrue(seam.All(p => f.Primary.Positions.Contains(p)));
            foreach (var seam in joint.AllowedSupportSeams)
                Assert.IsTrue(seam.All(p => f.Supports.Any(s => s.Positions.Contains(p))));
            Assert.IsFalse(joint.AllowedPrimarySeams.Any(s => s.All(p => p.z == 0)), "The open rear roof edge is not authorized.");
            Assert.IsFalse(joint.AllowedSupportSeams.Any(s => s.All(p => p.z == .4f)), "The missing fourth rear cap edge is not authorized.");
        }

        [Test]
        public void JointDiagnosticSuccessDoesNotPublishProposalOrAcceptedProofFlags()
        {
            var f = CreateFixture(); Slab(f).MeasuredLocalErrorLimit = .2f; var unchanged = Snapshot(f);
            var joint = BuildJointDiagnostic(f);
            Assert.IsFalse(joint.Proof.Geometry.Mesh.HasContinuousSurfaceErrorBound);
            Assert.IsTrue(joint.Proof.Geometry.Domains.All(d => !d.HasContinuousSurfaceErrorBound));
            Assert.IsTrue(joint.Supports.All(s => !s.HasContinuousSurfaceErrorBound));
            unchanged();
        }

        [Test]
        public void JointDiagnosticRejectsRealSourceCapsWhoseReverseDistanceExceedsTheLimit()
        {
            var f = CreateFixture(closedSourceSupports: true); Slab(f).MeasuredLocalErrorLimit = .15f;
            Assert.IsTrue(StructureProxyMeasuredProfile.TryCertifyProfileDiagnostic(f.Input, f.Primary, f.Owner, f.Supports,
                f.Settings, CancellationToken.None, out var profileProof, out string profileReason), profileReason);
            Assert.IsTrue(profileProof.Passed, "The rejection must concern support removal, not profile construction.");
            var unchanged = Snapshot(f);
            Assert.IsFalse(StructureProxyMeasuredProfile.TryBuildJointDiagnostic(f.Input, f.Primary, f.Owner, f.Supports,
                f.Settings, CancellationToken.None, out var joint, out string reason));
            Assert.IsNull(joint); Assert.IsNotEmpty(reason); unchanged();
            Assert.IsTrue(f.Supports.All(s => s.InputTriangleIndices.Length == 12 && s.Indices.Length == 36));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void JointDiagnosticBudgetFailureIsAtomicBeforeOrAfterProfileCertification(bool afterProfileProof)
        {
            var f = CreateFixture(); Slab(f).MeasuredLocalErrorLimit = .2f;
            if (afterProfileProof) {
                Assert.IsTrue(StructureProxyMeasuredProfile.TryCertifyProfileDiagnostic(f.Input, f.Primary, f.Owner, f.Supports,
                    f.Settings, CancellationToken.None, out var proof, out string profileReason), profileReason);
                f.Settings.MaxPlaneComparisons = proof.Work + 1;
            } else f.Settings.MaxPlaneComparisons = 1;
            var unchanged = Snapshot(f);
            Assert.IsFalse(StructureProxyMeasuredProfile.TryBuildJointDiagnostic(f.Input, f.Primary, f.Owner, f.Supports,
                f.Settings, CancellationToken.None, out var joint, out string reason));
            Assert.IsNull(joint); Assert.IsNotEmpty(reason); unchanged();
            Assert.IsTrue(f.Supports.All(s => s.Indices.Length == 36));
        }

        [Test]
        public void JointDiagnosticCancellationDoesNotPublishSupportCopiesOrMutateInputs()
        {
            var f = CreateFixture(); Slab(f).MeasuredLocalErrorLimit = .2f; var unchanged = Snapshot(f);
            using (var cancellation = new CancellationTokenSource()) {
                cancellation.Cancel();
                Assert.IsFalse(StructureProxyMeasuredProfile.TryBuildJointDiagnostic(f.Input, f.Primary, f.Owner, f.Supports,
                    f.Settings, cancellation.Token, out var joint, out string reason));
                Assert.IsNull(joint); Assert.IsNotEmpty(reason);
            }
            unchanged();
        }

        [Test]
        public void SourceHalfspaceCorrectionMovesOnlyOneRepresentableCoordinateToExactBoundary()
        {
            var q = new[] { StructureProxyExactGeometry.Rational.Zero, StructureProxyExactGeometry.Rational.One, StructureProxyExactGeometry.Rational.Zero };
            var p = new Vector3(10, 1, 20); float boundary = BitConverter.ToSingle(BitConverter.GetBytes(BitConverter.ToInt32(BitConverter.GetBytes(1f), 0) + 1), 0);
            Assert.IsTrue(StructureProxyMeasuredProfile.TrySourceHalfspaceContactCorrection(p,p,q,
                StructureProxyExactGeometry.Rational.FromFloat(boundary),false,out var actual,out double gap,out string reason),reason);
            Assert.AreEqual(new Vector3(10,boundary,20),actual); Assert.GreaterOrEqual(gap,(double)boundary-1); Assert.Less(gap,((double)boundary-1)*1.00000000001);
        }
        [Test]
        public void SourceHalfspaceCorrectionUsesStrictInteriorOnlyWhenRequested()
        {
            var q = new[] { StructureProxyExactGeometry.Rational.Zero, StructureProxyExactGeometry.Rational.Zero, StructureProxyExactGeometry.Rational.One };
            var p = new Vector3(0,1,2); var offset = StructureProxyExactGeometry.Rational.FromFloat(2);
            Assert.IsTrue(StructureProxyMeasuredProfile.TrySourceHalfspaceContactCorrection(p,p,q,offset,false,out var boundary,out _,out _));
            Assert.AreEqual(p,boundary);
            Assert.IsTrue(StructureProxyMeasuredProfile.TrySourceHalfspaceContactCorrection(p,p,q,offset,true,out var inside,out double gap,out string reason),reason);
            Assert.Greater(inside.z,p.z); Assert.AreEqual(inside.x,p.x); Assert.AreEqual(inside.y,p.y); Assert.Greater(gap,0);
        }
        [Test]
        public void SourceHalfspaceCorrectionRejectsMaterialMovementAndDegenerateAuthority()
        {
            var p = new Vector3(0,1,2); var q = new[] { StructureProxyExactGeometry.Rational.Zero, StructureProxyExactGeometry.Rational.One, StructureProxyExactGeometry.Rational.Zero };
            Assert.IsFalse(StructureProxyMeasuredProfile.TrySourceHalfspaceContactCorrection(p,p,q,2,false,out _,out _,out _));
            Assert.IsFalse(StructureProxyMeasuredProfile.TrySourceHalfspaceContactCorrection(p,p,new StructureProxyExactGeometry.Rational[3],0,true,out _,out _,out _));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ProtectedJointDiagnosticPreservesSourceSectionsAndDetachedAcceptanceFlags(bool mirrored)
        {
            var matrix=Matrix4x4.TRS(new Vector3(8,4,16),Quaternion.identity,new Vector3(mirrored?-1:1,1,1));
            var f=CreateFixture(matrix,otherDiagonal:mirrored);Slab(f).MeasuredLocalErrorLimit=.2f;var unchanged=Snapshot(f);
            Assert.IsTrue(StructureProxyMeasuredProfile.TryBuildProtectedJointDiagnostic(f.Input,f.Primary,f.Owner,f.Supports,
                f.Settings,CancellationToken.None,out var result,out string reason),reason);
            Assert.IsTrue(result.Apertures.Passed);Assert.AreEqual(2,result.Apertures.ValidatedMouthCount);
            Assert.IsNotNull(result.Joint);Assert.AreEqual(4,result.Joint.Omissions.Sum(x=>x.TriangleIndices.Length));
            Assert.IsFalse(result.Geometry.Mesh.HasContinuousSurfaceErrorBound);
            Assert.IsTrue(result.Geometry.Domains.All(d=>!d.HasContinuousSurfaceErrorBound));
            Assert.GreaterOrEqual(result.MaximumSeamGap,0);unchanged();
        }
        [TestCase(false)]
        [TestCase(true)]
        public void ProtectedJointDiagnosticRejectsCancellationOrExhaustedWorkWithoutMutation(bool cancel)
        {
            var f=CreateFixture();Slab(f).MeasuredLocalErrorLimit=.2f;var unchanged=Snapshot(f);
            using(var source=new CancellationTokenSource()) {
                if(cancel)source.Cancel();else f.Settings.MaxPlaneComparisons=1;
                Assert.IsFalse(StructureProxyMeasuredProfile.TryBuildProtectedJointDiagnostic(f.Input,f.Primary,f.Owner,f.Supports,
                    f.Settings,source.Token,out _,out string reason));Assert.IsNotEmpty(reason);
            }
            unchanged();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AtomicProfilePublicationRequiresAllProofsAndPreservesOriginalInputs(bool mirrored)
        {
            var matrix=Matrix4x4.TRS(new Vector3(8,4,16),Quaternion.identity,new Vector3(mirrored?-1:1,1,1));
            var f=CreateFixture(matrix,otherDiagonal:mirrored,lowerSupport:true);Slab(f).MeasuredLocalErrorLimit=.2f;var unchanged=Snapshot(f);
            Assert.IsTrue(StructureProxyMeasuredProfile.TryBuild(f.Input,f.Primary,f.Owner,f.Supports,f.Settings,
                CancellationToken.None,out var proposal,out string reason),reason);
            Assert.IsNotNull(proposal.Evidence);Assert.IsTrue(proposal.Profile.HasContinuousSurfaceErrorBound);
            Assert.IsTrue(proposal.Domains.All(d=>d.HasContinuousSurfaceErrorBound));
            Assert.AreEqual(proposal.Profile.Indices.Length/3,proposal.Profile.TriangleInputTriangleIndices.Length);
            Assert.AreEqual(f.Supports.Length,proposal.Supports.Length);Assert.AreSame(f.Supports[2],proposal.Supports[2]);
            Assert.IsFalse(f.Supports[2].HasContinuousSurfaceErrorBound,"An unchanged legacy support acquires no new certificate.");
            Assert.AreEqual(4,proposal.Omissions.Sum(o=>o.TriangleIndices.Length));
            Assert.IsTrue(proposal.Omissions.All(o=>proposal.Supports[o.OriginalPartIndex].HasContinuousSurfaceErrorBound));
            Assert.LessOrEqual(proposal.Profile.ContinuousSurfaceErrorUpperBound,proposal.Evidence.CaptureErrorLimit);
            Assert.GreaterOrEqual(proposal.Evidence.ContinuousErrorUpperBound,proposal.Profile.ContinuousSurfaceErrorUpperBound);
            Assert.AreEqual(.2f,proposal.Evidence.LocalErrorLimit);Assert.Greater(proposal.Evidence.Work,0);
            Assert.IsTrue(StructureProxyMeasuredProfile.ValidateAdditionalGeometry(proposal,f.Primary.Positions,f.Primary.Indices,
                CancellationToken.None,out string contactReason),contactReason);unchanged();
        }
        [TestCase(false)]
        [TestCase(true)]
        public void AtomicProfilePublicationRejectsIncompleteWorkWithoutPublishingCapOmissions(bool cancel)
        {
            var f=CreateFixture();Slab(f).MeasuredLocalErrorLimit=.2f;var unchanged=Snapshot(f);
            using(var source=new CancellationTokenSource()) {
                if(cancel)source.Cancel();else f.Settings.MaxPlaneComparisons=1;
                Assert.IsFalse(StructureProxyMeasuredProfile.TryBuild(f.Input,f.Primary,f.Owner,f.Supports,f.Settings,
                    source.Token,out var proposal,out string reason));Assert.IsNull(proposal);Assert.IsNotEmpty(reason);
            }
            Assert.IsTrue(f.Supports.All(s=>s.Indices.Length==36));unchanged();
        }
        [Test]
        public void AtomicProfileAdditionalGeometryRejectsAnUnrelatedCrossing()
        {
            var f=CreateFixture();Slab(f).MeasuredLocalErrorLimit=.2f;var unchanged=Snapshot(f);
            Assert.IsTrue(StructureProxyMeasuredProfile.TryBuild(f.Input,f.Primary,f.Owner,f.Supports,f.Settings,
                CancellationToken.None,out var proposal,out string reason),reason);
            var crossing=new[]{new Vector3(0,3.25f,.5f),new Vector3(0,3.75f,1.5f),new Vector3(0,4.25f,.5f)};
            Assert.IsFalse(StructureProxyMeasuredProfile.ValidateAdditionalGeometry(proposal,crossing,new[]{0,1,2},
                CancellationToken.None,out string crossingReason));Assert.IsNotEmpty(crossingReason);unchanged();
        }

        [TestCase("frame","Invalid measured coordinate frame.")]
        [TestCase("work","Measured-profile work budget exhausted.")]
        [TestCase("slab","no measured slab")]
        [TestCase("budget","combined triangle budget")]
        public void AssemblyReportsCoherentProfileFallbackReasonWithoutWeakeningProof(string defect,string expected)
        {
            var f=CreateFixture();Slab(f).MeasuredLocalErrorLimit=.2f;
            foreach(var part in f.Owner.MeasuredParts)part.Kind="MeasuredStructuralParts";
            if(defect=="frame")Slab(f).MeasuredUpAxis=-1;
            if(defect=="work")f.Settings.MaxPlaneComparisons=1;
            if(defect=="slab")Slab(f).IsMeasuredSlab=false;
            if(defect=="budget")f.Settings.MaxTriangleCount=f.Primary.TriangleCount;
            var unchanged=Snapshot(f);var candidates=new StructureProxyInstancePrimitiveResult();candidates.Candidates.Add(f.Owner);
            var result=StructureProxyInstancePrimitiveAssembly.Supplement(f.Input,f.Primary,candidates,f.Settings);
            Assert.IsTrue(result.Decisions.Any(d=>d.StartsWith("Owner 0: coherent measured profile rejected: ")&&d.Contains(expected)),
                string.Join("; ",result.Decisions));
            Assert.IsFalse(result.Decisions.Any(d=>d.Contains("coherent measured profile with atomic support-cap replacement")));
            if(result.AddedOwners>0)Assert.IsTrue(result.Result.PersistentEvidence.Warnings.Any(d=>d.Contains(expected)));
            unchanged();
        }

        static StructureProxyInstancePrimitiveResult AssemblyCandidates(Fixture f)
        {
            Slab(f).MeasuredLocalErrorLimit=.2f;
            foreach(var part in f.Owner.MeasuredParts)part.Kind="MeasuredStructuralParts";
            var candidates=new StructureProxyInstancePrimitiveResult();candidates.Candidates.Add(f.Owner);return candidates;
        }

        static bool AcceptedProfile(StructureProxyInstancePrimitiveAssemblyResult result) =>
            result.Decisions.Any(d=>d.Contains("(coherent measured profile with atomic support-cap replacement)"));

        [TestCase(false)]
        [TestCase(true)]
        public void DiagnosticBudgetDeferralAdmitsCompleteProfileButCannotPassPublicationGate(bool mirrored)
        {
            var matrix=Matrix4x4.TRS(new Vector3(8,4,16),Quaternion.identity,new Vector3(mirrored?-1:1,1,1));
            var f=CreateFixture(matrix,otherDiagonal:mirrored);var candidates=AssemblyCandidates(f);
            f.Settings.MaxTriangleCount=f.Primary.TriangleCount;
            string settingsBefore=JsonUtility.ToJson(f.Settings);var unchanged=Snapshot(f);
            var normal=StructureProxyInstancePrimitiveAssembly.Supplement(f.Input,f.Primary,candidates,f.Settings);
            Assert.IsFalse(AcceptedProfile(normal));
            Assert.IsTrue(normal.Decisions.Any(d=>d.Contains("combined triangle budget exceeded")));
            var diagnostic=StructureProxyInstancePrimitiveAssembly.SupplementDiagnosticDeferredBudget(f.Input,f.Primary,candidates,f.Settings);
            Assert.IsTrue(AcceptedProfile(diagnostic),string.Join("; ",diagnostic.Decisions));
            Assert.AreEqual(1,diagnostic.AddedOwners);
            Assert.Greater(diagnostic.Result.TriangleCount,f.Settings.MaxTriangleCount);
            Assert.IsTrue(diagnostic.Result.BudgetExceeded);
            Assert.AreEqual(settingsBefore,JsonUtility.ToJson(f.Settings));
            Assert.IsFalse(f.Owner.HasMeasuredProfile);unchanged();
            var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
            var gate=typeof(RemeshPipeline).GetMethod("PrepareStructureProxyCandidate",flags);
            Assert.IsNotNull(gate);
            var failure=Assert.Throws<System.Reflection.TargetInvocationException>(()=>
                gate.Invoke(null,new object[]{diagnostic.Result,f.Settings,CancellationToken.None}));
            Assert.IsInstanceOf<InvalidOperationException>(failure.InnerException);
            Assert.That(failure.InnerException.Message,Does.Contain("budget exceeded").And.Contain("No candidate published"));
            unchanged();
        }

        [Test]
        public void DiagnosticBudgetDeferralMatchesNormalAssemblyWhenWithinBudget()
        {
            var f=CreateFixture();var candidates=AssemblyCandidates(f);var unchanged=Snapshot(f);
            string settingsBefore=JsonUtility.ToJson(f.Settings);
            var normal=StructureProxyInstancePrimitiveAssembly.Supplement(f.Input,f.Primary,candidates,f.Settings);
            var diagnostic=StructureProxyInstancePrimitiveAssembly.SupplementDiagnosticDeferredBudget(f.Input,f.Primary,candidates,f.Settings);
            Assert.IsTrue(AcceptedProfile(normal));Assert.IsTrue(AcceptedProfile(diagnostic));
            CollectionAssert.AreEqual(normal.Result.Positions,diagnostic.Result.Positions);
            CollectionAssert.AreEqual(normal.Result.Indices,diagnostic.Result.Indices);
            CollectionAssert.AreEqual(normal.Result.TrianglePatchIds,diagnostic.Result.TrianglePatchIds);
            CollectionAssert.AreEqual(normal.Decisions,diagnostic.Decisions);
            Assert.AreEqual(normal.Result.OmittedTriangles,diagnostic.Result.OmittedTriangles);
            Assert.IsFalse(diagnostic.Result.BudgetExceeded);
            for(int i=0;i<normal.Result.Patches.Length;i++)
                CollectionAssert.AreEqual(normal.Result.PersistentEvidence.PatchSourceTriangleIds[i],diagnostic.Result.PersistentEvidence.PatchSourceTriangleIds[i]);
            Assert.AreEqual(settingsBefore,JsonUtility.ToJson(f.Settings));unchanged();
        }

        [TestCase("frame")]
        [TestCase("work")]
        [TestCase("provenance")]
        [TestCase("protection")]
        [TestCase("retained-crossing")]
        public void DiagnosticBudgetDeferralDoesNotBypassOtherProfileGuards(string defect)
        {
            var f=CreateFixture();var candidates=AssemblyCandidates(f);f.Settings.MaxTriangleCount=f.Primary.TriangleCount;
            if(defect=="frame")Slab(f).MeasuredUpAxis=-1;
            if(defect=="work")f.Settings.MaxPlaneComparisons=1;
            if(defect=="provenance")f.Input.SourceTriangleIds[1]=f.Input.SourceTriangleIds[0];
            if(defect=="protection")f.Settings.Regions=new[]{new StructureProxyRegion{Bounds=new Bounds(Vector3.zero,Vector3.one*100),ProtectOpenings=true}};
            if(defect=="retained-crossing") {
                int offset=f.Primary.Positions.Length;
                f.Primary.Positions=f.Primary.Positions.Concat(new[]{new Vector3(0,3.25f,.5f),new Vector3(0,3.75f,1.5f),new Vector3(0,4.25f,.5f)}).ToArray();
                f.Primary.Indices=f.Primary.Indices.Concat(new[]{offset,offset+1,offset+2}).ToArray();
                f.Primary.TrianglePatchIds=f.Primary.TrianglePatchIds.Concat(new[]{"retained-roof"}).ToArray();
                f.Primary.Patches[0].OutputTriangles++;
            }
            var unchanged=Snapshot(f);string settingsBefore=JsonUtility.ToJson(f.Settings);
            var normal=StructureProxyInstancePrimitiveAssembly.Supplement(f.Input,f.Primary,candidates,f.Settings);
            var diagnostic=StructureProxyInstancePrimitiveAssembly.SupplementDiagnosticDeferredBudget(f.Input,f.Primary,candidates,f.Settings);
            Assert.IsFalse(AcceptedProfile(normal));Assert.IsFalse(AcceptedProfile(diagnostic));
            Assert.IsTrue(normal.Decisions.Any(d=>d.Contains("coherent measured profile rejected:")&&!d.Contains("combined triangle budget exceeded")),string.Join("; ",normal.Decisions));
            CollectionAssert.AreEqual(normal.Decisions,diagnostic.Decisions);
            CollectionAssert.AreEqual(normal.Result.Positions,diagnostic.Result.Positions);
            CollectionAssert.AreEqual(normal.Result.Indices,diagnostic.Result.Indices);
            Assert.AreEqual(normal.Result.BudgetExceeded,diagnostic.Result.BudgetExceeded);
            Assert.AreEqual(settingsBefore,JsonUtility.ToJson(f.Settings));unchanged();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void BothAssemblyModesHonorCancellationWithoutMutatingInputs(bool deferred)
        {
            var f=CreateFixture();var candidates=AssemblyCandidates(f);f.Settings.MaxTriangleCount=f.Primary.TriangleCount;
            var unchanged=Snapshot(f);string settingsBefore=JsonUtility.ToJson(f.Settings);
            Assert.Throws<OperationCanceledException>(()=> {
                if(deferred)StructureProxyInstancePrimitiveAssembly.SupplementDiagnosticDeferredBudget(f.Input,f.Primary,candidates,f.Settings,new CancellationToken(true));
                else StructureProxyInstancePrimitiveAssembly.Supplement(f.Input,f.Primary,candidates,f.Settings,new CancellationToken(true));
            });
            Assert.AreEqual(settingsBefore,JsonUtility.ToJson(f.Settings));unchanged();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ProvenProfileEntersCompleteSupplementPipelineWithoutLegacyKindRejection(bool mirrored)
        {
            var matrix=Matrix4x4.TRS(new Vector3(8,4,16),Quaternion.identity,new Vector3(mirrored?-1:1,1,1));
            var f=CreateFixture(matrix,otherDiagonal:mirrored);Slab(f).MeasuredLocalErrorLimit=.2f;
            foreach(var part in f.Owner.MeasuredParts)part.Kind="MeasuredStructuralParts";
            var unchanged=Snapshot(f);var candidates=new StructureProxyInstancePrimitiveResult();candidates.Candidates.Add(f.Owner);
            var result=StructureProxyInstancePrimitiveAssembly.Supplement(f.Input,f.Primary,candidates,f.Settings);
            Assert.AreEqual(1,result.AddedOwners);
            Assert.IsTrue(result.Decisions.Any(d=>d.Contains("coherent measured profile with atomic support-cap replacement")),
                string.Join("; ",result.Decisions));
            CollectionAssert.AreEqual(f.Primary.Positions,result.Result.Positions.Take(f.Primary.Positions.Length));
            CollectionAssert.AreEqual(f.Primary.Indices,result.Result.Indices.Take(f.Primary.Indices.Length));
            var retained=new HashSet<int>(f.RoofFaces.Select(face=>f.Input.SourceTriangleIds[face]));
            foreach(var claims in result.Result.PersistentEvidence.PatchSourceTriangleIds.Skip(f.Primary.Patches.Length))
                Assert.IsFalse(claims.Any(retained.Contains),"New profile/support triangles cannot borrow retained roof provenance.");
            int omittedCaps=0;
            foreach(var support in f.Supports) {
                var local=support.Positions.Select(matrix.inverse.MultiplyPoint3x4).ToArray();float top=local.Max(p=>p.y);
                for(int t=0;t<support.Indices.Length;t+=3) {
                    var ids=support.Indices.Skip(t).Take(3).ToArray();if(ids.Any(v=>Mathf.Abs(local[v].y-top)>1e-5f))continue;
                    var cap=ids.Select(v=>support.Positions[v]).ToArray();bool found=false;
                    for(int j=f.Primary.Indices.Length;j<result.Result.Indices.Length;j+=3) {
                        var tri=result.Result.Indices.Skip(j).Take(3).Select(v=>result.Result.Positions[v]).ToArray();
                        if(cap.All(p=>tri.Any(q=>q.Equals(p)))){found=true;break;}
                    }
                    Assert.IsFalse(found,"A proved coherent profile must omit its original generated support cap.");omittedCaps++;
                }
            }
            Assert.AreEqual(4,omittedCaps);unchanged();
        }
    }
}
