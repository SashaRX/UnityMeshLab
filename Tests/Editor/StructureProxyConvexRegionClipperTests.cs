using System;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyConvexRegionClipperTests
    {
        static StructureProxyConvexRegionClipper.Cell Box() => StructureProxyConvexRegionClipper.FromPrism("box",new[]{new Vector3(0,0,0),new Vector3(1,0,0),new Vector3(1,0,1),new Vector3(0,0,1)},Vector3.up,0,1);
        static StructureProxyConvexRegionClipper.Session Session() => new StructureProxyConvexRegionClipper.Session(new StructureProxyConvexRegionClipper.Options(),CancellationToken.None);
        static Vector3 V(float x,float z)=>new Vector3(x,.5f,z);
        [Test] public void InsideTriangleIsBitIdentical()
        {var p=new[]{V(.1f,.1f),V(.8f,.1f),V(.1f,.8f)};var r=Session().ClipTriangle(p[0],p[1],p[2],Box());CollectionAssert.AreEqual(p,r.Inside);Assert.AreEqual(0,r.Outside.Length);Assert.IsFalse(r.Split);}
        [Test] public void OutsideTriangleIsBitIdentical()
        {var p=new[]{V(2,0),V(3,0),V(2,1)};var r=Session().ClipTriangle(p[0],p[1],p[2],Box());CollectionAssert.AreEqual(p,r.Outside.Single());Assert.AreEqual(0,r.Inside.Length);}
        [Test] public void CrossingTriangleRetainsOutsideAreaAndWinding()
        {var r=Session().ClipTriangle(V(-1,.2f),V(.8f,.2f),V(.8f,.8f),Box());Assert.IsTrue(r.Split);Assert.Greater(r.InsideArea,0);Assert.Greater(r.OutsideArea,0);Assert.Less(r.AreaResidual,1e-6);Assert.IsTrue(r.Inside.All(p=>p.x>=0));Assert.IsTrue(r.Outside.SelectMany(p=>p).Any(p=>p.x==-1));foreach(var p in r.Outside.Append(r.Inside))Assert.Less(Vector3.Cross(p[1]-p[0],p[2]-p[0]).y,0);}
        [Test] public void MultipleSidesProduceDisjointAreaPartition()
        {var r=Session().ClipTriangle(V(-2,-2),V(4,-2),V(1,4),Box());Assert.Greater(r.Outside.Length,2);Assert.AreEqual(1,r.InsideArea,1e-6);Assert.Less(r.AreaResidual,1e-5);}
        [Test] public void SharedEdgeCutsAreBitIdenticalRegardlessOfDirection()
        {var s=Session();var a=V(-.7f,.213f);var b=V(.37f,.791f);var r1=s.ClipTriangle(a,b,V(.5f,.9f),Box());var r2=s.ClipTriangle(b,a,V(.5f,.1f),Box());var x=r1.Inside.Where(p=>p.x==0).ToArray();var y=r2.Inside.Where(p=>p.x==0).ToArray();Assert.IsTrue(x.Any(p=>y.Any(q=>Bits(p.x)==Bits(q.x)&&Bits(p.y)==Bits(q.y)&&Bits(p.z)==Bits(q.z))));Assert.Greater(s.CachedCuts,0);}
        [Test] public void BoundaryCoplanarTriangleBelongsInsideExactlyOnce()
        {var p=new[]{new Vector3(0,0,0),new Vector3(1,0,0),new Vector3(0,0,1)};var r=Session().ClipTriangle(p[0],p[1],p[2],Box());Assert.AreEqual(.5,r.InsideArea,1e-7);Assert.AreEqual(0,r.OutsideArea);CollectionAssert.AreEqual(p,r.Inside);}
        [Test] public void DegenerateInputRemainsUnmodifiedOutside()
        {var p=new[]{V(0,0),V(.5f,0),V(1,0)};var r=Session().ClipTriangle(p[0],p[1],p[2],Box());Assert.IsTrue(r.DegenerateInput);CollectionAssert.AreEqual(p,r.Outside.Single());}
        [Test] public void ExactAnchorMayReplaceOnlyNumericallyEquivalentCut()
        {var anchor=V(0,.400001f);var s=new StructureProxyConvexRegionClipper.Session(new StructureProxyConvexRegionClipper.Options{ExactAnchors=new[]{anchor}},CancellationToken.None);var r=s.ClipTriangle(V(-1,.4f),V(1,.4f),V(.2f,.8f),Box());Assert.IsTrue(r.Inside.Any(p=>p.Equals(anchor)));Assert.Greater(s.AnchorReuses,0);Assert.LessOrEqual(s.MaximumAnchorMovement,1e-5);}
        [Test] public void NearlyParallelFinitePrismRemainsBounded()
        {var cell=StructureProxyConvexRegionClipper.FromPrism("beveled",new[]{V(0,0),V(1,0),V(2,.000001f),V(2,1),V(0,1)},Vector3.up,0,1);var tri=new[]{V(.2f,.2f),V(.8f,.2f),V(.2f,.8f)};var r=Session().ClipTriangle(tri[0],tri[1],tri[2],cell);CollectionAssert.AreEqual(tri,r.Inside);Assert.AreEqual(0,r.OutsideArea);}
        static StructureProxyConvexRegionClipper.Cell NearlyParallelExtrusion(bool capped)
        {
            var a=new Vector3(-.6570594906806946f,-.6152022480964661f,-.43565937876701355f);var b=new Vector3(-.6570587754249573f,-.6152026057243347f,-.43565982580184937f);var normals=new[]{a,-a,b,-b};if(capped){var cap=new Vector3(.130360763977f,-.661942698205f,.738131380927f);normals=normals.Concat(new[]{cap,-cap}).ToArray();}return new StructureProxyConvexRegionClipper.Cell{Id="near-parallel-extrusion",Planes=normals.Select(n=>new StructureProxyConvexRegionClipper.Plane{Normal=n,Distance=1}).ToArray()};
        }
        [Test] public void NearlyParallelUnboundedExtrusionIsRejectedInDoublePrecision()
        {Assert.Throws<InvalidOperationException>(()=>Session().Validate(NearlyParallelExtrusion(false)));}
        [Test] public void NearlyParallelCappedExtrusionPassesSameDoublePredicate()
        {Assert.DoesNotThrow(()=>Session().Validate(NearlyParallelExtrusion(true)));}
        [Test] public void R7FlatRectangleProfileSupportsGeometryNeutralCompatibility()
        {Assert.IsTrue(StructureProxyConvexRegionClipper.IsExactFlatRectangleProfile(Vector3.zero,Vector3.right*4,Vector3.up,3,new[]{new Vector3(0,3,0),new Vector3(2,3,0),new Vector3(4,3,0)}));}
        [Test] public void NonFlatGableNeverBecomesRectangleCompatibility()
        {Assert.IsFalse(StructureProxyConvexRegionClipper.IsExactFlatRectangleProfile(Vector3.zero,Vector3.right*4,Vector3.up,3,new[]{new Vector3(0,3,0),new Vector3(2,4,0),new Vector3(4,3,0)}));}
        [Test] public void FlatProfileRequiresExactEndpointsAndMonotonicSegment()
        {Assert.IsFalse(StructureProxyConvexRegionClipper.IsExactFlatRectangleProfile(Vector3.zero,Vector3.right*4,Vector3.up,3,new[]{new Vector3(.1f,3,0),new Vector3(4,3,0)}));Assert.IsFalse(StructureProxyConvexRegionClipper.IsExactFlatRectangleProfile(Vector3.zero,Vector3.right*4,Vector3.up,3,new[]{new Vector3(0,3,0),new Vector3(3,3,0),new Vector3(2,3,0),new Vector3(4,3,0)}));}
        [Test] public void ConcaveFootprintRejected()
        {Assert.Throws<InvalidOperationException>(()=>StructureProxyConvexRegionClipper.FromPrism("bad",new[]{V(0,0),V(1,0),V(.2f,.2f),V(1,1),V(0,1)},Vector3.up,0,1));}
        [Test] public void RotatedUpPrismWorks()
        {var cell=StructureProxyConvexRegionClipper.FromPrism("rotated",new[]{new Vector3(0,0,0),new Vector3(0,1,0),new Vector3(0,1,1),new Vector3(0,0,1)},Vector3.right,0,1);var r=Session().ClipTriangle(new Vector3(.5f,-1,.2f),new Vector3(.5f,.5f,.2f),new Vector3(.5f,.5f,.8f),cell);Assert.IsTrue(r.Split);Assert.Less(r.AreaResidual,1e-6);}
        [Test] public void CancellationStopsBeforeProducingPartition()
        {var s=new StructureProxyConvexRegionClipper.Session(new StructureProxyConvexRegionClipper.Options(),new CancellationToken(true));Assert.Throws<OperationCanceledException>(()=>s.ClipTriangle(V(0,0),V(1,0),V(0,1),Box()));}
        [Test] public void WorkLimitStopsPartition()
        {var s=new StructureProxyConvexRegionClipper.Session(new StructureProxyConvexRegionClipper.Options{MaximumPlaneTests=1},CancellationToken.None);Assert.Throws<InvalidOperationException>(()=>s.ClipTriangle(V(-1,0),V(.5f,0),V(.5f,.8f),Box()));}
        [Test] public void NonFiniteInputRejected()
        {Assert.Throws<InvalidOperationException>(()=>Session().ClipTriangle(V(float.NaN,0),V(1,0),V(0,1),Box()));}
        static int Bits(float f)=>BitConverter.SingleToInt32Bits(f);
    }
}



