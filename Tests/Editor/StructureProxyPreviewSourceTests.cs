using System;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using S = SashaRX.UnityMeshLab.StructureProxyPreviewSource;
using D = SashaRX.UnityMeshLab.StructureProxyOpenSheetGeometryDiagnostic;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyPreviewSourceTests
    {
        [Test] public void LargeFiniteCoordinatesRejectBeforeUnsafePreviewFraming()
        {
            foreach (float coordinate in new[] { 1e20f, -1e20f, float.MaxValue })
                Assert.Throws<ArgumentException>(() => StructureProxyPreviewSource.Capture(
                    new[] { new Vector3(coordinate, 0, 0), Vector3.zero, Vector3.up },
                    new[] { new[] { 0, 1, 2 } }, "large-coordinate-fixture", true));
        }
        static Vector3[] Tent() => new[] {new Vector3(0,0,0),new Vector3(1,0,0),new Vector3(1,1,0),new Vector3(0,1,0),new Vector3(.5f,.5f,.125f)};
        static int[] Faces() => new[] {0,1,4,1,2,4,2,3,4,3,0,4};
        static S.Catalog Capture() => S.Capture(Tent(),new[]{Faces()},"asset:mesh-guid:123",true);

        [Test] public void DefaultCapturePolicyIsDisabled()
        {Assert.Throws<InvalidOperationException>(()=>S.Capture(Tent(),new[]{Faces()},"source"));}
        [Test] public void SingleDomainMapsEveryOriginalFaceAndPreservesIdentity()
        {
            var c=Capture(); Assert.That(c.Domains.Length,Is.EqualTo(1));
            Assert.That(c.Domains[0].FaceOrdinals,Is.EqualTo(new[]{0,1,2,3}));
            Assert.That(c.Domains[0].OriginalVertexCount,Is.EqualTo(5));
            var donor=c.FrozenSource.CreateOriginalDonorCopy();
            Assert.That(donor.structureOwners[0].SourceMeshId,Is.EqualTo(c.SourceIdentity));
            Assert.That(donor.structureOwners[0].GeometrySignature,Is.EqualTo(c.GeometrySignature));
            Assert.That(donor.sourceTriangleIds,Is.EqualTo(new[]{0,1,2,3}));
            Assert.That(donor.faceLocalTriangleIds,Is.EqualTo(new[]{0,1,2,3}));
        }
        [Test] public void ExactSeamedEdgesConnectWithoutChangingOriginalArrays()
        {
            var p=Tent(); var faces=Faces(); var points=faces.Select(i=>p[i]).ToArray();
            var c=S.Capture(points,new[]{Enumerable.Range(0,12).ToArray()},"seamed",true);
            Assert.That(c.Domains.Length,Is.EqualTo(1));Assert.That(c.Domains[0].OriginalVertexCount,Is.EqualTo(12));
            Assert.That(c.Positions,Is.EqualTo(points));Assert.That(c.Indices,Is.EqualTo(Enumerable.Range(0,12)));
            var result=D.Generate(c.BindDomain(0,.25f,2,true));
            Assert.That(result.HasGeometry,Is.True,result.Reason);Assert.That(result.Indices.Length,Is.EqualTo(6));
        }
        [Test] public void SubmeshesAreNeverMergedAndFlattenedProvenanceIsStable()
        {
            var c=S.Capture(Tent(),new[]{new[]{0,1,4},Array.Empty<int>(),new[]{1,2,4,2,3,4,3,0,4}},"partitioned",true);
            Assert.That(c.Domains.Length,Is.EqualTo(2));Assert.That(c.Domains[1].Submesh,Is.EqualTo(2));
            Assert.That(c.Domains[1].FaceOrdinals,Is.EqualTo(new[]{1,2,3}));
            Assert.That(c.FrozenSource.CreateOriginalDonorCopy().faceMaterials,Is.EqualTo(new[]{0,2,2,2}));
        }
        [Test] public void DisconnectedComponentsRemainExplicitAndCoverAllFaces()
        {
            var p=Tent().Concat(Tent().Select(v=>new Vector3(v.x+10,v.y,v.z))).ToArray();
            var f=Faces().Concat(Faces().Select(i=>i+5)).ToArray();var c=S.Capture(p,new[]{f},"two",true);
            Assert.That(c.Domains.Length,Is.EqualTo(2));Assert.That(c.Domains[1].Component,Is.EqualTo(1));
            Assert.That(c.Domains.SelectMany(d=>d.FaceOrdinals),Is.EqualTo(Enumerable.Range(0,8)));
        }
        [Test] public void VertexOnlyContactDoesNotJoinComponents()
        {
            var c=S.Capture(new[]{new Vector3(0,0,0),new Vector3(1,0,0),new Vector3(0,1,0),new Vector3(-1,0,0),new Vector3(0,-1,0)},
                new[]{new[]{0,1,2,0,3,4}},"vertex-contact",true);
            Assert.That(c.Domains.Length,Is.EqualTo(2));
        }
        [Test] public void NearCoordinatesNeverWeld()
        {
            var c=S.Capture(new[]{new Vector3(0,0,0),new Vector3(1,0,0),new Vector3(0,1,0),new Vector3(.000001f,0,0),new Vector3(1.000001f,0,0),new Vector3(0,-1,0)},
                new[]{new[]{0,1,2,3,4,5}},"near",true);
            Assert.That(c.Domains.Length,Is.EqualTo(2));
        }
        [Test] public void SignedZeroBitsRemainDistinct()
        {
            float minusZero=BitConverter.Int32BitsToSingle(unchecked((int)0x80000000));
            var c=S.Capture(new[]{new Vector3(0,0,0),new Vector3(1,0,0),new Vector3(0,1,0),new Vector3(minusZero,0,0),new Vector3(1,minusZero,0),new Vector3(0,-1,0)},
                new[]{new[]{0,1,2,3,4,5}},"signed-zero",true);
            Assert.That(c.Domains.Length,Is.EqualTo(2));
            Assert.That(BitConverter.SingleToInt32Bits(c.Positions[3].x),Is.EqualTo(unchecked((int)0x80000000)));
        }
        [Test] public void InputAndReturnedArraysCannotMutateCatalogOrFrozenDonor()
        {
            var p=Tent();var f=Faces();var c=S.Capture(p,new[]{f},"frozen",true);
            p[0]=new Vector3(99,99,99);f[0]=99;c.Positions[0]=p[0];c.Indices[0]=99;c.Domains[0].FaceOrdinals[0]=99;
            var list=c.Domains;list[0]=null;var copy=c.FrozenSource.CreateOriginalDonorCopy();copy.positions[0]=p[0];
            Assert.That(c.Positions[0],Is.EqualTo(new Vector3(0,0,0)));Assert.That(c.Indices[0],Is.Zero);
            Assert.That(c.Domains[0].FaceOrdinals[0],Is.Zero);Assert.That(c.FrozenSource.CreateOriginalDonorCopy().positions[0],Is.EqualTo(new Vector3(0,0,0)));
        }
        [Test] public void SourcePreviewIsCompactButRetainsOriginalCornerGeometry()
        {
            var c=Capture();c.DomainGeometry(0,out var p,out var f);
            Assert.That(f.Length,Is.EqualTo(12));Assert.That(p.Length,Is.EqualTo(5));
            for(int i=0;i<f.Length;++i)Assert.That(p[f[i]],Is.EqualTo(c.Positions[c.Indices[i]]));
            p[0]=new Vector3(99,99,99);Assert.That(c.Positions[0],Is.EqualTo(new Vector3(0,0,0)));
            Assert.Throws<ArgumentOutOfRangeException>(()=>c.DomainGeometry(-1,out _,out _));
        }
        [Test] public void BindingRequiresDeclarationAndUsesSelectedSubmesh()
        {
            var c=S.Capture(Tent(),new[]{Array.Empty<int>(),Faces()},"submesh",true);
            Assert.Throws<InvalidOperationException>(()=>c.BindDomain(0,.25f,2,false));
            var q=c.BindDomain(0,.25f,2,true);Assert.That(q.Material,Is.EqualTo(1));Assert.That(q.Owner,Is.Zero);
            Assert.That(q.Source,Is.SameAs(c.FrozenSource));Assert.That(D.Generate(q).HasGeometry,Is.True);
        }
        [Test] public void MalformedOrEmptyIndicesRejectWithoutPartialCatalog()
        {
            foreach(var s in new[]{new[]{new[]{0,1}},new[]{new[]{0,1,99}},new[]{new[]{0,-1,2}},new[]{Array.Empty<int>()},new int[][]{null}})
                Assert.Throws<ArgumentException>(()=>S.Capture(Tent(),s,"invalid",true));
        }
        [Test] public void NonfiniteCoordinatesAndMissingIdentityReject()
        {
            foreach(float bad in new[]{float.NaN,float.PositiveInfinity,float.NegativeInfinity}) {
                var p=Tent();p[0]=new Vector3(bad,0,0);Assert.Throws<ArgumentException>(()=>S.Capture(p,new[]{Faces()},"bad",true));
            }
            Assert.Throws<ArgumentException>(()=>S.Capture(Tent(),new[]{Faces()}," ",true));
        }
        [Test] public void DegenerateAndNonmanifoldFacesAreNotSilentlyDropped()
        {
            var c=S.Capture(Tent(),new[]{new[]{0,1,4,0,1,4,0,1,4,0,0,0}},"invalid-topology",true);
            Assert.That(c.TriangleCount,Is.EqualTo(4));Assert.That(c.Domains.Sum(d=>d.TriangleCount),Is.EqualTo(4));
            foreach(var d in c.Domains) Assert.That(d.IsWithinLimits,Is.True);
            var r=D.Generate(c.BindDomain(0,.25f,1,true));Assert.That(r.HasGeometry,Is.False);
        }
        [Test] public void OversizedComponentIsListedButCannotBindPartialSubset()
        {
            var f=Enumerable.Range(0,S.MaximumDomainTriangles+1).SelectMany(_=>new[]{0,1,2}).ToArray();
            var c=S.Capture(Tent(),new[]{f},"oversize",true);
            Assert.That(c.Domains.Length,Is.EqualTo(1));Assert.That(c.Domains[0].TriangleCount,Is.EqualTo(S.MaximumDomainTriangles+1));
            Assert.That(c.Domains[0].IsWithinLimits,Is.False);Assert.Throws<InvalidOperationException>(()=>c.BindDomain(0,.25f,1,true));
        }
        [Test] public void GlobalCaptureLimitsRejectBeforeAnalysis()
        {
            Assert.Throws<ArgumentException>(()=>S.Capture(new Vector3[S.MaximumVertices+1],new[]{Faces()},"large",true));
            Assert.Throws<ArgumentException>(()=>S.Capture(Tent(),new int[S.MaximumSubmeshes+1][],"large",true));
            Assert.Throws<ArgumentException>(()=>S.Capture(Tent(),new[]{new int[S.MaximumTriangles*3+3]},"large",true));
        }
        [Test] public void CancellationNeverReturnsPartialCatalog()
        {
            Assert.Throws<OperationCanceledException>(()=>S.Capture(Tent(),new[]{Faces()},"cancel",true,new CancellationToken(true)));
            var p=new Vector3[100000];using(var c=new CancellationTokenSource()) {
                c.Cancel();Assert.Throws<OperationCanceledException>(()=>S.Capture(p,new[]{new[]{0,1,2}},"cancel",true,c.Token));
            }
        }
        [Test] public void FingerprintAndOrderingAreDeterministicAndBindPartition()
        {
            var a=Capture();var b=Capture();Assert.That(a.GeometrySignature,Is.EqualTo(b.GeometrySignature));
            var divided=S.Capture(Tent(),new[]{Faces().Take(6).ToArray(),Faces().Skip(6).ToArray()},"asset:mesh-guid:123",true);
            Assert.That(divided.GeometrySignature,Is.Not.EqualTo(a.GeometrySignature));
            Assert.That(a.Domains.SelectMany(d=>d.FaceOrdinals),Is.EqualTo(b.Domains.SelectMany(d=>d.FaceOrdinals)));
        }
        [Test] public void GeometryOnlyPayloadNeverInventsMaterialOrTextureData()
        {
            var d=Capture().FrozenSource.CreateOriginalDonorCopy();
            Assert.That(d.materials,Is.Null);Assert.That(d.uv,Is.Null);Assert.That(d.normals,Is.Null);Assert.That(d.lightmaps,Is.Null);
            Assert.That(d.warnings.Single(),Does.Contain("omits UVs").And.Contain("not authored sheet identity"));
        }
    }
}

