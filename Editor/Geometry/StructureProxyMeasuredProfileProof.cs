using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static partial class StructureProxyMeasuredProfile
    {
        internal sealed class DiagnosticProof
        {
            internal DiagnosticGeometry Geometry;
            internal DomainCertificate[] Domains;
            internal bool Passed;
            internal double LocalErrorLimit,CaptureErrorLimit,TransformNormUpperBound,NumericReserve;
            internal int Work;
            internal int[] UnclaimedOwnerInputTriangleIndices,UnclaimedMeasuredBandInputTriangleIndices;
            internal string Diagnostic;
        }
        internal sealed class DomainCertificate
        {
            internal string Domain;
            internal int DomainIndex;
            internal int[] InputTriangleIndices;
            internal StructureProxySurfaceDistanceCertificate.Result LocalForward,LocalReverse,CaptureForward,CaptureReverse;
            internal double LocalCoordinateUncertainty,LocalForwardUpperBound,LocalReverseUpperBound,CaptureForwardUpperBound,CaptureReverseUpperBound;
            internal bool Passed;
        }

        // The bool means that every reported direction passed. A valid constructed
        // diagnostic can still return a failed report, never an accepted Proposal.
        internal static bool TryCertifyProfileDiagnostic(StructureProxyInput input,StructureProxyResult primary,
            StructureProxyInstancePrimitiveCandidate measuredOwner,IReadOnlyList<StructureProxyInstancePrimitiveCandidate> acceptedSupports,
            StructureProxySettings settings,CancellationToken token,out DiagnosticProof proof,out string reason)
        {
            proof=null;reason=null;
            if(!TryConstructProfileDiagnostic(input,primary,measuredOwner,acceptedSupports,settings,token,out var geometry,out reason))return false;
            return TryCertifyGeometryDiagnostic(geometry,settings,token,out proof,out reason);
        }
        static bool TryCertifyGeometryDiagnostic(DiagnosticGeometry geometry,StructureProxySettings settings,
            CancellationToken token,out DiagnosticProof proof,out string reason)
        {
            proof=null;reason=null;
            try {
                var c=geometry.Contours.Data;var inverse=InverseIntervals(c);double norm=TransformNormUpper(c);
                const double reserve=.0001;double captureLimit=RoundUp(norm*c.Limit);
                var budget=new ProfileProofBudget(settings.MaxPlaneComparisons,c.Work,token);var results=new List<DomainCertificate>();
                for(int index=0;index<geometry.Domains.Length;index++)
                    results.Add(CertifyCandidateDomain(c,geometry.Domains[index],index,inverse,norm,captureLimit,reserve,budget));
                if(token.IsCancellationRequested){reason="Cancelled during profile certification.";return false;}
                var represented=new HashSet<int>(c.Represented);represented.UnionWith(geometry.Mesh.InputTriangleIndices);
                var unclaimed=c.Faces.Where(f=>!represented.Contains(f.Input)).ToArray();
                double low=geometry.Mesh.Positions.Select(c.Local).Min(p=>p.Y),high=geometry.Mesh.Positions.Select(c.Local).Max(p=>p.Y);
                proof=new DiagnosticProof{Geometry=geometry,Domains=results.ToArray(),Passed=results.All(r=>r.Passed),
                    LocalErrorLimit=c.Limit,CaptureErrorLimit=captureLimit,TransformNormUpperBound=norm,NumericReserve=reserve,Work=budget.Used,
                    UnclaimedOwnerInputTriangleIndices=unclaimed.Select(f=>f.Input).OrderBy(i=>i).ToArray(),
                    UnclaimedMeasuredBandInputTriangleIndices=unclaimed.Where(f=>f.Low>=low-c.Tolerance&&f.High<=high+c.Tolerance).Select(f=>f.Input).OrderBy(i=>i).ToArray(),
                    Diagnostic="Own-domain bidirectional interval certificates only. Local inverse and float conversion are enclosed; actual captured surfaces are independently certified. Apertures, intersections, cap omissions and publication are not certified."};
                if(!proof.Passed)reason="One or more own-domain directed interval certificates did not complete within the unchanged error/work limits.";
                return proof.Passed;
            } catch(Rejected ex){reason=ex.Message;return false;}
              catch(OperationCanceledException) when(token.IsCancellationRequested){reason="Cancelled.";return false;}
        }

        static DomainCertificate CertifyCandidateDomain(Context c,StructureProxyInstancePrimitiveCandidate domain,int index,
            ScalarRange[,] inverse,double norm,double captureLimit,double reserve,ProfileProofBudget budget,bool acceptedSupport=false)
        {
            if(acceptedSupport&&!c.Supports.Any(s=>domain.InputTriangleIndices.SequenceEqual(s.Original.InputTriangleIndices)))
                throw new Rejected("Support proof cannot change the complete accepted source domain.");
            StructureProxySurfaceDistanceCertificate.Result Run(Vector3[] a,int[] ai,Vector3[] b,int[] bi,double limit) {
                int remaining=budget.Limit-budget.Used;
                if(a==null||b==null||remaining<=0||budget.Token.IsCancellationRequested)
                    return new StructureProxySurfaceDistanceCertificate.Result(false,double.PositiveInfinity,0,0,budget.Failure??(budget.Token.IsCancellationRequested?"Cancelled.":"Shared profile proof work budget exhausted."));
                var result=StructureProxySurfaceDistanceCertificate.Certify(a,ai,b,bi,limit,remaining,20,budget.Token);budget.Used+=result.Work;return result;
            }
            var source=DomainSource(c,domain.InputTriangleIndices,budget,acceptedSupport);
            var localSource=LocalProofPoints(c,inverse,source?.Positions,budget,out double sourceError);
            var localCandidate=LocalProofPoints(c,inverse,domain.Positions,budget,out double candidateError);
            double uncertainty=RoundUp(sourceError+candidateError),localReserve=RoundUp(uncertainty+reserve),captureReserve=RoundUp(norm*reserve);
            double localLimit=RoundDown(c.Limit-localReserve),capturedLimit=RoundDown(captureLimit-captureReserve);
            var r=new DomainCertificate{Domain=domain.Kind,DomainIndex=index,InputTriangleIndices=(int[])domain.InputTriangleIndices.Clone(),LocalCoordinateUncertainty=uncertainty};
            r.LocalForward=Run(localCandidate,domain.Indices,localSource,source?.Indices,localLimit);
            r.LocalReverse=Run(localSource,source?.Indices,localCandidate,domain.Indices,localLimit);
            // Actual capture surfaces are certified separately, so quantization is not omitted.
            r.CaptureForward=Run(domain.Positions,domain.Indices,source?.Positions,source?.Indices,capturedLimit);
            r.CaptureReverse=Run(source?.Positions,source?.Indices,domain.Positions,domain.Indices,capturedLimit);
            r.LocalForwardUpperBound=RoundUp(r.LocalForward.UpperBound+localReserve);r.LocalReverseUpperBound=RoundUp(r.LocalReverse.UpperBound+localReserve);
            r.CaptureForwardUpperBound=RoundUp(r.CaptureForward.UpperBound+captureReserve);r.CaptureReverseUpperBound=RoundUp(r.CaptureReverse.UpperBound+captureReserve);
            r.Passed=r.LocalForward.Passed&&r.LocalReverse.Passed&&r.CaptureForward.Passed&&r.CaptureReverse.Passed&&
                r.LocalForwardUpperBound<=c.Limit&&r.LocalReverseUpperBound<=c.Limit&&r.CaptureForwardUpperBound<=captureLimit&&r.CaptureReverseUpperBound<=captureLimit;
            return r;
        }

        sealed class ProfileProofBudget
        {
            internal int Used;
            internal string Failure;
            internal readonly int Limit;
            internal readonly CancellationToken Token;
            internal ProfileProofBudget(int maximum,int used,CancellationToken cancellation){Limit=maximum;Used=used;Token=cancellation;}
            internal bool Take() {
                if(Token.IsCancellationRequested){Failure="Cancelled during proof preprocessing.";return false;}
                if(Used>=Limit){Failure="Shared profile proof work budget exhausted during preprocessing.";return false;}
                Used++;return true;
            }
        }
        static StructureProxyInstancePrimitiveCandidate DomainSource(Context c,int[] faces,ProfileProofBudget budget,bool acceptedSupport=false)
        {
            var points=new List<Vector3>();var indices=new List<int>();var map=new Dictionary<Vector3,int>();
            foreach(int face in faces) {
                if(!budget.Take())return null;
                if(face<0||face>=c.Input.Indices.Length/3||c.Input.FaceOwners[face]!=c.Owner.OwnerId||(!acceptedSupport&&c.Represented.Contains(face)))
                    throw new Rejected("Invalid or borrowed diagnostic proof source claim.");
                for(int k=0;k<3;k++) {
                    if(!budget.Take())return null;
                    var p=c.Input.Positions[c.Input.Indices[face*3+k]];
                    if(!map.TryGetValue(p,out int id)){id=points.Count;points.Add(p);map.Add(p,id);}indices.Add(id);
                }
            }
            return new StructureProxyInstancePrimitiveCandidate{Positions=points.ToArray(),Indices=indices.ToArray()};
        }

        // Every operation encloses exact-real arithmetic on the captured float inputs.
        // This interval inverse accounts for double inverse roundoff, unlike a residual
        // measured only after an ordinary floating-point inverse/forward round trip.
        struct ScalarRange
        {
            internal double Low,High;
            internal ScalarRange(double value){Low=High=value;}
            internal ScalarRange(double low,double high){Low=low;High=high;}
            public static ScalarRange operator +(ScalarRange a,ScalarRange b)=>new ScalarRange(RoundDown(a.Low+b.Low),RoundUp(a.High+b.High));
            public static ScalarRange operator -(ScalarRange a,ScalarRange b)=>new ScalarRange(RoundDown(a.Low-b.High),RoundUp(a.High-b.Low));
            public static ScalarRange operator *(ScalarRange a,ScalarRange b) {
                double[] products={a.Low*b.Low,a.Low*b.High,a.High*b.Low,a.High*b.High};
                return new ScalarRange(RoundDown(products.Min()),RoundUp(products.Max()));
            }
            public static ScalarRange operator /(ScalarRange a,ScalarRange b) {
                if(b.Low<=0&&b.High>=0)throw new Rejected("Measured inverse is numerically singular.");
                return a*new ScalarRange(RoundDown(1/b.High),RoundUp(1/b.Low));
            }
            internal double Magnitude=>Math.Max(Math.Abs(Low),Math.Abs(High));
            internal double Error(double value)=>Math.Max(Math.Abs(RoundDown(Low-value)),Math.Abs(RoundUp(High-value)));
            internal float Center=>(float)(Low*.5+High*.5);
        }
        static ScalarRange[,] InverseIntervals(Context c)
        {
            ScalarRange V(int i,int j)=>new ScalarRange(c.M[i,j]);
            var a=V(0,0);var b=V(0,1);var d=V(0,2);var e=V(1,0);var f=V(1,1);var g=V(1,2);var h=V(2,0);var j0=V(2,1);var k=V(2,2);
            var det=a*(f*k-g*j0)-b*(e*k-g*h)+d*(e*j0-f*h);
            var inverse=new ScalarRange[3,3];
            inverse[0,0]=(f*k-g*j0)/det;inverse[0,1]=(d*j0-b*k)/det;inverse[0,2]=(b*g-d*f)/det;
            inverse[1,0]=(g*h-e*k)/det;inverse[1,1]=(a*k-d*h)/det;inverse[1,2]=(d*e-a*g)/det;
            inverse[2,0]=(e*j0-f*h)/det;inverse[2,1]=(b*h-a*j0)/det;inverse[2,2]=(a*f-b*e)/det;
            for(int i=0;i<3;i++)for(int j=0;j<3;j++)if(!Finite(inverse[i,j].Low)||!Finite(inverse[i,j].High))throw new Rejected("Unbounded measured inverse enclosure.");
            return inverse;
        }
        static Vector3[] LocalProofPoints(Context c,ScalarRange[,] inverse,Vector3[] points,ProfileProofBudget budget,out double uncertainty)
        {
            uncertainty=double.PositiveInfinity;if(points==null)return null;var local=new Vector3[points.Length];double maximum=0;
            for(int vertex=0;vertex<points.Length;vertex++) {
                if(!budget.Take())return null;
                var p=points[vertex];var translated=new[]{new ScalarRange(p.x)-new ScalarRange(c.M[0,3]),new ScalarRange(p.y)-new ScalarRange(c.M[1,3]),new ScalarRange(p.z)-new ScalarRange(c.M[2,3])};
                var author=new ScalarRange[3];
                for(int i=0;i<3;i++)for(int j=0;j<3;j++)author[i]=author[i]+inverse[i,j]*translated[j];
                var x=author[c.L];var y=author[c.U];var z=author[c.Z]*new ScalarRange(c.Sign);
                local[vertex]=new Vector3(x.Center,y.Center,z.Center);
                double radius=NormUpper(x.Error(local[vertex].x),y.Error(local[vertex].y),z.Error(local[vertex].z));
                if(!Finite(radius))throw new Rejected("Unbounded local-coordinate conversion enclosure.");maximum=Math.Max(maximum,radius);
            }
            uncertainty=maximum;return local;
        }
        static double TransformNormUpper(Context c)
        {
            double maximum=0;
            for(int i=0;i<3;i++) {
                double row=0;
                for(int j=0;j<3;j++) {
                    var value=new ScalarRange(0);
                    for(int k=0;k<3;k++)value=value+new ScalarRange(c.M[k,i])*new ScalarRange(c.M[k,j]);
                    row=RoundUp(row+value.Magnitude);
                }
                maximum=Math.Max(maximum,row);
            }
            double norm=RoundUp(Math.Sqrt(maximum));if(!Finite(norm)||norm<=0)throw new Rejected("Invalid capture transform norm bound.");return norm;
        }
        static double NormUpper(double x,double y,double z)=>RoundUp(Math.Sqrt(RoundUp(RoundUp(RoundUp(x*x)+RoundUp(y*y))+RoundUp(z*z))));
        static double RoundUp(double value) {
            if(double.IsNaN(value)||value==double.PositiveInfinity)return value;if(value==0)return double.Epsilon;
            long bits=BitConverter.DoubleToInt64Bits(value);return BitConverter.Int64BitsToDouble(value>0?bits+1:bits-1);
        }
        static double RoundDown(double value)=>-RoundUp(-value);
    }
}
