using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
namespace SashaRX.UnityMeshLab
{
    /// <summary>Intrinsic local-space facade classification shared by exact authored instances.
    /// Templates come from raw source, not a previously simplified proxy. This grants no protection
    /// exemption: consumers must separately prove finite current domains and context-specific joins.</summary>
    internal static class StructureProxyFacadeInstanceTemplates
    {
        internal const int Revision=2;
        static readonly object FactorySeal=new object();
        internal sealed class Options
        {
            public bool Enabled,AllowOpaqueFacadeFill;
            public float MinimumHeight=3,MinimumWidth=1,MaximumThicknessFraction=.02f,MinimumDominantAreaFraction=.3f,MaximumNormalRelief=.055f;
            public int MaximumWork=500000000,MaximumOwnerTriangles=20000;
            public StructureProxyRegion[] Regions=Array.Empty<StructureProxyRegion>();
        }
        internal sealed class Template
        {
            readonly Vector3[] positions;readonly int[] indices;
            internal string Id{get;}internal string SourceMeshId{get;}internal string GeometrySignature{get;}internal int ReferenceOwnerId{get;}
            internal Vector3[] LocalPositions=> (Vector3[])positions.Clone();internal int[] Indices=>(int[])indices.Clone();
            internal Vector3 LocalNormal{get;}internal Vector3 LocalUp{get;}internal Vector3 LocalTangent{get;}
            internal float LocalPlaneDistance{get;}internal float MinimumTangent{get;}internal float MaximumTangent{get;}internal float Bottom{get;}internal float Top{get;}internal float MaximumSourcePlaneDistance{get;}
            internal bool IntentionallyFilledOpenings=>true;
            internal Template(object seal,string id,StructureProxySourceOwner owner,int reference,Vector3 n,Vector3 up,Vector3 tangent,float d,float low,float high,float bottom,float top,float residual,Vector3[] p)
            {Need(ReferenceEquals(seal,FactorySeal),"Only the source classifier can construct a template.");Id=id;SourceMeshId=owner.SourceMeshId;GeometrySignature=owner.GeometrySignature;ReferenceOwnerId=reference;LocalNormal=n;LocalUp=up;LocalTangent=tangent;LocalPlaneDistance=d;MinimumTangent=low;MaximumTangent=high;Bottom=bottom;Top=top;MaximumSourcePlaneDistance=residual;positions=(Vector3[])p.Clone();indices=Enumerable.Range(1,p.Length-2).SelectMany(i=>new[]{0,i,i+1}).ToArray();}
        }
        internal sealed class Domain
        {
            readonly Vector3[] positions,coverage;readonly int[] indices,coverageIndices;readonly int[] sources;
            internal string Id{get;}internal int SourceOwnerId{get;}internal int ReferenceOwnerId=>Identity.ReferenceOwnerId;
            internal int[] SourceTriangleIds=>(int[])sources.Clone();internal Vector3[] Positions=>(Vector3[])positions.Clone();internal int[] Indices=>(int[])indices.Clone();
            internal Vector3[] CoveragePositions=>(Vector3[])coverage.Clone();internal int[] CoverageIndices=>(int[])coverageIndices.Clone();
            internal double MaximumCoverageRebindBound{get;}internal double CoverageRebindLimit{get;}
            internal Vector3 Normal{get;}internal float PlaneDistance{get;}internal Matrix4x4 LocalToCapture{get;}internal Bounds SourceBounds{get;}
            internal Template Template{get;}internal StructureProxyRepeatedSourceEvidence.Certificate Identity{get;}
            internal bool IntersectsProtection{get;}internal float MaximumNormalRelief{get;}internal string Policy=>"OpaqueSourceModule";
            internal Domain(object seal,string id,int owner,Template template,StructureProxyRepeatedSourceEvidence.Certificate identity,Matrix4x4 transform,Vector3[] p,Vector3[] capturedFootprint,int[] capturedIndices,double rebindBound,double rebindLimit,Bounds bounds,bool protection,float relief)
            {Need(ReferenceEquals(seal,FactorySeal),"Only the source classifier can construct a domain.");Id=id;SourceOwnerId=owner;Template=template;Identity=identity;LocalToCapture=transform;positions=(Vector3[])p.Clone();indices=template.Indices;coverage=(Vector3[])capturedFootprint.Clone();coverageIndices=(int[])capturedIndices.Clone();MaximumCoverageRebindBound=rebindBound;CoverageRebindLimit=rebindLimit;sources=identity.SourceTriangleIds.ToArray();SourceBounds=bounds;IntersectsProtection=protection;MaximumNormalRelief=relief;Normal=Vector3.Cross(p[1]-p[0],p[2]-p[0]).normalized;PlaneDistance=Vector3.Dot(Normal,p[0]);}
        }
        internal sealed class Candidate {internal Template[] Templates;internal Domain[] Domains;}
        [Serializable] internal sealed class Decision {public int ReferenceOwnerId;public string Identity,Reason;public bool Accepted;public int SourceInstances,AdmittedInstances;public float Width,Height,Thickness,SourceAreaFraction;}
        [Serializable] internal sealed class Report {public bool Completed;public string Reason;public long Work;public Decision[] Decisions=Array.Empty<Decision>();public int Templates,Domains;public string Scope="Exact source-local prototype classification with intentional opaque facade fill. No protected-face replacement, current-face provenance refinement, ground extension, joint movement or material bake is authorized by this result.";}
        sealed class Reject:Exception {internal Reject(string s):base(s){}}
        sealed class Work {internal long Used;readonly long max;readonly CancellationToken token;internal Work(long n,CancellationToken t){max=n;token=t;}internal void Take(long n=1){token.ThrowIfCancellationRequested();if(n<0||Used>max-n)throw new Reject("Facade template work budget exhausted.");Used+=n;}}
        internal static bool TryBuild(StructureProxyInput source,StructureProxyResult current,Options options,CancellationToken token,out Candidate candidate,out Report report)
        {
            candidate=null;report=new Report();var decisions=new List<Decision>();Work work=null;
            try {
                Need(options!=null&&options.Enabled&&options.AllowOpaqueFacadeFill,"Explicit source-template and opaque facade policy opt-ins required.");Need(options.MaximumWork>0&&options.MaximumOwnerTriangles>0&&options.MinimumHeight>=3&&options.MinimumWidth>=1&&options.MaximumThicknessFraction>0&&options.MaximumThicknessFraction<=.02f&&options.MinimumDominantAreaFraction>=.3f&&options.MaximumNormalRelief>=0&&options.MaximumNormalRelief<=.055f,"Invalid facade template policy.");
                Need(source?.Positions!=null&&source.Indices!=null&&source.SourceTriangleIds?.Length==source.Indices.Length/3&&source.FaceOwners?.Length==source.SourceTriangleIds.Length&&source.FaceLocalTriangleIds?.Length==source.SourceTriangleIds.Length&&source.Owners!=null,"Complete detached source identity is required.");Need(current?.Patches!=null&&current.PersistentEvidence?.PatchSourceTriangleIds?.Length==current.Patches.Length,"Current opaque support associations are required.");
                work=new Work(options.MaximumWork,token);var lookup=source.SourceTriangleIds.Select((id,i)=>(id,i)).ToDictionary(x=>x.id,x=>x.i);var byOwner=Enumerable.Range(0,source.FaceOwners.Length).GroupBy(f=>source.FaceOwners[f]).ToDictionary(g=>g.Key,g=>g.ToArray());
                var opaqueOwners=new HashSet<int>();for(int p=0;p<current.Patches.Length;p++){work.Take();string kind=current.Patches[p].GeometryKind;if(kind==null||!(kind.StartsWith("OpaquePersistentFacade",StringComparison.Ordinal)||kind=="DiagnosticMajorFacadeScaffold"))continue;foreach(int id in current.PersistentEvidence.PatchSourceTriangleIds[p]){work.Take();Need(lookup.TryGetValue(id,out int face),"Unknown current source support.");opaqueOwners.Add(source.FaceOwners[face]);}}
                var templates=new List<Template>();var domains=new List<Domain>();
                var groups=byOwner.Where(p=>p.Key>=0&&p.Key<source.Owners.Length&&p.Value.Length<=options.MaximumOwnerTriangles&&!string.IsNullOrWhiteSpace(source.Owners[p.Key].SourceMeshId)&&!string.IsNullOrWhiteSpace(source.Owners[p.Key].GeometrySignature)).GroupBy(p=>source.Owners[p.Key].SourceMeshId+"/"+source.Owners[p.Key].GeometrySignature).OrderBy(g=>g.Key,StringComparer.Ordinal);
                foreach(var group in groups){work.Take();var owners=group.Select(p=>p.Key).OrderBy(x=>x).ToArray();if(owners.Length<2||!owners.Any(opaqueOwners.Contains))continue;int reference=owners.Where(o=>opaqueOwners.Contains(o)&&!Protected(BoundsOf(Points(source,byOwner[o])),options.Regions)).DefaultIfEmpty(-1).First();if(reference<0)continue;var decision=new Decision{ReferenceOwnerId=reference,Identity=group.Key,SourceInstances=owners.Length};decisions.Add(decision);
                    if(!TryTemplate(source,reference,byOwner[reference],options,work,decision,out var template))continue;
                    foreach(int owner in owners){work.Take();if(!opaqueOwners.Contains(owner))continue;int witness=owner==reference?owners.First(o=>o!=owner):reference;
                        bool passed=StructureProxyRepeatedSourceEvidence.TryCertify(source,owner,witness,Math.Max(1,options.MaximumWork-(int)Math.Min(work.Used,int.MaxValue)),token,out var identity,out var evidence);work.Take(evidence.Work);if(!passed)continue;
                        var transform=source.Owners[owner].LocalToCapture;var p=template.LocalPositions.Select(transform.MultiplyPoint3x4).ToArray();Vector3 up=transform.MultiplyVector(template.LocalUp).normalized;if(Vector3.Dot(up,source.Up.normalized)<.99999f)continue;
                        var sourcePoints=Points(source,byOwner[owner]);var bounds=BoundsOf(sourcePoints);if(!TryRebindCoverage(sourcePoints,p,up,identity,work,token,out var captured,out var capturedIndices,out double rebind,out double limit))continue;domains.Add(new Domain(FactorySeal,"source-facade:"+owner,owner,template,identity,transform,p,captured,capturedIndices,rebind,limit,bounds,Protected(bounds,options.Regions),options.MaximumNormalRelief));decision.AdmittedInstances++;
                    }
                    if(decision.AdmittedInstances<2){domains.RemoveAll(d=>ReferenceEquals(d.Template,template));decision.Reason="Fewer than two current opaque source instances passed exact correspondence and captured-up consistency.";continue;}decision.Accepted=true;decision.Reason="One intrinsic raw-source wall template shared by all admitted exact instances; contextual protection and joins are separate.";templates.Add(template);
                }
                Need(domains.Count>0,"No repeated finite source facade family qualified.");candidate=new Candidate{Templates=templates.ToArray(),Domains=domains.ToArray()};report.Completed=true;report.Templates=templates.Count;report.Domains=domains.Count;report.Reason="Source templates selected without modifying current geometry.";return true;
            }catch(Reject e){report.Reason=e.Message;return false;}finally{report.Work=work?.Used??0;report.Decisions=decisions.ToArray();}
        }
        internal static bool ValidateBinding(StructureProxyInput source,Domain domain,int maximumWork,CancellationToken token,out string reason)
        {
            reason="Missing immutable module domain.";if(domain==null)return false;bool valid=StructureProxyRepeatedSourceEvidence.TryValidateInputBinding(source,domain.Identity,maximumWork,token,out var report);reason=report.Reason;return valid;
        }
        static bool TryTemplate(StructureProxyInput source,int owner,int[] faces,Options options,Work work,Decision report,out Template template)
        {
            template=null;var inverse=Inverse(source.Owners[owner].LocalToCapture);var local=faces.Select(f=>new[]{Local(source.Positions[source.Indices[f*3]],inverse),Local(source.Positions[source.Indices[f*3+1]],inverse),Local(source.Positions[source.Indices[f*3+2]],inverse)}).ToArray();var up=LocalVector(source.Up,inverse).normalized;
            double area=0;Vector3 normal=Vector3.zero;double best=0;foreach(var tri in local){work.Take();var cross=Vector3.Cross(tri[1]-tri[0],tri[2]-tri[0]);double a=cross.magnitude*.5;if(a>best&&Math.Abs(Vector3.Dot(cross.normalized,up))<.02){best=a;normal=cross.normalized;}}
            if(best<=0){report.Reason="No broad vertical source plane.";return false;}var sum=Vector3.zero;foreach(var tri in local){work.Take();var cross=Vector3.Cross(tri[1]-tri[0],tri[2]-tri[0]);if(Vector3.Dot(cross.normalized,normal)>.98f){sum+=cross;area+=cross.magnitude*.5;}}
            normal=(sum-up*Vector3.Dot(sum,up)).normalized;var tangent=Vector3.Cross(up,normal).normalized;var points=local.SelectMany(t=>t).ToArray();float low=points.Min(p=>Vector3.Dot(p,tangent)),high=points.Max(p=>Vector3.Dot(p,tangent)),bottom=points.Min(p=>Vector3.Dot(p,up)),top=points.Max(p=>Vector3.Dot(p,up)),d0=points.Min(p=>Vector3.Dot(p,normal)),d1=points.Max(p=>Vector3.Dot(p,normal));
            report.Width=high-low;report.Height=top-bottom;report.Thickness=d1-d0;report.SourceAreaFraction=(float)(area/(report.Width*report.Height));
            if(report.Width<options.MinimumWidth||report.Height<options.MinimumHeight||report.Thickness>Math.Min(report.Width,report.Height)*options.MaximumThicknessFraction||report.SourceAreaFraction<options.MinimumDominantAreaFraction){report.Reason="Source local width/height, thin-wall ratio or dominant vertical area gate failed.";return false;}
            double weighted=0,total=0;foreach(var tri in local){work.Take();var cross=Vector3.Cross(tri[1]-tri[0],tri[2]-tri[0]);float a=cross.magnitude*.5f;if(Vector3.Dot(cross.normalized,normal)<=.98f)continue;weighted+=a*tri.Average(p=>Vector3.Dot(p,normal));total+=a;}
            float d=(float)(weighted/total);var hull=ConvexOutline(points.Select(p=>new Vector2(Vector3.Dot(p,tangent),Vector3.Dot(p,up))).ToArray());Need(hull.Length>=3,"Degenerate source facade outline.");var positions=hull.Select(p=>normal*d+tangent*p.x+up*p.y).ToArray();if(Vector3.Dot(Vector3.Cross(positions[1]-positions[0],positions[2]-positions[0]),normal)<0)Array.Reverse(positions);
            template=new Template(FactorySeal,"facade-template:"+owner,source.Owners[owner],owner,normal,up,tangent,d,low,high,bottom,top,Math.Max(d-d0,d1-d),positions);return true;
        }
        static bool TryRebindCoverage(Vector3[] sourcePoints,Vector3[] canonical,Vector3 up,StructureProxyRepeatedSourceEvidence.Certificate identity,Work work,CancellationToken token,out Vector3[] captured,out int[] indices,out double bound,out double limit)
        {
            captured=null;indices=null;bound=0;double scale=identity.SourceAxisScales.Max();limit=Math.Min(1e-5,Math.Max(1e-7,identity.MaximumCaptureResidual*4+identity.MaximumLocalUncertainty*scale));
            var normal=Vector3.Cross(canonical[1]-canonical[0],canonical[2]-canonical[0]).normalized;var tangent=Vector3.Cross(up,normal).normalized;float d=Vector3.Dot(normal,canonical[0]);work.Take(sourcePoints.Length);var hull=ConvexOutline(sourcePoints.Select(p=>new Vector2(Vector3.Dot(p,tangent),Vector3.Dot(p,up))).ToArray());var target=hull.Select(p=>normal*d+tangent*p.x+up*p.y).ToArray();if(target.Length<3)return false;if(Vector3.Dot(Vector3.Cross(target[1]-target[0],target[2]-target[0]),normal)<0)Array.Reverse(target);
            var canonicalIndices=Enumerable.Range(1,canonical.Length-2).SelectMany(i=>new[]{0,i,i+1}).ToArray();var targetIndices=Enumerable.Range(1,target.Length-2).SelectMany(i=>new[]{0,i,i+1}).ToArray();var options=new StructureProxyFiniteSurfaceUnion.Options{NumericalReserve=1e-5,MaximumWork=100000};
            bool a=StructureProxyFiniteSurfaceUnion.TryPrepare(canonical,canonicalIndices,options,token,out var first,out var ar);work.Take(ar.Work);bool b=StructureProxyFiniteSurfaceUnion.TryPrepare(target,targetIndices,options,token,out var second,out var br);work.Take(br.Work);if(!a||!b||!ar.ConvexUnionCertified||!br.ConvexUnionCertified)return false;
            // Only the source-capture representation is rebound. Both finite convex footprints must
            // remain within the identity/float uncertainty, capped at ten micrometres. Current
            // geometry still uses STRICT footprint coverage against this actual captured boundary.
            bool forward=StructureProxyFiniteSurfaceUnion.TryCover(first,target,limit,true,token,out var ap);work.Take(ap.Work);bool reverse=StructureProxyFiniteSurfaceUnion.TryCover(second,canonical,limit,true,token,out var bp);work.Take(bp.Work);if(!forward||!reverse)return false;bound=Math.Max(ap.MaximumDistanceBound,bp.MaximumDistanceBound);captured=target;indices=targetIndices;return true;
        }
        static Vector2[] ConvexOutline(Vector2[] points)
        {
            var sorted=points.Distinct().OrderBy(p=>p.x).ThenBy(p=>p.y).ToArray();var lower=new List<Vector2>();foreach(var p in sorted){while(lower.Count>=2&&Cross(lower[lower.Count-2],lower[lower.Count-1],p)<=1e-10)lower.RemoveAt(lower.Count-1);lower.Add(p);}var upper=new List<Vector2>();for(int i=sorted.Length-1;i>=0;i--){var p=sorted[i];while(upper.Count>=2&&Cross(upper[upper.Count-2],upper[upper.Count-1],p)<=1e-10)upper.RemoveAt(upper.Count-1);upper.Add(p);}lower.RemoveAt(lower.Count-1);upper.RemoveAt(upper.Count-1);return lower.Concat(upper).ToArray();
        }
        static double Cross(Vector2 a,Vector2 b,Vector2 c)=>(double)(b.x-a.x)*(c.y-a.y)-(double)(b.y-a.y)*(c.x-a.x);
        static double[,] Inverse(Matrix4x4 m)
        {
            double a=m.m00,b=m.m01,c=m.m02,d=m.m10,e=m.m11,f=m.m12,g=m.m20,h=m.m21,i=m.m22,det=a*(e*i-f*h)-b*(d*i-f*g)+c*(d*h-e*g);Need(!double.IsNaN(det)&&!double.IsInfinity(det)&&det>1e-12,"A proper nonsingular source transform is required.");var r=new double[,]{{(e*i-f*h)/det,(c*h-b*i)/det,(b*f-c*e)/det,0},{(f*g-d*i)/det,(a*i-c*g)/det,(c*d-a*f)/det,0},{(d*h-e*g)/det,(b*g-a*h)/det,(a*e-b*d)/det,0}};for(int row=0;row<3;row++)r[row,3]=-r[row,0]*m.m03-r[row,1]*m.m13-r[row,2]*m.m23;return r;
        }
        static Vector3 Local(Vector3 p,double[,] m)=>new Vector3((float)(m[0,0]*p.x+m[0,1]*p.y+m[0,2]*p.z+m[0,3]),(float)(m[1,0]*p.x+m[1,1]*p.y+m[1,2]*p.z+m[1,3]),(float)(m[2,0]*p.x+m[2,1]*p.y+m[2,2]*p.z+m[2,3]));
        static Vector3 LocalVector(Vector3 p,double[,] m)=>new Vector3((float)(m[0,0]*p.x+m[0,1]*p.y+m[0,2]*p.z),(float)(m[1,0]*p.x+m[1,1]*p.y+m[1,2]*p.z),(float)(m[2,0]*p.x+m[2,1]*p.y+m[2,2]*p.z));
        static Vector3[] Points(StructureProxyInput source,int[] faces)=>faces.SelectMany(f=>new[]{source.Positions[source.Indices[f*3]],source.Positions[source.Indices[f*3+1]],source.Positions[source.Indices[f*3+2]]}).ToArray();
        static Bounds BoundsOf(Vector3[] p){var b=new Bounds(p[0],Vector3.zero);foreach(var v in p)b.Encapsulate(v);return b;}
        static bool Protected(Bounds b,StructureProxyRegion[] regions)=>regions!=null&&regions.Any(r=>(r.ProtectBoundary||r.ProtectOpenings||r.ExcludeGeometry)&&b.Intersects(r.Bounds));
        static void Need(bool condition,string message){if(!condition)throw new Reject(message);}
    }
}
