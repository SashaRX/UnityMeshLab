using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using S = SashaRX.UnityMeshLab.StructureProxySourceComponents;
using C = SashaRX.UnityMeshLab.StructureProxyExactCoordinateCapture;
using P = SashaRX.UnityMeshLab.StructureProxyOpenSheetProposer;
using T = SashaRX.UnityMeshLab.StructureProxyOpenSheetTraceCertificate;
using G = SashaRX.UnityMeshLab.StructureProxyNativeSurfaceSimplifier;
using E = SashaRX.UnityMeshLab.StructureProxyExactGeometry;
using R = SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;
using F = SashaRX.UnityMeshLab.StructureProxyLocalGraphCertificate.Float3;
namespace SashaRX.UnityMeshLab
{
    // Detached experiment. No Mesh/scene/bake publication or semantic detail deletion.
    internal static class HybridProxyDiagnostic
    {
        internal enum PartKind { FinitePlane, OpenDiskCandidate, OpenDiskSurface, ClosedShell, HoledSurface, BranchingOrNonManifold, Unknown }
        internal enum Disposition { Raw, ExactPlanar, OpenSheetGeometryOnly, VerifiedPlanarTemplate }
        internal enum Gate { Unavailable, Rejected, ExactSourceRetained, Certified }
        internal sealed class Policy
        {
            internal bool GeometryOnlyOptIn;
            internal int MaximumSourceFaces = 500000, MaximumDomainFaces = 1200, MaximumOpenDomains = 8;
            internal int MaximumCandidates = 2048, MaximumPlaneWork = 200000, MaximumOpenWork = 10000000;
            internal long MaximumTotalWork = 300000000, MaximumDonorBytes = 256L*1024*1024, MaximumObservedManagedHeapBytes = 1024L*1024*1024;
            internal int PreferredTriangles = 5000, MaximumOutputTriangles = 500000;
            internal float AllowedDistance = .08f;
            internal string Revision = "hybrid-diagnostic-r1";
        }
        internal sealed class Domain
        {
            public int Id, Owner, Node, Material, SourceComponent, Assembly;
            public int[] SourceFaces, SourceIds, LocalIds, OutputIndices;
            public PartKind Kind;
            public Disposition Outcome;
            public string Reason, SourceFingerprint, CaptureHash, MappingHash, TraceHash, ExactBound;
            public string TemplateEvidence;
            public int TemplateOwner = -1;
            public long WorkCharged;
            public int OutputStart, OutputCount;
            public Gate Geometry = Gate.ExactSourceRetained, FiniteSupport = Gate.ExactSourceRetained;
            public Gate ExternalContacts = Gate.ExactSourceRetained, SourceMaterialTags = Gate.ExactSourceRetained, AuthoredMaterials = Gate.Unavailable, Bake = Gate.Unavailable;
            internal G.Certificate PlaneProof;
            internal C.Request CaptureBinding;
            internal C.Result Capture;
            internal P.Request ProposalBinding;
            internal P.Result Proposal;
        }
        internal sealed class Result
        {
            internal readonly S.Capture Donor;
            internal readonly StructureProxySourceOwner[] Owners;
            internal readonly StructureProxySourceNode[] Nodes;
            internal readonly Domain[] Domains;
            internal readonly int[] OutputIndices, OutputDomainIds, FaceDomainIds;
            internal readonly long WorkCharged, DonorArrayBytes;
            internal readonly int CandidateSlotsUsed, OpenAttempts, SourceComponents;
            internal readonly System.Collections.ObjectModel.ReadOnlyCollection<(int Id,int Owner,int Node,int Component,int Assembly)> DomainMetadata;
            internal readonly System.Collections.ObjectModel.ReadOnlyCollection<string> DomainReportBindings;
            // CandidateSlotsUsed is a conservative admission count; a planar slot may be
            // consumed before a proof-work reservation succeeds. It is not proof calls.
            internal bool TargetReached { get; }
            internal bool MayPublish => false;
            internal Result(S.Inventory source, StructureProxySourceOwner[] owners, StructureProxySourceNode[] nodes,
                List<Domain> domains, long work, long bytes, int candidates, int opens, int target)
            {
                Donor=source.Source; Owners=owners; Nodes=nodes; Domains=domains.ToArray();
                DomainMetadata=Array.AsReadOnly(domains.Select(d=>(d.Id,d.Owner,d.Node,d.SourceComponent,d.Assembly)).ToArray());
                WorkCharged=work; DonorArrayBytes=bytes; CandidateSlotsUsed=candidates; OpenAttempts=opens; SourceComponents=source.Components.Count;
                FaceDomainIds=Enumerable.Repeat(-1,Donor.FaceCount).ToArray();
                var output=new List<int>(); var outputDomains=new List<int>();
                foreach(var d in domains) {
                    d.OutputStart=output.Count/3; d.OutputCount=d.OutputIndices.Length/3;
                    foreach(int f in d.SourceFaces) { if((uint)f>=(uint)Donor.FaceCount||FaceDomainIds[f]!=-1)throw new InvalidOperationException("Duplicate/foreign source disposition."); FaceDomainIds[f]=d.Id; }
                    output.AddRange(d.OutputIndices); outputDomains.AddRange(Enumerable.Repeat(d.Id,d.OutputCount));
                }
                if(FaceDomainIds.Any(d=>d<0))throw new InvalidOperationException("Source omission in final ledger.");
                OutputIndices=output.ToArray(); OutputDomainIds=outputDomains.ToArray(); TargetReached=output.Count/3<=target;
                DomainReportBindings=Array.AsReadOnly(domains.Select(ReportBinding).ToArray());
            }
        }
        internal sealed class Compact
        {
            internal StructureProxyInput Input;
            internal int[] OriginalVertices;
        }
        sealed class Budget
        {
            internal long Used;
            long nextHeapCheck;
            readonly long maximum, maximumHeap;
            readonly CancellationToken token;
            internal Budget(long maximum,long maximumHeap,CancellationToken token){this.maximum=maximum;this.maximumHeap=maximumHeap;this.token=token;}
            internal bool Reserve(int count) { token.ThrowIfCancellationRequested(); if(Used>=nextHeapCheck){if(GC.GetTotalMemory(false)>maximumHeap)throw new E.ProofRejectedException("Observed managed heap guard exceeded; no candidate published.");nextHeapCheck=Used+4096;} if(count<0||Used>maximum-count)return false;Used+=count;return true; }
            internal void Step(){if(!Reserve(1))throw new E.ProofRejectedException("Global classification work exhausted.");}
        }
        readonly struct Plane : IEquatable<Plane>
        {
            readonly R x,y,z,d; readonly int orientation;
            internal readonly bool Valid;
            internal Plane(Vector3 a,Vector3 b,Vector3 c)
            {
                R ax=R.FromFloat(a.x),ay=R.FromFloat(a.y),az=R.FromFloat(a.z);
                R bx=R.FromFloat(b.x)-ax,by=R.FromFloat(b.y)-ay,bz=R.FromFloat(b.z)-az;
                R cx=R.FromFloat(c.x)-ax,cy=R.FromFloat(c.y)-ay,cz=R.FromFloat(c.z)-az;
                R nx=by*cz-bz*cy,ny=bz*cx-bx*cz,nz=bx*cy-by*cx;
                R scale=!nx.IsZero?nx:!ny.IsZero?ny:nz;Valid=!scale.IsZero;orientation=scale.Sign;
                if(!Valid){x=y=z=d=R.Zero;return;}
                x=nx/scale;y=ny/scale;z=nz/scale;d=x*ax+y*ay+z*az;
            }
            public bool Equals(Plane other)=>Valid&&other.Valid&&orientation==other.orientation&&x==other.x&&y==other.y&&z==other.z&&d==other.d;
            public override bool Equals(object other)=>other is Plane p&&Equals(p);
            public override int GetHashCode()=>HashCode.Combine(x,y,z,d,orientation);
        }
        sealed class Dsu
        {
            readonly int[] p;
            internal Dsu(int n){p=Enumerable.Range(0,n).ToArray();}
            internal int Find(int i){while(i!=p[i]){p[i]=p[p[i]];i=p[i];}return i;}
            internal void Join(int a,int b){a=Find(a);b=Find(b);if(a!=b)p[Math.Max(a,b)]=Math.Min(a,b);}
        }
        static List<Domain> Partition(S.Inventory inv,Budget work,CancellationToken token)
        {
            var source=inv.Source;int n=source.FaceCount;var planes=new Plane[n];var planar=new Dsu(n);
            var edges=new Dictionary<(int,int,int,int),List<int>>();
            for(int f=0;f<n;++f) {
                work.Step();planes[f]=new Plane(source.Position(source.Vertex(f*3)),source.Position(source.Vertex(f*3+1)),source.Position(source.Vertex(f*3+2)));
                for(int k=0;k<3;++k){work.Step();int a=inv.PositionSlots[source.Vertex(f*3+k)],b=inv.PositionSlots[source.Vertex(f*3+(k+1)%3)];
                    var key=(source.Owner(f),source.Material(f),Math.Min(a,b),Math.Max(a,b));
                    if(!edges.TryGetValue(key,out var faces))edges.Add(key,faces=new List<int>());faces.Add(f);
                }
            }
            foreach(var faces in edges.Values)if(faces.Count==2){work.Step();if(planes[faces[0]].Equals(planes[faces[1]]))planar.Join(faces[0],faces[1]);}
            var counts=new Dictionary<int,int>();for(int f=0;f<n;++f){work.Step();int root=planar.Find(f);counts[root]=counts.TryGetValue(root,out int c)?c+1:1;}
            // A plane region must contain at least four faces to offer reduction. Smaller faces
            // remain together with curved/profile remainder, never erased or re-labelled detail.
            var isPlane=new bool[n];for(int f=0;f<n;++f)isPlane[f]=planes[f].Valid&&counts[planar.Find(f)]>=4;
            var residual=new Dsu(n);foreach(var faces in edges.Values)if(faces.Count==2&&!isPlane[faces[0]]&&!isPlane[faces[1]]){work.Step();residual.Join(faces[0],faces[1]);}
            var groups=new Dictionary<(bool,int),List<int>>();for(int f=0;f<n;++f){work.Step();var key=(isPlane[f],isPlane[f]?planar.Find(f):residual.Find(f));if(!groups.TryGetValue(key,out var list))groups.Add(key,list=new List<int>());list.Add(f);}
            var domains=new List<Domain>();foreach(var pair in groups.OrderBy(x=>x.Value[0])) {
                token.ThrowIfCancellationRequested();int[] faces=pair.Value.ToArray();int first=faces[0],component=inv.FaceComponents[first];var c=inv.Components[component];
                var d=new Domain{Id=domains.Count,Owner=source.Owner(first),Node=source.Node(first),Material=source.Material(first),SourceComponent=component,Assembly=c.AssemblyId,
                    SourceFaces=faces,SourceIds=faces.Select(source.SourceId).ToArray(),LocalIds=faces.Select(source.LocalId).ToArray(),SourceFingerprint=c.Fingerprint,
                    OutputIndices=faces.SelectMany(f=>new[]{source.Vertex(f*3),source.Vertex(f*3+1),source.Vertex(f*3+2)}).ToArray(),
                    Kind=pair.Key.Item1?PartKind.FinitePlane:Topology(source,inv,faces),Outcome=Disposition.Raw,Reason="Original source retained."};domains.Add(d);
            }
            return domains;
        }
        static PartKind Topology(S.Capture source,S.Inventory inv,int[] faces)
        {
            var edges=new Dictionary<(int,int),List<(int,int)>>();var vertices=new HashSet<int>();
            foreach(int f in faces)for(int k=0;k<3;++k){int a=inv.PositionSlots[source.Vertex(f*3+k)],b=inv.PositionSlots[source.Vertex(f*3+(k+1)%3)];if(a==b)return PartKind.Unknown;vertices.Add(a);var key=(Math.Min(a,b),Math.Max(a,b));if(!edges.TryGetValue(key,out var list))edges.Add(key,list=new List<(int,int)>());list.Add((a,b));}
            if(edges.Values.Any(l=>l.Count>2||l.Count==2&&l[0]==l[1]))return PartKind.BranchingOrNonManifold;
            int boundary=edges.Values.Count(l=>l.Count==1);if(boundary==0)return PartKind.ClosedShell;
            int euler=vertices.Count-edges.Count+faces.Length;
            return euler==1?PartKind.OpenDiskCandidate:euler<1?PartKind.HoledSurface:PartKind.Unknown;
        }
        internal static Compact CompactDomain(S.Capture source,StructureProxySourceOwner[] owners,StructureProxySourceNode[] nodes,int[] faces,bool canonical)
        {
            var originals=new List<int>();var positions=new List<Vector3>();var byOriginal=new Dictionary<int,int>();var byBits=new Dictionary<(int,int,int),int>();var indices=new int[faces.Length*3];
            for(int i=0;i<faces.Length;++i)for(int k=0;k<3;++k){int v=source.Vertex(faces[i]*3+k);if(!byOriginal.TryGetValue(v,out int compact)){
                var p=source.Position(v);var bits=(BitConverter.SingleToInt32Bits(p.x),BitConverter.SingleToInt32Bits(p.y),BitConverter.SingleToInt32Bits(p.z));
                if(!canonical||!byBits.TryGetValue(bits,out compact)){compact=positions.Count;positions.Add(p);originals.Add(v);if(canonical)byBits.Add(bits,compact);}byOriginal.Add(v,compact);
            }indices[i*3+k]=compact;}
            return new Compact{OriginalVertices=originals.ToArray(),Input=new StructureProxyInput{Positions=positions.ToArray(),Indices=indices,FaceOwners=faces.Select(source.Owner).ToArray(),FaceMaterials=faces.Select(source.Material).ToArray(),SourceTriangleIds=faces.Select(source.SourceId).ToArray(),FaceLocalTriangleIds=faces.Select(source.LocalId).ToArray(),Owners=owners,Nodes=nodes}};
        }
        sealed class Template
        {
            internal int Owner;
            internal int[] LocalFaces, CornerLocalIds, CornerNumbers;
        }
        static string TemplateKey(S.Capture source,StructureProxySourceOwner[] owners,Domain domain,Policy policy)
        {
            if(owners==null||(uint)domain.Owner>=(uint)owners.Length)return null;
            var o=owners[domain.Owner];if(string.IsNullOrWhiteSpace(o.SourceMeshId)||string.IsNullOrWhiteSpace(o.GeometrySignature)||domain.LocalIds.Any(x=>x<0))return null;
            return policy.Revision+"|"+o.SourceMeshId+"|"+o.GeometrySignature+"|"+domain.Material+"|"+string.Join(",",domain.LocalIds.OrderBy(x=>x));
        }
        static void SaveTemplate(S.Capture source,Domain domain,string key,Dictionary<string,Template> templates)
        {
            if(key==null||templates.ContainsKey(key))return;
            var corner=new Dictionary<int,(int,int)>();foreach(int face in domain.SourceFaces)for(int k=0;k<3;++k){int v=source.Vertex(face*3+k);if(!corner.ContainsKey(v))corner.Add(v,(source.LocalId(face),k));}
            var mapped=domain.OutputIndices.Select(v=>corner[v]).ToArray();
            templates.Add(key,new Template{Owner=domain.Owner,LocalFaces=domain.LocalIds.OrderBy(x=>x).ToArray(),CornerLocalIds=mapped.Select(x=>x.Item1).ToArray(),CornerNumbers=mapped.Select(x=>x.Item2).ToArray()});
        }
        static bool TryTemplate(S.Capture source,StructureProxySourceOwner[] owners,StructureProxySourceNode[] nodes,
            Domain d,Compact compact,Template template,Dictionary<int,int[]> ownerFaces,Budget budget,Policy policy,CancellationToken token,out string reason)
        {
            reason="Template not evaluated.";
            if(template.Owner==d.Owner)return false;
            int[] a=ownerFaces[template.Owner],b=ownerFaces[d.Owner];
            if(a.Length>8192||b.Length>8192){reason="Complete-owner template proof size limit.";return false;}
            const int correspondenceWork=300000;
            if(!budget.Reserve(correspondenceWork*2)){reason="Global template proof budget exhausted.";return false;}
            d.WorkCharged+=correspondenceWork*2;
            int[] pairFaces=a.Concat(b).OrderBy(x=>x).ToArray();var pair=CompactDomain(source,owners,nodes,pairFaces,false).Input;
            if(!StructureProxyRepeatedSourceEvidence.TryCertify(pair,template.Owner,d.Owner,correspondenceWork,token,out var evidence,out var report)) {reason="Complete-owner correspondence rejected: "+report.Reason;return false;}
            if(!StructureProxyRepeatedSourceEvidence.TryValidateInputBinding(pair,evidence,correspondenceWork,token,out report)){reason="Template source binding rejected: "+report.Reason;return false;}
            var localFaces=new Dictionary<int,int>();for(int i=0;i<compact.Input.FaceLocalTriangleIds.Length;++i)localFaces.Add(compact.Input.FaceLocalTriangleIds[i],i);
            var indices=new int[template.CornerLocalIds.Length];
            for(int i=0;i<indices.Length;++i){if(!localFaces.TryGetValue(template.CornerLocalIds[i],out int face)){reason="Template domain correspondence incomplete.";return false;}indices[i]=compact.Input.Indices[face*3+template.CornerNumbers[i]];}
            if(!budget.Reserve(policy.MaximumPlaneWork)){reason="Global instance revalidation budget exhausted.";return false;}d.WorkCharged+=policy.MaximumPlaneWork;
            var inv=S.Build(compact.Input,policy.MaximumDomainFaces,token);if(inv.Components.Count!=1){reason="Instance domain is disconnected.";return false;}
            var request=new G.ReplacementRequest(inv,inv.Components[0],indices);
            var certifier=new StructureProxyPlanarReplacementCertifier(StructureProxyPlanarReplacementCertifier.PayloadScope.CapturedGeometryProvenanceAndMaterial,
                Math.Min(4096,policy.MaximumDomainFaces),policy.MaximumPlaneWork,policy.MaximumDomainFaces);
            var proof=certifier.Certify(request,token);
            if(!proof.BoundAndPassed(request)){reason="Instantiated candidate revalidation rejected: "+proof.Reason;return false;}
            d.OutputIndices=indices.Select(i=>compact.OriginalVertices[i]).ToArray();d.PlaneProof=proof;
            d.TemplateOwner=template.Owner;d.TemplateEvidence=evidence.InputFingerprint;d.ExactBound="0";
            d.Outcome=Disposition.VerifiedPlanarTemplate;d.Geometry=d.FiniteSupport=d.ExternalContacts=Gate.Certified;
            d.Reason="Full-owner source correspondence and binding passed. Reused local-corner topology was independently re-certified against this instance's actual float32 finite support. "+proof.Reason;
            return true;
        }
        internal static Result Generate(StructureProxyInput input,Policy policy,CancellationToken token=default)
        {
            token.ThrowIfCancellationRequested();if(input==null||policy==null)throw new ArgumentNullException();
            policy=new Policy{GeometryOnlyOptIn=policy.GeometryOnlyOptIn,MaximumSourceFaces=policy.MaximumSourceFaces,MaximumDomainFaces=policy.MaximumDomainFaces,
                MaximumOpenDomains=policy.MaximumOpenDomains,MaximumCandidates=policy.MaximumCandidates,MaximumPlaneWork=policy.MaximumPlaneWork,MaximumOpenWork=policy.MaximumOpenWork,
                MaximumTotalWork=policy.MaximumTotalWork,MaximumDonorBytes=policy.MaximumDonorBytes,MaximumObservedManagedHeapBytes=policy.MaximumObservedManagedHeapBytes,PreferredTriangles=policy.PreferredTriangles,MaximumOutputTriangles=policy.MaximumOutputTriangles,
                AllowedDistance=policy.AllowedDistance,Revision=policy.Revision};
            if(string.IsNullOrWhiteSpace(policy.Revision)||policy.Revision.Length>1024||policy.MaximumSourceFaces<1||policy.MaximumDomainFaces<1||policy.MaximumDomainFaces>4096||policy.MaximumPlaneWork<1||policy.MaximumOpenWork<1||policy.MaximumOpenWork>50000000||policy.MaximumTotalWork<0||policy.MaximumObservedManagedHeapBytes<1||policy.MaximumCandidates<0||policy.MaximumOpenDomains<0||policy.PreferredTriangles<1||policy.MaximumOutputTriangles<1||float.IsNaN(policy.AllowedDistance)||float.IsInfinity(policy.AllowedDistance)||policy.AllowedDistance<0)throw new ArgumentException("Invalid independent quality/resource policy.");
            long bytes=input.Positions==null?long.MaxValue:(long)input.Positions.Length*12+(long)(input.Indices?.Length??0)*4+(long)(input.FaceOwners?.Length??0)*24;
            bytes+=(long)(input.Owners?.Length??0)*112+(long)(input.Nodes?.Length??0)*24;
            if(bytes>policy.MaximumDonorBytes)throw new ArgumentException("Aggregate donor byte limit exceeded before clone.");
            if(GC.GetTotalMemory(false)>policy.MaximumObservedManagedHeapBytes)throw new E.ProofRejectedException("Observed managed heap guard exceeded before capture.");
            var inv=S.Build(input,policy.MaximumSourceFaces,token);var source=inv.Source;
            var owners=input.Owners==null?null:(StructureProxySourceOwner[])input.Owners.Clone();
            var nodes=input.Nodes==null?null:(StructureProxySourceNode[])input.Nodes.Clone();
            var budget=new Budget(policy.MaximumTotalWork,policy.MaximumObservedManagedHeapBytes,token);
            // Inventory itself is a bounded linear pass, charged conservatively up front.
            long inventoryCharge=(long)source.FaceCount*64+(long)source.VertexCount*8;
            if(inventoryCharge>int.MaxValue||!budget.Reserve((int)inventoryCharge))throw new E.ProofRejectedException("Global inventory budget exhausted; no candidate published.");
            var domains=Partition(inv,budget,token);
            var ownerFaces=Enumerable.Range(0,source.FaceCount).GroupBy(source.Owner).ToDictionary(g=>g.Key,g=>g.ToArray());
            var templates=new Dictionary<string,Template>();int candidates=0,opens=0;
            foreach(var d in domains) {
                token.ThrowIfCancellationRequested();
                d.AuthoredMaterials=Gate.Unavailable; // Numerical source tags alone cannot authenticate authored materials.
                if(!policy.GeometryOnlyOptIn){d.Reason="Geometry-only diagnostic opt-in is disabled.";continue;}
                if(d.Kind==PartKind.Unknown||d.Kind==PartKind.BranchingOrNonManifold||d.Kind==PartKind.ClosedShell||d.Kind==PartKind.HoledSurface){d.Reason="Unsupported "+d.Kind+" domain: no available replacement certificate; exact RAW retained.";continue;}
                if(d.SourceFaces.Length>policy.MaximumDomainFaces){d.Reason="Domain face cap exceeded; exact RAW retained.";continue;}
                if(d.Material<0){d.Reason="Unknown source material tag; exact RAW retained.";continue;}
                if(candidates>=policy.MaximumCandidates){d.Reason="Global candidate count exhausted; exact RAW retained.";continue;}
                if(d.Kind==PartKind.FinitePlane) {
                    ++candidates;
                    var compact=CompactDomain(source,owners,nodes,d.SourceFaces,true);string key=TemplateKey(source,owners,d,policy);
                    if(key!=null&&templates.TryGetValue(key,out var template)&&TryTemplate(source,owners,nodes,d,compact,template,ownerFaces,budget,policy,token,out string reuseReason))continue;
                    if(!budget.Reserve(policy.MaximumPlaneWork)){d.Reason="Global planar work budget exhausted; exact RAW retained.";continue;}
                    d.WorkCharged+=policy.MaximumPlaneWork;
                    var reduced=HybridFinitePlaneReducer.Reduce(compact.Input,policy.MaximumPlaneWork,token);
                    if(!reduced.Accepted){d.Reason="Exact planar candidate rejected: "+reduced.Reason;continue;}
                    d.OutputIndices=reduced.Indices.Select(v=>compact.OriginalVertices[v]).ToArray();d.PlaneProof=reduced.Certificate;
                    d.Outcome=Disposition.ExactPlanar;d.Geometry=d.FiniteSupport=d.ExternalContacts=Gate.Certified;d.ExactBound="0";
                    d.Reason=reduced.Reason;SaveTemplate(source,d,key,templates);continue;
                }
                if(opens>=policy.MaximumOpenDomains){d.Reason="Global open-sheet attempt cap exceeded; exact RAW retained.";continue;}
                var original=CompactDomain(source,owners,nodes,d.SourceFaces,false);
                if(original.Input.Positions.Length>4096){d.Reason="Original wedge vertex cap exceeded; exact RAW retained.";continue;}
                int captureWork=Math.Min(10000000,policy.MaximumOpenWork);
                if(!budget.Reserve(captureWork+policy.MaximumOpenWork)){d.Reason="Global open-sheet work budget exhausted; exact RAW retained.";continue;}
                d.WorkCharged+=captureWork+policy.MaximumOpenWork;++opens;++candidates;
                var p=original.Input.Positions.Select(v=>new F(v.x,v.y,v.z)).ToArray();
                var captureRequest=new C.Request(p,original.Input.Indices,original.OriginalVertices,d.SourceIds,
                    original.Input.FaceOwners,original.Input.FaceMaterials,d.Owner,d.Material,policy.Revision+":source-domain:"+d.Id,C.Policy.GeometryOnlyExactCoordinates);
                var capture=C.Capture(captureRequest,captureWork,token);d.CaptureBinding=captureRequest;d.Capture=capture;
                if(!capture.Accepted||!capture.AppliesTo(captureRequest)){d.Kind=PartKind.Unknown;d.Reason="Exact sheet capture rejected: "+capture.Reason;continue;}
                d.Kind=PartKind.OpenDiskSurface;d.CaptureHash=capture.SourceHash;d.MappingHash=capture.MappingHash;
                var proposalRequest=new P.Request(capture.Positions,capture.Indices,policy.AllowedDistance,Math.Max(1,d.SourceFaces.Length/4),capture.SourceHash+":"+capture.MappingHash,P.Capability.OpenSheetGeometryOnly);
                var proposal=P.Generate(proposalRequest,policy.MaximumOpenWork,20000,2048,token);d.ProposalBinding=proposalRequest;d.Proposal=proposal;
                if(!proposal.Accepted||!proposal.AppliesTo(proposalRequest)||proposal.Certificate==null||!proposal.Certificate.AppliesTo(proposal.Trace)||proposal.Trace.SourceHash!=capture.CanonicalHash){d.Reason="Open-sheet proposal rejected: "+proposal.Reason;continue;}
                int[][] canonicalToOriginal=capture.CanonicalToOriginal;d.OutputIndices=proposal.Indices.Select(v=>canonicalToOriginal[v][0]).ToArray();
                d.Outcome=Disposition.OpenSheetGeometryOnly;d.Geometry=Gate.Certified;d.FiniteSupport=d.ExternalContacts=Gate.Unavailable;
                d.ExactBound=proposal.Certificate.PropagatedBound.ToString();d.TraceHash=proposal.Trace.TargetHash;
                d.Reason="Generated open-disk geometry with exact continuous correspondence bound. External contacts, embedding, fine-fold clearance and exact support are unavailable. "+proposal.Reason;
            }
            token.ThrowIfCancellationRequested();long outputCount=domains.Sum(d=>(long)d.OutputIndices.Length/3);
            if(outputCount>policy.MaximumOutputTriangles)throw new E.ProofRejectedException("Hard output triangle limit exceeded; no detached candidate published.");
            if(GC.GetTotalMemory(false)>policy.MaximumObservedManagedHeapBytes)throw new E.ProofRejectedException("Observed managed heap guard exceeded before assembly.");
            var result=new Result(inv,owners,nodes,domains,budget.Used,bytes,candidates,opens,policy.PreferredTriangles);
            Validate(result,token);return result;
        }
        static string ReportBinding(Domain d)
        {
            using(var stream=new System.IO.MemoryStream()){
                using(var w=new System.IO.BinaryWriter(stream,System.Text.Encoding.UTF8,true)){
                    foreach(int v in new[]{d.Id,d.Owner,d.Node,d.Material,d.SourceComponent,d.Assembly,(int)d.Kind,(int)d.Outcome,d.TemplateOwner,d.OutputStart,d.OutputCount,
                        (int)d.Geometry,(int)d.FiniteSupport,(int)d.ExternalContacts,(int)d.SourceMaterialTags,(int)d.AuthoredMaterials,(int)d.Bake})w.Write(v);
                    w.Write(d.WorkCharged);
                    foreach(string value in new[]{d.Reason,d.SourceFingerprint,d.CaptureHash,d.MappingHash,d.TraceHash,d.ExactBound,d.TemplateEvidence}){w.Write(value!=null);if(value!=null)w.Write(value);}
                    foreach(int[] values in new[]{d.SourceFaces,d.SourceIds,d.LocalIds,d.OutputIndices}){w.Write(values.Length);foreach(int v in values)w.Write(v);}
                }
                using(var sha=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(sha.ComputeHash(stream.ToArray()));
            }
        }
        static bool SameBits(Vector3 a,Vector3 b)=>BitConverter.SingleToInt32Bits(a.x)==BitConverter.SingleToInt32Bits(b.x)&&BitConverter.SingleToInt32Bits(a.y)==BitConverter.SingleToInt32Bits(b.y)&&BitConverter.SingleToInt32Bits(a.z)==BitConverter.SingleToInt32Bits(b.z);
        internal static void Validate(Result result,CancellationToken token=default)
        {
            var source=result.Donor;var seen=new bool[source.FaceCount];int count=0,domainIndex=0,outputStart=0;
            if(result.DomainMetadata.Count!=result.Domains.Length||result.DomainReportBindings.Count!=result.Domains.Length||result.FaceDomainIds.Length!=source.FaceCount)throw new InvalidOperationException("Ledger metadata length mismatch.");
            foreach(var d in result.Domains){token.ThrowIfCancellationRequested();
                var metadata=result.DomainMetadata[domainIndex];
                if(ReportBinding(d)!=result.DomainReportBindings[domainIndex])throw new InvalidOperationException("Exported domain report differs from the bound result.");
                if(d.Id!=domainIndex||d.Id!=metadata.Id||d.Owner!=metadata.Owner||d.Node!=metadata.Node||d.SourceComponent!=metadata.Component||d.Assembly!=metadata.Assembly||
                    d.OutputStart!=outputStart||d.OutputCount!=d.OutputIndices.Length/3||d.SourceFaces.Length==0)throw new InvalidOperationException("Ledger domain identity, component, assembly or output range changed.");
                ++domainIndex;outputStart+=d.OutputCount;
                if(d.SourceFaces.Length!=d.SourceIds.Length||d.SourceFaces.Length!=d.LocalIds.Length)throw new InvalidOperationException("Provenance length mismatch.");
                var sourceVertices=new HashSet<int>();for(int i=0;i<d.SourceFaces.Length;++i){int f=d.SourceFaces[i];if((uint)f>=(uint)source.FaceCount||seen[f]||source.Owner(f)!=d.Owner||source.Node(f)!=d.Node||result.FaceDomainIds[f]!=d.Id||source.Material(f)!=d.Material||source.SourceId(f)!=d.SourceIds[i]||source.LocalId(f)!=d.LocalIds[i])throw new InvalidOperationException("Source ownership/provenance partition failed.");seen[f]=true;++count;for(int k=0;k<3;++k)sourceVertices.Add(source.Vertex(f*3+k));}
                if(d.OutputIndices.Length%3!=0||d.OutputIndices.Any(v=>!sourceVertices.Contains(v)))throw new InvalidOperationException("Output vertex escaped generating domain.");
                if(d.Outcome==Disposition.Raw&&!d.OutputIndices.SequenceEqual(d.SourceFaces.SelectMany(f=>new[]{source.Vertex(f*3),source.Vertex(f*3+1),source.Vertex(f*3+2)})))throw new InvalidOperationException("RAW fallback was modified.");
                if(d.Outcome==Disposition.ExactPlanar||d.Outcome==Disposition.VerifiedPlanarTemplate){if(d.PlaneProof==null||!d.PlaneProof.BoundAndPassed(d.PlaneProof.Request))throw new InvalidOperationException("Missing bound planar proof.");
                    var request=d.PlaneProof.Request;var bound=request.Inventory.Source;
                    var byId=d.SourceFaces.ToDictionary(source.SourceId,f=>f);
                    if(bound.FaceCount!=d.SourceFaces.Length)throw new InvalidOperationException("Planar proof source domain length changed.");
                    for(int f=0;f<bound.FaceCount;++f){if(!byId.TryGetValue(bound.SourceId(f),out int original)||bound.Owner(f)!=d.Owner||bound.Material(f)!=d.Material)throw new InvalidOperationException("Planar proof source attribution changed.");
                        for(int k=0;k<3;++k)if(!SameBits(bound.Position(bound.Vertex(f*3+k)),source.Position(source.Vertex(original*3+k))))throw new InvalidOperationException("Planar proof source corners changed.");}
                    if(request.GlobalIndices.Count!=d.OutputIndices.Length)throw new InvalidOperationException("Planar output does not match its proof.");
                    for(int i=0;i<d.OutputIndices.Length;++i)if(!SameBits(bound.Position(request.GlobalIndices[i]),source.Position(d.OutputIndices[i])))throw new InvalidOperationException("Planar output corner does not match proof.");}
                if(d.Outcome==Disposition.OpenSheetGeometryOnly){
                    if(!d.Capture.AppliesTo(d.CaptureBinding)||!d.Proposal.AppliesTo(d.ProposalBinding)||!d.Proposal.Certificate.AppliesTo(d.Proposal.Trace)||!d.Capture.SourceFaceIds.SequenceEqual(d.SourceIds))throw new InvalidOperationException("Missing bound open-sheet proof.");
                    var points=d.Capture.Positions;var target=d.Proposal.Indices;var captured=d.Capture.Indices;
                    if(target.Length!=d.OutputIndices.Length||captured.Length!=d.SourceFaces.Length*3)throw new InvalidOperationException("Open-sheet bound geometry length changed.");
                    for(int i=0;i<captured.Length;++i){var p=points[captured[i]];if(!SameBits(new Vector3(p.X,p.Y,p.Z),source.Position(source.Vertex(d.SourceFaces[i/3]*3+i%3))))throw new InvalidOperationException("Open-sheet source corners changed.");}
                    for(int i=0;i<target.Length;++i){var p=points[target[i]];if(!SameBits(new Vector3(p.X,p.Y,p.Z),source.Position(d.OutputIndices[i])))throw new InvalidOperationException("Open-sheet output does not match proof.");}
                }
            }
            if(!result.OutputIndices.SequenceEqual(result.Domains.SelectMany(d=>d.OutputIndices))||!result.OutputDomainIds.SequenceEqual(result.Domains.SelectMany(d=>Enumerable.Repeat(d.Id,d.OutputCount))))throw new InvalidOperationException("Final assembly differs from certified domain output.");
            if(count!=source.FaceCount||result.OutputDomainIds.Length*3!=result.OutputIndices.Length)throw new InvalidOperationException("Incomplete final source/output ledger.");
        }
    }
}


