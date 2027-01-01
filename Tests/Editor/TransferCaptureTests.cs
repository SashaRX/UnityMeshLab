using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.Rendering;

namespace SashaRX.MeshLab.Tests
{
    public class TransferCaptureTests
    {
        // Replay Last Capture keeps to the capture of whoever runs the tests.
        string lastCapture;
        [SetUp] public void KeepTheLastCapture() => lastCapture = TransferCaseCapture.LastManifest;
        [TearDown] public void PutTheLastCaptureBack() => TransferCaseCapture.LastManifest = lastCapture;

        [Serializable] sealed class DetailPayload
        {
            public float[] values;
            public string text;
            [SerializeField] int privateValue=17;
            public int PrivateValue => privateValue;
        }
        [Serializable] sealed class CyclicPayload { public CyclicPayload child; }
        [Serializable] sealed class PrivateArrayPayload
        {
            [SerializeField] float[] values=new float[64];
            public int Count => values.Length;
        }
        [Serializable] struct CallbackPayload : ISerializationCallbackReceiver
        {
            public int value;
            public void OnBeforeSerialize() { value=1; }
            public void OnAfterDeserialize() { }
        }
        [Serializable] sealed class CallbackArrayPayload { public CallbackPayload[] values=new CallbackPayload[1]; }

        [Test]
        public void DetailPreflightRejectsOversizedArraysAndCyclesBeforeEncodingAndPreservesSmallPayloads()
        {
            var oversized=new DetailPayload {values=new float[64]};
            Assert.Greater(System.Text.Encoding.UTF8.GetByteCount(JsonUtility.ToJson(oversized)),64);
            StringAssert.Contains("before JSON allocation",Assert.Throws<InvalidDataException>(()=>TransferCaseCapture.EncodeDetails(oversized,64)).Message);
            var cyclic=new CyclicPayload(); cyclic.child=cyclic;
            StringAssert.Contains("cyclic",Assert.Throws<InvalidDataException>(()=>TransferCaseCapture.EncodeDetails(cyclic,4096)).Message);
            var small=new DetailPayload {values=new[] {float.MaxValue,float.Epsilon,-.25f},text="quoted \" value\n \u03bb"};
            byte[] bytes=TransferCaseCapture.EncodeDetails(small,4096);
            CollectionAssert.AreEqual(System.Text.Encoding.UTF8.GetBytes(JsonUtility.ToJson(small)),bytes);
            var restored=JsonUtility.FromJson<DetailPayload>(System.Text.Encoding.UTF8.GetString(bytes));
            CollectionAssert.AreEqual(small.values,restored.values); Assert.AreEqual(small.text,restored.text);
            Assert.AreEqual(17,restored.PrivateValue);
        }

        [Test]
        public void DetailPreflightRefusesVariablePrivateDataAndCallbacksInsideFixedArrays()
        {
            var privateArray=new PrivateArrayPayload(); Assert.AreEqual(64,privateArray.Count);
            StringAssert.Contains("variable-sized private",Assert.Throws<InvalidDataException>(()=>TransferCaseCapture.EncodeDetails(privateArray,4096)).Message);
            StringAssert.Contains("serialization callbacks",Assert.Throws<InvalidDataException>(()=>TransferCaseCapture.EncodeDetails(new CallbackArrayPayload(),4096)).Message);
        }

        static Mesh Quad()
        {
            var mesh = new Mesh { name = "Rectangular texture UV" };
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.right + Vector3.up, Vector3.up };
            mesh.uv = new[] { Vector2.zero, Vector2.right, new Vector2(1, .5f), new Vector2(0, .5f) };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.RecalculateNormals();
            return mesh;
        }

