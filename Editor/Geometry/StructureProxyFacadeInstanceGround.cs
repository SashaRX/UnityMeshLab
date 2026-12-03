using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
namespace SashaRX.UnityMeshLab
{
    internal static partial class StructureProxyFacadeInstanceReplacement
    {
        internal sealed class GroundEvidence
        {
            public double OriginalBottom {get;} public double Ground {get;} public double WeightedSourceArea {get;} public double TangentCoverage {get;}
            public double GroundBandArea {get;} public double DirectProjectedSourceCoverageArea {get;} public double OpaqueNonDoorGapArea {get;} public double MaximumSourceNormalReach {get;}
            public IReadOnlyList<int> SourceTriangleIds {get;} public IReadOnlyList<StructureProxyRepeatedSourceEvidence.Certificate> BaseIdentityCertificates {get;}
            public IReadOnlyList<Vector3> GroundBandPositions {get;} public IReadOnlyList<int> GroundBandIndices {get;} public IReadOnlyList<Vector3> SourceProjectionPositions {get;} public IReadOnlyList<int> SourceProjectionIndices {get;}
            public string Policy=>"Existing R7 distributed source-ground mode: area-weighted .05m height bins, >=35% finite tangent interval coverage, >=.2m2 clipped source area; source holes outside the preserved doorway are explicit opaque policy fill, not raw full coverage. Every admitted base owner has an exact outside-preservation source witness. No base current geometry is retired by this proof.";
            internal GroundEvidence(object seal,double original,double ground,double weight,double coverage,Vector3[] band,int[] bandIndices,Vector3[] projected,int[] projectionIndices,int[] sources,StructureProxyRepeatedSourceEvidence.Certificate[] identities,double area,double uncovered,double reach)
            {Need(ReferenceEquals(seal,Seal),"Only the certified source-ground factory can create evidence.");OriginalBottom=original;Ground=ground;WeightedSourceArea=weight;TangentCoverage=coverage;GroundBandArea=area;OpaqueNonDoorGapArea=uncovered;DirectProjectedSourceCoverageArea=Math.Max(0,area-uncovered);MaximumSourceNormalReach=reach;SourceTriangleIds=Array.AsReadOnly((int[])sources.Clone());BaseIdentityCertificates=Array.AsReadOnly((StructureProxyRepeatedSourceEvidence.Certificate[])identities.Clone());GroundBandPositions=Array.AsReadOnly((Vector3[])band.Clone());GroundBandIndices=Array.AsReadOnly((int[])bandIndices.Clone());SourceProjectionPositions=Array.AsReadOnly((Vector3[])projected.Clone());SourceProjectionIndices=Array.AsReadOnly((int[])projectionIndices.Clone());}
        }
        sealed class GroundFragment {internal int Face,Owner,Source;internal double Low,High,Left,Right,Weight;internal Vector3[] Points;}
        static GroundEvidence ExtendCertifiedSourceGround(StructureProxyInput source,StructureProxySettings policy,StructureProxyFacadeInstanceTemplates.Domain domain,Vector3[] body,int[] bodyIndices,Options options,Budget work,CancellationToken token,out Vector3[] extended)
        {
            extended=null;var normal=domain.Normal;var up=(source.Up-normal*Vector3.Dot(source.Up,normal)).normalized;var tangent=Vector3.Cross(up,normal).normalized;double bottom=body.Min(p=>Dot(up,p)),low=body.Min(p=>Dot(tangent,p)),high=body.Max(p=>Dot(tangent,p));var bins=new Dictionary<int,List<GroundFragment>>();
            for(int face=0;face<source.Indices.Length/3;face++)
            {
                work.Take();var p=Tri(source.Positions,source.Indices,face);double y0=p.Min(v=>Dot(up,v)),y1=p.Max(v=>Dot(up,v));if(y0>=bottom-.3||y1>=bottom+.3)continue;var cross=Vector3.Cross(p[1]-p[0],p[2]-p[0]);double area=cross.magnitude*.5;if(area<=1e-10||Math.Abs(Vector3.Dot(cross.normalized,up))>.02||Vector3.Dot(cross.normalized,normal)<.99||p.Any(v=>Math.Abs(Dot(normal,v)-domain.PlaneDistance)>.75)||Protected(p,policy,true))continue;
                double a=p.Min(v=>Dot(tangent,v)),b=p.Max(v=>Dot(tangent,v));double overlap=Math.Min(high,b)-Math.Max(low,a);if(overlap<=0||b<=a)continue;int bin=(int)Math.Round(y0/.05);if(!bins.TryGetValue(bin,out var list))bins.Add(bin,list=new List<GroundFragment>());list.Add(new GroundFragment{Face=face,Owner=source.FaceOwners[face],Source=source.SourceTriangleIds[face],Low=y0,High=y1,Left=Math.Max(low,a),Right=Math.Min(high,b),Weight=area*overlap/(b-a),Points=p});
            }
            Need(bins.Count>0,"No source base-band vote for distributed ground.");var chosen=bins.OrderByDescending(b=>b.Value.Sum(v=>v.Weight)).ThenBy(b=>b.Key).First().Value;double weight=chosen.Sum(v=>v.Weight);var intervals=MergeGroundIntervals(chosen.Select(v=>new[]{v.Left,v.Right}).ToArray());double coverage=intervals.Sum(v=>v[1]-v[0])/(high-low);Need(weight>=.2&&coverage>=.35,"Distributed source-ground needs >=35% finite coverage and >=.2m2 area; a single small base fragment cannot move a wall.");
            double cumulative=0,ground=chosen[0].Low;foreach(var f in chosen.OrderBy(v=>v.Low)){work.Take();cumulative+=f.Weight;ground=f.Low;if(cumulative>=weight*.5)break;}Need(ground<bottom&&bottom-ground<=4,"Distributed source-ground height is outside the R7 bounded extension.");
            var byOwner=Enumerable.Range(0,source.FaceOwners.Length).GroupBy(f=>source.FaceOwners[f]).ToDictionary(g=>g.Key,g=>g.ToArray());var ownerBounds=byOwner.ToDictionary(p=>p.Key,p=>BoundsOf(p.Value.SelectMany(f=>Tri(source.Positions,source.Indices,f)).ToArray()));work.Take(source.FaceOwners.Length);var identities=new List<StructureProxyRepeatedSourceEvidence.Certificate>();
            foreach(int owner in chosen.Select(f=>f.Owner).Distinct().OrderBy(i=>i))
            {
                work.Take();Need(owner>=0&&owner<source.Owners.Length,"Unknown base-source owner.");var o=source.Owners[owner];bool passed=false;
                foreach(int witness in byOwner.Keys.Where(w=>w!=owner&&w>=0&&w<source.Owners.Length&&source.Owners[w].SourceMeshId==o.SourceMeshId&&source.Owners[w].GeometrySignature==o.GeometrySignature&&!Protected(ownerBounds[w],policy,false)).OrderBy(i=>i))
                {work.Take();bool ok=StructureProxyRepeatedSourceEvidence.TryCertify(source,owner,witness,work.Remaining,token,out var identity,out var report);work.Take(report.Work);if(!ok)continue;identities.Add(identity);passed=true;break;}
                Need(passed,"A distributed base fragment lacks complete exact source correspondence outside preservation; no protected ground grant.");
            }
            // Extend only bottom boundary segments that ALREADY belong to the admitted body.
            // The absent door span therefore remains absent down to the source ground station.
            var bottomIntervals=new List<double[]>();for(int face=0;face<bodyIndices.Length/3;face++){work.Take();var tri=Tri(body,bodyIndices,face);for(int e=0;e<3;e++){var a=tri[e];var b=tri[(e+1)%3];if(Math.Abs(Dot(up,a)-bottom)>options.NumericalReserve||Math.Abs(Dot(up,b)-bottom)>options.NumericalReserve)continue;double x=Dot(tangent,a),y=Dot(tangent,b);if(Math.Abs(x-y)>options.NumericalReserve)bottomIntervals.Add(new[]{Math.Min(x,y),Math.Max(x,y)});}}
            var spans=MergeGroundIntervals(bottomIntervals.ToArray());Need(spans.Length>0,"No admitted body bottom segments can be extended.");var band=new List<Vector3>();var bandIndices=new List<int>();
            Vector3 At(double x,double y)=>new Vector3((float)(normal.x*domain.PlaneDistance+tangent.x*x+up.x*y),(float)(normal.y*domain.PlaneDistance+tangent.y*x+up.y*y),(float)(normal.z*domain.PlaneDistance+tangent.z*x+up.z*y));
            foreach(var span in spans){var q=new[]{At(span[0],ground),At(span[1],ground),At(span[1],bottom),At(span[0],bottom)};if(Vector3.Dot(Vector3.Cross(q[1]-q[0],q[2]-q[0]),normal)<0)Array.Reverse(q);int offset=band.Count;band.AddRange(q);bandIndices.AddRange(new[]{offset,offset+1,offset+2,offset,offset+2,offset+3});}
            Need(!Protected(band.ToArray(),policy,true),"Distributed ground band intersects explicit exclusion.");var projection=chosen.SelectMany(f=>f.Points.Select(v=>Project(v,normal,domain.PlaneDistance))).ToArray();var projectionIndices=Enumerable.Range(0,projection.Length).ToArray();var finite=Prepare(projection,projectionIndices,options,work,token);double total=0,uncovered=0;for(int f=0;f<bandIndices.Count/3;f++){var tri=Tri(band.ToArray(),bandIndices.ToArray(),f);total+=Area(tri);Cover(finite,tri,options.NumericalReserve,false,work,token,out var proof);Need(Finite(proof.UncoveredProjectedArea),"Invalid finite ground source-gap measurement.");uncovered+=proof.UncoveredProjectedArea;}
            extended=body.Select(v=>Math.Abs(Dot(up,v)-bottom)<=options.NumericalReserve?At(Dot(tangent,v),ground):v).ToArray();double reach=chosen.SelectMany(f=>f.Points).Max(v=>Math.Abs(Dot(normal,v)-domain.PlaneDistance));return new GroundEvidence(Seal,bottom,ground,weight,coverage,band.ToArray(),bandIndices.ToArray(),projection,projectionIndices,chosen.Select(f=>f.Source).Distinct().OrderBy(i=>i).ToArray(),identities.ToArray(),total,uncovered,reach);
        }
        static double[][] MergeGroundIntervals(double[][] spans)
        {var merged=new List<double[]>();foreach(var span in spans.OrderBy(v=>v[0])){if(merged.Count==0||span[0]>merged[merged.Count-1][1])merged.Add((double[])span.Clone());else merged[merged.Count-1][1]=Math.Max(merged[merged.Count-1][1],span[1]);}return merged.ToArray();}
    }
}
