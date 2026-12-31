using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using static SashaRX.MeshLab.FiniteValues;

namespace SashaRX.MeshLab
{
    // Plain geometry only. Safe to query on a worker; no Unity objects, physics or lighting APIs.
    internal struct ProbeBox
    {
        public Vector3 min, max;
        public ProbeBox(Vector3 min, Vector3 max) { this.min = min; this.max = max; }
        public void Add(Vector3 p) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        public void Add(ProbeBox b) { Add(b.min); Add(b.max); }
        public Vector3 Center => (min + max) * .5f;
        public Vector3 Size => max - min;
        public bool ContainsXZ(Vector3 p, float inset = 0) => p.x >= min.x + inset && p.x <= max.x - inset && p.z >= min.z + inset && p.z <= max.z - inset;
        public bool Intersects(ProbeBox b, float margin = 0) => min.x - margin <= b.max.x && max.x + margin >= b.min.x && min.y - margin <= b.max.y && max.y + margin >= b.min.y && min.z - margin <= b.max.z && max.z + margin >= b.min.z;
    }

    internal struct ProbeTriangle
    {
        public Vector3 a, b, c, normal;
        public int source;
        public bool architecture;
        public ProbeTriangle(Vector3 a, Vector3 b, Vector3 c, Vector3 normal, int source, bool architecture)
        { this.a=a; this.b=b; this.c=c; this.normal=normal; this.source=source; this.architecture=architecture; }
        public ProbeBox Bounds { get { var box = new ProbeBox(a,a); box.Add(b); box.Add(c); return box; } }
        public Vector3 Center => (a+b+c)/3;
        public float Area => Vector3.Cross(b-a,c-a).magnitude*.5f;

        // The same two tests the index runs per triangle, for a single triangle.
        public bool Ray(Vector3 origin, Vector3 direction, out float distance) =>
            TriangleBvh.Watertight(new TriangleBvh.RayFrame(direction), origin, a, b, c, float.MaxValue, out distance, out _)
            && distance > ProbeGeometryIndex.MinRayDistance;

        public Vector3 Closest(Vector3 p) => TriangleBvh.ClosestPointOnTriangle(p, a, b, c, out _);
    }

    internal struct ProbeSurfaceHit { public Vector3 point, normal; public float distance; public int source; }

    // Which of an index's sources a query takes (ProbeGeometryIndex.Ray / Nearest), for the Burst kernel as a table read once.
    // Accepts must be a pure function of the source while the filter lives: the table is built on the first query through the
    // kernel and kept for the index it was built for. Build a filter once for a pass, never per ray: each new filter costs a
    // call of Accepts per source of the index.
    internal sealed class ProbeSourceFilter
    {
        private sealed class Table
        {
            public readonly ProbeGeometryIndex index;
            public readonly byte[] accept;
            public Table(ProbeGeometryIndex index, byte[] accept) { this.index = index; this.accept = accept; }
        }

        private Table _table;
        private Table _triangles;

        public ProbeSourceFilter(Func<int, bool> accepts) => Accepts = accepts ?? throw new ArgumentNullException(nameof(accepts));

        public Func<int, bool> Accepts { get; }

        // The table of this index's sources (null: too wide a span of sources for a table, the query stays managed).
        internal byte[] TableFor(ProbeGeometryIndex index)
        {
            var table = Volatile.Read(ref _table);
            if (table != null && table.index == index)
                return table.accept;
            table = new Table(index, index.SourceTable(Accepts));
            Volatile.Write(ref _table, table);
            return table.accept;
        }

        // The verdict per triangle of this index, for the native scene (TriangleRays' allowed), built on its first query.
        internal byte[] TrianglesFor(ProbeGeometryIndex index)
        {
            var table = Volatile.Read(ref _triangles);
            if (table != null && table.index == index)
                return table.accept;
            table = new Table(index, index.TriangleTable(Accepts));
            Volatile.Write(ref _triangles, table);
            return table.accept;
        }
    }

    // The probes' view of the package's triangle trees: hits carry the triangle's normal and source, and a query can be limited
    // to some sources (e.g. the room shell) without a second tree. Queries run in the meshlab-rays plugin when it loads
    // (TriangleRays: the answers agree with the tree's up to ties and the last bits of a distance; a ray with a zero component
    // stays on the tree, which counts a face's edge as the face), else in the Burst kernel
    // when com.unity.burst is in the project (ProbeRayAcceleration), with the managed walk's answers bit for bit, else in C#.
    // A one-off filter (a Func, not a ProbeSourceFilter) walks the managed tree, built on its first such query when the plugin
    // answers the rest.
    internal sealed class ProbeGeometryIndex
    {
        // A ray starts on or next to a surface often (a probe candidate on a wall): hits nearer than this are that surface.
        public const float MinRayDistance = .00001f;

