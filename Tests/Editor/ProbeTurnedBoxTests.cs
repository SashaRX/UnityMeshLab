using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // A box turned about up (a found room at a slant): what it holds, the world box round it, what it overlaps.
    public sealed class ProbeTurnedBoxTests
    {
        [Test]
        public void ABoxWithNoTurnIsItsBounds()
        {
            var bounds = new Bounds(new Vector3(1f, 2f, 3f), new Vector3(4f, 2f, 6f));
            ProbeTurnedBox box = bounds;
            Assert.IsFalse(box.Turned);
            Assert.AreEqual(bounds.center, box.Bounds.center);
            Assert.AreEqual(bounds.size, box.Bounds.size);
            Assert.IsTrue(box.Contains(new Vector3(2.9f, 2.9f, 5.9f)));
            Assert.IsFalse(box.Contains(new Vector3(3.1f, 2f, 3f)));
        }

        [Test]
        public void AQuarterTurnSwapsItsSides()
        {
            var box = new ProbeTurnedBox(Vector3.zero, new Vector3(4f, 2f, 2f), 90f);
            Assert.IsTrue(box.Contains(new Vector3(0f, 0f, 1.9f)), "Its long side along z.");
            Assert.IsFalse(box.Contains(new Vector3(1.9f, 0f, 0f)), "Its short side along x.");
            Assert.AreEqual(2f, box.Bounds.size.x, 1e-4f);
            Assert.AreEqual(4f, box.Bounds.size.z, 1e-4f);
        }

        [Test]
        public void ItsOwnFrameAndTheWorldsAgree()
        {
            var box = new ProbeTurnedBox(new Vector3(5f, 1f, -2f), new Vector3(6f, 3f, 2f), 30f);
            var point = new Vector3(7f, 1.5f, -1f);
            var back = box.World(box.Local(point));
            Assert.AreEqual(point.x, back.x, 1e-4f);
            Assert.AreEqual(point.y, back.y, 1e-4f);
            Assert.AreEqual(point.z, back.z, 1e-4f);
            // Its own x axis is the world's turned as Quaternion.Euler turns it.
            var axis = box.World(Vector3.right) - box.center;
            var turned = Quaternion.Euler(0f, 30f, 0f) * Vector3.right;
            Assert.AreEqual(turned.x, axis.x, 1e-4f);
            Assert.AreEqual(turned.z, axis.z, 1e-4f);
        }

        [Test]
        public void TheCornersOfTheBoxRoundItAreNotIn()
        {
            var box = new ProbeTurnedBox(Vector3.zero, new Vector3(2f, 2f, 2f), 45f);
            var around = box.Bounds;
            Assert.AreEqual(2f * Mathf.Sqrt(2f), around.size.x, 1e-4f);
            Assert.IsFalse(box.Contains(new Vector3(around.max.x - .1f, 0f, around.max.z - .1f)));
            Assert.IsTrue(around.Contains(new Vector3(around.max.x - .1f, 0f, around.max.z - .1f)));
        }

        [Test]
        public void ItOverlapsOnlyWhatItsTurnedSidesReach()
        {
            var box = new ProbeTurnedBox(Vector3.zero, new Vector3(2f, 2f, 2f), 45f);
            Assert.IsFalse(box.Intersects(new Bounds(new Vector3(1.3f, 0f, 1.3f), Vector3.one * .2f)), "In the box round it, past its side.");
            Assert.IsTrue(box.Intersects(new Bounds(new Vector3(1.3f, 0f, 0f), Vector3.one * .2f)), "By its corner.");
            Assert.IsFalse(box.Intersects(new Bounds(new Vector3(1.3f, 3f, 0f), Vector3.one * .2f)), "Above it.");
        }

        [Test]
        public void AGrownBoxKeepsItsTurn()
        {
            var box = new ProbeTurnedBox(Vector3.zero, new Vector3(2f, 2f, 2f), 20f).Grown(.5f);
            Assert.AreEqual(20f, box.yaw);
            Assert.AreEqual(new Vector3(3f, 3f, 3f), box.size);
        }
    }
}
