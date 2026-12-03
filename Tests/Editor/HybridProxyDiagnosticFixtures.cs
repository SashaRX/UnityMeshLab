using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using H=SashaRX.UnityMeshLab.HybridProxyDiagnostic;
namespace SashaRX.UnityMeshLab
{
    internal static class HybridProxyDiagnosticFixtures
    {
        static void Need(bool condition,string reason){if(!condition)throw new Exception(reason);}
        static StructureProxyInput Grid(int n,bool curved=false)
        {
            var p=new List<Vector3>();var faces=new List<int>();for(int y=0;y<=n;++y)for(int x=0;x<=n;++x)p.Add(new Vector3(x,y,curved?(float)(.025*((x%2==0?1:-1)+(y%2==0?1:-1))):0));
            for(int y=0;y<n;++y)for(int x=0;x<n;++x){int a=y*(n+1)+x;faces.AddRange(new[]{a,a+1,a+n+2,a,a+n+2,a+n+1});}
            return Local(p.ToArray(),faces.ToArray());
        }
        static StructureProxyInput Local(Vector3[] p,int[] f)=>new StructureProxyInput{Positions=p,Indices=f,FaceOwners=new int[f.Length/3],FaceMaterials=new int[f.Length/3],SourceTriangleIds=Enumerable.Range(0,f.Length/3).ToArray(),FaceLocalTriangleIds=Enumerable.Range(0,f.Length/3).ToArray()};
        internal static StructureProxyInput Mixed()
        {
            var positions=new List<Vector3>();var indices=new List<int>();var owners=new List<int>();var locals=new List<int>();var ownerInfo=new List<StructureProxySourceOwner>();var nodes=new List<StructureProxySourceNode>();
            void Add(StructureProxyInput part,float sx,float sy,float sz,float tx,string identity,bool damage=false)
            {
                int owner=ownerInfo.Count,start=positions.Count;var matrix=Matrix4x4.identity;matrix.m00=sx;matrix.m11=sy;matrix.m22=sz;matrix.m03=tx;
                for(int i=0;i<part.Positions.Length;++i){var p=part.Positions[i];positions.Add(new Vector3(p.x*sx+tx,p.y*sy,p.z*sz+(damage&&i==part.Positions.Length/2?.125f:0)));}
                indices.AddRange(part.Indices.Select(v=>v+start));owners.AddRange(Enumerable.Repeat(owner,part.Indices.Length/3));locals.AddRange(Enumerable.Range(0,part.Indices.Length/3));
                ownerInfo.Add(new StructureProxySourceOwner{NodeId=owner,LocalToCapture=matrix,SourceMeshId=identity,GeometrySignature="0123456789abcdef0123456789abcdef"});
                nodes.Add(new StructureProxySourceNode{ParentId=-1,SiblingIndex=owner,RelativePath=owner%2==0?"Window_Rail_FakeName":"Wall_Thin_Detail_FakeName"});
            }
            Add(Grid(3),1,1,1,0,"plane");Add(Grid(3),2,3,1,8,"plane");Add(Grid(3),-1,1,1,22,"plane");Add(Grid(3),1,1,1,26,"plane",true);
            Add(Grid(4,true),1,1,1,34,"curved");
            Add(Local(new[]{new Vector3(0,0,0),new Vector3(1,0,0),new Vector3(0,1,0),new Vector3(0,0,1)},new[]{0,2,1,0,1,3,1,2,3,2,0,3}),1,1,1,42,"closed");
            Add(Local(new[]{new Vector3(0,0,0),new Vector3(3,0,0),new Vector3(3,3,0),new Vector3(0,3,0),new Vector3(1,1,0),new Vector3(2,1,0),new Vector3(2,2,0),new Vector3(1,2,0)},new[]{0,1,5,0,5,4,1,2,6,1,6,5,2,3,7,2,7,6,3,0,4,3,4,7}),1,1,1,46,"hole");
            Add(Local(new[]{new Vector3(0,0,0),new Vector3(1,0,0),new Vector3(0,1,0),new Vector3(0,-1,0),new Vector3(0,0,1)},new[]{0,1,2,1,0,3,0,1,4}),1,1,1,52,"branch");
            return new StructureProxyInput{Positions=positions.ToArray(),Indices=indices.ToArray(),FaceOwners=owners.ToArray(),FaceMaterials=new int[owners.Count],SourceTriangleIds=Enumerable.Range(0,owners.Count).ToArray(),FaceLocalTriangleIds=locals.ToArray(),Owners=ownerInfo.ToArray(),Nodes=nodes.ToArray()};
        }
        internal static int Run()
        {
            int checks=0;var source=Mixed();var p=(Vector3[])source.Positions.Clone();var f=(int[])source.Indices.Clone();
            var policy=new H.Policy{GeometryOnlyOptIn=true,MaximumTotalWork=100000000};var r=H.Generate(source,policy);H.Validate(r);++checks;
            Need(r.FaceDomainIds.Length==source.Indices.Length/3&&r.Domains.Sum(d=>d.SourceFaces.Length)==source.Indices.Length/3,"complete mixed partition");++checks;
            Need(r.Domains.Any(d=>d.Outcome==H.Disposition.ExactPlanar),"mixed planar path");++checks;
            Need(r.Domains.Any(d=>d.Outcome==H.Disposition.VerifiedPlanarTemplate&&d.Owner==1),"nonuniform-scale complete-owner reuse");++checks;
            Need(r.Domains.Where(d=>d.Owner==2).All(d=>d.Outcome!=H.Disposition.VerifiedPlanarTemplate),"reflection must not reuse");++checks;
            Need(r.Domains.Where(d=>d.Owner==3).All(d=>d.Outcome!=H.Disposition.VerifiedPlanarTemplate),"changed source cannot reuse");++checks;
            Need(r.Domains.Any(d=>d.Outcome==H.Disposition.OpenSheetGeometryOnly),"mixed generated open sheet");++checks;
            Need(r.Domains.Where(d=>d.Owner==5).All(d=>d.Outcome==H.Disposition.Raw),"closed shell retained");++checks;
            Need(r.Domains.Where(d=>d.Owner==6).All(d=>d.Outcome==H.Disposition.Raw),"hole retained without filled replacement");++checks;
            Need(r.Domains.Where(d=>d.Owner==7).All(d=>d.Outcome==H.Disposition.Raw),"branch retained");++checks;
            Need(r.Domains.All(d=>d.Bake==H.Gate.Unavailable)&&!r.MayPublish,"no publication capability");++checks;
            Need(source.Indices.SequenceEqual(f)&&source.Positions.SelectMany(v=>new[]{v.x,v.y,v.z}).SequenceEqual(p.SelectMany(v=>new[]{v.x,v.y,v.z})),"source arrays unchanged");++checks;
            var disabled=H.Generate(source,new H.Policy());Need(disabled.Domains.All(d=>d.Outcome==H.Disposition.Raw),"disabled path RAW");++checks;
            var capped=H.Generate(source,new H.Policy{GeometryOnlyOptIn=true,MaximumCandidates=0});Need(capped.Domains.All(d=>d.Outcome==H.Disposition.Raw),"candidate cap RAW");++checks;
            var work=H.Generate(source,new H.Policy{GeometryOnlyOptIn=true,MaximumTotalWork=20000});Need(work.Domains.All(d=>d.Outcome==H.Disposition.Raw),"global proof budget RAW");++checks;
            bool rejected=false;try{H.Generate(source,new H.Policy{MaximumOutputTriangles=1});}catch(StructureProxyExactGeometry.ProofRejectedException){rejected=true;}Need(rejected,"hard output cap rejects full result");++checks;
            using(var cancel=new CancellationTokenSource()){cancel.Cancel();bool caught=false;try{H.Generate(source,policy,cancel.Token);}catch(OperationCanceledException){caught=true;}Need(caught,"pre-cancel no result");++checks;}
            bool bytes=false;try{H.Generate(source,new H.Policy{MaximumDonorBytes=1});}catch(ArgumentException){bytes=true;}Need(bytes,"donor byte cap");++checks;
            var names=Mixed();for(int i=0;i<names.Nodes.Length;++i)names.Nodes[i].RelativePath="UNRELATED";var renamed=H.Generate(names,policy);Need(r.OutputIndices.SequenceEqual(renamed.OutputIndices),"names do not affect geometry");++checks;
            var changed=Mixed();int changedVertex=changed.Indices[Array.FindIndex(changed.FaceOwners,o=>o==1)*3];changed.Positions[changedVertex].x+=.125f;
            var changedResult=H.Generate(changed,policy);Need(changedResult.Domains.Where(d=>d.Owner==1).All(d=>d.Outcome!=H.Disposition.VerifiedPlanarTemplate),"changed coplanar source with same signature rejects correspondence");++checks;
            var shear=Mixed();var owner=shear.Owners[1];owner.LocalToCapture.m01=1.5f;shear.Owners[1]=owner;
            foreach(int v in Enumerable.Range(0,shear.FaceOwners.Length).Where(i=>shear.FaceOwners[i]==1).SelectMany(i=>shear.Indices.Skip(i*3).Take(3)).Distinct())shear.Positions[v].x+=shear.Positions[v].y*.5f;
            var sheared=H.Generate(shear,policy);Need(sheared.Domains.Any(d=>d.Owner==1&&d.Outcome==H.Disposition.VerifiedPlanarTemplate),"sheared instance independently revalidated");++checks;
            var noProof=H.Generate(source,new H.Policy{GeometryOnlyOptIn=true,MaximumPlaneWork=1,MaximumOpenWork=1});Need(noProof.Domains.All(d=>d.Outcome==H.Disposition.Raw),"exhausted local proofs retain RAW");++checks;
            bool heap=false;try{H.Generate(source,new H.Policy{MaximumObservedManagedHeapBytes=1});}catch(StructureProxyExactGeometry.ProofRejectedException){heap=true;}Need(heap,"observed heap guard fails closed");++checks;
            var plane=r.Domains.First(d=>d.Outcome==H.Disposition.ExactPlanar);int old=plane.OutputIndices[0];plane.OutputIndices[0]=plane.OutputIndices[1];bool tamper=false;try{H.Validate(r);}catch(InvalidOperationException){tamper=true;}plane.OutputIndices[0]=old;Need(tamper,"exported plane output is bound to proof");++checks;
            old=r.OutputIndices[0];r.OutputIndices[0]=r.OutputIndices[1];tamper=false;try{H.Validate(r);}catch(InvalidOperationException){tamper=true;}r.OutputIndices[0]=old;Need(tamper,"assembled output bound to domain outputs");++checks;
            var oldPosition=source.Positions[0];source.Positions[0]=new Vector3(999,999,999);Need(r.Donor.Position(0).x==oldPosition.x,"one immutable aggregate donor");source.Positions[0]=oldPosition;++checks;
            using(var cancellation=new CancellationTokenSource()){cancellation.CancelAfter(5);bool caught=false;try{H.Generate(Grid(80),new H.Policy{GeometryOnlyOptIn=true},cancellation.Token);}catch(OperationCanceledException){caught=true;}Need(caught,"mid-flight cancellation returns no result");++checks;}
            void Tamper(Action change,Action restore,string message){change();bool caught=false;try{H.Validate(r);}catch(InvalidOperationException){caught=true;}restore();Need(caught,message);}
            var d0=r.Domains[0];int saved=r.FaceDomainIds[0];Tamper(()=>r.FaceDomainIds[0]=-123,()=>r.FaceDomainIds[0]=saved,"partition mapping bound");++checks;
            int node=d0.Node;Tamper(()=>d0.Node=-123,()=>d0.Node=node,"node metadata bound");++checks;
            int start=d0.OutputStart;Tamper(()=>d0.OutputStart=-123,()=>d0.OutputStart=start,"output start bound");++checks;
            int component=d0.SourceComponent;Tamper(()=>d0.SourceComponent=-123,()=>d0.SourceComponent=component,"source component bound");++checks;
            int assembly=d0.Assembly;Tamper(()=>d0.Assembly=-123,()=>d0.Assembly=assembly,"source assembly bound");++checks;
            int id=d0.Id;Tamper(()=>d0.Id=-123,()=>d0.Id=id,"domain ID bound");++checks;
            string bound=plane.ExactBound;Tamper(()=>plane.ExactBound="999999",()=>plane.ExactBound=bound,"reported exact bound authenticated");++checks;
            string fingerprint=d0.SourceFingerprint;Tamper(()=>d0.SourceFingerprint="changed",()=>d0.SourceFingerprint=fingerprint,"reported source fingerprint authenticated");++checks;
            H.Validate(r);return checks;
        }
    }
}