        // Sources spread wider than this get no table: a filtered query stays managed.
        private const int MaxTableSpan = 1 << 24;

        // The plugin's scene, or null when the plugin is missing (or turned off): then the tree answers everything.
        private readonly TriangleRays _rays;
        // The managed tree: given when the plugin is missing, else built on the first query that needs it (_build).
        private TriangleBvh _tree;
        private readonly Func<CancellationToken, TriangleBvh> _build;
        private readonly CancellationToken _cancel;
        private readonly object _treeLock = new object();
        private readonly Vector3[] _normals;
        private readonly int[] _sources;
        // The sources met in the triangles, each once, and their span; read by a filter's table.
        private readonly int[] _sourceSet;
        private readonly int _firstSource, _lastSource;
        private readonly Dictionary<int, bool> _closedSources = new Dictionary<int, bool>();

        // Built within the run, its cancel stops the build; a build that stopped is not kept, and a query after the run (the
        // result's index, asked by the tab once the run's token is cancelled) builds it whole.
        private TriangleBvh Tree
        {
            get
            {
                var tree = Volatile.Read(ref _tree);
                if (tree != null)
                    return tree;
                lock (_treeLock)
                {
                    if (_tree == null)
                        Volatile.Write(ref _tree, _build(_cancel.IsCancellationRequested ? CancellationToken.None : _cancel));
                    return _tree;
                }
            }
        }

        // Makes what the first queries would make, the managed tree and the filter's tables: for a loop on many threads, which
        // would each wait for the tree or make tables of their own. Up goes to the tree, aslant to the plugin where it is loaded.
        internal void Ready(ProbeSourceFilter filter = null)
        {
            Ray(Vector3.zero, Vector3.up, 1f, out _, filter);
            Ray(Vector3.zero, Vector3.one.normalized, 1f, out _, filter);
        }

        /// <summary>Whether the queries run in the meshlab-rays plugin.</summary>
        internal bool Native => _rays != null;

        public ProbeGeometryIndex(ProbeTriangle[] triangles, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            var vertices = new Vector3[triangles.Length * 3];
            var indices = new int[triangles.Length * 3];
            _normals = new Vector3[triangles.Length];
            _sources = new int[triangles.Length];
            for (int i = 0; i < triangles.Length; i++)
            {
                vertices[i * 3] = triangles[i].a;
                vertices[i * 3 + 1] = triangles[i].b;
                vertices[i * 3 + 2] = triangles[i].c;
                _normals[i] = triangles[i].normal;
                _sources[i] = triangles[i].source;
            }
            for (int i = 0; i < indices.Length; i++)
                indices[i] = i;
            var rays = TriangleRays.Build(vertices, indices, cancel);
            if (rays.Native)
            {
                _rays = rays;
                // Built on the first query that needs it (a ray along an axis, a one-off filter): Tree.
                _build = token => new TriangleBvh(vertices, indices, token);
                _cancel = cancel;
            }
            else
            {
                _tree = rays.Managed;
            }
            _sourceSet = new HashSet<int>(_sources).ToArray();
            _firstSource = _sourceSet.Length > 0 ? _sourceSet.Min() : 0;
            _lastSource = _sourceSet.Length > 0 ? _sourceSet.Max() : -1;
        }

        // Permission to escape a source needs a closed surface, not just a back-facing nearest triangle. The immutable
        // index caches this only for sources that are asked about; its first query may build the managed tree. Exact
        // position pairs join split vertices without welding cracks. Open, duplicate or inconsistently wound faces fail.
        internal bool IsClosedSource(int source)
        {
            lock (_closedSources)
            {
                if (!_closedSources.TryGetValue(source, out bool closed))
                {
                    closed = CheckClosedSource(source);
                    _closedSources.Add(source, closed);
                }
                return closed;
            }
        }

        // The same verdict where it is known already: never worked out here, nor waited for while another thread is at it.
        internal bool ClosedSourceKnown(int source, out bool closed)
        {
            closed = false;
            if (!Monitor.TryEnter(_closedSources))
                return false;
            try { return _closedSources.TryGetValue(source, out closed); }
            finally { Monitor.Exit(_closedSources); }
        }

