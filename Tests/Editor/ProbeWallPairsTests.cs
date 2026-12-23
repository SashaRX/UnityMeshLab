using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class ProbeWallPairsTests
    {
        // A wall 0.2 m thick in the plane x = 0..0.2, 3 m high, 10 m long.
        private static ProbeGeometryIndex Wall(float thick = .2f) => Index(Box(new Vector3(0f, 0f, -5f), new Vector3(thick, 3f, 5f)));

        private static ProbeGeometryIndex Index(params IEnumerable<ProbeTriangle>[] boxes) =>
            new ProbeGeometryIndex(boxes.SelectMany(box => box).ToArray(), CancellationToken.None);

        private static IEnumerable<ProbeTriangle> Box(Vector3 min, Vector3 max)
        {
            var corners = new Vector3[8];
            for (int i = 0; i < 8; i++)
                corners[i] = new Vector3((i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z);
            var center = (min + max) * .5f;
            int[][] faces = { new[] { 0, 2, 6, 4 }, new[] { 1, 5, 7, 3 }, new[] { 0, 4, 5, 1 }, new[] { 2, 3, 7, 6 }, new[] { 0, 1, 3, 2 }, new[] { 4, 6, 7, 5 } };
            foreach (var face in faces)
            {
                foreach (var (a, b, c) in new[] { (face[0], face[1], face[2]), (face[0], face[2], face[3]) })
                {
                    Vector3 pa = corners[a], pb = corners[b], pc = corners[c];
                    var normal = Vector3.Cross(pb - pa, pc - pa).normalized;
                    if (Vector3.Dot(normal, (pa + pb + pc) / 3f - center) < 0f)
                    {
                        (pb, pc) = (pc, pb);
                        normal = -normal;
                    }
                    yield return new ProbeTriangle(pa, pb, pc, normal, 0, true);
                }
            }
        }

        private static List<ProbeReceiver> Players(params Vector3[] places) =>
            places.Select(place => new ProbeReceiver { position = place, zone = "Room" }).ToList();

        private static readonly Vector3 Probe = new Vector3(-.4f, 1.5f, 0f);
        private static readonly Vector3 Player = new Vector3(.9f, 1.5f, .2f);

        [Test]
        public void AProbeByAWallGetsItsPairWhereThePlayerIsBehindIt()
        {
            var added = ProbeWallPairs.Find(new[] { Probe }, Players(Player), Wall(), null);
            Assert.AreEqual(1, added.Count);
            Assert.AreEqual(.6f, added[0].position.x, .05f, "as far past the far face as the probe stands before the near one");
            Assert.AreEqual(1.5f, added[0].position.y, .01f);
            Assert.AreEqual(0f, added[0].position.z, .01f);
            StringAssert.StartsWith(ProbeWallPairs.Prefix, added[0].reason);
        }

        [Test]
        public void NoPairWhereThePlayerIsNotBehindTheWall()
        {
            Assert.IsEmpty(ProbeWallPairs.Find(new[] { Probe }, Players(), Wall(), null), "no place at all");
            Assert.IsEmpty(ProbeWallPairs.Find(new[] { Probe }, Players(new Vector3(-1f, 1.5f, 0f)), Wall(), null), "the player on the probe's own side");
            Assert.IsEmpty(ProbeWallPairs.Find(new[] { Probe }, Players(new Vector3(4f, 1.5f, 0f)), Wall(), null), "the player far from the wall");
        }

        [Test]
        public void AProbeNearTheSpotIsThePair()
        {
            var near = new Vector3(.5f, 1.4f, .4f);
            Assert.IsEmpty(ProbeWallPairs.Find(new[] { Probe, near }, Players(Player, new Vector3(-1f, 1.5f, 0f)), Wall(), null));
        }

        [Test]
        public void ProbesAlongOneWallShareAPair()
        {
            var probes = new[] { Probe, Probe + Vector3.forward * .35f, Probe + Vector3.back * .35f };
            var added = ProbeWallPairs.Find(probes, Players(Player), Wall(), null);
            Assert.AreEqual(1, added.Count);
            var turned = ProbeWallPairs.Find(probes.Reverse().ToArray(), Players(Player), Wall(), null);
            Assert.AreEqual(added[0].position, turned.Single().position, "whatever the order of the probes");
        }

        [Test]
        public void NoPairThroughAThickWallOrAFloorOrFarFromAWall()
        {
            Assert.IsEmpty(ProbeWallPairs.Find(new[] { Probe }, Players(new Vector3(1.6f, 1.5f, 0f)), Wall(1f), null), "a wall a metre thick");
            var floor = Index(Box(new Vector3(-5f, -.2f, -5f), new Vector3(5f, 0f, 5f)));
            Assert.IsEmpty(ProbeWallPairs.Find(new[] { new Vector3(0f, .45f, 0f) }, Players(new Vector3(0f, -1f, 0f)), floor, null), "a floor between storeys");
            Assert.IsEmpty(ProbeWallPairs.Find(new[] { new Vector3(-1.5f, 1.5f, 0f) }, Players(Player), Wall(), null), "a probe in the middle of a room");
        }

        [Test]
        public void NoPairInAnExcludedPlace()
        {
            Assert.IsEmpty(ProbeWallPairs.Find(new[] { Probe }, Players(Player), Wall(), null, (spot, zone) => spot.x > 0f));
        }

        // The calculation's volume holds the open ground's probes, not a room's: the pair goes by the place that asks for it.
        [Test]
        public void ThePlaceThatAsksDecidesWhereItsPairMayStand()
        {
            var room = Players(Player);
            var ground = new List<ProbeReceiver> { new ProbeReceiver { position = Player, zone = ProbeRun.OutdoorZone } };
            bool Outside(Vector3 spot, string zone) => zone == ProbeRun.OutdoorZone;
            Assert.IsEmpty(ProbeWallPairs.Find(new[] { Probe }, ground, Wall(), null, Outside));
            Assert.AreEqual(1, ProbeWallPairs.Find(new[] { Probe }, room, Wall(), null, Outside).Count);
        }
    }
}
