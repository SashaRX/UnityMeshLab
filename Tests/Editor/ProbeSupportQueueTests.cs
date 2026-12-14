using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class ProbeSupportQueueTests
    {
        static uint Hash(Vector3 position) => unchecked((uint)System.BitConverter.SingleToInt32Bits(position.x) * 73856093u
            ^ (uint)System.BitConverter.SingleToInt32Bits(position.z) * 19349663u);

        [Test]
        public void IneligibleCentralSitesDoNotHideFurtherAlternatives()
        {
            var queue = new ProbeSupportQueue(4);
            var wall = new Vector3(-32.76f, 11.09f, -87.23f);
            var sites = Enumerable.Range(-3, 7).Select(x => new Vector3(x, 0f, 0f)).ToArray();
            var eligible = new HashSet<Vector3> { sites[0], sites[1], sites[5], sites[6] };
            queue.Try(wall, sites[1]);
            var skipped = new List<(Vector3 at, string why)>();
            Assert.IsTrue(queue.Next(wall, sites, at => eligible.Contains(at) ? null : "blocked", out var next,
                (at, why) => skipped.Add((at, why))));
            Assert.AreEqual(sites[5], next, "the fifth raw site is the next available placement");
            Assert.AreEqual(1, queue.Tries(wall), "rejected sites are not placement attempts");
            Assert.That(skipped.Count, Is.GreaterThanOrEqualTo(4));
            queue.Try(wall, next);
            Assert.IsTrue(queue.Next(wall, sites, at => eligible.Contains(at) ? null : "blocked", out var third));
            queue.Try(wall, third);
            Assert.IsTrue(queue.Next(wall, sites, at => eligible.Contains(at) ? null : "blocked", out var fourth));
            queue.Try(wall, fourth);
            Assert.AreEqual(4, queue.Tries(wall));
            Assert.IsFalse(queue.Next(wall, sites, _ => null, out _), "the four actual placement limit still holds");
        }

        [Test]
        public void EqualDistanceSitesHaveAnOrderIndependentOfEnumeration()
        {
            var sites = new[] { Vector3.left, Vector3.right, Vector3.forward, Vector3.back };
            var first = new ProbeSupportQueue(4);
            var second = new ProbeSupportQueue(4);
            Assert.IsTrue(first.Next(Vector3.up, sites, _ => null, out var a));
            Assert.IsTrue(second.Next(Vector3.up, sites.Reverse(), _ => null, out var b));
            Assert.AreEqual(Vector3.left, a);
            Assert.AreEqual(a, b);
        }

        // A wall with many points whose support keeps going back, and many small walls never tried: the small walls each
        // get their first try before the big one gets its second, and the rounds go on until every wall had its tries.
        // (With the walls ordered by points alone, the big wall took the round's budget again and again.)
        [Test]
        public void EveryWallIsTriedOnceBeforeAnyIsTriedAgain()
        {
            const int tries = 4, perRound = 3;
            var queue = new ProbeSupportQueue(tries);
            var big = new Vector3(100f, 0f, 0f);
            var walls = new List<(Vector3 probe, int points)> { (big, 50) };
            for (int i = 0; i < 9; i++)
                walls.Add((new Vector3(i, 0f, 0f), 2));
            var firstTry = new Dictionary<Vector3, int>();
            int bigSecondTry = -1, rounds = 0;
            while (true)
            {
                var order = queue.Order(walls, wall => wall.probe, wall => wall.points, Hash).Take(perRound).ToList();
                if (order.Count == 0)
                    break;
                foreach (var wall in order)
                {
                    int tried = queue.Tries(wall.probe);
                    queue.Try(wall.probe, wall.probe + Vector3.up * tried);
                    if (tried == 0)
                        firstTry[wall.probe] = rounds;
                    if (wall.probe == big && tried == 1)
                        bigSecondTry = rounds;
                    // The small walls' supports stay; the big wall's always go back.
                    if (wall.probe != big)
                        queue.Close(wall.probe);
                }
                rounds++;
                Assert.Less(rounds, 100, "the rounds end when no wall is left to try");
            }

            Assert.AreEqual(walls.Count, firstTry.Count, "every wall was tried");
            Assert.AreEqual(0, firstTry[big], "the wall with most points goes first");
            Assert.That(firstTry.Values.Max(), Is.LessThanOrEqualTo(bigSecondTry), "no wall waits for another's retry: the last first try comes no later than the round of the big wall's second");
            Assert.AreEqual(tries, queue.Tries(big), "a wall whose support goes back gets all its tries");
            Assert.IsFalse(queue.Open(big));
        }

        [Test]
        public void AWallIsOpenUntilClosedOrOutOfTries()
        {
            var queue = new ProbeSupportQueue(2);
            var wall = new Vector3(1f, 2f, 3f);
            Assert.IsTrue(queue.Open(wall));
            queue.Try(wall, Vector3.zero);
            Assert.IsTrue(queue.Tried(wall, Vector3.zero));
            Assert.IsFalse(queue.Tried(wall, Vector3.one));
            Assert.IsTrue(queue.Open(wall));
            queue.Try(wall, Vector3.one);
            Assert.IsFalse(queue.Open(wall), "out of tries");

            var other = new Vector3(4f, 5f, 6f);
            queue.Close(other);
            Assert.IsFalse(queue.Open(other), "closed: its support stayed or it had none to put");
            Assert.AreEqual(0, queue.Order(new[] { wall, other }, probe => probe, _ => 2, Hash).Count);
        }
    }
}
