using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>Pointing at vertices and edges in the 3D view, held against the projection of each point on its own.</summary>
    public class ViewportPickTests
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly Rect ViewRect = new Rect(20, 30, 400, 300);

        static void Set(object target, string field, object value) => target.GetType().GetField(field, Hidden).SetValue(target, value);

        static MeshViewport3D View(MeshViewport3D.Projection projection, MeshViewport3D.UpAxis up = MeshViewport3D.UpAxis.Y)
        {
            var view = new MeshViewport3D { ViewProjection = projection, Up = up };
            Set(view, "currentRect", ViewRect);
            Set(view, "pivot", new Vector3(.5f, -.25f, 1f));
            Set(view, "orbit", new Vector2(-120, 25));
            Set(view, "distance", 6f);
            return view;
        }

        // The projection written out for one point, from the camera the view draws with.
        static bool Project(MeshViewport3D view, Vector3 world, out Vector2 gui)
        {
            var rotation = (Quaternion)typeof(MeshViewport3D).GetMethod("OrbitRotation", Hidden).Invoke(view, null);
            const float distance = 6f;
            var local = Quaternion.Inverse(rotation) * (world - (new Vector3(.5f, -.25f, 1f) - rotation * Vector3.forward * distance));
            gui = default;
            if (local.z <= 0) return false;
            float half = Mathf.Tan(15f * Mathf.Deg2Rad) * (view.ViewProjection == MeshViewport3D.Projection.Perspective ? local.z : distance);
            gui = new Vector2(ViewRect.center.x + local.x / half * ViewRect.height * .5f, ViewRect.center.y - local.y / half * ViewRect.height * .5f);
            return true;
        }

        [Test]
        public void AProjectorPutsAPointWhereTheCameraSeesIt(
            [Values(MeshViewport3D.Projection.Perspective, MeshViewport3D.Projection.XY, MeshViewport3D.Projection.XZ, MeshViewport3D.Projection.YZ)] MeshViewport3D.Projection projection,
            [Values(0, 1, 2)] int up)
        {
            using var view = View(projection, (MeshViewport3D.UpAxis)up);
            var placed = Matrix4x4.TRS(new Vector3(1, 2, -1), Quaternion.Euler(20, 40, 60), new Vector3(1, -2, .5f));
            var projector = view.WorldProjector().Of(placed);
            var random = new System.Random(3);
            int behind = 0;
            for (int i = 0; i < 200; ++i) {
                var point = new Vector3((float)random.NextDouble() - .5f, (float)random.NextDouble() - .5f, (float)random.NextDouble() - .5f) * 20f;
                bool expected = Project(view, placed.MultiplyPoint3x4(point), out var at);
                Assert.AreEqual(expected, projector.TryProject(point, out var gui, out _));
                Assert.AreEqual(expected, view.TryProject(placed.MultiplyPoint3x4(point), out var world, out _));
                if (!expected) { ++behind; continue; }
                float tolerance = .001f * (1 + at.magnitude);
                Assert.That((gui - at).magnitude, Is.LessThan(tolerance));
                Assert.That((world - at).magnitude, Is.LessThan(tolerance));
            }
            Assert.That(behind, Is.InRange(1, 199), "both sides of the camera are asked");
        }

        [Test]
        public void AProjectorFollowsTheCamera()
        {
            using var view = View(MeshViewport3D.Projection.Perspective);
            view.TryProject(Vector3.zero, out var before, out _);
            Set(view, "orbit", new Vector2(10, 5));
            view.TryProject(Vector3.zero, out var after, out _);
            Assert.AreNotEqual(before, after);
        }

        [UnityTest]
        public IEnumerator PickingFindsWhatPointByPointProjectionFinds([Values(false, true)] bool xray)
        {
            var mesh = Sheet();
            using var view = View(MeshViewport3D.Projection.Perspective);
            using var topology = new MeshTopologyPreview();
            view.XRay = xray;
            // Two sheets one behind the other, one beside the view, one the camera stands in.
            var items = new[] {
                new MeshViewport3D.Item(mesh, Matrix4x4.identity),
                new MeshViewport3D.Item(mesh, Matrix4x4.TRS(new Vector3(-.5f, .3f, .8f), Quaternion.Euler(15, 30, 0), Vector3.one * 1.3f)),
                new MeshViewport3D.Item(mesh, Matrix4x4.Translate(new Vector3(400, 0, 400))),
                new MeshViewport3D.Item(mesh, Matrix4x4.Scale(Vector3.one * 60)),
            };
            try {
                topology.Mode = MeshTopologyPreview.Element.Vertex;
                topology.Prepare(items);
                double deadline = EditorApplication.timeSinceStartup + 10;
                while (topology.Data(mesh) == null && EditorApplication.timeSinceStartup < deadline) yield return null;
                var data = topology.Data(mesh);
                Assert.IsNotNull(data);
                var pick = typeof(MeshTopologyPreview).GetMethod("Pick", Hidden);
                var random = new System.Random(11);
                foreach (var mode in new[] { MeshTopologyPreview.Element.Vertex, MeshTopologyPreview.Element.Edge, MeshTopologyPreview.Element.Border }) {
                    topology.Mode = mode;
                    int found = 0;
                    for (int i = 0; i < 150; ++i) {
                        var pointer = Pointer(view, data, items[i % 4 / 2].matrix, i % 2 == 0, random);
                        var hit = (MeshTopologyPreview.Hit)pick.Invoke(topology, new object[] { view, pointer, items });
                        float expected = Nearest(view, data, items, mode, pointer);
                        if (!hit.mesh) { Assert.That(expected, Is.GreaterThanOrEqualTo(99.9f), $"{mode} at {pointer}: something is there"); continue; }
                        ++found;
                        Assert.That(Score(view, data, items[hit.item].matrix, mode, hit.index, pointer, out _), Is.EqualTo(expected).Within(.05f), $"{mode} at {pointer}");
                    }
                    Assert.That(found, Is.GreaterThan(20), mode + ": the pointers miss the sheets");
                }
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        // A place in the view: anywhere, or a few pixels from a vertex, so that most of the pointers have something to find.
        static Vector2 Pointer(MeshViewport3D view, ViewportTopology data, Matrix4x4 matrix, bool anywhere, System.Random random)
        {
            float Next(float from, float to) => from + (float)random.NextDouble() * (to - from);
            for (int attempt = 0; !anywhere && attempt < 100; ++attempt) {
                var vertex = data.positions[random.Next(data.positions.Length)];
                if (!Project(view, matrix.MultiplyPoint3x4(vertex), out var at)) continue;
                at += new Vector2(Next(-8, 8), Next(-8, 8));
                if (ViewRect.Contains(at)) return at;
            }
            return new Vector2(Next(ViewRect.xMin, ViewRect.xMax), Next(ViewRect.yMin, ViewRect.yMax));
        }

        static float Nearest(MeshViewport3D view, ViewportTopology data, IReadOnlyList<MeshViewport3D.Item> items, MeshTopologyPreview.Element mode, Vector2 pointer)
        {
            Assert.IsTrue(view.TryScreenRay(pointer, out var origin, out var direction));
            float surface = float.MaxValue;
            foreach (var item in items) {
                var inverse = item.matrix.inverse;
                var from = inverse.MultiplyPoint3x4(origin); var along = inverse.MultiplyVector(direction).normalized;
                var ray = data.bvh.Raycast(from, along, float.MaxValue);
                if (ray.triangleIndex >= 0) surface = Mathf.Min(surface, Vector3.Distance(origin, item.matrix.MultiplyPoint3x4(from + along * ray.t)));
            }
            float best = 100;
            foreach (var item in items) {
                int count = mode == MeshTopologyPreview.Element.Vertex ? data.vertexRepresentatives.Length : data.edges.Length;
                for (int i = 0; i < count; ++i) {
                    int index = mode == MeshTopologyPreview.Element.Vertex ? data.vertexRepresentatives[i] : i;
                    float score = Score(view, data, item.matrix, mode, index, pointer, out var world);
                    if (score < best && (view.XRay || Vector3.Distance(origin, world) <= surface + Mathf.Max(.001f, surface * .005f))) best = score;
                }
            }
            return best;
        }

        // The square of the distance on the screen from the pointer to a vertex or an edge, and the place on it that is nearest.
        static float Score(MeshViewport3D view, ViewportTopology data, Matrix4x4 matrix, MeshTopologyPreview.Element mode, int index, Vector2 pointer, out Vector3 world)
        {
            world = default;
            if (mode == MeshTopologyPreview.Element.Vertex) {
                world = matrix.MultiplyPoint3x4(data.positions[index]);
                return Project(view, world, out var at) ? (at - pointer).sqrMagnitude : float.MaxValue;
            }
            var edge = data.edges[index];
            if (mode == MeshTopologyPreview.Element.Border && edge.uses != 1) return float.MaxValue;
            Vector3 a = matrix.MultiplyPoint3x4(data.positions[edge.a]), b = matrix.MultiplyPoint3x4(data.positions[edge.b]);
            if (!Project(view, a, out var from) || !Project(view, b, out var to)) return float.MaxValue;
            var along = to - from;
            float t = Mathf.Clamp01(Vector2.Dot(pointer - from, along) / Mathf.Max(along.sqrMagnitude, 1e-12f));
            world = Vector3.Lerp(a, b, t);
            return (from + along * t - pointer).sqrMagnitude;
        }

        // A bent sheet of 6 by 6 squares about the origin.
        static Mesh Sheet()
        {
            const int side = 7;
            var vertices = new List<Vector3>(); var triangles = new List<int>();
            for (int y = 0; y < side; ++y)
                for (int x = 0; x < side; ++x)
                    vertices.Add(new Vector3(x / 3f - 1, y / 3f - 1, .3f * Mathf.Sin(x) + .2f * y));
            for (int y = 0; y + 1 < side; ++y)
                for (int x = 0; x + 1 < side; ++x) {
                    int at = y * side + x;
                    triangles.AddRange(new[] { at, at + 1, at + side + 1, at, at + side + 1, at + side });
                }
            var mesh = new Mesh { name = "Sheet", vertices = vertices.ToArray() };
            mesh.SetTriangles(triangles, 0);
            return mesh;
        }
    }
}
