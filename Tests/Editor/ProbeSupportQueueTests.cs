using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class ProbeSupportQueueTests
    {
        static uint Hash(Vector3 position) => (uint)(position.x * 73856093f) ^ (uint)(position.z * 19349663f);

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

        // The next try for a probe stands apart from the ones before: the place next to a tried one on the grid of the
        // points is no new try; one as far as `apart` is, and the tries of another probe do not count.
        [Test]
        public void ATryNextToOneTriedForTheSameProbeIsNoNewTry()
        {
            var queue = new ProbeSupportQueue(4);
            var wall = new Vector3(1f, 2f, 3f);
            queue.Try(wall, Vector3.zero);
            Assert.IsTrue(queue.NearTried(wall, new Vector3(.5f, 0f, 0f), .75f), "the next point of the grid");
            Assert.IsTrue(queue.NearTried(wall, new Vector3(.5f, .5f, 0f), .75f), "the next point across");
            Assert.IsFalse(queue.NearTried(wall, new Vector3(.75f, 0f, 0f), .75f), "as far as apart");
            Assert.IsFalse(queue.NearTried(new Vector3(4f, 5f, 6f), new Vector3(.5f, 0f, 0f), .75f), "another probe's tries");
        }
    }
}
