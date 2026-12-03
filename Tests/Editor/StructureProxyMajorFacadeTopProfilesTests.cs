using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyMajorFacadeTopProfilesTests
    {
        static Vector3[] Quad(float x0,float x1,float low,float high,float z)=>new[]{new Vector3(x0,low,z),new Vector3(x1,low,z),new Vector3(x1,high,z),new Vector3(x0,low,z),new Vector3(x1,high,z),new Vector3(x0,high,z)};
        static void Fixture(out StructureProxyInput input,out StructureProxyResult current,Quaternion rotation)
        {
            var body=Quad(0,12,0,6,0);var gable=new[]{new Vector3(4,6,0),new Vector3(8,6,0),new Vector3(6,8,0)};
            var witness=Quad(15,21,0,6,0);var unsupported=new[]{new Vector3(0,7,.1f),new Vector3(1,7,.1f),new Vector3(0,7.5f,.1f)};
            var source=body.Concat(gable).Concat(witness).Concat(unsupported).Select(p=>rotation*p).ToArray();
            input=new StructureProxyInput{Positions=source,Indices=Enumerable.Range(0,source.Length).ToArray(),SourceTriangleIds=new[]{10,11,12,13,14,15},FaceOwners=new[]{0,0,0,1,1,2},FaceMaterials=new int[6],Up=rotation*Vector3.up,
                Owners=Enumerable.Range(0,3).Select(i=>new StructureProxySourceOwner{NodeId=i+1,LocalToCapture=Matrix4x4.identity}).ToArray(),Nodes=Enumerable.Range(0,4).Select(i=>new StructureProxySourceNode{ParentId=i==0?-1:0}).ToArray()};
            var points=Quad(0,12,0,8,0).Concat(witness).Concat(unsupported).Select(p=>rotation*p).ToArray();
            current=new StructureProxyResult{Positions=points,Indices=Enumerable.Range(0,points.Length).ToArray(),TrianglePatchIds=new[]{"gable-wall","gable-wall","witness","witness","outside-upper-corner"},
                Patches=new[]{new StructureProxyPatchReport{Id="gable-wall",GeometryKind="OpaquePersistentFacade",Normal=rotation*Vector3.forward,SourceArea=72,SourceTriangles=2,OutputTriangles=2},new StructureProxyPatchReport{Id="witness",GeometryKind="OpaquePersistentFacade",Normal=rotation*Vector3.forward,SourceArea=36,SourceTriangles=2,OutputTriangles=2},new StructureProxyPatchReport{Id="outside-upper-corner",GeometryKind="SourceSupportedEnvelopePlane",Normal=rotation*Vector3.forward,SourceArea=.25f,SourceTriangles=1,OutputTriangles=1}},
                PersistentEvidence=new StructureProxyPersistentReport{PatchSourceTriangleIds=new[]{new[]{10,11},new[]{13,14},new[]{15}},PatchOwnerIds=new[]{new[]{0},new[]{1},new[]{2}}}};
        }
        static bool Build(StructureProxyInput input,StructureProxyResult current,StructureProxySettings policy,out StructureProxyMajorFacadeScaffold.Candidate candidate,out StructureProxyMajorFacadeScaffold.Report report)=>StructureProxyMajorFacadeScaffold.TryBuild(input,current,policy,new StructureProxyMajorFacadeScaffold.Options{Enabled=true,RecoverRectangularBody=false},CancellationToken.None,out candidate,out report);
        [Test] public void LocalizedSourceGableDoesNotRaiseTheWholeWallRectangle()
        {
            Fixture(out var input,out var current,Quaternion.identity);Assert.IsTrue(Build(input,current,new StructureProxySettings(),out var candidate,out var report),report.Conflict);
            var wall=candidate.WallPanels.Single(p=>p.PatchIds.Contains("gable-wall"));Assert.AreEqual(1,report.BoundedTopProfiles);Assert.AreEqual(6,wall.BodyTop);Assert.AreEqual(8,wall.Top);Assert.AreEqual(5,wall.TopProfile.Length);
            Assert.AreEqual(new Vector3(0,6,0),wall.TopProfile[0]);Assert.AreEqual(new Vector3(12,6,0),wall.TopProfile.Last());Assert.Contains(new Vector3(6,8,0),wall.TopProfile);
            Assert.Contains(12,wall.TopProfileSourceTriangleIds);Assert.Contains(12,wall.SourceTriangleIds);Assert.IsTrue(candidate.TrianglePatchIds.Contains("outside-upper-corner"));
            Assert.AreEqual(20,report.RemovedUnsupportedUpperRectangleArea,1e-5);Assert.AreEqual(9,report.WallTriangles);
            Assert.IsFalse(StructureProxyMajorFacadeScaffold.CanRetirePatchToWalls(input,current,"outside-upper-corner",candidate.WallPanels,new StructureProxySettings(),.75f,CancellationToken.None,out _));
        }
        [Test] public void RaisedCapTrianglesStayAboveTheBodyAndShareItsExactBaseEdge()
        {
            Fixture(out var input,out var current,Quaternion.identity);Assert.IsTrue(Build(input,current,new StructureProxySettings(),out var candidate,out var report),report.Conflict);
            var wall=candidate.WallPanels.Single(p=>p.PatchIds.Contains("gable-wall"));var a=new Vector3(4,6,0);var b=new Vector3(8,6,0);int commonEdges=0,capTriangles=0;double area=0;
            for(int face=0;face<candidate.Result.TriangleCount;face++)if(candidate.TrianglePatchIds[face]==wall.Id) {
                var p=Enumerable.Range(face*3,3).Select(i=>candidate.Positions[candidate.Indices[i]]).ToArray();area+=Vector3.Cross(p[1]-p[0],p[2]-p[0]).magnitude*.5;
                if(p.Any(v=>v.y>wall.BodyTop+1e-5f)){capTriangles++;Assert.IsTrue(p.All(v=>v.y>=wall.BodyTop-1e-5f),"A raised cap edge must never fan down through the body.");}
                for(int j=0;j<3;j++)if((p[j].Equals(a)&&p[(j+1)%3].Equals(b))||(p[j].Equals(b)&&p[(j+1)%3].Equals(a)))commonEdges++;
            }
            Assert.AreEqual(1,capTriangles);Assert.AreEqual(2,commonEdges);Assert.AreEqual(76,area,1e-5);
        }
        [Test] public void SourceProfileUsesTheCapturedUpAndFiniteSourceFamily()
        {
            var rotation=Quaternion.Euler(31,47,19);Fixture(out var input,out var current,rotation);Assert.IsTrue(Build(input,current,new StructureProxySettings(),out var candidate,out var report),report.Conflict);
            var wall=candidate.WallPanels.Single(p=>p.PatchIds.Contains("gable-wall"));Assert.AreEqual(1,report.BoundedTopProfiles);Assert.AreEqual(6,wall.BodyTop,2e-5);Assert.AreEqual(8,wall.Top,2e-5);
            Assert.Less((wall.TopProfile[0]-rotation*new Vector3(0,6,0)).magnitude,3e-5);Assert.IsTrue(wall.TopProfile.Any(p=>(p-rotation*new Vector3(6,8,0)).magnitude<3e-5));
        }
        [Test] public void ProtectedUnclaimedSourceCrestCannotBeAddedToTheWall()
        {
            Fixture(out var input,out var current,Quaternion.identity);var policy=new StructureProxySettings{Regions=new[]{new StructureProxyRegion{ProtectBoundary=true,Bounds=new Bounds(new Vector3(6,7.8f,0),new Vector3(.1f,.1f,.1f))}}};
            Assert.IsTrue(Build(input,current,policy,out var candidate,out var report),report.Conflict);Assert.AreEqual(0,report.BoundedTopProfiles);Assert.IsTrue(candidate.TrianglePatchIds.Contains("gable-wall"));
        }
        [Test] public void CoverageRejectsTriangleCrossingAnUpperNotchDespiteCoveredVertices()
        {
            var source=new[]{new Vector3(1,3,0),new Vector3(3,3,0),new Vector3(1,2.8f,0)};
            var input=new StructureProxyInput{Positions=source,Indices=new[]{0,1,2},SourceTriangleIds=new[]{10},FaceOwners=new[]{0},FaceMaterials=new[]{0},Up=Vector3.up,Owners=new[]{new StructureProxySourceOwner{NodeId=0}},Nodes=new[]{new StructureProxySourceNode{ParentId=-1}}};
            var current=new StructureProxyResult{Positions=source,Indices=new[]{0,1,2},TrianglePatchIds=new[]{"cross-notch"},Patches=new[]{new StructureProxyPatchReport{Id="cross-notch",GeometryKind="SourceSupportedEnvelopePlane"}},PersistentEvidence=new StructureProxyPersistentReport{PatchSourceTriangleIds=new[]{new[]{10}},PatchOwnerIds=new[]{new[]{0}}}};
            var panel=new StructureProxyMajorFacadeScaffold.WallPanel{Id="profile",A=Vector3.zero,B=new Vector3(4,0,0),Normal=Vector3.forward,Bottom=0,Top=4,TopProfile=new[]{new Vector3(0,4,0),new Vector3(1,4,0),new Vector3(2,2,0),new Vector3(3,4,0),new Vector3(4,4,0)}};
            Assert.IsFalse(StructureProxyMajorFacadeScaffold.CanRetirePatchToWalls(input,current,"cross-notch",new[]{panel},new StructureProxySettings(),.75f,CancellationToken.None,out var proof));Assert.That(proof.Reason,Does.Contain("current patch"));
        }
    }
}
