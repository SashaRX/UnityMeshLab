using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using UnityEngine;
using S = SashaRX.UnityMeshLab.StructureProxySourceComponents;
using H = SashaRX.UnityMeshLab.HybridProxyDiagnostic;
using P = SashaRX.UnityMeshLab.PerforatedFacadeReducer;
using E = SashaRX.UnityMeshLab.StructureProxyExactGeometry;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Self-contained managed preview transaction. No scene, asset, bake or default-pipeline authority.</summary>
    internal static class PerforatedFacadeProxyDiagnostic
    {
        internal const string ScopeWarning = "Detached geometry preview. Window receivers intentionally add surface and remain blank until a faithful bake exists. Original donors are retained. Assembly affiliation is a conservative policy assumption, not semantic or visibility proof. Redundant candidates stay geometry; donor choice is deterministic source-order dependent. No Apply, publication or bake authority.";
        internal sealed class Policy
        {
            internal bool GeometryOnlyOptIn, EnableWindowReceivers;
            internal int MaximumSourceFaces=500000, MaximumDomainFaces=512, MaximumCandidates=7000;
            internal int MaximumPlaneWork=1000000, MaximumReceiverWork=4000000, MaximumEligibilityWork=2000000, MaximumCoverageWork=2000000;
            internal int MaximumReceiverApertures=17, MaximumReceiverDomains=16, MaximumDonorOwnerFaces=8192, MaximumDonorCandidates=32, MaximumUnionPieces=4096;
            internal int MaximumOutputTriangles=500000, PreferredTriangles=5000;
            internal long MaximumTotalWork=1500000000, MaximumDonorBytes=256L*1024*1024, MaximumObservedManagedHeapBytes=1024L*1024*1024;
            // Optional explicit capture-owner scope, for selected-panel previews/tests, not a name classifier.
            internal int[] ReceiverOwnerScope;
            internal string Revision="perforated-managed-preview-r1";
            internal Policy Copy() => new Policy {
                GeometryOnlyOptIn=GeometryOnlyOptIn,EnableWindowReceivers=EnableWindowReceivers,MaximumSourceFaces=MaximumSourceFaces,MaximumDomainFaces=MaximumDomainFaces,MaximumCandidates=MaximumCandidates,
                MaximumPlaneWork=MaximumPlaneWork,MaximumReceiverWork=MaximumReceiverWork,MaximumEligibilityWork=MaximumEligibilityWork,MaximumCoverageWork=MaximumCoverageWork,
                MaximumReceiverApertures=MaximumReceiverApertures,MaximumReceiverDomains=MaximumReceiverDomains,MaximumDonorOwnerFaces=MaximumDonorOwnerFaces,MaximumDonorCandidates=MaximumDonorCandidates,MaximumUnionPieces=MaximumUnionPieces,
                MaximumOutputTriangles=MaximumOutputTriangles,PreferredTriangles=PreferredTriangles,MaximumTotalWork=MaximumTotalWork,MaximumDonorBytes=MaximumDonorBytes,MaximumObservedManagedHeapBytes=MaximumObservedManagedHeapBytes,
                ReceiverOwnerScope=ReceiverOwnerScope==null?null:(int[])ReceiverOwnerScope.Clone(),Revision=Revision};
        }
        internal sealed class Request
        {
            readonly StructureProxyInput frozen;
            readonly Policy policy;
            internal readonly string SourceFingerprint;
            internal int SourceTriangles=>frozen.Indices.Length/3;
            internal Request(StructureProxyInput source,Policy options,CancellationToken token)
            {
                ValidatePolicy(options);policy=options.Copy();options=policy;ValidatePolicy(options);token.ThrowIfCancellationRequested();
                long bytes=(long)(source?.Positions?.Length??0)*12+(long)(source?.Indices?.Length??0)*4;
                foreach(var a in new[]{source?.FaceOwners,source?.FaceMaterials,source?.SourceTriangleIds,source?.FaceLocalTriangleIds})bytes+=(long)(a?.Length??0)*4;
                if((source?.Owners?.Length??0)>4096||(source?.Nodes?.Length??0)>4096)throw new ArgumentException("Source owner/node metadata cap exceeded.");
                if(source?.Owners!=null)foreach(var owner in source.Owners){token.ThrowIfCancellationRequested();bytes+=144+TextBytes(owner.SourceMeshId)+TextBytes(owner.GeometrySignature);}
                if(source?.Nodes!=null)foreach(var node in source.Nodes){token.ThrowIfCancellationRequested();bytes+=32+TextBytes(node.RelativePath);}
                if(source==null||bytes>options.MaximumDonorBytes)throw new ArgumentException("Missing source or donor array byte cap exceeded before cloning.");
                CheckHeap(options);frozen=Clone(source);var capture=new S.Capture(frozen,options.MaximumSourceFaces,token);
                SourceFingerprint=Fingerprint(frozen,token);
                if(capture.FaceCount!=SourceTriangles)throw new InvalidOperationException("Capture count changed.");
            }
            internal StructureProxyInput CopySource()=>Clone(frozen);
            internal Policy CopyPolicy()=>policy.Copy();
        }
        internal sealed class DomainReport
        {
            readonly int[] sourceFaces,outputIndices,baseIndices;
            internal readonly int Id,Owner,Node,Material,SourceTriangles,BaseTriangles,OutputTriangles,FilledApertures;
            internal readonly string Disposition,Reason,MaximumSquaredDistance;
            internal DomainReport(DomainWork d){Id=d.Id;Owner=d.Owner;Node=d.Node;Material=d.Material;sourceFaces=(int[])d.Faces.Clone();baseIndices=(int[])d.Base.Clone();outputIndices=(int[])d.Output.Clone();SourceTriangles=sourceFaces.Length;BaseTriangles=baseIndices.Length/3;OutputTriangles=outputIndices.Length/3;Disposition=d.Outcome;Reason=d.Reason;FilledApertures=d.FilledLoops?.Length??0;MaximumSquaredDistance=d.Reduction?.GraphProof?.MaximumSquaredDistance.ToString();}
            internal int[] CopySourceFaces()=>(int[])sourceFaces.Clone();
            internal int[] CopyOutputIndices()=>(int[])outputIndices.Clone();
            internal int[] CopyBaseIndices()=>(int[])baseIndices.Clone();
        }
        internal sealed class ReceiverReport
        {
            readonly int[] loops,added,donors;
            internal readonly int DomainId,Owner,SourceTriangles,ReceiverTriangles;
            internal readonly bool AugmentedSupportExact;
            internal readonly string AddedProjectedArea2,MaximumSquaredDistance;
            internal readonly double MinimumApertureDonorCoverage,MaximumNormalDepth;
            internal bool OriginalSupportPreserved=>false;
            internal ReceiverReport(DomainWork d,PerforatedWindowEligibility.Selection selection,int[] eligibleDonors)
            {DomainId=d.Id;Owner=d.Owner;SourceTriangles=d.Faces.Length;ReceiverTriangles=d.Output.Length/3;loops=(int[])d.FilledLoops.Clone();added=(int[])d.AddedPatches.Clone();donors=(int[])eligibleDonors.Clone();AugmentedSupportExact=d.Receiver.AugmentedSupportExact;AddedProjectedArea2=d.Receiver.AddedProjectedArea2;MaximumSquaredDistance=d.Receiver.MaximumSquaredDistance;MinimumApertureDonorCoverage=selection.MinimumCoverage;MaximumNormalDepth=selection.MaximumDepth;}
            internal int[] CopyFilledLoops()=>(int[])loops.Clone();
            internal int[] CopyAddedApertureIndices()=>(int[])added.Clone();
            internal int[] CopyDonorOwners()=>(int[])donors.Clone();
        }
        internal sealed class WithheldDonor
        {
            internal readonly int DomainId,ApertureLoop,Owner;
            internal readonly string Reason;
            internal WithheldDonor(int domain,int loop,int owner,string reason){DomainId=domain;ApertureLoop=loop;Owner=owner;Reason=reason;}
        }
        internal sealed class Result
        {
            readonly Request binding;
            readonly S.Capture donor;
            readonly int[] sourceIndices,baseIndices,generatedIndices,faceDomains,outputDomains,bakeOnlyOwners;
            readonly ReadOnlyCollection<DomainReport> domains;
            readonly ReadOnlyCollection<ReceiverReport> receivers;
            internal readonly ReadOnlyCollection<string> Warnings;
            internal readonly ReadOnlyCollection<WithheldDonor> WithheldDonors;
            internal readonly int ChangedDomains,SourceDomains;
            internal readonly long WorkUsed;
            internal int SourceTriangles=>sourceIndices.Length/3;
            internal int BaseTriangles=>baseIndices.Length/3;
            internal int GeneratedTriangles=>generatedIndices.Length/3;
            internal int ReceiverDomains=>receivers.Count;
            internal int FilledApertures=>receivers.Sum(r=>r.CopyFilledLoops().Length);
            internal int BakeOnlyOwners=>bakeOnlyOwners.Length;
            internal bool HasChanges=>BaseTriangles!=SourceTriangles||receivers.Count>0;
            internal bool MayPublish=>false;
            internal bool BakeAvailable=>false;
            internal bool CompleteRenderMesh=>false;
            internal ReadOnlyCollection<DomainReport> Domains=>domains;
            internal ReadOnlyCollection<ReceiverReport> Receivers=>receivers;
            internal string SourceFingerprint=>binding.SourceFingerprint;
            internal bool AppliesTo(Request request)=>ReferenceEquals(binding,request);
            internal Vector3[] CopyPositions()=>donor.CopyPositions();
            internal int[] CopySourceIndices()=>(int[])sourceIndices.Clone();
            internal int[] CopyBaseIndices()=>(int[])baseIndices.Clone();
            internal int[] CopyGeneratedIndices()=>(int[])generatedIndices.Clone();
            internal int[] CopySourceFaceDomains()=>(int[])faceDomains.Clone();
            // Generated domain attribution is NOT original source-face identity.
            internal int[] CopyGeneratedDomainIds()=>(int[])outputDomains.Clone();
            internal int[] CopyBakeOnlyOwners()=>(int[])bakeOnlyOwners.Clone();
            internal Result(Request request,S.Capture source,List<DomainWork> work,List<ReceiverReport> proposed,HashSet<int> retired,long used,List<string> warnings,List<WithheldDonor> withheld,CancellationToken token)
            {
                binding=request;donor=source;WorkUsed=used;SourceDomains=work.Count;WithheldDonors=Array.AsReadOnly(withheld.ToArray());
                sourceIndices=Enumerable.Range(0,source.FaceCount*3).Select(source.Vertex).ToArray();faceDomains=Enumerable.Repeat(-1,source.FaceCount).ToArray();
                var baseOutput=new List<int>();var output=new List<int>();var generatedDomains=new List<int>();var reports=new List<DomainReport>();int changed=0;
                foreach(var d in work){token.ThrowIfCancellationRequested();foreach(int f in d.Faces){if(faceDomains[f]!=-1)throw new InvalidOperationException("Duplicate source disposition.");faceDomains[f]=d.Id;}
                    baseOutput.AddRange(d.Base);output.AddRange(d.Output);generatedDomains.AddRange(Enumerable.Repeat(d.Id,d.Output.Length/3));if(d.Reduction?.Accepted==true)++changed;
                    // Keep compact complete raw accounting in faceDomains; report only useful groups.
                    if(d.Reduction!=null||d.Receiver!=null||retired.Contains(d.Owner))reports.Add(new DomainReport(d));
                }
                if(faceDomains.Any(i=>i<0))throw new InvalidOperationException("Omitted source disposition.");
                ChangedDomains=changed;baseIndices=baseOutput.ToArray();generatedIndices=output.ToArray();outputDomains=generatedDomains.ToArray();bakeOnlyOwners=retired.OrderBy(x=>x).ToArray();domains=Array.AsReadOnly(reports.ToArray());receivers=Array.AsReadOnly(proposed.ToArray());Warnings=Array.AsReadOnly(warnings.Distinct().ToArray());
                token.ThrowIfCancellationRequested();
            }
        }
        internal sealed class DomainWork
        {
            internal int Id,Owner,Node,Material;
            internal int[] Faces,Base,Output,FilledLoops,AddedPatches;
            internal string Outcome="RAW",Reason="Original geometry retained.";
            internal H.Compact Compact;
            internal P.Result Reduction;
            internal P.ReceiverProposal Receiver;
        }
        internal sealed class Budget
        {
            readonly Policy policy;readonly CancellationToken token;long nextHeap;
            internal long Used{get;private set;}
            internal Budget(Policy p,CancellationToken t){policy=p;token=t;}
            internal bool CanSpend(long amount){token.ThrowIfCancellationRequested();if(Used>=nextHeap){CheckHeap(policy);nextHeap=Used+4096;}return amount>=0&&Used<=policy.MaximumTotalWork-amount;}
            internal void Take(long amount){if(!CanSpend(amount))throw new E.ProofRejectedException("Aggregate managed work cap exhausted.");Used+=amount;}
            internal int Allowance(int desired)=>(int)Math.Min(desired,Math.Max(0,policy.MaximumTotalWork-Used));
        }
        internal static Request Capture(StructureProxyInput input,Policy policy,CancellationToken token=default)=>new Request(input,policy??throw new ArgumentNullException(nameof(policy)),token);
        internal static Result Generate(Request request,CancellationToken token=default)
        {
            token.ThrowIfCancellationRequested();if(request==null)throw new ArgumentNullException(nameof(request));var policy=request.CopyPolicy();var input=request.CopySource();var budget=new Budget(policy,token);CheckHeap(policy);
            var warnings=new List<string>{ScopeWarning};var source=new S.Capture(input,policy.MaximumSourceFaces,token);var domains=new List<DomainWork>();
            long classificationCharge=(long)source.FaceCount*64+(long)source.VertexCount*8;
            int[][] groups;bool classified=policy.GeometryOnlyOptIn&&budget.CanSpend(classificationCharge);
            if(classified){budget.Take(classificationCharge);var inventory=S.Build(input,policy.MaximumSourceFaces,token);groups=FacadeDomainPartition.Build(inventory,token);}
            else{groups=Enumerable.Range(0,source.FaceCount).GroupBy(f=>(source.Owner(f),source.Material(f))).Select(g=>g.ToArray()).ToArray();warnings.Add(policy.GeometryOnlyOptIn?"Classification budget unavailable; complete RAW source retained.":"Geometry-only opt-in is disabled; complete RAW source retained.");}
            for(int i=0;i<groups.Length;++i){token.ThrowIfCancellationRequested();int[] faces=groups[i];var raw=faces.SelectMany(f=>new[]{source.Vertex(f*3),source.Vertex(f*3+1),source.Vertex(f*3+2)}).ToArray();domains.Add(new DomainWork{Id=i,Owner=source.Owner(faces[0]),Node=source.Node(faces[0]),Material=source.Material(faces[0]),Faces=faces,Base=raw,Output=raw});}
            int attempts=0;
            if(classified)foreach(var d in domains.OrderByDescending(d=>d.Faces.Length)){
                token.ThrowIfCancellationRequested();if(d.Faces.Length<4||d.Faces.Length>policy.MaximumDomainFaces||d.Material<0)continue;
                if(attempts>=policy.MaximumCandidates||!budget.CanSpend(policy.MaximumPlaneWork)){d.Reason="Candidate or proof-work cap; RAW retained.";continue;}++attempts;
                d.Compact=H.CompactDomain(source,input.Owners,input.Nodes,d.Faces,true);d.Reduction=P.Reduce(d.Compact.Input,policy.MaximumPlaneWork,token,true,.0002f);budget.Take(d.Reduction.WorkUsed);
                if(d.Reduction.Accepted){d.Base=d.Reduction.Indices.Select(v=>d.Compact.OriginalVertices[v]).ToArray();d.Output=d.Base;d.Outcome=d.Reduction.Exact?"exact-finite-support":"bounded-finite-graph";d.Reason=d.Reduction.Reason;}
                else{d.Reason=d.Reduction.Reason;d.Compact=null;}
            }
            var receivers=new List<ReceiverReport>();var retired=new HashSet<int>();var withheld=new List<WithheldDonor>();
            if(classified&&policy.EnableWindowReceivers){
                var eligible=PerforatedWindowEligibility.Find(source,input.Nodes,domains,policy,budget,token,warnings,withheld);var ownerFaces=Enumerable.Range(0,source.FaceCount).GroupBy(source.Owner).ToDictionary(g=>g.Key,g=>g.ToArray());var positions=source.CopyPositions();int apertureCount=0;var eligibleReceiverOwners=new HashSet<int>(eligible.Select(s=>domains[s.DomainId].Owner));
                foreach(var selection in eligible){
                    token.ThrowIfCancellationRequested();var d=domains[selection.DomainId];if(!selection.AppliesTo(source,d))throw new InvalidOperationException("Eligibility is not bound to this immutable source/domain.");
                    if(selection.DonorOwners.Any(eligibleReceiverOwners.Contains)){warnings.Add("Receiver group retained because a donor owner is also a potential receiver wall.");continue;}
                    if(receivers.Count>=policy.MaximumReceiverDomains||apertureCount+selection.Loops.Length>policy.MaximumReceiverApertures||!budget.CanSpend(policy.MaximumReceiverWork)){warnings.Add("Receiver cap reached; additional eligible apertures remain base geometry.");continue;}
                    var proposal=P.ProposeReceiver(d.Compact.Input,selection.Loops,policy.MaximumReceiverWork,token);budget.Take(proposal.WorkUsed);if(!proposal.Built){warnings.Add("Receiver rejected: "+proposal.Reason);continue;}
                    int[] candidate=proposal.Indices.Select(i=>d.Compact.OriginalVertices[i]).ToArray();var donors=new List<int>();bool complete=true;
                    foreach(int owner in selection.DonorOwners){
                        if(owner==d.Owner||!ownerFaces.TryGetValue(owner,out var faces)||faces.Length>policy.MaximumDonorOwnerFaces||!selection.DepthAppliesTo(source,owner,faces)){complete=false;break;}
                        if(!budget.CanSpend(policy.MaximumCoverageWork)){complete=false;break;}
                        int[] raw=faces.SelectMany(f=>new[]{source.Vertex(f*3),source.Vertex(f*3+1),source.Vertex(f*3+2)}).ToArray();bool covered=ReceiverProjectedCoverage.Prove(positions,raw,candidate,d.Reduction.ProjectionDrop,policy.MaximumCoverageWork,out string reason,out int used,token);budget.Take(used);
                        if(!covered){complete=false;warnings.Add("Complete donor owner retained: "+reason);break;}donors.Add(owner);
                    }
                    if(!complete||donors.Count==0){warnings.Add("Receiver group remains base geometry because complete donor retirement evidence was unavailable.");continue;}
                    d.Receiver=proposal;d.Output=candidate;d.FilledLoops=(int[])selection.Loops.Clone();d.AddedPatches=proposal.AddedApertureIndices.Select(i=>d.Compact.OriginalVertices[i]).ToArray();d.Outcome="explicit-unbaked-window-receiver";d.Reason=proposal.Reason;apertureCount+=selection.Loops.Length;
                    foreach(int owner in donors)retired.Add(owner);receivers.Add(new ReceiverReport(d,selection,donors.ToArray()));
                }
                var receiverOwners=new HashSet<int>(receivers.Select(r=>r.Owner));if(retired.Overlaps(receiverOwners))throw new InvalidOperationException("A receiver owner cannot also be retired as a donor.");
                foreach(var d in domains)if(retired.Contains(d.Owner)){d.Output=Array.Empty<int>();d.Outcome="bake-only-diagnostic-donor";d.Reason="Complete original owner retained in frozen donor; projected receiver inclusion and measured prism passed. No bake or 3D equivalence supplied.";}
            }
            CheckHeap(policy);long output=domains.Sum(d=>(long)d.Output.Length/3);if(output>policy.MaximumOutputTriangles)throw new E.ProofRejectedException("Hard output cap exceeded; no preview result returned.");
            if(output>policy.PreferredTriangles)warnings.Add("Requested triangle target not reached; source was not discarded to meet it.");
            var result=new Result(request,source,domains,receivers,retired,budget.Used,warnings,withheld,token);token.ThrowIfCancellationRequested();return result;
        }
        static void CheckHeap(Policy p){if(GC.GetTotalMemory(false)>p.MaximumObservedManagedHeapBytes)throw new E.ProofRejectedException("Observed managed heap guard exceeded; no preview returned.");}
        static void ValidatePolicy(Policy p)
        {
            if(p==null||p.MaximumSourceFaces<1||p.MaximumSourceFaces>500000||p.MaximumDomainFaces<1||p.MaximumDomainFaces>512||p.MaximumCandidates<0||p.MaximumCandidates>7000||p.MaximumPlaneWork<1||p.MaximumPlaneWork>10000000||p.MaximumReceiverWork<2||p.MaximumReceiverWork>20000000||p.MaximumEligibilityWork<1||p.MaximumEligibilityWork>10000000||p.MaximumCoverageWork<1||p.MaximumCoverageWork>10000000||p.MaximumReceiverApertures<0||p.MaximumReceiverApertures>128||p.MaximumReceiverDomains<0||p.MaximumReceiverDomains>64||p.MaximumDonorOwnerFaces<1||p.MaximumDonorOwnerFaces>8192||p.MaximumDonorCandidates<1||p.MaximumDonorCandidates>64||p.MaximumUnionPieces<1||p.MaximumUnionPieces>16384||p.MaximumOutputTriangles<1||p.MaximumOutputTriangles>500000||p.PreferredTriangles<1||p.PreferredTriangles>500000||p.MaximumTotalWork<0||p.MaximumTotalWork>1500000000||p.MaximumDonorBytes<1||p.MaximumDonorBytes>256L*1024*1024||p.MaximumObservedManagedHeapBytes<1||p.MaximumObservedManagedHeapBytes>1024L*1024*1024||(p.ReceiverOwnerScope?.Length??0)>4096||p.ReceiverOwnerScope!=null&&p.ReceiverOwnerScope.Any(i=>i<0||i>=4096)||string.IsNullOrWhiteSpace(p.Revision)||p.Revision.Length>128)throw new ArgumentException("Invalid bounded diagnostic policy.");
        }
        static long TextBytes(string text){if((text?.Length??0)>4096)throw new ArgumentException("Source metadata text cap exceeded.");return (long)(text?.Length??0)*3;}
        static StructureProxyInput Clone(StructureProxyInput s)=>new StructureProxyInput{Positions=(Vector3[])s.Positions.Clone(),Indices=(int[])s.Indices.Clone(),FaceOwners=(int[])s.FaceOwners.Clone(),FaceMaterials=s.FaceMaterials==null?null:(int[])s.FaceMaterials.Clone(),SourceTriangleIds=(int[])s.SourceTriangleIds.Clone(),FaceLocalTriangleIds=s.FaceLocalTriangleIds==null?null:(int[])s.FaceLocalTriangleIds.Clone(),Owners=s.Owners==null?null:(StructureProxySourceOwner[])s.Owners.Clone(),Nodes=s.Nodes==null?null:(StructureProxySourceNode[])s.Nodes.Clone(),Up=s.Up};
        static string Fingerprint(StructureProxyInput s,CancellationToken token)
        {
            using(var stream=new MemoryStream()){
                using(var writer=new BinaryWriter(stream,System.Text.Encoding.UTF8,true)){writer.Write("PerforatedCapture-v1");writer.Write(s.Positions.Length);writer.Write(s.Up.x);writer.Write(s.Up.y);writer.Write(s.Up.z);foreach(var p in s.Positions){token.ThrowIfCancellationRequested();writer.Write(p.x);writer.Write(p.y);writer.Write(p.z);}foreach(var a in new[]{s.Indices,s.FaceOwners,s.FaceMaterials,s.SourceTriangleIds,s.FaceLocalTriangleIds}){writer.Write(a?.Length??-1);if(a!=null)foreach(int v in a)writer.Write(v);}writer.Write(s.Owners?.Length??-1);if(s.Owners!=null)foreach(var o in s.Owners){writer.Write(o.NodeId);writer.Write(o.SourceMeshId??"");writer.Write(o.GeometrySignature??"");writer.Write(o.LocalBounds.center.x);writer.Write(o.LocalBounds.center.y);writer.Write(o.LocalBounds.center.z);writer.Write(o.LocalBounds.extents.x);writer.Write(o.LocalBounds.extents.y);writer.Write(o.LocalBounds.extents.z);for(int r=0;r<4;++r)for(int c=0;c<4;++c)writer.Write(o.LocalToCapture[r,c]);}writer.Write(s.Nodes?.Length??-1);if(s.Nodes!=null)foreach(var n in s.Nodes){writer.Write(n.ParentId);writer.Write(n.SiblingIndex);writer.Write(n.RelativePath??"");}}
                using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(stream.ToArray())).Replace("-","").ToLowerInvariant();
            }
        }
    }
}
