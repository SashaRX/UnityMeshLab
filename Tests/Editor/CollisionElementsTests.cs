using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    // A mesh's elements: the pieces of its surface that touch nowhere, numbered in the order of
    // their first triangle, each taken out as a mesh of its own or left in what is the rest.
    public class CollisionElementsTests
    {
        // Three boxes apart along x: a large one, a small one, a large one.
        static void Boxes(out Vector3[] positions, out int[] indices)
        {
            var points = new List<Vector3>();
            var faces = new List<int>();
            CollisionTestShapes.AddBox(points, faces, new Vector3(0, 0, 0), new Vector3(1, 1, 1));
            CollisionTestShapes.AddBox(points, faces, new Vector3(2, 0, 0), new Vector3(2.1f, .1f, .1f));
            CollisionTestShapes.AddBox(points, faces, new Vector3(4, 0, 0), new Vector3(5, 2, 1));
            positions = points.ToArray();
            indices = faces.ToArray();
        }

        [Test]
        public void PiecesThatTouchNowhere_AreElements_InTheOrderOfTheirFirstTriangle()
        {
            Boxes(out var positions, out var indices);
            var found = CollisionElements.Find(positions, indices);
            Assert.That(found.count, Is.EqualTo(3));
            Assert.That(found.triangles, Is.EqualTo(new[] { 12, 12, 12 }));
            Assert.That(found.ofTriangle[0], Is.EqualTo(0));
            Assert.That(found.ofTriangle[12], Is.EqualTo(1));
            Assert.That(found.ofTriangle[35], Is.EqualTo(2));
            Assert.That(found.min[2], Is.EqualTo(new Vector3(4, 0, 0)));
            Assert.That(found.max[2], Is.EqualTo(new Vector3(5, 2, 1)));
            Assert.That((found.max[1] - found.min[1]).magnitude, Is.EqualTo(new Vector3(.1f, .1f, .1f).magnitude).Within(1e-5f));
            Assert.That(found.area[0], Is.EqualTo(6f).Within(1e-4f));
            Assert.That(found.HasSurface(1), Is.True);
        }

        [Test]
        public void FacesWithoutArea_AreAnElementWithNoSurface()
        {
            Boxes(out var positions, out var indices);
            // A leftover of the modelling: a triangle folded onto a line, apart from everything.
            var points = new List<Vector3>(positions) { new Vector3(9, 0, 0), new Vector3(10, 0, 0), new Vector3(11, 0, 0) };
            var faces = new List<int>(indices) { positions.Length, positions.Length + 1, positions.Length + 2 };
            var found = CollisionElements.Find(points.ToArray(), faces.ToArray());
            Assert.That(found.count, Is.EqualTo(4));
            Assert.That(found.HasSurface(3), Is.False);
            Assert.That(found.HasSurface(2), Is.True);
        }

        [Test]
        public void VerticesSplitAtASeam_SplitNoElement()
        {
            // A box whose every triangle has its own three vertices, as a mesh with hard edges and UV seams has.
            var points = new List<Vector3>();
            var faces = new List<int>();
            CollisionTestShapes.AddBox(points, faces, Vector3.zero, Vector3.one);
            var split = new Vector3[faces.Count];
            var indices = new int[faces.Count];
            for (int i = 0; i < faces.Count; i++)
            {
                split[i] = points[faces[i]];
                indices[i] = i;
            }
            Assert.That(CollisionElements.Find(split, indices).count, Is.EqualTo(1));
        }

        [Test]
        public void AnElementIsTaken_AsAMeshOfItsOwn()
        {
            Boxes(out var positions, out var indices);
            var found = CollisionElements.Find(positions, indices);
            CollisionElements.Take(positions, indices, found, 1, out var points, out var faces);
            Assert.That(faces.Length, Is.EqualTo(36));
            Assert.That(points.Length, Is.EqualTo(8));
            foreach (var point in points) Assert.That(point.x, Is.InRange(2f, 2.1f));
            foreach (int index in faces) Assert.That(index, Is.InRange(0, points.Length - 1));
        }

        // The triangles of the three boxes mixed: each element keeps its own, in the mesh's order and winding.
        [Test]
        public void AnElementsTriangles_KeepTheMeshsOrder_WhereverTheyStandInIt()
        {
            Boxes(out var positions, out var boxes);
            var indices = new List<int>();
            for (int t = 0; t < 12; t++)
                for (int box = 2; box >= 0; box--)
                    indices.AddRange(new[] { boxes[(box * 12 + t) * 3], boxes[(box * 12 + t) * 3 + 1], boxes[(box * 12 + t) * 3 + 2] });
            var found = CollisionElements.Find(positions, indices.ToArray());
            for (int element = 0; element < 3; element++)
            {
                CollisionElements.Take(positions, indices.ToArray(), found, element, out var points, out var faces);
                var corners = System.Array.ConvertAll(faces, index => points[index]);
                var own = new Vector3[36];
                for (int i = 0; i < own.Length; i++) own[i] = positions[boxes[(2 - element) * 36 + i]];
                Assert.That(corners, Is.EqualTo(own), $"element {element}");
            }
        }

        [Test]
        public void TheRest_IsTheMeshWithoutTheElementsTaken_PlacedInThePartsFrame()
        {
            Boxes(out var positions, out var indices);
            var found = CollisionElements.Find(positions, indices);
            var points = new List<Vector3> { Vector3.zero };
            var faces = new List<int>();
            var place = Matrix4x4.Translate(new Vector3(0, 10, 0));
            CollisionElements.AddRest(positions, indices, found, new[] { false, true, false }, place, false, points, faces);
            Assert.That(faces.Count, Is.EqualTo(72), "two boxes are left");
            Assert.That(points.Count, Is.EqualTo(1 + 16), "added after what was there");
            for (int i = 1; i < points.Count; i++)
            {
                Assert.That(points[i].y, Is.GreaterThanOrEqualTo(10f));
                Assert.That(points[i].x < 1.5f || points[i].x > 3.5f, Is.True, "nothing of the small box");
            }
            foreach (int index in faces) Assert.That(index, Is.InRange(1, points.Count - 1));
        }

        [Test]
        public void WithNothingFound_TheWholeMeshIsAdded_AMirroredOneWithItsFacesTurnedBack()
        {
            Boxes(out var positions, out var indices);
            var points = new List<Vector3>();
            var faces = new List<int>();
            CollisionElements.AddRest(positions, indices, null, null, Matrix4x4.identity, false, points, faces);
            Assert.That(faces.Count, Is.EqualTo(indices.Length));
            float volume = CollisionTestShapes.Volume(points.ToArray(), faces.ToArray());

            var mirror = Matrix4x4.Scale(new Vector3(-1, 1, 1));
            points.Clear();
            faces.Clear();
            CollisionElements.AddRest(positions, indices, null, null, mirror, true, points, faces);
            Assert.That(CollisionTestShapes.Volume(points.ToArray(), faces.ToArray()), Is.EqualTo(volume).Within(1e-3f), "its faces still look outward");
        }
    }
}
