#if MESHLAB_AI_MODULE
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed partial class VisibilityRoomWalkPhysicsTests
    {
        // Authoring these three seeds through the real A* reader preserves their triangulation: a Unity bake may split
        // a large authored triangle into tiles. The extension is still built from physical colliders by the production
        // ReadNavMesh path; no test-supplied walkability or wall predicate takes its place.
        List<ProbeTriangle> InstallAuthoredGraph(Scene scene, params ProbeTriangle[] triangles)
        {
            var graph = InScene(scene, "Authored walking fixture", Vector3.zero).AddComponent<VisibilityAstarFixture>();
            var nodes = triangles.Select(t => new VisibilityAstarFixture.Node(t.a, t.b, t.c)).ToArray();
            graph.data.graphs = new[] { new VisibilityAstarFixture.Graph(new VisibilityAstarFixture.Tile(nodes)) };
            var read = ProbeAstarCapture.Capture(scene, typeof(VisibilityAstarFixture), out _);
            Assert.AreEqual(triangles.Length, read.Count, "The real A* reflection reader must read the authored seed.");
            return read;
        }

        static Bounds NativeBuildRegion(BoxCollider floor, GameObject target)
        {
            // Exactly the sources NavigationRegion sees in these one-floor fixtures. The target is placed before the
            // first native build and moves only horizontally inside the floor, so later captures use the same bounds.
            Physics.SyncTransforms();
            var region = floor.bounds;
            region.Encapsulate(target.GetComponent<Renderer>().bounds);
            region.Expand(2f);
            return region;
        }

        static IEnumerable<Vector3> LegacyJoinSamples(ProbeTriangle triangle)
        {
            yield return triangle.a;
            yield return triangle.b;
            yield return triangle.c;
            yield return triangle.Center;
        }

        static float TriangleDistanceSquared(Vector3 point, ProbeTriangle triangle) =>
            (TriangleBvh.ClosestPointOnTriangle(point, triangle.a, triangle.b, triangle.c, out _) - point).sqrMagnitude;

        static ProbeTriangle TinyAuthoredTriangle(Vector3 centre)
        {
            // Use the fixture's actual millimetre conversion when testing preconditions too. Its centre remains inside
            // the patch after rounding, and the entire patch is much smaller than RoomReach.
            Vector3 Millimetres(Vector3 p) => (Vector3)new VisibilityAstarFixture.Int3(p);
            return new ProbeTriangle(
                Millimetres(centre + new Vector3(-.18f, 0f, -.18f)),
                Millimetres(centre + new Vector3(0f, 0f, .18f)),
                Millimetres(centre + new Vector3(.18f, 0f, -.18f)), Vector3.up, 0, false);
        }

        static void MoveGeometryTarget(GameObject target, Vector3 floorPoint) =>
            target.transform.position = new Vector3(floorPoint.x, Origin.y + 1f, floorPoint.z);

        [Test]
        public void LargeAuthoredTriangleExtendsNativeFloorBeyondTheOldIndexLimit()
        {
            var scene = AddScene("WideAuthoredWalking");
            var floorCentre = new Vector3(220f, 0f, 80f);
            var floor = Box(scene, "Physical floor across authored edge", floorCentre - Vector3.up * .25f, new Vector3(16f, .5f, 16f));
            var target = Target(scene, "Beyond the authored edge", floorCentre + new Vector3(4f, 1f, 4f));
            var settings = Settings(3.5f);
            settings.viewpointSpacing = 2f; // The 45,000 m² authored face remains below the viewpoint limit.
            var built = Build(scene, NativeBuildRegion(floor, target));
            Assert.IsNotEmpty(built);
            var level = InstallAuthoredGraph(scene, new ProbeTriangle(Origin, Origin + Vector3.forward * 300f,
                Origin + Vector3.right * 300f, Vector3.up, 0, false));
            Assert.Greater(level[0].Bounds.max.x - level[0].Bounds.min.x, 128f);
            Assert.Greater(built.Min(t => t.Bounds.min.x), level[0].Bounds.min.x + 128f + VisibilityScene.RoomReach,
                "Every native triangle must lie beyond the low-coordinate cells populated by the old capped index.");
            Assert.IsTrue(built.SelectMany(LegacyJoinSamples).Any(p => TriangleDistanceSquared(p, level[0]) < VisibilityScene.RoomReach * VisibilityScene.RoomReach),
                "The physical floor overlaps the far edge within RoomReach, including the native voxel height offset.");

            var disabled = settings.Clone();
            disabled.walkIntoRooms = false;
            AssertState(Capture(disabled, graph: true), disabled, target, VisibilityState.Hidden);
            var extended = Capture(settings, graph: true);
            Assert.IsTrue(extended.ground.Any(p => NearFloor(p, floorCentre + new Vector3(4f, 0f, 4f))),
                "The large-triangle fallback must seed the native floor across the authored boundary.");
            AssertState(extended, settings, target, VisibilityState.Visible);
        }

        static ProbeTriangle FindOverlapAwayFromLegacySamples(List<ProbeTriangle> built)
        {
            float clearance = VisibilityScene.RoomReach + .1f;
            var legacy = built.SelectMany(LegacyJoinSamples).ToArray();
            foreach (var face in built.OrderByDescending(t => t.Area))
            {
                // Pick a patch inside an actual native face, without depending on the builder's diagonal or tile layout.
                for (int u = 1; u < 16; u++)
                    for (int v = 1; v < 16 - u; v++)
                    {
                        var centre = face.a + (face.b - face.a) * (u / 16f) + (face.c - face.a) * (v / 16f);
                        var patch = TinyAuthoredTriangle(centre);
                        if (new[] { patch.a, patch.b, patch.c }.Any(p => TriangleDistanceSquared(p, face) > .005f * .005f)) continue;
                        if (legacy.Any(p => TriangleDistanceSquared(p, patch) <= clearance * clearance)) continue;
                        return patch;
                    }
            }
            Assert.Fail("The physical 48 m floor must contain a face with an interior patch farther than RoomReach from every native corner and centroid.");
            return default;
        }

        [Test]
        public void NativeFloorJoinsAnAuthoredPatchInsideItsFaceWithoutACornerOrCentroidMatch()
        {
            var scene = AddScene("InteriorFaceJoin");
            var floor = Box(scene, "Physical wide floor", Vector3.down * .25f, new Vector3(48f, .5f, 48f));
            var target = Target(scene, "Distant interior target", Vector3.up);
            var settings = Settings();
            var region = NativeBuildRegion(floor, target);
            var built = Build(scene, region);
            Assert.IsNotEmpty(built);
            var level = InstallAuthoredGraph(scene, FindOverlapAwayFromLegacySamples(built));
            float nearestOldSample = Mathf.Sqrt(built.SelectMany(LegacyJoinSamples).Min(p => TriangleDistanceSquared(p, level[0])));
            Assert.Greater(nearestOldSample, VisibilityScene.RoomReach,
                "No corner or centroid of ANY native triangle may seed its component; otherwise the old four-point check could pass.");

            var candidates = Places(built, settings).Where(p => Mathf.Abs(p.x - Origin.x) < 23f && Mathf.Abs(p.z - Origin.z) < 23f
                && TriangleDistanceSquared(p, level[0]) > (settings.maxDistance + 2f) * (settings.maxDistance + 2f)).ToArray();
            Assert.IsNotEmpty(candidates, "The target must be outside sight distance of every authored seed viewpoint.");
            var targetFloor = candidates.OrderByDescending(p => TriangleDistanceSquared(p, level[0])).First();
            MoveGeometryTarget(target, targetFloor);
            Assert.AreEqual(region, NativeBuildRegion(floor, target), "Moving the target must not change the native build bounds.");

            var disabled = settings.Clone();
            disabled.walkIntoRooms = false;
            AssertState(Capture(disabled, graph: true), disabled, target, VisibilityState.Hidden);
            var extended = Capture(settings, graph: true);
            Assert.IsTrue(extended.ground.Any(p => (p - targetFloor).sqrMagnitude < .02f * .02f),
                "An overlap inside a native face must connect the floor and retain the distant viewpoint.");
            AssertState(extended, settings, target, VisibilityState.Visible);
        }

        static float DistanceToSegmentSquared(Vector3 point, Vector3 a, Vector3 b)
        {
            var edge = b - a;
            float t = edge.sqrMagnitude > 0f ? Mathf.Clamp01(Vector3.Dot(point - a, edge) / edge.sqrMagnitude) : 0f;
            return (point - (a + edge * t)).sqrMagnitude;
        }

        static bool TryPartlyCoveredNativeFace(List<ProbeTriangle> built, VisibilitySettings settings,
            out int faceIndex, out Vector3 targetFloor, out ProbeTriangle patch)
        {
            // Keep the target farther than its sight distance from the face boundary and the authored patch. Removing
            // this one face then genuinely changes Visible to Hidden, even if every other native face survives.
            float clearance = settings.maxDistance + .75f;
            float clearanceSquared = clearance * clearance;
            foreach (int i in Enumerable.Range(0, built.Count).OrderByDescending(index => built[index].Area))
            {
                var face = built[i];
                var candidatePatch = TinyAuthoredTriangle(face.Center);
                if (new[] { candidatePatch.a, candidatePatch.b, candidatePatch.c }.Any(p => TriangleDistanceSquared(p, face) > .005f * .005f)) continue;
                if (new[] { face.a, face.b, face.c }.Any(p => TriangleDistanceSquared(p, candidatePatch) <= VisibilityScene.RoomReach * VisibilityScene.RoomReach)) continue;
                foreach (var p in Places(new List<ProbeTriangle> { face }, settings))
                {
                    if (DistanceToSegmentSquared(p, face.a, face.b) <= clearanceSquared
                        || DistanceToSegmentSquared(p, face.b, face.c) <= clearanceSquared
                        || DistanceToSegmentSquared(p, face.c, face.a) <= clearanceSquared
                        || TriangleDistanceSquared(p, candidatePatch) <= clearanceSquared) continue;
                    bool anotherFaceNear = false;
                    for (int j = 0; j < built.Count; j++)
                        if (j != i && TriangleDistanceSquared(p, built[j]) <= clearanceSquared) { anotherFaceNear = true; break; }
                    if (anotherFaceNear) continue;
                    faceIndex = i;
                    targetFloor = p;
                    patch = candidatePatch;
                    return true;
                }
            }
            faceIndex = -1;
            targetFloor = default;
            patch = default;
            return false;
        }

        [Test]
        public void NativeFaceWithOnlyItsCentroidCoveredRetainsUncoveredViewpoints()
        {
            var scene = AddScene("PartlyCoveredFace");
            var floor = Box(scene, "Physical wide floor", Vector3.down * .25f, new Vector3(48f, .5f, 48f));
            var target = Target(scene, "Uncovered face target", Vector3.up);
            var settings = Settings(1.5f);
            settings.viewpointSpacing = .5f;
            var region = NativeBuildRegion(floor, target);
            var built = Build(scene, region);
            Assert.IsNotEmpty(built);
            Assert.IsTrue(TryPartlyCoveredNativeFace(built, settings, out int faceIndex, out var targetFloor, out var patch),
                "The physical 48 m floor must supply a native face with an uncovered interior farther than 2.25 m from its boundary and centroid patch.");
            var level = InstallAuthoredGraph(scene, patch);
            var face = built[faceIndex];
            Assert.Less(TriangleDistanceSquared(face.Center, level[0]), .01f * .01f, "The old centroid-only coverage check must call this face known.");
            foreach (var corner in new[] { face.a, face.b, face.c })
                Assert.Greater(TriangleDistanceSquared(corner, level[0]), VisibilityScene.RoomReach * VisibilityScene.RoomReach,
                    "The seed must cover only a small part of the native triangle.");
            MoveGeometryTarget(target, targetFloor);
            Assert.AreEqual(region, NativeBuildRegion(floor, target));

            var disabled = settings.Clone();
            disabled.walkIntoRooms = false;
            AssertState(Capture(disabled, graph: true), disabled, target, VisibilityState.Hidden);
            var extended = Capture(settings, graph: true);
            Assert.IsTrue(extended.ground.Any(p => (p - targetFloor).sqrMagnitude < .02f * .02f),
                "An uncovered point strictly inside the partially covered face must survive the real extension build.");
            AssertState(extended, settings, target, VisibilityState.Visible);

            // Negative control for the precise regression: retain the authored patch and every native face except the
            // one a centroid-only coverage check would drop. Merely checking that some extension was added misses this.
            var withoutFace = built.Where((_, index) => index != faceIndex).ToList();
            withoutFace.AddRange(level);
            var keptGround = extended.ground;
            try
            {
                extended.ground = Places(withoutFace, settings);
                AssertState(extended, settings, target, VisibilityState.Hidden);
            }
            finally { extended.ground = keptGround; }
        }
    }
}
#endif
