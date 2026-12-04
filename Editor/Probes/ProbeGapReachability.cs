using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    // A gap matters at a place the player reaches, or at an actual spatial-probe user. A horizontal collider alone says
    // neither: it may be a roof or a table. Captured once per measurement, independently for each loaded scene; read-only.
    internal sealed class ProbeGapReachability
    {
        public const float MaxHeight = 2.6f;
        private const float RayLift = .05f;
        private const float FloorTolerance = .05f;
        private const float NavMeshFloorTolerance = .15f;
        private const float UserReach = .5f;

        private readonly PhysicsScene _physics;
        private readonly ProbeSceneRules _rules;
        private readonly ProbeOutdoorSettings _settings;
        private readonly HashSet<Collider> _colliders;
        private readonly HashSet<Collider> _blockers;
        private readonly ProbeGeometryIndex _geometry;
        private readonly ProbeBox _region;
        private readonly IReadOnlyList<ProbeTriangle> _navMesh;
        private readonly ProbeOutdoorOptimizer.SpatialSet _users;
        private readonly List<Bounds> _rooms;
        private readonly Dictionary<int, ProbeOutdoorSurface> _roomSurfaces = new Dictionary<int, ProbeOutdoorSurface>();
        private readonly ProbeOutdoorSettings _roomSettings;
        private ProbeOutdoorSurface _surface;
        private RaycastHit[] _hits = new RaycastHit[16];
        private Collider[] _overlaps = new Collider[16];

        private ProbeGapReachability(Scene scene, ProbeSceneRules rules, ProbeOutdoorSettings settings,
            HashSet<Collider> colliders, Bounds region, IReadOnlyList<ProbeTriangle> navMesh)
        {
            _physics = scene.GetPhysicsScene();
            _rules = rules;
            _settings = settings.Copy();
            // Placement's one-metre seed tolerance may match a NavMesh floor to a table over it. Here the physical support
            // must be the same floor. Connected steps beyond the NavMesh are still reached by the existing surface flood.
            _settings.NavMeshReach = Mathf.Min(_settings.NavMeshReach, NavMeshFloorTolerance);
            _colliders = colliders;
            _navMesh = navMesh;
            _blockers = new HashSet<Collider>(colliders);
            var worlds = new List<(Scene scene, ProbeSceneRules rules)> { (scene, rules) };
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var other = SceneManager.GetSceneAt(i);
                if (other == scene || !other.isLoaded || other.GetPhysicsScene() != _physics)
                    continue;
                var otherRules = rules.WithAreas(ProbeAreaSet.Load(other.path).Resolve(other));
                worlds.Add((other, otherRules));
                var reference = ProbeSceneCapture.ReferenceRoot(other, otherRules);
                foreach (var collider in other.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Collider>(false)))
                {
                    if (!ProbeColliderCapture.StopsPlayer(collider, reference, otherRules.playerLayer) || otherRules.IsIgnored(collider.transform))
                        continue;
                    _blockers.Add(collider);
                    region.Encapsulate(collider.bounds);
                }
            }
            _region = new ProbeBox(region.min, region.max);
            var triangles = new List<ProbeTriangle>();
            foreach (var world in worlds)
                triangles.AddRange(ProbeColliderCapture.Capture(world.scene, region, ProbeSceneCapture.ReferenceRoot(world.scene, world.rules),
                    world.rules.playerLayer, world.rules.Areas, _blockers.Contains).Triangles);
            _geometry = new ProbeGeometryIndex(triangles.ToArray(), CancellationToken.None);
            _users = new ProbeOutdoorOptimizer.SpatialSet(ProbeRun.ProbeUsers(scene,
                new ProbeBox(Vector3.negativeInfinity, Vector3.positiveInfinity), rules).Select(user => user.point), UserReach);
            _rooms = ProbeSceneCapture.ZoneBoxes(scene, rules).Select(room => room.bounds).ToList();
            if (rules.Areas != null)
                _rooms.AddRange(rules.Areas.RoomBoxes);
            // Interiors allow the prone pose and are calculated independently of the street's NavMesh. Requiring outdoor
            // standing height here would hide useful gaps in crawl spaces and in rooms absent from a bots' NavMesh.
            var pose = ProbeSpaceSettings.Prone();
            _roomSettings = _settings.Copy();
            _roomSettings.PoseHeight = pose.PoseHeight;
            _roomSettings.AgentRadius = pose.PoseRadius;
            _roomSettings.StepHeight = pose.StepHeight;
            // A room without navigation starts from its main floor, not every disconnected furniture top large enough
            // to be a share of it. Named rooms remain independent, so a small room is not compared to the whole street.
            _roomSettings.GroundShare = 1f;
        }

        // navMesh is the scene's authored walking surface, including A* projects. Supplying triangles also lets physical
        // tests compare a real, temporarily built NavMesh with the no-NavMesh fallback. Without authored navigation, use
        // placement's temporary build / KeepGround policy; an explicit empty list requests its walking-only fallback.
        public static ProbeGapReachability Capture(Scene scene, ProbeSceneRules rules, ProbeOutdoorSettings settings = null,
            IReadOnlyList<ProbeTriangle> navMesh = null)
        {
            Physics.SyncTransforms();
            settings ??= new ProbeOutdoorSettings();
            var reference = ProbeSceneCapture.ReferenceRoot(scene, rules);
            var colliders = new HashSet<Collider>(scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Collider>(false))
                .Where(collider => ProbeColliderCapture.StopsPlayer(collider, reference, rules.playerLayer) && !rules.IsIgnored(collider.transform)));
            // Use the whole scene's physical ground, not only the baked probes' box: otherwise probes over a roof could
            // make that roof the largest walkable piece in a region which contains none of the ground around it.
            var region = colliders.Count > 0 ? colliders.First().bounds : new Bounds(Vector3.zero, Vector3.zero);
            foreach (var collider in colliders)
                region.Encapsulate(collider.bounds);
            region.max += Vector3.up * (MaxHeight + settings.PoseHeight);
            if (navMesh == null)
            {
                navMesh = ProbeNavMeshCapture.CaptureLevel(scene, out _);
                if (navMesh.Count == 0 && settings.BuildNavMesh && ProbeNavMeshCapture.Available)
                    navMesh = ProbeNavMeshCapture.KeepGround(ProbeNavMeshCapture.Build(scene, region, rules,
                        ProbeNavMeshCapture.AgentFor(settings), colliders.Contains), settings.GroundShare, out _, settings.MaxRaisedFloor);
            }
            return new ProbeGapReachability(scene, rules, settings, colliders, region, navMesh);
        }

        public bool Reached(Vector3 at)
        {
            if (_rules.Areas != null && _rules.Areas.InExcludedBox(at))
                return false;
            // Network doors, panes, anchors and proxy-volume samples can need probes inside their own colliders or far
            // from any floor. This is deliberately local to actual users, not every point inside a renderer's bounds.
            if (_users.Near(at))
                return true;
            if (_colliders.Count == 0 || Touches(at) || !Ray(at + Vector3.up * RayLift, Vector3.down, MaxHeight + RayLift, out var floor))
                return false;
            // A neighbouring additive scene can block this one, but cannot lend it a floor or navigation. The caller
            // evaluates that other scene independently with its own rooms, areas and spatial-probe users.
            if (!_colliders.Contains(floor.collider))
                return false;
            float height = at.y - floor.point.y;
            if (height < 0f || height > MaxHeight || floor.normal.y < Mathf.Cos(_settings.MaxSlope * Mathf.Deg2Rad) - 1e-4f)
                return false;
            if (_rules.Areas != null && _rules.Areas.InExcludedBox(floor.point + Vector3.up * .01f))
                return false;

            int room = RoomAt(floor.point + Vector3.up * .1f);
            var settings = room >= 0 ? _roomSettings : _settings;
            if (!BodyFits(floor, settings))
                return false;
            return OnReachedFloor(Surface(room), floor.point);
        }

        private int RoomAt(Vector3 point)
        {
            for (int i = 0; i < _rooms.Count; i++)
                if (_rooms[i].Contains(point))
                    return i;
            return -1;
        }

        private ProbeOutdoorSurface Surface(int room)
        {
            if (room < 0)
                return _surface ??= Build(_region, _navMesh, _settings);
            if (!_roomSurfaces.TryGetValue(room, out var surface))
            {
                var bounds = _rooms[room];
                // Include the neighbouring column at a doorway. Each room keeps its own floor connectivity, as in the
                // interior run; an unrelated street or a larger room must not remove this room's ground by area share.
                bounds.Expand(new Vector3(_settings.ColumnSize * 2f, 0f, _settings.ColumnSize * 2f));
                var region = new ProbeBox(bounds.min, bounds.max);
                var navigation = _navMesh.Where(triangle => triangle.Bounds.Intersects(region)).ToList();
                surface = Build(region, navigation, _roomSettings);
                _roomSurfaces.Add(room, surface);
            }
            return surface;
        }

        private ProbeOutdoorSurface Build(ProbeBox region, IReadOnlyList<ProbeTriangle> navMesh, ProbeOutdoorSettings settings) =>
            ProbeOutdoorSurface.Build(_geometry, region, navMesh, null, settings, CancellationToken.None);

        private static bool OnReachedFloor(ProbeOutdoorSurface surface, Vector3 floor)
        {
            int column = surface.ColumnAt(floor);
            if (column < 0)
                return false;
            var offset = floor - surface.ColumnCenter(column);
            for (int i = surface.Start[column]; i < surface.Start[column + 1]; i++)
            {
                var span = surface.Spans[i];
                if (!span.reachable)
                    continue;
                // Compare the physical support, not the midpoint, to the floor in this column. Project the plane to the
                // query's XZ so a ramp is not rejected just because the grid ray hit it a quarter-metre to the side.
                float y = span.floor - (span.normal.x * offset.x + span.normal.z * offset.z) / span.normal.y;
                if (Mathf.Abs(y - floor.y) <= FloorTolerance)
                    return true;
            }
            return false;
        }

        private bool Ray(Vector3 origin, Vector3 direction, float distance, out RaycastHit nearest)
        {
            int count;
            while ((count = _physics.Raycast(origin, direction, _hits, distance, Physics.AllLayers, QueryTriggerInteraction.Ignore)) == _hits.Length)
                Array.Resize(ref _hits, _hits.Length * 2);
            nearest = default;
            bool found = false;
            for (int i = 0; i < count; i++)
            {
                var hit = _hits[i];
                // Shared additive worlds contribute blockers, while local physics worlds stay isolated. The membership
                // set excludes tooling, triggers, Exclude objects and non-player layers, exactly as capture did.
                if (!_blockers.Contains(hit.collider) || found && hit.distance >= nearest.distance)
                    continue;
                nearest = hit;
                found = true;
            }
            return found;
        }

        private bool Touches(Vector3 point)
        {
            int count;
            while ((count = _physics.OverlapSphere(point, ProbeRun.ClearanceRadius, _overlaps, Physics.AllLayers, QueryTriggerInteraction.Ignore)) == _overlaps.Length)
                Array.Resize(ref _overlaps, _overlaps.Length * 2);
            return HasCollider(count);
        }

        private bool BodyFits(RaycastHit floor, ProbeOutdoorSettings settings)
        {
            float radius = Mathf.Min(settings.AgentRadius, settings.PoseHeight * .5f);
            // The bottom sphere touches a slope away from the centre ray. Lift its centre by r / normal.y so an otherwise
            // walkable ramp is not rejected by the capsule's own downhill contact with its support.
            float lift = radius / floor.normal.y - radius + .01f;
            var low = floor.point + Vector3.up * (radius + lift);
            var high = floor.point + Vector3.up * (settings.PoseHeight - radius + lift);
            int count;
            while ((count = _physics.OverlapCapsule(low, high, radius, _overlaps, Physics.AllLayers, QueryTriggerInteraction.Ignore)) == _overlaps.Length)
                Array.Resize(ref _overlaps, _overlaps.Length * 2);
            return !HasCollider(count);
        }

        private bool HasCollider(int count)
        {
            for (int i = 0; i < count; i++)
                if (_blockers.Contains(_overlaps[i]))
                    return true;
            return false;
        }
    }
}
