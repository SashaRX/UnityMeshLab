using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static partial class ProbeStructurePlacement
    {
        // The raster loop only discovers a ceiling drop. Its next edge may still belong to the same column, and its
        // midpoint drifts along a diagonal wall as the grid's phase changes. Read the real cover at the wall's offset,
        // instead: bracket its edge along that wall, and stand just inside it, at the height available at that exact XY.
        private static bool ByCover(ProbeAirField air, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings,
            ProbeStructurePlacementSettings structure, Turning corner, int layer, ref Vector3 position, out float ceiling)
        {
            ceiling = 0f;
            if (geometry == null || structure.WallOffset <= 0f)
                return false;
            var under = air.Surface.Spans[air.Cells[corner.covered].span];
            var outside = air.Surface.Spans[air.Cells[corner.open].span];
            var covered = air.Centers[corner.covered];
            var open = air.Centers[corner.open];
            covered.y = open.y = under.floor + settings.LowHeight;
            var inward = corner.vertex.inward;
            // The wall's direction in the plan: the inward normal turned a quarter turn about the vertical, (y, 0, -x).
            var along = Vector3.Cross(Vector3.up, new Vector3(inward.x, 0f, inward.y)).normalized;
            float direction = Vector3.Dot(covered - open, along);
            if (Mathf.Abs(direction) < 1e-4f)
                return false;
            if (direction < 0f)
                along = -along;

            // Both endpoints use one line at the real wall's offset. Projecting each column independently can put them
            // on different lines at a wall's free end, so their bisection would move across the wall as well as along it.
            var wall = ByWalls(air, geometry, (settings.MinClearance, structure.WallOffset, 0f), covered, covered, corner.vertex, under.floor);
            var middle = (covered + open) * .5f;
            var anchor = wall + along * Vector3.Dot(middle - wall, along);
            float reach = air.CellSize * 1.5f;
            var first = anchor + along * reach;
            var last = anchor - along * reach;
            // A height between the two sampled ceilings distinguishes this cover from the higher room ceiling. It is
            // not a leak tolerance and does not depend on the slab's thickness or on a particular stair angle.
            float cut = (under.ceiling + outside.ceiling) * .5f;
            if (!CoverEdge(geometry, first, last, cut, structure.WallOffset, out var mouth, out ceiling))
                return false;
            mouth.y = Mathf.Min(under.floor + air.LayerHeight(layer), ceiling - settings.MinClearance);
            if (mouth.y < under.floor + settings.LowHeight - 1e-4f
                || (new Vector2(mouth.x - position.x, mouth.z - position.z)).sqrMagnitude > 4f * air.CellSize * air.CellSize
                || !geometry.IsFree(mouth, settings.MinClearance))
                return false;
            position = mouth;
            return true;
        }

        // A short horizontal segment from covered to open air, read upwards below `cut`. Bisection locates the physical
        // edge to a millimetre, irrespective of the sampling phase. The returned point is `inset` into the cover, and
        // its ceiling is measured again there: the floor above may overlap another slab or have a different underside.
        // This pure geometry helper is also exercised without scene capture; Unity tetrahedralization is tested apart.
        internal static bool CoverEdge(ProbeGeometryIndex geometry, Vector3 covered, Vector3 open, float cut, float inset,
            out Vector3 point, out float ceiling)
        {
            point = default;
            ceiling = 0f;
            if (geometry == null || inset <= 0f || Mathf.Abs(covered.y - open.y) > 1e-4f || cut <= covered.y)
                return false;
            var delta = covered - open;
            if (delta.sqrMagnitude < 1e-6f || !Below(covered, out _) || Below(open, out _))
                return false;
            var into = delta.normalized;
            for (int i = 0; i < 12 && (covered - open).sqrMagnitude > 1e-6f; i++)
            {
                var middle = (covered + open) * .5f;
                if (Below(middle, out _))
                    covered = middle;
                else
                    open = middle;
            }
            point = covered + into * inset;
            if (!Below(point, out var hit))
                return false;
            ceiling = hit.point.y;
            return true;

            bool Below(Vector3 at, out ProbeSurfaceHit hit) => geometry.Ray(at, Vector3.up, cut - at.y, out hit);
        }
    }
}
