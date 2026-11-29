using System;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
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

    // The probes' view of the package's TriangleBvh: hits carry the triangle's normal and source, and a query can be limited to
    // some sources (e.g. the room shell) without a second tree.
    internal sealed class ProbeGeometryIndex
    {
        // A ray starts on or next to a surface often (a probe candidate on a wall): hits nearer than this are that surface.
        public const float MinRayDistance = .00001f;

        private readonly TriangleBvh _bvh;
        private readonly Vector3[] _normals;
        private readonly int[] _sources;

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
            _bvh = new TriangleBvh(vertices, indices, cancel);
        }

        public bool Nearest(Vector3 p, float radius, out ProbeSurfaceHit hit, Func<int, bool> sourceFilter = null)
        {
            var found = _bvh.FindNearestInGroups(p, radius, _sources, sourceFilter);
            if (found.triangleIndex < 0)
            {
                hit = new ProbeSurfaceHit { distance = radius };
                return false;
            }
            hit = new ProbeSurfaceHit
            {
                point = found.point,
                normal = _normals[found.triangleIndex],
                distance = Mathf.Sqrt(found.distSq),
                source = _sources[found.triangleIndex],
            };
            return true;
        }

        public bool Ray(Vector3 origin, Vector3 direction, float distance, out ProbeSurfaceHit hit, Func<int, bool> sourceFilter = null)
        {
            var found = _bvh.RaycastInGroups(origin, direction, distance, MinRayDistance, _sources, sourceFilter);
            if (found.triangleIndex < 0)
            {
                hit = new ProbeSurfaceHit { distance = distance };
                return false;
            }
            hit = new ProbeSurfaceHit
            {
                point = origin + direction * found.t,
                normal = _normals[found.triangleIndex],
                distance = found.t,
                source = _sources[found.triangleIndex],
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
