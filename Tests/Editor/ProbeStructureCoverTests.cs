using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeStructureCoverTests
    {
        private static IEnumerable<TestCaseData> Edges()
        {
            foreach (float yaw in new[] { 25f, 38f, 52f, 65f })
            foreach (float thickness in new[] { .15f, .3f, .45f })
            foreach (bool phase in new[] { false, true })
                yield return new TestCaseData(yaw, thickness, phase);
        }

        [TestCaseSource(nameof(Edges))]
        public void TheMouthFollowsThePhysicalEdgeAndUnderside(float yaw, float thickness, bool phase)
        {
            var fixture = new Cover(yaw, phase);
            fixture.Box(new Vector3(-1f, 2.4f - thickness, -2f), new Vector3(1f, 2.4f, 0f));
            // A real higher ceiling must not be mistaken for the lower cover at the open end of the bracket.
            fixture.Box(new Vector3(-2f, 4f, -3f), new Vector3(2f, 4.2f, 2f));
            var geometry = fixture.Build();
            var covered = fixture.At(new Vector3(.6f, .45f, phase ? -.58f : -.3f));
            var open = fixture.At(new Vector3(.6f, .45f, phase ? .17f : .45f));
            Assert.IsTrue(ProbeStructurePlacement.CoverEdge(geometry, covered, open, fixture.Y + 3f, .2f, out var point, out float ceiling));
            var local = fixture.Local(point);
            Assert.AreEqual(.6f, local.x, .002f, "the mouth must keep its wall offset");
            Assert.AreEqual(-.2f, local.z, .0011f, "the inward offset is measured from the real edge, not from either sampling column");
            Assert.AreEqual(2.4f - thickness, ceiling - fixture.Y, .001f, "height must use the underside at the final XY");
            Assert.IsTrue(geometry.IsFree(point, .12f));
        }

        [TestCase(25f)]
        [TestCase(38f)]
        [TestCase(52f)]
        [TestCase(65f)]
        public void OverlappingSlabsUseTheOuterEdgeAndNearestUnderside(float yaw)
        {
            var fixture = new Cover(yaw, true);
            fixture.Box(new Vector3(-1f, 2.1f, -2f), new Vector3(1f, 2.4f, 0f));
            fixture.Box(new Vector3(-1f, 1.9f, -.4f), new Vector3(1f, 2.3f, .12f));
            var geometry = fixture.Build();
            Assert.IsTrue(ProbeStructurePlacement.CoverEdge(geometry, fixture.At(new Vector3(.6f, .45f, -.3f)),
                fixture.At(new Vector3(.6f, .45f, .5f)), fixture.Y + 3f, .2f, out var point, out float ceiling));
            Assert.AreEqual(-.08f, fixture.Local(point).z, .0011f, "the overlapping slab extends the physical edge by .12 m");
            Assert.AreEqual(1.9f, ceiling - fixture.Y, .001f, "the lower underside of the overlap limits the high probe");
        }

        [Test]
        public void AFalseBracketDoesNotInventACoverEdge()
        {
            var fixture = new Cover(52f, true);
            fixture.Box(new Vector3(-2f, 4f, -3f), new Vector3(2f, 4.2f, 2f));
            var a = fixture.At(new Vector3(.6f, .45f, -.3f));
            var b = fixture.At(new Vector3(.6f, .45f, .45f));
            Assert.IsFalse(ProbeStructurePlacement.CoverEdge(fixture.Build(), a, b, fixture.Y + 3f, .2f, out _, out _));
            fixture.Box(new Vector3(-1f, 2.1f, -2f), new Vector3(1f, 2.4f, 1f));
            Assert.IsFalse(ProbeStructurePlacement.CoverEdge(fixture.Build(), a, b, fixture.Y + 3f, .2f, out _, out _),
                "both columns under the same slab are not an edge");
            Assert.IsFalse(ProbeStructurePlacement.CoverEdge(null, a, b, fixture.Y + 3f, .2f, out _, out _));
        }

        [TestCase(.4f)]
        [TestCase(.6f)]
        public void TheVisibleCornerOutsideTheCoverDoesNotReplaceItsMouth(float distance)
        {
            var settings = ProbeRoomStructure.Structure(4f);
            var sites = new List<ProbeStructurePlacement.Site>
            {
                Support(new Vector3(0f, .45f, 0f), 20f, false, 4f),
                Support(new Vector3(0f, .45f, distance), 10f, true, 2.1f),
            };
            var chosen = Select(sites, settings);
            Assert.AreEqual(2, chosen.Count, "the empty line of sight below a slab does not make the two air volumes interchangeable");
            sites[0] = Support(sites[0].position, 20f, true, 2.1f);
            Assert.AreEqual(1, Select(sites, settings).Count, "two supports under the same cover must still thin normally");
        }

        private static ProbeStructurePlacement.Site Support(Vector3 point, float weight, bool cover, float ceiling) =>
            new ProbeStructurePlacement.Site
            {
                position = point, weight = weight, role = ProbeRole.Corner, layer = 0, volume = 0,
                cover = cover, ceiling = ceiling, reason = "cover selection test",
            };

        private static List<ProbeStructurePlacement.Site> Select(List<ProbeStructurePlacement.Site> sites, ProbeStructurePlacementSettings settings)
        {
            var method = typeof(ProbeStructurePlacement).GetMethod("Select", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsNotNull(method);
            return (List<ProbeStructurePlacement.Site>)method.Invoke(null,
                new object[] { settings, sites, new ProbeGeometryIndex(Array.Empty<ProbeTriangle>(), CancellationToken.None), CancellationToken.None });
        }

        // Triangles and transforms are independent of the placement helper and avoid Unity object/native lifetimes.
        private sealed class Cover
        {
            private readonly float _cos, _sin;
            private readonly Vector3 _origin;
            private readonly List<ProbeTriangle> _triangles = new List<ProbeTriangle>();
            internal float Y => _origin.y;
            internal Cover(float yaw, bool phase)
            {
                _cos = (float)Math.Cos(yaw * Math.PI / 180.0);
                _sin = (float)Math.Sin(yaw * Math.PI / 180.0);
                _origin = phase ? new Vector3(123.125f, 30f, 257.375f) : Vector3.zero;
            }
            internal Vector3 At(Vector3 v) => _origin + new Vector3(v.x * _cos + v.z * _sin, v.y, v.z * _cos - v.x * _sin);
            internal Vector3 Local(Vector3 v)
            {
                v -= _origin;
                return new Vector3(v.x * _cos - v.z * _sin, v.y, v.z * _cos + v.x * _sin);
            }
            internal ProbeGeometryIndex Build() => new ProbeGeometryIndex(_triangles.ToArray(), CancellationToken.None);
            internal void Box(Vector3 min, Vector3 max)
            {
                var vertices = Enumerable.Range(0, 8).Select(i => new Vector3((i & 1) == 0 ? min.x : max.x,
                    (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z)).ToArray();
                var centre = (min + max) * .5f;
                foreach (var face in new[] { new[] { 0, 2, 6, 4 }, new[] { 1, 3, 7, 5 }, new[] { 0, 1, 5, 4 },
                             new[] { 2, 3, 7, 6 }, new[] { 0, 1, 3, 2 }, new[] { 4, 5, 7, 6 } })
                {
                    Add(face[0], face[1], face[2]);
                    Add(face[0], face[2], face[3]);
                }
                void Add(int a, int b, int c)
                {
                    if (Vector3.Dot(Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]), vertices[a] - centre) < 0f)
                        (b, c) = (c, b);
                    var first = At(vertices[a]);
                    var second = At(vertices[b]);
                    var third = At(vertices[c]);
                    _triangles.Add(new ProbeTriangle(first, second, third, Vector3.Cross(second - first, third - first).normalized, 0, true));
                }
            }
        }
    }
}
