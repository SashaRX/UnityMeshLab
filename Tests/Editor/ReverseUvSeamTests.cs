using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using Unity.Collections;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    public sealed class ReverseUvSeamTests
    {
        static float BoundaryTolerance() => float.TryParse(Environment.GetEnvironmentVariable("MESHLAB_TRANSFER_BOUNDARY_TEXELS"),
            System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var value)?value:UvTransferTolerance.BoundaryTexels;

        readonly List<Mesh> owned = new List<Mesh>();
        [TearDown] public void Cleanup() { foreach (var mesh in owned) if (mesh) Object.DestroyImmediate(mesh); owned.Clear(); }

        Mesh Quad(float x = 0, float z = 0, float size = 1)
        {
            var mesh = new Mesh { name = "SeamQuad" }; owned.Add(mesh);
            mesh.vertices = new[] { new Vector3(x, 0, z), new Vector3(x + size, 0, z), new Vector3(x + size, size, z), new Vector3(x, size, z) };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
            mesh.uv2 = mesh.uv.Select(p => p * .5f + Vector2.one * .25f).ToArray();
            mesh.normals = Enumerable.Repeat(Vector3.forward, 4).ToArray();
            mesh.tangents = Enumerable.Repeat(new Vector4(1, 0, 0, -1), 4).ToArray();
            return mesh;
        }

        Mesh Donor()
        {
            var source = Quad(); var uv = source.uv2;
            var split = ReverseUvMesh.Copy(source, source.triangles, new[] { uv[0], uv[1], uv[2],
                uv[0] + Vector2.right * .5f, uv[2] + Vector2.right * .5f, uv[3] + Vector2.right * .5f });
            owned.Add(split); split.uv2 = split.uv2.Select(p => p * .6f).ToArray(); return split;
        }

        static ReverseUvTransfer.Level Level(int lod, params Mesh[] meshes) => new ReverseUvTransfer.Level {
            lod = lod, inputs = meshes.Select(m => new ReverseUvTransfer.Input { mesh = m, key = m.name }).ToArray() };

        static double Area(Mesh mesh, Func<int, bool> include = null)
        {
            var p = mesh.vertices; var indices = mesh.triangles; double area = 0;
            for (int t = 0; t < indices.Length; t += 3)
                if (include == null || include(t / 3)) area += Vector3.Cross(p[indices[t + 1]] - p[indices[t]], p[indices[t + 2]] - p[indices[t]]).magnitude * .5;
            return area;
        }

        static byte[] Snapshot(Mesh source)
        {
            var readable=MeshAccess.Readable(source,out bool owns);
            try { return TransferMeshSnapshot.Capture(readable); }
            finally { if(owns) Object.DestroyImmediate(readable); }
        }

        [TestCase(false)] [TestCase(true)]
        public void NearlyCoincidentDonorRimsKeepTheValidSplit(bool overlap)
        {
            var donor=new Mesh {name="Donor rims two float steps apart",vertices=new[] {Vector3.zero,new Vector3(.5f,0,0),new Vector3(.5f,1,0),Vector3.up,
                new Vector3(.50000012f,0,0),Vector3.right,new Vector3(1,1,0),new Vector3(.50000012f,1,0)},
                triangles=new[] {0,1,2,0,2,3,4,5,6,4,6,7},
                uv2=new[] {new Vector2(.1f,.1f),new Vector2(.25f,.1f),new Vector2(.25f,.4f),new Vector2(.1f,.4f),
                    new Vector2(.6f,.1f),new Vector2(.75f,.1f),new Vector2(.75f,.4f),new Vector2(.6f,.4f)}};
            owned.Add(donor);var target=Quad();var before=TransferMeshSnapshot.Capture(target);
            using var result=ReverseUvTransfer.Build(new[] {Level(1,donor),Level(0,target)},
                new ReverseUvTransfer.Options {boundaryToleranceTexels=BoundaryTolerance(),seedResolution=128,preserveProjectedOverlap=overlap}).GetAwaiter().GetResult();
            var report=result.report.nodes[1];
            Assert.Greater(report.splitSourceFaces,0);
            Assert.AreEqual(0,report.newFaces);
            Assert.IsNull(result.report.refinementRefusal);
            Assert.AreEqual(Area(target),Area(result.meshes[1][0]),1e-6);
            var quality=TransferUvQuality.Measure(result.meshes[1][0],result.meshes[1][0].uv2,Vector2.one,Matrix4x4.identity);
            Assert.Less(quality.worstAnisotropy,1.01);Assert.AreEqual(0,quality.degenerateFaces);Assert.AreEqual(0,quality.overlapPairs);
            CollectionAssert.AreEqual(before,TransferMeshSnapshot.Capture(target));
        }

        [Test]
        public void ForwardProjectionDoesNotCountFallbackVerticesAsInherited()
        {
            var source=Quad();var target=Quad();var before=Snapshot(target);
            var report=ReverseUvTransfer.DescribeForwardProjection(target,source,new[] {0,-1,0,-1});
            Assert.AreEqual(4,report.verticesTotal);
            Assert.AreEqual(2,report.verticesTransferred);
            CollectionAssert.AreEqual(new[] {0,-1,0,-1},report.vertexToSourceShell);
            CollectionAssert.AreEqual(before,Snapshot(target));
        }

        [UnityTest]
        public IEnumerator ForwardProjectionIsDescribedOnAWorkerAsInTheCall()
        {
            var source=Quad();var target=Quad(.1f);var sources=new[] {0,0,-1,0};
            var expected=ReverseUvTransfer.DescribeForwardProjection(target,source,sources);
            var task=ReverseUvTransfer.DescribeForwardProjectionAsync(target,source,sources,true);
            while(!task.IsCompleted) yield return null;
            var actual=task.GetAwaiter().GetResult();
            Assert.AreEqual((4,3,1),(actual.verticesTotal,actual.verticesTransferred,actual.shellsMatched));
            CollectionAssert.AreEqual(expected.uv2,actual.uv2);
            CollectionAssert.AreEqual(expected.targetShellCentroids,actual.targetShellCentroids);
            CollectionAssert.AreEqual(expected.targetShellMatchDistSqr,actual.targetShellMatchDistSqr);
            CollectionAssert.AreEqual(expected.targetShellStatus,actual.targetShellStatus);
            CollectionAssert.AreEqual(expected.faceToTargetShell,actual.faceToTargetShell);
            CollectionAssert.AreEqual(expected.vertexToSourceShell,actual.vertexToSourceShell);
        }

        [Test]
        public void RaisingCapacityDoesNotRefuseRepresentableSeamsInTheWorkingAtlas()
        {
            var donor=new Mesh {name="Narrow donor rim",vertices=new[] {Vector3.zero,new Vector3(.0001f,0,0),
                new Vector3(.0001f,1,0),Vector3.up,new Vector3(.0001f,0,0),Vector3.right,
                new Vector3(1,1,0),new Vector3(.0001f,1,0)},triangles=new[] {0,1,2,0,2,3,4,5,6,4,6,7},
                uv2=new[] {new Vector2(.1f,.1f),new Vector2(.10003f,.1f),new Vector2(.10003f,.4f),new Vector2(.1f,.4f),
                    new Vector2(.6f,.1f),new Vector2(.89997f,.1f),new Vector2(.89997f,.4f),new Vector2(.6f,.4f)}};
            owned.Add(donor);var target=Quad();var before=Snapshot(target);
            Mesh previous=null;
            foreach(int capacity in new[] {256,4096}) {
                using var result=ReverseUvTransfer.Build(new[] {Level(1,donor),Level(0,target)},
                    new ReverseUvTransfer.Options {seedResolution=128,maxAtlasSize=capacity}).GetAwaiter().GetResult();
                Assert.Greater(result.report.splitSourceFaces,0);
                Assert.AreEqual(1,Area(result.meshes[1][0]),1e-6);
                var quality=TransferUvQuality.Measure(result.meshes[1][0],result.meshes[1][0].uv2,Vector2.one,Matrix4x4.identity);
                Assert.AreEqual(0,quality.invalidFaces+quality.degenerateFaces+quality.overlapPairs);
                if(previous) {
                    CollectionAssert.AreEqual(previous.triangles,result.meshes[1][0].triangles);
                    CollectionAssert.AreEqual(previous.uv2,result.meshes[1][0].uv2);
                }
                previous=Object.Instantiate(result.meshes[1][0]);owned.Add(previous);
            }
            CollectionAssert.AreEqual(before,Snapshot(target));
        }

        [TestCase(false)] [TestCase(true)]
        public void CrossingFacesInheritBothChartsAndKeepSurfaceAndAttributes(bool overlap)
        {
            var donor = Donor(); var target = Quad(); target.triangles = new[] { 0, 1, 3, 1, 2, 3 };
            var before = TransferMeshSnapshot.Capture(target);
            using var result = ReverseUvTransfer.Build(new[] { Level(1, donor), Level(0, target) },
                new ReverseUvTransfer.Options { seedResolution = 128, preserveProjectedOverlap = overlap }).GetAwaiter().GetResult();
            var mesh = result.meshes[1][0]; var report = result.report.nodes[1];
            Assert.Greater(report.faces.Length, 2); Assert.AreEqual(0, report.newFaces);
            Assert.AreEqual(Area(target), Area(mesh), 1e-6); Assert.AreEqual(2, report.splitSourceFaces);
            Assert.AreEqual(2, report.faces.Select(f => f.chart).Distinct().Count());
            Assert.AreEqual(2, report.faces.Select(f => f.group).Distinct().Count());
            Assert.IsTrue(result.report.edges.Any(e => e.lod == 0 && e.reason == "chart-seam"));
            for (int v = 0; v < mesh.vertexCount; ++v)
            {
                Assert.Less(Vector2.Distance(new Vector2(mesh.vertices[v].x, mesh.vertices[v].y), mesh.uv[v]), 1e-6);
                Assert.AreEqual(-1, mesh.tangents[v].w); Assert.AreEqual(Vector3.forward, mesh.normals[v]);
            }
            var quality = TransferUvQuality.Measure(mesh, mesh.uv2, Vector2.one, Matrix4x4.identity);
            Assert.IsTrue(quality.overlapScanComplete); Assert.AreEqual(0, quality.overlapPairs); Assert.AreEqual(0, quality.degenerateFaces);
            Assert.Less(quality.worstAnisotropy, 1.001);
            CollectionAssert.AreEqual(before, TransferMeshSnapshot.Capture(target));
            CollectionAssert.AreEquivalent(new[] { 0, 1 }, report.sourceFaces.Distinct());
        }

        [TestCase(false)] [TestCase(true)]
        public void FinalFillRunsAfterDonorSeamSelection(bool overlap)
        {
            var donor=Donor();var target=Quad();target.triangles=new[] {0,1,3,1,2,3};
            var levels=new[] {Level(1,donor),Level(0,target)};
            using var baseline=ReverseUvTransfer.Build(levels,new ReverseUvTransfer.Options {
                seedResolution=128,preserveProjectedOverlap=overlap}).GetAwaiter().GetResult();
            using var packed=ReverseUvTransfer.Build(levels,new ReverseUvTransfer.Options {
                seedResolution=128,preserveProjectedOverlap=overlap,repackFinalAtlas=true,fillFinalAtlas=true}).GetAwaiter().GetResult();
            Assert.AreEqual(2,packed.report.splitSourceFaces);
            Assert.AreEqual(baseline.report.splitSourceFaces,packed.report.splitSourceFaces);
            Assert.IsNull(packed.report.refinementRefusal);
            Assert.AreEqual("shared-chart-families",packed.report.finalPacking,packed.report.finalPackingRefusal);
            Assert.GreaterOrEqual(packed.report.texelsPerUnit,baseline.report.texelsPerUnit);
            Assert.AreEqual(Area(target),Area(packed.meshes[1][0]),1e-6);
            Assert.DoesNotThrow(()=>ReverseUvAudit.Write(packed,levels));
        }

        [TestCase(false)] [TestCase(true)]
        public void NewSmallIslandUsesSeedVacancyWithoutGrowingOrMovingInheritedUv(bool overlap)
        {
            var seed = Quad(); var matching = Quad(); var detail = Quad(3, size: .1f);
            using var result = ReverseUvTransfer.Build(new[] { Level(1, seed), Level(0, matching, detail) },
                new ReverseUvTransfer.Options { seedResolution = 128, preserveProjectedOverlap = overlap }).GetAwaiter().GetResult();
            Assert.AreEqual(128, result.report.atlasSize);
            CollectionAssert.AreEqual(seed.uv2, result.meshes[0][0].uv2);
            CollectionAssert.AreEqual(matching.uv2, result.meshes[1][0].uv2);
            var uv = result.meshes[1][1].uv2;
            Assert.IsTrue(uv.All(p => p.x < .25f || p.y < .25f || p.x > .75f || p.y > .75f));
            Assert.AreEqual(64, result.report.texelsPerUnit, .001);
        }

        [TestCase(false)] [TestCase(true)]
        public void CrossingRaisedDetailPreservesOnlyExplicitOverlapLayers(bool overlap)
        {
            var donor = Donor(); var parent = Quad(); parent.triangles = new[] { 0, 1, 3, 1, 2, 3 };
            var detail = Quad(.25f, .02f, .5f); detail.triangles = parent.triangles;
            using var result = ReverseUvTransfer.Build(new[] { Level(1, donor), Level(0, parent, detail) },
                new ReverseUvTransfer.Options { seedResolution = 128, preserveProjectedOverlap = overlap }).GetAwaiter().GetResult();
            var node = result.report.nodes[2];
            Assert.AreEqual(overlap, node.faces.All(f => f.inherited && f.intentionalOverlap && f.layer == 1));
            Assert.AreEqual(overlap, result.report.overlaps.Count > 0);
            Assert.AreEqual(Area(detail), Area(result.meshes[1][1]), 1e-6);
        }

        [Test]
        public void RefinedMetricAuditsThePublishedFloat32Positions()
        {
            var source=new Mesh {vertices=new[] {
                new Vector3(.5111950635910034f,1.0575240850448608f,-3.877652406692505f),
                new Vector3(-.39329954981803894f,1.1646249294281006f,-3.877653121948242f),
                new Vector3(.39330077171325684f,1.1646249294281006f,-3.877653121948242f)},
                triangles=new[] {0,1,2}};owned.Add(source);
            var bary=new[] {Vector3.right,new Vector3(.9999999403953552f,5.211720832676292e-8f,0),
                new Vector3(.9999997019767761f,0,3.231721734664461e-7f)};
            var before=Snapshot(source);
            var output=ReverseUvRefinedMesh.Copy(source,new[] {0},bary,new[] {Vector2.zero,Vector2.right,Vector2.up});owned.Add(output);
            var positions=output.vertices;
            Assert.IsTrue(MeshGeometry.HasArea(positions[0],positions[1],positions[2]));
            var surface=new ReverseUvTransfer.Surface {input=new ReverseUvTransfer.Input {toWorld=Matrix4x4.identity},
                sourcePositions=source.vertices,sourceIndices=source.triangles,sourceFaces=new[] {0},
                faces=new[] {new ReverseUvTransfer.Face()},sourceBarycentrics=bary};
            ReverseUvTransfer.RefreshMetricFrames(surface);
            var expected=TransferUvQuality.WorldFrame(positions[0],positions[1],positions[2],Matrix4x4.identity);
            Assert.Greater(surface.metricFrames[0].y,0,"The validator must not collapse a triangle that Copy publishes intact.");
            Assert.AreEqual(expected.length,surface.metricFrames[0].length,1e-20);
            Assert.AreEqual(expected.x,surface.metricFrames[0].x,1e-20);
            Assert.AreEqual(expected.y,surface.metricFrames[0].y,1e-20);
            CollectionAssert.AreEqual(before,Snapshot(source));
        }

        [Test]
        public void RefinedCopyNormalizesNewShadingFramesAndPreservesOriginalCorners()
        {
            var source=Quad();
            source.normals=new[] {Vector3.forward,Vector3.up,Vector3.forward,Vector3.forward};
            source.tangents=new[] {new Vector4(1,0,1,1),new Vector4(0,1,1,-1),new Vector4(1,0,0,1),new Vector4(1,0,0,1)};
            var before=TransferMeshSnapshot.Capture(source);
            var bary=new[] {Vector3.right,new Vector3(.5f,.5f,0),Vector3.forward,new Vector3(.5f,.5f,0),Vector3.up,Vector3.forward};
            var output=ReverseUvRefinedMesh.Copy(source,new[] {0,0},bary,bary.Select(p=>new Vector2(p.y,p.z)).ToArray());owned.Add(output);
            int midpoint=Array.FindIndex(output.vertices,p=>p==new Vector3(.5f,0,0));
            var normal=output.normals[midpoint];Vector3 tangent=output.tangents[midpoint];
            Assert.AreEqual(1,normal.magnitude,1e-6);Assert.AreEqual(1,tangent.magnitude,1e-6);
            Assert.AreEqual(0,Vector3.Dot(normal,tangent),1e-6);Assert.AreEqual(1,output.tangents[midpoint].w);
            int original=Array.FindIndex(output.vertices,p=>p==Vector3.zero);
            Assert.AreEqual(source.normals[0],output.normals[original]);Assert.AreEqual(source.tangents[0],output.tangents[original]);
            CollectionAssert.AreEqual(before,TransferMeshSnapshot.Capture(source));
        }

        [Test]
        public void RefinedCopyInterpolatesSkinBlendShapesAndKeepsEmptyMaterialSlots()
        {
            var source = Quad(); source.subMeshCount = 3;
            source.SetTriangles(new[] { 0, 1, 2 }, 0); source.SetTriangles(Array.Empty<int>(), 1); source.SetTriangles(new[] { 0, 2, 3 }, 2);
            source.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };
            using (var counts = new NativeArray<byte>(new byte[] { 1, 1, 1, 1 }, Allocator.Temp))
            using (var weights = new NativeArray<BoneWeight1>(new[] { new BoneWeight1 { boneIndex = 0, weight = 1 },
                new BoneWeight1 { boneIndex = 1, weight = 1 }, new BoneWeight1 { boneIndex = 0, weight = 1 },
                new BoneWeight1 { boneIndex = 0, weight = 1 } }, Allocator.Temp)) source.SetBoneWeights(counts, weights);
            source.AddBlendShapeFrame("Offset", 100, source.vertices, new Vector3[4], new Vector3[4]);
            var before = TransferMeshSnapshot.Capture(source);
            var bary = new[] { Vector3.right, new Vector3(.5f,.5f,0), Vector3.forward,
                new Vector3(.5f,.5f,0), Vector3.up, Vector3.forward, Vector3.right, Vector3.up, Vector3.forward };
            var output = ReverseUvRefinedMesh.Copy(source, new[] { 0, 0, 1 }, bary,
                bary.Select(p => new Vector2(p.y,p.z)).ToArray()); owned.Add(output);
            Assert.AreEqual(3, output.subMeshCount); Assert.AreEqual(0, output.GetTriangles(1).Length);
            Assert.AreEqual(Area(source), Area(output), 1e-6);
            int midpoint = Array.FindIndex(output.vertices, p => p == new Vector3(.5f,0,0)); Assert.GreaterOrEqual(midpoint,0);
            using var outputCounts = output.GetBonesPerVertex(); using var outputWeights = output.GetAllBoneWeights();
            int offset = 0; for (int i = 0; i < midpoint; ++i) offset += outputCounts[i];
            Assert.AreEqual(2, outputCounts[midpoint]); Assert.AreEqual(.5f, outputWeights[offset].weight);
            Assert.AreEqual(.5f, outputWeights[offset+1].weight);
            var deltas = new Vector3[output.vertexCount];
            output.GetBlendShapeFrameVertices(0, 0, deltas, new Vector3[deltas.Length], new Vector3[deltas.Length]);
            Assert.AreEqual(new Vector3(.5f,0,0), deltas[midpoint]);
            CollectionAssert.AreEqual(before, TransferMeshSnapshot.Capture(source));
        }

        [TestCase(2)] [TestCase(4)]
        public void RefinedCopyKeepsPackedUvAndColourFormatsAndInterpolatesExtraComponents(int dimensions)
        {
            var source = new Mesh(); owned.Add(source);
            source.SetVertexBufferParams(3, new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
                new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float16, dimensions),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord3, VertexAttributeFormat.Float32, 1));
            int stride = source.GetVertexBufferStride(0); var bytes = new byte[stride * 3];
            var positions = new[] { Vector3.zero, Vector3.right, Vector3.up };
            for (int v = 0; v < 3; ++v)
            {
                for (int c = 0; c < 3; ++c) Buffer.BlockCopy(BitConverter.GetBytes(positions[v][c]), 0, bytes, v * stride + c * 4, 4);
                int colour = source.GetVertexAttributeOffset(VertexAttribute.Color);
                for (int c = 0; c < 4; ++c) bytes[v * stride + colour + c] = (byte)(v * 50 + c);
                int uv = source.GetVertexAttributeOffset(VertexAttribute.TexCoord0);
                for (int c = 0; c < dimensions; ++c) Buffer.BlockCopy(BitConverter.GetBytes(Mathf.FloatToHalf(v + c * .125f)), 0, bytes, v * stride + uv + c * 2, 2);
                int extra = source.GetVertexAttributeOffset(VertexAttribute.TexCoord3);
                Buffer.BlockCopy(BitConverter.GetBytes(v * 2f), 0, bytes, v * stride + extra, 4);
            }
            source.SetVertexBufferData(bytes,0,0,bytes.Length); source.triangles = new[] {0,1,2};
            var bary = new[] {Vector3.right,new Vector3(.5f,.5f,0),Vector3.forward,new Vector3(.5f,.5f,0),Vector3.up,Vector3.forward};
            var output = ReverseUvRefinedMesh.Copy(source,new[] {0,0},bary,bary.Select(p=>new Vector2(p.y,p.z)).ToArray()); owned.Add(output);
            Assert.AreEqual(VertexAttributeFormat.Float16, output.GetVertexAttributeFormat(VertexAttribute.TexCoord0));
            Assert.AreEqual(dimensions, output.GetVertexAttributeDimension(VertexAttribute.TexCoord0));
            var uvs = new List<Vector4>(); output.GetUVs(0,uvs); var extraUvs = new List<Vector4>(); output.GetUVs(3,extraUvs);
            int midpoint = Array.FindIndex(output.vertices,p=>p==new Vector3(.5f,0,0));
            for (int c = 0; c < dimensions; ++c) Assert.AreEqual(.5f+c*.125f,uvs[midpoint][c],.001);
            Assert.AreEqual(1,extraUvs[midpoint].x); Assert.AreEqual(new Color32(25,26,27,28),output.colors32[midpoint]);
        }

        [Serializable] sealed class Layout
        {
            public int lod, atlas; public string key;
            public Vector3[] positions; public Vector2[] uv; public int[] indices;
            public ReverseUvTransfer.NodeReport report;
        }

        [TestCase(false)] [TestCase(true)]
        public void FrozenTableSeamAndVacancyRegression(bool overlap)
        {
            string directory = Environment.GetEnvironmentVariable("MESHLAB_JUNCTION_FIXTURES");
            if (string.IsNullOrEmpty(directory)) Assert.Ignore("Optional private Table FBX fixture is not configured.");
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(directory + "/Cafe_Table_A_01.fbx"); Assert.IsNotNull(root);
            var filters = root.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh).ToArray();
            var frame = Matrix4x4.TRS(new Vector3(33.65f,.002f,51.18f),Quaternion.Euler(0,89.99995f,0),Vector3.one*.84974f);
            var levels = Enumerable.Range(0,3).Reverse().Select(lod => new ReverseUvTransfer.Level { lod=lod,
                inputs=filters.Where(f=>f.sharedMesh.name.Contains("LOD"+lod)).Select(f=>new ReverseUvTransfer.Input {
                    mesh=f.sharedMesh,key=f.sharedMesh.name,toWorld=frame*f.transform.localToWorldMatrix }).ToArray() }).ToArray();
            var snapshots = levels.SelectMany(l=>l.inputs).Select(i=>Snapshot(i.mesh)).ToArray();
            var previous = BenchmarkRecorder.OutputDirectoryOverride; double oldInheritedArea = 0; int oldSide=0;
            // Compare projection/vacancy policies against the same prepared seed;
            // seed packing is covered separately by the junction workflow tests.
            using var seed=ReverseUvInputs.Prepare(levels);
            int seedSide=seed.PrepareSeed(128,2,32,default,compact:false);
            try
            {
                foreach (bool improved in new[] {false,true})
                {
                    using var prepared = ReverseUvJunctionTrial.Build(seed.levels,new ReverseUvTransfer.Options {boundaryToleranceTexels=BoundaryTolerance(),seedResolution=seedSide,
                        seedDensity=seed.seedDensity,preserveProjectedOverlap=overlap,splitDonorSeams=improved,fillAtlasVacancies=improved},false,32).GetAwaiter().GetResult();
                    string output = Environment.GetEnvironmentVariable("MESHLAB_JUNCTION_OUTPUT");
                    BenchmarkRecorder.OutputDirectoryOverride = string.IsNullOrEmpty(output)?null:Path.Combine(output,
                        "table-"+(improved?"improved":"previous")+(overlap?"-overlap":"-exclusive"));
                    string auditPath = ReverseUvAudit.Write(prepared.result,prepared.inputs.levels);
                    var audit = JsonUtility.FromJson<ReverseUvAudit.Audit>(File.ReadAllText(auditPath));
                    double inheritedArea=0; int index=0;
                    for (int l=0;l<levels.Length;++l) for (int n=0;n<levels[l].inputs.Length;++n)
                    {
                        var node=prepared.result.report.nodes[index++]; var mesh=prepared.result.meshes[l][n];
                        if(!node.seed) inheritedArea+=Area(mesh,f=>node.faces[f].inherited);
                        if(!string.IsNullOrEmpty(output)) File.WriteAllText(Path.Combine(BenchmarkRecorder.OutputDirectoryOverride,"lod"+node.lod+"-"+n+".json"),
                            JsonUtility.ToJson(new Layout {lod=node.lod,atlas=prepared.result.report.atlasSize,key=node.key,
                                positions=mesh.vertices,uv=mesh.uv2,indices=mesh.triangles,report=node},true));
                    }
                    if(!improved) {oldInheritedArea=inheritedArea;oldSide=prepared.result.report.atlasSize;}
                    else {Assert.GreaterOrEqual(inheritedArea,oldInheritedArea-1e-5);Assert.Less(prepared.result.report.atlasSize,oldSide);}
                    Assert.IsTrue(audit.levels.All(m=>m.complete && m.unexpectedOverlapPairs==0));
                }
            }
            finally {BenchmarkRecorder.OutputDirectoryOverride=previous;}
            int source=0;foreach(var input in levels.SelectMany(l=>l.inputs)) CollectionAssert.AreEqual(snapshots[source++],Snapshot(input.mesh));
        }

        [Serializable] sealed class AssetTrial
        {
            public string asset, stage, error, audit;
            public bool overlap, improved, accepted;
            public int atlas;
            public double inheritedAreaFraction;
        }
        [Serializable] sealed class AssetTrials { public List<AssetTrial> trials = new List<AssetTrial>(); }

        [Serializable] sealed class WoodenInputDump
        {
            public string key;
            public int lod;
            public Vector3[] positions;
            public int[] indices;
            public Vector2[] uv;
        }

        [UnityTest]
        public IEnumerator FrozenWoodenBoxReverseStandaloneCompletes()
        {
            string path=Environment.GetEnvironmentVariable("MESHLAB_REVERSE_WOODEN_BOX");
            if(string.IsNullOrEmpty(path)) Assert.Ignore("Optional Wooden_Box_Long FBX is not configured.");
            var root=AssetDatabase.LoadAssetAtPath<GameObject>(path); Assert.IsNotNull(root,path);
            var levels=root.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh && !f.sharedMesh.name.Contains("_COL"))
                .Select(f=>(filter:f,match:System.Text.RegularExpressions.Regex.Match(f.sharedMesh.name,@"_LOD(\d+)",System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
                .Where(p=>p.match.Success).GroupBy(p=>int.Parse(p.match.Groups[1].Value)).OrderByDescending(g=>g.Key)
                .Select(g=>new ReverseUvTransfer.Level {lod=g.Key,inputs=g.Select(p=>new ReverseUvTransfer.Input {
                    mesh=p.filter.sharedMesh,key=p.filter.sharedMesh.name,toWorld=p.filter.transform.localToWorldMatrix}).ToArray()}).ToArray();
            Assert.GreaterOrEqual(levels.Length,2,path);
            var snapshots=levels.SelectMany(l=>l.inputs).Select(i=>Snapshot(i.mesh)).ToArray();
            string directory=Environment.GetEnvironmentVariable("MESHLAB_REVERSE_OUTPUT"); Assert.IsNotEmpty(directory);
            Directory.CreateDirectory(directory); var trials=new AssetTrials(); var previous=BenchmarkRecorder.OutputDirectoryOverride;
            try
            {
                foreach(bool overlap in new[] {false,true})
                {
                    using var geometry=ReverseUvInputs.Prepare(levels);
                    var origin=geometry.levels[0].inputs[0].toWorld.GetColumn(3);
                    foreach(var level in geometry.levels)
                        foreach(var input in level.inputs)
                            File.WriteAllText(Path.Combine(directory,input.key+"-geometry.json"),JsonUtility.ToJson(new WoodenInputDump {
                                key=input.key,lod=level.lod,positions=ReverseUvTransfer.RelativePositions(input,origin),indices=input.mesh.triangles},true));
                    var trial=new AssetTrial {asset=path,overlap=overlap,improved=true,stage="projection"}; trials.trials.Add(trial);
                    var task=ReverseUvJunctionTrial.Build(levels,new ReverseUvTransfer.Options {boundaryToleranceTexels=BoundaryTolerance(),seedResolution=256,preserveProjectedOverlap=overlap,
                        cutNarrowJunctions=Environment.GetEnvironmentVariable("MESHLAB_REVERSE_JUNCTION_CUTS")=="1"},true,32,true);
                    while(!task.IsCompleted) yield return null;
                    if(task.IsFaulted) trial.error=task.Exception.GetBaseException().Message;
                    else
                    {
                        using var prepared=task.Result; var result=prepared.result;
                        BenchmarkRecorder.OutputDirectoryOverride=Path.Combine(directory,overlap?"overlap":"exclusive");
                        trial.stage="audit"; trial.audit=ReverseUvAudit.Write(result,prepared.inputs.levels);
                        trial.inheritedAreaFraction=JsonUtility.FromJson<ReverseUvAudit.Audit>(File.ReadAllText(trial.audit)).levels.OrderBy(l=>l.lod).First().inheritedAreaFraction;
                        trial.accepted=true; trial.atlas=result.report.atlasSize;
                        for(int level=0;level<prepared.inputs.levels.Length;++level)
                            for(int node=0;node<prepared.inputs.levels[level].inputs.Length;++node)
                            {
                                var input=prepared.inputs.levels[level].inputs[node]; var mesh=result.meshes[level][node];
                                File.WriteAllText(Path.Combine(BenchmarkRecorder.OutputDirectoryOverride,input.key+"-layout.json"),JsonUtility.ToJson(new WoodenInputDump {
                                    key=input.key,lod=prepared.inputs.levels[level].lod,positions=mesh.vertices,indices=mesh.triangles,uv=mesh.uv2},true));
                            }
                    }
                    File.WriteAllText(Path.Combine(directory,"wooden-trials.json"),JsonUtility.ToJson(trials,true));
                }
                int i=0;foreach(var input in levels.SelectMany(l=>l.inputs)) CollectionAssert.AreEqual(snapshots[i++],Snapshot(input.mesh));
            }
            finally {BenchmarkRecorder.OutputDirectoryOverride=previous;}
            Assert.IsTrue(trials.trials.All(t=>t.accepted),string.Join("\n",trials.trials.Select(t=>t.error)));
        }

        [UnityTest, Timeout(600000)]
        public IEnumerator FrozenAssetChainsRetainBaselineAcceptance()
        {
            string paths=Environment.GetEnvironmentVariable("MESHLAB_REVERSE_ASSET_PATHS");
            if(string.IsNullOrEmpty(paths)) Assert.Ignore("Optional private full FBX chains are not configured.");
            string directory=Environment.GetEnvironmentVariable("MESHLAB_REVERSE_OUTPUT"); Assert.IsNotEmpty(directory);
            Directory.CreateDirectory(directory); var trials=new AssetTrials(); var previous=BenchmarkRecorder.OutputDirectoryOverride;
            var regressions=new List<string>();
            bool finalPacking=Environment.GetEnvironmentVariable("MESHLAB_REVERSE_REPACK_FINAL")=="1";
            string baselineFile=Environment.GetEnvironmentVariable("MESHLAB_REVERSE_BASELINE_TRIALS");
            var frozenBaseline=string.IsNullOrEmpty(baselineFile)?null:JsonUtility.FromJson<AssetTrials>(File.ReadAllText(baselineFile));
            try
            {
                foreach(string path in paths.Split(';'))
                {
                    var root=AssetDatabase.LoadAssetAtPath<GameObject>(path); Assert.IsNotNull(root,path);
                    var levels=root.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh && !f.sharedMesh.name.Contains("_COL"))
                        .Select(f=>(filter:f,match:System.Text.RegularExpressions.Regex.Match(f.sharedMesh.name,@"_LOD(\d+)",System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
                        .Where(p=>p.match.Success).GroupBy(p=>int.Parse(p.match.Groups[1].Value)).OrderByDescending(g=>g.Key)
                        .Select(g=>new ReverseUvTransfer.Level {lod=g.Key,inputs=g.Select(p=>new ReverseUvTransfer.Input {
                            mesh=p.filter.sharedMesh,key=p.filter.sharedMesh.name,toWorld=p.filter.transform.localToWorldMatrix}).ToArray()}).ToArray();
                    Assert.GreaterOrEqual(levels.Length,2,path);
                    var snapshots=levels.SelectMany(l=>l.inputs).Select(i=>Snapshot(i.mesh)).ToArray();
                    foreach(bool overlap in new[] {false,true})
                    {
                        AssetTrial baseline=frozenBaseline?.trials.Single(t=>t.asset==path && t.overlap==overlap && t.improved);
                        foreach(bool improved in frozenBaseline==null?new[] {false,true}:new[] {true})
                        {
                            var trial=new AssetTrial {asset=path,overlap=overlap,improved=improved,stage="cleanup"}; trials.trials.Add(trial);
                            trial.stage="seed/projection";
                            {
                                trial.stage="projection";
                                var task=ReverseUvJunctionTrial.Build(levels,new ReverseUvTransfer.Options {boundaryToleranceTexels=BoundaryTolerance(),seedResolution=256,
                                    splitDonorSeams=improved,fillAtlasVacancies=improved,preserveProjectedOverlap=overlap,
                                    repackFinalAtlas=finalPacking,fillFinalAtlas=finalPacking,
                                    cutNarrowJunctions=improved && Environment.GetEnvironmentVariable("MESHLAB_REVERSE_JUNCTION_CUTS")=="1"},true,0,true);
                                while(!task.IsCompleted) yield return null;
                                if(task.IsFaulted) trial.error=task.Exception.GetBaseException().Message;
                                else
                                {
                                    using var prepared=task.Result; var result=prepared.result; trial.stage="audit";
                                    BenchmarkRecorder.OutputDirectoryOverride=Path.Combine(directory,"assets",Path.GetFileNameWithoutExtension(path),
                                        (improved?"improved":"previous")+(overlap?"-overlap":"-exclusive"));
                                    try
                                    {
                                        trial.audit=ReverseUvAudit.Write(result,prepared.inputs.levels);
                                        TransferBenchmarkExport.Reverse(BenchmarkRecorder.OutputDirectoryOverride,result,prepared.inputs.levels);
                                        var audit=JsonUtility.FromJson<ReverseUvAudit.Audit>(File.ReadAllText(trial.audit));
                                        trial.inheritedAreaFraction=audit.levels.Last().inheritedAreaFraction;
                                        trial.atlas=result.report.atlasSize; trial.accepted=true;
                                    }
                                    catch(Exception e) {trial.error=e.Message;}
                                }
                            }
                            if(!improved) baseline=trial;
                            else if(baseline.accepted)
                            {
                                if(!trial.accepted) regressions.Add(path+", overlap="+overlap+": "+trial.error);
                                else if(trial.inheritedAreaFraction<baseline.inheritedAreaFraction*.99-1e-5)
                                    regressions.Add(path+", overlap="+overlap+": inherited area regressed beyond 1% of the baseline");
                                else if(!finalPacking && (trial.inheritedAreaFraction<baseline.inheritedAreaFraction-1e-5 || trial.atlas>baseline.atlas))
                                    regressions.Add(path+", overlap="+overlap+": inherited area or atlas regressed");
                                else
                                {
                                    var previousAudit=JsonUtility.FromJson<ReverseUvAudit.Audit>(File.ReadAllText(baseline.audit));
                                    var currentAudit=JsonUtility.FromJson<ReverseUvAudit.Audit>(File.ReadAllText(trial.audit));
                                    if(previousAudit.report.nodes.Any(n=>n.splitSourceFaces>0) && !currentAudit.report.nodes.Any(n=>n.splitSourceFaces>0))
                                        regressions.Add(path+", overlap="+overlap+": previously successful donor seam cuts disappeared");
                                }
                            }
                            File.WriteAllText(Path.Combine(directory,"asset-trials.json"),JsonUtility.ToJson(trials,true));
                        }
                    }
                    int i=0;foreach(var input in levels.SelectMany(l=>l.inputs)) CollectionAssert.AreEqual(snapshots[i++],Snapshot(input.mesh));
                }
            }
            finally {BenchmarkRecorder.OutputDirectoryOverride=previous;File.WriteAllText(Path.Combine(directory,"asset-trials.json"),JsonUtility.ToJson(trials,true));}
            Assert.IsEmpty(regressions,string.Join("\n",regressions));
        }
    }
}
