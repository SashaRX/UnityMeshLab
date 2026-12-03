using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using P=SashaRX.UnityMeshLab.PerforatedFacadeReducer;
namespace SashaRX.UnityMeshLab.Tests
{
    public class PerforatedFacadeReducerTests
    {
    static void Check(bool ok,string name,object detail=null){Assert.That(ok,Is.True,name+": "+detail);}
    static StructureProxyInput Input(Vector3[] p,int[] ix){int n=ix.Length/3;return new StructureProxyInput{Positions=p,Indices=ix,FaceOwners=new int[n],FaceMaterials=new int[n],SourceTriangleIds=Enumerable.Range(0,n).ToArray()};}
    static StructureProxyInput Grid(int nx,int ny,Func<int,int,bool> remove)
    {
        var p=new Vector3[(nx+1)*(ny+1)];for(int y=0;y<=ny;++y)for(int x=0;x<=nx;++x)p[y*(nx+1)+x]=new Vector3(x,y,0);
        var ix=new List<int>();for(int y=0;y<ny;++y)for(int x=0;x<nx;++x){if(remove(x,y))continue;int a=y*(nx+1)+x,b=a+1,c=a+nx+2,d=a+nx+1;ix.AddRange(new[]{a,b,c,a,c,d});}return Input(p,ix.ToArray());
    }
    static void Accept(string name,StructureProxyInput input,int holes,int maximum=20000000)
    {
        var before=(int[])input.Indices.Clone();var result=P.Reduce(input,maximum);
        Check(result.Accepted&&result.Certificate.Passed,name,new{reason=result.Reason,source=input.Indices.Length/3,output=result.Indices.Length/3});
        Check(result.BoundarySigns.Count(s=>s<0)==holes,name+" hole count");
        Check(before.SequenceEqual(input.Indices),name+" immutable donor");
    }
    static StructureProxyInput Arch()
    {
        var inner=new List<Vector3>{new Vector3(-2,-2,0),new Vector3(2,-2,0),new Vector3(2,0,0)};
        for(int i=1;i<=8;++i){double angle=Math.PI*i/8;inner.Add(new Vector3((float)(2*Math.Cos(angle)),(float)(2*Math.Sin(angle)),0));}
        int n=inner.Count;var p=new List<Vector3>(inner);
        foreach(var v in inner){float s=5/Math.Max(Math.Abs(v.x),Math.Abs(v.y));p.Add(new Vector3(v.x*s,v.y*s,0));}
        var ix=new List<int>();for(int i=0;i<n;++i){int j=(i+1)%n;var mid=(p[i]+p[j]+p[n+i]+p[n+j])*.25f;int m=p.Count;p.Add(mid);ix.AddRange(new[]{n+i,n+j,m,n+j,j,m,j,i,m,i,n+i,m});}
        return Input(p.ToArray(),ix.ToArray());
    }
    [Test] public void AllFiniteDomainRegressions()
    {
        Accept("rectangle multiple holes",Grid(16,10,(x,y)=>x>=2&&x<4&&y>=3&&y<6||x>=7&&x<9&&y>=2&&y<5||x>=12&&x<14&&y>=6&&y<8),3);
        Accept("nine repeated disjoint windows",Grid(10,10,(x,y)=>(x==2||x==5||x==8)&&(y==2||y==5||y==8)),9);
        Accept("large arch opening",Arch(),1);
        Accept("boundary notch",Grid(8,8,(x,y)=>x>=3&&x<5&&y>=4),0);
        Accept("narrow bridge",Grid(10,8,(x,y)=>x>=4&&x<6&&y!=3),0);
        Accept("repeated windows and differing large opening",Grid(26,12,(x,y)=>(x==2||x==6||x==10)&&y>=3&&y<5||x>=17&&x<24&&y>=2&&y<10),4);
        var touch=Grid(7,7,(x,y)=>x>=1&&x<3&&y>=1&&y<3||x>=3&&x<5&&y>=3&&y<5);var tr=P.Reduce(touch,20000000);Check(!tr.Accepted&&tr.Reason.Contains("touching"),"touching contours fail closed",tr.Reason);
        var opposite=Grid(5,5,(x,y)=>x==2&&y==2);int[] src=opposite.Indices;opposite=Input(opposite.Positions,src.Concat(Enumerable.Range(0,src.Length/3).SelectMany(i=>new[]{src[i*3],src[i*3+2],src[i*3+1]})).ToArray());Check(!P.Reduce(opposite,20000000).Accepted,"opposite layers fail closed");
        var noisy=Grid(8,8,(x,y)=>x>=3&&x<5&&y>=3&&y<5);noisy.Positions[11].z=.000001f;Check(!P.Reduce(noisy,20000000).Accepted,"near-plane noise is not exact support");
        var bounded=P.Reduce(noisy,20000000,default,true,.0002f);Check(bounded.Accepted&&!bounded.Exact&&bounded.GraphProof.AppliesTo(bounded.GraphBinding),"near-plane bounded proposal with exact finite footprint",bounded.Reason);
        noisy.Positions[11].z=.02f;Check(!P.Reduce(noisy,20000000,default,true,.0002f).Accepted,"bounded proposal rejects excessive displacement");
        var transform=Grid(8,8,(x,y)=>x>=3&&x<5&&y>=3&&y<5);for(int i=0;i<transform.Positions.Length;++i){var v=transform.Positions[i];transform.Positions[i]=new Vector3(12+2*v.x,-8+4*v.y,3+2*v.x+4*v.y);}Accept("translated tilted nonuniform affine transform",transform,1);
        var mirrored=Grid(8,8,(x,y)=>x>=3&&x<5&&y>=3&&y<5);for(int i=0;i<mirrored.Positions.Length;++i){var v=mirrored.Positions[i];mirrored.Positions[i]=new Vector3(-v.x,v.y,0);}Accept("mirrored winding",mirrored,1);
        var small=Grid(8,8,(x,y)=>x>=3&&x<5&&y>=3&&y<5);Check(!P.Reduce(small,0).Accepted,"zero work budget");Check(!P.Reduce(small,3000).Accepted,"bounded work exhaustion");
        Check(!P.Reduce(small,-1).Accepted,"negative work budget");
        var oversized=Input(new[]{new Vector3(0,0,0),new Vector3(1,0,0),new Vector3(0,1,0)},new int[4097*3]);Check(!P.Reduce(oversized,20000000).Accepted,"oversized input rejected before allocation-heavy inventory");
        var holeInventory=StructureProxySourceComponents.Build(small,4096);var fillRequest=new StructureProxyNativeSurfaceSimplifier.ReplacementRequest(holeInventory,holeInventory.Components[0],new[]{0,8,80,0,80,72});
        Check(!new StructureProxyPlanarReplacementCertifier(StructureProxyPlanarReplacementCertifier.PayloadScope.CapturedGeometryProvenanceAndMaterial,4096,20000000).Certify(fillRequest,default).Passed,"filled hole cannot receive exact original-support certificate");
        var donorPositions=(Vector3[])small.Positions.Clone();var donorIds=(int[])small.SourceTriangleIds.Clone();P.Reduce(small,20000000);Check(donorPositions.SequenceEqual(small.Positions)&&donorIds.SequenceEqual(small.SourceTriangleIds),"source positions and provenance retained unchanged");
        var receiverSource=Grid(16,10,(x,y)=>x>=2&&x<4&&y>=3&&y<6||x>=7&&x<9&&y>=2&&y<5||x>=12&&x<14&&y>=6&&y<8);var receiver=P.ProposeReceiver(receiverSource,new[]{1,2},20000000);
        Check(receiver.Built&&receiver.AugmentedSupportExact&&!receiver.OriginalSupportPreserved&&!receiver.MayPublish,"explicit receiver proves source plus patches, never original support",receiver.Reason);
        Check(receiver.AddedApertureIndices.Length>=12,"two selected rectangular apertures retain subdivided boundary in explicit added surface ledger");
        Check(!P.ProposeReceiver(receiverSource,new[]{0},20000000).Built,"receiver cannot remove outer contour");
        Check(!P.ProposeReceiver(receiverSource,new[]{1,1},20000000).Built,"receiver rejects repeated aperture IDs");
        var coveragePoints=new[]{new Vector3(0,0,0),new Vector3(4,0,0),new Vector3(4,4,0),new Vector3(0,4,0),new Vector3(1,1,.2f),new Vector3(2,1,.2f),new Vector3(2,2,.2f),new Vector3(5,2,.2f),new Vector3(1,1,.4f)};int[] rectangle={0,1,2,0,2,3};
        Check(ReceiverProjectedCoverage.Prove(coveragePoints,new[]{4,5,6},rectangle,2,100000,out _,out _),"complete donor projected triangle covered");
        Check(!ReceiverProjectedCoverage.Prove(coveragePoints,new[]{4,5,7},rectangle,2,100000,out _,out _),"donor beyond receiver remains geometry");
        Check(ReceiverProjectedCoverage.Prove(coveragePoints,new[]{4,5,8},rectangle,2,100000,out _,out _),"degenerate donor projection segment covered");
        Check(!ReceiverProjectedCoverage.Prove(coveragePoints,new[]{4,7,8},rectangle,2,100000,out _,out _),"degenerate donor segment outside receiver rejected");
        Check(!ReceiverProjectedCoverage.Prove(coveragePoints,new[]{4,5,6},rectangle.Concat(rectangle).ToArray(),2,100000,out _,out _),"overlapping receiver does not fake coverage");
        Check(!ReceiverProjectedCoverage.Prove(coveragePoints,new[]{4,5,6},rectangle,2,0,out _,out _),"donor coverage work exhaustion");
        bool cancelled=false;try{P.Reduce(small,20000000,new CancellationToken(true));}catch(OperationCanceledException){cancelled=true;}Check(cancelled,"cancellation propagation");
    }
    }
}
