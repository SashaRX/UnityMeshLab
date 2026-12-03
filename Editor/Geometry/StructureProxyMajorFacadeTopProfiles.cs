using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static partial class StructureProxyMajorFacadeScaffold
    {
        sealed class TopFace
        {
            internal int SourceId;
            internal Vector2[] Points;
            internal double PlaneDistance;
        }
        readonly struct TopLine
        {
            internal readonly double X0,X1,Y0,Y1;
            internal TopLine(double x0,double x1,double y0,double y1){X0=x0;X1=x1;Y0=y0;Y1=y1;}
            internal double Height(double x)=>Y0+(Y1-Y0)*(x-X0)/(X1-X0);
        }
        static void RecoverBoundedTopProfiles(Context c,List<WallPanel> panels,Options options,Report report)
        {
            foreach(var panel in panels) {
                c.Work.Take();panel.BodyTop=panel.Top;panel.TopProfile=new[]{panel.A+c.Up*panel.Top,panel.B+c.Up*panel.Top};
                if(c.RecoveredBody||panel.InferredClosure||panel.TallNarrowReturn)continue;
                var tangent=(panel.B-panel.A).normalized;float width=(panel.B-panel.A).magnitude;
                var faces=ReadTopFaces(c,panel,tangent,width,options);if(faces.Count==0)continue;
                if(!SourceBodyTop(c,faces,panel,panels,width,options,out float body))continue;
                var raised=faces.Where(f=>f.Points.Max(p=>p.y)>body+options.MaximumHeightJoin).ToArray();if(raised.Length==0)continue;
                var raisedSpans=MergeSpans(raised.Select(f=>new HorizontalSpan(Math.Max(0,f.Points.Min(p=>p.x)),Math.Min(width,f.Points.Max(p=>p.x)))),0,c.Work);
                double raisedWidth=raisedSpans.Sum(s=>Math.Max(0,(double)s.High-s.Low));
                // Only a local raised envelope qualifies. A uniformly taller story is not a gable.
                if(raisedWidth<=0||raisedWidth>width*.8)continue;
                var chain=UpperSourceChain(c,raised,body,width);if(chain.Count<3||chain.Count>64)continue;
                var profile=chain.Select(p=>panel.A+tangent*p.x+c.Up*p.y).ToArray();
                profile[0]=panel.A+c.Up*chain[0].y;profile[profile.Length-1]=panel.B+c.Up*chain[chain.Count-1].y;
                var bound=BoundsOf(profile.Concat(new[]{panel.A+c.Up*panel.Bottom,panel.B+c.Up*panel.Bottom}).ToArray());
                if(Protected(bound,c.Policy.Regions))continue;
                double previous=(double)width*(panel.Top-panel.Bottom);
                panel.TopProfile=profile;panel.BodyTop=body;panel.Top=chain.Max(p=>p.y);
                panel.TopProfileSourceTriangleIds=raised.Select(f=>f.SourceId).Distinct().OrderBy(x=>x).ToArray();
                // These are real, complete source triangles used for the finite upper envelope.
                // Association does not independently authorize retiring any existing current patch.
                panel.SourceTriangleIds=panel.SourceTriangleIds.Concat(panel.TopProfileSourceTriangleIds).Distinct().OrderBy(x=>x).ToArray();
                panel.OwnerIds=panel.SourceTriangleIds.Select(id=>c.Source.FaceOwners[c.Sources[id]]).Distinct().OrderBy(x=>x).ToArray();
                panel.TopProfileEvidence="Dominant source horizontal wall station agrees with another facade; finite upper envelope of co-directed source wall-family triangles preserves the localized raised boundary. Windows and lower relief remain an explicit opaque-fill policy.";
                panel.MaximumTopProfileSourcePlaneDistance=raised.Max(f=>f.PlaneDistance);report.MaximumTopProfileSourcePlaneDistance=Math.Max(report.MaximumTopProfileSourcePlaneDistance,panel.MaximumTopProfileSourcePlaneDistance);
                panel.PanelArea=ProfileArea(panel,c.Up);report.BoundedTopProfiles++;
                report.RemovedUnsupportedUpperRectangleArea+=Math.Max(0,previous-panel.PanelArea);
            }
        }
        static List<TopFace> ReadTopFaces(Context c,WallPanel panel,Vector3 tangent,float width,Options options)
        {
            var result=new List<TopFace>();
            foreach(int owner in panel.OwnerIds)foreach(int face in c.OwnerFaces[owner]) {
                c.Work.Take();var p=Points(c.Source.Positions,c.Source.Indices,face);var cross=Vector3.Cross(p[1]-p[0],p[2]-p[0]);
                if(cross.magnitude*.5<options.MinimumFacadeArea*.01||Vector3.Dot(cross.normalized,panel.Normal)<.995f||p.Any(q=>Math.Abs(Vector3.Dot(q,panel.Normal)-panel.PlaneDistance)>options.PlaneGroupingDistance)||Protected(BoundsOf(p),c.Policy.Regions))continue;
                var xy=p.Select(q=>new Vector2(Vector3.Dot(q-panel.A,tangent),Vector3.Dot(q,c.Up))).ToArray();
                if(xy.Max(q=>q.x)<0||xy.Min(q=>q.x)>width||xy.Max(q=>q.y)<panel.Bottom)continue;
                result.Add(new TopFace{SourceId=c.Source.SourceTriangleIds[face],Points=xy,PlaneDistance=p.Max(q=>(double)Math.Abs(Vector3.Dot(q,panel.Normal)-panel.PlaneDistance))});
            }
            return result;
        }
        static bool SourceBodyTop(Context c,List<TopFace> faces,WallPanel panel,List<WallPanel> panels,float width,Options options,out float body)
        {
            body=panel.Top;var stations=new List<(float,float,float)>();
            foreach(var face in faces)for(int j=0;j<3;j++) {
                c.Work.Take();var a=face.Points[j];var b=face.Points[(j+1)%3];float low=Math.Max(0,Math.Min(a.x,b.x)),high=Math.Min(width,Math.Max(a.x,b.x)),height=(a.y+b.y)*.5f;
                if(high<=low||Math.Abs(a.y-b.y)>.03f||height<panel.Bottom+(panel.Top-panel.Bottom)*.7f)continue;
                stations.Add((height,low,high));
            }
            if(stations.Count==0)return false;var clusters=new List<List<(float,float,float)>>();
            foreach(var station in stations.OrderBy(s=>s.Item1)) {
                c.Work.Take();if(clusters.Count==0||station.Item1-clusters[clusters.Count-1][0].Item1>options.MaximumHeightJoin)clusters.Add(new List<(float,float,float)>());
                clusters[clusters.Count-1].Add(station);
            }
            var best=clusters.OrderByDescending(g=>g.Sum(s=>s.Item3-s.Item2)).First();
            double support=MergeSpans(best.Select(s=>new HorizontalSpan(s.Item2,s.Item3)),0,c.Work).Sum(s=>(double)s.High-s.Low);
            if(support<width*.5)return false;float median=best.OrderBy(s=>s.Item1).ElementAt(best.Count/2).Item1;
            var matching=panels.Where(p=>!ReferenceEquals(p,panel)&&p.Top-p.Bottom>=options.MinimumFacadeSpan*2&&Math.Abs(p.Top-median)<=options.MaximumHeightJoin&&Math.Abs(p.Bottom-panel.Bottom)<=options.MaximumHeightJoin).OrderBy(p=>Math.Abs(p.Top-median)).ToArray();
            if(matching.Length==0)return false;body=matching[0].Top;
            return panel.Top-body>options.MaximumHeightJoin;
        }
        static List<Vector2> UpperSourceChain(Context c,TopFace[] faces,float body,float width)
        {
            var lines=new List<TopLine>{new TopLine(0,width,body,body)};var xs=new List<double>{0,width};
            foreach(var face in faces)for(int j=0;j<3;j++) {
                c.Work.Take();var a=face.Points[j];var b=face.Points[(j+1)%3];if(a.x>b.x){var save=a;a=b;b=save;}
                if(b.x-a.x<1e-7)continue;double low=Math.Max(0,a.x),high=Math.Min(width,b.x);if(high<=low)continue;
                var line=new TopLine(a.x,b.x,a.y,b.y);lines.Add(new TopLine(low,high,line.Height(low),line.Height(high)));xs.Add(low);xs.Add(high);
            }
            for(int i=0;i<lines.Count;i++)for(int j=i+1;j<lines.Count;j++) {
                c.Work.Take();var a=lines[i];var b=lines[j];double low=Math.Max(a.X0,b.X0),high=Math.Min(a.X1,b.X1);if(high<=low)continue;
                double d0=a.Height(low)-b.Height(low),d1=a.Height(high)-b.Height(high);if(d0*d1>=0)continue;xs.Add(low+(high-low)*d0/(d0-d1));
            }
            var stations=new List<double>();foreach(double x in xs.OrderBy(x=>x)){c.Work.Take();if(stations.Count==0||x-stations[stations.Count-1]>1e-6)stations.Add(x);}
            var chain=new List<Vector2>();
            for(int i=0;i+1<stations.Count;i++) {
                c.Work.Take();double low=stations[i],high=stations[i+1],middle=(low+high)*.5;TopLine chosen=lines[0];double top=body;
                foreach(var line in lines){c.Work.Take();if(middle<line.X0||middle>line.X1)continue;double h=line.Height(middle);if(h>top){top=h;chosen=line;}}
                AddProfilePoint(chain,new Vector2((float)low,(float)Math.Max(body,chosen.Height(low))));
                AddProfilePoint(chain,new Vector2((float)high,(float)Math.Max(body,chosen.Height(high))));
            }
            // Remove only numerically collinear points. No silhouette-tolerance relaxation.
            bool changed=true;while(changed){changed=false;for(int i=1;i+1<chain.Count;i++){c.Work.Take();var a=chain[i-1];var b=chain[i];var d=chain[i+1];double cross=(double)(b.x-a.x)*(d.y-a.y)-(double)(b.y-a.y)*(d.x-a.x);if(Math.Abs(cross)<=1e-5*Math.Max(1,(d-a).magnitude)&&Vector2.Dot(b-a,d-b)>=0){chain.RemoveAt(i);changed=true;break;}}}
            return chain;
        }
        static void AddProfilePoint(List<Vector2> chain,Vector2 p){if(chain.Count==0||(chain[chain.Count-1]-p).sqrMagnitude>1e-12f)chain.Add(p);}
        static float EndpointTop(WallPanel panel,bool atA,Vector3 up)=>panel.TopProfile.Length<2?panel.Top:Vector3.Dot(panel.TopProfile[atA?0:panel.TopProfile.Length-1],up);
        static double ProfileArea(WallPanel panel,Vector3 up)
        {
            if(panel.TopProfile.Length<2)return (double)(panel.B-panel.A).magnitude*(panel.Top-panel.Bottom);double area=0;var tangent=(panel.B-panel.A).normalized;
            for(int i=0;i+1<panel.TopProfile.Length;i++){var a=panel.TopProfile[i];var b=panel.TopProfile[i+1];area+=Vector3.Dot(b-a,tangent)*((Vector3.Dot(a,up)+Vector3.Dot(b,up))*.5-panel.Bottom);}return area;
        }
        static bool ProfileTriangleCovered(Vector3[] points,WallPanel panel,Vector3 up,double reserve,Work work,double left=0,double right=0,double below=0)
        {
            var tangent=(panel.B-panel.A).normalized;double width=(panel.B-panel.A).magnitude;
            var triangle=points.Select(p=>((double)Vector3.Dot(p-panel.A,tangent),(double)Vector3.Dot(p,up))).ToList();
            if(triangle.Any(p=>p.Item1<-left-reserve||p.Item1>width+right+reserve||p.Item2<panel.Bottom-below-reserve))return false;
            if(left>0&&triangle.Any(p=>p.Item1<0&&p.Item2>EndpointTop(panel,true,up)+reserve))return false;
            if(right>0&&triangle.Any(p=>p.Item1>width&&p.Item2>EndpointTop(panel,false,up)+reserve))return false;
            // Check every triangle section, not just its original vertices: a triangle may cross
            // a low notch even when all three vertices are under separate high portions.
            for(int i=0;i+1<panel.TopProfile.Length;i++) {
                work.Take();var a=panel.TopProfile[i];var b=panel.TopProfile[i+1];double x0=Vector3.Dot(a-panel.A,tangent),x1=Vector3.Dot(b-panel.A,tangent);if(x1-x0<1e-6)continue;
                var polygon=ClipHorizontal(triangle,x0,true,work);polygon=ClipHorizontal(polygon,x1,false,work);double y0=Vector3.Dot(a,up),y1=Vector3.Dot(b,up);
                if(polygon.Any(p=>p.Item2>y0+(y1-y0)*(p.Item1-x0)/(x1-x0)+reserve))return false;
            }
            return true;
        }
        static void EmitProfilePanel(WallPanel panel,Vector3 up,Work work,List<Vector3> vertices,List<int> indices,List<string> ids,Dictionary<Vector3,int> shared)
        {
            if(panel.TopProfile.Length==2){var a=panel.A+up*panel.Bottom;var b=panel.B+up*panel.Bottom;Emit(a,b,panel.TopProfile[1],panel.Normal,panel.Id,vertices,indices,ids,shared);Emit(a,panel.TopProfile[1],panel.TopProfile[0],panel.Normal,panel.Id,vertices,indices,ids,shared);return;}
            // Raised architectural features have their own bounded cap. Their diagonals must
            // never fan through the entire multi-storey body. The body and cap use the same
            // exact base stations, so their common edges are indexed identically, without T joints.
            var tangent=(panel.B-panel.A).normalized;var stations=new List<Vector3>{panel.A+up*panel.BodyTop,panel.B+up*panel.BodyTop};
            var caps=new List<List<Vector3>>();int cursor=0;
            while(cursor<panel.TopProfile.Length) {
                work.Take();if(Vector3.Dot(panel.TopProfile[cursor],up)<=panel.BodyTop+1e-5f){cursor++;continue;}
                int first=cursor;while(cursor+1<panel.TopProfile.Length&&Vector3.Dot(panel.TopProfile[cursor+1],up)>panel.BodyTop+1e-5f){work.Take();cursor++;}
                int last=cursor,start=Math.Max(0,first-1),end=Math.Min(panel.TopProfile.Length-1,last+1);
                var left=CapBasePoint(panel,panel.TopProfile[start],tangent,up);var right=CapBasePoint(panel,panel.TopProfile[end],tangent,up);
                Require(Vector3.Dot(right-left,tangent)>1e-6f,"Raised facade cap has no finite horizontal span.");stations.Add(left);stations.Add(right);
                var ring=new List<Vector3>{left,right};for(int j=end;j>=start;j--){work.Take();var point=panel.TopProfile[j];if(!point.Equals(ring[ring.Count-1])&&!point.Equals(left))ring.Add(point);}
                Require(ring.Count>=3,"Raised facade cap has no finite polygon.");caps.Add(ring);cursor=last+1;
            }
            var ordered=stations.Distinct().OrderBy(p=>Vector3.Dot(p-panel.A,tangent)).ToArray();
            for(int i=0;i+1<ordered.Length;i++) {
                work.Take();var left=ordered[i];var right=ordered[i+1];if(Vector3.Dot(right-left,tangent)<=1e-6f)continue;
                var a=i==0?panel.A+up*panel.Bottom:left+up*(panel.Bottom-panel.BodyTop);
                var b=i+2==ordered.Length?panel.B+up*panel.Bottom:right+up*(panel.Bottom-panel.BodyTop);
                Emit(a,b,right,panel.Normal,panel.Id,vertices,indices,ids,shared);Emit(a,right,left,panel.Normal,panel.Id,vertices,indices,ids,shared);
            }
            foreach(var cap in caps)TriangulateProfilePolygon(cap,panel,tangent,up,work,vertices,indices,ids,shared);
        }
        static Vector3 CapBasePoint(WallPanel panel,Vector3 point,Vector3 tangent,Vector3 up)
        {
            double x=Vector3.Dot(point-panel.A,tangent),width=(panel.B-panel.A).magnitude;
            if(Math.Abs(x)<1e-6)return panel.A+up*panel.BodyTop;if(Math.Abs(x-width)<1e-6)return panel.B+up*panel.BodyTop;
            float height=Vector3.Dot(point,up);return Math.Abs(height-panel.BodyTop)<=1e-5?point:point+up*(panel.BodyTop-height);
        }
        static void TriangulateProfilePolygon(List<Vector3> ring,WallPanel panel,Vector3 tangent,Vector3 up,Work work,List<Vector3> vertices,List<int> indices,List<string> ids,Dictionary<Vector3,int> shared)
        {
            var xy=ring.Select(p=>new Vector2(Vector3.Dot(p-panel.A,tangent),Vector3.Dot(p,up))).ToArray();var remaining=Enumerable.Range(0,ring.Count).ToList();
            while(remaining.Count>3) {
                bool emitted=false;
                for(int i=0;i<remaining.Count;i++) {
                    work.Take();int ia=remaining[(i+remaining.Count-1)%remaining.Count],ib=remaining[i],ic=remaining[(i+1)%remaining.Count];var a=xy[ia];var b=xy[ib];var d=xy[ic];
                    if(Cross2(a,b,d)<=1e-9)continue;bool blocked=false;
                    foreach(int k in remaining){work.Take();if(k==ia||k==ib||k==ic)continue;var p=xy[k];if(Cross2(a,b,p)>=-1e-9&&Cross2(b,d,p)>=-1e-9&&Cross2(d,a,p)>=-1e-9){blocked=true;break;}}
                    if(blocked)continue;Emit(ring[ia],ring[ib],ring[ic],panel.Normal,panel.Id,vertices,indices,ids,shared);remaining.RemoveAt(i);emitted=true;break;
                }
                Require(emitted,"Bounded top-profile polygon could not be triangulated without degeneracy.");
            }
            Emit(ring[remaining[0]],ring[remaining[1]],ring[remaining[2]],panel.Normal,panel.Id,vertices,indices,ids,shared);
        }
        static double Cross2(Vector2 a,Vector2 b,Vector2 c)=>(double)(b.x-a.x)*(c.y-a.y)-(double)(b.y-a.y)*(c.x-a.x);
    }
}
