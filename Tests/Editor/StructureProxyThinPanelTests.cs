using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyThinPanelTests
    {
        static RemeshNative.IndexedMesh Quad(float z = 0) => new RemeshNative.IndexedMesh {
            positions = new[] { new Vector3(0,0,z), new Vector3(2,0,z), new Vector3(2,3,z), new Vector3(0,3,z) },
            indices = new[] { 0,1,2, 0,2,3 } };
        static StructureProxySettings Settings() { var s = new StructureProxySettings { ContourTolerance=.15f, PlaneDistanceTolerance=.055f, MinimumComponentArea=.04f }; s.Persistent.SupplementInstancePrimitives = true; return s; }
        static StructureProxyInput Input(RemeshNative.IndexedMesh mesh = null) => StructureProxyInstancePrimitivesTests.Input(mesh ?? Quad(), Matrix4x4.identity);
        static StructureProxyResult Empty() => new StructureProxyResult {
            Positions = Array.Empty<Vector3>(), Indices = Array.Empty<int>(), TrianglePatchIds = Array.Empty<string>(),
            Patches = Array.Empty<StructureProxyPatchReport>(), SourceTriangles = 2, OmittedTriangles = 2,
            PersistentEvidence = new StructureProxyPersistentReport { PatchOwnerIds = Array.Empty<int[]>(),
                PatchSourceTriangleIds = Array.Empty<int[]>(), PatchReasons = Array.Empty<string>() } };
        static StructureProxyResult Existing(RemeshNative.IndexedMesh mesh, params int[] owners) => new StructureProxyResult {
            Positions = mesh.positions, Indices = mesh.indices, TrianglePatchIds = Enumerable.Repeat("existing",mesh.indices.Length/3).ToArray(),
            Patches = new[] { new StructureProxyPatchReport { Id = "existing", OutputTriangles = mesh.indices.Length/3 } },
            SourceTriangles = 2, OmittedTriangles = 2, PersistentEvidence = new StructureProxyPersistentReport {
                PatchOwnerIds = new[] { owners }, PatchSourceTriangleIds = new[] { new[] { 999 } }, PatchReasons = new[] { "existing" } } };
        static StructureProxyInstancePrimitiveResult Candidates(StructureProxyInput input, StructureProxySettings settings = null) =>
            StructureProxyInstancePrimitives.Build(input, settings ?? Settings());

        [Test]
        public void DefaultsDoNotAdmitPlanarPanels()
        {
            Assert.IsEmpty(Candidates(Input(), new StructureProxySettings()).Candidates);
            Assert.IsFalse(new StructureProxySettings().Persistent.SupplementInstancePrimitives);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MeasuredQuadRetainsCapturedFootprintAndExactPerFaceProvenance(bool mirrored)
        {
            var matrix = Matrix4x4.TRS(new Vector3(-1001, 7, 435), Quaternion.Euler(0,31,0), new Vector3(mirrored?-1.02f:1.02f,2,1));
            var input = StructureProxyInstancePrimitivesTests.Input(Quad(), matrix);
            var before = (Vector3[])input.Positions.Clone(); var result = Candidates(input);
            Assert.AreEqual(1, result.Candidates.Count);
            var c = result.Candidates[0]; Assert.IsTrue(c.IsSourceBackedPanel); Assert.AreEqual(4,c.Positions.Length); Assert.AreEqual(6,c.Indices.Length);
            Assert.IsTrue(c.HasContinuousSurfaceErrorBound); Assert.AreEqual(0,c.ContinuousSurfaceErrorUpperBound);
            for (int f=0;f<2;f++) {
                CollectionAssert.AreEqual(new[]{f},c.TriangleInputTriangleIndices[f]);
                Assert.AreEqual(input.SourceTriangleIds[f],c.SourceTriangleIds[f]);
                for(int k=0;k<3;k++) Assert.AreEqual(input.Positions[input.Indices[f*3+k]],c.Positions[c.Indices[f*3+k]]);
            }
            CollectionAssert.AreEqual(before,input.Positions);
        }

        [TestCase("nonplanar")]
        [TestCase("nonconvex")]
        [TestCase("disconnected")]
        [TestCase("degenerate")]
        [TestCase("opposing")]
        [TestCase("duplicate")]
        [TestCase("tiny")]
        [TestCase("needle")]
        [TestCase("nonfinite")]
        [TestCase("extra-face")]
        public void InvalidOrNonminimalFootprintsReject(string defect)
        {
            var mesh=Quad();
            if(defect=="nonplanar")mesh.positions[3].z=.05f;
            if(defect=="nonconvex")mesh.positions[2]=new Vector3(.2f,.2f,0);
            if(defect=="disconnected"){mesh.positions=mesh.positions.Concat(new[]{new Vector3(4,4,0),new Vector3(5,4,0),new Vector3(4,5,0)}).ToArray();mesh.indices=new[]{0,1,2,4,5,6};}
            if(defect=="degenerate")mesh.positions[2]=mesh.positions[1];
            if(defect=="opposing")mesh.indices=new[]{0,1,2,0,3,2};
            if(defect=="duplicate")mesh.indices=new[]{0,1,2,0,1,2};
            if(defect=="tiny")mesh.positions=mesh.positions.Select(p=>p*.01f).ToArray();
            if(defect=="needle")mesh.positions=mesh.positions.Select(p=>new Vector3(p.x*.001f,p.y*100,0)).ToArray();
            if(defect=="nonfinite")mesh.positions[0].x=float.NaN;
            if(defect=="extra-face")mesh.indices=mesh.indices.Concat(new[]{0,1,3}).ToArray();
            Assert.IsEmpty(Candidates(Input(mesh)).Candidates);
        }

        [TestCase("missing-source")]
        [TestCase("duplicate-source")]
        [TestCase("missing-local")]
        public void IncompleteProvenanceRejectsAtConstruction(string defect)
        {
            var input=Input(); if(defect=="missing-source")input.SourceTriangleIds=null;
            if(defect=="duplicate-source")input.SourceTriangleIds[1]=input.SourceTriangleIds[0];
            if(defect=="missing-local")input.FaceLocalTriangleIds=null;
            Assert.IsEmpty(Candidates(input).Candidates);
        }

        [Test]
        public void WhollyOmittedQuadIsAddedWithoutChangingPrimaryAndFullBudgetStillApplies()
        {
            var input=Input();var settings=Settings();settings.MaxTriangleCount=1;var primary=Empty();
            var result=StructureProxyInstancePrimitiveAssembly.Supplement(input,primary,Candidates(input,settings),settings);
            Assert.AreEqual(1,result.AddedOwners);Assert.AreEqual(2,result.Result.TriangleCount);Assert.IsTrue(result.Result.BudgetExceeded);
            Assert.AreEqual(0,result.Result.OmittedTriangles);Assert.AreEqual(0,primary.TriangleCount);Assert.AreEqual(2,primary.OmittedTriangles);
            CollectionAssert.AreEqual(new[]{100},result.Result.PersistentEvidence.PatchSourceTriangleIds[0]);
            CollectionAssert.AreEqual(new[]{101},result.Result.PersistentEvidence.PatchSourceTriangleIds[1]);
        }

        [Test]
        public void SupplementPreservesEveryUnchangedPrimaryEvidenceField()
        {
            var input=Input();var primary=Empty();var evidence=primary.PersistentEvidence;
            var replaced=new HashSet<string>{"PatchOwnerIds","PatchSourceTriangleIds","PatchReasons","Warnings"};
            var fields=typeof(StructureProxyPersistentReport).GetFields();
            var original=new Dictionary<string,object>();int marker=17;
            foreach(var field in fields) {
                if(replaced.Contains(field.Name))continue;
                Type type=field.FieldType;object value;
                if(type==typeof(string))value="sentinel:"+field.Name;
                else if(type==typeof(int))value=marker;
                else if(type==typeof(long))value=(long)marker*10000000000;
                else if(type==typeof(float))value=marker+.125f;
                else if(type==typeof(double))value=marker+.125;
                else if(type.IsArray)value=Array.CreateInstance(type.GetElementType(),1);
                else value=Activator.CreateInstance(type);
                field.SetValue(evidence,value);original.Add(field.Name,value);marker++;
            }
            evidence.Warnings=new[]{"retained primary warning"};
            var result=StructureProxyInstancePrimitiveAssembly.Supplement(input,primary,Candidates(input),Settings());
            Assert.AreEqual(1,result.AddedOwners);Assert.AreNotSame(evidence,result.Result.PersistentEvidence);
            foreach(var field in fields)if(original.TryGetValue(field.Name,out object expected)) {
                Assert.AreEqual(expected,field.GetValue(result.Result.PersistentEvidence),"Dropped primary evidence: "+field.Name);
                Assert.AreEqual(expected,field.GetValue(evidence),"Mutated primary evidence: "+field.Name);
            }
            Assert.AreEqual("retained primary warning",result.Result.PersistentEvidence.Warnings[0]);
            CollectionAssert.AreEqual(new[]{"retained primary warning"},evidence.Warnings);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AnyExistingOwnerContributionRejectsTheWholePanel(bool mixed)
        {
            var input=Input();var primary=Existing(Quad(-1),mixed?new[]{0,99}:new[]{0});
            var result=StructureProxyInstancePrimitiveAssembly.Supplement(input,primary,Candidates(input),Settings());
            Assert.AreEqual(0,result.AddedOwners);Assert.AreEqual(1,result.RejectedRepresentedOwners);
        }

        [TestCase("source")]
        [TestCase("geometry")]
        [TestCase("triangle-domain")]
        [TestCase("role")]
        [TestCase("marker")]
        [TestCase("extra-domain")]
        [TestCase("missing-domain")]
        public void PanelAdmissionRevalidatesItsGeometryAndProvenance(string defect)
        {
            var input=Input();var candidates=Candidates(input);var c=candidates.Candidates.Single();
            if(defect=="source")c.SourceTriangleIds[0]=999;
            if(defect=="geometry")c.Positions[0]+=Vector3.right;
            if(defect=="triangle-domain")c.TriangleInputTriangleIndices[0]=new[]{1};
            if(defect=="role")c.Kind="MeasuredPrism4";
            if(defect=="marker")c.IsSourceBackedPanel=false;
            if(defect=="extra-domain")c.TriangleInputTriangleIndices[0]=new[]{0,1};
            if(defect=="missing-domain")c.TriangleInputTriangleIndices[0]=null;
            var result=StructureProxyInstancePrimitiveAssembly.Supplement(input,Empty(),candidates,Settings());
            Assert.AreEqual(0,result.AddedOwners);Assert.That(string.Join(";",result.Decisions),Does.Contain("invalid source-backed panel"));
        }

        [TestCase("boundary")]
        [TestCase("opening")]
        [TestCase("exclude")]
        public void ProtectedOrExcludedPanelIsNeverAdded(string kind)
        {
            var input=Input();var candidates=Candidates(input);var settings=Settings();settings.Regions=new[]{new StructureProxyRegion{
                Bounds=new Bounds(Vector3.one,Vector3.one*4),ProtectBoundary=kind=="boundary",ProtectOpenings=kind=="opening",ExcludeGeometry=kind=="exclude"}};
            var result=StructureProxyInstancePrimitiveAssembly.Supplement(input,Empty(),candidates,settings);
            Assert.AreEqual(0,result.AddedOwners);Assert.AreEqual(1,result.RejectedProtectedOwners);
            Assert.IsEmpty(Candidates(input,settings).Candidates);
        }

        [TestCase(0f)]
        [TestCase(.2f)]
        public void CoplanarOverlapOrProxyOnlyOccluderRejects(float depth)
        {
            var input=Input();var primary=Existing(Quad(depth),99);
            var result=StructureProxyInstancePrimitiveAssembly.Supplement(input,primary,Candidates(input),Settings());
            Assert.AreEqual(0,result.AddedOwners);
            Assert.That(string.Join(";",result.Decisions),Does.Contain(depth==0?"overlap":"retained proxy"));
        }

        [Test]
        public void SmallProxyOcclusionBetweenCentroidSamplesStillRejects()
        {
            var blocker=Quad(.2f);blocker.positions=blocker.positions.Select(p=>new Vector3(p.x*.02f+.1f,p.y*.02f+.1f,p.z)).ToArray();
            var input=Input();var result=StructureProxyInstancePrimitiveAssembly.Supplement(input,Existing(blocker,99),Candidates(input),Settings());
            Assert.AreEqual(0,result.AddedOwners);Assert.That(string.Join(";",result.Decisions),Does.Contain("retained proxy"));
        }

        [Test]
        public void SourceHiddenPanelCannotBorrowVisibilityFromAnotherFace()
        {
            var input=StructureProxyInstancePrimitivesTests.Input(Quad(),Matrix4x4.identity,Matrix4x4.Translate(Vector3.forward*.2f));
            var candidates=Candidates(input);candidates.Candidates.RemoveAll(c=>c.OwnerId!=0);
            var result=StructureProxyInstancePrimitiveAssembly.Supplement(input,Empty(),candidates,Settings());
            Assert.AreEqual(0,result.AddedOwners);Assert.AreEqual(1,result.RejectedInteriorOwners);
        }

        [Test]
        public void PanelPassRunsAfterStructuralCandidatesRegardlessOfCandidateOrder()
        {
            // Isolate assembly ordering from the structural fitter: two source witness triangles
            // support a trusted upstream structural candidate at its centroids, outside this panel.
            var broad=Quad(.2f);broad.positions=broad.positions.Select(p=>new Vector3(p.x*6-5,p.y*(13f/3)-5,p.z)).ToArray();
            var points=new List<Vector3>(Quad().positions);var indices=new List<int>(Quad().indices);
            for(int f=0;f<2;f++) {
                var center=(broad.positions[broad.indices[f*3]]+broad.positions[broad.indices[f*3+1]]+broad.positions[broad.indices[f*3+2]])/3;
                int offset=points.Count;points.Add(center+new Vector3(-.1f,-.1f,0));points.Add(center+new Vector3(.1f,-.1f,0));points.Add(center+new Vector3(0,.2f,0));
                indices.AddRange(new[]{offset,offset+1,offset+2});
            }
            var input=Input(new RemeshNative.IndexedMesh{positions=points.ToArray(),indices=indices.ToArray()});
            input.FaceOwners=new[]{0,0,1,1};input.Owners=new[]{input.Owners[0],input.Owners[0]};
            input.FaceLocalTriangleIds=new[]{0,1,0,1};
            var candidates=Candidates(input);Assert.AreEqual(1,candidates.Candidates.Count);
            candidates.Candidates.Add(new StructureProxyInstancePrimitiveCandidate {OwnerId=1,Kind="OwnerPlanarTemplate",StructuralRole="MeasuredStructuralAssembly",
                Positions=broad.positions,Indices=broad.indices,InputTriangleIndices=new[]{2,3},SourceTriangleIds=new[]{102,103}});
            var result=StructureProxyInstancePrimitiveAssembly.Supplement(input,Empty(),candidates,Settings());
            Assert.AreEqual(1,result.AddedOwners);Assert.IsTrue(result.Result.PersistentEvidence.PatchOwnerIds.All(o=>o.SequenceEqual(new[]{1})));
            Assert.That(string.Join(";",result.Decisions),Does.Contain("retained proxy"));
        }

        [Test]
        public void ConvexTrapezoidIsMeasuredWithoutChangingItsFootprint()
        {
            var mesh=Quad();mesh.positions[2].x=1.5f;mesh.positions[3].x=.2f;
            var input=Input(mesh);var c=Candidates(input).Candidates.Single();
            for(int i=0;i<6;i++)Assert.AreEqual(input.Positions[input.Indices[i]],c.Positions[c.Indices[i]]);
        }

        [Test]
        public void NearlySharedButUnequalSeamEndpointsDoNotWeld()
        {
            var mesh=Quad();mesh.positions=mesh.positions.Concat(new[]{mesh.positions[0]+Vector3.right*1e-7f,mesh.positions[2]+Vector3.right*1e-6f}).ToArray();
            mesh.indices=new[]{0,1,2,4,5,3};Assert.IsEmpty(Candidates(Input(mesh)).Candidates);
        }

        [Test]
        public void OneHiddenSourceFaceCannotBorrowTheOtherFacesVisibility()
        {
            var input=StructureProxyInstancePrimitivesTests.Input(Quad(),Matrix4x4.identity,
                Matrix4x4.TRS(new Vector3(1.1f,.8f,.2f),Quaternion.identity,new Vector3(.2f,.2f,1)));
            var candidates=Candidates(input);candidates.Candidates.RemoveAll(c=>c.OwnerId!=0);
            var result=StructureProxyInstancePrimitiveAssembly.Supplement(input,Empty(),candidates,Settings());
            Assert.AreEqual(0,result.AddedOwners);Assert.AreEqual(1,result.RejectedInteriorOwners);
        }

        [Test]
        public void PositiveBothFaceEvidenceAllowsSourceFrameOcclusionAwayFromWitnesses()
        {
            var input=StructureProxyInstancePrimitivesTests.Input(Quad(),Matrix4x4.identity,
                Matrix4x4.TRS(new Vector3(.1f,.1f,.2f),Quaternion.identity,new Vector3(.02f,.02f,1)));
            var candidates=Candidates(input);candidates.Candidates.RemoveAll(c=>c.OwnerId!=0);
            Assert.AreEqual(1,StructureProxyInstancePrimitiveAssembly.Supplement(input,Empty(),candidates,Settings()).AddedOwners);
        }

        [TestCase(-1f, false)]
        [TestCase(0f, true)]
        public void BehindProxyDoesNotOccludeButOpposingCoplanarOverlapRejects(float depth,bool reject)
        {
            var mesh=Quad(depth);mesh.indices=new[]{0,2,1,0,3,2};var input=Input();
            var result=StructureProxyInstancePrimitiveAssembly.Supplement(input,Existing(mesh,99),Candidates(input),Settings());
            Assert.AreEqual(reject?0:1,result.AddedOwners);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AuthorizedFullSameFacingBackingRejectsRedundantPanel(bool singleTriangle)
        {
            var backing=Quad(-.01f);
            if(singleTriangle){backing.positions=new[]{new Vector3(-10,-10,-.01f),new Vector3(20,-10,-.01f),new Vector3(-10,20,-.01f)};backing.indices=new[]{0,1,2};}
            var input=Input();var settings=Settings();settings.Persistent.EnableCoarseShell=true;settings.Persistent.MaximumCoarseShellSurfaceError=.055f;
            var result=StructureProxyInstancePrimitiveAssembly.Supplement(input,Existing(backing,99),Candidates(input,settings),settings);
            Assert.AreEqual(0,result.AddedOwners);Assert.That(string.Join(";",result.Decisions),Does.Contain("already covered within enabled surface error"));
        }

        [TestCase("disabled")]
        [TestCase("zero")]
        [TestCase("opposite")]
        [TestCase("far")]
        [TestCase("partial")]
        [TestCase("disconnected")]
        public void UnprovedOrUnauthorizedBackingDoesNotSubstituteForPanel(string defect)
        {
            var input=Input();var settings=Settings();settings.Persistent.EnableCoarseShell=defect!="disabled";
            settings.Persistent.MaximumCoarseShellSurfaceError=defect=="zero"?0:.055f;var backing=Quad(defect=="far"?-.2f:-.01f);
            if(defect=="opposite")backing.indices=new[]{0,2,1,0,3,2};
            if(defect=="partial")backing.positions=backing.positions.Select(p=>p+Vector3.right).ToArray();
            if(defect=="disconnected"){
                backing.positions=backing.positions.Concat(new[]{backing.positions[0]+Vector3.right*.001f,backing.positions[2]+Vector3.right*.001f}).ToArray();
                backing.indices=new[]{0,1,2,4,5,3};
            }
            var result=StructureProxyInstancePrimitiveAssembly.Supplement(input,Existing(backing,99),Candidates(input,settings),settings);
            Assert.AreEqual(1,result.AddedOwners);
        }

        [TestCase("coarse")]
        [TestCase("boundary")]
        [TestCase("plane")]
        [TestCase("contour")]
        public void BackingLimitUsesMinimumOfEnabledAllowancesAndBothCaps(string restrictive)
        {
            var input=Input();var settings=Settings();settings.Persistent.EnableCoarseShell=true;settings.Persistent.EnableBoundedBoundaryCleanup=true;
            settings.Persistent.MaximumCoarseShellSurfaceError=restrictive=="coarse"?.005f:.055f;
            settings.Persistent.MaximumBoundedBoundarySurfaceError=restrictive=="boundary"?.005f:.055f;
            settings.PlaneDistanceTolerance=restrictive=="plane"?.005f:.055f;settings.ContourTolerance=restrictive=="contour"?.005f:.15f;
            Assert.AreEqual(1,StructureProxyInstancePrimitiveAssembly.Supplement(input,Existing(Quad(-.01f),99),Candidates(input,settings),settings).AddedOwners);
        }

        [Test]
        public void BackingPairUsesExactSharedEdgeRatherThanConsecutiveTriangleOrder()
        {
            var input=Input();var settings=Settings();settings.Persistent.EnableCoarseShell=true;settings.Persistent.MaximumCoarseShellSurfaceError=.055f;
            var backing=Quad(-.01f);backing.positions=backing.positions.Concat(new[]{new Vector3(20,20,-1),new Vector3(21,20,-1),new Vector3(20,21,-1)}).ToArray();
            backing.indices=new[]{0,1,2,4,5,6,0,2,3};
            var result=StructureProxyInstancePrimitiveAssembly.Supplement(input,Existing(backing,99),Candidates(input,settings),settings);
            Assert.AreEqual(0,result.AddedOwners);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CoplanarPairResidualIsReservedInsideTheBackingErrorLimit(bool sufficientAllowance)
        {
            var input=Input();var backing=Quad(-.01f);backing.positions[3].z=-.010001f;
            var settings=Settings();settings.Persistent.EnableCoarseShell=true;
            settings.Persistent.MaximumCoarseShellSurfaceError=sufficientAllowance?.011f:.0100001f;
            var result=StructureProxyInstancePrimitiveAssembly.Supplement(input,Existing(backing,99),Candidates(input,settings),settings);
            Assert.AreEqual(sufficientAllowance?0:1,result.AddedOwners);
        }

        [TestCase("concave")]
        [TestCase("tiny-gap")]
        public void BackingCannotCloseConcavityOrTinyUnweldedSeam(string defect)
        {
            var input=Input();var backing=Quad(-.01f);var settings=Settings();settings.Persistent.EnableCoarseShell=true;
            settings.Persistent.MaximumCoarseShellSurfaceError=.055f;
            if(defect=="concave")backing.positions[2]=new Vector3(.2f,.2f,-.01f);
            else {backing.positions=backing.positions.Concat(new[]{backing.positions[0]+Vector3.right*1e-7f,backing.positions[2]+Vector3.right*1e-6f}).ToArray();backing.indices=new[]{0,1,2,4,5,3};}
            Assert.AreEqual(1,StructureProxyInstancePrimitiveAssembly.Supplement(input,Existing(backing,99),Candidates(input,settings),settings).AddedOwners);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void EachExplicitSurfaceModeCanAuthorizeTheNarrowBackingOmission(bool bounded)
        {
            var input=Input();var settings=Settings();settings.Persistent.EnableCoarseShell=!bounded;
            settings.Persistent.EnableBoundedBoundaryCleanup=bounded;
            Assert.AreEqual(0,StructureProxyInstancePrimitiveAssembly.Supplement(input,Existing(Quad(-.01f),99),Candidates(input,settings),settings).AddedOwners);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void InvalidEnabledAllowanceCannotAuthorizeBackingOmission(bool bounded)
        {
            var input=Input();var settings=Settings();settings.Persistent.EnableCoarseShell=!bounded;
            settings.Persistent.EnableBoundedBoundaryCleanup=bounded;
            if(bounded)settings.Persistent.MaximumBoundedBoundarySurfaceError=float.NaN;else settings.Persistent.MaximumCoarseShellSurfaceError=float.PositiveInfinity;
            Assert.AreEqual(1,StructureProxyInstancePrimitiveAssembly.Supplement(input,Existing(Quad(-.01f),99),Candidates(input,settings),settings).AddedOwners);
        }

        [TestCase(0f)]
        [TestCase(.2f)]
        public void BoundaryOnlyProxyContactDoesNotOccludePanel(float depth)
        {
            var touching=Quad(depth);touching.positions=touching.positions.Select(p=>p+Vector3.right*2).ToArray();
            var input=Input();var result=StructureProxyInstancePrimitiveAssembly.Supplement(input,Existing(touching,99),Candidates(input),Settings());
            Assert.AreEqual(1,result.AddedOwners);
        }

        [Test]
        public void CancellationAndDisabledAdmissionLeavePrimaryUntouched()
        {
            var input=Input();var candidates=Candidates(input);var primary=Empty();
            Assert.Throws<OperationCanceledException>(()=>CandidatesCancelled(input));
            Assert.Throws<OperationCanceledException>(()=>StructureProxyInstancePrimitiveAssembly.Supplement(input,primary,candidates,Settings(),new CancellationToken(true)));
            Assert.AreEqual(0,primary.TriangleCount);
            Assert.AreEqual(0,StructureProxyInstancePrimitiveAssembly.Supplement(input,primary,candidates,new StructureProxySettings()).AddedOwners);
        }
        static void CandidatesCancelled(StructureProxyInput input)=>StructureProxyInstancePrimitives.Build(input,Settings(),new CancellationToken(true));
    }
}
