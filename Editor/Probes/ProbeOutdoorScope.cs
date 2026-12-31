using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    // The scene or its areas give a calculation nothing to work on: the message tells the user what to change. No fault of the
    // code, so it is logged by its message alone.
    internal sealed class ProbeSceneException : InvalidOperationException
    {
        public ProbeSceneException(string message) : base(message) { }
    }

    // What an open-space calculation takes from a scene's hierarchy, by the project's scene rules: the region (the box around
    // the colliders that stop the player and are filed under no room (open ground named as a zone is no room), or around the colliders of the objects asked for) and
    // the rooms in it, which are left to the interior calculation. Main thread; the scene is not changed.
    internal sealed class ProbeOutdoorScope
    {
        public Bounds Region;
        // The boxes of the rooms the open space gives no probes in (a found room's turned along its walls).
        public List<ProbeTurnedBox> Interiors = new List<ProbeTurnedBox>();
        public List<string> InteriorNames = new List<string>();
        // The Exclude areas' boxes among the interiors: never opened as open space.
        public List<ProbeTurnedBox> Excluded = new List<ProbeTurnedBox>();
        // Explicit volume membership also constrains probes beyond the clipped region (the envelope).
        public List<ProbeTurnedBox> Volume = new List<ProbeTurnedBox>();
        // Where the region came from, in words.
        public string From;
        public int Colliders;

        // within: the objects whose colliders make the region (a selection); none: the streets of the scene's areas (their
        // objects' colliders and the colliders in their boxes) when it has any, else every collider outside the rooms. A room
        // asked for by name, or by an object under it, is open space: its box keeps no probes out. The boxes of room and
        // excluded areas keep probes out like rooms.
        // level: the level's own NavMesh (ProbeNavMeshCapture.CaptureLevel), with where it was read from. When it has triangles and
        // nothing is asked for, the open space is the NavMesh less the rooms: the region is its box, the street areas are not
        // needed (room and excluded areas still keep probes out).
        public static ProbeOutdoorScope Read(Scene scene, ProbeSceneRules rules, IReadOnlyList<Transform> within, ProbeOutdoorSettings settings,
            IReadOnlyList<ProbeTriangle> level = null, string levelSource = null)
        {
            ProbeOutdoorScope scope = null;
            ProbeHierarchyWalk.Drain(ReadSteps(scene, rules, within, settings, (level, levelSource), null, read => scope = read));
            return scope;
        }

        // The colliders, or the level's triangles, looked at between two questions of the time.
        private const int TrianglesPerLook = 4096;

        // Read in steps: a step is yielded whenever due says so (null: never), an object destroyed between two steps is passed
        // over; take gets the scope at the end.
        internal static IEnumerator<float> ReadSteps(Scene scene, ProbeSceneRules rules, IReadOnlyList<Transform> within, ProbeOutdoorSettings settings,
            (IReadOnlyList<ProbeTriangle> triangles, string source) level, Func<bool> due, Action<ProbeOutdoorScope> take)
        {
            var asked = (within ?? Array.Empty<Transform>()).Where(transform => transform != null && transform.gameObject.scene == scene).ToList();
            string askedNames = $"{string.Join(", ", asked.Take(4).Select(transform => transform.name))}{(asked.Count > 4 ? ", …" : "")}";
            var excluded = ProbeSceneCapture.ReferenceRoot(scene, rules);
            var areas = rules.Areas;
            // The level's NavMesh gives the region by itself: which colliders lie under no room is not asked then.
            bool fromLevel = asked.Count == 0 && level.triangles != null && level.triangles.Count > 0;
            bool streets = !fromLevel && asked.Count == 0 && areas != null && areas.HasStreets && areas.StreetsMakeRegion;
            Bounds outside = default, everywhere = default;
            int outsideCount = 0, everywhereCount = 0, streetsExcluded = 0;
            var colliders = new List<Collider>();
            using (var walk = ProbeHierarchyWalk.Components(scene.GetRootGameObjects(), false, colliders, due))
                while (walk.MoveNext())
                    yield return .3f * walk.Current;
            for (int i = 0; i < colliders.Count; i++)
            {
                if (due != null && due())
                    yield return .3f + .3f * i / colliders.Count;
                var collider = colliders[i];
                if (collider == null || !ProbeColliderCapture.StopsPlayer(collider, excluded, rules.playerLayer))
                    continue;
                if (areas != null && areas.IsExcluded(collider.transform))
                {
                    // A street takes a collider by its objects or by its boxes: either way the exclusion took it.
                    if (streets && (areas.InStreet(collider.transform) || areas.InStreetBox(collider.bounds)))
                        streetsExcluded++;
                    continue;
                }
                var transform = collider.transform;
                Add(ref everywhere, ref everywhereCount, collider.bounds);
                if (fromLevel)
                    continue;
                bool taken = asked.Count > 0 ? asked.Any(parent => parent != null && transform.IsChildOf(parent))
                    : streets ? areas.InStreet(transform) || areas.InStreetBox(collider.bounds)
                    : rules.ZoneOf(transform) == null || areas != null && areas.OpenRooms.Contains(rules.ZoneRootOf(transform));
                if (taken)
                    Add(ref outside, ref outsideCount, collider.bounds);
            }

            var scope = new ProbeOutdoorScope();
            if (fromLevel)
            {
                outside = new Bounds(level.triangles[0].Bounds.min, Vector3.zero);
                for (int i = 0; i < level.triangles.Count; i++)
                {
                    if (i % TrianglesPerLook == 0 && due != null && due())
                        yield return .6f;
                    outside.Encapsulate(level.triangles[i].Bounds.min);
                    outside.Encapsulate(level.triangles[i].Bounds.max);
                }
                outsideCount = everywhereCount;
                scope.From = $"the level's NavMesh ({level.source}, {level.triangles.Count} triangles) less the rooms";
            }
            else if (asked.Count > 0)
            {
                if (outsideCount == 0)
                    throw new ProbeSceneException("The selected objects have no collider that stops the player: there is no ground to stand on.");
                scope.From = $"the colliders of the selected objects ({askedNames})";
            }
            else if (streets)
            {
                if (outsideCount == 0)
                    throw new ProbeSceneException(streetsExcluded > 0
                        ? $"The street areas have no collider left: an Exclude area also takes their objects ({streetsExcluded} colliders), and Exclude wins. Take the street's objects out of the Exclude area."
                        : "The street areas have no collider that stops the player: there is no ground to stand on.");
                scope.From = "the colliders of the street areas";
            }
            else if (outsideCount > 0)
                scope.From = "every collider that stops the player and is under no room";
            else if (everywhereCount > 0)
            {
                // A scene with everything filed under rooms: the region is the scene, and the rooms' boxes still keep probes out.
                outside = everywhere;
                outsideCount = everywhereCount;
                scope.From = "every collider that stops the player (all of them are under rooms)";
            }
            else
                throw new ProbeSceneException("The scene has no collider that stops the player: there is no ground to stand on.");

            scope.Colliders = outsideCount;
            // Room over the top collider for the high probes and for what hangs over them.
            outside.max += Vector3.up * (settings.HighHeight + settings.PoseHeight);
            // The calculation's volume: the open space ends at its sides, and what of the region lies outside it is closed.
            List<Bounds> beyond = null;
            if (areas != null && areas.HasVolume)
            {
                if (!areas.Clip(ref outside))
                    throw new ProbeSceneException(areas.VolumeProblem
                        ?? "The calculation's volume holds none of the open space: move or size its box in the Areas step.");
                beyond = ProbeAreaScope.Outside(outside, areas.VolumeBoxes.Select(box => box.Bounds).ToList());
                scope.Volume.AddRange(areas.VolumeBoxes);
                scope.From += ", within the calculation's volume";
            }
            scope.Region = outside;

            // By the zone's object, not its name: two buildings may each hold a zone of one name.
            var open = new HashSet<Transform>(asked.Where(transform => transform != null).Select(transform => rules.ZoneRootOf(transform)).Where(zone => zone != null));
            // The rooms this calculation leaves to the open space.
            if (areas != null)
                open.UnionWith(areas.OpenRooms);
            List<(Transform zone, Bounds bounds)> zones = null;
            using (var boxes = ProbeSceneCapture.ZoneBoxesSteps(scene, rules, read => zones = read, withinVolume: false))
                while (boxes.MoveNext())
                    if (due != null && due())
                        yield return .6f + .4f * boxes.Current;
            foreach (var (zone, bounds) in zones.OrderBy(zone => zone.zone.name, StringComparer.Ordinal))
            {
                bool outsideVolume = areas != null && !areas.InVolume(bounds.center);
                if ((!outsideVolume && open.Contains(zone)) || !bounds.Intersects(outside))
                    continue;
                scope.Interiors.Add(bounds);
                scope.InteriorNames.Add(zone.name);
                if (outsideVolume)
                    scope.Excluded.Add(bounds);
            }
            if (areas != null)
            {
                foreach (var (box, name) in areas.RoomBoxes.Select(box => (box, "a room area's box")).Concat(areas.ExcludedBoxes.Select(box => (box, "an excluded box"))))
                {
                    if (!box.Intersects(outside))
                        continue;
                    scope.Interiors.Add(box);
                    scope.InteriorNames.Add(name);
                    if (name == "an excluded box")
                        scope.Excluded.Add(box);
                }
            }
            if (beyond != null)
            {
                foreach (var box in beyond)
                {
                    scope.Interiors.Add(box);
                    scope.InteriorNames.Add("outside the calculation's volume");
                    scope.Excluded.Add(box);
                }
            }
            take(scope);
        }

        private static void Add(ref Bounds bounds, ref int count, Bounds added)
        {
            if (count++ == 0) bounds = added;
            else bounds.Encapsulate(added);
        }
    }
}
