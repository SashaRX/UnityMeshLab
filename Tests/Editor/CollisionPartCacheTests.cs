using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // What a part's collider came to is kept by what it was made of: the same geometry under the same settings is
    // one key, anything its build reads makes another, and a result nobody asks for any more is let go.
    public class CollisionPartCacheTests
    {
        static void Box(Vector3 size, out Vector3[] positions, out int[] indices)
        {
            var points = new List<Vector3>();
            var faces = new List<int>();
            CollisionTestShapes.AddBox(points, faces, Vector3.zero, size);
            positions = points.ToArray();
            indices = faces.ToArray();
        }

        static string Key(Vector3[] positions, int[] indices, CollisionPlan.Resolved row,
            CollisionPlan.Target target = CollisionPlan.Target.Static, CollisionPlan.Method decided = CollisionPlan.Method.Proxy) =>
            CollisionPartKey.Of(positions, indices, row, target, new CollisionPlan.Facts { sizeShare = 1, lods = 1, hullAir = -1 }, decided);

        [Test]
        public void TheSameGeometryUnderTheSameSettings_IsOneKey_WhateverArraysHoldIt()
        {
            Box(new Vector3(2, 1, 1), out var positions, out var indices);
            Box(new Vector3(2, 1, 1), out var again, out var againIndices);
            var row = CollisionPlan.Defaults;
            Assert.That(Key(again, againIndices, row), Is.EqualTo(Key(positions, indices, row)));
        }

        [Test]
        public void AMovedPoint_AnotherTriangle_ASetting_TheBodyOrTheMethod_IsAnotherKey()
        {
            Box(new Vector3(2, 1, 1), out var positions, out var indices);
            var row = CollisionPlan.Defaults;
            string key = Key(positions, indices, row);

            var moved = (Vector3[])positions.Clone();
            moved[3] += new Vector3(0, 1e-4f, 0);
            Assert.That(Key(moved, indices, row), Is.Not.EqualTo(key), "a point moved a tenth of a millimetre");

            var turned = (int[])indices.Clone();
            (turned[0], turned[1]) = (turned[1], turned[0]);
            Assert.That(Key(positions, turned, row), Is.Not.EqualTo(key), "a triangle turned over");

            var fewer = new int[indices.Length - 3];
            System.Array.Copy(indices, fewer, fewer.Length);
            Assert.That(Key(positions, fewer, row), Is.Not.EqualTo(key), "a triangle less");

            var finer = row;
            finer.tolerance *= .5f;
            Assert.That(Key(positions, indices, finer), Is.Not.EqualTo(key), "half the tolerance");
            var shapes = row;
            shapes.maxShapes += 1;
            Assert.That(Key(positions, indices, shapes), Is.Not.EqualTo(key), "another Max Shapes");

            Assert.That(Key(positions, indices, row, CollisionPlan.Target.Dynamic), Is.Not.EqualTo(key), "a body that moves");
            Assert.That(Key(positions, indices, row, decided: CollisionPlan.Method.Hull), Is.Not.EqualTo(key), "another method");
        }

        [Test]
        public void WhatAutoReadsOfThePart_IsInTheKey_TheHullItMeasuresIsNot()
        {
            Box(new Vector3(2, 1, 1), out var positions, out var indices);
            var row = CollisionPlan.Defaults;
            var facts = new CollisionPlan.Facts { sizeShare = .5f, lods = 2, hullAir = -1 };
            string key = CollisionPartKey.Of(positions, indices, row, CollisionPlan.Target.Static, facts, CollisionPlan.Method.Proxy);

            var small = facts;
            small.sizeShare = .01f;
            Assert.That(CollisionPartKey.Of(positions, indices, row, CollisionPlan.Target.Static, small, CollisionPlan.Method.Proxy), Is.Not.EqualTo(key));
            var handMade = facts;
            handMade.handMade = true;
            Assert.That(CollisionPartKey.Of(positions, indices, row, CollisionPlan.Target.Static, handMade, CollisionPlan.Method.Proxy), Is.Not.EqualTo(key));

            // The build measures the hull itself: what it was before is no part of what the part is made of.
            var measured = facts;
            measured.hullAir = .3f;
            Assert.That(CollisionPartKey.Of(positions, indices, row, CollisionPlan.Target.Static, measured, CollisionPlan.Method.Proxy), Is.EqualTo(key));

            // A row that names its method asks nothing of the part: its share of a model that grew is no other part.
            var named = row;
            named.method = CollisionPlan.Method.Proxy;
            Assert.That(CollisionPartKey.Of(positions, indices, named, CollisionPlan.Target.Static, small, CollisionPlan.Method.Proxy),
                Is.EqualTo(CollisionPartKey.Of(positions, indices, named, CollisionPlan.Target.Static, facts, CollisionPlan.Method.Proxy)));
        }

        [Test]
        public void AResultIsFoundByItsKey_AndCounted()
        {
            var cache = new CollisionPartCache<string>();
            Assert.That(cache.TryGet("a", out _), Is.False);
            cache.Put("a", "made of a");
            Assert.That(cache.TryGet("a", out string made), Is.True);
            Assert.That(made, Is.EqualTo("made of a"));
            Assert.That(cache.TryGet(null, out _), Is.False, "a part with no key is never found");
            cache.Put(null, "nothing");
            Assert.That(cache.Count, Is.EqualTo(1));
            Assert.That(cache.Hits, Is.EqualTo(1));
            Assert.That(cache.Misses, Is.EqualTo(2));
        }

        [Test]
        public void AResultNoRunAsksFor_GoesAfterAFewRuns_OneAskedForStays()
        {
            var cache = new CollisionPartCache<int>();
            cache.Put("kept", 1);
            cache.Put("left", 2);
            for (int run = 0; run < CollisionPartCache<int>.KeptRuns; run++)
            {
                cache.EndRun();
                Assert.That(cache.TryGet("kept", out _), Is.True, "asked for in every run");
            }
            Assert.That(cache.Count, Is.EqualTo(2), "one run short of being let go");
            cache.EndRun();
            Assert.That(cache.Count, Is.EqualTo(1));
            Assert.That(cache.TryGet("left", out _), Is.False);
            Assert.That(cache.TryGet("kept", out int kept), Is.True);
            Assert.That(kept, Is.EqualTo(1));

            cache.Clear();
            Assert.That(cache.Count, Is.EqualTo(0));
        }
    }
}