        private bool CheckClosedSource(int source)
        {
            var tree = Tree;
            var vertices = tree.Vertices;
            var indices = tree.Triangles;
            var edges = new Dictionary<(Vector3 from, Vector3 to), int>();
            var faces = new List<int>();
            for (int triangle = 0; triangle < _sources.Length; triangle++)
            {
                if (_sources[triangle] != source)
                    continue;
                int at = triangle * 3;
                var a = vertices[indices[at]];
                var b = vertices[indices[at + 1]];
                var c = vertices[indices[at + 2]];
                if (!Finite(a) || !Finite(b) || !Finite(c) || a.Equals(b) || b.Equals(c) || c.Equals(a))
                    return false;
                // Tuple/Vector3.Equals compares exact components; Vector3.operator== would hide small open cracks.
                int face = faces.Count;
                if (!edges.TryAdd((a, b), face) || !edges.TryAdd((b, c), face) || !edges.TryAdd((c, a), face))
                    return false;
                faces.Add(triangle);
            }
            if (faces.Count == 0)
                return false;
            var parts = new DisjointSet(faces.Count);
            foreach (var edge in edges)
            {
                if (!edges.TryGetValue((edge.Key.to, edge.Key.from), out int reverse))
                    return false;
                parts.Union(edge.Value, reverse);
            }
            var seen = new bool[faces.Count];
            var origins = new Vector3[faces.Count];
            var volumes = new double[faces.Count];
            for (int face = 0; face < faces.Count; face++)
            {
                int component = parts.Find(face);
                int at = faces[face] * 3;
                var a = vertices[indices[at]];
                var b = vertices[indices[at + 1]];
                var c = vertices[indices[at + 2]];
                if (!seen[component])
                {
                    seen[component] = true;
                    origins[component] = a;
                }
                // Six times signed volume, relative to a component vertex to avoid cancellation at large world positions.
                var origin = origins[component];
                double ax = (double)a.x - origin.x, ay = (double)a.y - origin.y, az = (double)a.z - origin.z;
                double bx = (double)b.x - origin.x, by = (double)b.y - origin.y, bz = (double)b.z - origin.z;
                double cx = (double)c.x - origin.x, cy = (double)c.y - origin.y, cz = (double)c.z - origin.z;
                volumes[component] += ax * (by * cz - bz * cy) + ay * (bz * cx - bx * cz) + az * (bx * cy - by * cx);
            }
            // A separate closed box must not lend its volume to a flat, two-sided wall in the same source.
            for (int component = 0; component < faces.Count; component++)
                if (seen[component] && (!Finite(volumes[component]) || volumes[component] == 0d))
                    return false;
            return true;
        }

        // A filter's verdict per source of this index, from the first source (null: the span is too wide).
        internal byte[] SourceTable(Func<int, bool> accepts)
        {
            long span = (long)_lastSource - _firstSource + 1;
            if (span > MaxTableSpan)
                return null;
            var table = new byte[span];
            foreach (int source in _sourceSet)
                table[source - _firstSource] = accepts(source) ? (byte)1 : (byte)0;
            return table;
        }

        // A filter's verdict per triangle of this index.
        internal byte[] TriangleTable(Func<int, bool> accepts)
        {
            var bySource = SourceTable(accepts);
            Dictionary<int, bool> verdicts = null;
            if (bySource == null)
            {
                verdicts = new Dictionary<int, bool>(_sourceSet.Length);
                foreach (int source in _sourceSet)
                    verdicts[source] = accepts(source);
            }
            var table = new byte[_sources.Length];
            for (int i = 0; i < table.Length; i++)
            {
                int source = _sources[i];
                bool takes = bySource != null ? bySource[source - _firstSource] != 0 : verdicts[source];
                table[i] = takes ? (byte)1 : (byte)0;
            }
            return table;
        }

        public bool Nearest(Vector3 p, float radius, out ProbeSurfaceHit hit) => Nearest(p, radius, out hit, (ProbeSourceFilter)null);

        // A one-off filter stays managed; a filter used for many queries goes as a ProbeSourceFilter.
        public bool Nearest(Vector3 p, float radius, out ProbeSurfaceHit hit, Func<int, bool> sourceFilter)
        {
            if (sourceFilter == null)
                return Nearest(p, radius, out hit);
            var found = Tree.FindNearestInGroups(p, radius, _sources, sourceFilter);
            return NearestHit(radius, found.triangleIndex, found.point, found.distSq, out hit);
        }

        public bool Nearest(Vector3 p, float radius, out ProbeSurfaceHit hit, ProbeSourceFilter filter)
        {
            if (_rays != null)
            {
                var near = _rays.FindNearest(p, radius, filter?.TrianglesFor(this));
                return NearestHit(radius, near.triangleIndex, near.point, near.distSq, out hit);
            }
            var kernel = ProbeRayAcceleration.Nearest;
            var accept = kernel != null && filter != null ? filter.TableFor(this) : null;
            if (kernel == null || (filter != null && accept == null))
            {
                var found = Tree.FindNearestInGroups(p, radius, _sources, filter?.Accepts);
                return NearestHit(radius, found.triangleIndex, found.point, found.distSq, out hit);
            }
            var query = new ProbeRayAcceleration.Query { origin = p, reach = radius, pathNodes = Tree.PathNodes, firstSource = _firstSource };
            var answer = kernel(Tree, _sources, accept, in query);
            return NearestHit(radius, answer.triangle, answer.point, answer.distSq, out hit);
        }

