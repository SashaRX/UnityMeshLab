using System;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyFacadeInstanceTemplatesTests
    {
        static void Make(out StructureProxyInput source,out StructureProxyResult current,bool rotate=false,float depth=0)
        {
            var local=new[]{new Vector3(0,0,0),new Vector3(4,0,0),new Vector3(4,6,0),new Vector3(0,0,0),new Vector3(4,6,0),new Vector3(0,6,depth)};var a=Matrix4x4.identity;var b=Matrix4x4.identity;b.m03=10;if(rotate){b.m00=0;b.m02=1;b.m20=-1;b.m22=0;}var p=local.Concat(local.Select(b.MultiplyPoint3x4)).ToArray();source=new StructureProxyInput{Positions=p,Indices=Enumerable.Range(0,12).ToArray(),SourceTriangleIds=Enumerable.Range(100,4).ToArray(),FaceOwners=new[]{0,0,1,1},FaceMaterials=new int[4],FaceLocalTriangleIds=new[]{0,1,0,1},Nodes=new StructureProxySourceNode[2],Owners=new[]{new StructureProxySourceOwner{NodeId=0,LocalToCapture=a,SourceMeshId="facade",GeometrySignature="0123456789abcdef0123456789abcdef"},new StructureProxySourceOwner{NodeId=1,LocalToCapture=b,SourceMeshId="facade",GeometrySignature="0123456789abcdef0123456789abcdef"}}};current=new StructureProxyResult{Positions=p,Indices=source.Indices,TrianglePatchIds=new[]{"a","a","b","b"},Patches=new[]{new StructureProxyPatchReport{Id="a",GeometryKind="OpaquePersistentFacade"},new StructureProxyPatchReport{Id="b",GeometryKind="OpaquePersistentFacade"}},PersistentEvidence=new StructureProxyPersistentReport{PatchSourceTriangleIds=new[]{new[]{100,101},new[]{102,103}},PatchOwnerIds=new[]{new[]{0},new[]{1}}}};
        }
        static StructureProxyFacadeInstanceTemplates.Options Options()=>new StructureProxyFacadeInstanceTemplates.Options{Enabled=true,AllowOpaqueFacadeFill=true};
        [Test] public void IdenticalIntactCopiesShareTheSameIntrinsicTemplateBeforeContext()
        {
            Make(out var s,out var c,true);Assert.IsTrue(StructureProxyFacadeInstanceTemplates.TryBuild(s,c,Options(),default,out var result,out var report),report.Reason);Assert.AreEqual(1,result.Templates.Length);Assert.AreEqual(2,result.Domains.Length);Assert.AreSame(result.Domains[0].Template,result.Domains[1].Template);Assert.AreEqual(4,result.Templates[0].MaximumTangent-result.Templates[0].MinimumTangent,1e-5);Assert.AreEqual(6,result.Templates[0].Top-result.Templates[0].Bottom,1e-5);foreach(var d in result.Domains)Assert.IsTrue(StructureProxyFacadeInstanceTemplates.ValidateBinding(s,d,10000,default,out _));
        }
        [Test] public void ProtectedContextIsReportedButNeverSilentlyExempted()
        {
            Make(out var s,out var c);var o=Options();o.Regions=new[]{new StructureProxyRegion{ProtectBoundary=true,Bounds=new Bounds(new Vector3(12,3,0),new Vector3(6,8,1))}};Assert.IsTrue(StructureProxyFacadeInstanceTemplates.TryBuild(s,c,o,default,out var result,out var r),r.Reason);Assert.IsFalse(result.Domains.Single(d=>d.SourceOwnerId==0).IntersectsProtection);Assert.IsTrue(result.Domains.Single(d=>d.SourceOwnerId==1).IntersectsProtection);Assert.AreEqual(4,c.TriangleCount);
        }
        [Test] public void AChangedSourceCopyCannotBorrowItsUnchangedSignature()
        {
            Make(out var s,out var c);s.Positions[10].y+=.01f;Assert.IsFalse(StructureProxyFacadeInstanceTemplates.TryBuild(s,c,Options(),default,out var result,out _));Assert.IsNull(result);
        }
        [Test] public void BroadVolumetricAttachmentsDoNotBecomeWallTemplates()
        {
            Make(out var s,out var c,false,1);Assert.IsFalse(StructureProxyFacadeInstanceTemplates.TryBuild(s,c,Options(),default,out var result,out _));Assert.IsNull(result);
        }
        [Test] public void GetterArraysCannotEnlargeAnExistingCertifiedTemplate()
        {
            Make(out var s,out var c);Assert.IsTrue(StructureProxyFacadeInstanceTemplates.TryBuild(s,c,Options(),default,out var result,out _));var d=result.Domains[0];var old=d.Positions[0];var p=d.Positions;p[0]=Vector3.one*999;Assert.AreEqual(old,d.Positions[0]);var ids=d.SourceTriangleIds;ids[0]=-999;Assert.AreEqual(100,d.SourceTriangleIds[0]);
        }
        [Test] public void StaleSourceDataInvalidatesTheDomainBinding()
        {
            Make(out var s,out var c);Assert.IsTrue(StructureProxyFacadeInstanceTemplates.TryBuild(s,c,Options(),default,out var result,out _));s.Positions[0].x+=.01f;Assert.IsFalse(StructureProxyFacadeInstanceTemplates.ValidateBinding(s,result.Domains[0],10000,default,out _));
        }
        [Test] public void CapturedFootprintRebindIsSeparateImmutableAndMicrometreBounded()
        {
            Make(out var s,out var c);s.Positions[10].y+=.000001f;Assert.IsTrue(StructureProxyFacadeInstanceTemplates.TryBuild(s,c,Options(),default,out var result,out var report),report.Reason);var d=result.Domains.Single(x=>x.SourceOwnerId==1);Assert.LessOrEqual(d.MaximumCoverageRebindBound,d.CoverageRebindLimit);Assert.LessOrEqual(d.CoverageRebindLimit,1e-5);Assert.Greater(d.MaximumCoverageRebindBound,0);var saved=d.CoveragePositions[0];var clone=d.CoveragePositions;clone[0]=Vector3.one*999;Assert.AreEqual(saved,d.CoveragePositions[0]);Assert.AreSame(result.Domains[0].Template,d.Template);
        }
        [Test] public void ExplicitOpaqueFillAndBoundedWorkAreRequired()
        {
            Make(out var s,out var c);Assert.IsFalse(StructureProxyFacadeInstanceTemplates.TryBuild(s,c,new StructureProxyFacadeInstanceTemplates.Options{Enabled=true},default,out _,out _));var o=Options();o.MaximumWork=1;Assert.IsFalse(StructureProxyFacadeInstanceTemplates.TryBuild(s,c,o,default,out var result,out _));Assert.IsNull(result);using(var cancel=new CancellationTokenSource()){cancel.Cancel();Assert.Throws<OperationCanceledException>(()=>StructureProxyFacadeInstanceTemplates.TryBuild(s,c,Options(),cancel.Token,out _,out _));}
        }
    }
}
