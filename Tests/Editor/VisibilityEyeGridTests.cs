using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    // The eye grid answers as a walk over every eye: the same eyes in the same order (distance, then index), the same
    // nearest distance, on scattered eyes and on a lattice where many stand at one distance.
    public sealed class VisibilityEyeGridTests
    {
        static long Key(float d, int e) => ((long)BitConverter.SingleToInt32Bits(d) << 32) | (uint)e;
        static int[] Eyes(List<long> keys) { keys.Sort(); return keys.Select(k => (int)(k & 0xFFFFFFFFL)).ToArray(); }

        [TestCase(true)]
        [TestCase(false)]
        public void AnswersAsAWalkOverEveryEye(bool lattice)
        {
            var random = new System.Random(lattice ? 1 : 2);
            for (int run = 0; run < 20; run++)
            {
                var eyes = new Vector3[random.Next(0, 2000)];
                for (int i = 0; i < eyes.Length; i++)
                    eyes[i] = lattice
                        ? new Vector3(random.Next(0, 40) * 3f, 1f + random.Next(0, 3) * .7f, random.Next(0, 40) * 3f)
                        : new Vector3((float)random.NextDouble() * 400f - 100f, (float)random.NextDouble() * 20f, (float)random.NextDouble() * 250f);
                var grid = new VisibilityEyeGrid(eyes);
                for (int q = 0; q < 30; q++)
                {
                    var centre = lattice && q % 2 == 0
                        ? new Vector3(random.Next(-5, 45) * 3f + 1.5f, 1f, random.Next(-5, 45) * 3f)
                        : new Vector3((float)random.NextDouble() * 600f - 200f, (float)random.NextDouble() * 30f - 5f, (float)random.NextDouble() * 400f - 100f);
                    float radius = (float)random.NextDouble() * 5f;
                    float maxDistance = q % 3 == 0 ? float.MaxValue : (float)random.NextDouble() * 150f;
                    int count = new[] { 1, 5, 256, 10000 }[q % 4];

                    float reach = maxDistance + radius;
                    var nearest = new List<long>();
                    var inReach = new List<long>();
                    for (int e = 0; e < eyes.Length; e++)
                    {
                        float d = (eyes[e] - centre).sqrMagnitude;
                        if (maxDistance == float.MaxValue || d <= reach * reach) nearest.Add(Key(d, e));
                        float distance = Vector3.Distance(eyes[e], centre);
                        if (distance - radius <= maxDistance) inReach.Add(Key(distance, e));
                    }
                    CollectionAssert.AreEqual(Eyes(nearest).Take(count).ToArray(), grid.Nearest(centre, radius, maxDistance, count), "Nearest");
                    CollectionAssert.AreEqual(Eyes(inReach), grid.InReach(null, centre, radius, maxDistance, null, default), "In reach");

                    var bounds = new Bounds(centre, new Vector3((float)random.NextDouble() * 10f, (float)random.NextDouble() * 10f, (float)random.NextDouble() * 10f));
                    float best = float.MaxValue;
                    foreach (var eye in eyes) best = Mathf.Min(best, Mathf.Sqrt(bounds.SqrDistance(eye)));
                    Assert.AreEqual(best, grid.NearestDistance(bounds), "Nearest distance");
                }
            }
        }

        // Whether an object is under the ground asks only the places around it: none over it may be left out.
        [TestCase(true)]
        [TestCase(false)]
        public void EveryPointOverARectangleIsAmongTheOnesAroundIt(bool lattice)
        {
            var random = new System.Random(lattice ? 3 : 4);
            float Next(float from, float to) => from + (float)random.NextDouble() * (to - from);
            for (int run = 0; run < 20; run++)
            {
                var points = new Vector3[random.Next(0, 3000)];
                for (int i = 0; i < points.Length; i++)
                    points[i] = lattice
                        ? new Vector3(random.Next(-30, 30) + .5f, random.Next(0, 3) * 3f, random.Next(0, 50) + .5f)
                        : new Vector3(Next(-300f, 100f), Next(-5f, 20f), Next(1000f, 1100f));
                var grid = new VisibilityEyeGrid(points);
                for (int q = 0; q < 50; q++)
                {
                    float x0 = lattice ? random.Next(-35, 35) + .5f : Next(-350f, 150f), z0 = lattice ? random.Next(-5, 55) + .5f : Next(950f, 1150f);
                    float x1 = x0 + (lattice ? random.Next(0, 12) : Next(0f, 60f)), z1 = z0 + (lattice ? random.Next(0, 12) : Next(0f, 60f));
                    if (q == 0) (x0, x1) = (float.NegativeInfinity, float.PositiveInfinity);
                    bool Over(Vector3 p) => p.x >= x0 && p.x <= x1 && p.z >= z0 && p.z <= z1;

                    var around = new List<Vector3>();
                    grid.Around(x0, x1, z0, z1, around.Add);

                    CollectionAssert.AreEquivalent(points.Where(Over).ToArray(), around.Where(Over).ToArray());
                    Assert.LessOrEqual(around.Count, points.Length, "Each point once.");
                }
            }
        }

        [Test]
        public void InReachOfSomeEyesKeepsOnlyThemLessTheOnesTried()
        {
            var eyes = new[] { new Vector3(0, 1, 0), new Vector3(3, 1, 0), new Vector3(6, 1, 0), new Vector3(3, 1, 0) };
            var grid = new VisibilityEyeGrid(eyes);
            CollectionAssert.AreEqual(new[] { 1, 3, 0 }, grid.InReach(new[] { 3, 0, 1 }, new Vector3(4, 1, 0), 0f, float.MaxValue, null, default),
                "Nearest first, a tie by index.");
            CollectionAssert.AreEqual(new[] { 2, 0 }, grid.InReach(null, new Vector3(4, 1, 0), 0f, float.MaxValue, new HashSet<int> { 1, 3 }, default));
            CollectionAssert.AreEqual(new[] { 1, 3, 2 }, grid.InReach(null, new Vector3(4, 1, 0), 0f, 2.5f, null, default));
        }
    }
}