        private bool NearestHit(float radius, int triangle, Vector3 point, float distSq, out ProbeSurfaceHit hit)
        {
            if (triangle < 0)
            {
                hit = new ProbeSurfaceHit { distance = radius };
                return false;
            }
            hit = new ProbeSurfaceHit
            {
                point = point,
                normal = _normals[triangle],
                distance = Mathf.Sqrt(distSq),
                source = _sources[triangle],
            };
            return true;
        }

        public bool Ray(Vector3 origin, Vector3 direction, float distance, out ProbeSurfaceHit hit) =>
            Ray(origin, direction, distance, out hit, (ProbeSourceFilter)null);

        // A one-off filter stays managed; a filter used for many rays goes as a ProbeSourceFilter.
        public bool Ray(Vector3 origin, Vector3 direction, float distance, out ProbeSurfaceHit hit, Func<int, bool> sourceFilter)
        {
            if (sourceFilter == null)
                return Ray(origin, direction, distance, out hit);
            var found = Tree.RaycastInGroups(origin, direction, distance, MinRayDistance, _sources, sourceFilter);
            return RayHit(origin, direction, distance, found.triangleIndex, found.t, out hit);
        }

        public bool Ray(Vector3 origin, Vector3 direction, float distance, out ProbeSurfaceHit hit, ProbeSourceFilter filter)
        {
            // A ray with a zero component (a column cast down, a wall looked for across the grid, a line level with a floor)
            // can run in the plane of a face of geometry modelled on the axes, through the edges of the faces beside it, where
            // Embree, the plugin's kernel before, let it pass (a building's edge no floor, a slab's rim no wall). Those stay on
            // the tree: the plugin takes a face's edge as part of it now, but real levels were not yet compared over it.
            if (_rays != null && !InAnAxisPlane(direction))
            {
                var near = _rays.Raycast(origin, direction, distance, MinRayDistance, filter?.TrianglesFor(this));
                return RayHit(origin, direction, distance, near.triangleIndex, near.t, out hit);
            }
            var kernel = ProbeRayAcceleration.Ray;
            var accept = kernel != null && filter != null ? filter.TableFor(this) : null;
            if (kernel == null || (filter != null && accept == null))
            {
                var found = Tree.RaycastInGroups(origin, direction, distance, MinRayDistance, _sources, filter?.Accepts);
                return RayHit(origin, direction, distance, found.triangleIndex, found.t, out hit);
            }
            var query = new ProbeRayAcceleration.Query
            {
                origin = origin, direction = direction, reach = distance, minDistance = MinRayDistance, pathNodes = Tree.PathNodes, firstSource = _firstSource,
            };
            var answer = kernel(Tree, _sources, accept, in query);
            return RayHit(origin, direction, distance, answer.triangle, answer.t, out hit);
        }

        // One of the direction's components is zero: the ray runs in a plane of two axes (along one when two are).
        internal static bool InAnAxisPlane(Vector3 direction) =>
            direction.x == 0f || direction.y == 0f || direction.z == 0f;

        private bool RayHit(Vector3 origin, Vector3 direction, float distance, int triangle, float t, out ProbeSurfaceHit hit)
        {
            if (triangle < 0)
            {
                hit = new ProbeSurfaceHit { distance = distance };
                return false;
            }
            hit = new ProbeSurfaceHit
            {
                point = origin + direction * t,
                normal = _normals[triangle],
                distance = t,
                source = _sources[triangle],
            };
            return true;
        }

        static readonly Vector3[] InsideRays={new Vector3(1,.173f,.391f).normalized,new Vector3(-.287f,1,.113f).normalized,new Vector3(.217f,-.319f,1).normalized};
        // Winding test against the nearest surface, plus exits in multiple directions.
        // Deliberately rejects ambiguous back-facing surfaces rather than moving a point through a wall.
        public bool IsFree(Vector3 p,float clearance)
        {
            if(Nearest(p,2,out var nearest) && (nearest.distance<clearance-.0001f || Vector3.Dot(p-nearest.point,nearest.normal)<-.001f)) return false;
            int exits=0;
            foreach(var d in InsideRays) if(Ray(p,d,30,out var h) && Vector3.Dot(h.normal,d)>.05f) exits++;
            return exits<2;
        }
        public bool Visible(Vector3 a,Vector3 b) => !Ray(a,(b-a).normalized,(b-a).magnitude-.002f,out _);
    }
}
