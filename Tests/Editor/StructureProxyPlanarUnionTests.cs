using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public partial class StructureProxyPlanarUnionTests
    {
        static StructureProxyBuilder.Patch Patch(params Vector3[] triangles)
        {
            var p = new StructureProxyBuilder.Patch { Normal = Vector3.forward };
            p.Report.Id = "source-union";
            for (int i = 0; i < triangles.Length; i += 3)
                p.Faces.Add(new StructureProxyBuilder.Face { A = triangles[i], B = triangles[i + 1], C = triangles[i + 2] });
            return p;
        }
        static Vector3[] Rectangle(float x0, float y0, float x1, float y1, float z = 0)
        {
            var a = new Vector3(x0,y0,z); var b = new Vector3(x1,y0,z);
            var c = new Vector3(x1,y1,z); var d = new Vector3(x0,y1,z);
            return new[] { a,b,c,a,c,d };
        }
        static StructureProxySettings Settings() => new StructureProxySettings { ContourTolerance = .1f, PlaneDistanceTolerance = .055f };
        static double Area(StructureProxyGridMesher.Output o, Vector3 normal)
        {
            double a = 0;
            for (int i = 0; i < o.Indices.Count; i += 3) {
                var cross = Vector3.Cross(o.Positions[o.Indices[i+1]] - o.Positions[o.Indices[i]], o.Positions[o.Indices[i+2]] - o.Positions[o.Indices[i]]);
                double turn = Vector3.Dot(cross, normal);
                Assert.Greater(turn, 0); a += turn * .5;
            }
            return a;
        }
        static bool Covered(StructureProxyGridMesher.Output o, Vector3 p)
        {
            for (int i = 0; i < o.Indices.Count; i += 3) {
                var a = o.Positions[o.Indices[i]]; var b = o.Positions[o.Indices[i+1]]; var c = o.Positions[o.Indices[i+2]];
                if (Vector3.Cross(b-a,p-a).z >= 0 && Vector3.Cross(c-b,p-b).z >= 0 && Vector3.Cross(a-c,p-c).z >= 0) return true;
            }
            return false;
        }
        [TestCase(1,0f)]
        [TestCase(2,.0001f)]
        public void InteriorStarReductionPreservesEveryRingAndIslandBoundary(int islands,float gap)
        {
            var input=GridRings(islands,gap);var before=BoundaryEdges(input);
            var output=ReduceInterior(input,20000000,CancellationToken.None);
            Assert.Less(output.Indices.Count,input.Indices.Count);
            CollectionAssert.AreEquivalent(before,BoundaryEdges(output));
            Assert.AreEqual(PlanarDoubleArea(input),PlanarDoubleArea(output),1e-10);
            AssertRuntimeStable(output,Vector3.forward);
            for(int i=0;i<islands;i++)Assert.IsFalse(Covered(output,new Vector3(i*(6+gap)+3,3,0)));
            if(islands>1)Assert.IsFalse(Covered(output,new Vector3(6+gap*.5f,3,0)));
        }
        [Test]
        public void InteriorStarReductionBudgetAndCancellationLeaveInputUntouched()
        {
            var input=GridRings(2,.0001f);var indices=input.Indices.ToArray();var positions=input.Positions.ToArray();
            var exhausted=Assert.Throws<System.Reflection.TargetInvocationException>(()=>ReduceInterior(input,1,CancellationToken.None));
            Assert.AreEqual("Rejected",exhausted.InnerException.GetType().Name);
            var canceled=Assert.Throws<System.Reflection.TargetInvocationException>(()=>ReduceInterior(input,20000000,new CancellationToken(true)));
            Assert.IsInstanceOf<OperationCanceledException>(canceled.InnerException);
            CollectionAssert.AreEqual(indices,input.Indices);CollectionAssert.AreEqual(positions,input.Positions);
        }
        [Test]
        public void InteriorStarReductionDoesNotAcceptRuntimeDegenerateFans()
        {
            var input=GridRings(1,0);
            for(int i=0;i<input.Positions.Count;i++)input.Positions[i]*=1e-5f;
            var output=ReduceInterior(input,20000000,CancellationToken.None);
            // Every proposed replacement remains below the runtime cross-product floor.
            CollectionAssert.AreEqual(input.Positions,output.Positions);
            CollectionAssert.AreEqual(input.Indices,output.Indices);
        }
        [Test]
        public void InteriorStarReductionRejectsDisconnectedLinkCycles()
        {
            // Two closed disk fans share only their centre ID. No single disk link exists.
            // Supplying protected neighbours isolates the link guard from boundary discovery.
            var input=new StructureProxyGridMesher.Output();
            input.Positions.AddRange(new[]{Vector3.zero,new Vector3(-2,-2,0),new Vector3(2,-2,0),new Vector3(0,2,0),
                new Vector3(-3,-3,0),new Vector3(3,-3,0),new Vector3(0,3,0)});
            input.Indices.AddRange(new[]{0,1,2,0,2,3,0,3,1,0,4,5,0,5,6,0,6,4});
            // Protect neighbours explicitly; only the multicycle centre may be considered.
            var output=ReduceInterior(input,20000000,CancellationToken.None,new List<List<int>>{new List<int>{1,2,3,4,5,6}});
            CollectionAssert.AreEqual(input.Positions,output.Positions);CollectionAssert.AreEqual(input.Indices,output.Indices);
        }
        [Test]
        public void InteriorStarReductionHandlesConcaveSimpleLink()
        {
            var input=Fan(new Vector3(.5f,.5f,0),new[]{new Vector3(0,0,0),new Vector3(3,0,0),new Vector3(3,1,0),new Vector3(1,1,0),new Vector3(1,3,0),new Vector3(0,3,0)});
            var output=ReduceInterior(input,20000000,CancellationToken.None);
            Assert.AreEqual(input.Indices.Count-6,output.Indices.Count);
            CollectionAssert.AreEquivalent(BoundaryEdges(input),BoundaryEdges(output));
            Assert.AreEqual(PlanarDoubleArea(input),PlanarDoubleArea(output),1e-12);
            Assert.IsFalse(Covered(output,new Vector3(2,2,0)));AssertRuntimeStable(output,Vector3.forward);
        }
        [Test]
        public void InteriorStarReductionExhaustionAfterPrivateCollapseIsAtomic()
        {
            var corners=new[]{new Vector3(0,0,0),new Vector3(2,0,0),new Vector3(2,2,0),new Vector3(0,2,0)};
            var input=Fan(new Vector3(1,1,0),corners);var second=Fan(new Vector3(5,1,0),corners.Select(p=>p+new Vector3(4,0,0)).ToArray());
            int offset=input.Positions.Count;input.Positions.AddRange(second.Positions);input.Indices.AddRange(second.Indices.Select(i=>i+offset));
            var before=input.Indices.ToArray();var positions=input.Positions.ToArray();
            Assert.AreEqual(12,ReduceInterior(input,20000000,CancellationToken.None).Indices.Count);
            // This fixture spends 91 checks through committing the first private star,
            // then reaches check 106 while validating the second link. No output escapes.
            var failure=Assert.Throws<System.Reflection.TargetInvocationException>(()=>ReduceInterior(input,105,CancellationToken.None));
            Assert.AreEqual("Rejected",failure.InnerException.GetType().Name);
            CollectionAssert.AreEqual(before,input.Indices);CollectionAssert.AreEqual(positions,input.Positions);
        }
        static StructureProxyGridMesher.Output Fan(Vector3 center,Vector3[] boundary)
        {
            var result=new StructureProxyGridMesher.Output();result.Positions.Add(center);result.Positions.AddRange(boundary);
            for(int i=0;i<boundary.Length;i++)result.Indices.AddRange(new[]{0,i+1,(i+1)%boundary.Length+1});return result;
        }
        [TestCase(1,0f)]
        [TestCase(2,.0001f)]
        public void StraightBoundaryStarsPreserveRingSegmentUnionAndCorners(int islands,float gap)
        {
            var input=GridRings(islands,gap);var output=ReduceInterior(input,20000000,CancellationToken.None,null,true);
            Assert.Less(output.Indices.Count,input.Indices.Count);AssertBoundarySegmentUnion(input,output);
            Assert.AreEqual(PlanarDoubleArea(input),PlanarDoubleArea(output),1e-10);AssertRuntimeStable(output,Vector3.forward);
            for(int i=0;i<islands;i++){
                float x=i*(6+gap);
                foreach(var corner in new[]{new Vector3(x,0,0),new Vector3(x+6,0,0),new Vector3(x+6,6,0),new Vector3(x,6,0),
                    new Vector3(x+2,2,0),new Vector3(x+4,2,0),new Vector3(x+4,4,0),new Vector3(x+2,4,0)})CollectionAssert.Contains(output.Positions,corner);
                Assert.IsFalse(Covered(output,new Vector3(x+3,3,0)));
            }
            if(islands>1)Assert.IsFalse(Covered(output,new Vector3(6+gap*.5f,3,0)));
        }
        [Test]
        public void BoundaryStarReductionKeepsNearCollinearAndConcaveCorners()
        {
            var near=Fan(new Vector3(1,1,0),new[]{new Vector3(0,0,0),new Vector3(1,-1e-7f,0),new Vector3(2,0,0),new Vector3(2,2,0),new Vector3(0,2,0)});
            var output=ReduceInterior(near,20000000,CancellationToken.None,null,true);
            CollectionAssert.AreEqual(near.Positions,output.Positions);CollectionAssert.AreEqual(near.Indices,output.Indices);
            var concave=Fan(new Vector3(.5f,.5f,0),new[]{new Vector3(0,0,0),new Vector3(3,0,0),new Vector3(3,1,0),new Vector3(1,1,0),new Vector3(1,3,0),new Vector3(0,3,0)});
            output=ReduceInterior(concave,20000000,CancellationToken.None,null,true);
            CollectionAssert.AreEqual(concave.Positions,output.Positions);CollectionAssert.AreEqual(concave.Indices,output.Indices);
        }
        static void AssertBoundarySegmentUnion(StructureProxyGridMesher.Output input,StructureProxyGridMesher.Output output)
        {
            var before=BoundaryEdges(input);var after=BoundaryEdges(output);
            bool On(Vector3 p,Vector3 a,Vector3 b){
                double x=(double)p.x-a.x,y=(double)p.y-a.y,dx=(double)b.x-a.x,dy=(double)b.y-a.y;
                double dot=x*dx+y*dy;return x*dy-y*dx==0&&dot>=0&&dot<=dx*dx+dy*dy;
            }
            double Length(Vector3 a,Vector3 b){double x=(double)b.x-a.x,y=(double)b.y-a.y;return Math.Sqrt(x*x+y*y);}
            foreach(var old in before)Assert.IsTrue(after.Any(edge=>On(old.Item1,edge.Item1,edge.Item2)&&On(old.Item2,edge.Item1,edge.Item2)),"An original boundary segment moved or disappeared.");
            foreach(var edge in after){
                double retained=before.Where(old=>On(old.Item1,edge.Item1,edge.Item2)&&On(old.Item2,edge.Item1,edge.Item2)).Sum(old=>Length(old.Item1,old.Item2));
                Assert.AreEqual(Length(edge.Item1,edge.Item2),retained,1e-10,"A replacement boundary edge bridges uncovered space.");
            }
        }
        static StructureProxyGridMesher.Output GridRings(int islands,float gap)
        {
            var output=new StructureProxyGridMesher.Output();var ids=new Dictionary<Vector3,int>();
            for(int island=0;island<islands;island++)for(int y=0;y<6;y++)for(int x=0;x<6;x++){
                if(x>=2&&x<4&&y>=2&&y<4)continue;
                foreach(var p in Rectangle(island*(6+gap)+x,y,island*(6+gap)+x+1,y+1)){
                    if(!ids.TryGetValue(p,out int id)){id=output.Positions.Count;ids.Add(p,id);output.Positions.Add(p);}output.Indices.Add(id);
                }
            }
            return output;
        }
        static List<(Vector3,Vector3)> BoundaryEdges(StructureProxyGridMesher.Output output)
        {
            var edges=new Dictionary<(int,int),int>();
            for(int t=0;t<output.Indices.Count;t+=3)for(int k=0;k<3;k++){
                int a=output.Indices[t+k],b=output.Indices[t+(k+1)%3];var reverse=(b,a);
                if(edges.ContainsKey(reverse))edges.Remove(reverse);else{Assert.IsFalse(edges.ContainsKey((a,b)),"Duplicate directed edge");edges.Add((a,b),1);}
            }
            return edges.Keys.Select(e=>(output.Positions[e.Item1],output.Positions[e.Item2])).ToList();
        }
        static double PlanarDoubleArea(StructureProxyGridMesher.Output output)
        {
            double area=0;
            for(int t=0;t<output.Indices.Count;t+=3){
                var a=output.Positions[output.Indices[t]];var b=output.Positions[output.Indices[t+1]];var c=output.Positions[output.Indices[t+2]];
                double turn=((double)b.x-a.x)*((double)c.y-a.y)-((double)b.y-a.y)*((double)c.x-a.x);
                Assert.Greater(turn,0);area+=turn*.5;
            }
            return area;
        }
        static StructureProxyGridMesher.Output ReduceInterior(StructureProxyGridMesher.Output input,int limit,CancellationToken token,List<List<int>> explicitLoops=null,bool boundaryMode=false,
            StructureProxyPlanarUnion.Evidence boundedProof=null,StructureProxySettings boundedSettings=null,float explicitLimit=.055f,Action<object> inspectContext=null,Action<object> configureFrame=null)
        {
            // Exercise the local optimization independently of sweep coalescing, with many
            // known interior vertices. The public pipeline tests cover the final proof gates.
            var type=typeof(StructureProxyPlanarUnion);var flags=System.Reflection.BindingFlags.NonPublic;
            var instance=flags|System.Reflection.BindingFlags.Instance;var statics=flags|System.Reflection.BindingFlags.Static;
            var capType=type.GetNestedType("Cap",flags);var pointType=type.GetNestedType("P",flags);
            var cap=Activator.CreateInstance(capType,true);
            var points=(System.Collections.IList)capType.GetField("Points",instance).GetValue(cap);
            var indices=(List<int>)capType.GetField("Indices",instance).GetValue(cap);indices.AddRange(input.Indices);
            foreach(var p in input.Positions)points.Add(Activator.CreateInstance(pointType,instance,null,new object[]{(double)p.x,(double)p.y},null));
            var workType=type.GetNestedType("Work",flags);var work=Activator.CreateInstance(workType,true);
            workType.GetField("Limit",instance).SetValue(work,20000000);
            var loops=explicitLoops??type.GetMethod("Boundary",statics).Invoke(null,new object[]{cap,1e-12,work});
            var frame=type.GetMethod("MakeFrame",statics).Invoke(null,new object[]{Patch(Rectangle(0,0,1,1)),Settings(),0d});
            var frameType=frame.GetType();var dType=type.GetNestedType("D",flags);
            object D(double x,double y,double z)=>Activator.CreateInstance(dType,instance,null,new object[]{x,y,z},null);
            frameType.GetField("Origin",instance).SetValue(frame,D(0,0,0));
            frameType.GetField("U",instance).SetValue(frame,D(1,0,0));frameType.GetField("V",instance).SetValue(frame,D(0,1,0));
            frameType.GetField("Low",instance).SetValue(frame,0d);frameType.GetField("High",instance).SetValue(frame,0d);
            configureFrame?.Invoke(frame);
            workType.GetField("Used",instance).SetValue(work,0L);workType.GetField("Limit",instance).SetValue(work,limit);workType.GetField("Token",instance).SetValue(work,token);
            object result;
            if(inspectContext!=null){
                var contextType=type.GetNestedType("BoundedBoundaryContext",flags);
                var world=(Vector3[])type.GetMethod("WorldPoints",statics).Invoke(null,new object[]{cap,frame,0d});
                var context=Activator.CreateInstance(contextType,instance,null,new object[]{cap,loops,world,frame,boundedSettings??Settings(),work,(double)explicitLimit},null);
                inspectContext(context);result=cap;
            }else if(boundedProof!=null)result=type.GetMethod("BoundedBoundaryCleanup",statics).Invoke(null,new object[]{cap,loops,boundedSettings??Settings(),frame,work,boundedProof,explicitLimit});
            else result=type.GetMethod(boundaryMode?"RemoveCollinearBoundaryVertices":"RemoveInteriorVertices",statics).Invoke(null,new[]{cap,loops,work,frame});
            var output=new StructureProxyGridMesher.Output();
            foreach(var p in (System.Collections.IList)capType.GetField("Points",instance).GetValue(result))output.Positions.Add(new Vector3((float)(double)pointType.GetField("X",instance).GetValue(p),(float)(double)pointType.GetField("Y",instance).GetValue(p),0));
            output.Indices.AddRange((List<int>)capType.GetField("Indices",instance).GetValue(result));return output;
        }
        [TestCase(16f)]
        [TestCase(1024f)]
        public void DiagnosticCentroidsRemainOnTranslatedTiltedTriangles(float offset)
        {
            var p = Patch(new Vector3(offset,0,0),new Vector3(offset,1,1),new Vector3(offset+1,0,1));
            p.Normal = Vector3.Cross(p.Faces[0].B-p.Faces[0].A,p.Faces[0].C-p.Faces[0].A).normalized;
            // Isolate sampling from fitted-plane rounding: these are the identical surfaces.
            var type = typeof(StructureProxyPlanarUnion);
            var flags = System.Reflection.BindingFlags.NonPublic;
            var workType = type.GetNestedType("Work", flags);
            var work = Activator.CreateInstance(workType, true);
            workType.GetField("Limit", flags | System.Reflection.BindingFlags.Instance).SetValue(work, 1000);
            var sample = type.GetMethod("SampleError", flags | System.Reflection.BindingFlags.Static);
            var error = (float)sample.Invoke(null,new object[]{p,new[]{p.Faces[0].A,p.Faces[0].B,p.Faces[0].C},new List<int>{0,1,2},work});
            Assert.Less(error,1e-10f,"Sampling the identical translated tilted surface must not manufacture float-ULP error.");
        }
        [Test]
        public void OverlappingRectanglesBecomeOneFreshTwoTrianglePlane()
        {
            var p = Patch(Rectangle(0,0,3,2).Concat(Rectangle(1,0,4,2,.04f)).ToArray());
            var o = new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(p, Settings(), o, CancellationToken.None, out var proof), proof.RejectionStage);
            Assert.AreEqual(2, o.Indices.Count / 3); Assert.AreEqual(8, Area(o, p.Normal), 1e-5);
            Assert.AreEqual(4, proof.BoundaryVertices); Assert.IsEmpty(proof.EnclosedHoleAreas);
            Assert.That(proof.ErrorBound, Is.InRange(.02f, .0201f)); Assert.IsTrue(proof.Bounded);
            foreach (var v in o.Positions) Assert.AreEqual(.02f, v.z, 1e-6);
        }
        [Test]
        public void ContainmentDuplicatesAndSharedEdgesDoNotDoubleCover()
        {
            var p = Patch(Rectangle(0,0,4,4).Concat(Rectangle(1,1,3,3)).Concat(Rectangle(0,0,4,4)).Concat(Rectangle(4,0,5,4)).ToArray());
            var o = new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(p, Settings(), o, CancellationToken.None, out _));
            Assert.AreEqual(20, Area(o,p.Normal),1e-5); Assert.AreEqual(2,o.Indices.Count/3);
        }
        [Test]
        public void CrossingTrianglesUseOccupiedUnionInsteadOfSummedTriangleArea()
        {
            var p = Patch(new Vector3(0,0,0),new Vector3(4,0,0),new Vector3(0,4,0),
                new Vector3(0,1,0),new Vector3(4,1,0),new Vector3(4,5,0));
            var o = new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(p,Settings(),o,CancellationToken.None,out _));
            Assert.AreEqual(13.75, Area(o,p.Normal),1e-5);
            Assert.IsTrue(Covered(o,new Vector3(2,2,0))); Assert.IsFalse(Covered(o,new Vector3(.1f,4.5f,0)));
        }
        [Test]
        public void CourtyardHoleAndOpenNotchStayEmpty()
        {
            var p = Patch(Rectangle(0,0,6,1).Concat(Rectangle(0,5,6,6)).Concat(Rectangle(0,0,1,6)).Concat(Rectangle(5,0,6,6)).ToArray());
            var o = new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(p,Settings(),o,CancellationToken.None,out var proof), proof.RejectionStage);
            Assert.AreEqual(20,Area(o,p.Normal),1e-5); Assert.IsFalse(Covered(o,new Vector3(3,3,0)));
            Assert.AreEqual(1,proof.EnclosedHoleAreas.Length); Assert.AreEqual(16,proof.EnclosedHoleAreas[0],1e-5);
            p = Patch(Rectangle(0,0,6,1).Concat(Rectangle(0,0,1,6)).Concat(Rectangle(5,0,6,6)).ToArray());
            o = new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(p,Settings(),o,CancellationToken.None,out proof));
            Assert.IsEmpty(proof.EnclosedHoleAreas); Assert.IsFalse(Covered(o,new Vector3(3,3,0)));
        }
        [Test]
        public void NarrowOpenGapIsNeverWeldedClosed()
        {
            var p = Patch(Rectangle(0,0,1,4).Concat(Rectangle(1.0001f,0,2,4)).ToArray());
            var o = new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(p,Settings(),o,CancellationToken.None,out _));
            Assert.IsFalse(Covered(o,new Vector3(1.00005f,2,0)));
        }
        [TestCase(.12f,20000000)]
        [TestCase(0f,1)]
        public void ExceededHeightOrWorkRejectsWithoutChangingExistingOutput(float height,int work)
        {
            var p = Patch(Rectangle(0,0,4,4).Concat(Rectangle(0,0,4,4,height)).ToArray());
            var o = new StructureProxyGridMesher.Output(); o.Positions.Add(new Vector3(7,8,9));
            var settings = Settings(); settings.MaxPlaneComparisons = work;
            Assert.IsFalse(StructureProxyPlanarUnion.TryEmit(p,settings,o,CancellationToken.None,out _));
            Assert.AreEqual(1,o.Positions.Count); Assert.IsEmpty(o.Indices); Assert.IsEmpty(o.PatchIds);
        }
        [Test]
        public void CancellationIsAtomic()
        {
            var o = new StructureProxyGridMesher.Output();
            Assert.Throws<OperationCanceledException>(()=>StructureProxyPlanarUnion.TryEmit(Patch(Rectangle(0,0,2,2)),Settings(),o,new CancellationToken(true),out _));
            Assert.IsEmpty(o.Positions); Assert.IsEmpty(o.Indices);
        }
        [Test]
        public void PointTouchSectorsStaySeparateWithoutAddingMaterial()
        {
            var p = Patch(Rectangle(0,0,1,1).Concat(Rectangle(1,1,2,2)).ToArray());
            var o = new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(p,Settings(),o,CancellationToken.None,out var proof),proof.RejectionStage);
            Assert.AreEqual(2,Area(o,p.Normal),1e-5); Assert.IsEmpty(proof.EnclosedHoleAreas);
        }
        [TestCase(false,true)]
        [TestCase(true,false)]
        public void EligibleHoleFillsUnlessOpeningProtected(bool protectOpenings,bool expectedFill)
        {
            var p=Patch(Rectangle(0,0,4,1).Concat(Rectangle(0,3,4,4)).Concat(Rectangle(0,0,1,4)).Concat(Rectangle(3,0,4,4)).ToArray());
            var settings=Settings();settings.FillSmallHoles=true;settings.MaximumHoleArea=5;settings.MaximumHoleDiameter=3;
            settings.Regions=new[]{new StructureProxyRegion {Bounds=new Bounds(new Vector3(2,2,0),new Vector3(.2f,.2f,1)),ProtectOpenings=protectOpenings,ProtectBoundary=true}};
            var o=new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(p,settings,o,CancellationToken.None,out var proof),proof.RejectionStage);
            Assert.AreEqual(expectedFill?1:0,proof.FilledHoles);Assert.AreEqual(expectedFill,Covered(o,new Vector3(2,2,0)));
            Assert.AreEqual(!expectedFill,proof.HasGlobalSurfaceErrorBound);Assert.AreEqual(1,proof.OriginalEnclosedHoleAreas.Length);
            if(expectedFill)Assert.AreEqual(2,o.Indices.Count/3);
        }
        [Test]
        public void HoleDiameterAndOpenDiagonalRupturePreventFill()
        {
            var ring=Rectangle(0,0,4,1).Concat(Rectangle(0,3,4,4)).Concat(Rectangle(0,0,1,4)).Concat(Rectangle(3,0,4,4)).ToArray();
            var settings=Settings();settings.FillSmallHoles=true;settings.MaximumHoleArea=5;settings.MaximumHoleDiameter=2;
            var o=new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(Patch(ring),settings,o,CancellationToken.None,out var proof),proof.RejectionStage);
            Assert.AreEqual(0,proof.FilledHoles);Assert.IsFalse(Covered(o,new Vector3(2,2,0)));
            // The hole meets exterior at (1,1), through the missing bottom-left corner.
            var diagonal=Rectangle(1,0,4,1).Concat(Rectangle(0,3,4,4)).Concat(Rectangle(0,1,1,4)).Concat(Rectangle(3,0,4,4)).ToArray();
            settings.MaximumHoleDiameter=4;o=new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(Patch(diagonal),settings,o,CancellationToken.None,out proof),proof.RejectionStage);
            Assert.AreEqual(0,proof.FilledHoles);Assert.IsEmpty(proof.EnclosedHoleAreas);Assert.IsFalse(Covered(o,new Vector3(2,2,0)));
        }
        [TestCase(false,1)]
        [TestCase(true,0)]
        public void TinyComponentRemovalRespectsBoundaryProtection(bool protect,int expectedRemoved)
        {
            var p=Patch(Rectangle(0,0,3,3).Concat(Rectangle(5,0,5.1f,.1f)).ToArray());
            var settings=Settings();settings.MinimumComponentArea=.04f;
            settings.Regions=new[]{new StructureProxyRegion{Bounds=new Bounds(new Vector3(5.05f,.05f,0),new Vector3(.2f,.2f,1)),ProtectBoundary=protect}};
            var o=new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(p,settings,o,CancellationToken.None,out var proof),proof.RejectionStage);
            Assert.AreEqual(expectedRemoved,proof.RemovedComponents);
            Assert.AreEqual(protect,Covered(o,new Vector3(5.05f,.05f,0)));
        }
        [TestCase(false)]
        [TestCase(true)]
        public void SubNumericalOpenGapRejectsInsteadOfClosing(bool horizontal)
        {
            var p=Patch(horizontal?Rectangle(0,-1,2,0).Concat(Rectangle(0,1e-12f,2,1)).ToArray():Rectangle(-1,0,0,2).Concat(Rectangle(1e-12f,0,1,2)).ToArray());
            var o=new StructureProxyGridMesher.Output();
            Assert.IsFalse(StructureProxyPlanarUnion.TryEmit(p,Settings(),o,CancellationToken.None,out _));
            Assert.IsEmpty(o.Positions);Assert.IsEmpty(o.Indices);
        }
        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void FloatUnstableOptionalEarsRetainValidatedUnionSlabs(int rotation)
        {
            // Two overlapping, nearly coplanar triangles. Their projected contour contains
            // an intersection whose ear becomes collinear after world-float conversion.
            var vertices=new[]{
                new Vector3(6.4098034f,11.959144f,-25.971241f),
                new Vector3(6.4098034f,12.929537f,-24.588427f),
                new Vector3(6.4098034f,12.909934f,-25.035398f),
                new Vector3(6.412646f,12.320243f,-25.585896f),
                new Vector3(6.412646f,12.459653f,-25.460217f),
                new Vector3(6.412646f,12.332476f,-25.928167f)
            };
            for(int i=0;i<vertices.Length;i++){
                var v=vertices[i];
                if(rotation==1)vertices[i]=new Vector3(v.y,v.z,v.x);
                if(rotation==2)vertices[i]=new Vector3(-v.x,-v.y,v.z);
            }
            var p=Patch(vertices);
            p.Normal=rotation==1?new Vector3(0,0,-1):new Vector3(rotation==2?1:-1,0,0);
            var o=new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(p,Settings(),o,CancellationToken.None,out var proof),proof.RejectionStage);
            Assert.Greater(o.Indices.Count/3,2,"The cap is newly reconstructed, not the two raw source triangles.");
            Assert.AreEqual(proof.BoundaryVertices-2,o.Indices.Count/3,"Choose stable alternative ears rather than abandoning the simple cap.");
            AssertRuntimeStable(o,p.Normal);
            Assert.Greater(Area(o,p.Normal),0);
            Assert.AreEqual(proof.SourceProjectedArea,proof.OutputProjectedArea,1e-8);
            Assert.IsTrue(proof.HasGlobalSurfaceErrorBound);Assert.IsEmpty(proof.EnclosedHoleAreas);
            Assert.Less(proof.SupportedSurfaceErrorBound,.002f);
        }
        static StructureProxyBuilder.Patch NearSweepEventTriangle(int transform=0)
        {
            // Minimized from a 98-face union: two unrelated projected X coordinates are
            // almost equal in one basis, but there is no narrow physical gap to close.
            var vertices=new[]{new Vector3(16.72958f,9.4734125f,-25.718292f),
                new Vector3(16.72958f,9.241132f,-25.745785f),
                new Vector3(16.729568f,9.4734125f,-25.436108f)};
            var normal=new Vector3(-1,-1.42390572e-5f,-3.65408982e-6f);
            for(int i=0;i<vertices.Length;i++){
                var v=vertices[i];if(transform==1)vertices[i]=new Vector3(v.z,v.x,v.y);
                if(transform==2)vertices[i]=v*-1;
            }
            if(transform==1)normal=new Vector3(normal.z,normal.x,normal.y);
            var patch=Patch(vertices);patch.Normal=normal;return patch;
        }
        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void AlternateSweepReconstructsSamePlaneWithoutMergingNearEvents(int transform)
        {
            var p=NearSweepEventTriangle(transform);var o=new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(p,Settings(),o,CancellationToken.None,out var proof),proof.RejectionStage);
            Assert.AreEqual(1,o.Indices.Count/3);Assert.AreEqual(0,proof.FilledHoles);Assert.IsEmpty(proof.EnclosedHoleAreas);
            Assert.AreEqual(proof.SourceProjectedArea,proof.OutputProjectedArea,1e-8);AssertRuntimeStable(o,p.Normal);
            Assert.Less(proof.ErrorBound,.0001f);
            if(transform!=1)Assert.Greater(proof.SweepRotationDegrees,0);
        }
        [Test]
        public void AlternateSweepsShareOneWorkBudgetAndRejectAtomically()
        {
            var p=NearSweepEventTriangle();var settings=Settings();var o=new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(p,settings,o,CancellationToken.None,out var proof),proof.RejectionStage);
            Assert.Greater(proof.SweepRotationDegrees,0);Assert.Greater(proof.WorkComparisons,1);
            settings.MaxPlaneComparisons=(int)proof.WorkComparisons-1;o=new StructureProxyGridMesher.Output();
            Assert.IsFalse(StructureProxyPlanarUnion.TryEmit(p,settings,o,CancellationToken.None,out _));
            Assert.IsEmpty(o.Positions);Assert.IsEmpty(o.Indices);Assert.IsEmpty(o.PatchIds);
        }
        [TestCase(false,3f,5f,true)]
        [TestCase(false,2.7f,5f,false)]
        [TestCase(false,3f,3.9f,false)]
        [TestCase(true,3f,5f,false)]
        public void SweepRetriesKeepHoleDiameterAndProtectionInOriginalPolicyBasis(bool protect,float diameter,float maximumArea,bool fill)
        {
            var source=Rectangle(0,0,4,1).Concat(Rectangle(0,3,4,4)).Concat(Rectangle(0,1,1,3)).Concat(Rectangle(3,1,4,3))
                .Concat(Rectangle(1e-12f,7,1,8,.0001f)).ToArray();
            var settings=Settings();settings.FillSmallHoles=true;settings.MaximumHoleArea=maximumArea;settings.MaximumHoleDiameter=diameter;
            settings.Regions=new[]{new StructureProxyRegion{Bounds=new Bounds(new Vector3(1,2,0),new Vector3(.2f,.2f,1)),ProtectOpenings=protect,ProtectBoundary=true}};
            var o=new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(Patch(source),settings,o,CancellationToken.None,out var proof),proof.RejectionStage);
            Assert.Greater(proof.SweepRotationDegrees,0);Assert.AreEqual(fill?1:0,proof.FilledHoles);
            Assert.AreEqual(fill,Covered(o,new Vector3(2,2,0)));Assert.IsFalse(Covered(o,new Vector3(.5f,5,0)));
            Assert.AreEqual(proof.SourceProjectedArea+(fill?4:0),proof.OutputProjectedArea,1e-6);
        }
        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void CollinearSlabQuadUsesOtherDiagonalWithoutDeletingBoundary(int transform)
        {
            // The right-hand triangular slab has a required contact at (0,1), making
            // its four ordered boundary vertices (0,0),(1,1),(0,2),(0,1).
            // Diagonal 0-2 emits a zero-area triangle; diagonal 1-3 preserves all edges.
            var source=Rectangle(-1,0,0,1).Concat(new[]{new Vector3(0,0,0),new Vector3(1,1,0),new Vector3(0,2,0)}).ToArray();
            Func<Vector3,Vector3> map=v=>transform==1?new Vector3(-v.y,v.x,v.z):transform==2?new Vector3(-v.x,v.y,v.z):v;
            for(int i=0;i<source.Length;i++)source[i]=map(source[i]);
            if(transform==2)for(int i=0;i<source.Length;i+=3){var swap=source[i+1];source[i+1]=source[i+2];source[i+2]=swap;}
            var p=Patch(source);var o=new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(p,Settings(),o,CancellationToken.None,out var proof),proof.RejectionStage);
            Assert.AreEqual(2,proof.SourceProjectedArea,1e-8);Assert.AreEqual(2,proof.OutputProjectedArea,1e-8);
            Assert.AreEqual(0,proof.FilledHoles);Assert.IsEmpty(proof.EnclosedHoleAreas);AssertRuntimeStable(o,p.Normal);
            Assert.IsFalse(Covered(o,map(new Vector3(.75f,1.75f,0))));
            Assert.IsTrue(proof.OriginalBoundaryLoops.SelectMany(loop=>loop).Contains(map(new Vector3(0,1,0))));
        }
        [Test]
        public void SamplingDegenerateSweepRebuildsThinStripWithoutRasterExpansion()
        {
            var p=Patch(
                new Vector3(3.355337142944336f,5.480732440948486f,-20.46854019165039f),
                new Vector3(3.355337619781494f,5.480732440948486f,-17.714683532714844f),
                new Vector3(3.2999768257141113f,5.495917797088623f,-17.714683532714844f),
                new Vector3(3.355337142944336f,5.480732440948486f,-20.46854019165039f),
                new Vector3(3.2999768257141113f,5.495917797088623f,-17.714683532714844f),
                new Vector3(3.299976348876953f,5.495917797088623f,-20.523902893066406f),
                new Vector3(3.355337142944336f,5.480732917785645f,-14.960821151733398f),
                new Vector3(3.299976348876953f,5.495918273925781f,-14.905462265014648f),
                new Vector3(3.299975872039795f,5.495918273925781f,-17.71468162536621f),
                new Vector3(3.355337142944336f,5.480732917785645f,-14.960821151733398f),
                new Vector3(3.299975872039795f,5.495918273925781f,-17.71468162536621f),
                new Vector3(3.355336666107178f,5.480732917785645f,-17.71468162536621f));
            p.Normal=new Vector3(-.264527f,-.964378238f,4.49008368e-8f);var o=new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(p,Settings(),o,CancellationToken.None,out var proof),proof.RejectionStage);
            Assert.AreEqual(4,o.Indices.Count/3);Assert.AreEqual(0,proof.FilledHoles);Assert.Greater(proof.SweepRotationDegrees,0);
            Assert.AreEqual(.3193523,proof.OutputProjectedArea,1e-6);Assert.AreEqual(proof.SourceProjectedArea,proof.OutputProjectedArea,1e-8);
            Assert.Less(proof.ErrorBound,.000001f);AssertRuntimeStable(o,p.Normal);
            var empty=new Vector3(3.275f,5.5f,-18);
            for(int i=0;i<o.Indices.Count;i+=3){var a=o.Positions[o.Indices[i]];var b=o.Positions[o.Indices[i+1]];var c=o.Positions[o.Indices[i+2]];
                Assert.IsFalse(Vector3.Dot(Vector3.Cross(b-a,empty-a),p.Normal)>=0&&Vector3.Dot(Vector3.Cross(c-b,empty-b),p.Normal)>=0&&Vector3.Dot(Vector3.Cross(a-c,empty-c),p.Normal)>=0);}
        }
        [Test]
        public void SubAuditAreaUnionRejectsAtomicallyWithoutDroppingFaces()
        {
            var p=Patch(Rectangle(0,0,.00001f,.00001f));var o=new StructureProxyGridMesher.Output();
            Assert.IsFalse(StructureProxyPlanarUnion.TryEmit(p,Settings(),o,CancellationToken.None,out _));
            Assert.IsEmpty(o.Positions);Assert.IsEmpty(o.Indices);Assert.IsEmpty(o.PatchIds);
        }
        [Test]
        public void FloatUnstableDiagonalChoosesSameBoundaryWithStableWinding()
        {
            var a=new Vector3(-3.4758782386779785f,.05228094756603241f,12.221322059631348f);
            var b=new Vector3(-.9646788835525513f,.05228094756603241f,14.732547760009766f);
            var c=new Vector3(-.9646769165992737f,.05228094756603241f,14.732549667358398f);
            var d=new Vector3(0,.05230094756603241f,11);
            Assert.Less(Vector3.Cross(b-a,c-a).sqrMagnitude,1e-16f,"Fixture exercises an unstable cross below the runtime area threshold.");
            var p=Patch(a,b,d,b,c,d);p.Normal=new Vector3(0,1,0);
            var o=new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(p,Settings(),o,CancellationToken.None,out var proof),proof.RejectionStage);
            Assert.AreEqual(2,o.Indices.Count/3);
            CollectionAssert.AreEquivalent(new[]{a,b,c,d}.Select(v=>new Vector3(v.x,0,v.z)),o.Positions.Select(v=>new Vector3(v.x,0,v.z)));
            Assert.AreEqual(proof.SourceProjectedArea,proof.OutputProjectedArea,1e-8);
            AssertRuntimeStable(o,p.Normal);
        }
        static void AssertRuntimeStable(StructureProxyGridMesher.Output output,Vector3 normal)
        {
            for(int i=0;i<output.Indices.Count;i+=3){
                var a=output.Positions[output.Indices[i]];var b=output.Positions[output.Indices[i+1]];var c=output.Positions[output.Indices[i+2]];
                var cross=Vector3.Cross(b-a,c-a);float turn=Vector3.Dot(cross,normal);
                Assert.Greater(cross.sqrMagnitude,1e-16f);Assert.Greater(turn,0);
                Assert.GreaterOrEqual((double)turn*turn/cross.sqrMagnitude,Math.Pow(Math.Cos(3*Math.PI/180),2));
            }
        }
        [Test]
        public void LargeTranslatedObliqueTriangleHasAConservativeContinuousBound()
        {
            var u=new Vector3(.6f,.8f,0);var v=new Vector3(-.48f,.36f,.8f);var n=Vector3.Cross(u,v);
            var origin=new Vector3(10000,-8000,6000);
            var p=Patch(origin,origin+u*28,origin+v*.8f);p.Normal=n;
            var o=new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(p,Settings(),o,CancellationToken.None,out var proof),proof.RejectionStage);
            Assert.AreEqual(11.2,Area(o,n),.03);Assert.Less(proof.ErrorBound,.003f);Assert.IsTrue(proof.HasGlobalSurfaceErrorBound);
        }
        [Test]
        public void UnrepresentableTranslatedObliqueBoundaryRejectsAtomically()
        {
            var vertices = Rectangle(0,0,3,2).Concat(Rectangle(1,0,4,2,.04f)).ToArray();
            // An orthonormal oblique frame with a large translation exercises projection residuals.
            var u = new Vector3(.6f,.8f,0); var v = new Vector3(-.48f,.36f,.8f); var n = Vector3.Cross(u,v);
            var origin = new Vector3(10000,-8000,6000);
            for(int i=0;i<vertices.Length;i++) { var q=vertices[i]; vertices[i]=origin+u*q.x+v*q.y+n*q.z; }
            var p=Patch(vertices); p.Normal=n;
            var o=new StructureProxyGridMesher.Output();
            Assert.IsFalse(StructureProxyPlanarUnion.TryEmit(p,Settings(),o,CancellationToken.None,out _));
            Assert.IsEmpty(o.Positions);Assert.IsEmpty(o.Indices);
        }
    }
}
