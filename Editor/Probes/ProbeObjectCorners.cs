using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // The corners of what stands on the open ground and is no wall: a van, a container, a stall, a stack of crates.
    // ProbeOutdoorPlacement.Corners and ProbeWallCorners read the corners of walls alone (the shell), so a thing the size
    // of a room that the scene files as a prop had no probe of its own on the open ground: the light turns round it as it
    // does round a building, and what stood there was what the check added after a place failed (Level_Plan, 2026-12-17:
    // "probes only at important places": the corners of objects, top and bottom).
    // An object's corner is a corner of its box in its own axes (ProbeGeometrySource.groupCenter / groupRotation /
    // groupExtents), so a van parked aslant has its four as one along the axes has. The place is the open ground
    // ObjectCornerOffset off both faces, at the level the object stands on; the pair over it is the low probe at the foot
    // of the corner and the high one at the height of its top or over the player's head. Pure data, safe on a worker.
    internal static class ProbeObjectCorners
    {
        internal const string Prefix = "Corner of an object";

        private static readonly (int x, int z)[] Signs = { (-1, -1), (1, -1), (1, 1), (-1, 1) };

        // The corners' places with their reasons, less those in `taken` (the places the walls' corners have); each place
        // given is added to `taken`, so the caller's next source of corners leaves it alone (the set is the caller's own).
        // walls: the sources that are walls (their corners are read from the walls); null: none is.
        // geometry: what the corner must be made of (null: the box is taken at its word).
        public static List<(int span, string reason)> Corners(ProbeOutdoorSurface surface, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources,
            ProbeOutdoorSettings settings, Func<int, bool> walls, HashSet<int> taken, CancellationToken cancel)
        {
            var places = new List<(int span, string reason)>();
            if (sources == null)
                return places;
            var seen = new HashSet<(string group, Vector3 center, Vector3 extents, Quaternion rotation)>();
            for (int index = 0; index < sources.Count; index++)
            {
                if ((index & 0xFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                var source = sources[index];
                if ((walls != null && walls(index)) || !Stands(source, settings) || !seen.Add((source.group, source.groupCenter, source.groupExtents, source.groupRotation)))
                    continue;
                float foot = source.groupCenter.y - source.groupExtents.y;
                foreach (var (x, z) in Signs)
                {
                    var corner = source.groupCenter + source.groupRotation * new Vector3(x * source.groupExtents.x, 0f, z * source.groupExtents.z);
                    var away = source.groupRotation * new Vector3(x, 0f, z);
                    away.y = 0f;
                    if (away.sqrMagnitude < 1e-6f)
                        continue;
                    away.Normalize();
                    float reach = settings.ObjectCornerOffset * 1.4142f;
                    var place = corner + away * reach;
                    int column = surface.ColumnAt(place);
                    int open = column < 0 ? -1 : surface.OpenAtLevel(column, foot, settings.ObjectFootGap);
                    if (open >= 0 && ProbeOutdoorSurface.Open(surface.Spans[open]) && Solid(geometry, Own(sources, index), place, away, reach, foot, settings) && taken.Add(open))
                        places.Add((open, Prefix + ": " + Name(source)));
                }
            }
            return places;
        }

        // A thing that stands in the baked light and is large enough for the light to turn round it: static, opaque, no
        // leaf that opens; at least ObjectMinSide across its narrow side and ObjectMinHeight tall, and no wider than
        // ObjectMaxSide (a level's pipes or fences as one prefab are no one thing).
        internal static bool Stands(ProbeGeometrySource source, ProbeOutdoorSettings settings)
        {
            if (source == null || source.moves || source.opens || source.transparent || source.kind == ProbeGeometryClass.Glass || !source.castsShadows)
                return false;
            var extents = source.groupExtents;
            return 2f * Mathf.Min(extents.x, extents.z) >= settings.ObjectMinSide && 2f * extents.y >= settings.ObjectMinHeight
                && 2f * Mathf.Max(extents.x, extents.z) <= settings.ObjectMaxSide;
        }

        // Whether the box's corner is the object's: a tree's box has air at its corners, a round tank's too. Looked at from the
        // place towards the corner at the low probe's height, the object is met no deeper than ObjectCornerDepth past the
        // box's corner.
        // Only the object's own surfaces answer: a neighbour standing in the tree's empty corner is not the tree.
        private static bool Solid(ProbeGeometryIndex geometry, Func<int, bool> own, Vector3 place, Vector3 away, float reach, float foot, ProbeOutdoorSettings settings)
        {
            if (geometry == null)
                return true;
            var from = new Vector3(place.x, foot + settings.LowHeight, place.z);
            return geometry.Ray(from, -away, reach + settings.ObjectCornerDepth, out _, own);
        }

        // The sources of one object: those of its group, or the source alone where it has none.
        private static Func<int, bool> Own(IReadOnlyList<ProbeGeometrySource> sources, int index)
        {
            var source = sources[index];
            if (source.group == null)
                return other => other == index;
            // Two objects of one name stand apart: the group's box tells them.
            return other => other >= 0 && other < sources.Count && sources[other] != null && sources[other].group == source.group
                && sources[other].groupCenter == source.groupCenter && sources[other].groupExtents == source.groupExtents
                && sources[other].groupRotation == source.groupRotation;
        }

        private static string Name(ProbeGeometrySource source)
        {
            string path = source.group ?? source.path ?? "";
            int slash = path.LastIndexOf('/');
            return slash >= 0 ? path.Substring(slash + 1) : path;
        }
    }
}
