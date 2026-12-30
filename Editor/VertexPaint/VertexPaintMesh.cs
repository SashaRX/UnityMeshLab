// VertexPaintMesh.cs — what the vertex paint library works on: a mesh's vertex buffers in the
// model's frame (VertexPaintMesh), and the meshes of one model together (VertexPaintModel) with
// the frame every field runs across. Reading a Unity mesh is the main thread's (Read); the rest is
// pure data, safe on a worker.
//
// A mesh's topology is derived once, on first use: each vertex's submesh, its element (a connected
// piece, its vertices welded by position so UV seams and hard edges do not split it), the elements'
// centres, every triangle in one list. A model numbers the first LOD's elements; an element of any
// other LOD takes the number of the first LOD's element nearest to its centre, so a piece keeps its
// random value on every LOD. The numbers too are worked out on first use: they need the elements of every
// mesh, seconds for a level, and the thread that makes the model may be the editor's. So is what the blurs and the LODs'
// match need of the geometry: kept with the mesh and the model, made once however often the colours are worked out again.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>One mesh's vertex buffers, in the model's frame, and its derived topology.</summary>
    internal sealed class VertexPaintMesh
    {
        public Vector3[] positions = Array.Empty<Vector3>();
        // In the model's frame; null when the mesh has none.
        public Vector3[] normals;
        public int[][] submeshTriangles = Array.Empty<int[]>();
        // The colours it carries now; null when it carries none.
        public Color[] colors;
        // UV0..UV4, each null when the mesh lacks it.
        public Vector2[][] uvs = new Vector2[5][];
        public int lodIndex;
        // The mesh's index in its model: a palette by mesh picks its colour by it.
        public int meshIndex;

        public int VertexCount => positions?.Length ?? 0;

        /// <summary>
        /// Reads a mesh (main thread), its vertices taken into the model's frame by <paramref name="toModel"/>. A
        /// Read/Write-disabled import is read through MeshAccess, its importer untouched.
        /// </summary>
        public static VertexPaintMesh Read(Mesh mesh, Matrix4x4 toModel, int lodIndex = 0, int meshIndex = 0)
        {
            var readable = MeshAccess.Readable(mesh, out bool isCopy);
            try { return ReadReadable(readable, toModel, lodIndex, meshIndex); }
            finally { if (isCopy && readable != null) UnityEngine.Object.DestroyImmediate(readable); }
        }

        static VertexPaintMesh ReadReadable(Mesh mesh, Matrix4x4 toModel, int lodIndex, int meshIndex)
        {
            var input = new VertexPaintMesh { lodIndex = lodIndex, meshIndex = meshIndex };
            if (mesh == null) return input;
            int n = mesh.vertexCount;
            var positions = mesh.vertices;
            for (int i = 0; i < positions.Length; i++) positions[i] = toModel.MultiplyPoint3x4(positions[i]);
            input.positions = positions;

            var normals = mesh.normals;
            if (normals != null && normals.Length == n)
            {
                var normalMatrix = toModel.inverse.transpose;
                for (int i = 0; i < n; i++) normals[i] = normalMatrix.MultiplyVector(normals[i]).normalized;
                input.normals = normals;
            }

            input.submeshTriangles = new int[mesh.subMeshCount][];
            for (int s = 0; s < mesh.subMeshCount; s++) input.submeshTriangles[s] = mesh.GetTriangles(s);

            var colors = mesh.colors;
            if (colors != null && colors.Length == n) input.colors = colors;

            var uv = new List<Vector2>();
            for (int c = 0; c < input.uvs.Length; c++)
            {
                uv.Clear();
                mesh.GetUVs(c, uv);
                if (uv.Count == n) input.uvs[c] = uv.ToArray();
            }
            return input;
        }

        // ── derived topology ──

        int[] vertexSubmesh;
        int[] vertexElement;
        Vector3[] elementCenters;
        int[] allTriangles;
        // Null until a key is asked for; the model made of the mesh last gives them.
        internal volatile int[] elementKeys;
        internal VertexPaintModel model;

        /// <summary>The first submesh whose triangles use each vertex; -1 for a vertex no triangle uses.</summary>
        public int[] VertexSubmesh { get { Derive(); return vertexSubmesh; } }

        /// <summary>Each vertex's element, numbered in order of first vertex.</summary>
        public int[] VertexElement { get { Derive(); return vertexElement; } }

        /// <summary>Each element's centre: the mean of its vertices.</summary>
        public Vector3[] ElementCenters { get { Derive(); return elementCenters; } }

        /// <summary>The element's key in its model (see VertexPaintModel); its own number in a mesh painted alone.</summary>
        public int ElementKey(int vertex)
        {
            int e = VertexElement[vertex];
            var keys = elementKeys ?? model?.KeysOf(this);
            return keys != null ? keys[e] : e;
        }

        /// <summary>Every submesh's triangles in one list.</summary>
        public int[] AllTriangles
        {
            get
            {
                if (allTriangles != null) return allTriangles;
                var list = new List<int>();
                foreach (var tris in submeshTriangles) if (tris != null) list.AddRange(tris);
                return allTriangles = list.ToArray();
            }
        }

        // ── what the blurs work over ──

        // The grids of the last radii: a stack seldom blurs with more, and one whose radius is dragged leaves a new one a step.
        const int KeptGrids = 4;

        readonly object blurGate = new object();
        // By what the blur crosses: hard edges the first bit, UV seams the second.
        readonly VertexSmoothing.EdgeLinks[] edgeLinks = new VertexSmoothing.EdgeLinks[4];
        // The last used first.
        readonly List<VertexSmoothing.SpaceGrid> spaceGrids = new List<VertexSmoothing.SpaceGrid>();

        /// <summary>What a blur along the edges works over, made the first time it is asked for.</summary>
        internal VertexSmoothing.EdgeLinks EdgeLinks(bool crossHardEdges, bool crossUvSeams)
        {
            lock (blurGate)
                return edgeLinks[(crossHardEdges ? 1 : 0) | (crossUvSeams ? 2 : 0)] ??=
                    new VertexSmoothing.EdgeLinks(AllTriangles, VertexCount, positions, normals, uvs[0], crossHardEdges, crossUvSeams);
        }

        /// <summary>What a blur in space within <paramref name="radius"/> works over; the last few radii are kept.</summary>
        internal VertexSmoothing.SpaceGrid SpaceGrid(float radius)
        {
            lock (blurGate)
            {
                int at = spaceGrids.FindIndex(kept => kept.radius.CompareTo(radius) == 0);
                var grid = at < 0 ? new VertexSmoothing.SpaceGrid(positions, radius) : spaceGrids[at];
                if (at >= 0) spaceGrids.RemoveAt(at);
                else if (spaceGrids.Count == KeptGrids) spaceGrids.RemoveAt(KeptGrids - 1);
                spaceGrids.Insert(0, grid);
                return grid;
            }
        }

        void Derive()
        {
            if (vertexElement != null) return;
            int n = VertexCount;
            var submesh = new int[n];
            for (int i = 0; i < n; i++) submesh[i] = -1;
            var set = new DisjointSet(n);
            for (int s = 0; s < submeshTriangles.Length; s++)
            {
                var tris = submeshTriangles[s];
                if (tris == null) continue;
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                    if ((uint)a >= (uint)n || (uint)b >= (uint)n || (uint)c >= (uint)n) continue;
                    set.Union(a, b); set.Union(a, c);
                    if (submesh[a] < 0) submesh[a] = s;
                    if (submesh[b] < 0) submesh[b] = s;
                    if (submesh[c] < 0) submesh[c] = s;
                }
            }
            // Vertices split at a seam or a hard edge sit at one position: one element.
            var byPosition = new Dictionary<Vector3, int>(ExactVector3Comparer.Instance);
            for (int i = 0; i < n; i++)
            {
                if (byPosition.TryGetValue(positions[i], out int first)) set.Union(first, i);
                else byPosition[positions[i]] = i;
            }

            var rootToElement = new Dictionary<int, int>();
            var element = new int[n];
            var sums = new List<Vector3>();
            var counts = new List<int>();
            for (int i = 0; i < n; i++)
            {
                int root = set.Find(i);
                if (!rootToElement.TryGetValue(root, out int e))
                {
                    e = rootToElement.Count;
                    rootToElement[root] = e;
                    sums.Add(Vector3.zero);
                    counts.Add(0);
                }
                element[i] = e;
                sums[e] += positions[i];
                counts[e]++;
            }
            var centers = new Vector3[sums.Count];
            for (int e = 0; e < sums.Count; e++) centers[e] = sums[e] / Mathf.Max(1, counts[e]);
            vertexSubmesh = submesh;
            elementCenters = centers;
            vertexElement = element;
        }
    }

    /// <summary>The meshes of one model, painted together: one frame, element keys shared across LODs.</summary>
    internal sealed class VertexPaintModel
    {
        public readonly IReadOnlyList<VertexPaintMesh> meshes;
        /// <summary>The bounds of every mesh's vertices in the model's frame; the gradients run across them.</summary>
        public readonly Bounds frame;
        /// <summary>The scene's light at the meshes, for a Lighting fill; null when not captured.</summary>
        public IVertexLighting lighting;

        readonly object keysGate = new object();
        readonly object lodMapGate = new object();
        VertexLodMatch.Sample[][] lodMap;

        public VertexPaintModel(IReadOnlyList<VertexPaintMesh> meshes) : this(meshes, Bounds(meshes ?? Array.Empty<VertexPaintMesh>())) { }

        /// <param name="meshes">The model's meshes.</param>
        /// <param name="frame">Their bounds, where the caller gathered them mesh by mesh as it read them (<see cref="Extent"/>).</param>
        internal VertexPaintModel(IReadOnlyList<VertexPaintMesh> meshes, Bounds frame)
        {
            var list = new List<VertexPaintMesh>();
            if (meshes != null) foreach (var m in meshes) list.Add(m ?? new VertexPaintMesh());
            this.meshes = list;
            this.frame = frame;
            foreach (var m in list) { m.model = this; m.elementKeys = null; }
        }

        /// <summary>The bounds of meshes given one after another.</summary>
        internal struct Extent
        {
            bool any;
            internal Bounds bounds;

            internal void Add(VertexPaintMesh mesh)
            {
                if (mesh?.positions == null) return;
                foreach (var p in mesh.positions)
                {
                    if (!any) { bounds = new Bounds(p, Vector3.zero); any = true; }
                    else bounds.Encapsulate(p);
                }
            }
        }

        public static Bounds Bounds(IEnumerable<VertexPaintMesh> meshes)
        {
            var extent = new Extent();
            foreach (var mesh in meshes) extent.Add(mesh);
            return extent.bounds;
        }

        /// <summary>A point of the model's frame in the bounds' own 0..1 coordinates (½ along a flat axis).</summary>
        public Vector3 Normalized(Vector3 p)
        {
            Vector3 min = frame.min, size = frame.size;
            return new Vector3(
                size.x > 1e-6f ? (p.x - min.x) / size.x : 0.5f,
                size.y > 1e-6f ? (p.y - min.y) / size.y : 0.5f,
                size.z > 1e-6f ? (p.z - min.z) / size.z : 0.5f);
        }

        // The keys of one mesh's elements; those of every mesh are given together, the first time one is asked for.
        internal int[] KeysOf(VertexPaintMesh mesh)
        {
            lock (keysGate)
            {
                if (mesh.elementKeys == null) AssignElementKeys(meshes);
                return mesh.elementKeys;
            }
        }

        /// <summary>
        /// Where the vertices of the lower LODs read the first one's colours: the geometry's alone, so made once. Null when
        /// <paramref name="cancelled"/> said so meanwhile; it is made then the next time it is asked for.
        /// </summary>
        internal VertexLodMatch.Sample[][] LodMap(Func<bool> cancelled = null)
        {
            lock (lodMapGate) return lodMap ??= VertexLodMatch.Map(meshes, cancelled);
        }

        // The lowest LOD's elements, numbered mesh by mesh, are the keys; every other LOD's element takes the
        // key of the nearest of them by centre. A mesh takes its keys whole: another thread reads them without the lock.
        static void AssignElementKeys(IReadOnlyList<VertexPaintMesh> meshes)
        {
            int referenceLod = int.MaxValue;
            foreach (var m in meshes) if (m.VertexCount > 0) referenceLod = Mathf.Min(referenceLod, m.lodIndex);

            var refCenters = new List<Vector3>();
            foreach (var m in meshes)
            {
                if (m.lodIndex != referenceLod) continue;
                var centers = m.ElementCenters;
                var keys = new int[centers.Length];
                for (int e = 0; e < centers.Length; e++)
                {
                    keys[e] = refCenters.Count;
                    refCenters.Add(centers[e]);
                }
                m.elementKeys = keys;
            }
            if (refCenters.Count == 0) return;
            AssignNearest(meshes, referenceLod, refCenters);
        }

        static void AssignNearest(IReadOnlyList<VertexPaintMesh> meshes, int referenceLod, List<Vector3> refCenters)
        {
            var grid = new CenterGrid(refCenters);
            foreach (var m in meshes)
            {
                if (m.lodIndex == referenceLod) continue;
                var centers = m.ElementCenters;
                var keys = new int[centers.Length];
                for (int e = 0; e < centers.Length; e++) keys[e] = grid.Nearest(centers[e]);
                m.elementKeys = keys;
            }
        }

        // The reference centres in a uniform grid; the nearest is searched in growing shells of cells.
        sealed class CenterGrid
        {
            readonly List<Vector3> points;
            readonly Dictionary<Vector3Int, List<int>> cells = new Dictionary<Vector3Int, List<int>>(GridKeyComparer.Cell3);
            readonly float cell;
            readonly int maxShell;
            Vector3Int minCell, maxCell;

            public CenterGrid(List<Vector3> points)
            {
                this.points = points;
                var b = Bounds(new[] { new VertexPaintMesh { positions = points.ToArray() } });
                float extent = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
                // About one point per cell on average along the largest axis's cube root.
                cell = Mathf.Max(extent / Mathf.Max(1f, Mathf.Pow(points.Count, 1f / 3f)), 1e-4f);
                maxShell = Mathf.CeilToInt(extent / cell) + 2;
                minCell = maxCell = Key(points[0]);
                for (int i = 0; i < points.Count; i++)
                {
                    var key = Key(points[i]);
                    minCell = Vector3Int.Min(minCell, key);
                    maxCell = Vector3Int.Max(maxCell, key);
                    if (!cells.TryGetValue(key, out var list)) cells[key] = list = new List<int>();
                    list.Add(i);
                }
            }

            // The centres in the cells at Chebyshev distance shell from c, the nearer one kept.
            void ScanShell(Vector3Int c, int shell, Vector3 p, ref int best, ref float bestDistance)
            {
                int side = 2 * shell + 1;
                for (int k = 0; k < side * side * side; k++)
                {
                    int x = k / (side * side) - shell, y = k / side % side - shell, z = k % side - shell;
                    if (Mathf.Max(Mathf.Abs(x), Mathf.Max(Mathf.Abs(y), Mathf.Abs(z))) != shell) continue;
                    if (!cells.TryGetValue(new Vector3Int(c.x + x, c.y + y, c.z + z), out var list)) continue;
                    foreach (int i in list)
                    {
                        float d = (points[i] - p).sqrMagnitude;
                        if (d < bestDistance) { bestDistance = d; best = i; }
                    }
                }
            }

            Vector3Int Key(Vector3 p) => new Vector3Int(Mathf.FloorToInt(p.x / cell), Mathf.FloorToInt(p.y / cell), Mathf.FloorToInt(p.z / cell));

            public int Nearest(Vector3 p)
            {
                var c = Key(p);
                int best = 0;
                float bestDistance = float.MaxValue;
                // A query outside the occupied cells needs that many more shells to reach them.
                int outside = 0;
                for (int a = 0; a < 3; a++)
                    outside = Mathf.Max(outside, Mathf.Max(minCell[a] - c[a], c[a] - maxCell[a]));
                // Far outside, the shells would cost more than looking at every centre.
                int lastShell = outside > maxShell ? -1 : maxShell + outside;
                for (int shell = 0; shell <= lastShell; shell++)
                {
                    // A point in shell s is at least (s − 1)·cell away: stop once the best found is nearer.
                    float reach = (shell - 1) * cell;
                    if (shell > 0 && reach > 0f && reach * reach > bestDistance) break;
                    ScanShell(c, shell, p, ref best, ref bestDistance);
                }
                if (bestDistance < float.MaxValue) return best;
                // Not reached by the shells: every centre, one by one.
                for (int i = 0; i < points.Count; i++)
                {
                    float d = (points[i] - p).sqrMagnitude;
                    if (d < bestDistance) { bestDistance = d; best = i; }
                }
                return best;
            }
        }
    }
}
