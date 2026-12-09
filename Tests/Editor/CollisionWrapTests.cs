using System;
using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // A collider as a shell wrapped around the model: one closed skin over parts that pass through
    // each other, nothing of what lies inside, small pieces left out, no farther from the model
    // than a cell of the grid and the tolerance allow.
    public class CollisionWrapTests
    {
        readonly List<Vector3> points = new List<Vector3>();
        readonly List<int> indices = new List<int>();

        [SetUp]
        public void Clear()
        {
            points.Clear();
            indices.Clear();
        }

        CollisionWrap.Result Build(CollisionWrap.Settings? settings = null)
        {
            var result = CollisionWrap.Build(points.ToArray(), indices.ToArray(), settings ?? CollisionWrap.Settings.Default);
            Assert.That(result.ok, Is.True, result.error);
            Assert.That(result.triangles, Is.EqualTo(result.indices.Length / 3));
            Assert.That(CollisionTestShapes.Watertight(result.positions, result.indices, out string reason), Is.True, reason);
            return result;
        }

        void Box(float x0, float y0, float z0, float x1, float y1, float z1) =>
            CollisionTestShapes.AddBox(points, indices, new Vector3(x0, y0, z0), new Vector3(x1, y1, z1));

        // A box facing inwards: the inside of a hollow part.
        void Hollow(float x0, float y0, float z0, float x1, float y1, float z1)
        {
            int first = indices.Count;
            Box(x0, y0, z0, x1, y1, z1);
            for (int i = first; i + 2 < indices.Count; i += 3) (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
        }

        float Volume(CollisionWrap.Result result) => CollisionTestShapes.Volume(result.positions, result.indices);

        // How far the shell may stand from the model: a cell of the grid, and twice the tolerance of the simplification.
        static float Reach(CollisionWrap.Result result) => result.cell + 2 * result.tolerance;

        float Distance(CollisionWrap.Result result) =>
            CollisionTestShapes.SampledDistance(points.ToArray(), indices.ToArray(), result.positions, result.indices);

        [Test]
        public void Box_IsAClosedShellOfAFewTrianglesAroundIt()
        {
            Box(-1, 0, -.5f, 1, 1, .5f);
            var result = Build();
            Assert.That(result.pieces, Is.EqualTo(1));
            Assert.That(result.triangles, Is.LessThan(result.voxelTriangles / 20));
            Assert.That(Distance(result), Is.LessThan(Reach(result)));
            Assert.That(Volume(result), Is.EqualTo(2f).Within(.2f));
        }

        [Test]
        public void PartsThatPassThroughEachOther_AreOneSkin()
        {
            Box(-1, 0, -.25f, 1, .5f, .25f);
            Box(-.25f, 0, -1, .25f, .5f, 1);
            var result = Build();
            Assert.That(result.pieces, Is.EqualTo(1));
            // Two bars of half a unit each, less what they share.
            Assert.That(Volume(result), Is.EqualTo(.5f + .5f - .125f).Within(.1f));
            // Nothing of the shell stands inside the crossing.
            foreach (var p in result.positions)
                Assert.That(Mathf.Abs(p.x) > .15f || Mathf.Abs(p.z) > .15f || p.y < .1f || p.y > .4f, Is.True, $"a corner at {p} is inside the model");
        }

        [Test]
        public void PartsApart_StayApart_APartSmallerThanTheDetailIsLeftOut()
        {
            Box(0, 0, 0, 1, 1, 1);
            Box(2, 0, 0, 3, 1, 1);
            Box(1.4f, 0, 0, 1.6f, .2f, .2f);
            var settings = CollisionWrap.Settings.Default;
            settings.minDetail = .15f;
            var result = Build(settings);
            Assert.That(result.pieces, Is.EqualTo(2));
            Assert.That(result.leftOut, Is.EqualTo(1));
            foreach (var p in result.positions) Assert.That(p.x < 1.2f || p.x > 1.8f, Is.True, "a corner stands in the gap");
            settings.minDetail = 0;
            result = Build(settings);
            Assert.That(result.pieces, Is.EqualTo(3));
            Assert.That(result.leftOut, Is.EqualTo(0));
        }

        [Test]
        public void HollowPart_HasNoShellInside()
        {
            Box(0, 0, 0, 2, 2, 2);
            Hollow(.5f, .5f, .5f, 1.5f, 1.5f, 1.5f);
            var result = Build();
            Assert.That(result.pieces, Is.EqualTo(1));
            Assert.That(Volume(result), Is.EqualTo(8f).Within(.8f));
            foreach (var p in result.positions)
                Assert.That(p.x < .3f || p.x > 1.7f || p.y < .3f || p.y > 1.7f || p.z < .3f || p.z > 1.7f, Is.True, $"a corner at {p} is inside the model");
        }

        [Test]
        public void GapNarrowerThanACell_IsClosed()
        {
            Box(0, 0, 0, 1, 1, 1);
            Box(1.01f, 0, 0, 2, 1, 1);
            var coarse = CollisionWrap.Settings.Default;
            coarse.resolution = 32;
            var result = Build(coarse);
            Assert.That(result.cell, Is.GreaterThan(.01f));
            Assert.That(result.pieces, Is.EqualTo(1));
        }

        static readonly Vector2[] Corner = { new Vector2(0, 0), new Vector2(2, 0), new Vector2(2, .5f), new Vector2(.5f, .5f), new Vector2(.5f, 2), new Vector2(0, 2) };

        [Test]
        public void FinerGrid_StandsCloserToTheModel()
        {
            CollisionTestShapes.AddPrism(points, indices, Corner, .5f);
            var settings = CollisionWrap.Settings.Default;
            settings.tolerance = .005f;
            settings.resolution = 24;
            var coarse = Build(settings);
            settings.resolution = 96;
            var fine = Build(settings);
            Assert.That(Distance(coarse), Is.LessThan(Reach(coarse)));
            Assert.That(Distance(fine), Is.LessThan(Reach(fine)));
            Assert.That(Distance(fine), Is.LessThan(Distance(coarse)));
            // The grid keeps a cell of padding at each end of the longest side.
            Assert.That(fine.cell, Is.EqualTo(coarse.cell * 22 / 94).Within(1e-5f));
        }

        [Test]
        public void SettingsOutOfRange_AreRefused()
        {
            Box(0, 0, 0, 1, 1, 1);
            foreach (var change in new Action<CollisionWrap.Settings[]>[]
            {
                s => s[0].resolution = CollisionWrap.MinResolution - 1, s => s[0].resolution = CollisionWrap.MaxResolution + 1,
                s => s[0].tolerance = 0, s => s[0].tolerance = .3f, s => s[0].tolerance = float.NaN,
                s => s[0].minDetail = -.1f, s => s[0].minDetail = .6f,
            })
            {
                var settings = new[] { CollisionWrap.Settings.Default };
                change(settings);
                var result = CollisionWrap.Build(points.ToArray(), indices.ToArray(), settings[0]);
                Assert.That(result.ok, Is.False);
                Assert.That(result.error, Is.Not.Empty);
            }
        }

        [Test]
        public void MeshWithoutArea_IsRefused()
        {
            var result = CollisionWrap.Build(new[] { Vector3.zero, Vector3.right, Vector3.right * 2 }, new[] { 0, 1, 2 }, CollisionWrap.Settings.Default);
            Assert.That(result.ok, Is.False);
            Assert.That(result.error, Does.Contain("area"));
        }

        [Test]
        public void Cancelled_Stops()
        {
            Box(0, 0, 0, 1, 1, 1);
            using var source = new CancellationTokenSource();
            source.Cancel();
            Assert.That(() => CollisionWrap.Build(points.ToArray(), indices.ToArray(), CollisionWrap.Settings.Default, source.Token),
                Throws.InstanceOf<OperationCanceledException>());
        }
    }
}
