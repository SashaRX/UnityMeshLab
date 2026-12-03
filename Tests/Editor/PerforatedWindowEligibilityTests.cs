using System;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using D=SashaRX.UnityMeshLab.PerforatedFacadeProxyDiagnostic;
namespace SashaRX.UnityMeshLab.Tests
{
    public class PerforatedWindowEligibilityTests
    {
        [Test] public void PhysicalSizesUseOrthonormalPlaneAtAllRotations()
        {
            foreach(double angle in new[]{0,40,65,90})foreach(float width in new[]{1f,4f}){double a=angle*Math.PI/180;var p=new[]{new Vector3(0,0,0),new Vector3((float)(width*Math.Cos(a)),0,(float)(width*Math.Sin(a))),new Vector3((float)(width*Math.Cos(a)),1.2f,(float)(width*Math.Sin(a))),new Vector3(0,1.2f,0)};bool eligible=PerforatedWindowEligibility.MeasurePhysical(p,out double shortSide,out double longSide,out double area);Assert.That(eligible,Is.EqualTo(width==1),angle+"deg width"+width);Assert.That(longSide,Is.EqualTo(Math.Max(width,1.2)).Within(1e-5));}
        }
        [Test] public void DuplicateDonorCoverageCannotDoubleCountMissingArea()
        {
            var result=PerforatedFixture.Generate(PerforatedFixture.Repeated(.8f,.2f,true));Assert.That(result.FilledApertures,Is.Zero);Assert.That(result.BakeOnlyOwners,Is.Zero);
        }
        [Test] public void OverlappingFullDonorsPassWithoutInflatingCoverage()
        {
            var result=PerforatedFixture.Generate(PerforatedFixture.Repeated(1,.2f,true));Assert.That(result.FilledApertures,Is.EqualTo(2));Assert.That(result.Receivers.All(r=>r.MinimumApertureDonorCoverage==1),Is.True);
        }
        [Test] public void ExcessiveDepthAndIncompleteOwnerRemainGeometry()
        {
            foreach(var source in new[]{PerforatedFixture.Repeated(1,.66f),PerforatedFixture.Repeated(1,.2f,false,true)}){var result=PerforatedFixture.Generate(source);Assert.That(result.FilledApertures,Is.Zero);Assert.That(result.BakeOnlyOwners,Is.Zero);}
        }
        [Test] public void UnrelatedAbsentAndInvalidAncestryNeverRetireDonors()
        {
            foreach(int kind in new[]{0,1,2}){var source=PerforatedFixture.Repeated();if(kind==0){source.Nodes[2].ParentId=-1;source.Nodes[3].ParentId=-1;}else if(kind==1)source.Nodes=null;else{source.Nodes[2].ParentId=2;source.Nodes[3].ParentId=3;}var result=PerforatedFixture.Generate(source);Assert.That(result.FilledApertures,Is.Zero);Assert.That(result.BakeOnlyOwners,Is.Zero);Assert.That(result.WithheldDonors.Count,Is.GreaterThan(0));}
        }
        [Test] public void FullyOverlappingSeparateDonorOwnerIsWithheld()
        {
            var source=PerforatedFixture.Repeated();int n=source.Indices.Length/3;source.Indices=source.Indices.Concat(source.Indices.Skip((n-4)*3).Take(6)).ToArray();source.FaceOwners=source.FaceOwners.Concat(new[]{3,3}).ToArray();source.FaceMaterials=source.FaceMaterials.Concat(new[]{0,0}).ToArray();source.SourceTriangleIds=Enumerable.Range(0,n+2).ToArray();source.FaceLocalTriangleIds=Enumerable.Range(0,n+2).ToArray();source.Owners=source.Owners.Concat(new[]{new StructureProxySourceOwner{NodeId=2}}).ToArray();var result=PerforatedFixture.Generate(source);Assert.That(result.FilledApertures,Is.EqualTo(2));CollectionAssert.DoesNotContain(result.CopyBakeOnlyOwners(),3);Assert.That(result.WithheldDonors.Any(w=>w.Owner==3&&w.Reason.Contains("marginal")),Is.True);
        }
        [Test] public void SameParentFartherLayerCannotSupplyMissingNearCoverage()
        {
            var source=PerforatedFixture.Repeated(.8f);int oldVertices=source.Positions.Length,oldFaces=source.Indices.Length/3;var points=source.Positions.ToList();var indices=source.Indices.ToList();var owners=source.FaceOwners.ToList();
            for(int j=0;j<2;++j){float x=j==0?2:5;int a=points.Count;points.AddRange(new[]{new Vector3(x,2,.5f),new Vector3(x+1,2,.5f),new Vector3(x+1,3,.5f),new Vector3(x,3,.5f)});indices.AddRange(new[]{a,a+1,a+2,a,a+2,a+3});owners.AddRange(new[]{3+j,3+j});}
            source.Positions=points.ToArray();source.Indices=indices.ToArray();source.FaceOwners=owners.ToArray();source.FaceMaterials=new int[owners.Count];source.SourceTriangleIds=Enumerable.Range(0,owners.Count).ToArray();source.FaceLocalTriangleIds=Enumerable.Range(0,owners.Count).ToArray();source.Owners=source.Owners.Concat(new[]{new StructureProxySourceOwner{NodeId=2},new StructureProxySourceOwner{NodeId=3}}).ToArray();var result=PerforatedFixture.Generate(source);Assert.That(result.FilledApertures,Is.Zero);Assert.That(result.BakeOnlyOwners,Is.Zero);Assert.That(result.WithheldDonors.Any(w=>w.Owner>=3&&w.Reason.Contains("signed-depth")),Is.True);
        }
        [Test] public void EqualNearLayersAndOwnerSpanningLayersFailClosed()
        {
            foreach(bool bridge in new[]{false,true}){
                var source=PerforatedFixture.Repeated(bridge?.8f:1f);var points=source.Positions.ToList();var indices=source.Indices.ToList();var owners=source.FaceOwners.ToList();
                for(int j=0;j<2;++j){float x=j==0?2:5,z=bridge?.5f:-.2f;int a=points.Count;points.AddRange(new[]{new Vector3(x,2,z),new Vector3(x+1,2,z),new Vector3(x+1,3,z),new Vector3(x,3,z)});indices.AddRange(new[]{a,a+1,a+2,a,a+2,a+3});int owner=bridge?j+1:j+3;owners.AddRange(new[]{owner,owner});}
                source.Positions=points.ToArray();source.Indices=indices.ToArray();source.FaceOwners=owners.ToArray();source.FaceMaterials=new int[owners.Count];source.SourceTriangleIds=Enumerable.Range(0,owners.Count).ToArray();source.FaceLocalTriangleIds=Enumerable.Range(0,owners.Count).ToArray();if(!bridge)source.Owners=source.Owners.Concat(new[]{new StructureProxySourceOwner{NodeId=2},new StructureProxySourceOwner{NodeId=3}}).ToArray();
                var result=PerforatedFixture.Generate(source);Assert.That(result.FilledApertures,Is.Zero);Assert.That(result.BakeOnlyOwners,Is.Zero);Assert.That(result.WithheldDonors.Any(w=>w.Reason.Contains(bridge?"cannot bridge":"Equally near")),Is.True);
            }
        }
        [Test] public void EligibilityBudgetExhaustionRetainsBase()
        {
            var result=PerforatedFixture.Generate(PerforatedFixture.Repeated(),new D.Policy{GeometryOnlyOptIn=true,EnableWindowReceivers=true,MaximumEligibilityWork=1});Assert.That(result.FilledApertures,Is.Zero);Assert.That(result.CopyGeneratedIndices(),Is.EqualTo(result.CopyBaseIndices()));
        }
        [Test] public void IsolatedAndDifferingLargeAperturesDoNotGainFamilyEvidence()
        {
            var source=PerforatedFixture.Repeated();for(int i=0;i<source.Positions.Length;++i){var p=source.Positions[i];if(p.x>=5)p.x+=p.x==5?0:3;source.Positions[i]=p;}var result=PerforatedFixture.Generate(source);Assert.That(result.FilledApertures,Is.Zero);
        }
    }
}

