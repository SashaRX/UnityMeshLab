using System;
using System.Collections.Generic;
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
        public float DistanceSquared(Vector3 p)
        {
            float x = Math.Max(min.x - p.x, Math.Max(0, p.x - max.x));
            float y = Math.Max(min.y - p.y, Math.Max(0, p.y - max.y));
            float z = Math.Max(min.z - p.z, Math.Max(0, p.z - max.z));
            return x*x + y*y + z*z;
        }
        public bool IntersectsRay(Vector3 origin, Vector3 direction, float distance)
        {
            float near = 0, far = distance;
            for (int axis = 0; axis < 3; axis++)
            {
                if (Math.Abs(direction[axis]) < 1e-8f)
                { if (origin[axis] < min[axis] || origin[axis] > max[axis]) return false; continue; }
                float a = (min[axis] - origin[axis]) / direction[axis], b = (max[axis] - origin[axis]) / direction[axis];
                near = Math.Max(near, Math.Min(a,b)); far = Math.Min(far, Math.Max(a,b));
                if (near > far) return false;
            }
            return true;
        }
    }

    // Ray prepared once per query for the watertight triangle test: axes permuted so the dominant direction is z, then sheared.
    internal readonly struct ProbeRayFrame
    {
        public readonly Vector3 origin;
        public readonly int kx, ky, kz;
        public readonly float sx, sy, sz;

        public ProbeRayFrame(Vector3 origin, Vector3 direction)
        {
            this.origin = origin;
            float x = Math.Abs(direction.x), y = Math.Abs(direction.y), z = Math.Abs(direction.z);
            kz = x > y ? (x > z ? 0 : 2) : (y > z ? 1 : 2);
            kx = (kz + 1) % 3; ky = (kx + 1) % 3;
            if (direction[kz] < 0) { int swap = kx; kx = ky; ky = swap; }
            sx = direction[kx] / direction[kz];
            sy = direction[ky] / direction[kz];
            sz = 1f / direction[kz];
        }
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
        public bool Ray(Vector3 origin, Vector3 direction, out float distance) => Ray(new ProbeRayFrame(origin, direction), out distance);

        // Watertight two-sided test (Woop, Benthin, Wald 2013): a ray through a shared edge or vertex hits at least one of the triangles,
        // so a segment cannot slip through a wall at a triangulation seam.
        public bool Ray(in ProbeRayFrame ray, out float distance)
        {
            distance = 0;
            var pa = a - ray.origin; var pb = b - ray.origin; var pc = c - ray.origin;
            float ax = pa[ray.kx] - ray.sx * pa[ray.kz], ay = pa[ray.ky] - ray.sy * pa[ray.kz];
            float bx = pb[ray.kx] - ray.sx * pb[ray.kz], by = pb[ray.ky] - ray.sy * pb[ray.kz];
            float cx = pc[ray.kx] - ray.sx * pc[ray.kz], cy = pc[ray.ky] - ray.sy * pc[ray.kz];
            float u = cx * by - cy * bx, v = ax * cy - ay * cx, w = bx * ay - by * ax;
            if (u == 0 || v == 0 || w == 0)
            {
                u = (float)((double)cx * by - (double)cy * bx);
                v = (float)((double)ax * cy - (double)ay * cx);
                w = (float)((double)bx * ay - (double)by * ax);
            }
            if ((u < 0 || v < 0 || w < 0) && (u > 0 || v > 0 || w > 0)) return false;
            float det = u + v + w;
            if (det == 0) return false;
            float t = u * ray.sz * pa[ray.kz] + v * ray.sz * pb[ray.kz] + w * ray.sz * pc[ray.kz];
            if ((det < 0) != (t < 0) || t == 0) return false;
            distance = t / det;
            return distance > .00001f;
        }
        public Vector3 Closest(Vector3 p)
        {
            var ab=b-a; var ac=c-a; var ap=p-a;
            float d1=Vector3.Dot(ab,ap), d2=Vector3.Dot(ac,ap);
            if(d1<=0 && d2<=0) return a;
            var bp=p-b; float d3=Vector3.Dot(ab,bp), d4=Vector3.Dot(ac,bp);
            if(d3>=0 && d4<=d3) return b;
            float vc=d1*d4-d3*d2;
            if(vc<=0 && d1>=0 && d3<=0) return a+ab*(d1/(d1-d3));
            var cp=p-c; float d5=Vector3.Dot(ab,cp), d6=Vector3.Dot(ac,cp);
            if(d6>=0 && d5<=d6) return c;
            float vb=d5*d2-d1*d6;
            if(vb<=0 && d2>=0 && d6<=0) return a+ac*(d2/(d2-d6));
            float va=d3*d6-d5*d4;
            if(va<=0 && d4-d3>=0 && d5-d6>=0) return b+(c-b)*((d4-d3)/((d4-d3)+(d5-d6)));
            float denom=1/(va+vb+vc);
            return a+ab*(vb*denom)+ac*(vc*denom);
        }
    }

    internal struct ProbeSurfaceHit { public Vector3 point, normal; public float distance; public int source; }
    internal sealed class ProbeGeometryIndex
    {
        struct Node { public ProbeBox bounds; public int start,count,left,right; }
        readonly ProbeTriangle[] triangles;
        readonly List<Node> nodes=new List<Node>();
        readonly CancellationToken cancel;
        public ProbeGeometryIndex(ProbeTriangle[] triangles, CancellationToken cancel)
        {
            this.triangles=(ProbeTriangle[])triangles.Clone(); this.cancel=cancel;
            if(triangles.Length>0) Build(0,triangles.Length);
        }
        int Build(int start,int count)
        {
            cancel.ThrowIfCancellationRequested();
            var box=triangles[start].Bounds;
            for(int i=start+1;i<start+count;i++) box.Add(triangles[i].Bounds);
            // Padding keeps rays grazing a node face from being rejected by rounding before the watertight triangle test.
            box.min-=Vector3.one*1e-4f; box.max+=Vector3.one*1e-4f;
            int index=nodes.Count; nodes.Add(default);
            var node=new Node{bounds=box,start=start,count=count,left=-1,right=-1};
            if(count>12)
            {
                var size=box.Size; int axis=size.x>size.y ? (size.x>size.z?0:2) : (size.y>size.z?1:2);
                Array.Sort(triangles,start,count,Comparer<ProbeTriangle>.Create((a,b)=>a.Center[axis].CompareTo(b.Center[axis])));
                int half=count/2; node.left=Build(start,half); node.right=Build(start+half,count-half); node.count=0;
            }
            nodes[index]=node; return index;
        }
        // Optional source filter limits a query to a subset of the snapshot (e.g. the room shell) without a second index.
        public bool Nearest(Vector3 p,float radius,out ProbeSurfaceHit hit,Func<int,bool> sourceFilter=null)
        {
            hit=new ProbeSurfaceHit{distance=radius}; bool found=false;
            if(nodes.Count>0) Nearest(0,p,sourceFilter,ref hit,ref found);
            return found;
        }
        void Nearest(int index,Vector3 p,Func<int,bool> sourceFilter,ref ProbeSurfaceHit hit,ref bool found)
        {
            var n=nodes[index];
            if(n.bounds.DistanceSquared(p)>hit.distance*hit.distance) return;
            if(n.count==0)
            {
                int a=n.left,b=n.right;
                if(nodes[a].bounds.DistanceSquared(p)>nodes[b].bounds.DistanceSquared(p)) { a=n.right;b=n.left; }
                Nearest(a,p,sourceFilter,ref hit,ref found); Nearest(b,p,sourceFilter,ref hit,ref found); return;
            }
            for(int i=n.start;i<n.start+n.count;i++)
            {
                var t=triangles[i];
                if(sourceFilter!=null && !sourceFilter(t.source)) continue;
                var q=t.Closest(p); float d=(p-q).magnitude;
                if(d < hit.distance) { hit=new ProbeSurfaceHit{point=q,normal=t.normal,distance=d,source=t.source}; found=true; }
            }
        }
        public bool Ray(Vector3 origin,Vector3 direction,float distance,out ProbeSurfaceHit hit,Func<int,bool> sourceFilter=null)
        {
            hit=new ProbeSurfaceHit{distance=distance}; bool found=false;
            if(nodes.Count>0) Ray(0,new ProbeRayFrame(origin,direction),direction,sourceFilter,ref hit,ref found);
            return found;
        }
        void Ray(int index,in ProbeRayFrame ray,Vector3 direction,Func<int,bool> sourceFilter,ref ProbeSurfaceHit hit,ref bool found)
        {
            var n=nodes[index]; if(!n.bounds.IntersectsRay(ray.origin,direction,hit.distance)) return;
            if(n.count==0) { Ray(n.left,ray,direction,sourceFilter,ref hit,ref found); Ray(n.right,ray,direction,sourceFilter,ref hit,ref found); return; }
            for(int i=n.start;i<n.start+n.count;i++)
            {
                var t=triangles[i];
                if(sourceFilter!=null && !sourceFilter(t.source)) continue;
                if(t.Ray(ray,out float d) && d<hit.distance)
                { hit=new ProbeSurfaceHit{point=ray.origin+direction*d,normal=t.normal,distance=d,source=t.source}; found=true; }
            }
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

    internal readonly struct ProbeWeld : IEquatable<ProbeWeld>,IComparable<ProbeWeld>
    {
        readonly int x,y,z;
        public ProbeWeld(Vector3 p) { x=(int)Math.Round(p.x*500);y=(int)Math.Round(p.y*500);z=(int)Math.Round(p.z*500); }
        public bool Equals(ProbeWeld b)=>x==b.x&&y==b.y&&z==b.z;
        public override bool Equals(object o)=>o is ProbeWeld b&&Equals(b);
        public override int GetHashCode()=>unchecked((x*397^y)*397^z);
        public int CompareTo(ProbeWeld b) { int c=x.CompareTo(b.x);if(c!=0)return c;c=y.CompareTo(b.y);return c!=0?c:z.CompareTo(b.z); }
    }
}
