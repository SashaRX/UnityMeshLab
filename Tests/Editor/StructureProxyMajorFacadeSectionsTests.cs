using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyMajorFacadeSectionsTests
    {
        sealed class Record
        {
            internal string Id,Kind;
            internal Vector3 Normal;
            internal Vector3[] Current;
            internal int[] Claims;
        }
        sealed class Fixture
        {
            internal readonly List<Vector3> Source=new List<Vector3>();
            internal readonly List<int> SourceOwners=new List<int>();
            internal readonly List<Record> Records=new List<Record>();
            internal StructureProxyInput Input;
            internal StructureProxyResult Current;
            internal StructureProxySettings Policy=new StructureProxySettings();
            internal int[] AddSource(Vector3[] points,int owner)
            {
                int first=SourceOwners.Count;Source.AddRange(points);SourceOwners.AddRange(Enumerable.Repeat(owner,points.Length/3));return Enumerable.Range(first,points.Length/3).Select(i=>100+i).ToArray();
            }
            internal void Add(string id,Vector3[] source,Vector3[] current,Vector3 normal,int owner=0,bool wall=true)
            {
                Records.Add(new Record{Id=id,Kind=wall?"OpaquePersistentFacade":"SourceSupportedEnvelopePlane",Normal=normal,Current=current,Claims=AddSource(source,owner)});
            }
            internal void Finish()
            {
                Input=new StructureProxyInput{Positions=Source.ToArray(),Indices=Enumerable.Range(0,Source.Count).ToArray(),FaceOwners=SourceOwners.ToArray(),FaceMaterials=new int[SourceOwners.Count],SourceTriangleIds=Enumerable.Range(0,SourceOwners.Count).Select(i=>100+i).ToArray(),Up=Vector3.up,
                    Owners=Enumerable.Range(0,8).Select(i=>new StructureProxySourceOwner{NodeId=i+1,LocalToCapture=Matrix4x4.identity}).ToArray(),
                    Nodes=Enumerable.Range(0,9).Select(i=>new StructureProxySourceNode{ParentId=i==0?-1:0}).ToArray()};
                var positions=Records.SelectMany(r=>r.Current).ToArray();
                Current=new StructureProxyResult{Positions=positions,Indices=Enumerable.Range(0,positions.Length).ToArray(),TrianglePatchIds=Records.SelectMany(r=>Enumerable.Repeat(r.Id,r.Current.Length/3)).ToArray(),
                    Patches=Records.Select(r=>new StructureProxyPatchReport{Id=r.Id,GeometryKind=r.Kind,Normal=r.Normal,SourceTriangles=r.Claims.Length,OutputTriangles=r.Current.Length/3,SourceArea=24}).ToArray(),
                    PersistentEvidence=new StructureProxyPersistentReport{PatchSourceTriangleIds=Records.Select(r=>r.Claims).ToArray(),PatchOwnerIds=Records.Select(r=>r.Claims.Select(i=>SourceOwners[i-100]).Distinct().OrderBy(x=>x).ToArray()).ToArray()}};
            }
        }
        static Vector3[] Quad(Vector3 a,Vector3 b,Vector3 c,Vector3 d,Vector3 normal)
        {
            var p=new[]{a,b,c,a,c,d};for(int i=0;i<p.Length;i+=3)if(Vector3.Dot(Vector3.Cross(p[i+1]-p[i],p[i+2]-p[i]),normal)<0){var save=p[i+1];p[i+1]=p[i+2];p[i+2]=save;}return p;
        }
        static Vector3[] Front(float x0,float x1,float z,float low,float high)=>Quad(new Vector3(x0,low,z),new Vector3(x1,low,z),new Vector3(x1,high,z),new Vector3(x0,high,z),Vector3.forward);
        static Fixture Step(bool ground=false,bool mixedDetail=false)
        {
            var f=new Fixture();float low=ground?.75f:0,high=low+6;
            var left=Front(0,4,0,low,high);var right=Front(8,12,0,low,high);
            f.Add("main",left.Concat(right).ToArray(),Front(0,12,0,low,high),Vector3.forward);
            var front=Front(4,8,1.5f,low,high);f.Add("forward",front,front,Vector3.forward);
            var lr=Quad(new Vector3(4,low,0),new Vector3(4,low,1.5f),new Vector3(4,high,1.5f),new Vector3(4,high,0),Vector3.left);
            var rr=Quad(new Vector3(8,low,0),new Vector3(8,low,1.5f),new Vector3(8,high,1.5f),new Vector3(8,high,0),Vector3.right);
            f.Add("left-return",lr,lr,Vector3.left);f.Add("right-return",rr,rr,Vector3.right);
            if(ground){f.AddSource(Front(0,4,0,-.02f,.6f),1);f.AddSource(Front(8,12,0,-.02f,.6f),1);f.AddSource(Front(4,8,1.5f,-.02f,.6f),1);f.AddSource(Front(0,.01f,0,-.5f,-.4f),2);}
            if(mixedDetail){var detail=new[]{new Vector3(1,2,.2f),new Vector3(2,2,.2f),new Vector3(1,3,.2f)};f.Add("covered-detail",detail,detail,Vector3.forward,4,false);
                var projecting=new[]{new Vector3(1,2,4),new Vector3(2,2,4),new Vector3(1,3,4)};f.Add("projecting-attachment",projecting,projecting,Vector3.forward,4,false);}
            f.Finish();return f;
        }
        static bool Build(Fixture f,out StructureProxyMajorFacadeScaffold.Candidate candidate,out StructureProxyMajorFacadeScaffold.Report report,bool absorb=false)=>StructureProxyMajorFacadeScaffold.TryBuild(f.Input,f.Current,f.Policy,new StructureProxyMajorFacadeScaffold.Options{Enabled=true,AbsorbSmallRelief=absorb},CancellationToken.None,out candidate,out report);

        [Test] public void SourceIntervalsPreserveTheStepGapAndAdmitItsTwoTallNarrowReturns()
        {
            var f=Step();Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict);
            Assert.AreEqual(5,candidate.WallPanels.Length);Assert.AreEqual(1,report.SplitFacadeIntervals);Assert.AreEqual(2,report.SourceSupportedReturns);Assert.IsFalse(report.RecoveredRectangularBody);
            var back=candidate.WallPanels.Where(p=>p.Normal.z>.99f&&Math.Abs(p.PlaneDistance)<1e-5).ToArray();Assert.AreEqual(2,back.Length);
            Assert.IsTrue(back.All(p=>Math.Max(p.A.x,p.B.x)<=4.00001f||Math.Min(p.A.x,p.B.x)>=7.99999f));
            Assert.AreEqual(2,candidate.WallPanels.Count(p=>p.TallNarrowReturn));
            CollectionAssert.AreEquivalent(f.Current.PersistentEvidence.PatchSourceTriangleIds.SelectMany(x=>x),candidate.PatchSourceTriangleIds.SelectMany(x=>x));
        }
        [Test] public void DistributedSourceBaseBandsSetGroundWithoutFollowingATinyLowOutlier()
        {
            var f=Step(ground:true);Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict);
            Assert.AreEqual(5,report.GroundExtendedPanels);Assert.IsTrue(candidate.WallPanels.All(p=>Math.Abs(p.Bottom+.02f)<1e-5));
            Assert.IsTrue(candidate.WallPanels.All(p=>!string.IsNullOrEmpty(p.GroundEvidence)));Assert.IsFalse(report.RecoveredRectangularBody);
        }
        [Test] public void CoveredPatchCanRetireWhileItsSameOwnerProjectingDomainRemains()
        {
            var f=Step(mixedDetail:true);Assert.IsTrue(Build(f,out var candidate,out var report,true),report.Conflict);
            Assert.IsFalse(candidate.TrianglePatchIds.Contains("covered-detail"));Assert.IsTrue(candidate.TrianglePatchIds.Contains("projecting-attachment"));
            Assert.AreEqual(1,report.RetiredCoveredPatchDomains);var proof=report.CoveredDomains.Single();Assert.IsTrue(proof.Passed);Assert.AreEqual("covered-detail",proof.PatchId);
            Assert.AreEqual(1,proof.CurrentTriangles);Assert.AreEqual(1,proof.SourceTriangles);Assert.LessOrEqual(proof.MaximumSourceNormalOffset,.201);
        }
        [Test] public void PublicCoverageGateChecksTheCompleteActualClaimSetAndProtection()
        {
            var f=Step(mixedDetail:true);Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict);
            Assert.IsTrue(StructureProxyMajorFacadeScaffold.CanRetirePatchToWalls(f.Input,f.Current,"covered-detail",candidate.WallPanels,f.Policy,.75f,CancellationToken.None,out var proof),proof.Reason);
            int covered=Array.FindIndex(f.Current.Patches,p=>p.Id=="covered-detail"),outside=Array.FindIndex(f.Current.Patches,p=>p.Id=="projecting-attachment");
            f.Current.PersistentEvidence.PatchSourceTriangleIds[covered]=f.Current.PersistentEvidence.PatchSourceTriangleIds[covered].Concat(f.Current.PersistentEvidence.PatchSourceTriangleIds[outside]).ToArray();
            Assert.IsFalse(StructureProxyMajorFacadeScaffold.CanRetirePatchToWalls(f.Input,f.Current,"covered-detail",candidate.WallPanels,f.Policy,.75f,CancellationToken.None,out proof));
            Assert.That(proof.Reason,Does.Contain("source claims"));
            f=Step(mixedDetail:true);f.Policy.Regions=new[]{new StructureProxyRegion{ProtectBoundary=true,Bounds=new Bounds(new Vector3(1.5f,2.5f,.2f),Vector3.one)}};
            Assert.IsFalse(StructureProxyMajorFacadeScaffold.CanRetirePatchToWalls(f.Input,f.Current,"covered-detail",candidate.WallPanels,f.Policy,.75f,CancellationToken.None,out proof));
            Assert.That(proof.Reason,Does.Contain("protected"));
        }
        [Test] public void RejectingOneSourceIntervalRetainsItsEntireOriginalPatch()
        {
            var f=Step();foreach(int id in f.Records.Single(r=>r.Id=="main").Claims.Skip(2))
                for(int j=0;j<3;j++){int index=(id-100)*3+j;var p=f.Input.Positions[index];if(p.x==12)p.x=8.1f;f.Input.Positions[index]=p;}
            Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict);
            Assert.IsTrue(candidate.TrianglePatchIds.Contains("main"));Assert.IsFalse(candidate.WallPanels.Any(p=>p.PatchIds.Contains("main")));
            Assert.IsTrue(report.Facades.Any(d=>d.Decision.StartsWith("Atomic split family",StringComparison.Ordinal)));
            CollectionAssert.AreEquivalent(f.Current.PersistentEvidence.PatchSourceTriangleIds.SelectMany(x=>x),candidate.PatchSourceTriangleIds.SelectMany(x=>x));
        }
        [Test] public void ProtectionRejectingOneJoinedIntervalRollsBackTheWholeFamily()
        {
            var f=Step();var neighbor=Quad(new Vector3(-.1f,0,-4),new Vector3(-.1f,0,0),new Vector3(-.1f,6,0),new Vector3(-.1f,6,-4),Vector3.left);
            f.Add("outer-neighbor",neighbor,neighbor,Vector3.left);f.Finish();
            // Original patches are on x>=0 or x=-.1. Only the proposed common-corner
            // extension would cross this protected gap between the original surfaces.
            f.Policy.Regions=new[]{new StructureProxyRegion{ProtectOpenings=true,Bounds=new Bounds(new Vector3(-.05f,2,0),new Vector3(.02f,1,.02f))}};
            Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict);
            Assert.IsTrue(candidate.TrianglePatchIds.Contains("main"));Assert.IsFalse(candidate.WallPanels.Any(p=>p.PatchIds.Contains("main")));
            var original=f.Records.Single(r=>r.Id=="main").Current;
            var retained=Enumerable.Range(0,candidate.Result.TriangleCount).Where(i=>candidate.TrianglePatchIds[i]=="main").SelectMany(i=>Enumerable.Range(i*3,3).Select(j=>candidate.Positions[candidate.Indices[j]])).ToArray();
            CollectionAssert.AreEqual(original,retained);
        }
        [Test] public void ProtectedReturnRemainsExactRatherThanCompletingAnInventedBox()
        {
            var f=Step();f.Policy.Regions=new[]{new StructureProxyRegion{ProtectOpenings=true,Bounds=new Bounds(new Vector3(4,2,.75f),new Vector3(.2f,1,1))}};
            var original=f.Records.Single(r=>r.Id=="left-return").Current;
            Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict);Assert.IsFalse(report.RecoveredRectangularBody);
            var retained=Enumerable.Range(0,candidate.Result.TriangleCount).Where(i=>candidate.TrianglePatchIds[i]=="left-return").SelectMany(i=>Enumerable.Range(i*3,3).Select(j=>candidate.Positions[candidate.Indices[j]])).ToArray();
            CollectionAssert.AreEqual(original,retained);
        }

        static Fixture BoundaryFixture(Quaternion rotation)
        {
            var f=Step(ground:true,mixedDetail:true);
            var skirt=new[]{new Vector3(3.9f,-.08f,.1f),new Vector3(4.2f,-.08f,.1f),new Vector3(4.1f,.4f,.1f)};
            f.Add("joined-corner-skirt",skirt,skirt,Vector3.forward,4,false);f.Finish();
            f.Input.Positions=f.Input.Positions.Select(p=>rotation*p).ToArray();f.Input.Up=rotation*Vector3.up;
            f.Current.Positions=f.Current.Positions.Select(p=>rotation*p).ToArray();foreach(var report in f.Current.Patches)report.Normal=rotation*report.Normal;
            return f;
        }
        static StructureProxyMajorFacadeScaffold.Options BoundaryOptions()=>new StructureProxyMajorFacadeScaffold.Options{Enabled=true,AllowJoinedBoundaryRelief=true};
        [TestCase(false)] [TestCase(true)] public void ExplicitJoinedCornerAndSourceGroundPolicyRetiresOnlyTheCompleteBoundedDomain(bool rotate)
        {
            var f=BoundaryFixture(rotate?Quaternion.Euler(21,37,11):Quaternion.identity);
            Assert.IsTrue(Build(f,out var strict,out var initial),initial.Conflict);
            Assert.IsFalse(StructureProxyMajorFacadeScaffold.CanRetirePatchToWalls(f.Input,f.Current,"joined-corner-skirt",strict.WallPanels,f.Policy,.75f,CancellationToken.None,out _));
            Assert.IsTrue(StructureProxyMajorFacadeScaffold.CanRetirePatchToWalls(f.Input,f.Current,"joined-corner-skirt",strict.WallPanels,f.Policy,BoundaryOptions(),CancellationToken.None,out var proof),proof.Reason);
            Assert.IsTrue(proof.UsedJoinedCornerRelief);Assert.IsTrue(proof.UsedSourceGroundSkirt);Assert.AreEqual(.2,proof.MaximumTangentialBoundaryRelief,2e-5);Assert.AreEqual(.06,proof.MaximumGroundSkirtRelief,2e-5);
            Assert.IsTrue(StructureProxyMajorFacadeScaffold.TryBuild(f.Input,f.Current,f.Policy,BoundaryOptions(),CancellationToken.None,out var candidate,out var report),report.Conflict);
            Assert.IsFalse(candidate.TrianglePatchIds.Contains("joined-corner-skirt"));Assert.IsTrue(candidate.TrianglePatchIds.Contains("projecting-attachment"));
        }
        [Test] public void BoundaryReliefDoesNotPadOpenEndsTopOrUnwitnessedGround()
        {
            var f=BoundaryFixture(Quaternion.identity);Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict);
            var options=BoundaryOptions();foreach(var panel in candidate.WallPanels)panel.HasDistributedSourceGround=false;
            Assert.IsFalse(StructureProxyMajorFacadeScaffold.CanRetirePatchToWalls(f.Input,f.Current,"joined-corner-skirt",candidate.WallPanels,f.Policy,options,CancellationToken.None,out _));
            foreach(var panel in candidate.WallPanels)panel.HasDistributedSourceGround=true;
            int face=Array.IndexOf(f.Current.TrianglePatchIds,"joined-corner-skirt");
            for(int j=0;j<3;j++){int vertex=f.Current.Indices[face*3+j];var p=f.Current.Positions[vertex];p.x-=4.4f;p.y=2+(j==2?.4f:0);f.Current.Positions[vertex]=p;}
            Assert.IsFalse(StructureProxyMajorFacadeScaffold.CanRetirePatchToWalls(f.Input,f.Current,"joined-corner-skirt",candidate.WallPanels,f.Policy,options,CancellationToken.None,out _));
            var above=new[]{new Vector3(1,6.8f,.1f),new Vector3(2,6.8f,.1f),new Vector3(1,6.9f,.1f)};for(int j=0;j<3;j++)f.Current.Positions[f.Current.Indices[face*3+j]]=above[j];
            Assert.IsFalse(StructureProxyMajorFacadeScaffold.CanRetirePatchToWalls(f.Input,f.Current,"joined-corner-skirt",candidate.WallPanels,f.Policy,options,CancellationToken.None,out _));
        }
        [Test] public void BoundaryReliefChecksAllSourceClaimsAndProtectedGeometry()
        {
            var f=BoundaryFixture(Quaternion.identity);Assert.IsTrue(Build(f,out var candidate,out var report),report.Conflict);
            int covered=Array.FindIndex(f.Current.Patches,p=>p.Id=="joined-corner-skirt"),outside=Array.FindIndex(f.Current.Patches,p=>p.Id=="projecting-attachment");
            f.Current.PersistentEvidence.PatchSourceTriangleIds[covered]=f.Current.PersistentEvidence.PatchSourceTriangleIds[covered].Concat(f.Current.PersistentEvidence.PatchSourceTriangleIds[outside]).ToArray();
            Assert.IsFalse(StructureProxyMajorFacadeScaffold.CanRetirePatchToWalls(f.Input,f.Current,"joined-corner-skirt",candidate.WallPanels,f.Policy,BoundaryOptions(),CancellationToken.None,out var proof));Assert.That(proof.Reason,Does.Contain("source claims"));
            f=BoundaryFixture(Quaternion.identity);f.Policy.Regions=new[]{new StructureProxyRegion{ProtectBoundary=true,Bounds=new Bounds(new Vector3(4,0,.1f),new Vector3(.1f,.2f,.1f))}};
            Assert.IsFalse(StructureProxyMajorFacadeScaffold.CanRetirePatchToWalls(f.Input,f.Current,"joined-corner-skirt",candidate.WallPanels,f.Policy,BoundaryOptions(),CancellationToken.None,out proof));Assert.That(proof.Reason,Does.Contain("protected"));
        }
    }
}
