using System;
using System.Threading;
using A = SashaRX.UnityMeshLab.StructureProxyExactCoordinateCaptureAdapter;
using C = SashaRX.UnityMeshLab.StructureProxyExactCoordinateCapture;
using P = SashaRX.UnityMeshLab.StructureProxyOpenSheetProposer;
using T = SashaRX.UnityMeshLab.StructureProxyOpenSheetTraceCertificate;
using F = SashaRX.UnityMeshLab.StructureProxyLocalGraphCertificate.Float3;
namespace SashaRX.UnityMeshLab
{
    /// <summary>Explicit opt-in diagnostic service. Does not publish a Mesh, build a replacement
    /// RemeshSource, dispatch a pipeline, register a mode, or change settings. Original donors
    /// stay frozen; a generated target has a geometry-only certificate, not render acceptance.</summary>
    internal static class StructureProxyOpenSheetGeometryDiagnostic
    {
        static readonly object authority = new object();
        internal const string ScopeWarning = "Geometry only. Target embedding, fine-fold clearance, external contact, thickness, visibility, UV/material semantics and baking are NOT certified. Never use this result alone for automatic mesh replacement.";
        internal enum OptIn { Disabled, GeometryOnly }
        internal enum Status { Disabled, RawFallback, CertifiedGeometryOnly }
        internal sealed class Request
        {
            readonly int[] ordinals;
            internal readonly A.FrozenSource Source;
            internal readonly OptIn Mode;
            internal readonly int Owner, Material, TargetTriangles;
            internal readonly float AllowedDistance;
            internal readonly string Domain;
            internal readonly C.Policy CapturePolicy;
            internal int[] SourceFaceOrdinals => ordinals == null ? null : (int[])ordinals.Clone();
            internal Request(A.FrozenSource source,int[] sourceFaceOrdinals,int owner,int material,string domain,
                C.Policy policy,float distance,int target,OptIn mode=OptIn.Disabled)
            {
                if (sourceFaceOrdinals != null && sourceFaceOrdinals.Length > 8192 || domain != null && domain.Length > 4096 ||
                    float.IsNaN(distance) || float.IsInfinity(distance) || distance < 0 || target < 1)
                    throw new ArgumentException("Invalid diagnostic request or policy.");
                Source=source; ordinals=sourceFaceOrdinals == null ? null : (int[])sourceFaceOrdinals.Clone();
                Owner=owner; Material=material; Domain=domain; CapturePolicy=policy; AllowedDistance=distance;
                TargetTriangles=target; Mode=mode;
            }
        }
        internal sealed class Result
        {
            readonly Request binding;
            readonly bool authentic;
            internal readonly Status Outcome;
            internal readonly string Reason;
            internal readonly int WorkUsed;
            internal readonly A.Result Capture;
            internal readonly P.Request ProposalBinding;
            internal readonly P.Result Proposal;
            internal bool HasGeometry => authentic && Outcome == Status.CertifiedGeometryOnly;
            internal F[] Positions => HasGeometry ? Capture.Geometry.Positions : Array.Empty<F>();
            internal int[] Indices => HasGeometry ? Proposal.Indices : Array.Empty<int>();
            internal T.Request Trace => HasGeometry ? Proposal.Trace : null;
            internal T.Certificate Certificate => HasGeometry ? Proposal.Certificate : null;
            internal string Warning => ScopeWarning;
            internal bool MayReplaceRenderMesh => false;
            internal bool AppliesTo(Request request) => authentic && ReferenceEquals(binding,request);
            internal RemeshSource CreateOriginalDonorCopy(CancellationToken token=default)
            {
                if (!authentic || binding.Source == null) throw new InvalidOperationException("No authenticated frozen original donor is available.");
                return binding.Source.CreateOriginalDonorCopy(token);
            }
            internal Result(object token,Request request,Status status,string reason,int work,A.Result capture,
                P.Request proposalBinding,P.Result proposal)
            {
                authentic=ReferenceEquals(token,authority); binding=request;
                Outcome=authentic ? status : Status.RawFallback; Reason=reason; WorkUsed=work;
                Capture=authentic ? capture : null; ProposalBinding=authentic ? proposalBinding : null; Proposal=authentic ? proposal : null;
            }
        }
        internal static Result Generate(Request request,int maximumCaptureWork=10000000,int maximumGenerationWork=50000000,
            int maximumAttempts=20000,int maximumSteps=2048,CancellationToken token=default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (maximumCaptureWork < 0 || maximumCaptureWork > 50000000 || maximumGenerationWork < 0 || maximumGenerationWork > 50000000 ||
                maximumAttempts < 0 || maximumAttempts > 100000 || maximumSteps < 0 || maximumSteps > 2048)
                throw new ArgumentOutOfRangeException(nameof(maximumCaptureWork));
            token.ThrowIfCancellationRequested();
            if (request.Mode == OptIn.Disabled)
                return new Result(authority,request,Status.Disabled,"Disabled; original frozen donor unchanged. No capture or generation attempted.",0,null,null,null);
            if (request.Mode != OptIn.GeometryOnly)
                return new Result(authority,request,Status.RawFallback,"Unsupported diagnostic opt-in policy; retain original donor.",0,null,null,null);
            A.Result capture=null; P.Request proposalBinding=null; P.Result proposal=null; int work=0;
            try {
                capture=A.Capture(request.Source,request.SourceFaceOrdinals,request.Owner,request.Material,request.Domain,
                    request.CapturePolicy,maximumCaptureWork,token);
                work=capture.Geometry.WorkUsed;
                if (!capture.Geometry.Accepted)
                    return new Result(authority,request,Status.RawFallback,"Capture rejected; retain original donor. "+capture.Geometry.Reason,work,capture,null,null);
                if (!capture.AppliesTo(request.Source) || !capture.Geometry.AppliesTo(capture.Binding))
                    throw new InvalidOperationException("Frozen-source/capture request binding mismatch.");
                proposalBinding=new P.Request(capture.Geometry.Positions,capture.Geometry.Indices,request.AllowedDistance,
                    request.TargetTriangles,capture.Geometry.SourceHash+":"+capture.Geometry.MappingHash,P.Capability.OpenSheetGeometryOnly);
                proposal=P.Generate(proposalBinding,maximumGenerationWork,maximumAttempts,maximumSteps,token); work+=proposal.WorkUsed;
                if (!proposal.Accepted)
                    return new Result(authority,request,Status.RawFallback,"No certified reduction; retain original donor. "+proposal.Reason,work,capture,proposalBinding,proposal);
                if (!proposal.AppliesTo(proposalBinding) || proposal.Trace == null || proposal.Certificate == null ||
                    !proposal.Certificate.AppliesTo(proposal.Trace) || proposal.Trace.SourceHash != capture.Geometry.CanonicalHash ||
                    T.StateHash(proposalBinding.Positions,proposalBinding.Indices) != capture.Geometry.CanonicalHash)
                    throw new InvalidOperationException("Capture/proposer/trace certificate binding mismatch.");
                token.ThrowIfCancellationRequested();
                return new Result(authority,request,Status.CertifiedGeometryOnly,"Detached generated geometry is certified within the explicit distance policy. "+ScopeWarning,work,capture,proposalBinding,proposal);
            }
            catch (ArgumentException error) {
                token.ThrowIfCancellationRequested();
                return new Result(authority,request,Status.RawFallback,"Unsupported capture or generation input; retain original donor. "+error.Message,work,capture,proposalBinding,proposal);
            }
            catch (InvalidOperationException error) {
                token.ThrowIfCancellationRequested();
                return new Result(authority,request,Status.RawFallback,"Diagnostic binding or input rejected; retain original donor. "+error.Message,work,capture,proposalBinding,proposal);
            }
        }
    }
}
