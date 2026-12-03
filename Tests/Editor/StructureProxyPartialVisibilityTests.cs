using System;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyPartialVisibilityTests
    {
        static (Vector3[] positions, int[] indices) Box(Vector3 halfSize, Vector3 center)
        {
            float x = halfSize.x, y = halfSize.y, z = halfSize.z;
            return (new[] {
                new Vector3(-x,-y,-z), new Vector3(x,-y,-z), new Vector3(x,y,-z), new Vector3(-x,y,-z),
                new Vector3(-x,-y,z), new Vector3(x,-y,z), new Vector3(x,y,z), new Vector3(-x,y,z)
            }.Select(p => p + center).ToArray(), new[] {
                0,2,1, 0,3,2, 4,5,6, 4,6,7, 0,1,5, 0,5,4,
                3,7,6, 3,6,2, 0,4,7, 0,7,3, 1,2,6, 1,6,5
            });
        }

        static (StructureProxyInput input, StructureProxyResult primary,
            StructureProxyInstancePrimitiveResult candidates) Fixture(bool enclosed)
        {
            var outer = Box(new Vector3(1, 3, 1), Vector3.zero);
            var inner = Box(new Vector3(.2f, 2, .2f), enclosed ? Vector3.zero : Vector3.right * 3);
            var allPositions = outer.positions.Concat(inner.positions).ToArray();
            var bounds = new Bounds(allPositions[0], Vector3.zero);
            foreach (var point in allPositions) bounds.Encapsulate(point);
            var input = new StructureProxyInput {
                Positions = allPositions,
                Indices = outer.indices.Concat(inner.indices.Select(i => i + outer.positions.Length)).ToArray(),
                FaceOwners = Enumerable.Repeat(0, 24).ToArray(), FaceMaterials = Enumerable.Repeat(-1, 24).ToArray(),
                SourceTriangleIds = Enumerable.Range(100, 24).ToArray(), FaceLocalTriangleIds = Enumerable.Range(0, 24).ToArray(),
                Owners = new[] { new StructureProxySourceOwner { NodeId = 0, LocalToCapture = Matrix4x4.identity, LocalBounds = bounds } },
                Nodes = new[] { new StructureProxySourceNode { ParentId = -1 } }
            };
            var primary = new StructureProxyResult {
                Positions = outer.positions, Indices = outer.indices, TrianglePatchIds = Enumerable.Repeat("outer", 12).ToArray(),
                SourceTriangles = 24, OmittedTriangles = 12,
                Patches = new[] { new StructureProxyPatchReport { Id = "outer", OutputTriangles = 12 } },
                PersistentEvidence = new StructureProxyPersistentReport {
                    PatchOwnerIds = new[] { new[] { 0 } },
                    PatchSourceTriangleIds = new[] { Enumerable.Range(100, 12).ToArray() },
                    PatchReasons = new[] { "visible outer shell" }
                }
            };
            var normals = new Vector3[inner.positions.Length];
            for (int f = 0; f < inner.indices.Length; f += 3) {
                var a = inner.positions[inner.indices[f]]; var b = inner.positions[inner.indices[f + 1]];
                var c = inner.positions[inner.indices[f + 2]];
                var normal = Vector3.Cross(b - a, c - a).normalized;
                for (int k = 0; k < 3; k++) normals[inner.indices[f + k]] += normal;
            }
            for (int i = 0; i < normals.Length; i++) normals[i].Normalize();
            var part = new StructureProxyInstancePrimitiveCandidate {
                OwnerId = 0, Kind = "MeasuredStructuralParts", StructuralRole = "SubstantialVerticalSupport",
                Positions = inner.positions, Normals = normals, Indices = inner.indices,
                InputTriangleIndices = Enumerable.Range(12, 12).ToArray(), SourceTriangleIds = Enumerable.Range(112, 12).ToArray()
            };
            var candidate = new StructureProxyInstancePrimitiveCandidate {
                OwnerId = 0, Kind = part.Kind, StructuralRole = part.StructuralRole,
                Positions = part.Positions, Normals = part.Normals, Indices = part.Indices,
                InputTriangleIndices = part.InputTriangleIndices, SourceTriangleIds = part.SourceTriangleIds,
                MeasuredParts = new[] { part }
            };
            var candidates = new StructureProxyInstancePrimitiveResult(); candidates.Candidates.Add(candidate);
            return (input, primary, candidates);
        }

        static int AttributedFirstHits(StructureProxyInput input, StructureProxyInstancePrimitiveCandidate part)
        {
            var bvh = new TriangleBvh(input.Positions, input.Indices);
            var bounds = new Bounds(input.Positions[0], Vector3.zero);
            foreach (var point in input.Positions) bounds.Encapsulate(point);
            float reach = bounds.size.magnitude * 2; int attributed = 0;
            for (int f = 0; f < part.Indices.Length; f += 3) {
                var a = part.Positions[part.Indices[f]]; var b = part.Positions[part.Indices[f + 1]];
                var c = part.Positions[part.Indices[f + 2]];
                var normal = Vector3.Cross(b - a, c - a).normalized;
                var hit = bvh.Raycast((a + b + c) / 3 + normal * reach, -normal, reach * 1.01f);
                if (Array.IndexOf(part.InputTriangleIndices, hit.triangleIndex) >= 0) attributed++;
            }
            return attributed;
        }

        [Test]
        public void EnclosedPartCannotBorrowExteriorEvidenceFromItsOwnOwner()
        {
            var fixture = Fixture(true);
            Assert.AreEqual(0, AttributedFirstHits(fixture.input, fixture.candidates.Candidates[0]),
                "The same-owner outer shell hides every candidate face.");
            var report = StructureProxyInstancePrimitiveAssembly.Supplement(fixture.input, fixture.primary,
                fixture.candidates, new StructureProxySettings());
            Assert.AreEqual(0, report.AddedOwners);
            Assert.AreEqual(12, report.Result.TriangleCount);
            Assert.AreEqual(12, report.Result.OmittedTriangles);
            Assert.AreSame(fixture.primary, report.Result);
        }

        [Test]
        public void ExposedDisjointPartOfTheSameOwnerCanStillBeSupplemented()
        {
            var fixture = Fixture(false);
            Assert.GreaterOrEqual(AttributedFirstHits(fixture.input, fixture.candidates.Candidates[0]), 2);
            var report = StructureProxyInstancePrimitiveAssembly.Supplement(fixture.input, fixture.primary,
                fixture.candidates, new StructureProxySettings());
            Assert.AreEqual(1, report.AddedOwners);
            Assert.AreEqual(24, report.Result.TriangleCount);
            Assert.AreEqual(0, report.Result.OmittedTriangles);
            Assert.AreEqual(12, fixture.primary.TriangleCount, "Do not modify the primary result.");
            Assert.AreEqual(12, fixture.primary.OmittedTriangles);
            foreach (var sources in report.Result.PersistentEvidence.PatchSourceTriangleIds.Skip(1))
                CollectionAssert.AreEqual(Enumerable.Range(112, 12), sources);
        }
    }
}