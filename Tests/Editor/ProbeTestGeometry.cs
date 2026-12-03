using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // Procedural scenes built from boxes. Every vertex and query point goes through one world matrix, so a test can rotate the whole scene.
    internal sealed class ProbeTestGeometry
    {
        private readonly List<ProbeTriangle> _triangles = new List<ProbeTriangle>();
        private readonly HashSet<int> _bounded = new HashSet<int>();
        private readonly Dictionary<int, Bounds> _localBounds = new Dictionary<int, Bounds>();
        private readonly Matrix4x4 _world;

        public ProbeTestGeometry(Matrix4x4 world)
        {
            _world = world;
        }

        public List<ProbeGeometrySource> Sources { get; } = new List<ProbeGeometrySource>();

        public int Source(string area, bool architecture, string group, float size, float thickness)
        {
            Sources.Add(new ProbeGeometrySource
            {
                path = group, area = area, group = group, groupSize = size, groupThickness = thickness, architecture = architecture,
                kind = architecture ? ProbeGeometryClass.Architecture : ProbeGeometryClass.Furniture,
            });
            return Sources.Count - 1;
        }

        public void Box(Vector3 min, Vector3 max, int source)
        {
            var center = (min + max) * .5f;
            var corners = new Vector3[8];
            for (int i = 0; i < 8; i++)
                corners[i] = new Vector3((i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z);

            int[][] faces =
            {
                new[] { 0, 2, 6, 4 }, new[] { 1, 3, 7, 5 },
                new[] { 0, 1, 5, 4 }, new[] { 2, 3, 7, 6 },
                new[] { 0, 1, 3, 2 }, new[] { 4, 5, 7, 6 },
            };
            foreach (var face in faces)
            {
                AddOutward(corners[face[0]], corners[face[1]], corners[face[2]], center, source);
                AddOutward(corners[face[0]], corners[face[2]], corners[face[3]], center, source);
            }

            var bounds = _bounded.Add(source) ? new Bounds(At(corners[0]), Vector3.zero) : Sources[source].groupBounds;
            foreach (var corner in corners)
                bounds.Encapsulate(At(corner));
            Sources[source].groupBounds = bounds;

            // Oriented box in the scene's own axes, as the scene capture builds it for an upright object.
            var local = _localBounds.TryGetValue(source, out var known) ? known : new Bounds(center, max - min);
            local.Encapsulate(min);
            local.Encapsulate(max);
            _localBounds[source] = local;
            Sources[source].groupCenter = At(local.center);
            Sources[source].groupRotation = _world.rotation;
            Sources[source].groupExtents = local.extents;
        }

        // A zero-thickness rectangle (two triangles), as thin as a modelled partition can get.
        public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, int source)
        {
            var normal = _world.MultiplyVector(Vector3.Cross(b - a, c - a)).normalized;
            bool architecture = Sources[source].architecture;
            _triangles.Add(new ProbeTriangle(At(a), At(b), At(c), normal, source, architecture));
            _triangles.Add(new ProbeTriangle(At(a), At(c), At(d), normal, source, architecture));
        }

        public Vector3 At(Vector3 local) => _world.MultiplyPoint3x4(local);

        public ProbeGeometryIndex Build() => new ProbeGeometryIndex(_triangles.ToArray(), CancellationToken.None);

        public ProbeTriangle[] Triangles => _triangles.ToArray();

        public Bounds WorldBounds(float margin)
        {
            var bounds = new Bounds(_triangles[0].a, Vector3.zero);
            foreach (var triangle in _triangles)
            {
                bounds.Encapsulate(triangle.a);
                bounds.Encapsulate(triangle.b);
                bounds.Encapsulate(triangle.c);
            }
            bounds.Expand(margin * 2f);
            return bounds;
        }

        private void AddOutward(Vector3 a, Vector3 b, Vector3 c, Vector3 center, int source)
        {
            var normal = Vector3.Cross(b - a, c - a).normalized;
            if (Vector3.Dot(normal, (a + b + c) / 3f - center) < 0f)
            {
                (b, c) = (c, b);
                normal = -normal;
            }
            _triangles.Add(new ProbeTriangle(At(a), At(b), At(c), _world.MultiplyVector(normal).normalized, source, Sources[source].architecture));
        }

        // Room A (x 0..4, z 0..3, h 2.7) with a door north into room B and a window east to the outside.
        // No floor under the door threshold, as between two room modules; an open door leaf, a table, a cup and a poster.
        // Room B's east wall leaves a crack under the ceiling. thresholdGap leaves the doorway without floor between the modules.
        public static ProbeTestGeometry TwoRooms(Matrix4x4 world)
        {
            var scene = new ProbeTestGeometry(world);
            int a = scene.Source("Area_A", true, "ShellA", 4.4f, 3f);
            int b = scene.Source("Area_B", true, "ShellB", 4.4f, 3f);
            int table = scene.Source("Area_A", false, "Table", .8f, .6f);
            int cup = scene.Source("Area_A", false, "Cup", .1f, .1f);
            int leaf = scene.Source("Area_B", false, "DoorLeaf", 2.1f, .06f);
            int poster = scene.Source("Area_A", false, "Poster", .8f, .01f);

            scene.Box(new Vector3(-.2f, -.2f, -.2f), new Vector3(4.2f, 0f, 3f), a);
            scene.Box(new Vector3(-.2f, 2.7f, -.2f), new Vector3(4.2f, 2.9f, 3.2f), a);
            scene.Box(new Vector3(-.2f, 0f, -.2f), new Vector3(0f, 2.7f, 3.2f), a);
            scene.Box(new Vector3(0f, 0f, -.2f), new Vector3(4f, 2.7f, 0f), a);
            scene.Box(new Vector3(0f, 0f, 3f), new Vector3(1.5f, 2.7f, 3.2f), a);
            scene.Box(new Vector3(2.4f, 0f, 3f), new Vector3(4f, 2.7f, 3.2f), a);
            scene.Box(new Vector3(1.5f, 2.1f, 3f), new Vector3(2.4f, 2.7f, 3.2f), a);
            scene.Box(new Vector3(4f, 0f, -.2f), new Vector3(4.2f, 2.7f, 1f), a);
            scene.Box(new Vector3(4f, 0f, 2f), new Vector3(4.2f, 2.7f, 3.2f), a);
            scene.Box(new Vector3(4f, 0f, 1f), new Vector3(4.2f, .9f, 2f), a);
            scene.Box(new Vector3(4f, 2.1f, 1f), new Vector3(4.2f, 2.7f, 2f), a);

            scene.Box(new Vector3(-.2f, -.2f, 3.2f), new Vector3(4.2f, 0f, 6.4f), b);
            scene.Box(new Vector3(-.2f, 2.7f, 3.2f), new Vector3(4.2f, 2.9f, 6.4f), b);
            scene.Box(new Vector3(-.2f, 0f, 3.2f), new Vector3(0f, 2.7f, 6.4f), b);
            // Stops 0.1 m short of the ceiling: a crack in the shell, not an opening.
            scene.Box(new Vector3(4f, 0f, 3.2f), new Vector3(4.2f, 2.6f, 6.4f), b);
            scene.Box(new Vector3(0f, 0f, 6.2f), new Vector3(4f, 2.7f, 6.4f), b);

            scene.Box(new Vector3(2.8f, 0f, .4f), new Vector3(3.4f, .8f, 1f), table);
            scene.Box(new Vector3(1f, 0f, 1f), new Vector3(1.1f, .1f, 1.1f), cup);
            scene.Box(new Vector3(1.5f, 0f, 3.2f), new Vector3(1.56f, 2.1f, 4f), leaf);
            scene.Box(new Vector3(0f, 1f, 1.5f), new Vector3(.01f, 1.8f, 2.3f), poster);
            return scene;
        }

        // Two rooms behind an 8 cm wall without an opening (A: x 0..3, B: x 3.08..6.08, z 0..3, h 2.7); in B a sideboard 0.45 m
        // from the wall. Each room alone never sees the other: B is not reachable from A.
        public static ProbeTestGeometry WallWithNeighbourFurniture(Matrix4x4 world)
        {
            var scene = new ProbeTestGeometry(world);
            int a = scene.Source("Area_A", true, "ShellA", 3.4f, 3f);
            int b = scene.Source("Area_B", true, "ShellB", 3.4f, 3f);
            foreach (var (source, x0, x1) in new[] { (a, 0f, 3f), (b, 3.08f, 6.08f) })
            {
                scene.Box(new Vector3(x0, -.2f, -.2f), new Vector3(x1, 0f, 3.2f), source);
                scene.Box(new Vector3(x0, 2.7f, -.2f), new Vector3(x1, 2.9f, 3.2f), source);
                scene.Box(new Vector3(x0, 0f, -.2f), new Vector3(x1, 2.7f, 0f), source);
                scene.Box(new Vector3(x0, 0f, 3f), new Vector3(x1, 2.7f, 3.2f), source);
            }
            scene.Box(new Vector3(-.2f, 0f, -.2f), new Vector3(0f, 2.7f, 3.2f), a);
            scene.Box(new Vector3(3f, 0f, -.2f), new Vector3(3.08f, 2.7f, 3.2f), a);
            scene.Box(new Vector3(6.08f, 0f, -.2f), new Vector3(6.28f, 2.7f, 3.2f), b);
            scene.Box(new Vector3(3.53f, 0f, .6f), new Vector3(4.53f, 1.2f, 2.4f), scene.Source("Area_B", false, "Sideboard", 1.8f, 1f));
            return scene;
        }

        // Two corridor modules end to end (A: z 0..3, B: z 3..6, both x 0..2, h 2.7) with no wall and no jambs between them:
        // the side walls run straight on, the zone boundary is the whole cross-section.
        public static ProbeTestGeometry Corridors(Matrix4x4 world)
        {
            var scene = new ProbeTestGeometry(world);
            int a = scene.Source("Area_A", true, "CorridorA", 3.4f, 3f);
            int b = scene.Source("Area_B", true, "CorridorB", 3.4f, 3f);
            foreach (var (source, z0, z1) in new[] { (a, 0f, 3f), (b, 3f, 6f) })
            {
                scene.Box(new Vector3(-.2f, -.2f, z0), new Vector3(2.2f, 0f, z1), source);
                scene.Box(new Vector3(-.2f, 2.7f, z0), new Vector3(2.2f, 2.9f, z1), source);
                scene.Box(new Vector3(-.2f, 0f, z0), new Vector3(0f, 2.7f, z1), source);
                scene.Box(new Vector3(2f, 0f, z0), new Vector3(2.2f, 2.7f, z1), source);
            }
            scene.Box(new Vector3(-.2f, 0f, -.2f), new Vector3(2.2f, 2.7f, 0f), a);
            scene.Box(new Vector3(-.2f, 0f, 6f), new Vector3(2.2f, 2.7f, 6.2f), b);
            return scene;
        }

        // Stage 2 scene. Room A (x 0..4, z 0..3, h 2.7) with an open doorway (x 1.5..2.4, h 2.1) north into room B, whose floor is
        // one 0.15 m step higher. In A: a wardrobe leaving a 0.25 m gap to the south wall, a table 0.75 m high on thin legs,
        // and a 0.5 m architectural podium (too high for a step). Options add a hole in A's ceiling, a closed door leaf,
        // or a zero-thickness partition splitting A in half at x = 2 (it runs into the doorway, so with a closed door the halves are sealed).
        public static ProbeTestGeometry Rooms(Matrix4x4 world, bool ceilingHole = false, bool closedDoor = false, bool partition = false, bool thresholdGap = false,
            bool table = true, bool pier = false, bool chair = false, bool window = false, bool bedAndBench = false, bool raisedCabinet = false, bool armchair = false,
            float windowX = 1f, bool neighbourWindow = false)
        {
            var scene = new ProbeTestGeometry(world);
            int a = scene.Source("Area_A", true, "ShellA", 4.4f, 3f);
            int b = scene.Source("Area_B", true, "ShellB", 4.4f, 3f);
            int wardrobe = scene.Source("Area_A", false, "Wardrobe", 2f, .6f);
            int tableSource = scene.Source("Area_A", false, "Table", 1f, .75f);
            int door = scene.Source("Area_A", false, "DoorLeaf", 2.1f, .1f);

            scene.Box(new Vector3(-.2f, -.2f, -.2f), new Vector3(4.2f, 0f, 3f), a);
            if (ceilingHole)
            {
                scene.Box(new Vector3(-.2f, 2.7f, -.2f), new Vector3(1f, 2.9f, 3.2f), a);
                scene.Box(new Vector3(1.6f, 2.7f, -.2f), new Vector3(4.2f, 2.9f, 3.2f), a);
                scene.Box(new Vector3(1f, 2.7f, -.2f), new Vector3(1.6f, 2.9f, .3f), a);
                scene.Box(new Vector3(1f, 2.7f, .9f), new Vector3(1.6f, 2.9f, 3.2f), a);
            }
            else
            {
                scene.Box(new Vector3(-.2f, 2.7f, -.2f), new Vector3(4.2f, 2.9f, 3.2f), a);
            }
            scene.Box(new Vector3(-.2f, 0f, -.2f), new Vector3(0f, 2.7f, 3.2f), a);
            scene.Box(new Vector3(4f, 0f, -.2f), new Vector3(4.2f, 2.7f, 3.2f), a);
            // With window there is a 1×1 m hole without glass in the south wall of A, its sill 1 m above the floor.
            WindowWall(a, -.2f, 0f, 0f, window, windowX);
            scene.Box(new Vector3(0f, 0f, 3f), new Vector3(1.5f, 2.7f, 3.2f), a);
            scene.Box(new Vector3(2.4f, 0f, 3f), new Vector3(4f, 2.7f, 3.2f), a);
            scene.Box(new Vector3(1.5f, 2.1f, 3f), new Vector3(2.4f, 2.7f, 3.2f), a);
            scene.Box(new Vector3(0f, 0f, 2.2f), new Vector3(1f, .5f, 3f), a);
            if (pier)
                scene.Box(new Vector3(0f, 0f, 1f), new Vector3(.4f, 2.7f, 1.4f), a);
            if (partition)
                scene.Quad(new Vector3(2f, 0f, 0f), new Vector3(2f, 2.7f, 0f), new Vector3(2f, 2.7f, 3.1f), new Vector3(2f, 0f, 3.1f), a);

            // With thresholdGap there is no floor under the doorway between the two modules (z 3..3.2).
            scene.Box(new Vector3(-.2f, -.2f, thresholdGap ? 3.2f : 3f), new Vector3(4.2f, .15f, 6.4f), b);
            scene.Box(new Vector3(-.2f, 2.7f, 3.2f), new Vector3(4.2f, 2.9f, 6.4f), b);
            scene.Box(new Vector3(-.2f, .15f, 3.2f), new Vector3(0f, 2.7f, 6.4f), b);
            scene.Box(new Vector3(4f, .15f, 3.2f), new Vector3(4.2f, 2.7f, 6.4f), b);
            WindowWall(b, 6.2f, 6.4f, .15f, neighbourWindow, 1f);

            scene.Box(new Vector3(3.2f, 0f, .25f), new Vector3(3.9f, 2f, .85f), wardrobe);
            if (table)
            {
                scene.Box(new Vector3(1f, .7f, 1f), new Vector3(2f, .75f, 1.8f), tableSource);
                foreach (var corner in new[] { new Vector2(1f, 1f), new Vector2(1.95f, 1f), new Vector2(1f, 1.75f), new Vector2(1.95f, 1.75f) })
                    scene.Box(new Vector3(corner.x, 0f, corner.y), new Vector3(corner.x + .05f, .7f, corner.y + .05f), tableSource);
            }
            if (closedDoor)
                scene.Box(new Vector3(1.5f, 0f, 3.05f), new Vector3(2.4f, 2.1f, 3.15f), door);
            // A chair: seat, back and legs, its box mostly air.
            if (chair)
            {
                int chairSource = scene.Source("Area_A", false, "Chair", .9f, .45f);
                scene.Box(new Vector3(2.6f, .42f, 1.9f), new Vector3(3.05f, .47f, 2.35f), chairSource);
                scene.Box(new Vector3(2.6f, .47f, 2.3f), new Vector3(3.05f, .9f, 2.35f), chairSource);
                foreach (var leg in new[] { new Vector2(2.6f, 1.9f), new Vector2(3.01f, 1.9f), new Vector2(2.6f, 2.31f), new Vector2(3.01f, 2.31f) })
                    scene.Box(new Vector3(leg.x, 0f, leg.y), new Vector3(leg.x + .04f, .42f, leg.y + .04f), chairSource);
            }
            // An armchair on a wooden frame (x 2.6..3.4, z 1.7..2.6, 0.95 m high): legs, a seat cushion over the whole plan, a back
            // and arms; its box is mostly air (about 40 %), like a chair's, but it is deep and its seat fills the plan.
            if (armchair)
            {
                int source = scene.Source("Area_A", false, "FrameArmchair", .95f, .8f);
                foreach (var leg in new[] { new Vector2(2.6f, 1.7f), new Vector2(3.35f, 1.7f), new Vector2(2.6f, 2.55f), new Vector2(3.35f, 2.55f) })
                    scene.Box(new Vector3(leg.x, 0f, leg.y), new Vector3(leg.x + .05f, .25f, leg.y + .05f), source);
                scene.Box(new Vector3(2.6f, .25f, 1.7f), new Vector3(3.4f, .45f, 2.6f), source);
                scene.Box(new Vector3(2.6f, .45f, 2.48f), new Vector3(3.4f, .95f, 2.6f), source);
                scene.Box(new Vector3(2.6f, .45f, 1.7f), new Vector3(2.68f, .65f, 2.48f), source);
                scene.Box(new Vector3(3.32f, .45f, 1.7f), new Vector3(3.4f, .65f, 2.48f), source);
            }
            // A tall cabinet on 0.55 m legs in the south-west corner (x 0..1.8, z 0..0.6): a prone player fits under it.
            if (raisedCabinet)
            {
                int cabinet = scene.Source("Area_A", false, "RaisedCabinet", 1.8f, .6f);
                scene.Box(new Vector3(0f, .55f, 0f), new Vector3(1.8f, 2f, .6f), cabinet);
                foreach (var leg in new[] { new Vector2(0f, 0f), new Vector2(1.75f, 0f), new Vector2(0f, .55f), new Vector2(1.75f, .55f) })
                    scene.Box(new Vector3(leg.x, 0f, leg.y), new Vector3(leg.x + .05f, .55f, leg.y + .05f), cabinet);
            }
            // A bed 0.7 m high (x 1.2..2.8, z 1.4..2.6) with a bench 0.45 m high flush against its foot (z 0.9..1.4); use without the table.
            if (bedAndBench)
            {
                scene.Box(new Vector3(1.2f, 0f, 1.4f), new Vector3(2.8f, .7f, 2.6f), scene.Source("Area_A", false, "Bed", 1.6f, .7f));
                scene.Box(new Vector3(1.2f, 0f, .9f), new Vector3(2.8f, .45f, 1.4f), scene.Source("Area_A", false, "Bench", 1.6f, .45f));
            }
            return scene;

            void WindowWall(int source, float z0, float z1, float floor, bool open, float jamb)
            {
                if (!open)
                {
                    scene.Box(new Vector3(0f, floor, z0), new Vector3(4f, 2.7f, z1), source);
                    return;
                }
                scene.Box(new Vector3(0f, floor, z0), new Vector3(4f, 1f, z1), source);
                scene.Box(new Vector3(0f, 2f, z0), new Vector3(4f, 2.7f, z1), source);
                scene.Box(new Vector3(0f, 1f, z0), new Vector3(jamb, 2f, z1), source);
                scene.Box(new Vector3(jamb + 1f, 1f, z0), new Vector3(4f, 2f, z1), source);
            }
        }
    }
}