        static Mesh ScalarUvMesh(int channel)
        {
            var mesh = new Mesh { name = "Scalar UV channel fixture" };
            var attributes = new List<VertexAttributeDescriptor> {
                new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
                new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3) };
            if (channel != 0) attributes.Add(new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2));
            attributes.Add(new VertexAttributeDescriptor((VertexAttribute)((int)VertexAttribute.TexCoord0 + channel), VertexAttributeFormat.Float32, 1));
            mesh.SetVertexBufferParams(3, attributes.ToArray());
            var data = new List<float>();
            for (int vertex = 0; vertex < 3; ++vertex) {
                data.AddRange(new[] { vertex == 1 ? 1f : 0f, vertex == 2 ? 1f : 0f, 0f, 0f, 0f, 1f });
                if (channel != 0) data.AddRange(new[] { vertex == 1 ? 1f : 0f, vertex == 2 ? 1f : 0f });
                data.Add(vertex == 0 ? BitConverter.Int32BitsToSingle(int.MinValue) : vertex * .123456789f);
            }
            mesh.SetVertexBufferData(data.ToArray(), 0, 0, data.Count);
            mesh.colors = new[] { new Color(.123456789f, .2f, .3f, 1), Color.white, Color.clear };
            mesh.tangents = new[] { new Vector4(1, 0, 0, -1), new Vector4(0, 1, 0, 1), new Vector4(0, 0, 1, -1) };
            mesh.SetUVs(3, new List<Vector3> { new Vector3(.1f, .2f, 3), Vector3.one, Vector3.zero });
            mesh.triangles = new[] { 0, 1, 2 }; mesh.RecalculateBounds();
            return mesh;
        }

        static Mesh HalfUvMesh(int dimension)
        {
            var mesh = new Mesh { name = "Half precision UV0 fixture" };
            mesh.SetVertexBufferParams(4,
                new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3, 0),
                new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3, 0),
                new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4, 1),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float16, dimension, 1));
            var geometry = new[] { 0f, 0, 0, 0, 0, 1, 1, 0, 0, 0, 0, 1, 1, 1, 0, 0, 0, 1, 0, 1, 0, 0, 0, 1 };
            mesh.SetVertexBufferData(geometry, 0, 0, geometry.Length, 0);
            int stride = mesh.GetVertexBufferStride(1), offset = mesh.GetVertexAttributeOffset(VertexAttribute.TexCoord0);
            var channel = new byte[4 * stride];
            ushort[] u = { 0x8000, 0x3c00, 0x3c00, 0 }, v = { 0, 0, 0x3800, 0x3800 };
            for (int vertex = 0; vertex < 4; ++vertex) {
                channel[vertex * stride] = (byte)(vertex * 37);
                channel[vertex * stride + 3] = 255;
                for (int component = 0; component < dimension; ++component) {
                    ushort value = component == 0 ? u[vertex] : component == 1 ? v[vertex] : (ushort)0x4200;
                    Buffer.BlockCopy(BitConverter.GetBytes(value), 0, channel, vertex * stride + offset + component * 2, 2);
                }
            }
            mesh.SetVertexBufferData(channel, 0, 0, channel.Length, 1);
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 }; mesh.RecalculateBounds();
            return mesh;
        }

        static byte[] RawChannel(Mesh mesh, VertexAttribute attribute, int size)
        {
            using (var data = Mesh.AcquireReadOnlyMeshData(mesh)) {
                int stream = mesh.GetVertexAttributeStream(attribute), stride = mesh.GetVertexBufferStride(stream);
                int offset = mesh.GetVertexAttributeOffset(attribute);
                var bytes = data[0].GetVertexData<byte>(stream);
                var channel = new byte[mesh.vertexCount * size];
                for (int vertex = 0; vertex < mesh.vertexCount; ++vertex)
                    Unity.Collections.NativeArray<byte>.Copy(bytes, vertex * stride + offset, channel, vertex * size, size);
                return channel;
            }
        }

        [TestCase(2, false)]
        [TestCase(4, false)]
        [TestCase(2, true)]
        [TestCase(4, true)]
        public void WorkingCopy_PreservesHalfUv0FormatStreamsAndRawBits(int dimension, bool unreadable)
        {
            var mesh = HalfUvMesh(dimension); Mesh copy = null;
            try {
                var expected = RawChannel(mesh, VertexAttribute.TexCoord0, dimension * 2);
                var colors = RawChannel(mesh, VertexAttribute.Color, 4);
                var layout = mesh.GetVertexAttributes();
                if (unreadable) mesh.UploadMeshData(true);
                copy = MeshAccess.ReadableCopy(mesh);
                CollectionAssert.AreEqual(layout, copy.GetVertexAttributes());
                CollectionAssert.AreEqual(expected, RawChannel(copy, VertexAttribute.TexCoord0, dimension * 2));
                CollectionAssert.AreEqual(colors, RawChannel(copy, VertexAttribute.Color, 4));
                CollectionAssert.AreEqual(new[] { 0, 1, 2, 0, 2, 3 }, copy.triangles);
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); if (copy) UnityEngine.Object.DestroyImmediate(copy); }
        }

        [TestCase(2)]
        [TestCase(4)]
        public void UvPreOptimizationPreservesRawStreamsSkinningAndMaterialBoundaries(int dimension)
        {
            var mesh = HalfUvMesh(dimension);
            try {
                mesh.bindposes = new[] { Matrix4x4.identity };
                var weights = new BoneWeight[mesh.vertexCount];
                for (int i = 0; i < weights.Length; ++i) weights[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1 };
                mesh.boneWeights = weights;
                var delta = new Vector3[mesh.vertexCount]; delta[1] = Vector3.up * .1f;
                mesh.AddBlendShapeFrame("Keep shape", 100, delta, null, null);
                mesh.subMeshCount = 3;
                mesh.SetTriangles(new[] { 0, 1, 2 }, 0); mesh.SetTriangles(System.Array.Empty<int>(), 1);
                mesh.SetTriangles(new[] { 0, 2, 3 }, 2);
                var half = RawChannel(mesh, VertexAttribute.TexCoord0, dimension * 2);
                var colors = RawChannel(mesh, VertexAttribute.Color, 4);
                var layout = mesh.GetVertexAttributes();
                var result = MeshOptimizer.OptimizeUvTriangleOrder(mesh);
                Assert.IsTrue(result.ok, result.error); Assert.AreEqual(4, mesh.vertexCount);
                CollectionAssert.AreEqual(layout, mesh.GetVertexAttributes());
                CollectionAssert.AreEqual(half, RawChannel(mesh, VertexAttribute.TexCoord0, dimension * 2));
                CollectionAssert.AreEqual(colors, RawChannel(mesh, VertexAttribute.Color, 4));
                CollectionAssert.AreEqual(weights, mesh.boneWeights);
                CollectionAssert.AreEqual(new[] { Matrix4x4.identity }, mesh.bindposes);
                Assert.AreEqual(1, mesh.blendShapeCount); Assert.AreEqual("Keep shape", mesh.GetBlendShapeName(0));
                var actualDelta = new Vector3[mesh.vertexCount]; mesh.GetBlendShapeFrameVertices(0, 0, actualDelta, null, null);
                CollectionAssert.AreEqual(delta, actualDelta);
                CollectionAssert.AreEqual(new[] { 0, 1, 2 }, mesh.GetTriangles(0));
                Assert.AreEqual(0, mesh.GetIndexCount(1)); CollectionAssert.AreEqual(new[] { 0, 2, 3 }, mesh.GetTriangles(2));
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void UvPreOptimizationPreservesUInt16SubmeshBaseVertices()
        {
            const int highBase = 65536;
            var positions = new Vector3[highBase + 3];
            positions[1] = Vector3.right; positions[2] = Vector3.up;
            positions[highBase] = Vector3.one;
            positions[highBase + 1] = Vector3.one + Vector3.right;
            positions[highBase + 2] = Vector3.one + Vector3.up;
            var mesh = new Mesh { indexFormat = IndexFormat.UInt16, vertices = positions, subMeshCount = 2 };
            try {
                mesh.SetTriangles(new[] { 0, 1, 2 }, 0, false, 0);
                mesh.SetTriangles(new[] { 0, 1, 2 }, 1, false, highBase);
                var result = MeshOptimizer.OptimizeUvTriangleOrder(mesh);
                Assert.IsTrue(result.ok, result.error);
                Assert.AreEqual(IndexFormat.UInt16, mesh.indexFormat);
                Assert.AreEqual(0, mesh.GetBaseVertex(0)); Assert.AreEqual(highBase, mesh.GetBaseVertex(1));
                CollectionAssert.AreEqual(new[] { 0, 1, 2 }, mesh.GetTriangles(0, false));
                CollectionAssert.AreEqual(new[] { 0, 1, 2 }, mesh.GetTriangles(1, false));
                CollectionAssert.AreEqual(new[] { highBase, highBase + 1, highBase + 2 }, mesh.GetTriangles(1));
                CollectionAssert.AreEqual(positions, mesh.vertices);
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }

        [TestCase(1, false, false)] [TestCase(1, false, true)]
        [TestCase(2, false, false)] [TestCase(2, false, true)]
        [TestCase(2, true, false)] [TestCase(2, true, true)]
        public void ReadableCopyPreservesUInt16BaseVerticesAcrossUvFormats(int dimension, bool half, bool unreadable)
        {
            const int highBase = 65536;
            int count = highBase + 3;
            var mesh = new Mesh { indexFormat = IndexFormat.UInt16 };
            Mesh copy = null;
            try {
                mesh.SetVertexBufferParams(count,
                    new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3, 0),
                    new VertexAttributeDescriptor(VertexAttribute.TexCoord0, half ? VertexAttributeFormat.Float16 : VertexAttributeFormat.Float32, dimension, 1));
                var positions = new Vector3[count]; positions[1] = Vector3.right; positions[2] = Vector3.up;
                positions[highBase] = Vector3.forward; positions[highBase + 1] = Vector3.forward + Vector3.right;
                positions[highBase + 2] = Vector3.forward + Vector3.up;
                mesh.SetVertexBufferData(positions, 0, 0, count, 0);
                if (half) {
                    var uv = new ushort[count * dimension]; uv[1] = 0x3c00;
                    mesh.SetVertexBufferData(uv, 0, 0, uv.Length, 1);
                }
                else {
                    var uv = new float[count * dimension]; uv[1] = .123456789f;
                    mesh.SetVertexBufferData(uv, 0, 0, uv.Length, 1);
                }
                mesh.subMeshCount = 2;
                mesh.SetTriangles(new[] { 0, 1, 2 }, 0, false, 0);
                mesh.SetTriangles(new[] { 0, 1, 2 }, 1, false, highBase); mesh.RecalculateBounds();
                var channel = RawChannel(mesh, VertexAttribute.TexCoord0, dimension * (half ? 2 : 4));
                if (unreadable) mesh.UploadMeshData(true);
                copy = MeshAccess.ReadableCopy(mesh);
                Assert.AreEqual(IndexFormat.UInt16, copy.indexFormat);
                Assert.AreEqual(0, copy.GetBaseVertex(0)); Assert.AreEqual(highBase, copy.GetBaseVertex(1));
                CollectionAssert.AreEqual(new[] { 0, 1, 2 }, copy.GetTriangles(0, false));
                CollectionAssert.AreEqual(new[] { 0, 1, 2 }, copy.GetTriangles(1, false));
                CollectionAssert.AreEqual(new[] { highBase, highBase + 1, highBase + 2 }, copy.GetTriangles(1));
                CollectionAssert.AreEqual(positions, copy.vertices);
                CollectionAssert.AreEqual(channel, RawChannel(copy, VertexAttribute.TexCoord0, dimension * (half ? 2 : 4)));
            }
            finally { if (copy) UnityEngine.Object.DestroyImmediate(copy); UnityEngine.Object.DestroyImmediate(mesh); }
        }

        [TestCase(2)]
        [TestCase(4)]
        public void Metric_RestoresHalfUv0DescriptorAndBitsWhileKeepingGeneratedUv2(int dimension)
        {
            var mesh = HalfUvMesh(dimension);
            try {
                var expected = RawChannel(mesh, VertexAttribute.TexCoord0, dimension * 2);
                var colors = RawChannel(mesh, VertexAttribute.Color, 4);
                var vertices = mesh.vertices; var normals = mesh.normals; var bounds = mesh.bounds;
                var metric = new SourceTextureUvMetric { uvScale = new Vector2(.5f, 2) };
                var original = metric.PrepareTemporaryMesh(mesh, true);
                var generated = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
                mesh.uv2 = generated;
                original.Restore(mesh);
                Assert.AreEqual(VertexAttributeFormat.Float16, mesh.GetVertexAttributeFormat(VertexAttribute.TexCoord0));
                Assert.AreEqual(dimension, mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord0));
                Assert.AreEqual(1, mesh.GetVertexAttributeStream(VertexAttribute.TexCoord0));
                CollectionAssert.AreEqual(expected, RawChannel(mesh, VertexAttribute.TexCoord0, dimension * 2));
                CollectionAssert.AreEqual(colors, RawChannel(mesh, VertexAttribute.Color, 4));
                CollectionAssert.AreEqual(generated, mesh.uv2);
                CollectionAssert.AreEqual(vertices, mesh.vertices); CollectionAssert.AreEqual(normals, mesh.normals);
                CollectionAssert.AreEqual(new[] { 0, 1, 2, 0, 2, 3 }, mesh.triangles); Assert.AreEqual(bounds, mesh.bounds);
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }

        [TestCase(0, false)]
        [TestCase(7, false)]
        [TestCase(0, true)]
        [TestCase(7, true)]
        public void SnapshotAndWorkingCopy_PreserveScalarUvChannels(int channel, bool unreadable)
        {
            var mesh = ScalarUvMesh(channel); Mesh restored = null, copy = null;
            try {
                byte[] expected = TransferMeshSnapshot.Capture(mesh);
                restored = TransferMeshSnapshot.Restore(expected);
                if (unreadable) mesh.UploadMeshData(true);
                copy = MeshAccess.ReadableCopy(mesh);
                copy.name = mesh.name; // ReadableCopy leaves naming to its caller.
                CollectionAssert.AreEqual(expected, TransferMeshSnapshot.Capture(restored));
                CollectionAssert.AreEqual(expected, TransferMeshSnapshot.Capture(copy));
                Assert.AreEqual(1, restored.GetVertexAttributeDimension((VertexAttribute)((int)VertexAttribute.TexCoord0 + channel)));
            }
            finally {
                UnityEngine.Object.DestroyImmediate(mesh);
                if (restored) UnityEngine.Object.DestroyImmediate(restored);
                if (copy) UnityEngine.Object.DestroyImmediate(copy);
            }
        }

        [Test]
        public void CaptureButton_HandlesAnActiveCaptureWithoutThrowing()
        {
            var context = new UvToolContext { CaptureNextTransfer = true };
            var level = UvtLog.Current; var categories = UvtLog.EnabledCategories;
            UvtLog.Current = UvtLog.Level.Info; UvtLog.EnabledCategories |= UvtLog.Category.Benchmark;
            var capture = TransferCaseCapture.Begin(context, null, "Active capture fixture");
            try {
                LogAssert.Expect(LogType.Error, "[MeshLab][Benchmark] [TransferCapture] Wait for the active operation to finish.");
                Assert.DoesNotThrow(() => TransferDiagnosticCommands.CaptureCurrentSafe(context));
                Assert.AreSame(capture, context.DiagnosticCapture);
            }
            finally {
                capture?.Finish(true); UvtLog.Current = level; UvtLog.EnabledCategories = categories;
                if (capture != null && Directory.Exists(capture.Folder)) Directory.Delete(capture.Folder, true);
            }
        }

        [Test]
        public void CaptureFinish_ReportsWriteFailureInsteadOfSuccess()
        {
            var context = new UvToolContext { CaptureNextTransfer = true };
            var level = UvtLog.Current; var categories = UvtLog.EnabledCategories;
            UvtLog.Current = UvtLog.Level.Info; UvtLog.EnabledCategories |= UvtLog.Category.Benchmark;
            var capture = TransferCaseCapture.Begin(context, null, "Write failure fixture");
            try {
                // A folder in the manifest's place: the file can be written, but not take its name.
                string manifest = Path.Combine(capture.Folder, "manifest.json");
                File.Delete(manifest);
                Directory.CreateDirectory(manifest);
                LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex(@"\[TransferCapture\] Cannot finish:"));
                Assert.DoesNotThrow(() => capture.Finish(true));
                Assert.AreEqual("capture-failed", capture.Data.status);
                Assert.IsNotEmpty(capture.Data.error);
                Assert.IsNull(context.DiagnosticCapture);
            }
            finally {
                UvtLog.Current = level; UvtLog.EnabledCategories = categories;
                if (capture != null && Directory.Exists(capture.Folder)) Directory.Delete(capture.Folder, true);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void Metric_DoesNotChangeScalarUv0EvenWhenCorrectionIsDisabled(bool enabled)
        {
            var mesh = ScalarUvMesh(0);
            try {
                byte[] expected = TransferMeshSnapshot.Capture(mesh);
                var metric = new SourceTextureUvMetric { uvScale = new Vector2(.5f, 2) };
                var original = metric.PrepareTemporaryMesh(mesh, enabled);
                original.Restore(mesh);
                CollectionAssert.AreEqual(expected, TransferMeshSnapshot.Capture(mesh));
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Metric_DeclinesMissingTextureOnUsedMaterialButIgnoresEmptySubmesh(bool emptySubmesh)
        {
            var go = new GameObject("Mixed material metrics"); var mesh = Quad();
            var texture = new Texture2D(1024, 2048);
            var textured = new Material(Shader.Find("Unlit/Texture"));
            var textureless = new Material(textured);
            try {
                textured.mainTexture = texture;
                var renderer = go.AddComponent<MeshRenderer>();
                renderer.sharedMaterials = new[] { textured, textureless };
                mesh.subMeshCount = 2; mesh.SetTriangles(new[] { 0, 1, 2 }, 0);
                mesh.SetTriangles(emptySubmesh ? Array.Empty<int>() : new[] { 0, 2, 3 }, 1);
                var metric = SourceTextureUvMetric.Resolve(renderer, texture, mesh);
                Assert.AreEqual(!emptySubmesh, metric.conflictingAspects);
                Assert.AreEqual(emptySubmesh ? 0 : 1, metric.unresolvedMaterials.Count);
                Assert.AreEqual(emptySubmesh ? new Vector2(Mathf.Sqrt(.5f), Mathf.Sqrt(2)) : Vector2.one, metric.uvScale);
            }
            finally {
                UnityEngine.Object.DestroyImmediate(go); UnityEngine.Object.DestroyImmediate(mesh);
                UnityEngine.Object.DestroyImmediate(textured); UnityEngine.Object.DestroyImmediate(textureless);
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public void ExactUvComparison_DetectsSingleBitChangesAndSignedZero()
        {
            var value = new Vector2(.1f, .2f);
            var changed = value;
            changed.x = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(value.x) ^ 1);
            Assert.IsFalse(TransferCaseReplay.SameUvBits(value, changed));
            Assert.IsTrue(TransferCaseReplay.SameUvBits(value, value));
            Assert.IsFalse(TransferCaseReplay.SameUvBits(Vector2.zero, new Vector2(BitConverter.Int32BitsToSingle(int.MinValue), 0)));
        }

        [Test]
        public void Capture_RecordsActualSettingsOfTheDerivedTransferTool()
        {
            var context = new UvToolContext { CaptureNextTransfer = true };
            var workflow = new LightmapTransferTool { SymmetrySplitMode = SymmetrySplitShells.ThresholdMode.Adaptive };
            typeof(UvTransferWorkflow).GetField("stageRunRepack", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(workflow, false);
            var capture = TransferCaseCapture.Begin(context, workflow, "Settings fixture");
            try {
                Assert.IsNotNull(capture);
                var settings = capture.Data.stages[0].settings;
                Assert.AreEqual("False", settings.Find(setting => setting.owner == "workflow" && setting.name == "stageRunRepack").value);
                Assert.AreEqual("Adaptive", settings.Find(setting => setting.owner == "workflow" && setting.name == "SymmetrySplitMode").value);
            }
            finally {
                capture?.Finish(true);
                if (capture != null && Directory.Exists(capture.Folder)) Directory.Delete(capture.Folder, true);
            }
        }

        [Test]
        public void Snapshot_PreflightsAggregateChannelsAndIndicesBeforeAllocatingPayload()
        {
            // Each count is within the reader's individual mesh limits, while
            // the aggregate payload is too large. No huge Mesh is allocated.
            Assert.Throws<InvalidOperationException>(()=>TransferMeshSnapshot.ValidateCaptureByteCount(
                "UV-heavy",4000000,12+12+16+16+8*16,1,12000000));
            Assert.Throws<InvalidOperationException>(()=>TransferMeshSnapshot.ValidateCaptureByteCount(
                "Many submeshes",4,12,10,10UL*15000000));
        }

        [Test]
        public void Snapshot_PreflightKeepsUnicodeNameAndVariableLengthPrefixFormat()
        {
            var mesh=Quad();Mesh restored=null;
            try
            {
                mesh.name=new string('\u0416',100);
                byte[] bytes=TransferMeshSnapshot.Capture(mesh);
                restored=TransferMeshSnapshot.Restore(bytes);
                Assert.AreEqual(mesh.name,restored.name);
                CollectionAssert.AreEqual(bytes,TransferMeshSnapshot.Capture(restored));
            }
            finally {UnityEngine.Object.DestroyImmediate(mesh);if(restored) UnityEngine.Object.DestroyImmediate(restored);}
        }

        [Test]
        public void Snapshot_PreservesFloatBitsUvDimensionsAndSubmeshes()
        {
            var mesh = Quad(); Mesh restored = null;
            try {
                mesh.SetUVs(3, new List<Vector3> { new Vector3(.123456789f, 1, 2), Vector3.one, Vector3.zero, Vector3.up });
                mesh.SetUVs(7, new List<Vector4> { new Vector4(1, 2, 3, 4), Vector4.one, Vector4.zero, new Vector4(-1, 0, .0000001f, 2) });
                mesh.subMeshCount = 2; mesh.SetTriangles(new[] { 0, 1, 2 }, 0); mesh.SetTriangles(new[] { 0, 2, 3 }, 1);
                byte[] bytes = TransferMeshSnapshot.Capture(mesh);
                restored = TransferMeshSnapshot.Restore(bytes);
                CollectionAssert.AreEqual(bytes, TransferMeshSnapshot.Capture(restored));
                Assert.AreEqual(2, restored.subMeshCount);
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); if (restored) UnityEngine.Object.DestroyImmediate(restored); }
        }

        [Test]
        public void Snapshot_RejectsTruncationAndUnsupportedVersion()
        {
            var mesh = Quad();
            try {
                var bytes = TransferMeshSnapshot.Capture(mesh);
                var truncated = new byte[bytes.Length - 3]; Array.Copy(bytes, truncated, truncated.Length);
                Assert.Catch<IOException>(() => TransferMeshSnapshot.Restore(truncated));
                bytes[4] = 99;
                Assert.Throws<InvalidDataException>(() => TransferMeshSnapshot.Restore(bytes));
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }

        [TestCase("../outside")]
        [TestCase("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
        public void Replay_RejectsInvalidMeshNames(string name)
            => Assert.Throws<InvalidDataException>(() => TransferCaseReplay.Verify(Path.GetTempPath(), name));

        /// <summary>The replay, Compare Methods and the Reverse UV benchmark take a capture through one reading of its manifest.</summary>
        [TestCase("{\"schema\":2,\"pairs\":[]}", true)] [TestCase("{\"schema\":1,\"pairs\":[]}", true)]
        [TestCase("{\"schema\":3,\"pairs\":[]}", false)]
        public void AManifestOfAnUnknownVersionIsRefused(string json, bool taken)
        {
            string file = Path.Combine(Path.GetTempPath(), "meshlab-manifest-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(file, json);
            try
            {
                if (taken) Assert.IsNotNull(TransferCaseReplay.ReadManifest(file).pairs);
                else Assert.Throws<InvalidDataException>(() => TransferCaseReplay.ReadManifest(file));
            }
            finally { File.Delete(file); }
        }

        [TestCase(1e-10f, 1f)] [TestCase(1f, 1f)] [TestCase(1e10f, 1f)]
        [TestCase(1f, 1e-20f)] [TestCase(1f, 1e20f)]
        public void Quality_IsIndependentOfUniformWorldAndUvScale(float worldScale, float uvScale)
        {
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up },
                triangles = new[] { 0, 1, 2 }, uv = new[] { Vector2.zero, Vector2.right * uvScale, Vector2.up * uvScale } };
            try {
                var report = TransferUvQuality.Measure(mesh, mesh.uv, Vector2.one, Matrix4x4.Scale(Vector3.one * worldScale));
                Assert.AreEqual(0, report.invalidFaces); Assert.AreEqual(0, report.degenerateFaces);
                Assert.AreEqual(1, report.worstAnisotropy, 1e-6);
                Assert.AreEqual(1, report.areaWeightedAnisotropy, 1e-6);
                Assert.AreEqual(1, TransferUvQuality.TriangleAnisotropy(Vector3.right * worldScale,
                    Vector3.up * worldScale, mesh.uv[0], mesh.uv[1], mesh.uv[2]), 1e-6);
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }

        /// <summary>Uniformly tiny geometry must not hide a singular geometry or UV triangle.</summary>
        [TestCase(true)] [TestCase(false)]
        public void Quality_StillRejectsSingularGeometryAndUv(bool geometry)
        {
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, geometry ? Vector3.right * 2 : Vector3.up },
                triangles = new[] { 0, 1, 2 }, uv = new[] { Vector2.zero, Vector2.right, Vector2.right * 2 } };
            try {
                var report = TransferUvQuality.Measure(mesh, mesh.uv, Vector2.one, Matrix4x4.Scale(Vector3.one * 1e-10f));
                Assert.AreEqual(1, report.degenerateFaces);
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }

        /// <summary>Legacy captures use the default boundary band while current captures can request zero.</summary>
        [Test]
        public void LegacyCaptureDefaultsBoundaryToleranceButExplicitZeroIsPreserved()
        {
            var legacy = JsonUtility.FromJson<TransferCaseCapture.Pair>("{\"index\":0}");
            Assert.AreEqual(UvTransferTolerance.BoundaryTexels, legacy.BoundaryToleranceTexels);
            var current = JsonUtility.FromJson<TransferCaseCapture.Pair>("{\"hasBoundaryTolerance\":true,\"boundaryToleranceTexels\":0}");
            Assert.AreEqual(0, current.BoundaryToleranceTexels);
        }

        [Test]
        public void LegacyCaptureReadsRemovedSeamDiagnosticsAndRetainsProjectionAncestry()
        {
            const string json = "{\"index\":3,\"preparedProjection\":true,\"projectionSources\":[0,1,1],"
                + "\"hasBoundaryTolerance\":true,\"boundaryToleranceTexels\":0,\"trace\":{"
                + "\"forwardFaces\":[{\"sourceFace\":0,\"piece\":1,\"rejection\":\"old cut\"}],"
                + "\"forwardSeamRefusal\":\"legacy refusal\"}}";
            var pair = JsonUtility.FromJson<TransferCaseCapture.Pair>(json);
            Assert.AreEqual(3, pair.index);
            Assert.IsTrue(pair.preparedProjection);
            CollectionAssert.AreEqual(new[] {0, 1, 1}, pair.projectionSources);
            Assert.AreEqual(0, pair.BoundaryToleranceTexels);
            Assert.AreEqual("legacy refusal", pair.trace.forwardSeamRefusal);
            var details = JsonUtility.FromJson<TransferCaseCapture.PairDetails>(
                "{\"trace\":{\"forwardFaces\":[{\"sourceFace\":0}],\"forwardSeamRefusal\":\"legacy refusal\"},"
                + "\"projectionSources\":[0,1,1]}");
            Assert.AreEqual("legacy refusal", details.trace.forwardSeamRefusal);
            CollectionAssert.AreEqual(pair.projectionSources, details.projectionSources);
        }

        /// <summary>Both metrics reject repeated and collinear corners for every winding and starting vertex.</summary>
        [TestCase(0, true)] [TestCase(1, true)] [TestCase(2, true)]
        [TestCase(3, true)] [TestCase(4, true)] [TestCase(5, true)]
        [TestCase(0, false)] [TestCase(1, false)] [TestCase(2, false)]
        [TestCase(3, false)] [TestCase(4, false)] [TestCase(5, false)]
        public void Quality_RejectsCollapsedUvBeforeGeometryShear(int order, bool repeatedCorner)
        {
            var positions = new[] { Vector3.zero, new Vector3(1, 1, 0), new Vector3(1, 2, 0) };
            var uv = new[] { Vector2.zero, new Vector2(.125f, .375f),
                repeatedCorner ? new Vector2(.125f, .375f) : new Vector2(.25f, .75f) };
            int a = order % 3, b = (a + (order < 3 ? 1 : 2)) % 3, c = 3 - a - b;
            var mesh = new Mesh { vertices = positions, triangles = new[] { a, b, c } };
            try {
                var report = TransferUvQuality.Measure(mesh, uv, new Vector2(.3f, .7f), Matrix4x4.identity);
                Assert.AreEqual(0, report.invalidFaces);
                Assert.AreEqual(1, report.degenerateFaces);
                Assert.AreEqual(float.MaxValue, report.faceAnisotropy[0]);
                Assert.AreEqual(double.PositiveInfinity, TransferUvQuality.TriangleAnisotropy(
                    positions[b] - positions[a], positions[c] - positions[a], uv[a], uv[b], uv[c]));
                Assert.AreEqual(double.PositiveInfinity, ReverseUvTransfer.TriangleAnisotropy(
                    positions[a], positions[b], positions[c], uv[a], uv[b], uv[c]));
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }

        /// <summary>A one-Float32-step separation remains valid even at a tiny uniform UV scale.</summary>
        [TestCase(1f)] [TestCase(1e-20f)]
        public void Quality_PreservesThinNonzeroUvTriangles(float scale)
        {
            var mesh = new Mesh { vertices = new[] { Vector3.zero, new Vector3(1, 1, 0), new Vector3(1, 2, 0) },
                triangles = new[] { 0, 1, 2 } };
            var uv = new[] { Vector2.zero, new Vector2(.125f, .375f) * scale,
                new Vector2(.125f, .37500003f) * scale };
            try {
                var report = TransferUvQuality.Measure(mesh, uv, Vector2.one, Matrix4x4.identity);
                Assert.AreEqual(0, report.invalidFaces + report.degenerateFaces);
                Assert.Greater(report.worstAnisotropy, 1e6);
                Assert.IsFalse(double.IsInfinity(TransferUvQuality.TriangleAnisotropy(
                    mesh.vertices[1], mesh.vertices[2], uv[0], uv[1], uv[2])));
                Assert.IsFalse(double.IsInfinity(ReverseUvTransfer.TriangleAnisotropy(
                    Vector3.zero, mesh.vertices[1], mesh.vertices[2], uv[0], uv[1], uv[2])));
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }

        /// <summary>Nonfinite UVs and metrics are invalid, including when finite corners would coincide.</summary>
        [TestCase(float.NaN, false)] [TestCase(float.PositiveInfinity, false)]
        [TestCase(float.NaN, true)] [TestCase(float.PositiveInfinity, true)]
        public void Quality_DoesNotClassifyInvalidInputAsCollapsed(float invalid, bool invalidMetric)
        {
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up },
                triangles = new[] { 0, 1, 2 } };
            var uv = new[] { Vector2.zero, Vector2.one, new Vector2(invalidMetric ? 1 : invalid, 1) };
            try {
                var report = TransferUvQuality.Measure(mesh, uv, new Vector2(invalidMetric ? invalid : 1, 1), Matrix4x4.identity);
                Assert.AreEqual(1, report.invalidFaces);
                Assert.AreEqual(0, report.degenerateFaces);
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }

        /// <summary>Area-preserving distortion remains visible unless the texture metric compensates for it.</summary>
        [Test]
        public void Quality_DetectsAxisStretchEvenWhenUvAreaIsUnchanged()
        {
            var mesh = Quad();
            try {
                var raw = TransferUvQuality.Measure(mesh, mesh.uv, Vector2.one, Matrix4x4.identity);
                var pixels = TransferUvQuality.Measure(mesh, mesh.uv, new Vector2(Mathf.Sqrt(.5f), Mathf.Sqrt(2)), Matrix4x4.identity);
                Assert.AreEqual(2, raw.worstAnisotropy, 1e-5);
                Assert.AreEqual(1, pixels.worstAnisotropy, 1e-5);
                Assert.AreEqual(0, raw.overlapPairs);
                Assert.IsTrue(raw.overlapScanComplete);
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void Quality_CountsPositiveAreaOverlapWithinTheSameShell()
        {
            var mesh = Quad();
            try {
                mesh.triangles = new[] { 0, 1, 2, 0, 1, 2 };
                var quality = TransferUvQuality.Measure(mesh, mesh.uv, Vector2.one, Matrix4x4.identity);
                Assert.AreEqual(1, quality.overlapPairs);
                Assert.Greater(quality.overlapPairArea, 0);
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void Metric_IncludesTilingAndDeclinesConflictingMaterials()
        {
            var go = new GameObject("Texture metrics");
            var texture = new Texture2D(1024, 2048);
            var material = new Material(Shader.Find("Unlit/Texture"));
            var other = new Material(material);
            try {
                var renderer = go.AddComponent<MeshRenderer>();
                material.mainTexture = texture; material.mainTextureScale = new Vector2(2, 1);
                renderer.sharedMaterial = material;
                var metric = SourceTextureUvMetric.Resolve(renderer);
                Assert.AreEqual(Vector2.one, metric.uvScale);
                other.mainTexture = texture; other.mainTextureScale = Vector2.one;
                renderer.sharedMaterials = new[] { material, other };
                metric = SourceTextureUvMetric.Resolve(renderer);
                Assert.IsTrue(metric.conflictingAspects);
                Assert.AreEqual(Vector2.one, metric.uvScale);
            }
            finally {
                UnityEngine.Object.DestroyImmediate(go); UnityEngine.Object.DestroyImmediate(material);
                UnityEngine.Object.DestroyImmediate(other); UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public void Metric_FindsABaseTextureTheShaderDoesNotDeclareAsItsMainOne()
        {
            var go = new GameObject("Custom base colour");
            var texture = new Texture2D(1024, 2048);
            var material = new Material(Shader.Find("Hidden/MeshLab/Tests/ViewerAlbedoProperties"));
            try {
                var renderer = go.AddComponent<MeshRenderer>();
                material.SetTexture("_BaseColorMap", texture);
                renderer.sharedMaterial = material;
                var metric = SourceTextureUvMetric.Resolve(renderer);
                Assert.IsEmpty(metric.unresolvedMaterials);
                Assert.AreEqual(Mathf.Sqrt(.5f), metric.uvScale.x, 1e-6f);
                Assert.AreEqual(Mathf.Sqrt(2f), metric.uvScale.y, 1e-5f);
            }
            finally {
                UnityEngine.Object.DestroyImmediate(go); UnityEngine.Object.DestroyImmediate(material);
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        // The second has a colour under a name that is a texture in other shaders.
        [TestCase("Unlit/Color")] [TestCase("Hidden/MeshLab/Tests/AlbedoColourProperty")]
        public void Metric_LeavesAShaderWithNoTextureUnresolvedWithoutAnError(string shader)
        {
            var go = new GameObject("Plain colour");
            var material = new Material(Shader.Find(shader)) { name = "Plain" };
            try {
                var renderer = go.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                var metric = SourceTextureUvMetric.Resolve(renderer);
                CollectionAssert.AreEqual(new[] { "Plain" }, metric.unresolvedMaterials);
                // An error in the log fails the test.
                Assert.AreEqual(Vector2.one, metric.uvScale);
            }
            finally { UnityEngine.Object.DestroyImmediate(go); UnityEngine.Object.DestroyImmediate(material); }
        }

        [TestCase(true, 1f, 0)]
        [TestCase(false, 2f, 0)]
        [TestCase(true, 1f, 2)]
        [TestCase(true, 1f, 4)]
        public void Workflow_RectangularTextureProducesSquareMetricUv2WithoutChangingUv0(bool correction, float expectedStretch, int halfDimension)
        {
            var source = halfDimension == 0 ? Quad() : HalfUvMesh(halfDimension); var target = Quad();
            var go = new GameObject("Source");
            var texture = new Texture2D(1024, 2048);
            var material = new Material(Shader.Find("Unlit/Texture"));
            var context = new UvToolContext(); var canvas = new UvCanvasView(); var workflow = new UvTransferWorkflow();
            MeshEntry entry = null;
            try {
                JointAtlasDensityTests.RequireNative();
                var renderer = go.AddComponent<MeshRenderer>(); material.mainTexture = texture; renderer.sharedMaterial = material;
                var primary = new List<Vector3> { Vector3.zero, Vector3.right, new Vector3(1, .5f, 7), new Vector3(0, .5f, -3) };
                if (halfDimension == 0) source.SetUVs(0, primary);
                var originalPrimary = new List<Vector4>(); source.GetUVs(0, originalPrimary);
                byte[] rawUv0 = RawChannel(source, VertexAttribute.TexCoord0, halfDimension == 0 ? 12 : halfDimension * 2);
                entry = new MeshEntry { renderer = renderer, originalMesh = source, fbxMesh = source, meshGroupKey = "Source" };
                workflow.OnActivate(context, canvas);
                context.MeshEntries.Add(entry); context.RepackResolutionMode = ResolutionMode.Manual; context.AtlasResolution = 128;
                context.ShellPaddingPx = 2; context.BorderPaddingPx = 4; context.NormalizeTexelDensity = false;
                context.ReparameterizeStretchedShells = false; context.CorrectSourceTextureAspect = correction;
                var original = source.uv;
                var method = typeof(UvTransferWorkflow).GetMethod("ExecRepackCoreImpl", BindingFlags.Instance | BindingFlags.NonPublic);
                ((Task)method.Invoke(workflow, new object[] { new List<MeshEntry> { entry }, false })).GetAwaiter().GetResult();
                Assert.IsNotNull(entry.repackedMesh);
                foreach (var uv in entry.repackedMesh.uv2) {
                    Assert.GreaterOrEqual(uv.x * context.AtlasResolution, 4f - 1e-4f);
                    Assert.GreaterOrEqual(uv.y * context.AtlasResolution, 4f - 1e-4f);
                    Assert.LessOrEqual(uv.x * context.AtlasResolution, context.AtlasResolution - 4f + 1e-4f);
                    Assert.LessOrEqual(uv.y * context.AtlasResolution, context.AtlasResolution - 4f + 1e-4f);
                }
                CollectionAssert.AreEqual(original, source.uv);
                CollectionAssert.AreEqual(original, entry.repackedMesh.uv);
                var preserved = new List<Vector4>(); entry.repackedMesh.GetUVs(0, preserved);
                CollectionAssert.AreEqual(originalPrimary, preserved);
                Assert.AreEqual(source.GetVertexAttributeFormat(VertexAttribute.TexCoord0), entry.repackedMesh.GetVertexAttributeFormat(VertexAttribute.TexCoord0));
                Assert.AreEqual(source.GetVertexAttributeDimension(VertexAttribute.TexCoord0), entry.repackedMesh.GetVertexAttributeDimension(VertexAttribute.TexCoord0));
                Assert.AreEqual(source.GetVertexAttributeStream(VertexAttribute.TexCoord0), entry.repackedMesh.GetVertexAttributeStream(VertexAttribute.TexCoord0));
                CollectionAssert.AreEqual(rawUv0, RawChannel(entry.repackedMesh, VertexAttribute.TexCoord0, halfDimension == 0 ? 12 : halfDimension * 2));
                var packed = TransferUvQuality.Measure(entry.repackedMesh, entry.repackedMesh.uv2, Vector2.one, Matrix4x4.identity);
                Assert.AreEqual(expectedStretch, packed.worstAnisotropy, .05);
                var result = GroupedShellTransfer.Transfer(target, entry.repackedMesh, sourceAtlasWidth: (int)entry.repackedAtlasWidth,
                    sourceAtlasHeight: (int)entry.repackedAtlasHeight);
                Assert.IsNotNull(result.uv2);
                var transferred = TransferUvQuality.Measure(target, result.uv2, Vector2.one, Matrix4x4.identity);
                Assert.AreEqual(expectedStretch, transferred.worstAnisotropy, .05);
            }
            finally {
                workflow.OnDeactivate(); canvas.Cleanup();
                if (entry?.repackedMesh) UnityEngine.Object.DestroyImmediate(entry.repackedMesh);
                UnityEngine.Object.DestroyImmediate(source); UnityEngine.Object.DestroyImmediate(target);
                UnityEngine.Object.DestroyImmediate(go); UnityEngine.Object.DestroyImmediate(texture); UnityEngine.Object.DestroyImmediate(material);
            }
        }

        static readonly float[] ReplacementTolerances = { 0f, 1.5f };

        [UnityTest]
        public IEnumerator WorkflowReplacementCaptureRetainsConfiguredBoundaryTolerance([ValueSource(nameof(ReplacementTolerances))] float tolerance)
        {
            var sourceMesh = new Mesh { vertices = new[] { Vector3.zero, new Vector3(.5f, 0, 0), new Vector3(.5f, 1, 0), Vector3.up,
                new Vector3(.5f, 0, 0), Vector3.right, new Vector3(1, 1, 0), new Vector3(.5f, 1, 0) },
                triangles = new[] { 0,1,2, 0,2,3, 4,5,6, 4,6,7 },
                uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up, Vector2.zero, Vector2.right, Vector2.one, Vector2.up },
                uv2 = new[] { new Vector2(.05f,.05f), new Vector2(.45f,.05f), new Vector2(.45f,.15f), new Vector2(.05f,.15f),
                    new Vector2(.55f,.05f), new Vector2(.95f,.05f), new Vector2(.95f,.15f), new Vector2(.55f,.15f) } };
            // One island over both charts of the source, with an edge where they meet: the rescue parts its UV2 there.
            var halves = new[] { Vector3.zero, new Vector3(.5f, 0, 0), Vector3.right, Vector3.up, new Vector3(.5f, 1, 0), new Vector3(1, 1, 0) };
            var targetMesh = new Mesh { vertices = halves, triangles = new[] { 0,1,4, 0,4,3, 1,2,5, 1,5,4 },
                uv = Array.ConvertAll(halves, p => new Vector2(p.x, p.y)) };
            var sourceObject = new GameObject("Source"); var targetObject = new GameObject("Target");
            var modelRoot = new GameObject("Captured model");
            sourceObject.transform.SetParent(modelRoot.transform, false); targetObject.transform.SetParent(modelRoot.transform, false);
            targetObject.transform.localScale = new Vector3(20,1,2);
            var source = new MeshEntry { originalMesh = sourceMesh, fbxMesh = sourceMesh, repackedMesh = sourceMesh,
                repackedAtlasWidth = 128, repackedAtlasHeight = 128, renderer = sourceObject.AddComponent<MeshRenderer>() };
            var target = new MeshEntry { originalMesh = targetMesh, fbxMesh = targetMesh, lodIndex = 1,
                renderer = targetObject.AddComponent<MeshRenderer>() };
            var context = new UvToolContext(); var canvas = new UvCanvasView(); var workflow = new UvTransferWorkflow();
            TransferCaseCapture capture = null;
            try {
                workflow.OnActivate(context, canvas); workflow.TransferBoundaryToleranceTexels = tolerance;
                context.LodGroup = modelRoot.AddComponent<LODGroup>();
                context.MeshEntries.Add(source); context.MeshEntries.Add(target); context.CaptureNextTransfer = true;
                context.DiagnosticCapture = capture = TransferCaseCapture.Begin(context, workflow, "Replacement boundary tolerance");
                var method = typeof(UvTransferWorkflow).GetMethod("TransferTargetMesh", BindingFlags.Instance | BindingFlags.NonPublic);
                ((Task)method.Invoke(workflow, new object[] { target, new List<MeshEntry> { source }, 1, false, null, null })).GetAwaiter().GetResult();
                capture.Finish(true);
                Assert.Greater(target.originalMesh.vertexCount, targetMesh.vertexCount, "Exercise the accepted donor seam replacement.");
                Assert.AreEqual(targetMesh.triangles.Length, target.originalMesh.triangles.Length, "The replacement keeps the faces.");
                Assert.AreEqual(2, capture.Data.pairs.Count, "Capture both the original and the replacement input.");
                foreach (var pair in capture.Data.pairs) {
                    Assert.IsTrue(pair.hasBoundaryTolerance);
                    Assert.AreEqual(tolerance, pair.BoundaryToleranceTexels);
                }
                Assert.AreEqual("superseded", capture.Data.pairs[0].status);
                Assert.IsNull(capture.Data.pairs[0].outputMesh);
                Assert.AreEqual("complete", capture.Data.pairs[1].status);
                var replayTask = TransferCaseReplay.Replay(Path.Combine(capture.Folder, "manifest.json"));
                while (!replayTask.IsCompleted) yield return null;
                var replay = replayTask.GetAwaiter().GetResult();
                Assert.IsTrue(replay.complete, replay.error);
                Assert.AreEqual(1, replay.pairs.Count, "Only the published replacement may be replayed.");
                Assert.IsNull(replay.pairs[0].error);
                Assert.IsTrue(replay.pairs[0].baselineEqual);
                Assert.IsTrue(replay.pairs[0].repeatEqual);
            }
            finally {
                capture?.Finish(true); context.DiagnosticCapture = null; workflow.OnDeactivate(); canvas.Cleanup();
                if (target.transferredMesh) UnityEngine.Object.DestroyImmediate(target.transferredMesh);
                if (target.originalMesh && target.originalMesh != targetMesh) UnityEngine.Object.DestroyImmediate(target.originalMesh);
                UnityEngine.Object.DestroyImmediate(sourceMesh); UnityEngine.Object.DestroyImmediate(targetMesh);
                UnityEngine.Object.DestroyImmediate(sourceObject); UnityEngine.Object.DestroyImmediate(targetObject);
                UnityEngine.Object.DestroyImmediate(modelRoot);
            }
        }

        /// <summary>A static target whose faces span two donor charts keeps its triangles: the trial adds no edges.</summary>
        [Test]
        public void DonorSeamTrialKeepsAStaticTargetsFaces()
        {
            var sourceMesh = new Mesh { vertices = new[] { Vector3.zero, new Vector3(.5f, 0, 0), new Vector3(.5f, 1, 0), Vector3.up,
                new Vector3(.5f, 0, 0), Vector3.right, new Vector3(1, 1, 0), new Vector3(.5f, 1, 0) },
                triangles = new[] { 0,1,2, 0,2,3, 4,5,6, 4,6,7 },
                uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up, Vector2.zero, Vector2.right, Vector2.one, Vector2.up },
                uv2 = new[] { new Vector2(.05f,.05f), new Vector2(.45f,.05f), new Vector2(.45f,.15f), new Vector2(.05f,.15f),
                    new Vector2(.55f,.05f), new Vector2(.95f,.05f), new Vector2(.95f,.15f), new Vector2(.55f,.15f) } };
            var targetMesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1,1,0), Vector3.up },
                triangles = new[] { 0,1,2, 0,2,3 }, uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up } };
            var sourceObject = new GameObject("Source"); var targetObject = new GameObject("Target");
            var modelRoot = new GameObject("Model");
            sourceObject.transform.SetParent(modelRoot.transform, false); targetObject.transform.SetParent(modelRoot.transform, false);
            targetObject.transform.localScale = new Vector3(20,1,2);
            var source = new MeshEntry { originalMesh = sourceMesh, fbxMesh = sourceMesh, repackedMesh = sourceMesh,
                repackedAtlasWidth = 128, repackedAtlasHeight = 128, renderer = sourceObject.AddComponent<MeshRenderer>() };
            var target = new MeshEntry { originalMesh = targetMesh, fbxMesh = targetMesh, lodIndex = 1,
                renderer = targetObject.AddComponent<MeshRenderer>() };
            var context = new UvToolContext(); var canvas = new UvCanvasView(); var workflow = new UvTransferWorkflow();
            try {
                workflow.OnActivate(context, canvas);
                context.LodGroup = modelRoot.AddComponent<LODGroup>();
                context.MeshEntries.Add(source); context.MeshEntries.Add(target);
                var method = typeof(UvTransferWorkflow).GetMethod("TransferTargetMesh", BindingFlags.Instance | BindingFlags.NonPublic);
                ((Task)method.Invoke(workflow, new object[] { target, new List<MeshEntry> { source }, 1, false, null, null })).GetAwaiter().GetResult();
                Assert.AreEqual(targetMesh.triangles.Length, target.originalMesh.triangles.Length, "The working mesh keeps its faces.");
                Assert.IsNotNull(target.transferredMesh);
                Assert.AreEqual(targetMesh.triangles.Length, target.transferredMesh.triangles.Length, "The published mesh keeps its faces.");
            }
            finally {
                workflow.OnDeactivate(); canvas.Cleanup();
                if (target.transferredMesh) UnityEngine.Object.DestroyImmediate(target.transferredMesh);
                if (target.originalMesh && target.originalMesh != targetMesh) UnityEngine.Object.DestroyImmediate(target.originalMesh);
                UnityEngine.Object.DestroyImmediate(sourceMesh); UnityEngine.Object.DestroyImmediate(targetMesh);
                UnityEngine.Object.DestroyImmediate(sourceObject); UnityEngine.Object.DestroyImmediate(targetObject);
                UnityEngine.Object.DestroyImmediate(modelRoot);
            }
        }

        [UnityTest]
        public IEnumerator Capture_ReplaysExactInputsAndCrossLodHintsTwice()
        {
            var sourceMesh = Quad(); var targetMesh = Quad(); var context = new UvToolContext();
            var sourceObject = new GameObject("Source child"); var targetObject = new GameObject("Target child");
            var modelRoot = new GameObject("Captured model"); context.LodGroup = modelRoot.AddComponent<LODGroup>();
            sourceObject.transform.SetParent(modelRoot.transform, false); targetObject.transform.SetParent(modelRoot.transform, false);
            sourceObject.transform.position = new Vector3(2, 3, 4);
            targetObject.transform.position = new Vector3(-3, 5, 1);
            TransferCaseCapture capture = null; Mesh output = null;
            try {
                sourceMesh.uv2 = new[] { new Vector2(.1f, .1f), new Vector2(.3f, .1f), new Vector2(.3f, .3f), new Vector2(.1f, .3f) };
                var source = new MeshEntry { originalMesh = sourceMesh, fbxMesh = sourceMesh, repackedMesh = sourceMesh, repackedAtlasWidth = 128, repackedAtlasHeight = 128 };
                var target = new MeshEntry { originalMesh = targetMesh, fbxMesh = targetMesh, lodIndex = 1 };
                source.renderer = sourceObject.AddComponent<MeshRenderer>();
                target.renderer = targetObject.AddComponent<MeshRenderer>();
                context.MeshEntries.Add(source); context.MeshEntries.Add(target); context.CaptureNextTransfer = true;
                capture = TransferCaseCapture.Begin(context, null, "Test exact capture");
                Assert.IsNotNull(capture);
                var noTrace = GroupedShellTransfer.TransferWithDiagnostics(targetMesh, sourceMesh, null, null, 128, 128, null, 1.5f);
                var pair = capture.BeforePair(source, target, sourceMesh, targetMesh, null, null, 1.5f);
                var traced = GroupedShellTransfer.TransferWithDiagnostics(targetMesh, sourceMesh, null, null, 128, 128, pair.trace, 1.5f);
                Assert.AreEqual(TransferMeshSnapshot.UvHash(noTrace.uv2), TransferMeshSnapshot.UvHash(traced.uv2));
                CollectionAssert.AreEqual(noTrace.targetShellToSourceShell, traced.targetShellToSourceShell);
                output = UnityEngine.Object.Instantiate(targetMesh); output.uv2 = traced.uv2; target.transferredMesh = output;
                capture.AfterPair(pair, target, traced);
                target.lodIndex = 2;
                var next = capture.BeforePair(source, target, sourceMesh, targetMesh, traced.overlapHints, traced.matchHints, 1.5f);
                var second = GroupedShellTransfer.TransferWithDiagnostics(targetMesh, sourceMesh, next.overlapHints, next.matchHints, 128, 128, next.trace, 1.5f);
                output.uv2 = second.uv2; capture.AfterPair(next, target, second); capture.Finish(true);
                var manifest = JsonUtility.FromJson<TransferCaseCapture.Manifest>(File.ReadAllText(Path.Combine(capture.Folder, "manifest.json")));
                Assert.AreEqual(2, manifest.schema);
                Assert.IsTrue(manifest.pairs[0].hasBoundaryTolerance);
                Assert.AreEqual(1.5f, manifest.pairs[0].BoundaryToleranceTexels);
                Assert.IsTrue(manifest.pairs[0].hasSourceTransform);
                Assert.AreEqual(source.renderer.localToWorldMatrix, manifest.pairs[0].sourceLocalToWorld);
                Assert.AreEqual(target.renderer.localToWorldMatrix, manifest.pairs[0].localToWorld);
                Assert.That(manifest.pairs[0].result?.uv2, Is.Null.Or.Empty);
                var details = TransferCaseCapture.ReadDetails<TransferCaseCapture.PairDetails>(capture.Folder, manifest.pairs[1].details);
                CollectionAssert.AreEqual(second.uv2, details.result.uv2);
                Assert.AreEqual(next.matchHints.Count, details.matchHints.Count);
                var task = TransferCaseReplay.Replay(Path.Combine(capture.Folder, "manifest.json"));
                while (!task.IsCompleted) yield return null;
                var report = task.GetAwaiter().GetResult();
                Assert.IsTrue(report.complete, report.error); Assert.AreEqual(2, report.pairs.Count);
                foreach (var replay in report.pairs) {
                    Assert.IsNull(replay.error); Assert.IsTrue(replay.baselineEqual); Assert.IsTrue(replay.repeatEqual);
                    var replayDetails = TransferCaseCapture.ReadDetails<TransferCaseReplay.PairDetails>(report.folder, replay.details);
                    Assert.AreEqual(0, replay.changedMappings); Assert.Greater(replayDetails.trace.shells.Count, 0);
                    Assert.IsNotNull(replayDetails.quality); Assert.IsNotEmpty(replayDetails.result.uv2);
                }
                Assert.Less(new FileInfo(Path.Combine(report.folder, "replay.json")).Length, 8192);
                // Schema 1 captures remain readable after the storage-format change.
                capture.Data.schema = 1;
                string legacy = Path.Combine(capture.Folder, "legacy.json");
                File.WriteAllText(legacy, JsonUtility.ToJson(capture.Data));
                task = TransferCaseReplay.Replay(legacy);
                while (!task.IsCompleted) yield return null;
                Assert.IsTrue(task.GetAwaiter().GetResult().complete);
                capture.Data.schema = 2;
                Assert.Greater(next.matchHints.Count, 0);
                string payload = Path.Combine(capture.Folder, "details", next.details + ".json");
                var payloadBytes = File.ReadAllBytes(payload); payloadBytes[0] ^= 1; File.WriteAllBytes(payload, payloadBytes);
                Assert.Throws<InvalidDataException>(() => TransferCaseCapture.ReadDetails<TransferCaseCapture.PairDetails>(capture.Folder, next.details));
                string blob = Path.Combine(capture.Folder, "meshes", pair.sourceMesh + ".bin");
                var bytes = File.ReadAllBytes(blob); bytes[bytes.Length - 1] ^= 1; File.WriteAllBytes(blob, bytes);
                Assert.Throws<InvalidDataException>(() => TransferCaseReplay.Verify(capture.Folder, pair.sourceMesh));
            }
            finally {
                capture?.Finish(true);
                if (output) UnityEngine.Object.DestroyImmediate(output);
                UnityEngine.Object.DestroyImmediate(sourceObject); UnityEngine.Object.DestroyImmediate(targetObject);
                UnityEngine.Object.DestroyImmediate(sourceMesh); UnityEngine.Object.DestroyImmediate(targetMesh);
                UnityEngine.Object.DestroyImmediate(modelRoot);
                if (capture != null && Directory.Exists(capture.Folder)) Directory.Delete(capture.Folder, true);
            }
        }

        [Test]
        public void Capture_LargeStageDiagnosticsStayOutsideTheReplayManifest()
        {
            var context = new UvToolContext { CaptureNextTransfer = true };
            var capture = TransferCaseCapture.Begin(context, null, "Large diagnostic fixture");
            try {
                var values = new float[1000000];
                for (int i = 0; i < values.Length; ++i) values[i] = 1.234567f;
                for (int stage = 0; stage < 10; ++stage) {
                    var record = new TransferCaseCapture.Stage { name = "attempt-" + stage };
                    record.meshes.Add(new TransferCaseCapture.MeshState {
                        uv0 = new TransferUvQuality { faces = values.Length, faceAnisotropy = values } });
                    capture.RecordStage(record);
                }
                capture.Finish(true);
                var file = new FileInfo(Path.Combine(capture.Folder, "manifest.json"));
                Assert.Less(file.Length, 32768);
                var manifest = JsonUtility.FromJson<TransferCaseCapture.Manifest>(File.ReadAllText(file.FullName));
                long totalDetails = 0;
                foreach (var stage in manifest.stages) {
                    var detailFile = new FileInfo(Path.Combine(capture.Folder, "details", stage.details + ".json"));
                    totalDetails += detailFile.Length;
                }
                Assert.Greater(totalDetails, TransferCaseCapture.MaxManifestBytes);
                var restored = TransferCaseCapture.ReadDetails<TransferCaseCapture.Stage>(capture.Folder, manifest.stages[1].details);
                CollectionAssert.AreEqual(values, restored.meshes[0].uv0.faceAnisotropy);
            }
            finally {
                capture?.Finish(true);
                if (capture != null && Directory.Exists(capture.Folder)) Directory.Delete(capture.Folder, true);
            }
        }

        [UnityTest]
        public IEnumerator Replay_LargePairDiagnosticsStayOutsideTheReport()
        {
            string folder = Path.Combine(Path.GetTempPath(), "MeshLab-replay-payload-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try {
                var report = new TransferCaseReplay.Report { folder = folder, complete = true };
                var values = new float[1000000];
                for (int i = 0; i < values.Length; ++i) values[i] = 1.234567f;
                for (int pair = 0; pair < 10; ++pair) {
                    var details = new TransferCaseReplay.PairDetails {
                        quality = new TransferUvQuality { faces = values.Length, faceAnisotropy = values, worstAnisotropy = pair + 1 },
                        trace = new TransferMatchTrace(),
                        result = new GroupedShellTransfer.TransferResult { uv2 = new[] { new Vector2(pair, .5f) } } };
                    var write = TransferCaseCapture.StoreDetailsAsync(folder, details);
                    while (!write.IsCompleted) yield return null;
                    report.pairs.Add(new TransferCaseReplay.PairReport { index = pair, details = write.GetAwaiter().GetResult() });
                }
                var save = TransferCaseReplay.SaveReport(report);
                while (!save.IsCompleted) yield return null;
                save.GetAwaiter().GetResult();
                string path = Path.Combine(folder, "replay.json");
                Assert.Less(new FileInfo(path).Length, 16384);
                StringAssert.DoesNotContain("faceAnisotropy", File.ReadAllText(path));
                long total = 0;
                foreach (string detail in Directory.GetFiles(Path.Combine(folder, "details"))) total += new FileInfo(detail).Length;
                Assert.Greater(total, TransferCaseCapture.MaxManifestBytes);
                var restored = TransferCaseCapture.ReadDetails<TransferCaseReplay.PairDetails>(folder, report.pairs[9].details);
                CollectionAssert.AreEqual(values, restored.quality.faceAnisotropy);
                Assert.AreEqual(10, restored.quality.worstAnisotropy);
                CollectionAssert.AreEqual(new[] { new Vector2(9, .5f) }, restored.result.uv2);
            }
            finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        }
    }
}
