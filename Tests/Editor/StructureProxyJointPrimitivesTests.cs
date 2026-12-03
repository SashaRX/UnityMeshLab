using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyJointPrimitivesTests
    {
        sealed class Fixture
        {
            internal StructureProxyInput Input;
            internal StructureProxyResult Current;
            internal StructureProxySettings Policy=new StructureProxySettings();
        }
        static void Wing(List<Vector3> p,int axis,float plane,float lo,float hi,bool fan)
        {
            int along=axis==0?2:0;var a=Vector3.zero;a[axis]=plane;a[along]=0;a.y=lo;
            var b=a;b[along]=2;var c=b;c.y=hi;var d=a;d.y=hi;var center=(a+c)*.5f;
            var points=fan?new[]{a,b,center,b,c,center,c,d,center,d,a,center}:new[]{a,b,c,a,c,d};
            if(Vector3.Cross(points[1]-points[0],points[2]-points[0])[axis]>0)
                for(int i=0;i<points.Length;i+=3){var x=points[i+1];points[i+1]=points[i+2];points[i+2]=x;}
            p.AddRange(points);
        }
        static Fixture Create(bool gap=false,bool backing=false)
        {
            var owner=new List<Vector3>();
            for(int axis=0;axis<=2;axis+=2) {
                if(gap&&(!backing||axis==0)){Wing(owner,axis,0,0,1,true);Wing(owner,axis,0,3,4,true);}
                else Wing(owner,axis,0,0,4,true);
            }
            // Negative-facing wings require backing on the positive side. Only the X wing
            // is gapped: the complete Z wing preserves the backing wall's existing junction.
            var rear=new List<Vector3>();if(backing)Wing(rear,0,.02f,0,4,false);
            var source=owner.Concat(owner.Select(p=>p+Vector3.right*10)).Concat(rear).ToArray();
            int nf=owner.Count/3,nr=rear.Count/3;
            var sources=Enumerable.Range(0,source.Length/3).Select(i=>101+i*7).ToArray();
            var current=owner.Concat(rear).ToArray();
            var reports=new List<StructureProxyPatchReport>{new StructureProxyPatchReport{Id="support",GeometryKind="SourceSupportedEnvelopePlane",OutputTriangles=nf,SourceTriangles=nf}};
            var claims=new List<int[]>{sources.Take(nf).ToArray()};var own=new List<int[]>{new[]{0}};
            if(backing){reports.Add(new StructureProxyPatchReport{Id="wall",GeometryKind="OpaquePersistentFacade",OutputTriangles=nr,SourceTriangles=nr});claims.Add(sources.Skip(nf*2).ToArray());own.Add(new[]{2});}
            return new Fixture {
                Input=new StructureProxyInput{Positions=source,Indices=Enumerable.Range(0,source.Length).ToArray(),SourceTriangleIds=sources,
                    FaceOwners=Enumerable.Repeat(0,nf).Concat(Enumerable.Repeat(1,nf)).Concat(Enumerable.Repeat(2,nr)).ToArray(),FaceMaterials=new int[sources.Length],
                    Up=Vector3.up,Owners=new[]{new StructureProxySourceOwner{NodeId=1,LocalToCapture=Matrix4x4.identity,GeometrySignature="same",SourceMeshId="mesh"},
                        new StructureProxySourceOwner{NodeId=2,LocalToCapture=Matrix4x4.Translate(Vector3.right*10),GeometrySignature="same",SourceMeshId="mesh"},
                        new StructureProxySourceOwner{NodeId=3,LocalToCapture=Matrix4x4.identity}},
                    Nodes=new[]{new StructureProxySourceNode{ParentId=-1},new StructureProxySourceNode{ParentId=0},new StructureProxySourceNode{ParentId=0},new StructureProxySourceNode{ParentId=0}}},
                Current=new StructureProxyResult{Positions=current,Indices=Enumerable.Range(0,current.Length).ToArray(),TrianglePatchIds=Enumerable.Repeat("support",nf).Concat(Enumerable.Repeat("wall",nr)).ToArray(),
                    Patches=reports.ToArray(),PersistentEvidence=new StructureProxyPersistentReport{PatchSourceTriangleIds=claims.ToArray(),PatchOwnerIds=own.ToArray()}}
            };
        }
        static bool Build(Fixture f,out StructureProxyJointPrimitives.Candidate candidate,out StructureProxyJointPrimitives.Report report,
            StructureProxyJointPrimitives.Options options=null,CancellationToken token=default)=>StructureProxyJointPrimitives.TryBuild(f.Input,f.Current,f.Policy,
                options??new StructureProxyJointPrimitives.Options{Enabled=true},token,out candidate,out report);

        [Test] public void JointWingsShareOneIndexedCornerAndPreserveSourceClaims()
        {
            var f=Create();var before=(Vector3[])f.Current.Positions.Clone();
            Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict+string.Join(";",report.Decisions.Select(d=>d.Reason)));
            Assert.AreEqual(4,candidate.Result.TriangleCount);Assert.AreEqual(6,candidate.Positions.Length);
            Assert.AreEqual(4,report.RemovedTriangles);Assert.IsTrue(report.Decisions.Single().SharedCorner);
            CollectionAssert.AreEqual(before,f.Current.Positions);
            CollectionAssert.AreEqual(f.Current.PersistentEvidence.PatchSourceTriangleIds[0],candidate.PatchSourceTriangleIds[0]);
            Assert.IsFalse(report.RawSourceEquivalent);
        }
        [Test] public void MissingMasonryCannotBecomeAnUnsupportedSolidPrism()
        {
            var f=Create(gap:true);Assert.IsFalse(Build(f,out var candidate,out var report));Assert.IsNull(candidate);
            Assert.That(report.Decisions.Single().Reason,Does.Contain("opaque-wall support"));
        }
        [Test] public void ExistingOpaqueWallCanSupportExplicitPolicyGapFill()
        {
            var f=Create(gap:true,backing:true);
            Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict+string.Join(";",report.Decisions.Select(d=>d.Reason)));
            Assert.AreEqual(6,candidate.Result.TriangleCount);Assert.IsTrue(report.Decisions.Single(d=>d.Selected).ProjectedPolicySupport);
            Assert.IsFalse(report.RawSourceEquivalent);Assert.IsTrue(report.Decisions.Single(d=>d.Selected).ExternalContactsPreserved);
        }
        [Test] public void ABackingProjectionInFrontOfTheOutwardWingIsRejected()
        {
            var f=Create(gap:true,backing:true);
            for(int i=0;i<f.Input.Indices.Length/3;i++)if(f.Input.FaceOwners[i]==2)
                for(int j=0;j<3;j++){int v=f.Input.Indices[i*3+j];var p=f.Input.Positions[v];p.x=-.02f;f.Input.Positions[v]=p;}
            for(int i=0;i<f.Current.Indices.Length/3;i++)if(f.Current.TrianglePatchIds[i]=="wall")
                for(int j=0;j<3;j++){int v=f.Current.Indices[i*3+j];var p=f.Current.Positions[v];p.x=-.02f;f.Current.Positions[v]=p;}
            Assert.IsFalse(Build(f,out var candidate,out var report));Assert.IsNull(candidate);
            Assert.That(report.Decisions.Single().Reason,Does.Contain("opaque-wall support"));
        }
        [Test] public void ProtectedWholeOwnerIsUnchanged()
        {
            var f=Create();f.Policy.Regions=new[]{new StructureProxyRegion{ProtectBoundary=true,Bounds=new Bounds(new Vector3(0,2,0),Vector3.one)}};
            Assert.IsFalse(Build(f,out _,out var report));Assert.That(report.Decisions.Single().Reason,Does.Contain("protection"));
        }
        [Test] public void MissingRepeatedGeometryAndInvalidClaimsFailClosed()
        {
            var f=Create();f.Input.Owners[1].GeometrySignature="different";Assert.IsFalse(Build(f,out _,out _));
            f=Create();f.Current.PersistentEvidence.PatchSourceTriangleIds[0]=new[]{999999};Assert.IsFalse(Build(f,out _,out _));
        }
        [Test] public void StrictBudgetStatusIsPreservedOnTheCompleteCandidate()
        {
            var f=Create();f.Policy.MaxTriangleCount=3;Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict);
            Assert.IsTrue(candidate.Result.BudgetExceeded);Assert.IsTrue(report.BudgetExceeded);Assert.AreEqual(3,f.Policy.MaxTriangleCount);
        }
        [Test] public void DisabledLargerErrorWorkLimitAndCancellationDoNotPartiallyPublish()
        {
            var f=Create();Assert.IsFalse(Build(f,out _,out _,new StructureProxyJointPrimitives.Options()));
            Assert.IsFalse(Build(f,out _,out _,new StructureProxyJointPrimitives.Options{Enabled=true,MaximumBackingDepth=.2f}));
            f.Policy.MaxPlaneComparisons=1;Assert.IsFalse(Build(f,out var candidate,out var report));Assert.IsNull(candidate);Assert.LessOrEqual(report.Work,1);
            var cancellation=new CancellationToken(true);Assert.Throws<OperationCanceledException>(()=>Build(f,out _,out _,token:cancellation));
        }
    }
}
