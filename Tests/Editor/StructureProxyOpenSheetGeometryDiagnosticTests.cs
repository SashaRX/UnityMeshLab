using NUnit.Framework;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using S = SashaRX.UnityMeshLab.StructureProxyOpenSheetGeometryDiagnostic;
using C = SashaRX.UnityMeshLab.StructureProxyExactCoordinateCapture;
using A = SashaRX.UnityMeshLab.StructureProxyExactCoordinateCaptureAdapter;
namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyOpenSheetGeometryDiagnosticTests
    {
        internal static RemeshSource Tent()
        {
            var p=new[]{new Vector3(0,0,0),new Vector3(1,0,0),new Vector3(1,1,0),new Vector3(0,1,0),new Vector3(.5f,.5f,.125f)};
            var corners=new[]{0,1,4,1,2,4,2,3,4,3,0,4};
            var image=new RemeshSource.Image {pixels=new[]{new Color32(12,34,56,78)},width=1,height=1,srgb=true};
            return new RemeshSource {
                positions=corners.Select(i=>p[i]).ToArray(),indices=Enumerable.Range(0,12).ToArray(),vertexRenderer=new int[12],
                normals=Enumerable.Range(0,12).Select(i=>new Vector3(i,1,-i)).ToArray(),tangents=Enumerable.Range(0,12).Select(i=>new Vector4(i,2,3,1)).ToArray(),
                uv=Enumerable.Range(0,12).Select(i=>new Vector2(i,.1f*i)).ToArray(),uv2=Enumerable.Range(0,12).Select(i=>new Vector2(i,.2f*i)).ToArray(),
                colors=Enumerable.Range(0,12).Select(i=>new Color(i,.2f,.3f,.4f)).ToArray(),hasColors=true,
                sourceTriangleIds=new[]{100,101,102,103},sourceTriangleCount=104,faceLocalTriangleIds=new[]{0,1,2,3},faceMaterials=new int[4],faceLightmaps=new int[4],
                materials=new[]{new RemeshSource.Surface {color=new RemeshSource.Map {image=image,scale=Vector2.one},tint=Color.white}},
                lightmaps=new[]{new RemeshBeauty.Lightmap {pixels=new[]{new Color(1,2,3,4)},width=1,height=1}},
                rendererToSpace=new[]{Matrix4x4.identity},rendererLayer=new[]{9},groundNormal=Vector3.up,diagonal=2,warnings=new[]{"original donor"},
                structureOwners=new[]{new StructureProxySourceOwner {NodeId=0,SourceMeshId="analytic:seamed-tent",GeometrySignature="fixed-source-bits",LocalToCapture=Matrix4x4.identity,LocalBounds=new Bounds(Vector3.zero,Vector3.one)}},
                structureNodes=new[]{new StructureProxySourceNode {ParentId=-1,SiblingIndex=0,RelativePath="owner"}}
            };
        }
        internal static S.Request Request(RemeshSource donor=null,S.OptIn mode=S.OptIn.GeometryOnly,C.Policy policy=C.Policy.GeometryOnlyExactCoordinates)
        {return new S.Request(new A.FrozenSource(donor??Tent(),1000000),new[]{0,1,2,3},0,0,"explicit analytic tent",policy,.25f,2,mode);}
        internal static string Hash(RemeshSource source)
        {
            using(var stream=new MemoryStream())using(var writer=new BinaryWriter(stream,Encoding.UTF8,true)) {
                Write(writer,source);writer.Flush();using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(stream.ToArray()));
            }
        }
        static void Write(BinaryWriter writer,object value)
        {
            if(value==null){writer.Write("null");return;}var type=value.GetType();writer.Write(type.FullName);
            if(value is string s){writer.Write(s);return;}if(value is float f){writer.Write(f);return;}if(value is double d){writer.Write(d);return;}
            if(value is Task t){writer.Write(t.IsCompleted);writer.Write(t.IsFaulted);return;}
            if(type.IsPrimitive||type.IsEnum){writer.Write(Convert.ToString(value,System.Globalization.CultureInfo.InvariantCulture));return;}
            if(value is Array array){writer.Write(array.Length);foreach(var item in array)Write(writer,item);return;}
            if(value is UnityEngine.Object)throw new InvalidOperationException("Synthetic donor has no external Unity objects.");
            foreach(var field in type.GetFields(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance).OrderBy(f=>f.Name)){writer.Write(field.Name);Write(writer,field.GetValue(value));}
        }
        [Test] public void EnabledServiceGeneratesAndBindsFreshCaptureAndTrace()
        {
            var request=Request();var r=S.Generate(request);
            Assert.That(r.HasGeometry,Is.True,r.Reason);Assert.That(r.Indices.Length,Is.EqualTo(6));Assert.That(r.Positions.Length,Is.EqualTo(5));
            Assert.That(r.Capture.AppliesTo(request.Source),Is.True);Assert.That(r.Capture.Geometry.AppliesTo(r.Capture.Binding),Is.True);
            Assert.That(r.Proposal.AppliesTo(r.ProposalBinding),Is.True);Assert.That(r.Certificate.AppliesTo(r.Trace),Is.True);
            Assert.That(r.Trace.SourceHash,Is.EqualTo(r.Capture.Geometry.CanonicalHash));Assert.That(r.Certificate.PropagatedBound.ToDouble(),Is.EqualTo(.125));
            Assert.That(r.Capture.Geometry.OriginalVertexIds.Length,Is.EqualTo(12));Assert.That(r.Capture.Geometry.SourceFaceIds,Is.EqualTo(new[]{100,101,102,103}));
        }
        [Test] public void DisabledServicePreservesOriginalDonorAndPublishesNothing()
        {var source=Tent();string original=Hash(source);var r=S.Generate(Request(source,S.OptIn.Disabled));Assert.That(r.Outcome,Is.EqualTo(S.Status.Disabled));Assert.That(r.Capture,Is.Null);Assert.That(r.Proposal,Is.Null);Assert.That(r.Positions,Is.Empty);Assert.That(r.Indices,Is.Empty);Assert.That(r.WorkUsed,Is.Zero);Assert.That(Hash(r.CreateOriginalDonorCopy()),Is.EqualTo(original));}
        [Test] public void OriginalDonorAllChannelsRemainIndependentAndExact()
        {var source=Tent();string before=Hash(source);var q=Request(source);source.positions[0]=new Vector3(9,9,9);source.materials[0].color.image.pixels[0]=new Color32();var r=S.Generate(q);Assert.That(r.HasGeometry,Is.True,r.Reason);Assert.That(Hash(r.CreateOriginalDonorCopy()),Is.EqualTo(before));var copy=r.CreateOriginalDonorCopy();copy.uv[0]=new Vector2(9,9);copy.lightmaps[0].pixels[0]=Color.black;copy.materials[0].color.image.pixels[0]=new Color32();Assert.That(Hash(r.CreateOriginalDonorCopy()),Is.EqualTo(before));Assert.That(r.CreateOriginalDonorCopy().positions.Length,Is.EqualTo(12));Assert.That(r.CreateOriginalDonorCopy().indices.Length,Is.EqualTo(12));}
        [Test] public void RequestSelectionAndReturnedGeometryAreImmutableCopies()
        {var frozen=new A.FrozenSource(Tent(),1000000);var ids=new[]{0,1,2,3};var q=new S.Request(frozen,ids,0,0,"sheet",C.Policy.GeometryOnlyExactCoordinates,.25f,2,S.OptIn.GeometryOnly);ids[0]=99;q.SourceFaceOrdinals[1]=99;var r=S.Generate(q);Assert.That(r.HasGeometry,Is.True,r.Reason);r.Indices[0]=99;r.Positions[0]=default;Assert.That(r.Indices.Contains(99),Is.False);Assert.That(q.SourceFaceOrdinals,Is.EqualTo(new[]{0,1,2,3}));}
        [Test] public void UnsupportedTopologyReturnsOriginalDonorWithoutGeometry()
        {var donor=Tent();donor.positions[3]=new Vector3(3,3,0);string original=Hash(donor);var r=S.Generate(Request(donor));Assert.That(r.Outcome,Is.EqualTo(S.Status.RawFallback));Assert.That(r.HasGeometry,Is.False);Assert.That(r.Positions,Is.Empty);Assert.That(r.Trace,Is.Null);Assert.That(Hash(r.CreateOriginalDonorCopy()),Is.EqualTo(original));}
        [Test] public void MissingOrMismatchedCapturePolicyFallsBack()
        {var r=S.Generate(Request(policy:C.Policy.PreserveIndexedVertices));Assert.That(r.HasGeometry,Is.False);Assert.That(r.Reason,Does.Contain("Explicit"));Assert.That(r.Proposal,Is.Null);var q=new S.Request(null,new[]{0},0,0,"sheet",C.Policy.GeometryOnlyExactCoordinates,.1f,1,S.OptIn.GeometryOnly);Assert.That(S.Generate(q).Outcome,Is.EqualTo(S.Status.RawFallback));}
        [Test] public void ReorderedSelectionAndWrongOwnerFallBack()
        {var frozen=new A.FrozenSource(Tent(),1000000);foreach(var q in new[]{new S.Request(frozen,new[]{1,0,2,3},0,0,"sheet",C.Policy.GeometryOnlyExactCoordinates,.25f,2,S.OptIn.GeometryOnly),new S.Request(frozen,new[]{0,1,2,3},1,0,"sheet",C.Policy.GeometryOnlyExactCoordinates,.25f,2,S.OptIn.GeometryOnly)}){var r=S.Generate(q);Assert.That(r.HasGeometry,Is.False);Assert.That(r.Proposal,Is.Null);}}
        [Test] public void ZeroCaptureAndGenerationBudgetsReturnRaw()
        {var q=Request();foreach(var r in new[]{S.Generate(q,maximumCaptureWork:0),S.Generate(q,maximumGenerationWork:0),S.Generate(q,maximumAttempts:0),S.Generate(q,maximumSteps:0)}){Assert.That(r.Outcome,Is.EqualTo(S.Status.RawFallback));Assert.That(r.HasGeometry,Is.False);Assert.That(r.Trace,Is.Null);Assert.That(r.CreateOriginalDonorCopy().indices.Length,Is.EqualTo(12));}}
        [Test] public void TooSmallDistanceReturnsRawNotTriangleTargetOverride()
        {var frozen=new A.FrozenSource(Tent(),1000000);var r=S.Generate(new S.Request(frozen,new[]{0,1,2,3},0,0,"tent",C.Policy.GeometryOnlyExactCoordinates,.01f,2,S.OptIn.GeometryOnly));Assert.That(r.HasGeometry,Is.False);Assert.That(r.CreateOriginalDonorCopy().indices.Length,Is.EqualTo(12));}
        [Test] public void CancellationThrowsWithoutPublishingGeometry()
        {Assert.Throws<OperationCanceledException>(()=>S.Generate(Request(),token:new CancellationToken(true)));}
        [Test] public void MidflightServiceCancellationDoesNotReturnPartialTarget()
        {
            var donor=Tent();var points=new System.Collections.Generic.List<Vector3>();
            for(int y=0;y<10;++y)for(int x=0;x<10;++x)points.AddRange(new[]{new Vector3(x,y,0),new Vector3(x+1,y,0),new Vector3(x+1,y+1,0),new Vector3(x,y,0),new Vector3(x+1,y+1,0),new Vector3(x,y+1,0)});
            donor.positions=points.ToArray();donor.indices=Enumerable.Range(0,points.Count).ToArray();donor.vertexRenderer=new int[points.Count];
            donor.normals=null;donor.tangents=null;donor.uv=null;donor.uv2=null;donor.colors=null;donor.hasColors=false;
            donor.sourceTriangleCount=200;donor.sourceTriangleIds=Enumerable.Range(0,200).ToArray();donor.faceLocalTriangleIds=Enumerable.Range(0,200).ToArray();donor.faceMaterials=new int[200];donor.faceLightmaps=new int[200];
            var q=new S.Request(new A.FrozenSource(donor,1000000),Enumerable.Range(0,200).ToArray(),0,0,"cancel grid",C.Policy.GeometryOnlyExactCoordinates,.25f,2,S.OptIn.GeometryOnly);
            using(var cancellation=new CancellationTokenSource()){cancellation.CancelAfter(10);Assert.Throws<OperationCanceledException>(()=>S.Generate(q,token:cancellation.Token));}
        }
        [Test] public void ResultCannotBindToAnotherRequestOrFrozenSource()
        {var q=Request();var r=S.Generate(q);var other=Request();Assert.That(r.AppliesTo(q),Is.True);Assert.That(r.AppliesTo(other),Is.False);Assert.That(r.Capture.AppliesTo(other.Source),Is.False);var forged=new S.Result(new object(),other,S.Status.CertifiedGeometryOnly,"forged",0,r.Capture,r.ProposalBinding,r.Proposal);Assert.That(forged.HasGeometry,Is.False);Assert.That(forged.AppliesTo(other),Is.False);Assert.That(forged.Trace,Is.Null);}
        [Test] public void ServiceAcceptsInputsOnlyAndNeverInjectedAcceptedResults()
        {var constructors=typeof(S.Request).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic);foreach(var constructor in constructors)foreach(var parameter in constructor.GetParameters())Assert.That(parameter.ParameterType.Name,Is.Not.EqualTo("Result"));Assert.That(typeof(S).GetMethods(BindingFlags.Static|BindingFlags.NonPublic).Single(m=>m.Name=="Generate").GetParameters().Any(p=>p.ParameterType.Name=="Result"),Is.False);}
        [Test] public void GeometryWarningsDoNotGrantRenderOrThicknessAcceptance()
        {var r=S.Generate(Request());Assert.That(r.HasGeometry,Is.True,r.Reason);Assert.That(r.MayReplaceRenderMesh,Is.False);Assert.That(r.Warning,Does.Contain("fine-fold").And.Contain("thickness").And.Contain("NOT certified").And.Contain("automatic mesh replacement"));}
        [Test] public void SeparateEnabledRunsAreDeterministicAndBoundToTheirOwnTrace()
        {var q=Request();var a=S.Generate(q);var b=S.Generate(q);Assert.That(a.Trace.TargetHash,Is.EqualTo(b.Trace.TargetHash));Assert.That(a.Certificate.AppliesTo(b.Trace),Is.False);Assert.That(a.Indices,Is.EqualTo(b.Indices));}
        [Test] public void DefaultDisabledDoesNoCaptureOrGenerationWork()
        {
            var request=new S.Request(null,null,-1,-1,null,C.Policy.PreserveIndexedVertices,0,1);
            var result=S.Generate(request);
            Assert.That(result.Outcome,Is.EqualTo(S.Status.Disabled),result.Reason);
            Assert.That(result.WorkUsed,Is.Zero);
        }
    }
}
