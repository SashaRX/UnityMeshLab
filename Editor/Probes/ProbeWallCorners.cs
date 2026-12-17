using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // The corners of walls that stand aslant to the world's axes. ProbeOutdoorPlacement.Corners reads a corner from the
    // columns of the ground (open on two sides, closed on the diagonal): a building turned off the axes has steps there and
    // no corner (Level_Plan, 2026-12-17: 56 wall corners over the whole open space, none in a garage turned 20 degrees).
    // Here the walls' outline is read as a polygon, as the shadow's is (ProbeShadowEdges.Outline): the open places with a
    // wall beside them, each at the point of the wall a ray meets, chained along the wall and straightened; a vertex where
    // the outline turns CornerTurn or more, with a face of MinCornerFace on both sides, is a corner. Its place is
    // CornerOffset off both faces, on the open side. Pure data, safe on a worker; the rays go through ProbeGeometryIndex.
    internal static class ProbeWallCorners
    {
        // Along one wall two neighbours look at it the same way; round a corner of it a quarter turn apart. Across a
        // passage two columns wide they look apart (-1) and are no neighbours.
        private const float Together = -.5f;
        // The wall's line is read this many places of the chain either side of a vertex.
        private const int FaceStep = 2;

        private static readonly (int dx, int dz)[] Sides = { (1, 0), (-1, 0), (0, 1), (0, -1) };

        // The corners' places with their reasons, less those in `taken` (the places the columns' corners have).
        public static List<(int span, string reason)> Corners(ProbeOutdoorSurface surface, int[] columnOf, ProbeGeometryIndex geometry,
            ProbeOutdoorSettings settings, ProbeSourceFilter walls, HashSet<int> taken, CancellationToken cancel)
        {
            var places = new List<(int span, string reason)>();
            if (geometry == null)
                return places;
            var faces = Faces(surface, columnOf, geometry, settings, walls, cancel);
            // The points stand on the walls themselves: only the rays' noise and a wall's relief are straightened away.
            float tolerance = Mathf.Max(.25f, surface.ColumnSize * .5f);
            foreach (var polygon in ProbeShadowEdges.Outline(surface, columnOf, settings, faces, tolerance, Together))
            {
                cancel.ThrowIfCancellationRequested();
                for (int k = 0; k < polygon.vertices.Count; k++)
                    if (Corner(surface, settings, faces, polygon, k, out int open, out bool outer) && taken.Add(open))
                        places.Add((open, outer ? ProbeOutdoorPlacement.OuterCornerPrefix + ", at the turn of a wall aslant" : ProbeOutdoorPlacement.InnerCornerPrefix + " aslant"));
            }
            return places;
        }

        // Whether a vertex of a polygon is a corner, with the open place its probes stand over and whether it juts out.
        private static bool Corner(ProbeOutdoorSurface surface, ProbeOutdoorSettings settings, List<ProbeShadowEdges.Crossing> faces,
            ProbeShadowEdges.Polygon polygon, int k, out int open, out bool outer)
        {
            open = -1;
            outer = false;
            int last = polygon.vertices.Count - 1;
            // An open chain's ends are where the wall goes out of sight, and a closed one's last vertex is its first again.
            if (k == last || (k == 0 && (!polygon.closed || last < 2)))
                return false;
            int before = polygon.vertices[k == 0 ? last - 1 : k - 1], after = polygon.vertices[k + 1], here = polygon.vertices[k];
            var vertex = faces[polygon.chain[here]];
            float face = settings.MinCornerFace * settings.MinCornerFace;
            if (vertex.turn < ProbeShadowEdges.CornerTurn || Flat(faces[polygon.chain[before]].edge, vertex.edge) < face
                || Flat(faces[polygon.chain[after]].edge, vertex.edge) < face)
                return false;
            // Into the walls of the two faces, read a little off the vertex (at it the ray may have met either).
            var into = faces[polygon.chain[Step(polygon, here, -FaceStep)]].normal + faces[polygon.chain[Step(polygon, here, FaceStep)]].normal;
            if (into.sqrMagnitude < 1e-4f)
                return false;
            into.Normalize();
            var middle = (faces[polygon.chain[before]].edge + faces[polygon.chain[after]].edge) * .5f - vertex.edge;
            // The stretch between the neighbours runs through the wall at a corner that juts out, over the open ground at one that goes in.
            outer = Vector3.Dot(middle, into) > 0f;
            int column = surface.ColumnAt(vertex.edge - into * (settings.CornerOffset * 1.4142f));
            open = column < 0 ? -1 : surface.OpenAtLevel(column, surface.Spans[vertex.lit].floor, settings.LevelGap);
            return open >= 0;
        }

        // A place of the chain `by` places from one, within the chain (round a closed one).
        private static int Step(ProbeShadowEdges.Polygon polygon, int from, int by)
        {
            int count = polygon.chain.Count;
            if (!polygon.closed)
                return Mathf.Clamp(from + by, 0, count - 1);
            // A closed chain ends with its first place again.
            int ring = count - 1;
            return ((from + by) % ring + ring) % ring;
        }

        // The open places beside a wall, each once: where the wall is met from it at the places' height, within two
        // columns, towards a neighbouring column with no open place of its level, and the direction into the wall there.
        private static List<ProbeShadowEdges.Crossing> Faces(ProbeOutdoorSurface surface, int[] columnOf, ProbeGeometryIndex geometry,
            ProbeOutdoorSettings settings, ProbeSourceFilter walls, CancellationToken cancel)
        {
            var faces = new List<ProbeShadowEdges.Crossing>();
            for (int span = 0; span < surface.Spans.Length; span++)
            {
                if ((span & 0xFFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                if (!ProbeOutdoorSurface.Open(surface.Spans[span]))
                    continue;
                int column = columnOf[span], x = column % surface.SizeX, z = column / surface.SizeX;
                float floor = surface.Spans[span].floor;
                var from = surface.ColumnCenter(column) + Vector3.up * (floor + settings.MeasureHeight);
                foreach (var (dx, dz) in Sides)
                {
                    int cx = x + dx, cz = z + dz;
                    if (cx < 0 || cz < 0 || cx >= surface.SizeX || cz >= surface.SizeZ
                        || surface.OpenAtLevel(cz * surface.SizeX + cx, floor, settings.LevelGap) >= 0
                        || !geometry.Ray(from, new Vector3(dx, 0f, dz), surface.ColumnSize * 2f, out var hit, walls))
                        continue;
                    var into = new Vector3(-hit.normal.x, 0f, -hit.normal.z);
                    // A wall seen from behind, or a face that lies flat: the ray's own direction.
                    if (into.sqrMagnitude < 1e-4f || Vector3.Dot(into, new Vector3(dx, 0f, dz)) <= 0f)
                        into = new Vector3(dx, 0f, dz);
                    faces.Add(new ProbeShadowEdges.Crossing { lit = span, shaded = span, edge = new Vector3(hit.point.x, floor, hit.point.z), normal = into.normalized });
                    break;
                }
            }
            return faces;
        }

        private static float Flat(Vector3 a, Vector3 b) => (a.x - b.x) * (a.x - b.x) + (a.z - b.z) * (a.z - b.z);
    }
}
