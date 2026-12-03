using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static partial class StructureProxyMeasuredProfile
    {
        internal sealed class JointDiagnostic
        {
            internal DiagnosticProof Proof;
            internal StructureProxyInstancePrimitiveCandidate[] Supports;
            internal int[] OriginalSupportPartIndices;
            internal SupportOmission[] Omissions;
            internal DomainCertificate[] SupportCertificates;
            internal StructureProxyProfileIntersections.Result PrimaryContacts,SupportContacts;
            internal Vector3[][] AllowedPrimarySeams,AllowedSupportSeams;
            internal int Work;
        }
        internal static bool TryBuildJointDiagnostic(StructureProxyInput input,StructureProxyResult primary,
            StructureProxyInstancePrimitiveCandidate measuredOwner,IReadOnlyList<StructureProxyInstancePrimitiveCandidate> acceptedSupports,
            StructureProxySettings settings,CancellationToken token,out JointDiagnostic diagnostic,out string reason)
        {
            diagnostic=null;reason=null;
            if(!TryCertifyProfileDiagnostic(input,primary,measuredOwner,acceptedSupports,settings,token,out var proof,out reason))return false;
            return TryCertifyJointDiagnostic(proof,primary,acceptedSupports,settings,token,out diagnostic,out reason);
        }
        static bool TryCertifyJointDiagnostic(DiagnosticProof proof,StructureProxyResult primary,
            IReadOnlyList<StructureProxyInstancePrimitiveCandidate> acceptedSupports,StructureProxySettings settings,
            CancellationToken token,out JointDiagnostic diagnostic,out string reason)
        {
            diagnostic=null;reason=null;
            try {
                var c=proof.Geometry.Contours.Data;var budget=new ProfileProofBudget(settings.MaxPlaneComparisons,proof.Work,token);
                var supports=acceptedSupports.ToArray();var omissions=new List<SupportOmission>();var certificates=new List<DomainCertificate>();
                var supportSeams=new List<Vector3[]>();var inverse=InverseIntervals(c);
                foreach(var support in c.Supports) {
                    if(support.CapFaces==null)continue;
                    if(!budget.Take())throw new Rejected(budget.Failure);
                    if(support.CapFaces.Length!=2||support.TopVertices==null||support.TopVertices.Length!=4)
                        throw new Rejected("Unsupported generated top-cap omission shape.");
                    var copy=WithoutTopCap(support,budget);supports[support.Index]=copy;
                    int[] removedClaims=support.Original.TriangleInputTriangleIndices!=null&&
                        support.Original.TriangleInputTriangleIndices.Length==support.Original.Indices.Length/3?
                        support.CapFaces.SelectMany(f=>support.Original.TriangleInputTriangleIndices[f]).Distinct().OrderBy(i=>i).ToArray():
                        (int[])support.Original.InputTriangleIndices.Clone();
                    omissions.Add(new SupportOmission{OriginalPartIndex=support.Index,TriangleIndices=(int[])support.CapFaces.Clone(),InputTriangleIndices=removedClaims});
                    var certificate=CertifyCandidateDomain(c,copy,support.Index,inverse,proof.TransformNormUpperBound,
                        proof.CaptureErrorLimit,proof.NumericReserve,budget,true);
                    if(!certificate.Passed)throw new Rejected("Retained support surfaces do not certify the complete original source domain after cap omission.");
                    certificates.Add(certificate);
                    for(int i=1;i<support.TopVertices.Length;i++)supportSeams.Add(new[]{c.Vertices[support.TopVertices[i-1]].Capture,c.Vertices[support.TopVertices[i]].Capture});
                }
                if(omissions.Count!=proof.Geometry.Contours.Rims.Count)throw new Rejected("Not every rim has one certified support-cap omission.");
                StructureProxyProfileIntersections.Result Contacts(Vector3[] positions,int[] indices,Vector3[][] allowed) {
                    int remaining=budget.Limit-budget.Used;if(remaining<=0)throw new Rejected("Shared joint proof work budget exhausted.");
                    var seams=allowed.Select(s=>new StructureProxyProfileIntersections.SeamSegment(s[0],s[1])).ToArray();
                    var result=StructureProxyProfileIntersections.Certify(proof.Geometry.Mesh.Positions,proof.Geometry.Mesh.Indices,positions,indices,seams,remaining,token);
                    budget.Used+=result.Work;if(!result.Passed)throw new Rejected("Exact joint contact rejected: "+result.Reason);return result;
                }
                var primaryContacts=Contacts(primary.Positions,primary.Indices,proof.Geometry.PrimarySeams);
                var positions=new List<Vector3>();var indices=new List<int>();
                foreach(var support in supports) {
                    int offset=positions.Count;
                    foreach(var point in support.Positions){if(!budget.Take())throw new Rejected(budget.Failure);positions.Add(point);}
                    foreach(int index in support.Indices){if(!budget.Take())throw new Rejected(budget.Failure);indices.Add(offset+index);}
                }
                // Only new profile/support interactions are checked. Deleting caps cannot
                // create support/support crossings; unchanged legacy lower caps stay intact.
                var supportContacts=Contacts(positions.ToArray(),indices.ToArray(),supportSeams.ToArray());
                diagnostic=new JointDiagnostic{Proof=proof,Supports=supports,OriginalSupportPartIndices=Enumerable.Range(0,supports.Length).ToArray(),
                    Omissions=omissions.ToArray(),SupportCertificates=certificates.ToArray(),PrimaryContacts=primaryContacts,SupportContacts=supportContacts,
                    AllowedPrimarySeams=proof.Geometry.PrimarySeams.Select(s=>(Vector3[])s.Clone()).ToArray(),AllowedSupportSeams=supportSeams.ToArray(),Work=budget.Used};
                return true;
            } catch(Rejected ex){reason=ex.Message;return false;}
              catch(OperationCanceledException) when(token.IsCancellationRequested){reason="Cancelled.";return false;}
        }
        static StructureProxyInstancePrimitiveCandidate WithoutTopCap(Support support,ProfileProofBudget budget)
        {
            var original=support.Original;var omitted=new HashSet<int>(support.CapFaces);var indices=new List<int>();var claims=new List<int[]>();
            if(original.Normals==null||original.Normals.Length!=original.Positions.Length)throw new Rejected("Invalid retained support normal array.");
            for(int face=0;face<original.Indices.Length/3;face++) {
                if(!budget.Take())throw new Rejected(budget.Failure);if(omitted.Contains(face))continue;
                for(int i=0;i<3;i++)indices.Add(original.Indices[face*3+i]);
                // A coarse support is one certified physical source domain. Keep its
                // complete claim after omission, including source cap faces if present.
                claims.Add((int[])original.InputTriangleIndices.Clone());
            }
            return new StructureProxyInstancePrimitiveCandidate{OwnerId=original.OwnerId,Kind=original.Kind,TemplateIdentity=original.TemplateIdentity,
                StructuralRole=original.StructuralRole,Positions=(Vector3[])original.Positions.Clone(),Normals=(Vector3[])original.Normals.Clone(),Indices=indices.ToArray(),
                InputTriangleIndices=(int[])original.InputTriangleIndices.Clone(),SourceTriangleIds=(int[])original.SourceTriangleIds.Clone(),TriangleInputTriangleIndices=claims.ToArray(),
                MeasuredLocalToCapture=original.MeasuredLocalToCapture,MeasuredLocalErrorLimit=original.MeasuredLocalErrorLimit,
                MeasuredUpAxis=original.MeasuredUpAxis,MeasuredDepthAxis=original.MeasuredDepthAxis,MeasuredDepthSign=original.MeasuredDepthSign,
                RelativeSurfaceError=original.RelativeSurfaceError,RelativeAreaError=original.RelativeAreaError,
                SampledCaptureSurfaceErrorUpperBound=original.SampledCaptureSurfaceErrorUpperBound,HasContinuousSurfaceErrorBound=false};
        }
    }
}
