using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using Q = SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;
using Aperture = SashaRX.UnityMeshLab.StructureProxyApertureGuard;

namespace SashaRX.UnityMeshLab
{
    internal static partial class StructureProxyMeasuredProfile
    {
        internal sealed class ContactCorrection
        {
            internal Vector3 Original,Corrected;
            internal double Gap;
        }
        internal sealed class ProtectedDiagnostic
        {
            internal DiagnosticGeometry Geometry;
            internal JointDiagnostic Joint;
            internal Aperture.SourceApertureResult Apertures;
            internal ContactCorrection[] Corrections;
            internal double MaximumSeamGap;
            internal int Work;
        }
        sealed class ProtectionSource
        {
            internal Vector3[] Positions;
            internal int[] Indices;
            internal Aperture.Chart[] Charts;
            internal Aperture.SourceMouth[] Mouths;
            internal Dictionary<Vector3,Vector3> Contacts;
        }
        internal static bool TryBuildProtectedJointDiagnostic(StructureProxyInput input,StructureProxyResult primary,
            StructureProxyInstancePrimitiveCandidate measuredOwner,IReadOnlyList<StructureProxyInstancePrimitiveCandidate> acceptedSupports,
            StructureProxySettings settings,CancellationToken token,out ProtectedDiagnostic diagnostic,out string reason)
        {
            diagnostic=null;reason=null;
            if(!TryConstructProfileDiagnostic(input,primary,measuredOwner,acceptedSupports,settings,token,out var geometry,out reason))return false;
            try {
                var c=geometry.Contours.Data;var source=ProtectionAuthority(geometry);
                diagnostic=new ProtectedDiagnostic{Geometry=geometry,Corrections=Array.Empty<ContactCorrection>()};
                int maximumCorrections=Math.Min(64,source.Contacts.Count*4);
                for(int attempt=0;;attempt++) {
                    c.Check();
                    var result=Aperture.CertifySourceSections(source.Positions,source.Indices,geometry.Mesh.Positions,geometry.Mesh.Indices,
                        source.Charts,source.Mouths,settings.MaxPlaneComparisons-c.Work,token);
                    c.Check(result.Work);diagnostic.Apertures=result;diagnostic.Work=c.Work;
                    if(result.Passed)break;
                    if(attempt>=maximumCorrections||!CorrectProtectedContacts(geometry,source,result,out geometry))
                        throw new Rejected("Protected source aperture/section rejected: "+result.Reason);
                    diagnostic.Geometry=geometry;
                }
                diagnostic.Corrections=source.Contacts.Where(p=>!p.Key.Equals(p.Value)).Select(p=>new ContactCorrection{
                    Original=p.Key,Corrected=p.Value,Gap=ContactGapUpper(p.Key,p.Value)}).ToArray();
                diagnostic.MaximumSeamGap=diagnostic.Corrections.Length==0?0:diagnostic.Corrections.Max(p=>p.Gap);
                if(!TryCertifyGeometryDiagnostic(geometry,settings,token,out var proof,out reason))return false;
                if(!TryCertifyJointDiagnostic(proof,primary,acceptedSupports,settings,token,out var joint,out reason))return false;
                diagnostic.Joint=joint;diagnostic.Work=joint.Work;return true;
            } catch(Rejected ex){reason=ex.Message;return false;}
              catch(StructureProxyExactGeometry.ProofRejectedException ex){reason=ex.Message;return false;}
              catch(OperationCanceledException) when(token.IsCancellationRequested){reason="Cancelled.";return false;}
        }
        static Q[] ExactPoint(Vector3 p)=>new[]{Q.FromFloat(p.x),Q.FromFloat(p.y),Q.FromFloat(p.z)};
        static Q[] ExactSubtract(Q[] a,Q[] b)=>new[]{a[0]-b[0],a[1]-b[1],a[2]-b[2]};
        static Q[] ExactCross(Q[] a,Q[] b)=>new[]{a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0]};
        static Q ExactDot(Q[] a,Q[] b)=>a[0]*b[0]+a[1]*b[1]+a[2]*b[2];
        static Q[,] ExactCanonicalInverse(Context c)
        {
            var a=new Q[3,6];
            for(int r=0;r<3;r++)for(int k=0;k<3;k++){a[r,k]=Q.FromDouble(c.M[r,k]);a[r,k+3]=r==k?1:0;}
            for(int k=0;k<3;k++) {
                int pivot=k;while(pivot<3&&a[pivot,k].IsZero)pivot++;
                if(pivot==3)throw new Rejected("Singular exact measured source chart.");
                for(int j=0;j<6;j++){var swap=a[k,j];a[k,j]=a[pivot,j];a[pivot,j]=swap;}
                Q scale=a[k,k];for(int j=0;j<6;j++)a[k,j]/=scale;
                for(int r=0;r<3;r++)if(r!=k){scale=a[r,k];for(int j=0;j<6;j++)a[r,j]-=scale*a[k,j];}
            }
            var result=new Q[3,3];int[] axes={c.L,c.U,c.Z};
            for(int r=0;r<3;r++)for(int j=0;j<3;j++)result[r,j]=a[axes[r],j+3]*(r==2?c.Sign:1);
            return result;
        }
        static ProtectionSource ProtectionAuthority(DiagnosticGeometry geometry)
        {
            var e=geometry.Contours;var c=e.Data;var positions=new List<Vector3>();var indices=new List<int>();
            var vertices=new Dictionary<Vector3,int>();var faces=new Dictionary<int,int>();
            int ownerFaces=0;foreach(int owner in c.Input.FaceOwners){c.Check();if(owner==c.Owner.OwnerId)ownerFaces++;}
            if(ownerFaces!=c.Faces.Count)throw new Rejected("Degenerate or incomplete owner source cannot authorize protected sections.");
            foreach(var face in c.Faces) {
                c.Check();faces.Add(face.Input,indices.Count/3);
                for(int k=0;k<3;k++) {
                    var point=c.Input.Positions[c.Input.Indices[face.Input*3+k]];
                    if(!vertices.TryGetValue(point,out int id)){id=positions.Count;positions.Add(point);vertices.Add(point,id);}indices.Add(id);
                }
            }
            int[] Chain(int[] chain)=>chain.Select(v=>vertices[c.Vertices[v].Capture]).ToArray();
            var mouths=e.Rims.Select(r=>new Aperture.SourceMouth(Chain(r.High),Chain(r.Low),r.Faces.Select(f=>faces[c.Faces[f].Input]).ToArray())).ToArray();
            var inverse=ExactCanonicalInverse(c);
            Q[] Row(int row)=>new[]{inverse[row,0],inverse[row,1],inverse[row,2]};
            Q[] Local(Vector3 p){var q=ExactPoint(p);return new[]{ExactDot(Row(0),q),ExactDot(Row(1),q),ExactDot(Row(2),q)};}
            Aperture.Chart Chart(Q[] u,Q[] v)=>new Aperture.Chart(u[0],u[1],u[2],v[0],v[1],v[2]);
            var charts=new List<Aperture.Chart>{Chart(Row(0),Row(2))};
            // Physical band directions come from complete own-source oriented area sums.
            // Translation is irrelevant to a shared exact linear projection.
            foreach(string name in new[]{"bevel","front"}) {
                var domain=geometry.Domains.SingleOrDefault(d=>d.Kind==name);if(domain==null)continue;
                var sum=new Q[3];var normals=new List<Q[]>();
                foreach(int inputFace in domain.InputTriangleIndices) {
                    c.Check();var face=c.Faces[c.InputFaces[inputFace]];
                    var p=face.V.Select(v=>Local(c.Vertices[v].Capture)).ToArray();
                    var normal=ExactCross(ExactSubtract(p[1],p[0]),ExactSubtract(p[2],p[0]));normals.Add(normal);
                    for(int k=0;k<3;k++)sum[k]+=normal[k];
                }
                if(sum[2].Sign<=0||normals.Any(n=>(n[1]*sum[1]+n[2]*sum[2]).Sign<=0))
                    throw new Rejected("Ambiguous physical source band projection.");
                var v=new Q[3];for(int k=0;k<3;k++)v[k]=sum[2]*inverse[1,k]-sum[1]*inverse[2,k];
                charts.Add(Chart(Row(0),v));
            }
            charts.Add(Chart(Row(1),Row(2)));
            var contacts=new Dictionary<Vector3,Vector3>();
            foreach(var support in c.Supports)if(support.TopVertices!=null)foreach(int id in support.TopVertices) {
                c.Check();if(c.Vertices[id].Immutable||e.Rims.Any(r=>r.High.Contains(id)))continue;
                var p=c.Vertices[id].Capture;contacts[p]=p;
            }
            return new ProtectionSource{Positions=positions.ToArray(),Indices=indices.ToArray(),Charts=charts.ToArray(),Mouths=mouths,Contacts=contacts};
        }
        static bool CorrectProtectedContacts(DiagnosticGeometry geometry,ProtectionSource source,Aperture.SourceApertureResult result,
            out DiagnosticGeometry corrected)
        {
            corrected=geometry;var c=geometry.Contours.Data;Q[] normal;Q offset;bool strict;
            var eligible=new HashSet<Vector3>();
            if(result.CandidateTriangleIndex<0||result.CandidateTriangleIndex>=geometry.Mesh.Indices.Length/3)return false;
            if(result.MouthIndex>=0) {
                if(result.MouthIndex>=source.Mouths.Length)return false;var mouth=source.Mouths[result.MouthIndex];
                var a=ExactPoint(source.Positions[mouth.BoundaryA[0]]);var b=ExactPoint(source.Positions[mouth.BoundaryA.Last()]);
                var d=ExactPoint(source.Positions[mouth.BoundaryB[0]]);normal=ExactCross(ExactSubtract(b,a),ExactSubtract(d,a));offset=ExactDot(normal,a);
                int side=0;
                foreach(int face in mouth.SourceTriangleIndices)for(int k=0;k<3;k++) {
                    c.Check();int sign=(ExactDot(normal,ExactPoint(source.Positions[source.Indices[face*3+k]]))-offset).Sign;
                    if(sign!=0){if(side!=0&&side!=sign)return false;side=sign;}
                }
                if(side==0)return false;if(side<0){for(int k=0;k<3;k++)normal[k]=-normal[k];offset=-offset;}
                var rim=geometry.Contours.Rims[result.MouthIndex];var support=c.Supports.Single(s=>s.Index==rim.SupportIndex);
                eligible.Add(c.Vertices[support.TopVertices[0]].Capture);eligible.Add(c.Vertices[support.TopVertices.Last()].Capture);strict=true;
            } else {
                if(result.ChartIndex<0||result.ChartIndex>=source.Charts.Length||result.BoundarySourceTriangleIndex<0)return false;
                var chart=source.Charts[result.ChartIndex];Q du=result.BoundaryBU-result.BoundaryAU,dv=result.BoundaryBV-result.BoundaryAV;
                normal=new[]{du*chart.VX-dv*chart.UX,du*chart.VY-dv*chart.UY,du*chart.VZ-dv*chart.UZ};
                offset=du*result.BoundaryAV-dv*result.BoundaryAU;strict=false;
                for(int k=0;k<3;k++) {
                    var point=geometry.Mesh.Positions[geometry.Mesh.Indices[result.CandidateTriangleIndex*3+k]];
                    if((ExactDot(normal,ExactPoint(point))-offset).Sign>=0)continue;
                    var original=source.Contacts.Where(p=>p.Value.Equals(point)).Select(p=>p.Key).ToArray();
                    if(original.Length!=1)return false;eligible.Add(original[0]);
                }
            }
            var changes=new Dictionary<Vector3,Vector3>();
            foreach(var original in eligible) {
                c.Check();if(!source.Contacts.TryGetValue(original,out var current))return false;
                if(!TrySourceHalfspaceContactCorrection(original,current,normal,offset,strict,out var next,out _,out _))return false;
                if(!next.Equals(current)){changes.Add(current,next);source.Contacts[original]=next;}
            }
            if(changes.Count==0)return false;
            var domains=new List<StructureProxyInstancePrimitiveCandidate>();var allFaces=new List<int[]>();var allClaims=new List<int[]>();
            foreach(var domain in geometry.Domains) {
                var faces=new List<int[]>();var claims=new List<int[]>();
                for(int i=0;i<domain.Indices.Length;i+=3) {
                    c.Check();var old=Enumerable.Range(0,3).Select(k=>domain.Positions[domain.Indices[i+k]]).ToArray();
                    var expected=Cross(new D(old[1])-new D(old[0]),new D(old[2])-new D(old[0]));
                    if(expected.Length<=0)return false;expected=expected*(1/expected.Length);
                    var face=old.Select(p=>c.Vertex(changes.TryGetValue(p,out var replacement)?replacement:p)).ToArray();
                    ValidateCaptureFacing(c,face,expected);faces.Add(face);claims.Add((int[])domain.TriangleInputTriangleIndices[i/3].Clone());
                }
                domains.Add(DiagnosticCandidate(c,domain.Kind,faces,claims));allFaces.AddRange(faces);allClaims.AddRange(claims);
            }
            corrected=new DiagnosticGeometry{Mesh=DiagnosticCandidate(c,geometry.Mesh.Kind,allFaces,allClaims),Domains=domains.ToArray(),
                Contours=geometry.Contours,Stage="protected-profile-shell",RoofSupportedBoundary=geometry.RoofSupportedBoundary,PrimarySeams=geometry.PrimarySeams};return true;
        }
        internal static bool TrySourceHalfspaceContactCorrection(Vector3 original,Vector3 current,Q[] normal,Q offset,bool strict,
            out Vector3 corrected,out double gap,out string reason)
        {
            corrected=current;gap=0;reason=null;
            try {
                if(normal==null||normal.Length!=3)throw new Rejected("Missing source boundary halfspace.");
                int axis=-1;Q magnitude=0;
                for(int k=0;k<3;k++){Q m=normal[k].Sign<0?-normal[k]:normal[k];if(m>magnitude){magnitude=m;axis=k;}}
                if(axis<0)throw new Rejected("Degenerate source boundary halfspace.");
                var point=ExactPoint(current);Q value=ExactDot(normal,point)-offset;
                if(value.Sign<0||(strict&&value.IsZero)) {
                    Q target=point[axis]-value/normal[axis];double exact=target.ToDouble();
                    if(!Finite(exact))throw new Rejected("Unbounded source boundary correction.");
                    float next=(float)exact;point[axis]=Q.FromFloat(next);
                    for(int step=0;step<3;step++) {
                        value=ExactDot(normal,point)-offset;if(value.Sign>0||(!strict&&value.IsZero))break;
                        next=NextFloat(next,normal[axis].Sign);point[axis]=Q.FromFloat(next);
                    }
                    value=ExactDot(normal,point)-offset;if(value.Sign<0||(strict&&value.IsZero))throw new Rejected("Source boundary rounding did not converge.");
                    corrected=new Vector3((float)point[0].ToDouble(),(float)point[1].ToDouble(),(float)point[2].ToDouble());
                }
                gap=ContactGapUpper(original,corrected);
                // This is a construction bound, never an aperture tolerance: the final
                // exact guard is rerun. Larger-than-representational changes reject.
                double Spacing(float x)=>Math.Max(Math.Abs((double)NextFloat(x,1)-x),Math.Abs((double)x-NextFloat(x,-1)));
                double sx=Spacing(original.x),sy=Spacing(original.y),sz=Spacing(original.z);
                var exactDelta=ExactSubtract(ExactPoint(corrected),ExactPoint(original));
                Q bound=Q.FromDouble(sx)*Q.FromDouble(sx)+Q.FromDouble(sy)*Q.FromDouble(sy)+Q.FromDouble(sz)*Q.FromDouble(sz);
                if(!Finite(gap)||!Finite(sx)||!Finite(sy)||!Finite(sz)||ExactDot(exactDelta,exactDelta)>bound)
                    throw new Rejected("Contact correction exceeds its original representable-cell bound.");
                return true;
            } catch(Rejected ex){reason=ex.Message;corrected=current;return false;}
              catch(StructureProxyExactGeometry.ProofRejectedException ex){reason=ex.Message;corrected=current;return false;}
        }
        static double ContactGapUpper(Vector3 a,Vector3 b)
        {
            if(a.Equals(b))return 0;var d=new D(a)-new D(b);return NormUpper(Math.Abs(d.X),Math.Abs(d.Y),Math.Abs(d.Z));
        }
        static float NextFloat(float value,int direction)
        {
            if(!Finite(value)||direction==0)throw new Rejected("Invalid representable correction direction.");
            if(value==0)return direction>0?float.Epsilon:-float.Epsilon;
            int bits=BitConverter.ToInt32(BitConverter.GetBytes(value),0);bits+=(value>0?1:-1)*(direction>0?1:-1);
            float result=BitConverter.ToSingle(BitConverter.GetBytes(bits),0);if(!Finite(result))throw new Rejected("Unbounded representable correction.");return result;
        }
    }
}
