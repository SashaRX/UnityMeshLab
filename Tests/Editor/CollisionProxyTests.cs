using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // A collider as one mesh of the model's own parts, none of them cut: a part a convex shape
    // follows is that shape, a part none follows stays one surface with fewer triangles, a tube
    // stays a tube, small and hidden parts are left out.
    public class CollisionProxyTests
    {
        readonly List<Vector3> points = new List<Vector3>();
        readonly List<int> indices = new List<int>();

        [SetUp]
        public void Clear()
        {
            points.Clear();
            indices.Clear();
        }

        CollisionProxy.Result Build(CollisionProxy.Settings? settings = null)
        {
            var result = CollisionProxy.Build(points.ToArray(), indices.ToArray(), settings ?? CollisionProxy.Settings.Default);
            Assert.That(result.ok, Is.True, result.error);
            Assert.That(result.triangles, Is.EqualTo(result.indices.Length / 3));
            return result;
        }

        void Box(float x0, float y0, float z0, float x1, float y1, float z1) =>
            CollisionTestShapes.AddBox(points, indices, new Vector3(x0, y0, z0), new Vector3(x1, y1, z1));

        // More triangles on the same surface, as a render mesh has them.
        void Dense(int levels)
        {
            var p = points.ToArray();
            var i = indices.ToArray();
            for (int l = 0; l < levels; l++) CollisionTestShapes.Subdivide(ref p, ref i);
            points.Clear(); points.AddRange(p);
            indices.Clear(); indices.AddRange(i);
        }

        float Distance(CollisionProxy.Result result) =>
            CollisionTestShapes.SampledDistance(points.ToArray(), indices.ToArray(), result.positions, result.indices);

        static readonly Vector2[] Corner = { new Vector2(0, 0), new Vector2(2, 0), new Vector2(2, .5f), new Vector2(.5f, .5f), new Vector2(.5f, 2), new Vector2(0, 2) };

        [Test]
        public void Box_IsItsTwelveTriangles()
        {
            Box(-1, 0, -.5f, 1, 1, .5f);
            Dense(2);
            var result = Build();
            Assert.That(result.boxes, Is.EqualTo(1));
            Assert.That(result.surfaces + result.hulls, Is.EqualTo(0));
            Assert.That(result.triangles, Is.EqualTo(12));
            Assert.That(Distance(result), Is.LessThan(1e-4f));
        }

        [Test]
        public void PartsApart_StayApart()
        {
            Box(0, 0, 0, 1, 1, 1);
            Box(2, 0, 0, 3, 1, 1);
            var result = Build();
            Assert.That(result.boxes, Is.EqualTo(2));
            Assert.That(result.triangles, Is.EqualTo(24));
            foreach (var p in result.positions) Assert.That(p.x <= 1.0001f || p.x >= 1.9999f, Is.True, "a corner stands in the gap");
        }

        [Test]
        public void NeighboursOneBoxFollows_AreOneBox()
        {
            Box(0, 0, 0, 1, 1, 1);
            Box(1, 0, 0, 2, 1, 1);
            var result = Build();
            Assert.That(result.boxes, Is.EqualTo(1));
            Assert.That(result.triangles, Is.EqualTo(12));
        }

        [Test]
        public void PartNoConvexShapeFollows_StaysOneSurface_NotCut()
        {
            // An L-shaped block: a hull would fill its corner, cuts would make two boxes of it. It stays one closed surface.
            CollisionTestShapes.AddPrism(points, indices, Corner, 1);
            int corners = points.Count;
            Dense(2);
            var result = Build();
            Assert.That(result.surfaces, Is.EqualTo(1));
            Assert.That(result.boxes + result.hulls, Is.EqualTo(0));
            Assert.That(result.triangles, Is.LessThan(indices.Count / 3));
            Assert.That(result.positions.Length, Is.EqualTo(corners), "an L-shaped block has twelve corners and needs no more");
            Assert.That(CollisionTestShapes.Watertight(result.positions, result.indices, out string reason), Is.True, reason);
            Assert.That(CollisionTestShapes.Volume(result.positions, result.indices), Is.EqualTo(1.75f).Within(1e-3f), "nothing in its corner, nothing missing");
        }

        [Test]
        public void ThinBentTube_StaysATube()
        {
            // A handrail: thinner than the tolerance, bent twice. Simplified as any surface it folds into a ribbon.
            var path = new List<Vector2>();
            for (int i = 0; i <= 10; i++) path.Add(new Vector2(0, i * .1f));
            for (int i = 1; i <= 8; i++) path.Add(new Vector2(.2f - .2f * Mathf.Cos(i * Mathf.PI / 16), 1 + .2f * Mathf.Sin(i * Mathf.PI / 16)));
            for (int i = 1; i <= 10; i++) path.Add(new Vector2(.2f + i * .1f, 1.2f));
            CollisionTestShapes.AddTube(points, indices, path.ToArray(), .01f, 10);
            float volume = CollisionTestShapes.Volume(points.ToArray(), indices.ToArray());
            Assert.That(volume, Is.GreaterThan(0));
            var result = Build();
            Assert.That(result.surfaces, Is.EqualTo(1));
            Assert.That(result.triangles, Is.LessThan(indices.Count / 3 / 4));
            Assert.That(result.tolerance, Is.GreaterThan(.02f), "the tube is thinner than the tolerance");
            // A surface is kept once the element lies within twice the error of it (CollisionProxy.Covers): the
            // simplifier's own numbers differ by platform (the Windows plugin ends 1.15 times the tolerance away).
            Assert.That(Distance(result), Is.LessThan(result.tolerance * 2));
            Assert.That(CollisionTestShapes.Watertight(result.positions, result.indices, out string reason), Is.True, reason);
            Assert.That(CollisionTestShapes.Volume(result.positions, result.indices), Is.GreaterThan(volume * .4f), "the tube has folded flat");
        }

        [Test]
        public void SmallPart_IsLeftOut()
        {
            Box(0, 0, 0, 2, 1, 1);
            Box(3, 0, 0, 3.05f, .05f, .05f);
            var result = Build();
            Assert.That(result.leftOut, Is.EqualTo(1));
            Assert.That(result.triangles, Is.EqualTo(12));
        }

        [Test]
        public void PartInsideAnother_IsLeftOut()
        {
            Box(0, 0, 0, 2, 2, 2);
            Box(.5f, .5f, .5f, 1.5f, 1.5f, 1.5f);
            var result = Build();
            Assert.That(result.absorbed, Is.EqualTo(1));
            Assert.That(result.triangles, Is.EqualTo(12));
        }

        [Test]
        public void SurfaceInsideABox_IsLeftOut()
        {
            Box(-1, -1, -1, 4, 4, 2);
            CollisionTestShapes.AddPrism(points, indices, Corner, 1);
            var result = Build();
            Assert.That(result.absorbed, Is.EqualTo(1));
            Assert.That(result.surfaces, Is.EqualTo(0));
            Assert.That(result.triangles, Is.EqualTo(12));
        }

        [Test]
        public void Card_IsAThinBox()
        {
            points.AddRange(new[] { new Vector3(0, 0, 0), new Vector3(2, 0, 0), new Vector3(2, 1, 0), new Vector3(0, 1, 0) });
            indices.AddRange(new[] { 0, 1, 2, 0, 2, 3 });
            var result = Build();
            Assert.That(result.boxes, Is.EqualTo(1));
            Assert.That(result.triangles, Is.EqualTo(12));
        }

        [Test]
        public void OverTheTriangleLimit_TheToleranceIsRaised_AndSaid()
        {
            // Six blocks in a row, the gaps a little wider than twice the tolerance: six boxes. At one and a half of it one box follows them all.
            for (int i = 0; i < 6; i++) Box(i * 1.4f, 0, 0, i * 1.4f + 1, 1, 1);
            var free = Build();
            Assert.That(free.boxes, Is.EqualTo(6));
            Assert.That(free.raisedTo, Is.EqualTo(free.tolerance));

            var settings = CollisionProxy.Settings.Default;
            settings.maxTriangles = 36;
            var limited = Build(settings);
            Assert.That(limited.triangles, Is.EqualTo(12));
            Assert.That(limited.raisedTo, Is.EqualTo(limited.tolerance * 1.5f).Within(1e-5f));
            Assert.That(limited.overLimit, Is.False);

            settings.maxTriangles = 6;
            var impossible = Build(settings);
            Assert.That(impossible.overLimit, Is.True);
            Assert.That(impossible.triangles, Is.EqualTo(12));
        }

        [Test]
        public void SettingsOutOfRange_AreRefused()
        {
            Box(0, 0, 0, 1, 1, 1);
            foreach (var settings in new[]
            {
                new CollisionProxy.Settings { tolerance = 0, maxVertices = 16 },
                new CollisionProxy.Settings { tolerance = .02f, maxVertices = 3 },
                new CollisionProxy.Settings { tolerance = .02f, maxVertices = 16, maxTriangles = -1 },
                new CollisionProxy.Settings { tolerance = .02f, maxVertices = 16, minDetail = .6f },
            })
            {
                var result = CollisionProxy.Build(points.ToArray(), indices.ToArray(), settings);
                Assert.That(result.ok, Is.False);
                Assert.That(result.error, Is.Not.Empty);
            }
        }

        [Test]
        public void MeshWithoutArea_IsRefused()
        {
            points.AddRange(new[] { Vector3.zero, Vector3.right, Vector3.right * 2 });
            indices.AddRange(new[] { 0, 1, 2 });
            var result = CollisionProxy.Build(points.ToArray(), indices.ToArray(), CollisionProxy.Settings.Default);
            Assert.That(result.ok, Is.False);
        }
    }
}
