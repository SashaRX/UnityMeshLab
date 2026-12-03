using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using D=SashaRX.UnityMeshLab.PerforatedFacadeProxyDiagnostic;
namespace SashaRX.UnityMeshLab.Tests
{
    internal static class PerforatedFixture
    {
        internal static StructureProxyInput Repeated(float donorWidth=1,float depth=.2f,bool overlap=false,bool outside=false)
        {
            const int nx=8,ny=5;var p=new List<Vector3>();for(int y=0;y<=ny;++y)for(int x=0;x<=nx;++x)p.Add(new Vector3(x,y,0));var ix=new List<int>();var owners=new List<int>();
            for(int y=0;y<ny;++y)for(int x=0;x<nx;++x){if((x==2||x==5)&&y==2)continue;int a=y*(nx+1)+x;ix.AddRange(new[]{a,a+1,a+nx+2,a,a+nx+2,a+nx+1});owners.AddRange(new[]{0,0});}
            for(int j=0;j<2;++j){int x=j==0?2:5;int a=p.Count;p.AddRange(new[]{new Vector3(x,2,depth),new Vector3(x+donorWidth,2,depth),new Vector3(x+donorWidth,3,depth),new Vector3(x,3,depth)});ix.AddRange(new[]{a,a+1,a+2,a,a+2,a+3});owners.AddRange(new[]{j+1,j+1});if(overlap){ix.AddRange(new[]{a,a+1,a+2,a,a+2,a+3});owners.AddRange(new[]{j+1,j+1});}if(outside){int b=p.Count;p.AddRange(new[]{new Vector3(x,2,depth),new Vector3(x+1,3,depth),new Vector3(x+1,9,depth)});ix.AddRange(new[]{b,b+1,b+2});owners.Add(j+1);}}
            return new StructureProxyInput{Positions=p.ToArray(),Indices=ix.ToArray(),FaceOwners=owners.ToArray(),FaceMaterials=new int[owners.Count],SourceTriangleIds=Enumerable.Range(0,owners.Count).ToArray(),FaceLocalTriangleIds=Enumerable.Range(0,owners.Count).ToArray(),Owners=Enumerable.Range(0,3).Select(i=>new StructureProxySourceOwner{NodeId=i+1}).ToArray(),Nodes=new[]{new StructureProxySourceNode{ParentId=-1},new StructureProxySourceNode{ParentId=0},new StructureProxySourceNode{ParentId=0},new StructureProxySourceNode{ParentId=0}},Up=new Vector3(0,1,0)};
        }
        internal static D.Policy Policy()=>new D.Policy{GeometryOnlyOptIn=true,EnableWindowReceivers=true};
        internal static D.Result Generate(StructureProxyInput source,D.Policy policy=null)=>D.Generate(D.Capture(source,policy??Policy()));
    }
    public class PerforatedFacadeProxyDiagnosticTests
    {
        [Test] public void CombinedReceiverRetainsDonorAndPartitionsEveryFace()
        {
            var source=PerforatedFixture.Repeated();var result=PerforatedFixture.Generate(source);
            Assert.That(result.FilledApertures,Is.EqualTo(2),string.Join("; ",result.Warnings));Assert.That(result.BakeOnlyOwners,Is.EqualTo(2));Assert.That(result.GeneratedTriangles,Is.LessThan(result.BaseTriangles));
            Assert.That(result.CopySourceIndices(),Is.EqualTo(source.Indices));Assert.That(result.CopySourceFaceDomains().Length,Is.EqualTo(result.SourceTriangles));Assert.That(result.CopySourceFaceDomains().All(x=>x>=0),Is.True);Assert.That(result.CopyGeneratedDomainIds().Length,Is.EqualTo(result.GeneratedTriangles));
            Assert.That(result.MayPublish||result.BakeAvailable||result.CompleteRenderMesh,Is.False);Assert.That(result.Receivers.All(x=>x.AugmentedSupportExact&&!x.OriginalSupportPreserved&&x.CopyAddedApertureIndices().Length>0),Is.True);
        }
        [Test] public void SnapshotAndResultDoNotAliasCallerArraysOrPolicy()
        {
            var source=PerforatedFixture.Repeated();var original=(int[])source.Indices.Clone();var policy=PerforatedFixture.Policy();policy.ReceiverOwnerScope=new[]{0};var request=D.Capture(source,policy);source.Nodes[2].ParentId=-1;source.Owners[1].NodeId=-1;source.Indices[0]=999999;source.Positions[0]=new Vector3(999,999,999);policy.GeometryOnlyOptIn=false;policy.ReceiverOwnerScope[0]=999;
            var copy=request.CopySource();copy.Indices[0]=999;request.CopyPolicy().ReceiverOwnerScope[0]=888;var result=D.Generate(request);Assert.That(result.CopySourceIndices(),Is.EqualTo(original));Assert.That(result.FilledApertures,Is.EqualTo(2));
            var generated=result.CopyGeneratedIndices();generated[0]=999;Assert.That(result.CopyGeneratedIndices()[0],Is.Not.EqualTo(999));result.CopySourceFaceDomains()[0]=-1;Assert.That(result.CopySourceFaceDomains()[0],Is.GreaterThanOrEqualTo(0));
            Assert.That(result.AppliesTo(request),Is.True);Assert.That(result.AppliesTo(D.Capture(PerforatedFixture.Repeated(),PerforatedFixture.Policy())),Is.False);
        }
        [Test] public void DefaultAndClassificationCapsReturnExactRaw()
        {
            var source=PerforatedFixture.Repeated();foreach(var policy in new[]{new D.Policy(),new D.Policy{GeometryOnlyOptIn=true,EnableWindowReceivers=true,MaximumTotalWork=0},new D.Policy{GeometryOnlyOptIn=true,MaximumCandidates=0}}){var result=PerforatedFixture.Generate(source,policy);Assert.That(result.CopyGeneratedIndices(),Is.EqualTo(source.Indices));Assert.That(result.FilledApertures,Is.Zero);}
        }
        [Test] public void ReceiverAndCoverageCapsRetainWholeGroups()
        {
            foreach(var policy in new[]{new D.Policy{GeometryOnlyOptIn=true,EnableWindowReceivers=true,MaximumReceiverApertures=1},new D.Policy{GeometryOnlyOptIn=true,EnableWindowReceivers=true,MaximumCoverageWork=1},new D.Policy{GeometryOnlyOptIn=true,EnableWindowReceivers=true,MaximumReceiverWork=2}}){var result=PerforatedFixture.Generate(PerforatedFixture.Repeated(),policy);Assert.That(result.FilledApertures,Is.Zero);Assert.That(result.BakeOnlyOwners,Is.Zero);Assert.That(result.CopyGeneratedIndices(),Is.EqualTo(result.CopyBaseIndices()));}
        }
        [Test] public void CancellationNeverReturnsCandidate()
        {
            var token=new CancellationToken(true);Assert.Throws<OperationCanceledException>(()=>D.Capture(PerforatedFixture.Repeated(),PerforatedFixture.Policy(),token));var request=D.Capture(PerforatedFixture.Repeated(),PerforatedFixture.Policy());Assert.Throws<OperationCanceledException>(()=>D.Generate(request,token));
        }
        [Test] public void InvalidSourceMemoryAndOutputCapsReject()
        {
            var source=PerforatedFixture.Repeated();Assert.Throws<ArgumentException>(()=>D.Capture(source,new D.Policy{MaximumSourceFaces=1}));Assert.Throws<ArgumentException>(()=>D.Capture(source,new D.Policy{MaximumDonorBytes=1}));Assert.Throws<StructureProxyExactGeometry.ProofRejectedException>(()=>PerforatedFixture.Generate(source,new D.Policy{MaximumOutputTriangles=1}));
        }
        [Test] public void ApiPolicyCannotRaiseHardResourceCeilings()
        {
            var source=PerforatedFixture.Repeated();foreach(var policy in new[]{new D.Policy{MaximumCandidates=7001},new D.Policy{MaximumOutputTriangles=500001},new D.Policy{MaximumTotalWork=1500000001},new D.Policy{MaximumDonorBytes=256L*1024*1024+1},new D.Policy{MaximumObservedManagedHeapBytes=1024L*1024*1024+1},new D.Policy{ReceiverOwnerScope=new int[4097]}})Assert.Throws<ArgumentException>(()=>D.Capture(source,policy));
        }
        [Test] public void CaptureFingerprintIncludesUpBoundsAndMetadata()
        {
            var source=PerforatedFixture.Repeated();source.Owners=Enumerable.Range(0,3).Select(i=>new StructureProxySourceOwner{NodeId=i,SourceMeshId="source"+i,GeometrySignature="shape",LocalToCapture=Matrix4x4.identity}).ToArray();source.Nodes=Enumerable.Range(0,3).Select(i=>new StructureProxySourceNode{ParentId=-1,SiblingIndex=i,RelativePath="node"+i}).ToArray();var policy=PerforatedFixture.Policy();string first=D.Capture(source,policy).SourceFingerprint;source.Up=new Vector3(1,0,0);Assert.That(D.Capture(source,policy).SourceFingerprint,Is.Not.EqualTo(first));source.Up=new Vector3(0,1,0);source.Owners[0].LocalBounds=new Bounds(new Vector3(1,2,3),new Vector3(4,5,6));Assert.That(D.Capture(source,policy).SourceFingerprint,Is.Not.EqualTo(first));
        }
    }
}
