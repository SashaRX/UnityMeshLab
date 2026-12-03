using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyMajorFacadeScaffoldTests
    {
        sealed class Fixture
        {
            internal StructureProxyInput Input;
            internal StructureProxyResult Current;
            internal StructureProxySettings Policy=new StructureProxySettings();
        }
        static Fixture Box(bool relief=false,bool portico=false)
        {
            var vertices=new List<Vector3>();var patches=new List<StructureProxyPatchReport>();var patchIds=new List<string>();var owners=new List<int>();var claims=new List<int[]>();var ownerClaims=new List<int[]>();
            void Face(Vector3 a,Vector3 b,Vector3 c,Vector3 d,Vector3 normal,string id,int owner,bool wall,bool fan)
            {
                int first=owners.Count;var center=(a+c)*.5f;var points=fan?new[]{a,b,center,b,c,center,c,d,center,d,a,center}:new[]{a,b,c,a,c,d};
                for(int i=0;i<points.Length;i+=3)if(Vector3.Dot(Vector3.Cross(points[i+1]-points[i],points[i+2]-points[i]),normal)<0){var x=points[i+1];points[i+1]=points[i+2];points[i+2]=x;}
                vertices.AddRange(points);owners.AddRange(Enumerable.Repeat(owner,points.Length/3));patchIds.AddRange(Enumerable.Repeat(id,points.Length/3));
                patches.Add(new StructureProxyPatchReport{Id=id,Normal=normal,GeometryKind=wall?"OpaquePersistentFacade":"SourceSupportedEnvelopePlane",OutputTriangles=points.Length/3,SourceTriangles=points.Length/3,SourceArea=(b-a).magnitude*(d-a).magnitude});
                claims.Add(Enumerable.Range(first,points.Length/3).Select(i=>101+i*3).ToArray());ownerClaims.Add(new[]{owner});
            }
            Face(new Vector3(0,0,0),new Vector3(8,0,0),new Vector3(8,3,0),new Vector3(0,3,0),Vector3.back,"front",0,true,true);
            Face(new Vector3(0,0,4),new Vector3(8,0,4),new Vector3(8,3,4),new Vector3(0,3,4),Vector3.forward,"rear",0,true,true);
            Face(new Vector3(0,0,0),new Vector3(0,0,4),new Vector3(0,3,4),new Vector3(0,3,0),Vector3.left,"left",0,true,true);
            Face(new Vector3(8,0,0),new Vector3(8,0,4),new Vector3(8,3,4),new Vector3(8,3,0),Vector3.right,"right",0,true,true);
            if(relief)Face(new Vector3(2,1,-.1f),new Vector3(3,1,-.1f),new Vector3(3,2,-.1f),new Vector3(2,2,-.1f),Vector3.back,"window",1,false,false);
            if(portico){Face(new Vector3(4,0,-.8f),new Vector3(5,0,-.8f),new Vector3(5,2,-.8f),new Vector3(4,2,-.8f),Vector3.back,"portico",2,false,false);
                Face(new Vector3(4,0,-.1f),new Vector3(5,0,-.1f),new Vector3(5,2,-.1f),new Vector3(4,2,-.1f),Vector3.back,"portico-near",2,false,false);}
            var p=vertices.ToArray();var ix=Enumerable.Range(0,p.Length).ToArray();var ids=Enumerable.Range(0,owners.Count).Select(i=>101+i*3).ToArray();
            return new Fixture{Input=new StructureProxyInput{Positions=p,Indices=ix,FaceOwners=owners.ToArray(),FaceMaterials=new int[owners.Count],SourceTriangleIds=ids,Up=Vector3.up,
                Owners=new[]{new StructureProxySourceOwner{NodeId=1,LocalToCapture=Matrix4x4.identity},new StructureProxySourceOwner{NodeId=2,LocalToCapture=Matrix4x4.identity},new StructureProxySourceOwner{NodeId=3,LocalToCapture=Matrix4x4.identity}},
                Nodes=new[]{new StructureProxySourceNode{ParentId=-1},new StructureProxySourceNode{ParentId=0},new StructureProxySourceNode{ParentId=0},new StructureProxySourceNode{ParentId=0}}},
                Current=new StructureProxyResult{Positions=(Vector3[])p.Clone(),Indices=(int[])ix.Clone(),TrianglePatchIds=patchIds.ToArray(),Patches=patches.ToArray(),PersistentEvidence=new StructureProxyPersistentReport{PatchSourceTriangleIds=claims.ToArray(),PatchOwnerIds=ownerClaims.ToArray()}}};
        }
        static Fixture MissingSideBody()
        {
            var f=Box();var missing=new HashSet<int>(f.Current.PersistentEvidence.PatchSourceTriangleIds[1]);
            var sourceFaces=Enumerable.Range(0,f.Input.SourceTriangleIds.Length).Where(i=>!missing.Contains(f.Input.SourceTriangleIds[i])).ToArray();
            var source=sourceFaces.SelectMany(i=>Enumerable.Range(i*3,3).Select(j=>f.Input.Positions[f.Input.Indices[j]])).Select(p=>new Vector3(p.x,p.y*5f/3f,p.z)).ToList();
            var sourceIds=sourceFaces.Select(i=>f.Input.SourceTriangleIds[i]).ToList();
            var sourceOwners=Enumerable.Repeat(0,sourceFaces.Length).ToList();
            var roof=new[]{new Vector3(-.5f,5.5f,-.5f),new Vector3(8.5f,5.5f,-.5f),new Vector3(8.5f,5.5f,4.5f),new Vector3(-.5f,5.5f,4.5f),new Vector3(2,6.5f,2),new Vector3(6,6.5f,2)};
            var roofFaces=new[]{0,1,5,0,5,4,2,3,4,2,4,5,3,0,4,1,2,5};
            for(int i=0;i<roofFaces.Length;i+=3){var a=roof[roofFaces[i]];var b=roof[roofFaces[i+1]];var c=roof[roofFaces[i+2]];
                if(Vector3.Cross(b-a,c-a).y<0){var save=b;b=c;c=save;}source.AddRange(new[]{a,b,c});sourceIds.Add(2000+i);sourceOwners.Add(3);}
            f.Input.Positions=source.ToArray();f.Input.Indices=Enumerable.Range(0,source.Count).ToArray();f.Input.SourceTriangleIds=sourceIds.ToArray();f.Input.FaceOwners=sourceOwners.ToArray();f.Input.FaceMaterials=new int[sourceIds.Count];
            f.Input.Owners=f.Input.Owners.Concat(new[]{new StructureProxySourceOwner{NodeId=4,LocalToCapture=Matrix4x4.identity}}).ToArray();
            f.Input.Nodes=f.Input.Nodes.Concat(new[]{new StructureProxySourceNode{ParentId=0}}).ToArray();
            var currentFaces=Enumerable.Range(0,f.Current.TriangleCount).Where(i=>f.Current.TrianglePatchIds[i]!="rear").ToArray();
            f.Current.Positions=currentFaces.SelectMany(i=>Enumerable.Range(i*3,3).Select(j=>f.Current.Positions[f.Current.Indices[j]]))
                .Select(p=>new Vector3(p.x,1.5f+p.y*(3.5f/3f),p.z)).ToArray();f.Current.Indices=Enumerable.Range(0,f.Current.Positions.Length).ToArray();
            f.Current.TrianglePatchIds=currentFaces.Select(i=>f.Current.TrianglePatchIds[i]).ToArray();
            f.Current.Patches=f.Current.Patches.Where((p,i)=>i!=1).ToArray();
            f.Current.PersistentEvidence.PatchSourceTriangleIds=f.Current.PersistentEvidence.PatchSourceTriangleIds.Where((p,i)=>i!=1).ToArray();
            f.Current.PersistentEvidence.PatchOwnerIds=f.Current.PersistentEvidence.PatchOwnerIds.Where((p,i)=>i!=1).ToArray();
            return f;
        }
        static bool Build(Fixture f,out StructureProxyMajorFacadeScaffold.Candidate candidate,out StructureProxyMajorFacadeScaffold.Report report,
            StructureProxyMajorFacadeScaffold.Options options=null,CancellationToken token=default)=>StructureProxyMajorFacadeScaffold.TryBuild(f.Input,f.Current,f.Policy,options??new StructureProxyMajorFacadeScaffold.Options{Enabled=true},token,out candidate,out report);

        [Test] public void OfficeLikeBodyBecomesFourQuadsWithOneSharedTopRing()
        {
            var f=Box();var before=(Vector3[])f.Current.Positions.Clone();
            Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict);
            Assert.AreEqual(4,candidate.WallPanels.Length);Assert.AreEqual(8,candidate.Result.TriangleCount);Assert.AreEqual(8,candidate.Positions.Length);
            Assert.AreEqual(1,candidate.RoofFootprints.Length);Assert.AreEqual(4,candidate.RoofFootprints[0].Length);
            Assert.IsTrue(candidate.RoofFootprints[0].All(p=>p.y==3));Assert.IsTrue(report.DiagnosticOnly);Assert.IsFalse(report.RawSourceEquivalent);
            CollectionAssert.AreEqual(before,f.Current.Positions);CollectionAssert.AreEqual(f.Input.SourceTriangleIds,candidate.PatchSourceTriangleIds.SelectMany(x=>x).OrderBy(x=>x).ToArray());
        }
        [Test] public void WholeSmallReliefOwnerBakesButCompleteProjectingAttachmentRemains()
        {
            var f=Box(relief:true,portico:true);Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict);
            Assert.AreEqual(2,report.AbsorbedTriangles);Assert.AreEqual(1,report.AbsorbedOwners);Assert.AreEqual(12,candidate.Result.TriangleCount);
            Assert.IsFalse(candidate.TrianglePatchIds.Contains("window"));Assert.IsTrue(candidate.TrianglePatchIds.Contains("portico"));Assert.IsTrue(candidate.TrianglePatchIds.Contains("portico-near"),"Do not partially bake a projecting structural owner.");
            Assert.LessOrEqual(report.MaximumAbsorbedSourceDistance,.35);
        }
        [Test] public void ProtectedRuptureFacadeRemainsExactAndIsNeverBridgedByABigQuad()
        {
            var f=Box();f.Policy.Regions=new[]{new StructureProxyRegion{ProtectOpenings=true,Bounds=new Bounds(new Vector3(4,1.5f,0),new Vector3(1,1,1))}};
            Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict);Assert.AreEqual(3,candidate.WallPanels.Length);
            var faces=Enumerable.Range(0,candidate.Result.TriangleCount).Where(i=>candidate.TrianglePatchIds[i]=="front").SelectMany(i=>Enumerable.Range(i*3,3).Select(j=>candidate.Positions[candidate.Indices[j]])).ToArray();
            CollectionAssert.AreEqual(f.Current.Positions.Take(12),faces);Assert.AreEqual(0,candidate.RoofFootprints.Length);
        }
        [Test] public void DiagnosticOptionsCannotChangeBudgetOrMutateCapture()
        {
            var f=Box();f.Policy.MaxTriangleCount=6;Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict);
            Assert.IsTrue(report.BudgetExceeded);Assert.IsTrue(candidate.Result.BudgetExceeded);Assert.AreEqual(6,f.Policy.MaxTriangleCount);
            Assert.IsFalse(Build(f,out _,out _,new StructureProxyMajorFacadeScaffold.Options()));
        }
        [Test] public void ThreeWallsRecoverGroundAndMissingSideFromSourceRoofOutlineWithoutFakeSurfaceClaims()
        {
            var f=MissingSideBody();Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict);
            Assert.IsTrue(report.RecoveredRectangularBody);Assert.AreEqual(1,report.InferredClosureWalls);Assert.AreEqual(0,report.RecoveredGroundHeight,1e-6f);
            Assert.AreEqual(4,candidate.WallPanels.Length);Assert.AreEqual(1,candidate.RoofFootprints.Length);Assert.AreEqual(4,candidate.RoofFootprints[0].Length);
            Assert.IsTrue(candidate.WallPanels.All(p=>p.Bottom==0&&p.Top==5));
            var closure=candidate.WallPanels.Single(p=>p.InferredClosure);Assert.AreEqual(4,closure.PlaneDistance,1e-6f);
            Assert.IsEmpty(closure.SourceTriangleIds);Assert.IsEmpty(closure.OwnerIds);Assert.IsNotEmpty(closure.OutlineSourceTriangleIds);
            var reportIndex=Array.FindIndex(candidate.Result.Patches,p=>p.Id==closure.Id);
            Assert.AreEqual("MajorFacadeClosure",candidate.Result.Patches[reportIndex].GeometryKind);
            Assert.IsEmpty(candidate.Result.PersistentEvidence.PatchSourceTriangleIds[reportIndex]);
            Assert.That(report.BodyRecoveryEvidence,Does.Contain("roof"));
        }
        [Test] public void SourceBodyRecoveryUsesCapturedUpRatherThanWorldY()
        {
            var f=MissingSideBody();var rotation=Quaternion.Euler(23,41,12);var translation=new Vector3(10,20,-3);
            f.Input.Positions=f.Input.Positions.Select(p=>rotation*p+translation).ToArray();
            f.Current.Positions=f.Current.Positions.Select(p=>rotation*p+translation).ToArray();
            foreach(var p in f.Current.Patches)p.Normal=rotation*p.Normal;f.Input.Up=rotation*Vector3.up;
            Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict);Assert.IsTrue(report.RecoveredRectangularBody);
            float ground=Vector3.Dot(translation,f.Input.Up.normalized);Assert.AreEqual(ground,report.RecoveredGroundHeight,1e-3f);
            Assert.AreEqual(1,candidate.RoofFootprints.Length);Assert.IsTrue(candidate.RoofFootprints[0].All(p=>Math.Abs(Vector3.Dot(p,candidate.Up)-ground-5)<1e-3f));
        }
        [Test] public void ProtectedOrAdditionalSteppedFacadesNeverBecomeABoxClosure()
        {
            var f=MissingSideBody();f.Policy.Regions=new[]{new StructureProxyRegion{ProtectOpenings=true,Bounds=new Bounds(new Vector3(4,2,0),Vector3.one)}};
            Assert.IsTrue(Build(f,out var protectedCandidate,out var protectedReport),protectedReport.Conflict);Assert.IsFalse(protectedReport.RecoveredRectangularBody);Assert.AreEqual(0,protectedReport.InferredClosureWalls);
            f=Box();var extra=new[]{new Vector3(2,0,-2),new Vector3(2,3,-2),new Vector3(6,3,-2),new Vector3(2,0,-2),new Vector3(6,3,-2),new Vector3(6,0,-2)};
            int sourceOffset=f.Input.Positions.Length,currentOffset=f.Current.Positions.Length;
            f.Input.Positions=f.Input.Positions.Concat(extra).ToArray();f.Input.Indices=f.Input.Indices.Concat(Enumerable.Range(sourceOffset,6)).ToArray();
            f.Input.SourceTriangleIds=f.Input.SourceTriangleIds.Concat(new[]{2000,2001}).ToArray();f.Input.FaceOwners=f.Input.FaceOwners.Concat(new[]{0,0}).ToArray();f.Input.FaceMaterials=f.Input.FaceMaterials.Concat(new[]{0,0}).ToArray();
            f.Current.Positions=f.Current.Positions.Concat(extra).ToArray();f.Current.Indices=f.Current.Indices.Concat(Enumerable.Range(currentOffset,6)).ToArray();f.Current.TrianglePatchIds=f.Current.TrianglePatchIds.Concat(new[]{"step","step"}).ToArray();
            f.Current.Patches=f.Current.Patches.Concat(new[]{new StructureProxyPatchReport{Id="step",GeometryKind="OpaquePersistentFacade",Normal=Vector3.back,SourceTriangles=2,OutputTriangles=2,SourceArea=12}}).ToArray();
            f.Current.PersistentEvidence.PatchSourceTriangleIds=f.Current.PersistentEvidence.PatchSourceTriangleIds.Concat(new[]{new[]{2000,2001}}).ToArray();f.Current.PersistentEvidence.PatchOwnerIds=f.Current.PersistentEvidence.PatchOwnerIds.Concat(new[]{new[]{0}}).ToArray();
            Assert.IsTrue(Build(f,out var stepped,out var report),report.Conflict);Assert.IsFalse(report.RecoveredRectangularBody);Assert.AreEqual(5,stepped.WallPanels.Length);
        }
        [Test] public void ClosedOpaqueBodyAbsorbsInteriorOwnerWithoutRelaxingOutwardFeatureGuard()
        {
            var f=Box(relief:true,portico:true);
            for(int face=0;face<f.Input.FaceOwners.Length;face++)if(f.Input.FaceOwners[face]==1)
                for(int j=0;j<3;j++){int v=f.Input.Indices[face*3+j];var p=f.Input.Positions[v];p.z=2;f.Input.Positions[v]=p;}
            for(int face=0;face<f.Current.TriangleCount;face++)if(f.Current.TrianglePatchIds[face]=="window")
                for(int j=0;j<3;j++){int v=f.Current.Indices[face*3+j];var p=f.Current.Positions[v];p.z=2;f.Current.Positions[v]=p;}
            Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict);Assert.IsTrue(report.RecoveredRectangularBody);
            Assert.IsFalse(candidate.TrianglePatchIds.Contains("window"));Assert.IsTrue(candidate.TrianglePatchIds.Contains("portico"));Assert.IsTrue(candidate.TrianglePatchIds.Contains("portico-near"));
            Assert.Greater(report.MaximumAbsorbedInteriorDistance,.75);Assert.AreEqual(0,report.MaximumAbsorbedSourceDistance,1e-6);
            f.Policy.Regions=new[]{new StructureProxyRegion{ProtectOpenings=true,Bounds=new Bounds(new Vector3(2.5f,1.5f,2),Vector3.one)}};
            Assert.IsTrue(Build(f,out candidate,out report),report.Conflict);Assert.IsTrue(candidate.TrianglePatchIds.Contains("window"),"Protected interior geometry must remain unchanged.");
        }
        [Test] public void InteriorCentroidDoesNotAuthorizeRemovingAnOwnerWithExteriorVertices()
        {
            var f=Box(relief:true);
            for(int face=0;face<f.Input.FaceOwners.Length;face++)if(f.Input.FaceOwners[face]==1)
                for(int j=0;j<3;j++){int v=f.Input.Indices[face*3+j];var p=f.Input.Positions[v];p.x=p.x==2?-1:9;p.z=2;f.Input.Positions[v]=p;}
            for(int face=0;face<f.Current.TriangleCount;face++)if(f.Current.TrianglePatchIds[face]=="window")
                for(int j=0;j<3;j++){int v=f.Current.Indices[face*3+j];var p=f.Current.Positions[v];p.x=p.x==2?-1:9;p.z=2;f.Current.Positions[v]=p;}
            Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict);Assert.IsTrue(report.RecoveredRectangularBody);
            Assert.IsTrue(candidate.TrianglePatchIds.Contains("window"));Assert.AreEqual(0,report.AbsorbedOwners);
        }
        [Test] public void MissingProvenanceExhaustionAndCancellationAreAtomic()
        {
            var f=Box();f.Current.PersistentEvidence.PatchSourceTriangleIds[0]=new[]{-1};Assert.IsFalse(Build(f,out var candidate,out _));Assert.IsNull(candidate);
            f=Box();f.Policy.MaxPlaneComparisons=2;Assert.IsFalse(Build(f,out candidate,out var report));Assert.IsNull(candidate);Assert.LessOrEqual(report.Work,2);
            Assert.Throws<OperationCanceledException>(()=>Build(f,out _,out _,token:new CancellationToken(true)));
        }
    }
}
