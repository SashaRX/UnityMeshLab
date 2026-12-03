using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyApertureGuardTests
    {
        static readonly int[] Quad = { 0, 1, 2, 0, 2, 3 };
        static readonly StructureProxyApertureGuard.Chart[] XY = {
            new StructureProxyApertureGuard.Chart(new Vector3(1,0,0), new Vector3(0,1,0)) };
        static Vector3[] Box(float x0,float y0,float x1,float y1) => new[] {
            new Vector3(x0,y0,0),new Vector3(x1,y0,0),new Vector3(x1,y1,0),new Vector3(x0,y1,0) };
        static void Add(List<Vector3> p,List<int> ix,Vector3[] q)
        {
            int start=p.Count;p.AddRange(q);foreach(int i in Quad)ix.Add(start+i);
        }
        static void Frame(out Vector3[] positions,out int[] indices,bool top=true)
        {
            var p=new List<Vector3>();var ix=new List<int>();
            Add(p,ix,Box(0,0,4,1));Add(p,ix,Box(0,1,1,4));Add(p,ix,Box(3,1,4,4));
            if(top)Add(p,ix,Box(1,3,3,4));positions=p.ToArray();indices=ix.ToArray();
        }
        [Test] public void CoveredCandidatePassesExactContainment()
        {
            var r=StructureProxyApertureGuard.Certify(Box(0,0,4,4),Quad,Box(.25f,.25f,3.5f,3.5f),Quad,XY);
            Assert.IsTrue(r.Passed,r.Reason);Assert.Greater(r.Work,0);
        }
        [Test] public void EnclosedHoleRejectsEvenWhenOnlyPartiallyIntruded()
        {
            Frame(out var p,out var ix);
            var r=StructureProxyApertureGuard.Certify(p,ix,Box(.5f,2,1.25f,2.5f),Quad,XY);
            Assert.IsFalse(r.Passed);Assert.AreEqual(0,r.ChartIndex);Assert.GreaterOrEqual(r.CandidateTriangleIndex,0);
        }
        [Test] public void ExteriorOpenNotchAlsoRejects()
        {
            Frame(out var p,out var ix,false);
            Assert.IsFalse(StructureProxyApertureGuard.Certify(p,ix,Box(.5f,3.5f,3.5f,4),Quad,XY).Passed);
        }
        [Test] public void OneFloatUlpOutsideSourceIsNotWaived()
        {
            Assert.IsFalse(StructureProxyApertureGuard.Certify(Box(0,0,1,1),Quad,
                Box(0,0,1.00000011920928955078125f,1),Quad,XY).Passed);
        }
        [Test] public void EdgeOnProjectedTriangleMustAlsoBeCovered()
        {
            var outside=new[]{new Vector3(2,0,0),new Vector3(3,0,0),new Vector3(2,0,1)};
            Assert.IsFalse(StructureProxyApertureGuard.Certify(Box(0,0,1,1),Quad,outside,new[]{0,1,2},XY).Passed);
            var inside=new[]{new Vector3(.25f,.5f,0),new Vector3(.75f,.5f,0),new Vector3(.25f,.5f,1)};
            var r=StructureProxyApertureGuard.Certify(Box(0,0,1,1),Quad,inside,new[]{0,1,2},XY);
            Assert.IsTrue(r.Passed,r.Reason);
        }
        [Test] public void ExactBoundaryContactAndLargeTranslationPass()
        {
            var p=Box(-1001,436,-1000,437);
            var r=StructureProxyApertureGuard.Certify(p,Quad,p,Quad,XY);
            Assert.IsTrue(r.Passed,r.Reason);
        }
        [Test] public void MissingOrSingularChartsCannotClaimCoverage()
        {
            var p=Box(0,0,1,1);
            Assert.IsFalse(StructureProxyApertureGuard.Certify(p,Quad,p,Quad,new StructureProxyApertureGuard.Chart[0]).Passed);
            var singular=new[]{new StructureProxyApertureGuard.Chart(new Vector3(1,0,0),new Vector3(2,0,0))};
            Assert.IsFalse(StructureProxyApertureGuard.Certify(p,Quad,p,Quad,singular).Passed);
        }
        [Test] public void ExhaustedOrCancelledProofRejectsWithoutPartialSuccess()
        {
            var p=Box(0,0,1,1);
            Assert.IsFalse(StructureProxyApertureGuard.Certify(p,Quad,p,Quad,XY,0).Passed);
            Assert.IsFalse(StructureProxyApertureGuard.Certify(p,Quad,p,Quad,XY,1000,new CancellationToken(true)).Passed);
        }
    }
}
