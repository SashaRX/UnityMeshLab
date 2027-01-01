// ProbeSurround.cs — the probes of a whole level that a room's tetrahedra can have for corners, whatever the room's layout
// adds or takes out within its own box: with them alone Unity joins the probes there as it does with all of them, in a
// fraction of the time. Pure data.

using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static class ProbeSurround
    {
        // How far past its last reachable cell a room may still place a probe or ask about one (a cell beside it, the least
        // spacing of two probes).
        private const float Reach = .5f;
        // A tetrahedron's sphere, or the plane of a face of the hull, this much short of the box still counts: single
        // precision places the corners, and a probe too many changes nothing.
        private const double SphereSlack = 1e-3, PlaneSlack = 1e-3;
        // How far off its place single precision may put a corner, in a level's coordinates (metres).
        private const double CornerError = 2e-5;

        // Where the room's layout works, in the axes of its grid: its reachable cells, its own probes and the
        // objects lit in it (`places`).
        internal static Bounds BoxOf(ProbeSpaceAnalysis space, IEnumerable<Vector3> places)
        {
            var grid = space.Grid;
            var low = Vector3.positiveInfinity;
            var high = Vector3.negativeInfinity;
            void Take(Vector3 local)
            {
                low = Vector3.Min(low, local);
                high = Vector3.Max(high, local);
            }
            int index = 0;
            for (int y = 0; y < grid.SizeY; y++)
                for (int z = 0; z < grid.SizeZ; z++)
                {
                    int first = -1, last = -1;
                    for (int x = 0; x < grid.SizeX; x++, index++)
                        if (space.Has(index, ProbeCellStates.Reachable))
                        {
                            if (first < 0) first = x;
                            last = x;
                        }
                    if (first < 0)
                        continue;
                    Take(grid.LocalCenter(first, y, z));
                    Take(grid.LocalCenter(last, y, z));
                }
            foreach (var place in places)
                Take(grid.ToLocal(place));
            var box = new Bounds();
            box.SetMinMax(low, high);
            box.Expand(2f * Mathf.Max(Reach, grid.CellSize * 2f));
            return box;
        }

        // The probes of `hull` that stand in the box (in the grid's axes) or may be joined to one that does.
        //
        // A probe put into a set of tetrahedra changes those whose sphere holds it, one taken out leaves a hole between its
        // neighbours: so what goes on in the box reaches the corners of the tetrahedra whose sphere touches it, and no others.
        // Outside the hull a face stands for the tetrahedron that is not there: a probe put before it is joined to it.
        internal static HashSet<ProbeCandidate> Of(ProbeLayout.Hull hull, IEnumerable<ProbeCandidate> probes, ProbeVoxelGrid grid, Bounds box)
        {
            var near = new HashSet<ProbeCandidate>(probes.Where(probe => box.Contains(grid.ToLocal(probe.position))));
            var corners = new Vector3[4];
            for (int t = 0; t < hull.Tetrahedra.Count; t++)
            {
                for (int k = 0; k < 4; k++)
                    corners[k] = grid.ToLocal(hull.Tetrahedra[t][k]);
                if (SphereMeets(corners, box))
                    near.UnionWith(hull.Vertices[t]);
            }
            // Inside the hull no probe is ever put before a face of it.
            if (Enumerable.Range(0, 8).Any(corner => hull.Find(Corner(grid, box, corner), out _) < 0))
                AddFaces(hull, grid, box, near);
            return near;
        }

        private static Vector3 Corner(ProbeVoxelGrid grid, Bounds box, int corner) => grid.ToWorldDirection(new Vector3(
            (corner & 1) == 0 ? box.min.x : box.max.x, (corner & 2) == 0 ? box.min.y : box.max.y, (corner & 4) == 0 ? box.min.z : box.max.z));

        // The faces of the hull, those of one tetrahedron only, that a part of the box stands before.
        private static void AddFaces(ProbeLayout.Hull hull, ProbeVoxelGrid grid, Bounds box, HashSet<ProbeCandidate> near)
        {
            var numbers = new Dictionary<ProbeCandidate, int>();
            int NumberOf(ProbeCandidate probe)
            {
                if (numbers.TryGetValue(probe, out int known))
                    return known;
                int number = numbers.Count;
                numbers.Add(probe, number);
                return number;
            }
            // Each face by its corners in order, with its tetrahedron and the corner opposite.
            var faces = new Dictionary<(int, int, int), (int tetrahedron, int opposite)>();
            for (int t = 0; t < hull.Tetrahedra.Count; t++)
                for (int opposite = 0; opposite < 4; opposite++)
                {
                    int a = NumberOf(hull.Vertices[t][(opposite + 1) & 3]), b = NumberOf(hull.Vertices[t][(opposite + 2) & 3]), c = NumberOf(hull.Vertices[t][(opposite + 3) & 3]);
                    if (a > b) (a, b) = (b, a);
                    if (b > c) (b, c) = (c, b);
                    if (a > b) (a, b) = (b, a);
                    if (!faces.Remove((a, b, c)))
                        faces.Add((a, b, c), (t, opposite));
                }
            foreach (var (tetrahedron, opposite) in faces.Values)
            {
                var corners = hull.Tetrahedra[tetrahedron];
                var at = grid.ToLocal(corners[(opposite + 1) & 3]);
                if (!Before(at, grid.ToLocal(corners[(opposite + 2) & 3]) - at, grid.ToLocal(corners[(opposite + 3) & 3]) - at, grid.ToLocal(corners[opposite]) - at, box))
                    continue;
                for (int k = 1; k < 4; k++)
                    near.Add(hull.Vertices[tetrahedron][(opposite + k) & 3]);
            }
        }

        // Whether a part of the box stands on the side of the face at + (0, b, c) that the opposite corner is not on; a face
        // with no side to tell (a flat tetrahedron) counts.
        private static bool Before(Vector3 at, Vector3 b, Vector3 c, Vector3 opposite, Bounds box)
        {
            var (nx, ny, nz) = Cross(b, c);
            double length = System.Math.Sqrt(nx * nx + ny * ny + nz * nz);
            double inside = nx * opposite.x + ny * opposite.y + nz * opposite.z;
            if (System.Math.Abs(inside) <= PlaneSlack * length)
                return true;
            double outward = inside > 0 ? -1 : 1;
            var to = box.center - at;
            double farthest = outward * (nx * to.x + ny * to.y + nz * to.z)
                + System.Math.Abs(nx) * box.extents.x + System.Math.Abs(ny) * box.extents.y + System.Math.Abs(nz) * box.extents.z;
            return farthest > PlaneSlack * length;
        }

        // Whether the sphere through the corners touches the box. A flat tetrahedron has none: by the box round it (the sphere
        // of a neighbour goes through its corners too).
        private static bool SphereMeets(Vector3[] corners, Bounds box)
        {
            var (a, b, c) = (corners[1] - corners[0], corners[2] - corners[0], corners[3] - corners[0]);
            var bc = Cross(b, c);
            double twice = 2 * (a.x * bc.x + a.y * bc.y + a.z * bc.z);
            if (System.Math.Abs(twice) < 1e-12)
            {
                var round = new Bounds(corners[0], Vector3.zero);
                for (int k = 1; k < 4; k++)
                    round.Encapsulate(corners[k]);
                return round.Intersects(box);
            }
            var ca = Cross(c, a);
            var ab = Cross(a, b);
            double aa = Squared(a), bb = Squared(b), cc = Squared(c);
            double x = (aa * bc.x + bb * ca.x + cc * ab.x) / twice, y = (aa * bc.y + bb * ca.y + cc * ab.y) / twice, z = (aa * bc.z + bb * ca.z + cc * ab.z) / twice;
            double radius = System.Math.Sqrt(x * x + y * y + z * z);
            double dx = Outside(corners[0].x + x, box.min.x, box.max.x), dy = Outside(corners[0].y + y, box.min.y, box.max.y), dz = Outside(corners[0].z + z, box.min.z, box.max.z);
            // The flatter the tetrahedron, the further its corners' error moves the sphere: probes of one height on one circle, as
            // in any square room, have one that may bulge to either side.
            double unsure = CornerError * radius * System.Math.Max(aa, System.Math.Max(bb, cc)) / System.Math.Abs(twice);
            return System.Math.Sqrt(dx * dx + dy * dy + dz * dz) <= radius + unsure + SphereSlack;
        }

        private static (double x, double y, double z) Cross(Vector3 a, Vector3 b) =>
            ((double)a.y * b.z - (double)a.z * b.y, (double)a.z * b.x - (double)a.x * b.z, (double)a.x * b.y - (double)a.y * b.x);

        private static double Squared(Vector3 a) => (double)a.x * a.x + (double)a.y * a.y + (double)a.z * a.z;

        private static double Outside(double value, double from, double to) => value < from ? from - value : value > to ? value - to : 0;
    }
}
