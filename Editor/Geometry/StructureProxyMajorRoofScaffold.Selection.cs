using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static partial class StructureProxyMajorRoofScaffold
    {
        static Part BuildRoof(StructureProxyInput input,SourceFace[] faces,Frame frame,Vector3[] wallRing,
            StructureProxySettings policy,Options options,Work work,Report report,out Vector3[] eaves)
        {
            eaves=null;Require(Convex(frame.Ring),"Global hip reconstruction requires a convex wall footprint; multi-wing roofs remain retained.");
            var groups=new List<PlaneGroup>();double cosine=Math.Cos(options.PlaneAngleDegrees*Math.PI/180),margin=frame.Scale*options.MaximumOverhangFraction;
            foreach(var face in faces) {
                work.Take();double up=Vector3.Dot(face.Normal,frame.Up);
                if(up<.2||up>.9995||face.MinimumHeight<-Math.Max(.1,frame.Scale*.025)||face.Area<frame.Area*.00001)continue;
                var midpoint=(face.A+face.B+face.C)/3;var projected=frame.Project(midpoint);
                if(!Inside(projected,frame.Ring)&&DistanceToRing(projected,frame.Ring)>margin)continue;
                double distance=Vector3.Dot(face.Normal,midpoint-frame.Origin);PlaneGroup matched=null;
                foreach(var group in groups) {work.Take();if(Vector3.Dot(group.Normal,face.Normal)>=cosine&&Math.Abs(Vector3.Dot(group.Normal,midpoint-frame.Origin)-group.Distance)<=options.PlaneDistanceTolerance){matched=group;break;}}
                if(matched==null){matched=new PlaneGroup{Normal=face.Normal,Distance=distance};groups.Add(matched);}
                matched.Faces.Add(face);matched.Area+=face.Area;
            }
            groups=groups.Where(g=>g.Area>=frame.Area*options.MinimumPlaneAreaFraction).OrderByDescending(g=>g.Area).ToList();
            Require(groups.Count>=2&&groups.Count<=8,"No small set of substantial source roof planes spans this footprint.");
            Require(groups.Sum(g=>g.Area)>=frame.Area*.55,"Major source roof planes do not cover enough of the footprint.");
            foreach(var group in groups) {
                var normal=Vector3.zero;var center=Vector3.zero;foreach(var face in group.Faces){normal+=face.Normal*(float)face.Area;center+=(face.A+face.B+face.C)*(float)(face.Area/3);}
                group.Normal=normal.normalized;center/=(float)group.Area;group.Distance=Vector3.Dot(group.Normal,center-frame.Origin);
                double up=Vector3.Dot(group.Normal,frame.Up);group.A=-Vector3.Dot(group.Normal,frame.U)/up;group.B=-Vector3.Dot(group.Normal,frame.V)/up;group.C=group.Distance/up;
            }
            var hull=Hull(groups.SelectMany(g=>g.Faces).SelectMany(f=>new[]{frame.Project(f.A),frame.Project(f.B),frame.Project(f.C)}),frame.Scale*1e-6);
            Require(hull.Count==wallRing.Length&&hull.Count>=3,"Source eave outline and shared wall ring have different corner structures; retain the complex roof.");
            double area=Math.Abs(SignedArea(hull));Require(area>=frame.Area*.6&&area<=frame.Area*1.6,"Source roof outline is incompatible with the wall footprint.");
            Require(hull.All(p=>Inside(p,frame.Ring)||DistanceToRing(p,frame.Ring)<=margin),"Source roof overhang is outside the diagnostic selector range.");
            ConstrainSharedEaves(groups,hull,frame,work,report);
            var mesh=new MeshBuilder(frame.Scale*1e-6);int visible=0;
            foreach(var group in groups) {
                var polygon=new List<P2>(hull);foreach(var other in groups)if(!ReferenceEquals(group,other)){work.Take();polygon=Clip(polygon,group.A-other.A,group.B-other.B,group.C-other.C);}
                if(polygon.Count<3||Math.Abs(SignedArea(polygon))<frame.Area*1e-6)continue;
                Require(group.Faces.All(f=>{
                    var q=frame.Project((f.A+f.B+f.C)/3);return group.Height(q)-groups.Min(g=>g.Height(q))<=Math.Max(options.PlaneDistanceTolerance*2,frame.Scale*1e-5);
                }),"Roof planes require separate finite wing domains; a global hip would distort the source.");
                var points=polygon.Select(p=>frame.Lift(p,group.Height(p))).ToArray();
                Require(!Protected(points,policy.Regions),"Major roof intersects rupture protection; retain it unchanged.");
                mesh.Polygon(points,frame.Up);visible++;
            }
            Require(visible==groups.Count,"Some selected roof planes disappear in the global envelope.");
            var selectedOwners=new HashSet<int>(groups.SelectMany(g=>g.Faces).Select(f=>f.Owner));
            var selected=faces.Where(f=>selectedOwners.Contains(f.Owner)).ToArray();
            Require(selected.All(f=>f.MinimumHeight>=-Math.Max(.1,frame.Scale*.025)),"A selected roof owner extends into a wall or another structural scope.");
            Require(!Protected(selected.SelectMany(f=>new[]{f.A,f.B,f.C}).ToArray(),policy.Regions),"Complete roof owner intersects protection; retain it unchanged.");
            var used=new HashSet<int>();eaves=new Vector3[wallRing.Length];
            for(int i=0;i<wallRing.Length;i++) {
                int best=Enumerable.Range(0,hull.Count).OrderBy(j=>(hull[j]-frame.Ring[i]).Length).First();
                Require(used.Add(best),"Roof eave corners cannot be matched one-to-one to shared wall corners.");
                var position=frame.Lift(hull[best],groups.Min(g=>g.Height(hull[best])));
                var shared=mesh.Points.OrderBy(p=>(p-position).sqrMagnitude).First();
                Require((shared-position).magnitude<=frame.Scale*1e-5,"A roof eave has no shared indexed roof vertex.");
                eaves[i]=shared;
            }
            var part=Finish("MajorHipRoof",mesh,selected);CountEdges(part.Indices,out int boundary,out int nonManifold);
            Require(nonManifold==0&&boundary==hull.Count,"Roof ridge/eave network has unmatched internal edges.");
            foreach(var group in groups)foreach(var face in group.Faces)foreach(var p in new[]{face.A,face.B,face.C})
                report.MaximumRoofPlaneResidual=Math.Max(report.MaximumRoofPlaneResidual,Math.Abs(Vector3.Dot(group.Normal,p-frame.Origin)-group.Distance));
            report.RoofPlanes=groups.Count;report.RoofTriangles=part.Indices.Length/3;report.SharedRidgeEdges=true;
            report.RoofDecision="Selected joined major source-plane hip with one shared ridge/eave vertex map. Source-owner detail is intentionally coarsened in this diagnostic.";return part;
        }
        static void ConstrainSharedEaves(List<PlaneGroup> groups,List<P2> hull,Frame frame,Work work,Report report)
        {
            // Separate least-squares plane fits do not agree at architectural eaves. Tiny
            // disagreement creates extra narrow cells, not a reason to widen a vertex weld.
            // Refit the complete hip jointly: one plane per eave edge, one common eave height,
            // source-derived inward slope. The change is separately measured and reported.
            Require(groups.Count==hull.Count,"A shared-eave hip requires one major source plane per outer edge.");
            var assignments=new int[groups.Count];var used=new HashSet<int>();double commonHeight=0,totalArea=0;
            for(int i=0;i<groups.Count;i++){
                var group=groups[i];var gradient=new P2(group.A,group.B);double best=-1;int chosen=-1;
                for(int edge=0;edge<hull.Count;edge++){
                    work.Take();var d=hull[(edge+1)%hull.Count]-hull[edge];var inward=new P2(-d.Y,d.X)*(1/d.Length);double alignment=Dot(gradient,inward)/gradient.Length;
                    if(alignment>best){best=alignment;chosen=edge;}
                }
                Require(best>.985&&used.Add(chosen),"Major source slopes do not form one coherent hip around the eave outline.");
                assignments[i]=chosen;commonHeight+=(group.Height(hull[chosen])+group.Height(hull[(chosen+1)%hull.Count]))*.5*group.Area;totalArea+=group.Area;
            }
            commonHeight/=totalArea;
            for(int i=0;i<groups.Count;i++){
                var group=groups[i];int edge=assignments[i];var origin=hull[edge];var d=hull[(edge+1)%hull.Count]-origin;var inward=new P2(-d.Y,d.X)*(1/d.Length);
                double numerator=0,denominator=0;
                foreach(var face in group.Faces)foreach(var p in new[]{face.A,face.B,face.C}){
                    work.Take();double distance=Dot(frame.Project(p)-origin,inward);numerator+=face.Area*distance*(frame.Elevation(p)-commonHeight);denominator+=face.Area*distance*distance;
                }
                Require(denominator>frame.Area*1e-10,"Source roof plane has no inward span.");double slope=numerator/denominator;Require(slope>0,"Source roof slopes away from the shared ridge.");
                double a=slope*inward.X,b=slope*inward.Y,c=commonHeight-a*origin.X-b*origin.Y;
                foreach(var face in group.Faces)foreach(var p in new[]{face.A,face.B,face.C}){var q=frame.Project(p);report.MaximumSharedEaveRefit=Math.Max(report.MaximumSharedEaveRefit,Math.Abs(a*q.X+b*q.Y+c-group.Height(q)));}
                group.A=a;group.B=b;group.C=c;group.Normal=(frame.Up-frame.U*(float)a-frame.V*(float)b).normalized;group.Distance=c*Vector3.Dot(group.Normal,frame.Up);
            }
            report.SharedEavePlaneRefit=true;
        }
        static Part BuildEaveClosure(Vector3[] wallRing,Vector3[] eaves,Frame frame,StructureProxySettings policy,Work work)
        {
            Require(wallRing.Length==eaves.Length,"Cannot connect different wall/eave corner structures.");
            var mesh=new MeshBuilder(frame.Scale*1e-6);
            for(int i=0;i<wallRing.Length;i++){
                work.Take();int next=(i+1)%wallRing.Length;var points=new[]{wallRing[i],wallRing[next],eaves[next],eaves[i]};
                Require(!Protected(points,policy.Regions),"Eave closure would intersect protection.");
                var outward=(wallRing[i]+wallRing[next])*.5f-wallRing.Aggregate(Vector3.zero,(a,b)=>a+b)/wallRing.Length;outward-=frame.Up*Vector3.Dot(outward,frame.Up);
                mesh.Polygon(points,outward-frame.Up*.01f);
            }
            return Finish("MajorEaveClosure",mesh,Array.Empty<SourceFace>());
        }
        sealed class CorniceOwner
        {
            internal int Edge;
            internal SourceFace[] Faces;
            internal double Top,Outward,Weight;
        }
        static Part[] BuildCornice(StructureProxyInput input,SourceFace[] faces,Frame frame,Vector3[] wallRing,Vector3[] eaves,
            StructureProxySettings policy,Options options,Work work,Report report,out Vector3[] outerRing)
        {
            outerRing=null;double margin=frame.Scale*options.MaximumOverhangFraction;
            double buildingHeight=faces.Max(f=>f.MaximumHeight)-faces.Min(f=>f.MinimumHeight);
            double maximumThickness=Math.Min(frame.Scale*.12,buildingHeight*.1),sign=Math.Sign(SignedArea(frame.Ring));
            var selected=new List<CorniceOwner>();
            foreach(var owner in faces.GroupBy(f=>f.Owner)) {
                work.Take();var complete=owner.ToArray();double bottom=complete.Min(f=>f.MinimumHeight),top=complete.Max(f=>f.MaximumHeight);
                if(top-bottom>maximumThickness||bottom<-maximumThickness||top<-maximumThickness*.15||top>maximumThickness*2)continue;
                var points=complete.SelectMany(f=>new[]{f.A,f.B,f.C}).ToArray();if(Protected(points,policy.Regions))continue;
                double horizontal=complete.Where(f=>Math.Abs(Vector3.Dot(f.Normal,frame.Up))>.85).Sum(f=>f.Area);
                if(horizontal<complete.Sum(f=>f.Area)*.15)continue;
                var projected=points.Select(frame.Project).ToArray();var center=new P2(projected.Average(p=>p.X),projected.Average(p=>p.Y));
                int best=-1;double nearest=double.PositiveInfinity,outward=0;
                for(int edge=0;edge<frame.Ring.Length;edge++) {
                    work.Take();var origin=frame.Ring[edge];var axis=frame.Ring[(edge+1)%frame.Ring.Length]-origin;double length=axis.Length;axis=axis*(1/length);var normal=new P2(axis.Y,-axis.X)*sign;
                    double at=Dot(center-origin,axis),distance=Math.Abs(Dot(center-origin,normal));
                    if(at<-margin||at>length+margin||distance>margin||distance>=nearest)continue;
                    var along=projected.Select(p=>Dot(p-origin,axis)).ToArray();var across=projected.Select(p=>Dot(p-origin,normal)).ToArray();
                    if(along.Max()-along.Min()<frame.Scale*.035||across.Max()-across.Min()>margin*1.5||along.Max()-along.Min()<(across.Max()-across.Min())*2)continue;
                    if(across.Max()<-frame.Scale*.005||across.Max()>margin)continue;
                    best=edge;nearest=distance;outward=Math.Max(0,across.Max());
                }
                if(best>=0)selected.Add(new CorniceOwner{Edge=best,Faces=complete,Top=top,Outward=outward,Weight=horizontal});
            }
            Require(selected.Count>0,"No complete thin source cornice owners meet the shared wall eaves.");
            // Long thin rooftop railings can share the cornice footprint. The broad horizontal
            // molding area, rather than the highest outlier, determines the actual cornice level.
            double levelTolerance=Math.Max(options.PlaneDistanceTolerance,maximumThickness*.15);
            CorniceOwner dominant=null;double strongest=-1;
            foreach(var level in selected){double weight=0;foreach(var other in selected){work.Take();if(Math.Abs(level.Top-other.Top)<=levelTolerance)weight+=other.Weight;}if(weight>strongest){strongest=weight;dominant=level;}}
            selected=selected.Where(o=>Math.Abs(o.Top-dominant.Top)<=levelTolerance).ToList();
            var offsets=new double[frame.Ring.Length];
            for(int i=0;i<offsets.Length;i++){var owners=selected.Where(o=>o.Edge==i).ToArray();offsets[i]=owners.Length==0?0:owners.Max(o=>o.Outward);}
            // Missing corners inherit only a source-derived neighboring width; the edge itself is
            // still retained when no complete source cornice owner supports it.
            double fallback=offsets.Where(x=>x>0).DefaultIfEmpty(0).Max();Require(fallback>frame.Scale*1e-6,"No outward cornice width is supported by source geometry.");
            for(int i=0;i<offsets.Length;i++)if(offsets[i]<=frame.Scale*1e-6){
                if(eaves!=null&&eaves.Length==wallRing.Length){
                    int next=(i+1)%offsets.Length;var direction=frame.Ring[next]-frame.Ring[i];var outward=new P2(direction.Y,-direction.X)*(sign/direction.Length);
                    double roofOffset=(Dot(frame.Project(eaves[i])-frame.Ring[i],outward)+Dot(frame.Project(eaves[next])-frame.Ring[next],outward))*.5;
                    offsets[i]=Math.Max(0,roofOffset);report.MaximumUnattributedCorniceBeyondEave=Math.Max(report.MaximumUnattributedCorniceBeyondEave,Math.Max(0,offsets[i]-roofOffset));
                }else offsets[i]=fallback;
            }
            var outer=Offset(frame.Ring,offsets);double topHeight=selected.Max(o=>o.Top);
            outerRing=outer.Select(p=>frame.Lift(p,topHeight)).ToArray();MeasureCorniceOutline(outer,faces,frame,work,report);var parts=new List<Part>();
            for(int edge=0;edge<frame.Ring.Length;edge++) {
                work.Take();int next=(edge+1)%frame.Ring.Length;var owners=selected.Where(o=>o.Edge==edge).ToArray();
                if(owners.Length==0&&eaves==null){report.SkippedCorniceEdges++;continue;}
                var a=wallRing[edge];var b=wallRing[next];var c=frame.Lift(outer[next],0);var d=frame.Lift(outer[edge],0);
                var upperA=eaves!=null&&eaves.Length==wallRing.Length?eaves[edge]:frame.Lift(frame.Ring[edge],topHeight);
                var upperB=eaves!=null&&eaves.Length==wallRing.Length?eaves[next]:frame.Lift(frame.Ring[next],topHeight);
                var upperC=outerRing[next];var upperD=outerRing[edge];
                if(Protected(new[]{a,b,c,d,upperA,upperB,upperC,upperD},policy.Regions)){report.SkippedCorniceEdges++;continue;}
                var mesh=new MeshBuilder(frame.Scale*1e-6);var outward=frame.Lift(new P2((outer[edge].X+outer[next].X-frame.Ring[edge].X-frame.Ring[next].X)*.5,(outer[edge].Y+outer[next].Y-frame.Ring[edge].Y-frame.Ring[next].Y)*.5),0)-frame.Origin;
                mesh.Polygon(new[]{a,b,c,d},-frame.Up);mesh.Polygon(new[]{d,c,upperC,upperD},outward);mesh.Polygon(new[]{upperD,upperC,upperB,upperA},frame.Up);
                // Without a new roof this is a closed-section cornice, not a hidden claim that
                // the old roof meets its upper inside edge. Retained contacts need assembly QA.
                if(eaves==null)mesh.Polygon(new[]{upperA,upperB,b,a},-outward);
                var part=Finish(owners.Length==0?"MajorEaveClosure":"MajorCorniceBand",mesh,owners.SelectMany(o=>o.Faces));parts.Add(part);report.CorniceTriangles+=part.Indices.Length/3;if(owners.Length==0)report.UnattributedClosureTriangles+=part.Indices.Length/3;
            }
            Require(parts.Count>0,"Every proposed cornice edge intersects protection or lacks complete source support.");
            report.CorniceDecision="Selected simple shared-corner cornice bands from complete source owners; protected or unsupported edges stay retained. Retained-to-new seam contact is not certified. Roof-enabled missing-source edges are explicit un-attributed connector strips.";return parts.ToArray();
        }
    }
}






