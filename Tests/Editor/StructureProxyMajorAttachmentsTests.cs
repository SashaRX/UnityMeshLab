using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class StructureProxyMajorAttachmentsTests
    {
        static readonly int[] BoxIndices = { 0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7,
            0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7 };

        sealed class Fixture
        {
            internal readonly List<Vector3> Positions = new List<Vector3>();
            internal readonly List<int> Indices = new List<int>(), Owners = new List<int>();
            internal int Count;
            internal void Box(float x0, float x1, float y0, float y1, float z0, float z1, int owner = -1)
            {
                if (owner < 0) owner = Count++;
                int first = Positions.Count;
                Positions.AddRange(new[] { new Vector3(x0, y0, z0), new Vector3(x1, y0, z0),
                    new Vector3(x1, y0, z1), new Vector3(x0, y0, z1), new Vector3(x0, y1, z0),
                    new Vector3(x1, y1, z0), new Vector3(x1, y1, z1), new Vector3(x0, y1, z1) });
                Indices.AddRange(BoxIndices.Select(i => i + first));
                Owners.AddRange(Enumerable.Repeat(owner, 12));
            }
            internal StructureProxyInput Input()
            {
                return new StructureProxyInput { Positions = Positions.ToArray(), Indices = Indices.ToArray(),
                    FaceOwners = Owners.ToArray(), SourceTriangleIds = Enumerable.Range(0, Owners.Count).Select(i => i * 7 + 103).ToArray(),
                    FaceMaterials = new int[Owners.Count],
                    Nodes = Enumerable.Range(0, Count + 1).Select(i => new StructureProxySourceNode { ParentId = i == 0 ? -1 : 0,
                        RelativePath = "This name must not classify geometry " + i }).ToArray(),
                    Owners = Enumerable.Range(0, Count).Select(i => new StructureProxySourceOwner { NodeId = i + 1,
                        LocalToCapture = Matrix4x4.identity, SourceMeshId = "family", GeometrySignature = "geometry-" + i }).ToArray() };
            }
        }

        static StructureProxyMajorFacadeScaffold.WallPanel[] Walls() => new[] {
            new StructureProxyMajorFacadeScaffold.WallPanel { Id = "body", A = new Vector3(-8,0,0),
                B = new Vector3(8,0,0), Normal = Vector3.forward, Bottom = 0, Top = 8 } };

        static StructureProxyMajorAttachments.Result Build(StructureProxyInput input,
            StructureProxySettings settings = null, StructureProxyMajorFacadeScaffold.WallPanel[] walls = null) =>
            StructureProxyMajorAttachments.Build(input, walls ?? Walls(), settings ?? new StructureProxySettings(),
                new StructureProxyMajorAttachments.Options { Enabled = true });

        [Test] public void BroadSlabAndSourceColumnsShareExactTopContactHeight()
        {
            var fixture = new Fixture();
            fixture.Box(-3, 3, 3, 3.5f, 0, 2);
            fixture.Box(-2.6f, -2.2f, 0, 2.9f, 1, 1.4f);
            fixture.Box(2.2f, 2.6f, 0, 2.9f, 1, 1.4f);
            var input = fixture.Input(); var before = (Vector3[])input.Positions.Clone();
            var result = Build(input);
            Assert.IsTrue(result.Completed); Assert.AreEqual(3, result.Components.Count);
            Assert.AreEqual(36, result.Components.Sum(c => c.Indices.Length / 3));
            var plate = result.Components.Single(c => c.Kind == "MajorPlate");
            foreach (var column in result.Components.Where(c => c.Kind == "MajorSupport"))
            { Assert.AreEqual(plate.Bottom, column.Top); Assert.That(column.MaximumAnchorMovement, Is.EqualTo(.1f).Within(.0001f)); }
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, result.ReplacedOwnerIds);
            CollectionAssert.AreEqual(input.SourceTriangleIds, result.SourceTriangleIds);
            CollectionAssert.AreEqual(before, input.Positions);
            Assert.IsFalse(result.RawSourceEquivalent); Assert.IsTrue(result.Components.All(c => c.HasSampledDeviation));
        }

        [Test] public void CompositePorticoUsesThreePrismsRatherThanClosingDoorway()
        {
            var fixture = new Fixture();
            fixture.Box(-3, 3, 3, 3.5f, 0, 2);
            fixture.Box(-2.6f, -2.2f, 0, 3, 1, 1.4f, 0);
            fixture.Box(2.2f, 2.6f, 0, 3, 1, 1.4f, 0);
            // Recessed door detail in the same owner must not become a solid portal infill.
            fixture.Box(-1, 1, 0, 2.5f, -.2f, 0, 0);
            var result = Build(fixture.Input());
            Assert.AreEqual(3, result.Components.Count);
            Assert.AreEqual(2, result.Components.Count(c => c.Kind == "MajorSupport"));
            Assert.AreEqual(36, result.Components.Sum(c => c.Indices.Length / 3));
            Assert.AreEqual(1, result.ReplacedOwnerIds.Length);
            Assert.That(result.Components.Where(c => c.Kind == "MajorSupport").All(c =>
                c.Positions.All(p => Mathf.Abs(p.x) > 2)), Is.True);
        }

        [Test] public void CaptureUpAndOwnerLocalUpDoNotHaveToBeLocalY()
        {
            var fixture = new Fixture(); fixture.Box(-3, 3, 3, 3.5f, 0, 2);
            var input = fixture.Input(); var rotation = Quaternion.Euler(0, 0, 90);
            input.Positions = input.Positions.Select(p => rotation * p).ToArray(); input.Up = rotation * Vector3.up;
            var owner = input.Owners[0]; owner.LocalToCapture = Matrix4x4.Rotate(Quaternion.Euler(90, 0, 0)); input.Owners[0] = owner;
            var walls = Walls(); walls[0].A = rotation * walls[0].A; walls[0].B = rotation * walls[0].B;
            walls[0].Normal = rotation * walls[0].Normal;
            var result = Build(input, walls: walls);
            Assert.AreEqual(1, result.Components.Count); Assert.AreEqual(12, result.Components[0].Indices.Length / 3);
            Assert.That(result.Components[0].Positions.Max(p => Vector3.Dot(p, input.Up)), Is.EqualTo(3.5f).Within(.0001f));
        }

        [Test] public void CompositeSupportEnvelopePreservesBroadPlinthAndReportsShaftExpansion()
        {
            var fixture = new Fixture(); fixture.Box(-3, 3, 3, 3.5f, 0, 2);
            fixture.Box(-2.6f, -2.2f, 0, 3, 1, 1.4f, 0);
            fixture.Box(2.2f, 2.6f, 0, 3, 1, 1.4f, 0);
            fixture.Box(-2.7f, -2.1f, 0, 1.2f, .8f, 1.6f, 0);
            fixture.Box(2.1f, 2.7f, 0, 1.2f, .8f, 1.6f, 0);
            var result = Build(fixture.Input());
            Assert.AreEqual(3, result.Components.Count); Assert.AreEqual(36, result.Components.Sum(c => c.Indices.Length / 3));
            foreach (var support in result.Components.Where(c => c.Kind == "MajorSupport"))
            {
                Assert.That(support.Positions.Max(p => p.x) - support.Positions.Min(p => p.x), Is.EqualTo(.6f).Within(.0001f));
                Assert.That(support.Positions.Max(p => p.z) - support.Positions.Min(p => p.z), Is.EqualTo(.8f).Within(.0001f));
            }
            foreach (var diagnostic in result.Decisions.Single().SupportEnvelopes)
            {
                Assert.That(diagnostic.MaximumShaftWidthExpansion, Is.EqualTo(.2f).Within(.0001f));
                Assert.That(diagnostic.MaximumShaftDepthExpansion, Is.EqualTo(.4f).Within(.0001f));
                Assert.That(diagnostic.Sections, Is.GreaterThanOrEqualTo(3));
            }
        }

        [Test] public void RailAndShallowWindowSillDoNotQualifyAsMajorPlates()
        {
            var fixture = new Fixture(); fixture.Box(-3, 3, 3, 3.05f, 0, 2);
            fixture.Box(-3, 3, 2, 2.4f, 0, .3f);
            var result = Build(fixture.Input()); Assert.IsEmpty(result.Components);
        }

        [Test] public void ProtectedSourceOwnerAndProposedContactsAreNeverRebuilt()
        {
            var fixture = new Fixture(); fixture.Box(-3, 3, 3, 3.5f, 0, 2);
            var input = fixture.Input(); var original = (Vector3[])input.Positions.Clone();
            var settings = new StructureProxySettings { Regions = new[] { new StructureProxyRegion {
                Bounds = new Bounds(new Vector3(3, 3, 2), Vector3.one), ProtectBoundary = true } } };
            var result = Build(input, settings);
            Assert.IsEmpty(result.Components); Assert.AreEqual(1, result.ProtectedOwners);
            CollectionAssert.AreEqual(original, input.Positions);
        }

        [Test] public void CancellationAndInvalidAttributionDoNotReturnPartialReplacement()
        {
            var fixture = new Fixture(); fixture.Box(-3, 3, 3, 3.5f, 0, 2);
            var input = fixture.Input();
            Assert.Throws<OperationCanceledException>(() => StructureProxyMajorAttachments.Build(input, Walls(),
                new StructureProxySettings(), new StructureProxyMajorAttachments.Options { Enabled = true }, new CancellationToken(true)));
            input.SourceTriangleIds[1] = input.SourceTriangleIds[0];
            Assert.Throws<ArgumentException>(() => Build(input));
        }

        [Test] public void EveryCoarsePrismHasEightSharedCornersAndNoDegenerateFaces()
        {
            var fixture = new Fixture(); fixture.Box(-3, 3, 3, 3.5f, 0, 2);
            var component = Build(fixture.Input()).Components.Single();
            Assert.AreEqual(8, component.Positions.Length);
            for (int i = 0; i < component.Indices.Length; i += 3)
                Assert.That(Vector3.Cross(component.Positions[component.Indices[i + 1]] - component.Positions[component.Indices[i]],
                    component.Positions[component.Indices[i + 2]] - component.Positions[component.Indices[i]]).sqrMagnitude, Is.GreaterThan(0));
        }
    }
}
