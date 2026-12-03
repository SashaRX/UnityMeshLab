using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyInstancePrimitivesTests
    {
        internal static RemeshNative.IndexedMesh Prism() => CollisionShapeFitter.Extrude(new List<Vector2> {
            new Vector2(-.2f,-2), new Vector2(.2f,-2), new Vector2(.2f,2), new Vector2(-.2f,2) }, -.2f,.2f);

        internal static StructureProxyInput Input(RemeshNative.IndexedMesh mesh, params Matrix4x4[] transforms)
        {
            var p = new List<Vector3>(); var ix = new List<int>(); var owners = new List<int>();
            var localIds = new List<int>(); var sourceIds = new List<int>();
            for (int owner = 0; owner < transforms.Length; owner++)
            {
                int offset = p.Count;
                p.AddRange(mesh.positions.Select(v => transforms[owner].MultiplyPoint3x4(v)));
                ix.AddRange(mesh.indices.Select(i => i + offset));
                for (int f = 0; f < mesh.indices.Length / 3; f++)
                { owners.Add(owner); localIds.Add(f); sourceIds.Add(100 + sourceIds.Count); }
            }
            return new StructureProxyInput { Positions = p.ToArray(), Indices = ix.ToArray(), FaceOwners = owners.ToArray(),
                FaceLocalTriangleIds = localIds.ToArray(), SourceTriangleIds = sourceIds.ToArray(),
                Owners = transforms.Select((t, i) => new StructureProxySourceOwner { LocalToCapture = t,
                    SourceMeshId = "different-mesh-" + i, GeometrySignature = "same-geometry" }).ToArray() };
        }

        [Test]
        public void IdenticalGeometryReusesLocalFitAcrossDistinctMeshesAndTransforms()
        {
            var input = Input(Prism(), Matrix4x4.identity, Matrix4x4.TRS(new Vector3(5, 2, 1),
                Quaternion.Euler(10, 32, 0), new Vector3(-2, 3, .5f)));
            var before = (Vector3[])input.Positions.Clone();
            var result = StructureProxyInstancePrimitives.Build(input, new StructureProxySettings());
            Assert.AreEqual(2, result.Candidates.Count);
            Assert.AreEqual(1, result.TemplatesBuilt);
            Assert.AreEqual(1, result.TemplateReuses);
            CollectionAssert.AreEqual(before, input.Positions);
            Assert.AreEqual(100, result.Candidates[0].SourceTriangleIds[0]);
            foreach (var candidate in result.Candidates)
                for (int f = 0; f < candidate.Indices.Length; f += 3)
                {
                    int a = candidate.Indices[f], b = candidate.Indices[f + 1], c = candidate.Indices[f + 2];
                    Assert.Greater(Vector3.Dot(Vector3.Cross(candidate.Positions[b] - candidate.Positions[a],
                        candidate.Positions[c] - candidate.Positions[a]).normalized, candidate.Normals[a]), .999f);
                }
        }

        [Test]
        public void RealCaptureMirroredNonuniformInstanceReusesTemplate()
        {
            var root = new GameObject("primitive-capture-test");
            var mesh = new Mesh();
            try
            {
                var data = Prism(); mesh.vertices = data.positions; mesh.triangles = data.indices;
                mesh.RecalculateNormals(); mesh.RecalculateBounds();
                var renderers = new List<Renderer>();
                for (int i = 0; i < 2; i++)
                {
                    var go = new GameObject("instance"); go.transform.SetParent(root.transform, false);
                    go.transform.localPosition = Vector3.right * i * 5;
                    if (i == 1) { go.transform.localScale = new Vector3(-2, 3, .5f); go.transform.localRotation = Quaternion.Euler(0, 32, 0); }
                    go.AddComponent<MeshFilter>().sharedMesh = mesh; renderers.Add(go.AddComponent<MeshRenderer>());
                }
                var input = RemeshSource.Capture(Matrix4x4.identity, renderers, geometryOnly: true, captureRoot: root.transform).ToStructureProxyInput();
                var result = StructureProxyInstancePrimitives.Build(input, new StructureProxySettings());
                Assert.AreEqual(2, result.Candidates.Count);
                Assert.AreEqual(1, result.TemplateReuses, "Capture winding reversal must not invalidate matching local geometry.");
            }
            finally { UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void DifferentLocalFaceEvidenceNeverReusesTemplate()
        {
            var input = Input(Prism(), Matrix4x4.identity, Matrix4x4.Translate(Vector3.right * 3));
            input.FaceLocalTriangleIds[12] = 999;
            var result = StructureProxyInstancePrimitives.Build(input, new StructureProxySettings());
            Assert.AreEqual(0, result.TemplateReuses);
            Assert.AreEqual(2, result.TemplatesBuilt);
        }

        [Test]
        public void MissingLocalIdsDisableCacheWithoutDisablingFit()
        {
            var input = Input(Prism(), Matrix4x4.identity, Matrix4x4.identity);
            input.FaceLocalTriangleIds = null;
            var result = StructureProxyInstancePrimitives.Build(input, new StructureProxySettings());
            Assert.AreEqual(2, result.Candidates.Count);
            Assert.AreEqual(0, result.TemplateReuses);
        }

        [Test]
        public void OpenAndFlatOwnersDoNotBecomeSolidBoxes()
        {
            var mesh = Prism();
            mesh.indices = mesh.indices.Take(6).ToArray();
            Assert.IsEmpty(StructureProxyInstancePrimitives.Build(Input(mesh, Matrix4x4.identity), new StructureProxySettings()).Candidates);
            mesh = Prism();
            for (int i = 0; i < mesh.positions.Length; i++) mesh.positions[i].z = 0;
            Assert.IsEmpty(StructureProxyInstancePrimitives.Build(Input(mesh, Matrix4x4.identity), new StructureProxySettings()).Candidates);
        }

        [Test]
        public void SeparatedPostsAreNotBridgedByConvexHull()
        {
            var left = Prism(); var right = Prism();
            var mesh = new RemeshNative.IndexedMesh { positions = left.positions.Concat(right.positions.Select(p => p + Vector3.right * 4)).ToArray(),
                indices = left.indices.Concat(right.indices.Select(i => i + left.positions.Length)).ToArray() };
            var result = StructureProxyInstancePrimitives.Build(Input(mesh, Matrix4x4.identity), new StructureProxySettings());
            foreach (var candidate in result.Candidates)
                Assert.Less(new TriangleBvh(candidate.Positions, candidate.Indices).Raycast(new Vector3(2, 0, -5), Vector3.forward, 10).triangleIndex, 0);
        }

        [Test]
        public void WindowFrameCannotBecomeFilledPrism()
        {
            var bar = Prism(); var positions = new List<Vector3>(); var indices = new List<int>();
            var transforms = new[] { Matrix4x4.Translate(Vector3.left * 2), Matrix4x4.Translate(Vector3.right * 2),
                Matrix4x4.TRS(Vector3.up * 2, Quaternion.Euler(0, 0, 90), Vector3.one),
                Matrix4x4.TRS(Vector3.down * 2, Quaternion.Euler(0, 0, 90), Vector3.one) };
            foreach (var transform in transforms)
            {
                int offset = positions.Count;
                positions.AddRange(bar.positions.Select(p => transform.MultiplyPoint3x4(p)));
                indices.AddRange(bar.indices.Select(i => i + offset));
            }
            var frame = new RemeshNative.IndexedMesh { positions = positions.ToArray(), indices = indices.ToArray() };
            var result = StructureProxyInstancePrimitives.Build(Input(frame, Matrix4x4.identity), new StructureProxySettings());
            foreach (var candidate in result.Candidates)
                Assert.Less(new TriangleBvh(candidate.Positions, candidate.Indices).Raycast(new Vector3(0, 0, -5), Vector3.forward, 10).triangleIndex, 0,
                    "A reconstructed frame may retain its rim, but must not fill its opening.");
        }

        [Test]
        public void CompositePorticoTemplateKeepsPassageBetweenSupports()
        {
            var bar = Prism(); var points = new List<Vector3>(); var triangles = new List<int>();
            var transforms = new[] { Matrix4x4.Translate(Vector3.left * 2), Matrix4x4.Translate(Vector3.right * 2),
                Matrix4x4.TRS(Vector3.up * 2, Quaternion.Euler(0, 0, 90), Vector3.one) };
            foreach (var transform in transforms)
                for (int f = 0; f < bar.indices.Length; f += 3)
                {
                    var a = transform.MultiplyPoint3x4(bar.positions[bar.indices[f]]);
                    var b = transform.MultiplyPoint3x4(bar.positions[bar.indices[f + 1]]);
                    var c = transform.MultiplyPoint3x4(bar.positions[bar.indices[f + 2]]);
                    var ab = (a + b) / 2; var bc = (b + c) / 2; var ca = (c + a) / 2;
                    var face = new[] { a, ab, ca, ab, b, bc, ca, bc, c, ab, bc, ca };
                    foreach (var point in face) { triangles.Add(points.Count); points.Add(point); }
                }
            var mesh = new RemeshNative.IndexedMesh { positions = points.ToArray(), indices = triangles.ToArray() };
            var result = StructureProxyInstancePrimitives.Build(Input(mesh, Matrix4x4.identity), new StructureProxySettings());
            Assert.AreEqual(1, result.Candidates.Count);
            var candidate = result.Candidates[0];
            Assert.AreEqual("OwnerPlanarTemplate", candidate.Kind);
            var hit = new TriangleBvh(candidate.Positions, candidate.Indices).Raycast(new Vector3(0, 0, -5), Vector3.forward, 10);
            Assert.Less(hit.triangleIndex, 0, "The passage must not be sealed by an owner hull.");
            Assert.Less(candidate.Indices.Length, mesh.indices.Length);
        }

        internal static RemeshNative.IndexedMesh LayeredPortico()
        {
            var vertices = new List<Vector3>(); var indices = new List<int>();
            var minima = new[] { new Vector3(-3, 0, -.1f), new Vector3(-3, 0, 1),
                new Vector3(2.4f, 0, 1), new Vector3(-3, 4, 1) };
            var maxima = new[] { new Vector3(3, 5, 0), new Vector3(-2.4f, 4, 2),
                new Vector3(3, 4, 2), new Vector3(3, 5, 2) };
            for (int i = 0; i < minima.Length; i++)
            {
                var box = CollisionElementPreprocessor.Box(new MeshGeometry.OrientedBounds { origin = Vector3.zero,
                    axes = new[] { Vector3.right, Vector3.up, Vector3.forward }, min = minima[i], max = maxima[i] });
                int offset = vertices.Count; vertices.AddRange(box.positions);
                indices.AddRange(box.indices.Select(index => index + offset));
            }
            return new RemeshNative.IndexedMesh { positions = vertices.ToArray(), indices = indices.ToArray() };
        }

        [Test]
        public void StructuralPartsKeepSubsetProvenanceAcrossCachedMirroredInstances()
        {
            var mesh = LayeredPortico(); int faces = mesh.indices.Length / 3;
            var input = Input(mesh, Matrix4x4.identity, Matrix4x4.TRS(new Vector3(10, 0, 0),
                Quaternion.identity, new Vector3(-2, 1, 1)));
            var result = StructureProxyInstancePrimitives.Build(input, new StructureProxySettings());
            Assert.AreEqual(2, result.Candidates.Count); Assert.AreEqual(1, result.TemplateReuses);
            for (int owner = 0; owner < 2; owner++)
            {
                var candidate = result.Candidates[owner];
                Assert.AreEqual("MeasuredStructuralParts", candidate.Kind);
                Assert.AreEqual("MeasuredStructuralAssembly", candidate.StructuralRole);
                Assert.AreEqual(1, candidate.MeasuredParts.Count(p => p.IsMeasuredSlab));
                Assert.IsTrue(candidate.MeasuredParts.Last().IsMeasuredSlab);
                foreach (var part in candidate.MeasuredParts)
                {
                    Assert.AreEqual(1, part.MeasuredUpAxis);
                    Assert.AreEqual(2, part.MeasuredDepthAxis);
                    Assert.AreEqual(1, part.MeasuredDepthSign);
                }
                CollectionAssert.AreEqual(Enumerable.Range(owner * faces + 12, faces - 12), candidate.InputTriangleIndices);
                CollectionAssert.AreEqual(candidate.InputTriangleIndices.Select(f => input.SourceTriangleIds[f]), candidate.SourceTriangleIds);
                Assert.Less(candidate.Indices.Length, mesh.indices.Length);
                for (int f = 0; f < candidate.Indices.Length; f += 3)
                {
                    int a = candidate.Indices[f], b = candidate.Indices[f + 1], c = candidate.Indices[f + 2];
                    Assert.Greater(Vector3.Dot(Vector3.Cross(candidate.Positions[b] - candidate.Positions[a],
                        candidate.Positions[c] - candidate.Positions[a]).normalized, candidate.Normals[a]), .999f);
                }
            }
            var first = result.Candidates[0];
            Assert.Less(new TriangleBvh(first.Positions, first.Indices).Raycast(new Vector3(0, 2, .5f), Vector3.forward, 3).triangleIndex, 0);
        }

        [Test]
        public void StructuralPartsDoNotClaimCrossingDetailByBoundsOverlap()
        {
            var mesh = LayeredPortico(); int detailFace = mesh.indices.Length / 3;
            int offset = mesh.positions.Length;
            mesh.positions = mesh.positions.Concat(new[] { new Vector3(-2.6f, 3.8f, 1),
                new Vector3(2.6f, .2f, 1), new Vector3(0, 2, 2) }).ToArray();
            mesh.indices = mesh.indices.Concat(new[] { offset, offset + 1, offset + 2 }).ToArray();
            var result = StructureProxyInstancePrimitives.Build(Input(mesh, Matrix4x4.identity), new StructureProxySettings());
            Assert.AreEqual(1, result.Candidates.Count);
            Assert.AreEqual("MeasuredStructuralParts", result.Candidates[0].Kind);
            CollectionAssert.DoesNotContain(result.Candidates[0].InputTriangleIndices, detailFace);
            CollectionAssert.DoesNotContain(result.Candidates[0].SourceTriangleIds, 100 + detailFace);
        }

        static Vector3[] SteppedPortico(int subdivisions, bool alternate, bool gap = false)
        {
            var points = new List<Vector3>();
            var minima = new[] { new Vector3(-3, 0, -.1f), new Vector3(-2.9f, 0, 1),
                new Vector3(2.1f, 0, 1), new Vector3(-2.7f, gap ? 2.3f : 2, 1.45f),
                new Vector3(2.3f, gap ? 2.3f : 2, 1.45f), new Vector3(-3, 4, 1) };
            var maxima = new[] { new Vector3(3, 5, 0), new Vector3(-2.1f, 2, 1.9f),
                new Vector3(2.9f, 2, 1.9f), new Vector3(-2.3f, 4, 1.85f),
                new Vector3(2.7f, 4, 1.85f), new Vector3(3, 5, 1.9f) };
            for (int box = 0; box < minima.Length; box++)
                for (int axis = 0; axis < 3; axis++)
                    for (int side = 0; side < 2; side++)
                        for (int y = 0; y < subdivisions; y++)
                            for (int x = 0; x < subdivisions; x++)
                            {
                                var corners = new Vector3[4];
                                for (int c = 0; c < 4; c++)
                                {
                                    var p = minima[box]; p[axis] = side == 0 ? minima[box][axis] : maxima[box][axis];
                                    int u = (axis + 1) % 3, v = (axis + 2) % 3;
                                    p[u] = Mathf.Lerp(minima[box][u], maxima[box][u], (x + (c == 1 || c == 2 ? 1 : 0)) / (float)subdivisions);
                                    p[v] = Mathf.Lerp(minima[box][v], maxima[box][v], (y + (c >= 2 ? 1 : 0)) / (float)subdivisions);
                                    corners[c] = p;
                                }
                                var order = alternate ? new[] { 0, 1, 3, 1, 2, 3 } : new[] { 0, 1, 2, 0, 2, 3 };
                                foreach (int c in order) points.Add(corners[c]);
                            }
            return points.ToArray();
        }

        [TestCase(1, false)]
        [TestCase(1, true)]
        [TestCase(4, false)]
        [TestCase(4, true)]
        public void StructuralHeightBandsKeepSteppedSupportsAndFaceProvenance(int subdivisions, bool alternate)
        {
            var points = SteppedPortico(subdivisions, alternate);
            var fit = StructureProxyInstancePrimitivesParts.Build(points, default);
            Assert.IsNotNull(fit, "Subdivision or diagonal choice must not erase the tall coplanar surface evidence.");
            Assert.Less(fit.SampledError, .001f);
            var bvh = new TriangleBvh(fit.Mesh.positions, fit.Mesh.indices);
            Assert.Less(bvh.Raycast(new Vector3(0, 2.5f, .5f), Vector3.forward, 3).triangleIndex, 0);
            // At the upper shaft height the broad base's rear portion remains empty.
            Assert.Less(bvh.Raycast(new Vector3(-4, 3, 1.1f), Vector3.right, 8).triangleIndex, 0);
            foreach (float height in new[] { .1f, 1.99f, 2.01f, 3.9f })
                Assert.GreaterOrEqual(bvh.Raycast(new Vector3(-2.5f, height, .5f), Vector3.forward, 3).triangleIndex, 0,
                    "Contiguous measured base and shaft must not acquire a height gap.");
            int rearFaces = 12 * subdivisions * subdivisions;
            CollectionAssert.AreEqual(Enumerable.Range(rearFaces, points.Length / 3 - rearFaces), fit.SourceFaces,
                "Rear layer is excluded, every fully represented source face retains provenance.");
        }

        [TestCase(0, false)]
        [TestCase(1, false)]
        [TestCase(2, false)]
        [TestCase(0, true)]
        [TestCase(1, true)]
        [TestCase(2, true)]
        public void StructuralHeightBandsUseMeasuredAxes(int permutation, bool mirrored)
        {
            var points = SteppedPortico(2, true).Select(p =>
            {
                var q = Vector3.zero;
                for (int axis = 0; axis < 3; axis++) q[(axis + permutation) % 3] = p[axis];
                if (mirrored) q[(2 + permutation) % 3] *= -1;
                return q;
            }).ToArray();
            var fit = StructureProxyInstancePrimitivesParts.Build(points, default);
            Assert.IsNotNull(fit);
            Assert.AreEqual((1 + permutation) % 3, fit.UpAxis);
            Assert.AreEqual((2 + permutation) % 3, fit.DepthAxis);
            Assert.AreEqual(mirrored ? -1 : 1, fit.DepthSign);
            Assert.Less(fit.SampledError, .001f);
            CollectionAssert.AreEqual(Enumerable.Range(48, points.Length / 3 - 48), fit.SourceFaces);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void StructuralPartsExposeContainedPerPartProvenance(bool stepped)
        {
            var mesh = LayeredPortico();
            var points = stepped ? SteppedPortico(3, true) : mesh.indices.Select(i => mesh.positions[i]).ToArray();
            var fit = StructureProxyInstancePrimitivesParts.Build(points, default);
            Assert.IsNotNull(fit);
            Assert.AreEqual(stepped ? 5 : 3, fit.PartMeshes.Length);
            Assert.AreEqual(fit.PartMeshes.Length, fit.PartSourceFaces.Length);
            CollectionAssert.AreEqual(fit.SourceFaces, fit.PartSourceFaces.SelectMany(f => f).Distinct().OrderBy(f => f));
            var ownerBounds = new Bounds(points[0], Vector3.zero);
            foreach (var p in points) ownerBounds.Encapsulate(p);
            float epsilon = ownerBounds.size.magnitude * .003f;
            int offset = 0; int indexOffset = 0;
            for (int part = 0; part < fit.PartMeshes.Length; part++)
            {
                var piece = fit.PartMeshes[part];
                CollectionAssert.AreEqual(piece.positions, fit.Mesh.positions.Skip(offset).Take(piece.positions.Length));
                CollectionAssert.AreEqual(piece.indices.Select(i => i + offset), fit.Mesh.indices.Skip(indexOffset).Take(piece.indices.Length));
                offset += piece.positions.Length; indexOffset += piece.indices.Length;
                var domain = new Bounds(piece.positions[0], Vector3.zero);
                foreach (var p in piece.positions) domain.Encapsulate(p);
                domain.Expand(epsilon * 2);
                foreach (int face in fit.PartSourceFaces[part])
                {
                    Assert.GreaterOrEqual(face, stepped ? 108 : 12, "The rear layer never belongs to a projecting part.");
                    for (int corner = 0; corner < 3; corner++)
                        Assert.IsTrue(domain.Contains(points[face * 3 + corner]), "Every attributed face is fully contained in that part.");
                }
            }
            Assert.AreEqual(fit.Mesh.positions.Length, offset);
            Assert.AreEqual(fit.Mesh.indices.Length, indexOffset);
        }

        [Test]
        public void StructuralHeightBandsDoNotInventSupportAcrossMeasuredGap()
        {
            var fit = StructureProxyInstancePrimitivesParts.Build(SteppedPortico(4, true, true), default);
            Assert.IsNull(fit, "Disconnected height intervals must not be bridged by an owner-wide support box.");
        }

        internal static RemeshNative.IndexedMesh Subdivide(RemeshNative.IndexedMesh source)
        {
            var positions = new List<Vector3>();
            for (int f = 0; f < source.indices.Length; f += 3)
            {
                var a = source.positions[source.indices[f]]; var b = source.positions[source.indices[f + 1]]; var c = source.positions[source.indices[f + 2]];
                var ab = (a + b) * .5f; var bc = (b + c) * .5f; var ca = (c + a) * .5f;
                positions.AddRange(new[] { a, ab, ca, ab, b, bc, ca, bc, c, ab, bc, ca });
            }
            return new RemeshNative.IndexedMesh { positions = positions.ToArray(), indices = Enumerable.Range(0, positions.Count).ToArray() };
        }

        [Test]
        public void MeasuredSurfaceDomainsRejectRepresentedTopAndUnsupportedRear()
        {
            var box = CollisionElementPreprocessor.Box(new MeshGeometry.OrientedBounds { origin = Vector3.zero,
                axes = new[] { Vector3.right, Vector3.up, Vector3.forward }, min = Vector3.zero, max = new Vector3(3, 1, 2) });
            var source = Subdivide(box); var points = new List<Vector3>(); var represented = new HashSet<int>();
            for (int f = 0; f < source.indices.Length; f += 3)
            {
                var a = source.positions[f]; var b = source.positions[f + 1]; var c = source.positions[f + 2];
                var normal = Vector3.Cross(b - a, c - a).normalized;
                if (Vector3.Dot(normal, Vector3.back) > .99f) continue;
                if (Vector3.Dot(normal, Vector3.up) > .99f) represented.Add(points.Count / 3);
                points.AddRange(new[] { a, b, c });
            }
            var before = points.ToArray();
            var domains = StructureProxyInstancePrimitivesParts.SurfaceDomains(points.ToArray(),
                Enumerable.Range(0, points.Count / 3).ToArray(), box, represented, .1f, new StructureProxySettings(), default);
            Assert.AreEqual(4, domains.Count);
            Assert.AreEqual(8, domains.Sum(d => d.Mesh.indices.Length / 3));
            foreach (var domain in domains)
            {
                Assert.Less(Vector3.Dot(domain.Normal, Vector3.up), .99f);
                Assert.Less(Vector3.Dot(domain.Normal, Vector3.back), .99f);
                Assert.IsFalse(domain.SourceFaces.Any(represented.Contains));
                Assert.Less(domain.Mesh.indices.Length / 3, domain.SourceFaces.Length);
                Assert.Less(domain.ContinuousErrorBound, 1e-6f);
            }
            CollectionAssert.AreEqual(before, points);
        }

        [Test]
        public void MeasuredSurfaceDomainsNeverFillProjectedAperture()
        {
            var box = CollisionElementPreprocessor.Box(new MeshGeometry.OrientedBounds { origin = Vector3.zero,
                axes = new[] { Vector3.right, Vector3.up, Vector3.forward }, min = Vector3.zero, max = new Vector3(3, 3, 2) });
            var rectangles = new[] { new Vector4(0, 0, 3, 1), new Vector4(0, 2, 3, 3),
                new Vector4(0, 1, 1, 2), new Vector4(2, 1, 3, 2) };
            var points = new List<Vector3>();
            foreach (var r in rectangles)
            {
                var a = new Vector3(r.x, r.y, 2); var b = new Vector3(r.z, r.y, 2);
                var c = new Vector3(r.z, r.w, 2); var d = new Vector3(r.x, r.w, 2);
                var piece = Subdivide(new RemeshNative.IndexedMesh { positions = new[] { a, b, c, d }, indices = new[] { 0, 1, 2, 0, 2, 3 } });
                points.AddRange(piece.positions);
            }
            var domains = StructureProxyInstancePrimitivesParts.SurfaceDomains(points.ToArray(),
                Enumerable.Range(0, points.Count / 3).ToArray(), box, new HashSet<int>(), .1f, new StructureProxySettings(), default);
            // Rejecting an ambiguous ring is safe; any admitted connected strips must keep its opening.
            foreach (var domain in domains)
                Assert.Less(new TriangleBvh(domain.Mesh.positions, domain.Mesh.indices).Raycast(
                    new Vector3(1.5f, 1.5f, 0), Vector3.forward, 3).triangleIndex, 0);
        }

        static Vector3[] QuadPoints(float left, float right, float depth)
        {
            var a = new Vector3(left, 0, depth); var b = new Vector3(right, 0, depth);
            var c = new Vector3(right, 1, depth); var d = new Vector3(left, 1, depth);
            return new[] { a, b, c, a, c, d };
        }

        static RemeshNative.IndexedMesh SurfaceTestBox() => CollisionElementPreprocessor.Box(new MeshGeometry.OrientedBounds {
            origin = Vector3.zero, axes = new[] { Vector3.right, Vector3.up, Vector3.forward },
            min = Vector3.zero, max = new Vector3(3, 1, 2) });

        [Test]
        public void MeasuredSurfaceDomainsRebuildMinimalQuadWithoutRequiringCountReduction()
        {
            var points = QuadPoints(0, 3, 2); var before = (Vector3[])points.Clone();
            var domains = StructureProxyInstancePrimitivesParts.SurfaceDomains(points, new[] { 0, 1 }, SurfaceTestBox(),
                new HashSet<int>(), .2f, new StructureProxySettings(), default);
            Assert.AreEqual(1, domains.Count); Assert.AreEqual(4, domains[0].Mesh.positions.Length);
            Assert.AreEqual(6, domains[0].Mesh.indices.Length); CollectionAssert.AreEqual(new[] { 0, 1 }, domains[0].SourceFaces);
            Assert.AreNotSame(points, domains[0].Mesh.positions); CollectionAssert.AreEqual(before, points);
            Assert.AreEqual(0, domains[0].ContinuousErrorBound);
        }

        [Test]
        public void MeasuredSurfaceDomainsRecoverDisjointQuadBesideRepresentedDomain()
        {
            var points = QuadPoints(0, 1, 2).Concat(QuadPoints(2, 3, 2)).ToArray();
            var domains = StructureProxyInstancePrimitivesParts.SurfaceDomains(points, new[] { 0, 1, 2, 3 }, SurfaceTestBox(),
                new HashSet<int> { 0, 1 }, .2f, new StructureProxySettings(), default);
            Assert.AreEqual(1, domains.Count); CollectionAssert.AreEqual(new[] { 2, 3 }, domains[0].SourceFaces);
            Assert.IsTrue(domains[0].Mesh.positions.All(p => p.x >= 2));
            Assert.Less(new TriangleBvh(domains[0].Mesh.positions, domains[0].Mesh.indices).Raycast(
                new Vector3(1.5f, .5f, 0), Vector3.forward, 3).triangleIndex, 0);
        }

        [Test]
        public void MeasuredSurfaceDomainsRejectProjectedOverlapEvenAtDifferentDepths()
        {
            var points = QuadPoints(0, 2, 1.9f).Concat(QuadPoints(1, 3, 2)).ToArray();
            var domains = StructureProxyInstancePrimitivesParts.SurfaceDomains(points, new[] { 0, 1, 2, 3 }, SurfaceTestBox(),
                new HashSet<int> { 0, 1 }, .2f, new StructureProxySettings(), default);
            Assert.IsEmpty(domains, "Different source IDs and depths do not authorize overlapping the represented projected domain.");
        }

        [Test]
        public void MeasuredSurfaceDomainsAllowOnlyBoundaryContactWithRepresentedDomain()
        {
            var points = QuadPoints(0, 1, 2).Concat(QuadPoints(1, 3, 2)).ToArray();
            var domains = StructureProxyInstancePrimitivesParts.SurfaceDomains(points, new[] { 0, 1, 2, 3 }, SurfaceTestBox(),
                new HashSet<int> { 0, 1 }, .2f, new StructureProxySettings(), default);
            Assert.AreEqual(1, domains.Count); CollectionAssert.AreEqual(new[] { 2, 3 }, domains[0].SourceFaces);
        }

        [Test]
        public void MeasuredSurfaceDomainsNeverCopyAnUnsimplifiedSourceTriangle()
        {
            var box = CollisionElementPreprocessor.Box(new MeshGeometry.OrientedBounds { origin = Vector3.zero,
                axes = new[] { Vector3.right, Vector3.up, Vector3.forward }, min = Vector3.zero, max = Vector3.one });
            var triangle = new[] { Vector3.zero, Vector3.right, Vector3.up };
            Assert.IsEmpty(StructureProxyInstancePrimitivesParts.SurfaceDomains(triangle, new[] { 0 }, box,
                new HashSet<int>(), .1f, new StructureProxySettings(), default));
        }

        [Test]
        public void StructuralPartsRejectInvalidInputAndObserveCancellation()
        {
            Assert.IsNull(StructureProxyInstancePrimitivesParts.Build(null, default));
            Assert.IsNull(StructureProxyInstancePrimitivesParts.Build(Array.Empty<Vector3>(), default));
            Assert.IsNull(StructureProxyInstancePrimitivesParts.Build(new Vector3[2], default));
            Assert.IsNull(StructureProxyInstancePrimitivesParts.Build(new[] { new Vector3(float.NaN, 0, 0), Vector3.zero, Vector3.one }, default));
            Assert.Throws<OperationCanceledException>(() => StructureProxyInstancePrimitivesParts.Build(null, new CancellationToken(true)));
        }

        [Test]
        public void ProtectedRegionsArePerInstanceAndCancellationIsObserved()
        {
            var input = Input(Prism(), Matrix4x4.identity, Matrix4x4.Translate(Vector3.right * 5));
            var settings = new StructureProxySettings { Regions = new[] { new StructureProxyRegion {
                Bounds = new Bounds(Vector3.zero, Vector3.one), ProtectOpenings = true } } };
            var result = StructureProxyInstancePrimitives.Build(input, settings);
            Assert.AreEqual(1, result.ProtectedOwners);
            Assert.AreEqual(1, result.Candidates.Count);
            Assert.AreEqual(1, result.Candidates[0].OwnerId);
            Assert.Throws<OperationCanceledException>(() => StructureProxyInstancePrimitives.Build(input, settings, new CancellationToken(true)));
        }
    }
}

