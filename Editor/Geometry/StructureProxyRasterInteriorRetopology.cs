using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using Q = SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;
using Budget = SashaRX.UnityMeshLab.StructureProxyExactGeometry.WorkBudget;
using Rejected = SashaRX.UnityMeshLab.StructureProxyExactGeometry.ProofRejectedException;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Index-only retopology of an already admitted raster cap. Every removed star
    /// is exactly coplanar in emitted float world coordinates, not merely in its fitted plane.
    /// Its simple disk link and exact ears preserve both theoretical and actual occupied
    /// surfaces. All boundary vertices and individual directed edges remain unchanged.
    /// No position is generated, projected back, snapped or moved; no aperture policy changes.</summary>
    internal static class StructureProxyRasterInteriorRetopology
    {
        readonly struct P2
        {
            internal readonly Q X, Y;
            internal P2(Q x, Q y) { X = x; Y = y; }
        }
        readonly struct P3
        {
            internal readonly Q X, Y, Z;
            internal P3(Vector3 p) { X = Q.FromFloat(p.x); Y = Q.FromFloat(p.y); Z = Q.FromFloat(p.z); }
            P3(Q x, Q y, Q z) { X = x; Y = y; Z = z; }
            internal Q At(int i) => i == 0 ? X : i == 1 ? Y : Z;
            public static P3 operator -(P3 a, P3 b) => new P3(a.X-b.X, a.Y-b.Y, a.Z-b.Z);
            internal static P3 Cross(P3 a, P3 b) => new P3(a.Y*b.Z-a.Z*b.Y, a.Z*b.X-a.X*b.Z, a.X*b.Y-a.Y*b.X);
            internal static Q Dot(P3 a, P3 b) => a.X*b.X+a.Y*b.Y+a.Z*b.Z;
        }
        struct Edge { internal int A, B, Count; }
        static (int, int) Key(int a, int b) => a < b ? (a,b) : (b,a);
        static Q Turn(P2 a, P2 b, P2 c) => (b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);
        static bool Between(Q a, Q b, Q x) => (x-a)*(x-b) <= Q.Zero;
        static bool On(P2 a, P2 b, P2 p) => Turn(a,b,p).IsZero && Between(a.X,b.X,p.X) && Between(a.Y,b.Y,p.Y);
        static bool Intersects(P2 a, P2 b, P2 c, P2 d)
        {
            var abC=Turn(a,b,c);var abD=Turn(a,b,d);var cdA=Turn(c,d,a);var cdB=Turn(c,d,b);
            return abC.Sign*abD.Sign<0 && cdA.Sign*cdB.Sign<0 ||
                abC.IsZero&&On(a,b,c) || abD.IsZero&&On(a,b,d) || cdA.IsZero&&On(c,d,a) || cdB.IsZero&&On(c,d,b);
        }
        static Dictionary<(int,int),Edge> Edges(List<int> indices, Budget budget)
        {
            var result=new Dictionary<(int,int),Edge>();
            for(int t=0;t<indices.Count;t+=3) for(int k=0;k<3;k++)
            {
                budget.Step();int a=indices[t+k],b=indices[t+(k+1)%3];
                if(a==b)throw new Rejected("Repeated raster triangle vertex.");
                var key=Key(a,b);
                if(result.TryGetValue(key,out var edge))
                {
                    if(edge.Count!=1||edge.A!=b||edge.B!=a)throw new Rejected("Nonmanifold raster edge.");
                    edge.Count=2;result[key]=edge;
                }
                else result.Add(key,new Edge{A=a,B=b,Count=1});
            }
            return result;
        }
        static HashSet<(int,int)> Boundary(Dictionary<(int,int),Edge> edges,Budget budget)
        {
            var result=new HashSet<(int,int)>();var incoming=new HashSet<int>();var outgoing=new HashSet<int>();
            foreach(var edge in edges.Values)
            {
                budget.Step();if(edge.Count!=1)continue;
                if(!outgoing.Add(edge.A)||!incoming.Add(edge.B))throw new Rejected("Ambiguous raster boundary contact.");
                result.Add((edge.A,edge.B));
            }
            if(result.Count<3||!incoming.SetEquals(outgoing))throw new Rejected("Unsupported raster boundary.");
            return result;
        }
        static bool Simple(List<int> loop,P2[] points,Budget budget)
        {
            for(int i=0;i<loop.Count;i++) for(int j=i+1;j<loop.Count;j++)
            {
                budget.Step();if(j==i+1||i==0&&j==loop.Count-1)continue;
                if(Intersects(points[loop[i]],points[loop[(i+1)%loop.Count]],points[loop[j]],points[loop[(j+1)%loop.Count]]))return false;
            }
            return true;
        }
        static bool Runtime(Vector3 a,Vector3 b,Vector3 c,Vector3 normal,double minimumAlignment)
        {
            // Match runtime float cross-product behavior, not just exact projected winding.
            var cross=Vector3.Cross(b-a,c-a);
            if(float.IsNaN(cross.x)||float.IsInfinity(cross.x)||float.IsNaN(cross.y)||float.IsInfinity(cross.y)||
                float.IsNaN(cross.z)||float.IsInfinity(cross.z))return false;
            float squared=cross.sqrMagnitude;
            if(!(squared>1e-16f)||float.IsNaN(squared)||float.IsInfinity(squared))return false;
            double length=Math.Sqrt((double)cross.x*cross.x+(double)cross.y*cross.y+(double)cross.z*cross.z);
            double dot=(double)cross.x*normal.x+(double)cross.y*normal.y+(double)cross.z*normal.z;
            return length>0&&dot>0&&dot>=length*minimumAlignment;
        }

        internal static bool TryReduce(IReadOnlyList<Vector2> theoretical,IReadOnlyList<Vector3> world,
            IReadOnlyList<int> input,Vector3 normal,float maximumAngleDegrees,int maximumWork,CancellationToken token,
            out int[] replacement,out int removedVertices,out int work)
        {
            token.ThrowIfCancellationRequested();replacement=Array.Empty<int>();removedVertices=0;work=0;
            if(maximumWork<=0||theoretical.Count!=world.Count||world.Count<4||world.Count>4096||input.Count%3!=0||input.Count>24576)return false;
            var budget=new Budget(maximumWork,token);
            try
            {
                normal=normal.normalized;
                if(normal.sqrMagnitude<.5f||
                    float.IsNaN(maximumAngleDegrees)||float.IsInfinity(maximumAngleDegrees)||maximumAngleDegrees<0||maximumAngleDegrees>90)return false;
                double alignment=Math.Cos(maximumAngleDegrees*Math.PI/180.0);
                int drop=Mathf.Abs(normal.x)>=Mathf.Abs(normal.y)&&Mathf.Abs(normal.x)>=Mathf.Abs(normal.z)?0:Mathf.Abs(normal.y)>=Mathf.Abs(normal.z)?1:2;
                int first=drop==0?1:0,second=drop==2?1:2;
                int sign=(normal[drop]>0?1:-1)*(drop==1?-1:1);
                var planar=new P2[world.Count];var projected=new P2[world.Count];var exact=new P3[world.Count];
                var uniqueWorld=new HashSet<Vector3>();var uniquePlanar=new HashSet<Vector2>();
                for(int i=0;i<world.Count;i++)
                {
                    budget.Step();if(!uniqueWorld.Add(world[i])||!uniquePlanar.Add(theoretical[i]))return false;
                    planar[i]=new P2(Q.FromFloat(theoretical[i].x),Q.FromFloat(theoretical[i].y));exact[i]=new P3(world[i]);
                    projected[i]=new P2(exact[i].At(first),exact[i].At(second)*sign);
                }
                var indices=new List<int>(input.Count);
                foreach(int i in input){budget.Step();if(i<0||i>=world.Count)return false;indices.Add(i);}
                for(int t=0;t<indices.Count;t+=3)
                {
                    budget.Step();int a=indices[t],b=indices[t+1],c=indices[t+2];
                    if(Turn(planar[a],planar[b],planar[c])<=Q.Zero||Turn(projected[a],projected[b],projected[c])<=Q.Zero)return false;
                }
                var originalBoundary=Boundary(Edges(indices,budget),budget);var pinned=new HashSet<int>();
                foreach(var e in originalBoundary){budget.Step();pinned.Add(e.Item1);pinned.Add(e.Item2);}
                int removed=0;bool changed;
                do
                {
                    changed=false;var edges=Edges(indices,budget);
                    for(int vertex=0;vertex<world.Count;vertex++)
                    {
                        budget.Step();if(pinned.Contains(vertex))continue;
                        var star=new List<int>();var next=new Dictionary<int,int>();var incoming=new HashSet<int>();bool valid=true;
                        for(int t=0;t<indices.Count;t+=3)
                        {
                            budget.Step();int k=indices[t]==vertex?0:indices[t+1]==vertex?1:indices[t+2]==vertex?2:-1;
                            if(k<0)continue;star.Add(t);int a=indices[t+(k+1)%3],b=indices[t+(k+2)%3];
                            if(next.ContainsKey(a)||!incoming.Add(b)){valid=false;break;}next.Add(a,b);
                        }
                        if(!valid||star.Count<3||next.Count!=incoming.Count)continue;
                        int start=indices[star[0]]==vertex?indices[star[0]+1]:indices[star[0]];
                        var link=new List<int>();var visited=new HashSet<int>();int at=start;
                        do
                        {
                            budget.Step();if(!visited.Add(at)||!next.TryGetValue(at,out int following)){valid=false;break;}
                            link.Add(at);at=following;
                        }while(at!=start);
                        if(!valid||link.Count!=star.Count)continue;
                        var origin=exact[vertex];var plane=P3.Cross(exact[link[0]]-origin,exact[link[1]]-origin);
                        foreach(int id in link){budget.Step();if(!P3.Dot(plane,exact[id]-origin).IsZero){valid=false;break;}}
                        if(!valid||!Simple(link,planar,budget)||!Simple(link,projected,budget))continue;
                        var rest=new List<int>(link);var candidate=new List<int>();
                        while(rest.Count>3)
                        {
                            bool clipped=false;
                            for(int j=0;j<rest.Count;j++)
                            {
                                budget.Step();int a=rest[(j+rest.Count-1)%rest.Count],b=rest[j],c=rest[(j+1)%rest.Count];
                                if(Turn(planar[a],planar[b],planar[c])<=Q.Zero||Turn(projected[a],projected[b],projected[c])<=Q.Zero||
                                    edges.ContainsKey(Key(a,c))||!Runtime(world[a],world[b],world[c],normal,alignment))continue;
                                bool blocked=false;
                                foreach(int id in rest)
                                {
                                    budget.Step();if(id==a||id==b||id==c)continue;
                                    if(Inside(planar,a,b,c,id)||Inside(projected,a,b,c,id)){blocked=true;break;}
                                }
                                if(blocked)continue;
                                candidate.Add(a);candidate.Add(b);candidate.Add(c);rest.RemoveAt(j);clipped=true;break;
                            }
                            if(!clipped)break;
                        }
                        if(rest.Count!=3||Turn(planar[rest[0]],planar[rest[1]],planar[rest[2]])<=Q.Zero||
                            Turn(projected[rest[0]],projected[rest[1]],projected[rest[2]])<=Q.Zero||
                            !Runtime(world[rest[0]],world[rest[1]],world[rest[2]],normal,alignment))continue;
                        candidate.AddRange(rest);
                        Q before=Q.Zero,after=Q.Zero,worldBefore=Q.Zero,worldAfter=Q.Zero;
                        foreach(int t in star){budget.Step();before+=Area(planar,indices,t);worldBefore+=Area(projected,indices,t);}
                        for(int t=0;t<candidate.Count;t+=3){budget.Step();after+=Area(planar,candidate,t);worldAfter+=Area(projected,candidate,t);}
                        if(before!=after||worldBefore!=worldAfter||candidate.Count!=star.Count*3-6)continue;
                        var excluded=new HashSet<int>(star);var updated=new List<int>();
                        for(int t=0;t<indices.Count;t+=3){budget.Step();if(excluded.Contains(t))continue;updated.Add(indices[t]);updated.Add(indices[t+1]);updated.Add(indices[t+2]);}
                        updated.AddRange(candidate);indices=updated;removed++;changed=true;break;
                    }
                }while(changed);
                if(removed==0)return false;
                var finalBoundary=Boundary(Edges(indices,budget),budget);
                budget.Step(originalBoundary.Count+finalBoundary.Count);
                if(!originalBoundary.SetEquals(finalBoundary))return false;
                token.ThrowIfCancellationRequested();replacement=indices.ToArray();removedVertices=removed;return true;
            }
            catch(Rejected){token.ThrowIfCancellationRequested();return false;}
            finally{work=budget.Used;}
        }
        static bool Inside(P2[] p,int a,int b,int c,int point) => Turn(p[a],p[b],p[point])>=Q.Zero&&Turn(p[b],p[c],p[point])>=Q.Zero&&Turn(p[c],p[a],p[point])>=Q.Zero;
        static Q Area(P2[] p,List<int> indices,int t) => Turn(p[indices[t]],p[indices[t+1]],p[indices[t+2]]);
    }
}
