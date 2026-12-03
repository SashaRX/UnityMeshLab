using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using Guarded = SashaRX.UnityMeshLab.StructureProxyNativeSurfaceSimplifier;
using Source = SashaRX.UnityMeshLab.StructureProxySourceComponents;
using Planar = SashaRX.UnityMeshLab.StructureProxyPlanarReplacementCertifier;
using Fixtures = SashaRX.UnityMeshLab.Tests.StructureProxyGuardedComponentTests;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyPlanarReplacementTests
    {
        static Guarded.ReplacementRequest Request(StructureProxyInput input, int[] proposal) {
            var inventory = Source.Build(input, 200000);
            Assert.AreEqual(1, inventory.Components.Count, "Fixture must have a single source domain.");
            return new Guarded.ReplacementRequest(inventory, inventory.Components[0], proposal);
        }
        static Guarded.Certificate Certify(StructureProxyInput input, int[] proposal) =>
            new StructureProxyPlanarReplacementCertifier(Planar.PayloadScope.CapturedGeometryProvenanceAndMaterial).Certify(Request(input, proposal), default);
        static int[] Corners(int n) => new[] { 0, n, n * (n + 2), 0, n * (n + 2), n * (n + 1) };
        internal static StructureProxyInput Hole() => CutGrid((x, y) => x >= 1 && x <= 2 && y >= 1 && y <= 2);
        static StructureProxyInput CutGrid(Func<int, int, bool> remove) {
            var grid = Fixtures.Grid(4); var indices = new List<int>();
            for (int y = 0; y < 4; ++y) for (int x = 0; x < 4; ++x)
                if (!remove(x, y)) indices.AddRange(grid.Indices.Skip((y * 4 + x) * 6).Take(6));
            return Fixtures.Make(grid.Positions, indices.ToArray());
        }
        static int[] HoleProposal() => new[] { 0,4,8, 0,8,6, 4,24,18, 4,18,8, 24,20,16, 24,16,18, 20,0,6, 20,6,16 };
        [Test] public void PlanarGrid200To2HasExactFiniteSupportCertificate() {
            var certificate = Certify(Fixtures.Grid(10), Corners(10));
            Assert.IsTrue(certificate.Passed, certificate.Reason);
            Assert.AreEqual(Guarded.Gate.Certified, certificate.SurfaceDistance);
        }
        [Test] public void Hole24To8RetainsGenuineAperture() {
            var certificate = Certify(Hole(), HoleProposal()); Assert.IsTrue(certificate.Passed, certificate.Reason);
        }
        [Test] public void HoleFillIsRejected() {
            var certificate = Certify(Hole(), Corners(4)); Assert.IsFalse(certificate.Passed);
        }
        [Test] public void NotchRetriangulationPreservesOpenMouth() {
            var input = CutGrid((x, y) => x >= 1 && x <= 2 && y >= 2);
            var certificate = Certify(input, new[] {0,1,21, 0,21,20, 3,4,24, 3,24,23, 1,3,13, 1,13,11});
            Assert.IsTrue(certificate.Passed, certificate.Reason);
            Assert.IsFalse(Certify(input, Corners(4)).Passed);
        }
        [Test] public void EqualAreaDifferentFootprintDoesNotCertify() {
            var input = Fixtures.Make(new[] { new Vector3(0,0,0), new Vector3(2,0,0), new Vector3(2,2,0), new Vector3(1,1,0), new Vector3(0,2,0) },
                new[] {0,1,3, 1,2,3, 0,3,4});
            // Each footprint has area 3. The replacement fills the source's upper notch
            // while removing its lower right triangle; neither equality of area nor bounds is proof.
            var certificate = Certify(input, new[] {0,1,3, 0,3,4, 3,2,4});
            Assert.IsFalse(certificate.Passed, certificate.Reason);
        }
        [Test] public void FlippedFaceAndSignedAreaCancellationReject() {
            var input = Fixtures.Grid(2);
            Assert.IsFalse(Certify(input, new[] {0,8,2, 0,8,6}).Passed);
            Assert.IsFalse(Certify(input, Corners(2).Concat(new[] {0,2,8, 0,8,2}).ToArray()).Passed);
        }
        [Test] public void DuplicateProposalOverlapRejects() {
            Assert.IsFalse(Certify(Fixtures.Grid(2), Corners(2).Concat(Corners(2)).ToArray()).Passed);
        }
        [Test] public void SameWindingDuplicateSourceRejectsReduction() {
            var grid = Fixtures.Grid(2);
            var input = Fixtures.Make(grid.Positions, grid.Indices.Concat(grid.Indices.Take(3)).ToArray());
            var certificate = Certify(input, Corners(2)); Assert.IsFalse(certificate.Passed); StringAssert.Contains("overlapping", certificate.Reason);
        }
        [Test] public void SourceOppositeOverlapCannotCancelToValidArea() {
            var grid = Fixtures.Grid(2);
            var input = Fixtures.Make(grid.Positions, grid.Indices.Concat(new[] {grid.Indices[0],grid.Indices[2],grid.Indices[1]}).ToArray());
            Assert.IsFalse(Certify(input, Corners(2)).Passed);
        }
        [Test] public void WarpedFloat32PlaneFailsClosed() {
            var input = Fixtures.Grid(2); input.Positions[4].z = .00001f;
            var certificate = Certify(input, Corners(2)); Assert.IsFalse(certificate.Passed); StringAssert.Contains("Nonplanar", certificate.Reason);
        }
        [Test] public void OneUlpBoundaryKinkIsNotCollinear() {
            var input = Fixtures.Grid(2); input.Positions[5].x = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(2f) + 1);
            var certificate = Certify(input, Corners(2)); Assert.IsFalse(certificate.Passed, certificate.Reason);
        }
        [Test] public void OneUlpOutOfPlaneRejects() {
            var input = Fixtures.Grid(2); input.Positions[4].z = BitConverter.Int32BitsToSingle(1);
            Assert.IsFalse(Certify(input, Corners(2)).Passed);
        }
        [Test] public void RotatedExactlyRepresentablePlaneCertifies() {
            var input = Fixtures.Grid(10);
            for (int i = 0; i < input.Positions.Length; ++i) { var p = input.Positions[i]; input.Positions[i] = new Vector3(p.x + 32, p.y - 64, 2 * p.x + 3 * p.y + 8); }
            var certificate = Certify(input, Corners(10)); Assert.IsTrue(certificate.Passed, certificate.Reason);
        }
        [Test] public void VerticalPlaneCertifies() {
            var input = Fixtures.Grid(4);
            for (int i = 0; i < input.Positions.Length; ++i) { var p = input.Positions[i]; input.Positions[i] = new Vector3(7, p.x, p.y); }
            var certificate = Certify(input, Corners(4)); Assert.IsTrue(certificate.Passed, certificate.Reason);
        }
        [Test] public void ReversedUniformSourceOrientationIsPreserved() {
            var input = Fixtures.Grid(2); var proposal = Corners(2);
            for (int i = 0; i < input.Indices.Length; i += 3) (input.Indices[i + 1], input.Indices[i + 2]) = (input.Indices[i + 2], input.Indices[i + 1]);
            for (int i = 0; i < proposal.Length; i += 3) (proposal[i + 1], proposal[i + 2]) = (proposal[i + 2], proposal[i + 1]);
            var certificate = Certify(input, proposal); Assert.IsTrue(certificate.Passed, certificate.Reason);
        }
        [Test] public void VertexOrderAndFaceOrderDoNotChangeProof() {
            var input = Fixtures.Grid(4); int size = input.Positions.Length;
            input.Positions = input.Positions.Reverse().ToArray(); input.Indices = input.Indices.Select(v => size - 1 - v).ToArray();
            var proposal = Corners(4).Select(v => size - 1 - v).ToArray();
            proposal = new[] {proposal[4],proposal[5],proposal[3],proposal[1],proposal[2],proposal[0]};
            var certificate = Certify(input, proposal); Assert.IsTrue(certificate.Passed, certificate.Reason);
        }
        [Test] public void StaleProofCannotAuthorizeEqualOrDifferentRequest() {
            var input = Fixtures.Grid(2); var request = Request(input, Corners(2));
            var certificate = new StructureProxyPlanarReplacementCertifier(Planar.PayloadScope.CapturedGeometryProvenanceAndMaterial).Certify(request, default);
            Assert.IsTrue(certificate.BoundAndPassed(request));
            Assert.IsFalse(certificate.BoundAndPassed(new Guarded.ReplacementRequest(request.Inventory, request.Component, Corners(2))));
            Assert.IsFalse(certificate.BoundAndPassed(Request(input, Corners(2))));
        }
        [Test] public void MutableCallerArraysCannotChangeCaptureOrProposal() {
            var input = Fixtures.Grid(2); var indices = Corners(2); var request = Request(input, indices);
            input.Positions[0] = new Vector3(100,100,100); input.Indices[0] = 8; input.FaceMaterials[0] = 99; indices[0] = 8;
            var certificate = new StructureProxyPlanarReplacementCertifier(Planar.PayloadScope.CapturedGeometryProvenanceAndMaterial).Certify(request, default);
            Assert.IsTrue(certificate.Passed, certificate.Reason); Assert.AreEqual(0, request.GlobalIndices[0]);
        }
        [Test] public void WorkAndFaceBudgetsRejectWithoutPartialProof() {
            var request = Request(Fixtures.Grid(10), Corners(10));
            Assert.IsFalse(new StructureProxyPlanarReplacementCertifier(Planar.PayloadScope.CapturedGeometryProvenanceAndMaterial, maximumWork: 20).Certify(request, default).Passed);
            Assert.IsFalse(new StructureProxyPlanarReplacementCertifier(Planar.PayloadScope.CapturedGeometryProvenanceAndMaterial, maximumFaces: 100).Certify(request, default).Passed);
        }
        [Test] public void CancellationPropagatesWithoutCertificate() {
            var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => new StructureProxyPlanarReplacementCertifier(Planar.PayloadScope.CapturedGeometryProvenanceAndMaterial).Certify(Request(Fixtures.Grid(2), Corners(2)), cancellation.Token));
        }
        [Test] public void MissingUvAndAuthoredNormalPayloadCannotBeCertified() {
            var request = Request(Fixtures.Grid(2), Corners(2));
            foreach (var scope in new[] {Planar.PayloadScope.UvInterpolation, Planar.PayloadScope.AuthoredCornerNormals, Planar.PayloadScope.CompleteRenderMesh}) {
                var proof = new Planar(scope).Certify(request, default); Assert.IsFalse(proof.Passed); StringAssert.Contains("absent", proof.Reason);
            }
        }
        [Test] public void MixedAndUnknownMaterialDomainsReject() {
            var input = Fixtures.Grid(2); input.FaceMaterials[1] = 1;
            Assert.IsFalse(Certify(input, Corners(2)).Passed);
            input.FaceMaterials = null; Assert.IsFalse(Certify(input, Corners(2)).Passed);
        }
        [Test] public void NonplanarTetraReductionFailsClosed() {
            var certificate = Certify(Fixtures.Tetra(), new[] {0,2,1}); Assert.IsFalse(certificate.Passed);
        }
        [Test] public void ZeroAreaProposalTriangleRejects() {
            var certificate = Certify(Fixtures.Grid(2), Corners(2).Concat(new[] {0,1,2}).ToArray()); Assert.IsFalse(certificate.Passed);
        }
        [Test] public void ProposalOutsideComponentVertexOwnershipRejects() {
            var grid = Fixtures.Grid(2); grid.Positions = grid.Positions.Concat(new[] {new Vector3(0,0,0)}).ToArray();
            Assert.IsFalse(Certify(grid, new[] {9,2,8, 9,8,6}).Passed);
        }
        static Guarded.ComponentResult Result(Source.Inventory inventory, int component, int[] indices, bool raw = false) {
            var domain = inventory.Components[component];
            return new Guarded.ComponentResult(domain, raw ? StructureProxyCoverageLedger.Disposition.RawComponentFallback : StructureProxyCoverageLedger.Disposition.NativeReplacement,
                "Fixture must be independently re-proved.", "", 0,0,0,false,indices,
                Enumerable.Repeat(-1,indices.Length/3).ToArray(),new List<Guarded.Attempt>());
        }
        static int[] Raw(Source.Inventory inventory, int component) => inventory.Components[component].Faces.SelectMany(f => new[] {
            inventory.Source.Vertex(f*3),inventory.Source.Vertex(f*3+1),inventory.Source.Vertex(f*3+2)}).ToArray();
        [Test] public void AssemblyReprovesChangedSupportWithCrossingRawNeighbour() {
            var grid = Fixtures.Grid(2);
            var neighbour = Fixtures.Make(new[] {new Vector3(.5f,.5f,-1),new Vector3(.5f,.5f,1),new Vector3(1.5f,.5f,0)},new[] {0,1,2});
            var input = Fixtures.Combine(grid,neighbour); var inventory = Source.Build(input,200000);
            Assert.AreEqual(2,inventory.Components.Count);
            var request = new Guarded.AssemblyRequest(inventory,new List<Guarded.ComponentResult> {Result(inventory,0,Corners(2)),Result(inventory,1,Raw(inventory,1),true)});
            var proof = new Planar(Planar.PayloadScope.CapturedGeometryProvenanceAndMaterial).Certify(request,default);
            Assert.IsTrue(proof.BoundAndPassed(request),proof.Reason);
            Assert.IsFalse(proof.BoundAndPassed(new Guarded.AssemblyRequest(inventory,request.Components.ToList())));
            StringAssert.Contains("loci",proof.Reason);
        }
        [Test] public void AssemblyRejectsDuplicateMissingAndForeignDomains() {
            var grid = Fixtures.Grid(2); var second = Fixtures.Grid(2);
            for(int i=0;i<second.Positions.Length;++i) second.Positions[i].x+=10;
            var inventory=Source.Build(Fixtures.Combine(grid,second),200000);
            var certifier=new Planar(Planar.PayloadScope.CapturedGeometryProvenanceAndMaterial);
            var repeated=Result(inventory,0,Corners(2));
            var duplicate=new Guarded.AssemblyRequest(inventory,new List<Guarded.ComponentResult>{repeated,repeated});
            Assert.IsFalse(certifier.Certify(duplicate,default).BoundAndPassed(duplicate));
            var missing=new Guarded.AssemblyRequest(inventory,new List<Guarded.ComponentResult>{repeated});
            Assert.IsFalse(certifier.Certify(missing,default).BoundAndPassed(missing));
            var foreign=Source.Build(grid,200000);
            var local=new Guarded.ReplacementRequest(inventory,foreign.Components[0],Corners(2));
            Assert.IsFalse(certifier.Certify(local,default).Passed);
        }
        [Test] public void AssemblyDoesNotTrustLocalDispositionOrProofClaims() {
            var inventory=Source.Build(Hole(),200000);
            var request=new Guarded.AssemblyRequest(inventory,new List<Guarded.ComponentResult>{Result(inventory,0,Corners(4))});
            var certifier=new Planar(Planar.PayloadScope.CapturedGeometryProvenanceAndMaterial);
            Assert.IsFalse(certifier.Certify(request,default).BoundAndPassed(request));
            var validRaw=new Guarded.AssemblyRequest(inventory,new List<Guarded.ComponentResult>{Result(inventory,0,Raw(inventory,0),true)});
            Assert.IsTrue(certifier.Certify(validRaw,default).BoundAndPassed(validRaw));
            var invalidRaw=new Guarded.AssemblyRequest(inventory,new List<Guarded.ComponentResult>{Result(inventory,0,HoleProposal(),true)});
            Assert.IsFalse(certifier.Certify(invalidRaw,default).BoundAndPassed(invalidRaw));
        }
        static Source.Inventory InventoryWith(Source.Inventory original, List<Source.Component> components, int[] faceComponents = null) =>
            new Source.Inventory(original.Source,components,faceComponents??original.FaceComponents.ToArray(),original.PositionSlots.ToArray(),original.RequiredLocks.ToArray(),original.AssemblyCount);
        static bool AssemblyPasses(Source.Inventory inventory) {
            var request=new Guarded.AssemblyRequest(inventory,Enumerable.Range(0,inventory.Components.Count).Select(c=>Result(inventory,c,Raw(inventory,c),true)).ToList());
            return new Planar(Planar.PayloadScope.CapturedGeometryProvenanceAndMaterial).Certify(request,default).BoundAndPassed(request);
        }
        [Test] public void ConstructorAliasesCannotMutateIssuedSourceBoundProof() {
            var original=Source.Build(Fixtures.Grid(2),200000);var faces=original.Components[0].Faces.ToList();
            var component=new Source.Component(original.Source,faces);var components=new List<Source.Component>{component};
            var faceComponents=original.FaceComponents.ToArray();var slots=original.PositionSlots.ToArray();var locks=original.RequiredLocks.ToArray();
            var inventory=new Source.Inventory(original.Source,components,faceComponents,slots,locks,1);
            var request=new Guarded.ReplacementRequest(inventory,component,Corners(2));var certifier=new Planar(Planar.PayloadScope.CapturedGeometryProvenanceAndMaterial);
            var certificate=certifier.Certify(request,default);Assert.IsTrue(certificate.Passed,certificate.Reason);
            faces.Clear();components.Clear();Array.Fill(faceComponents,999);Array.Fill(slots,999);Array.Fill(locks,(byte)1);
            Assert.AreEqual(8,component.Faces.Count);Assert.AreEqual(1,inventory.Components.Count);Assert.AreEqual(0,inventory.FaceComponents[0]);
            Assert.AreEqual(0,inventory.RequiredLocks[0]);Assert.IsTrue(certificate.BoundAndPassed(request));
            Assert.IsTrue(certifier.Certify(request,default).Passed);Assert.IsTrue(AssemblyPasses(inventory));
        }
        [Test] public void AssemblyRejectsInventoryThatOmitsSourceDomainEntirely() {
            var second=Fixtures.Grid(2);for(int i=0;i<second.Positions.Length;++i)second.Positions[i].x+=10;
            var original=Source.Build(Fixtures.Combine(Fixtures.Grid(2),second),200000);
            Assert.AreEqual(2,original.Components.Count);
            var omitted=InventoryWith(original,new List<Source.Component>{original.Components[0]});
            Assert.IsFalse(AssemblyPasses(omitted));
            Assert.IsTrue(AssemblyPasses(original));
        }
        [Test] public void AssemblyRejectsDuplicatedSourceFacePartitionAndWrongOwnership() {
            var input=Fixtures.Grid(2);var original=Source.Build(input,200000);
            var first=new Source.Component(original.Source,new List<int>{0,1});
            var second=new Source.Component(original.Source,new List<int>{1,2,3,4,5,6,7});
            var repeated=InventoryWith(original,new List<Source.Component>{first,second},new[]{0,0,1,1,1,1,1,1});
            Assert.IsFalse(AssemblyPasses(repeated));
            input.FaceOwners=Enumerable.Repeat(1,8).ToArray();var foreign=Source.Build(input,200000);
            var wrongOwner=InventoryWith(original,foreign.Components.ToList());Assert.IsFalse(AssemblyPasses(wrongOwner));
            var wrongMembership=InventoryWith(original,original.Components.ToList(),Enumerable.Repeat(1,8).ToArray());
            Assert.IsFalse(AssemblyPasses(wrongMembership));
        }
        [Test] public void AssemblyBudgetsAndUnavailableAttributeScopeFailClosed() {
            var inventory=Source.Build(Fixtures.Grid(2),200000);
            var request=new Guarded.AssemblyRequest(inventory,new List<Guarded.ComponentResult>{Result(inventory,0,Corners(2))});
            Assert.IsFalse(new Planar(Planar.PayloadScope.CapturedGeometryProvenanceAndMaterial,maximumAssemblyFaces:1).Certify(request,default).BoundAndPassed(request));
            Assert.IsFalse(new Planar(Planar.PayloadScope.CapturedGeometryProvenanceAndMaterial,maximumWork:2).Certify(request,default).BoundAndPassed(request));
            Assert.IsFalse(new Planar(Planar.PayloadScope.CompleteRenderMesh).Certify(request,default).BoundAndPassed(request));
            var cancelled=new CancellationTokenSource();cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(()=>new Planar(Planar.PayloadScope.CapturedGeometryProvenanceAndMaterial).Certify(request,cancelled.Token));
        }
        [Test] public void RequiredVertexContactStarsCannotBeRetriangulatedAway() {
            var neighbour=Fixtures.Make(new[] {Vector3.zero,new Vector3(-1,0,1),new Vector3(0,-1,1)},new[] {0,1,2});
            var inventory=Source.Build(Fixtures.Combine(Fixtures.Grid(2),neighbour),200000);
            Assert.AreEqual(2,inventory.Components.Count);
            var request=new Guarded.ReplacementRequest(inventory,inventory.Components[0],Corners(2));
            var proof=new Planar(Planar.PayloadScope.CapturedGeometryProvenanceAndMaterial).Certify(request,default);
            Assert.IsFalse(proof.Passed);StringAssert.Contains("contact",proof.Reason);
        }
        [Test] public void NativePlanarReductionPassesFinalAssemblyWithBoundaryRetained() {
            var input = Fixtures.Grid(10); var certifier = new StructureProxyPlanarReplacementCertifier(Planar.PayloadScope.CapturedGeometryProvenanceAndMaterial);
            var result = Guarded.Build(input, new Guarded.Settings(.01f, .1f), certifier: certifier, assemblyCertifier: certifier);
            Assert.Less(result.GlobalIndices.Count, input.Indices.Length, string.Join("; ", result.Components.Select(c => c.Reason)));
            Assert.IsTrue(result.Components.All(c => c.Disposition == StructureProxyCoverageLedger.Disposition.NativeReplacement));
            Assert.AreEqual(200, result.Ledger.SourceFaces.Count); Assert.AreEqual(200, result.SourceGeometryDonor.FaceCount);
        }
        [Test] public void MissingAssemblyAuthorityRestoresNativePlanarReductionToRaw() {
            var input = Fixtures.Grid(10);
            var result = Guarded.Build(input, new Guarded.Settings(.01f, .1f), certifier: new StructureProxyPlanarReplacementCertifier(Planar.PayloadScope.CapturedGeometryProvenanceAndMaterial));
            CollectionAssert.AreEqual(input.Indices, result.GlobalIndices); Assert.AreEqual(StructureProxyCoverageLedger.Disposition.RawComponentFallback, result.Components[0].Disposition);
        }
    }
}




