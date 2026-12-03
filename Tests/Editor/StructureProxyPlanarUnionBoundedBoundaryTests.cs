using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public partial class StructureProxyPlanarUnionTests
    {
        static StructureProxyGridMesher.Output Kink(float height)
            =>Fan(new Vector3(1,1,0),new[]{Vector3.zero,new Vector3(1,height,0),new Vector3(2,0,0),new Vector3(2,2,0),new Vector3(0,2,0)});
        static StructureProxyGridMesher.Output Bounded(StructureProxyGridMesher.Output input,out StructureProxyPlanarUnion.Evidence proof,
            StructureProxySettings settings=null,float limit=.055f,int work=20000000,CancellationToken token=default)
        {
            proof=new StructureProxyPlanarUnion.Evidence();return ReduceInterior(input,work,token,null,false,proof,settings,limit);
        }
        [Test]
        public void BoundedBoundaryCleanupIsDefaultOffAndDoesNotLeakThroughOtherCallers()
        {
            Assert.IsFalse(new StructureProxyPersistentSettings().EnableBoundedBoundaryCleanup);
            var input=Kink(-.001f);var patch=Patch(input.Indices.Select(i=>input.Positions[i]).ToArray());
            var output=new StructureProxyGridMesher.Output();var settings=Settings();settings.Persistent.EnableBoundedBoundaryCleanup=true;
            // Merely carrying the setting must not enable coarse-shell or other union callers.
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(patch,settings,output,CancellationToken.None,out var proof),proof.RejectionStage);
            Assert.AreEqual(0,proof.BoundedBoundaryVerticesRemoved);Assert.AreEqual(0,proof.BoundaryDisplacementBound);
        }
        [TestCase(-.001f)]
        [TestCase(.001f)]
        public void BoundedBoundaryCleanupCertifiesAddedAndRemovedArea(float height)
        {
            var input=Kink(height);var output=Bounded(input,out var proof);
            Assert.AreEqual(input.Indices.Count-3,output.Indices.Count);Assert.AreEqual(1,proof.BoundedBoundaryVerticesRemoved);
            Assert.That(proof.BoundaryDisplacementBound,Is.InRange(Math.Abs(height)*2,Math.Abs(height)*2.001f));
            Assert.AreEqual(PlanarDoubleArea(output)-PlanarDoubleArea(input),proof.BoundaryProjectedAreaChange,1e-12);
            Assert.AreEqual(height,proof.BoundaryProjectedAreaChange,1e-10);AssertRuntimeStable(output,Vector3.forward);
        }
        [Test]
        public void BoundedBoundaryCleanupKeepsOriginalChainCertificateAcrossSequentialRemovals()
        {
            var input=Fan(new Vector3(2,2,0),new[]{Vector3.zero,new Vector3(1,-.001f,0),new Vector3(2,-.002f,0),new Vector3(3,-.001f,0),
                new Vector3(4,0,0),new Vector3(4,4,0),new Vector3(0,4,0)});
            var output=Bounded(input,out var proof);
            Assert.AreEqual(3,proof.BoundedBoundaryVerticesRemoved);
            Assert.That(proof.BoundaryDisplacementBound,Is.InRange(.004f,.00401f),"Maximum original-chain error, not a sum of successive steps.");
            Assert.AreEqual(PlanarDoubleArea(output)-PlanarDoubleArea(input),proof.BoundaryProjectedAreaChange,1e-12);
        }
        [TestCase(0f)]
        [TestCase(.0001f)]
        public void BoundedBoundaryCleanupRespectsExplicitRemainingAllowance(float limit)
        {
            var input=Kink(-.001f);var output=Bounded(input,out var proof,null,limit);
            CollectionAssert.AreEqual(input.Positions,output.Positions);CollectionAssert.AreEqual(input.Indices,output.Indices);
            Assert.AreEqual(0,proof.BoundedBoundaryVerticesRemoved);
        }
        [TestCase(-1f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void InvalidBoundedBoundaryLimitRejectsAtomically(float limit)
        {
            var output=new StructureProxyGridMesher.Output();output.Positions.Add(Vector3.one);
            Assert.IsFalse(StructureProxyPlanarUnion.TryEmit(Patch(Rectangle(0,0,2,2)),Settings(),output,CancellationToken.None,out var proof,true,limit));
            Assert.AreEqual("boundary settings",proof.RejectionStage);Assert.AreEqual(1,output.Positions.Count);Assert.IsEmpty(output.Indices);
        }
        [TestCase(true,false)]
        [TestCase(false,true)]
        public void BoundedBoundaryCleanupDoesNotMoveProtectedBoundaryOrOpening(bool boundary,bool opening)
        {
            var input=Kink(-.001f);var settings=Settings();
            settings.Regions=new[]{new StructureProxyRegion{Bounds=new Bounds(new Vector3(1,0,0),new Vector3(.02f,.02f,.02f)),ProtectBoundary=boundary,ProtectOpenings=opening}};
            var output=Bounded(input,out var proof,settings);
            CollectionAssert.AreEqual(input.Positions,output.Positions);CollectionAssert.AreEqual(input.Indices,output.Indices);Assert.AreEqual(0,proof.BoundedBoundaryVerticesRemoved);
        }
        [Test]
        public void BoundedBoundaryCleanupPreservesHoleWithInteriorOpeningProtection()
        {
            var input=GridRings(1,0);var settings=Settings();
            settings.Regions=new[]{new StructureProxyRegion{Bounds=new Bounds(new Vector3(3,3,0),new Vector3(.1f,.1f,1)),ProtectOpenings=true}};
            var output=Bounded(input,out _,settings);
            foreach(var p in input.Positions.Where(p=>p.x>=2&&p.x<=4&&p.y>=2&&p.y<=4))CollectionAssert.Contains(output.Positions,p);
            Assert.IsFalse(Covered(output,new Vector3(3,3,0)));
        }
        static StructureProxyGridMesher.Output Combine(StructureProxyGridMesher.Output a,StructureProxyGridMesher.Output b)
        {
            var result=new StructureProxyGridMesher.Output();result.Positions.AddRange(a.Positions);result.Positions.AddRange(b.Positions);
            result.Indices.AddRange(a.Indices);result.Indices.AddRange(b.Indices.Select(i=>i+a.Positions.Count));return result;
        }
        [Test]
        public void BoundedBoundaryCleanupCannotEngulfAnIslandInsideSweptTriangle()
        {
            var island=Fan(new Vector3(1,.003f,0),new[]{new Vector3(.99f,.002f,0),new Vector3(1.01f,.002f,0),new Vector3(1.01f,.004f,0),new Vector3(.99f,.004f,0)});
            var input=Combine(Kink(.01f),island);var output=Bounded(input,out _);
            CollectionAssert.Contains(output.Positions,new Vector3(1,.01f,0));
            Assert.IsFalse(Covered(output,new Vector3(1,.007f,0)),"The gap separating the island must stay open.");
            Assert.IsTrue(Covered(output,new Vector3(1,.003f,0)));
        }
        [Test]
        public void BoundedBoundarySweepRejectsCrossingEdgesAndEndpointOverlaps()
        {
            var other=Fan(new Vector3(1,0,0),new[]{new Vector3(-1,-.001f,0),new Vector3(3,-.001f,0),new Vector3(3,.005f,0),new Vector3(-1,.005f,0)});
            var input=Combine(Kink(.01f),other);
            input.Positions.Add(new Vector3(1,0,0));
            var loops=new List<List<int>>{new List<int>{1,2,3,4,5},new List<int>{7,8,9,10}};
            ReduceInterior(input,20000000,CancellationToken.None,loops,false,null,null,.055f,context=>{
                var boundary=new Dictionary<int,int>();foreach(var loop in loops)for(int i=0;i<loop.Count;i++)boundary.Add(loop[i],loop[(i+1)%loop.Count]);
                var method=context.GetType().GetMethod("SafeSweep",BindingFlags.NonPublic|BindingFlags.Instance);
                Assert.IsFalse((bool)method.Invoke(context,new object[]{1,2,3,boundary}),"An edge crossing the chord cannot be missed because its endpoints are outside the swept triangle.");
                // A shared legitimate endpoint permits a single touch, never an overlap.
                var flags=BindingFlags.NonPublic|BindingFlags.Instance;
                var points=context.GetType().GetField("exact",flags).GetValue(context);
                var conflict=context.GetType().GetMethod("EdgeConflict",flags);
                Assert.IsTrue((bool)conflict.Invoke(context,new[]{points,(object)1,3,1,11}));
                Assert.IsFalse((bool)conflict.Invoke(context,new[]{points,(object)1,3,3,4}));
            });
        }
        [Test]
        public void BoundedBoundaryCertificateRejectsReversedOriginalProjection()
        {
            var input=Kink(-.001f);
            ReduceInterior(input,20000000,CancellationToken.None,null,false,null,null,.055f,context=>{
                var method=context.GetType().GetMethod("CertifyChain",BindingFlags.NonPublic|BindingFlags.Instance);
                var args=new object[]{new List<int>{1,3,2,4},0f};
                Assert.IsFalse((bool)method.Invoke(context,args));
            });
        }
        [Test]
        public void BoundedBoundaryWorkAndCancellationAreAtomic()
        {
            var input=GridRings(2,.001f);var positions=input.Positions.ToArray();var indices=input.Indices.ToArray();
            Assert.Throws<TargetInvocationException>(()=>Bounded(input,out _,null,.055f,1));
            var canceled=Assert.Throws<TargetInvocationException>(()=>Bounded(input,out _,null,.055f,20000000,new CancellationToken(true)));
            Assert.IsInstanceOf<OperationCanceledException>(canceled.InnerException);
            CollectionAssert.AreEqual(positions,input.Positions);CollectionAssert.AreEqual(indices,input.Indices);
        }
        [Test]
        public void BoundedBoundaryOptInReportsContinuousFinalOutputBound()
        {
            var input=Kink(-.001f);var patch=Patch(input.Indices.Select(i=>input.Positions[i]).ToArray());var output=new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(patch,Settings(),output,CancellationToken.None,out var proof,true,.055f),proof.RejectionStage);
            Assert.Greater(proof.BoundedBoundaryVerticesRemoved,0);Assert.IsTrue(proof.HasGlobalSurfaceErrorBound);
            Assert.GreaterOrEqual(proof.ErrorBound,proof.BoundaryDisplacementBound);Assert.LessOrEqual(proof.ErrorBound,.055f);
            Assert.LessOrEqual(proof.MeasuredSampleError,proof.ErrorBound);
            Assert.AreEqual(proof.SourceProjectedArea+proof.BoundaryProjectedAreaChange,proof.OutputProjectedArea,1e-8);
        }
        [Test]
        public void FilledPolicyReferenceIsNotAnOriginalSourceCertificate()
        {
            var patch=Patch(Rectangle(0,0,4,1).Concat(Rectangle(0,3,4,4)).Concat(Rectangle(0,0,1,4)).Concat(Rectangle(3,0,4,4)).ToArray());
            var settings=Settings();settings.FillSmallHoles=true;settings.MaximumHoleArea=5;settings.MaximumHoleDiameter=3;
            var output=new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(patch,settings,output,CancellationToken.None,out var proof,true,.055f),proof.RejectionStage);
            Assert.AreEqual(1,proof.FilledHoles);Assert.AreEqual(0,proof.BoundedBoundaryVerticesRemoved);Assert.IsFalse(proof.HasGlobalSurfaceErrorBound);
            Assert.IsTrue(proof.HasPolicySurfaceErrorBound);Assert.LessOrEqual(proof.PolicySurfaceErrorBound,.055f);
            Assert.LessOrEqual(proof.MeasuredPolicySampleError,proof.PolicySurfaceErrorBound);Assert.Less(proof.MeasuredSampleError,1e-6f);
            Assert.IsNotEmpty(proof.PolicyReferenceScope);Assert.IsNotEmpty(proof.SourceDiagnosticScope);
            Assert.Greater(DiagnosticAgainstSource(patch,output),.055f,"Intentional filling is not a bounded approximation to the original open source surface.");
        }
        static float DiagnosticAgainstSource(StructureProxyBuilder.Patch patch,StructureProxyGridMesher.Output output)
        {
            var flags=BindingFlags.NonPublic;var type=typeof(StructureProxyPlanarUnion);var workType=type.GetNestedType("Work",flags);
            var work=Activator.CreateInstance(workType,true);workType.GetField("Limit",flags|BindingFlags.Instance).SetValue(work,20000000);
            return (float)type.GetMethod("SampleError",flags|BindingFlags.Static).Invoke(null,new object[]{patch,output.Positions.ToArray(),output.Indices,work});
        }
        [Test]
        public void FilledPolicyReferenceAllowsCertifiedOuterCleanupWithSeparateAreaLedger()
        {
            var bottom=Fan(new Vector3(3,.5f,0),new[]{Vector3.zero,new Vector3(3,-.001f,0),new Vector3(6,0,0),new Vector3(6,1,0),new Vector3(0,1,0)});
            var patch=Patch(bottom.Indices.Select(i=>bottom.Positions[i]).Concat(Rectangle(0,5,6,6)).Concat(Rectangle(0,0,1,6)).Concat(Rectangle(5,0,6,6)).ToArray());
            var settings=Settings();settings.FillSmallHoles=true;settings.MaximumHoleArea=17;settings.MaximumHoleDiameter=6;
            var output=new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(patch,settings,output,CancellationToken.None,out var proof,true,.055f),proof.RejectionStage);
            Assert.AreEqual(1,proof.FilledHoles);Assert.Greater(proof.BoundedBoundaryVerticesRemoved,0);Assert.IsFalse(proof.HasGlobalSurfaceErrorBound);
            Assert.IsTrue(proof.HasPolicySurfaceErrorBound);Assert.LessOrEqual(proof.PolicySurfaceErrorBound,.055f);
            Assert.LessOrEqual(proof.MeasuredPolicySampleError,proof.PolicySurfaceErrorBound);
            Assert.AreEqual(16,proof.FilledProjectedArea,1e-6);Assert.Less(proof.BoundaryProjectedAreaChange,0);
            Assert.AreEqual(proof.SourceProjectedArea+proof.FilledProjectedArea+proof.BoundaryProjectedAreaChange,proof.OutputProjectedArea,1e-6);
            for(float x=1.5f;x<5;x++)for(float y=1.5f;y<5;y++)Assert.IsTrue(Covered(output,new Vector3(x,y,0)));
        }
        [Test]
        public void FilledFootprintBlocksSubtractiveOuterSweep()
        {
            var a=Vector3.zero;var b=new Vector3(3,-.02f,0);var c=new Vector3(6,0,0);
            var h0=new Vector3(2.9f,-.015f,0);var h1=new Vector3(2.9f,-.01f,0);var h2=new Vector3(3.1f,-.01f,0);var h3=new Vector3(3.1f,-.015f,0);
            var patch=Patch(new[]{a,b,h0,b,h3,h0,b,c,h3,c,h2,h3,c,a,h2,a,h1,h2,a,h0,h1}.Concat(Rectangle(0,0,6,6)).ToArray());
            var settings=Settings();settings.FillSmallHoles=true;settings.MaximumHoleArea=.01f;settings.MaximumHoleDiameter=1;
            var output=new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(patch,settings,output,CancellationToken.None,out var proof,true,.055f),proof.RejectionStage);
            Assert.AreEqual(1,proof.FilledHoles);Assert.IsTrue(proof.HasPolicySurfaceErrorBound);Assert.IsFalse(proof.HasGlobalSurfaceErrorBound);
            CollectionAssert.Contains(output.Positions,b,"Removing the outer bump would erase an intentionally filled footprint.");
            Assert.IsTrue(Covered(output,new Vector3(3,-.0125f,0)));
        }
        [Test]
        public void RemovedComponentDomainsRemainOutsidePolicyCleanupScope()
        {
            var patch=Patch(Rectangle(0,0,4,1).Concat(Rectangle(0,3,4,4)).Concat(Rectangle(0,0,1,4)).Concat(Rectangle(3,0,4,4)).Concat(Rectangle(6,0,6.1f,.1f)).ToArray());
            var settings=Settings();settings.FillSmallHoles=true;settings.MaximumHoleArea=5;settings.MaximumHoleDiameter=3;settings.MinimumComponentArea=.04f;
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(patch,settings,new StructureProxyGridMesher.Output(),CancellationToken.None,out var proof,true,.055f),proof.RejectionStage);
            Assert.AreEqual(1,proof.RemovedComponents);Assert.AreEqual(1,proof.FilledHoles);
            Assert.AreEqual(0,proof.BoundedBoundaryVerticesRemoved);Assert.IsFalse(proof.HasPolicySurfaceErrorBound);Assert.IsFalse(proof.HasGlobalSurfaceErrorBound);
        }
        [Test]
        public void PolicyReferenceBoundIncludesBothIndependentFloatRoundings()
        {
            var input=Kink(-.001f);var flags=BindingFlags.NonPublic|BindingFlags.Instance;
            ReduceInterior(input,20000000,CancellationToken.None,null,false,null,null,.055f,context=>{
                var type=typeof(StructureProxyPlanarUnion);var referenceType=type.GetNestedType("PolicyReference",BindingFlags.NonPublic);
                var reference=Activator.CreateInstance(referenceType,true);referenceType.GetField("Rounding",flags).SetValue(reference,.03d);
                var frame=context.GetType().GetField("frame",flags).GetValue(context);
                double bound=(double)type.GetMethod("PolicyBound",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,new[]{reference,(object)0d,.03d,frame});
                Assert.AreEqual(.06,bound,1e-15);Assert.Greater(bound,.055,"Two independently rounded meshes cannot spend one rounding allowance twice.");
            });
        }
        [Test]
        public void FilledFootprintGuardDoesNotRelyOnDroppedAxisSeparation()
        {
            var input=Kink(-.001f);var flags=BindingFlags.NonPublic|BindingFlags.Instance;
            ReduceInterior(input,20000000,CancellationToken.None,null,false,null,null,.055f,context=>{
                object Field(string name)=>context.GetType().GetField(name,flags).GetValue(context);
                var type=typeof(StructureProxyPlanarUnion);var referenceType=type.GetNestedType("PolicyReference",BindingFlags.NonPublic);
                var maskType=type.GetNestedType("MaskBounds",BindingFlags.NonPublic);var reference=Activator.CreateInstance(referenceType,true);var mask=Activator.CreateInstance(maskType);
                foreach(var field in new[]{("X0",.5),("X1",1.5),("Y0",-.002),("Y1",.002),("Z0",1e-5),("Z1",2e-5)})maskType.GetField(field.Item1,flags).SetValue(mask,field.Item2);
                ((System.Collections.IList)referenceType.GetField("OriginalHoleBounds",flags).GetValue(reference)).Add(mask);
                // Directly isolate the conservative projection guard: projected footprints
                // overlap even though the dropped-coordinate intervals are disjoint.
                var guarded=Activator.CreateInstance(context.GetType(),flags,null,new[]{Field("cap"),Field("loops"),Field("world"),Field("frame"),Settings(),Field("work"),(object).055,reference},null);
                Assert.IsFalse((bool)context.GetType().GetMethod("Unprotected",flags).Invoke(guarded,new object[]{new List<int>{1,2,3}}));
            });
        }
        [Test]
        public void FilledPolicyCleanupCannotStackItsAllowanceOnSourceFlattening()
        {
            var input=Kink(-.02f);var flags=BindingFlags.NonPublic|BindingFlags.Instance;
            ReduceInterior(input,20000000,CancellationToken.None,null,false,null,null,.055f,context=>{
                object Field(string name)=>context.GetType().GetField(name,flags).GetValue(context);
                var type=typeof(StructureProxyPlanarUnion);var referenceType=type.GetNestedType("PolicyReference",BindingFlags.NonPublic);
                var reference=Activator.CreateInstance(referenceType,true);var frame=Field("frame");
                frame.GetType().GetField("Low",flags).SetValue(frame,-.04d);frame.GetType().GetField("High",flags).SetValue(frame,.04d);
                var proof=new StructureProxyPlanarUnion.Evidence();
                var result=type.GetMethod("BoundedBoundaryCleanupAgainstReference",BindingFlags.NonPublic|BindingFlags.Static)
                    .Invoke(null,new[]{Field("cap"),Field("loops"),Settings(),frame,Field("work"),proof,(object).055f,reference});
                // Source flattening .04 and the kink certificate ~.04 each fit separately,
                // but their cumulative .08 must not spend the same .055 budget twice.
                Assert.AreSame(Field("cap"),result);Assert.AreEqual(0,proof.BoundedBoundaryVerticesRemoved);
            });
        }
        [Test]
        public void CertifiedInteriorCleanupKeepsDominantAxisEmbeddingAtBroadPlaneAngles()
        {
            var input=Fan(new Vector3(.7f,1,0),new[]{Vector3.zero,new Vector3(1,.996f,0),new Vector3(2,2,0),new Vector3(0,2,0)});
            var settings=Settings();settings.PlaneAngleDegrees=80;
            var flags=BindingFlags.NonPublic|BindingFlags.Instance;var statics=BindingFlags.NonPublic|BindingFlags.Static;
            var type=typeof(StructureProxyPlanarUnion);
            ReduceInterior(input,20000000,CancellationToken.None,null,false,null,settings,.055f,context=>{
                Assert.IsTrue((bool)context.GetType().GetMethod("InitialTopology",flags).Invoke(context,null));
                object Field(string name)=>context.GetType().GetField(name,flags).GetValue(context);
                var frame=Field("frame");
                var cap=type.GetMethod("RemoveCertifiedInteriorVertices",statics).Invoke(null,new[]{Field("cap"),Field("loops"),settings,frame,Field("work")});
                var world=(Vector3[])type.GetMethod("WorldPoints",statics).Invoke(null,new[]{cap,frame,(object)0d});
                var indices=(List<int>)cap.GetType().GetField("Indices",flags).GetValue(cap);
                for(int t=0;t<indices.Count;t+=3){
                    var a=world[indices[t]];var b=world[indices[t+1]];var c=world[indices[t+2]];
                    double turn=((double)b.x-a.x)*((double)c.y-a.y)-((double)b.y-a.y)*((double)c.x-a.x);
                    Assert.Greater(turn,0,"Normal-dot positivity alone permits a dominant-axis fold at broad plane-angle settings.");
                }
            },frame=>{
                var frameType=frame.GetType();var d=type.GetNestedType("D",BindingFlags.NonPublic);
                void Set(string name,double x,double y,double z)=>frameType.GetField(name,flags).SetValue(frame,Activator.CreateInstance(d,flags,null,new object[]{x,y,z},null));
                Set("Origin",100000,0,100);Set("U",.8,0,-.6);Set("V",0,1,0);Set("N",.6,0,.8);
                frameType.GetField("MinimumNormalAlignment",flags).SetValue(frame,Math.Cos(80*Math.PI/180));
            });
        }
        [Test]
        public void BoundedBoundaryConvergenceKeepsOriginalChainAcrossPasses()
        {
            // The first notch is initially too far from its immediate-neighbour chord.
            // Removing the next vertex makes a later pass possible within the SAME original
            // chain allowance. Compacting/restarting from the last outline would lose that proof.
            var input=Fan(new Vector3(2,2,0),new[]{Vector3.zero,new Vector3(1,.015f,0),new Vector3(2,-.03f,0),new Vector3(3,-.02f,0),
                new Vector3(4,0,0),new Vector3(4,4,0),new Vector3(0,4,0)});
            var output=Bounded(input,out var proof);
            Assert.AreEqual(2,proof.BoundedBoundaryVerticesRemoved);
            CollectionAssert.DoesNotContain(output.Positions,new Vector3(1,.015f,0));
            CollectionAssert.DoesNotContain(output.Positions,new Vector3(2,-.03f,0));
            CollectionAssert.Contains(output.Positions,new Vector3(3,-.02f,0));
            Assert.LessOrEqual(proof.BoundaryDisplacementBound,.055f);
            Assert.AreEqual(PlanarDoubleArea(output)-PlanarDoubleArea(input),proof.BoundaryProjectedAreaChange,1e-12);
        }
        [Test]
        public void CertifiedInteriorCleanupCanTriangulateANonFanLink()
        {
            var input=Fan(Vector3.zero,new[]{new Vector3(-1,-3,0),new Vector3(1,-3,0),new Vector3(1,-1,0),new Vector3(3,-1,0),
                new Vector3(3,1,0),new Vector3(1,1,0),new Vector3(1,3,0),new Vector3(-1,3,0),new Vector3(-1,1,0),new Vector3(-3,1,0),new Vector3(-3,-1,0),new Vector3(-1,-1,0)});
            var flags=BindingFlags.NonPublic|BindingFlags.Instance;var statics=BindingFlags.NonPublic|BindingFlags.Static;
            ReduceInterior(input,20000000,CancellationToken.None,null,false,null,null,.055f,context=>{
                object Field(string name)=>context.GetType().GetField(name,flags).GetValue(context);
                var result=typeof(StructureProxyPlanarUnion).GetMethod("RemoveCertifiedInteriorVertices",statics).Invoke(null,new[]{Field("cap"),Field("loops"),Settings(),Field("frame"),Field("work")});
                var indices=(List<int>)result.GetType().GetField("Indices",flags).GetValue(result);
                Assert.AreEqual(30,indices.Count,"The twelve-triangle star should become ten exact ears without deleting link vertices.");
                var points=(System.Collections.IList)result.GetType().GetField("Points",flags).GetValue(result);
                Assert.AreEqual(12,points.Count);
            });
        }
        [Test]
        public void CandidateSelectionPrefersValidatedStrictCapForTheSameDomain()
        {
            var input=Fan(new Vector3(1,1,0),new[]{Vector3.zero,new Vector3(1,0,0),new Vector3(2,0,0),new Vector3(2,1,0),new Vector3(2,2,0),new Vector3(1,2,0),new Vector3(0,2,0),new Vector3(0,1,0)});
            var flags=BindingFlags.NonPublic|BindingFlags.Instance;
            ReduceInterior(input,20000000,CancellationToken.None,null,false,null,null,.055f,context=>{
                object Field(string name)=>context.GetType().GetField(name,flags).GetValue(context);
                // Match the real projection setup (extent 2), rather than demanding a zero
                // diagnostic error from floating barycentric distance calculations.
                var frame=Field("frame");frame.GetType().GetField("Epsilon",flags).SetValue(frame,2e-10);
                var proof=new StructureProxyPlanarUnion.Evidence{SourceProjectedArea=4,BoundedBoundaryVerticesRemoved=1,BoundaryDisplacementBound=.001f};
                var patch=Patch(input.Indices.Select(i=>input.Positions[i]).ToArray());
                var result=typeof(StructureProxyPlanarUnion).GetMethod("PreferValidatedStrictCap",BindingFlags.NonPublic|BindingFlags.Static)
                    .Invoke(null,new[]{Field("cap"),Field("loops"),Field("cap"),patch,Settings(),Field("frame"),Field("work"),proof,(object).055f});
                Assert.AreEqual(6,((List<int>)result.GetType().GetField("Indices",flags).GetValue(result)).Count);
                Assert.AreEqual(0,proof.BoundedBoundaryVerticesRemoved);Assert.AreEqual(0,proof.BoundaryDisplacementBound);Assert.AreEqual(0,proof.BoundaryProjectedAreaChange);
            });
        }
        [TestCase(-.001f)]
        [TestCase(.001f)]
        [TestCase(0f)]
        public void BoundedUnionDoesNotReplaceASmallerValidatedStrictDomain(float kink)
        {
            var input=Kink(kink);var patch=Patch(input.Indices.Select(i=>input.Positions[i]).ToArray());
            var strict=new StructureProxyGridMesher.Output();var bounded=new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(patch,Settings(),strict,CancellationToken.None,out var first),first.RejectionStage);
            Assert.IsTrue(StructureProxyPlanarUnion.TryEmit(patch,Settings(),bounded,CancellationToken.None,out var second,true,.055f),second.RejectionStage);
            Assert.LessOrEqual(bounded.Indices.Count,strict.Indices.Count);
            if(kink==0)Assert.AreEqual(0,second.BoundedBoundaryVerticesRemoved,"Prefer the exact candidate on a tie.");
        }
        [TestCase(false)]
        [TestCase(true)]
        public void StrictCandidateSelectionDoesNotSwallowQuotaExhaustionOrCancellation(bool cancel)
        {
            var input=Kink(-.001f);var original=input.Indices.ToArray();var flags=BindingFlags.NonPublic|BindingFlags.Instance;
            ReduceInterior(input,20000000,CancellationToken.None,null,false,null,null,.055f,context=>{
                object Field(string name)=>context.GetType().GetField(name,flags).GetValue(context);
                var work=Field("work");var workType=work.GetType();
                workType.GetField("Used",flags).SetValue(work,255L);
                workType.GetField("Limit",flags).SetValue(work,cancel?20000000:255);
                workType.GetField("Token",flags).SetValue(work,new CancellationToken(cancel));
                var proof=new StructureProxyPlanarUnion.Evidence{SourceProjectedArea=PlanarDoubleArea(input),BoundedBoundaryVerticesRemoved=1,BoundaryDisplacementBound=.002f};
                var patch=Patch(input.Indices.Select(i=>input.Positions[i]).ToArray());
                var failure=Assert.Throws<TargetInvocationException>(()=>typeof(StructureProxyPlanarUnion).GetMethod("PreferValidatedStrictCap",BindingFlags.NonPublic|BindingFlags.Static)
                    .Invoke(null,new[]{Field("cap"),Field("loops"),Field("cap"),patch,Settings(),Field("frame"),work,proof,(object).055f}));
                if(cancel)Assert.IsInstanceOf<OperationCanceledException>(failure.InnerException);else Assert.AreEqual("Rejected",failure.InnerException.GetType().Name);
                Assert.AreEqual(1,proof.BoundedBoundaryVerticesRemoved);Assert.AreEqual(.002f,proof.BoundaryDisplacementBound);
            });
            CollectionAssert.AreEqual(original,input.Indices);
        }
        [Test]
        public void StrictCandidateSelectionRetainsPriorCandidateIfStrictDiagnosticFails()
        {
            var input=Kink(-.001f);var flags=BindingFlags.NonPublic|BindingFlags.Instance;
            ReduceInterior(input,20000000,CancellationToken.None,null,false,null,null,.055f,context=>{
                object Field(string name)=>context.GetType().GetField(name,flags).GetValue(context);
                var proof=new StructureProxyPlanarUnion.Evidence{SourceProjectedArea=PlanarDoubleArea(input),BoundedBoundaryVerticesRemoved=1,BoundaryDisplacementBound=.002f};
                // Deliberately incompatible diagnostic input isolates the chooser's rejection
                // branch. The outer final gates still validate whichever candidate is returned.
                var patch=Patch(input.Indices.Select(i=>input.Positions[i]+Vector3.forward).ToArray());
                var result=typeof(StructureProxyPlanarUnion).GetMethod("PreferValidatedStrictCap",BindingFlags.NonPublic|BindingFlags.Static)
                    .Invoke(null,new[]{Field("cap"),Field("loops"),Field("cap"),patch,Settings(),Field("frame"),Field("work"),proof,(object).055f});
                Assert.AreSame(Field("cap"),result);Assert.AreEqual(1,proof.BoundedBoundaryVerticesRemoved);Assert.AreEqual(.002f,proof.BoundaryDisplacementBound);
            });
        }
        [Test]
        public void CandidateSelectionKeepsLargerValidatedStrictWhenSmallerBoundedFails()
        {
            var input=Kink(-.001f);var flags=BindingFlags.NonPublic|BindingFlags.Instance;
            ReduceInterior(input,20000000,CancellationToken.None,null,false,null,null,.055f,context=>{
                object Field(string name)=>context.GetType().GetField(name,flags).GetValue(context);
                var original=Field("cap");var capType=original.GetType();var smaller=Activator.CreateInstance(capType,true);
                var points=(System.Collections.IList)capType.GetField("Points",flags).GetValue(smaller);
                foreach(var point in (System.Collections.IList)capType.GetField("Points",flags).GetValue(original))points.Add(point);
                ((List<int>)capType.GetField("Indices",flags).GetValue(smaller)).AddRange(new[]{1,2,3});
                var frame=Field("frame");frame.GetType().GetField("Epsilon",flags).SetValue(frame,1e-10);
                var proof=new StructureProxyPlanarUnion.Evidence{SourceProjectedArea=PlanarDoubleArea(input),BoundedBoundaryVerticesRemoved=1,BoundaryDisplacementBound=.002f};
                var patch=Patch(input.Indices.Select(i=>input.Positions[i]).ToArray());
                var result=typeof(StructureProxyPlanarUnion).GetMethod("PreferValidatedStrictCap",BindingFlags.NonPublic|BindingFlags.Static)
                    .Invoke(null,new[]{original,Field("loops"),smaller,patch,Settings(),frame,Field("work"),proof,(object).055f});
                Assert.AreNotSame(smaller,result);Assert.AreEqual(9,((List<int>)capType.GetField("Indices",flags).GetValue(result)).Count);
                Assert.AreEqual(0,proof.BoundedBoundaryVerticesRemoved);Assert.AreEqual(0,proof.BoundaryDisplacementBound);
            });
        }
    }
}
