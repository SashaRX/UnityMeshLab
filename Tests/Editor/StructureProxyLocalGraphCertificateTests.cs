using System;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using Graph = SashaRX.UnityMeshLab.StructureProxyLocalGraphCertificate;
using F = SashaRX.UnityMeshLab.StructureProxyLocalGraphCertificate.Float3;
using R = SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;

namespace SashaRX.UnityMeshLab.Tests
{
    public partial class StructureProxyLocalGraphCertificateTests
    {
        static readonly F U = new F(1, 0, 0), V = new F(0, 1, 0);
        static readonly int[] Fan = { 0, 1, 4, 1, 2, 4, 2, 3, 4, 3, 0, 4 };
        static readonly int[] Flat = { 0, 1, 2, 0, 2, 3 };
        static F[] Tent(float h = .125f) => new[] { new F(0, 0, 0), new F(1, 0, 0), new F(1, 1, 0), new F(0, 1, 0), new F(.5f, .5f, h) };
        static Graph.Request Request(F[] points = null, int[] old = null, int[] proposal = null, float allowed = .125f,
            F? u = null, F? v = null, int sign = 1, Graph.Capability capability = Graph.Capability.LocalOpenSheetGeometryOnly) =>
            new Graph.Request(points ?? Tent(), old ?? Fan, proposal ?? Flat, u ?? U, v ?? V, sign, allowed, "immutable source capture", "detached local proposal", capability);
        static Graph.Certificate Pass(Graph.Request request)
        {
            var result = Graph.Certify(request); Assert.That(result.Accepted, Is.True, result.Reason);
            Assert.That(result.AppliesTo(request), Is.True); Assert.That(result.MaximumSquaredDistance <= result.AllowedSquaredDistance, Is.True); return result;
        }
        static void Reject(Graph.Request request, string reason)
        {
            var result = Graph.Certify(request); Assert.That(result.Accepted, Is.False);
            StringAssert.Contains(reason, result.Reason); Assert.That(result.AppliesTo(request), Is.False);
        }
        [Test] public void NonzeroTentRetessellationHasExactContinuousBound()
        {
            var result = Pass(Request()); Assert.That(result.MaximumSquaredDistance, Is.EqualTo(R.FromFloat(.125f) * R.FromFloat(.125f)));
            Assert.That(result.MaximumSquaredDistance.Sign, Is.GreaterThan(0)); Assert.That(result.CommonCells, Is.GreaterThan(0));
        }
        [Test] public void BelowBoundRejectsDespiteIdenticalPolygon() => Reject(Request(allowed: .124f), "exceeds policy");
        [Test] public void BothDirectionsUseSameNonzeroBound()
        { var a = Pass(Request()); var b = Pass(Request(old: Flat, proposal: Fan)); Assert.That(a.MaximumSquaredDistance, Is.EqualTo(b.MaximumSquaredDistance)); }
        [Test] public void ExactPlanarDifferentDiagonalIsZero()
        { var r = Pass(Request(Tent(0), Flat, new[] { 0, 1, 3, 1, 2, 3 }, 0)); Assert.That(r.MaximumSquaredDistance.IsZero, Is.True); }
        [Test] public void DifferentTriangulationsRequireInteriorCommonSubdivisionVertices()
        {
            // Nonplanar quadrilateral. The two diagonals meet away from all input vertices;
            // every input vertex has zero displacement, but their crossing has 1/2 displacement.
            var p = new[] { new F(0,0,0), new F(1,0,0), new F(1,1,1), new F(0,1,0) };
            var r = Pass(Request(p, Flat, new[] {0,1,3,1,2,3}, .5f)); Assert.That(r.MaximumSquaredDistance, Is.EqualTo(R.FromFloat(.25f)));
            Reject(Request(p, Flat, new[] {0,1,3,1,2,3}, .49f), "exceeds policy");
        }
        [Test] public void EqualAreaShiftedFootprintRejects()
        {
            var p = Tent(0).Concat(new[] { new F(2,0,0),new F(3,0,0),new F(3,1,0),new F(2,1,0) }).ToArray();
            Reject(Request(p, Flat, new[] {5,6,7,5,7,8}, 10), "finite footprint");
        }
        [Test] public void OneUlpBoundaryExpansionIsNotHiddenByAreaTolerance()
        {
            var p=Tent(0).Concat(new[]{new F(Bits(0x3f800001),0,0),new F(Bits(0x3f800001),1,0)}).ToArray();
            Reject(Request(p,Flat,new[]{0,5,6,0,6,3},1),"finite footprint");
        }
        static Graph.Request Ring(bool fill)
        {
            var p = new[] {new F(0,0,0),new F(3,0,0),new F(3,3,0),new F(0,3,0),new F(1,1,0),new F(2,1,0),new F(2,2,0),new F(1,2,0)};
            int[] ring = {0,1,5,0,5,4,1,2,6,1,6,5,2,3,7,2,7,6,3,0,4,3,4,7};
            return Request(p, ring, fill ? Flat : ring, 0);
        }
        [Test] public void HoleFillRejects() => Reject(Ring(true), "finite footprint");
        [Test] public void HoleAndEveryBoundaryCanRemainIntact() => Pass(Ring(false));
        [Test] public void FlippedProposalRejects() => Reject(Request(proposal: new[] {0,2,1,0,3,2}), "flipped winding");
        [Test] public void FlippedSourceRejects() => Reject(Request(old: new[] {0,2,1,0,3,2}), "flipped winding");
        [Test] public void ExplicitNegativeOrientationWorks()
        {
            int[] Flip(int[] a) { var copy = (int[])a.Clone(); for(int i=0;i<a.Length;i+=3) { copy[i+1]=a[i+2];copy[i+2]=a[i+1]; } return copy; }
            Pass(Request(old: Flip(Fan), proposal: Flip(Flat), sign: -1));
        }
        [Test] public void DuplicateProjectedSheetRejects() => Reject(Request(old: Flat.Concat(Flat).ToArray()), "self-overlap");
        [Test] public void ParallelLayersCannotBeOneGraph()
        {
            var p = Tent(0).Concat(new[] {new F(0,0,.1f),new F(1,0,.1f),new F(1,1,.1f),new F(0,1,.1f)}).ToArray();
            Reject(Request(p, Flat.Concat(new[]{5,6,7,5,7,8}).ToArray()), "self-overlap");
            Reject(Request(p, Flat.Concat(new[]{5,7,6,5,8,7}).ToArray()), "flipped winding");
        }
        [Test] public void FoldingProjectionRejects()
        { var p=Tent(); p[4]=new F(2,.5f,.125f); Reject(Request(p), "folded graph"); }
        [Test] public void ZeroAreaVerticalFaceRejects()
        { var p=new[]{new F(0,0,0),new F(1,0,0),new F(0,0,1)}; Reject(Request(p,new[]{0,1,2},new[]{0,1,2}), "Degenerate projection"); }
        [Test] public void SharedEdgeCrackIsNotSingleValued()
        {
            var p = new[]{new F(0,0,0),new F(1,0,0),new F(0,1,0),new F(1,0,.1f),new F(1,1,.1f),new F(0,1,.1f)};
            int[] faces={0,1,2,3,4,5}; Reject(Request(p,faces,faces),"Multivalued graph");
        }
        [Test] public void PointTouchCrackIsNotSingleValued()
        {
            var p = new[]{new F(0,0,0),new F(1,0,0),new F(0,1,0),new F(1,0,.1f),new F(2,0,.1f),new F(1,1,.1f)};
            int[] faces={0,1,2,3,4,5}; Reject(Request(p,faces,faces),"Multivalued graph");
        }
        [Test] public void BoundaryTouchAtSameHeightWorks()
        {
            var p = new[]{new F(0,0,0),new F(1,0,0),new F(0,1,0),new F(2,0,0),new F(1,1,0)};
            int[] faces={0,1,2,1,3,4}; Pass(Request(p,faces,faces,0));
        }
        [Test] public void NonconformingTJunctionFailsClosed()
        {
            var p = new[]{new F(0,0,0),new F(2,0,0),new F(0,2,0),new F(1,1,0),new F(2,2,0)};
            int[] faces={0,1,2,3,1,4}; Reject(Request(p,faces,faces),"nonconforming");
        }
        [Test] public void BoundaryHeightChangeRejectsEvenWithinBudget()
        {
            var p=Tent(0).Concat(new[]{new F(0,0,.1f),new F(1,0,.1f),new F(1,1,.1f),new F(0,1,.1f)}).ToArray();
            Reject(Request(p,Flat,new[]{5,6,7,5,7,8},1),"boundary moved");
        }
        [Test] public void NonUnitNonOrthogonalProjectionMetricIsExact()
        {
            var r=Pass(Request(u:new F(2,0,0),v:new F(1,3,0))); Assert.That(r.MaximumSquaredDistance,Is.EqualTo(R.FromFloat(.015625f)));
        }
        [Test] public void ObliqueAxisUsesEuclideanMetricNotHeightOnly()
        {
            var p=Tent();p[4]=new F(.5f,.375f,.125f);
            // u=(1,0,0), v=(0,1,1), axis=(0,-1,1), |axis|^2=2.
            var r=Pass(Request(p,allowed:.18f,v:new F(0,1,1)));
            Assert.That(r.MaximumSquaredDistance,Is.EqualTo(R.FromFloat(.03125f)));
            Reject(Request(p,allowed:.15f,v:new F(0,1,1)),"exceeds policy");
        }
        [Test] public void IrrationalDistanceThresholdUsesExactSquaredComparison()
        {
            var p=Tent();p[4]=new F(.5f,.375f,.125f);
            // sqrt(1/32) lies strictly between these adjacent float32 values.
            float below=.17677669f,above=.17677671f;R squared=R.FromFloat(.03125f);
            Assert.That(R.FromFloat(below)*R.FromFloat(below)<squared,Is.True);
            Assert.That(R.FromFloat(above)*R.FromFloat(above)>squared,Is.True);
            Reject(Request(p,allowed:below,v:new F(0,1,1)),"exceeds policy");
            Pass(Request(p,allowed:above,v:new F(0,1,1)));
        }
        [Test] public void DegenerateAxesReject()
        { Reject(Request(u:new F(0,0,0)),"Degenerate projection axes");Reject(Request(v:new F(2,0,0)),"Degenerate projection axes"); }
        static float Bits(uint bits)=>BitConverter.ToSingle(BitConverter.GetBytes(bits),0);
        [Test] public void OneUlpExtremumAndOneUlpBudgetAreNotRoundedAway()
        {
            float above=Bits(0x3e000001); var r=Pass(Request(Tent(above),allowed:above));
            Assert.That(r.MaximumSquaredDistance,Is.EqualTo(R.FromFloat(above)*R.FromFloat(above)));
            Reject(Request(Tent(above),allowed:.125f),"exceeds policy");
            Reject(Request(allowed:Bits(0x3dffffff)),"exceeds policy");
        }
        [Test] public void SmallestSubnormalDisplacementDoesNotUnderflow()
        {
            float tiny=Bits(1);var r=Pass(Request(Tent(tiny),allowed:tiny)); Assert.That(r.MaximumSquaredDistance.Sign,Is.EqualTo(1));
            Reject(Request(Tent(tiny),allowed:0),"exceeds policy");
        }
        [Test] public void ExtremeFiniteFloat32CoordinatesAreExact()
        {
            float large=float.MaxValue, small=Bits(1);
            var p=new[]{new F(-large,-large,0),new F(large,-large,0),new F(large,large,0),new F(-large,large,0),new F(0,0,small)};
            var r=Pass(Request(p,allowed:small)); Assert.That(r.MaximumSquaredDistance,Is.EqualTo(R.FromFloat(small)*R.FromFloat(small)));
        }
        [Test] public void ExtremeFloat32ProjectionScaleDoesNotUseFloatingOverflow()
        { Pass(Request(u:new F(float.MaxValue,0,0),v:new F(0,float.MaxValue,0))); Pass(Request(u:new F(Bits(1),0,0),v:new F(0,Bits(1),0))); }
        [Test] public void NonFiniteInputsAndPoliciesReject()
        {
            var p=Tent();p[4]=new F(.5f,.5f,float.NaN);Reject(Request(p),"Nonfinite");
            Reject(Request(allowed:float.PositiveInfinity),"Nonfinite");Reject(Request(u:new F(float.NaN,0,0)),"Nonfinite");Reject(Request(allowed:-1),"Negative");
        }
        [Test] public void ExplicitGeometryCapabilityCannotBecomeSolidOrRenderClaim()
        { Reject(Request(capability:Graph.Capability.SolidThickness),"Only local");Reject(Request(capability:Graph.Capability.CompleteRenderMesh),"Only local"); }
        [Test] public void CaptureCannotBeMutatedByCaller()
        {
            var p=Tent();var old=(int[])Fan.Clone();var proposal=(int[])Flat.Clone();var request=Request(p,old,proposal);
            p[4]=new F(0,0,100);old[0]=999;proposal[0]=999;
            var r=Pass(request);Assert.That(r.MaximumSquaredDistance,Is.EqualTo(R.FromFloat(.015625f)));
        }
        [Test] public void EquivalentOrStaleRequestCannotReuseCertificate()
        {
            var request=Request();var result=Pass(request);Assert.That(result.AppliesTo(Request()),Is.False);
            Assert.That(result.AppliesTo(Request(allowed:1)),Is.False);Assert.That(result.AppliesTo(null),Is.False);
        }
        [Test] public void CertificateCannotBeMintedThroughInternalConstructor()
        {
            var request=Request();var forged=new Graph.Certificate(new object(),request,true,"forged",R.Zero,R.Zero,0,0);
            Assert.That(forged.Accepted,Is.False);Assert.That(forged.AppliesTo(request),Is.False);Assert.That(forged.GrantedCapability,Is.Null);
        }
        [Test] public void InvalidIndicesAndOrientationReject()
        { Reject(Request(proposal:new[]{0,1,99}),"outside immutable");Reject(Request(sign:0),"Orientation"); }
        [Test] public void CancellationCannotReturnAcceptedCertificate()
        { using(var cts=new CancellationTokenSource()){cts.Cancel();Assert.Throws<OperationCanceledException>(()=>Graph.Certify(Request(),token:cts.Token));} }
        [Test] public void ZeroAndMidProofWorkLimitsFailClosed()
        {
            var request=Request();int needed=Graph.Certify(request).WorkUsed;
            foreach(int limit in new[]{0,10,100,needed-1}) {var result=Graph.Certify(request,limit);Assert.That(result.Accepted,Is.False);StringAssert.Contains("work budget",result.Reason);}
            Assert.That(Graph.Certify(request,needed).Accepted,Is.True);
            Assert.Throws<ArgumentOutOfRangeException>(()=>Graph.Certify(Request(),-1));
        }
        [Test] public void InvalidAndOversizedCapturesRejectBeforeCopy()
        {
            Assert.Throws<ArgumentException>(()=>Request(new F[4097]));Assert.Throws<ArgumentException>(()=>Request(old:new int[1539]));
            Assert.Throws<ArgumentException>(()=>Request(proposal:new[]{0,1}));Assert.That(Graph.Certify(null).Accepted,Is.False);
        }
    }
}
