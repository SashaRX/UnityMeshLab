using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
namespace SashaRX.UnityMeshLab
{
    internal static partial class StructureProxyFacadeInstanceReplacement
    {
        // Sutherland-Hodgman halfspace clipping of a planar source facet. All cuts use double
        // precision. New and retired finite wall projections, not a global neighbor AABB, define
        // the potentially changed contact domain. Remote neighbor geometry receives no authority.
        static bool TryCoverFiniteContactSweep(StructureProxyInput source,int[] ownerFaces,Vector3[] proposed,int[] proposedIndices,Vector3[] legacyProjected,Vector3 normal,double plane,double wallNormalMovement,StructureProxyFiniteSurfaceUnion.Prepared oldUnion,Options options,Budget work,CancellationToken token,out Vector3[][] fragments,out int[] sourceIds,out double reach,out double uncovered)
        {
            var output=new List<Vector3[]>();var claims=new List<int>();reach=0;uncovered=0;fragments=null;sourceIds=null;double slab=wallNormalMovement+options.NumericalReserve;var n=new ContactPoint(normal);var domains=new List<Vector3[]>();
            for(int i=0;i<proposedIndices.Length/3;i++)domains.Add(Tri(proposed,proposedIndices,i));for(int i=0;i<legacyProjected.Length;i+=3)domains.Add(new[]{legacyProjected[i],legacyProjected[i+1],legacyProjected[i+2]});
            foreach(int face in ownerFaces)
            {
                work.Take();var raw=Tri(source.Positions,source.Indices,face);var polygon=raw.Select(v=>new ContactPoint(v)).ToList();polygon=ClipContact(polygon,p=>plane+slab-ContactDot(n,p),work);polygon=ClipContact(polygon,p=>ContactDot(n,p)-plane+slab,work);if(polygon.Count==0)continue;
                foreach(var domain in domains)
                {
                    work.Take();var a=new ContactPoint(domain[0]);var b=new ContactPoint(domain[1]);var c=new ContactPoint(domain[2]);var cross=ContactCross(b-a,c-a);double direction=ContactDot(cross,n);if(Math.Abs(direction)<=1e-14)continue;double sign=direction>0?1:-1;var clipped=polygon;
                    for(int edge=0;edge<3&&clipped.Count>0;edge++){var first=new ContactPoint(domain[edge]);var last=new ContactPoint(domain[(edge+1)%3]);var inward=ContactCross(n,last-first)*sign;clipped=ClipContact(clipped,p=>ContactDot(p-first,inward),work);}
                    if(clipped.Count==0)continue;
                    if(clipped.Count<3||ContactArea(clipped)<=1e-14)
                    {
                        if(!CoverContactSegment(oldUnion,clipped,slab+options.NumericalReserve,work))return false;output.Add(clipped.Select(p=>p.Float()).ToArray());claims.Add(source.SourceTriangleIds[face]);continue;
                    }
                    var fragment=clipped.Select(p=>p.Float()).ToArray();
                    bool passed=Cover(oldUnion,fragment,slab+options.NumericalReserve,false,work,token,out var proof);reach=Math.Max(reach,proof.MaximumNormalOffset);uncovered+=proof.UncoveredProjectedArea;if(!passed)return false;output.Add(fragment);claims.Add(source.SourceTriangleIds[face]);
                }
            }
            // A zero-fragment tangency/edge contact is not silently certified. The caller may
            // still use exact identity or retain the entire candidate unchanged.
            if(output.Count==0)return false;fragments=output.ToArray();sourceIds=claims.ToArray();return true;
        }
        static bool CoverContactSegment(StructureProxyFiniteSurfaceUnion.Prepared target,List<ContactPoint> points,double maximumNormal,Budget work)
        {
            if(points.Count==0)return true;var a=points[0];var b=points.OrderByDescending(p=>ContactDot(p-a,p-a)).First();var normal=new ContactPoint(target.Normal.X,target.Normal.Y,target.Normal.Z);var origin=new ContactPoint(target.Origin.X,target.Origin.Y,target.Origin.Z);
            if(points.Any(p=>Math.Abs(ContactDot(p-origin,normal))>maximumNormal))return false;var intervals=new List<double[]>();
            foreach(var face in target.Faces)
            {
                work.Take();var v=new[]{new ContactPoint(face.A.X,face.A.Y,face.A.Z),new ContactPoint(face.B.X,face.B.Y,face.B.Z),new ContactPoint(face.C.X,face.C.Y,face.C.Z)};double orientation=ContactDot(ContactCross(v[1]-v[0],v[2]-v[0]),normal)>0?1:-1,lo=0,hi=1;
                for(int edge=0;edge<3&&lo<=hi;edge++){var inward=ContactCross(normal,v[(edge+1)%3]-v[edge])*orientation;double start=ContactDot(a-v[edge],inward),finish=ContactDot(b-v[edge],inward),delta=finish-start;if(Math.Abs(delta)<=1e-30){if(start<0){lo=1;hi=0;}}else if(delta>0)lo=Math.Max(lo,-start/delta);else hi=Math.Min(hi,-start/delta);}
                if(lo<=hi&&hi>=0&&lo<=1)intervals.Add(new[]{Math.Max(0,lo),Math.Min(1,hi)});
            }
            double end=0;foreach(var interval in intervals.OrderBy(v=>v[0])){if(interval[0]>end+1e-12)return false;end=Math.Max(end,interval[1]);if(end>=1-1e-12)return true;}return false;
        }
        readonly struct ContactPoint
        {
            internal readonly double X,Y,Z;internal ContactPoint(double x,double y,double z){X=x;Y=y;Z=z;}internal ContactPoint(Vector3 p){X=p.x;Y=p.y;Z=p.z;}
            internal Vector3 Float()=>new Vector3((float)X,(float)Y,(float)Z);public static ContactPoint operator +(ContactPoint a,ContactPoint b)=>new ContactPoint(a.X+b.X,a.Y+b.Y,a.Z+b.Z);public static ContactPoint operator -(ContactPoint a,ContactPoint b)=>new ContactPoint(a.X-b.X,a.Y-b.Y,a.Z-b.Z);public static ContactPoint operator *(ContactPoint a,double s)=>new ContactPoint(a.X*s,a.Y*s,a.Z*s);
        }
        static List<ContactPoint> ClipContact(List<ContactPoint> input,Func<ContactPoint,double> signedDistance,Budget work)
        {
            var output=new List<ContactPoint>();if(input.Count==0)return output;if(input.Count==1){work.Take();if(signedDistance(input[0])>=0)output.Add(input[0]);return output;}for(int i=0;i<input.Count;i++){work.Take();var a=input[i];var b=input[(i+1)%input.Count];double da=signedDistance(a),db=signedDistance(b);Need(Finite(da)&&Finite(db),"Nonfinite contact partition.");if(da>=0)AddContact(output,a);if((da>0&&db<0)||(da<0&&db>0)){double fraction=da/(da-db);Need(fraction>=0&&fraction<=1,"Uncertain contact edge partition.");AddContact(output,a+(b-a)*fraction);}}
            if(output.Count>1&&ContactSame(output[0],output[output.Count-1]))output.RemoveAt(output.Count-1);return output;
        }
        static void AddContact(List<ContactPoint> p,ContactPoint v){if(p.Count==0||!ContactSame(p[p.Count-1],v))p.Add(v);}
        static bool ContactSame(ContactPoint a,ContactPoint b)=>a.X==b.X&&a.Y==b.Y&&a.Z==b.Z;
        static double ContactDot(ContactPoint a,ContactPoint b)=>a.X*b.X+a.Y*b.Y+a.Z*b.Z;
        static ContactPoint ContactCross(ContactPoint a,ContactPoint b)=>new ContactPoint(a.Y*b.Z-a.Z*b.Y,a.Z*b.X-a.X*b.Z,a.X*b.Y-a.Y*b.X);
        static double ContactArea(List<ContactPoint> p){double area=0;for(int i=1;i<p.Count-1;i++){var c=ContactCross(p[i]-p[0],p[i+1]-p[0]);area+=Math.Sqrt(ContactDot(c,c))*.5;}return area;}
    }
}

