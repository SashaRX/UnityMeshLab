using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using Autodesk.Fbx;
#endif

namespace SashaRX.UnityMeshLab.Tests
{
    public class FbxWriteSettingsTests
    {
        MeshLabFbxFormat previousFormat;
        string folder;

        [SetUp]
        public void SetUp()
        {
            var settings = MeshLabProjectSettings.Instance;
            previousFormat = settings.fbxFormat;
            settings.fbxFormat = MeshLabFbxFormat.Binary;
            Directory.CreateDirectory(folder = Path.Combine(Path.GetTempPath(), "meshlab-fbx-policy-" + Guid.NewGuid().ToString("N")));
        }

        [TearDown]
        public void TearDown()
        {
            var settings = MeshLabProjectSettings.Instance;
            settings.fbxFormat = previousFormat;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        [Test]
        public void NewAndOldProjectSettingsDefaultToBinary()
        {
            var settings = ScriptableObject.CreateInstance<MeshLabProjectSettings>();
            try
            {
                JsonUtility.FromJsonOverwrite("{\"savePath\":\"Assets/Existing\"}", settings);
                Assert.AreEqual(MeshLabFbxFormat.Binary, settings.fbxFormat);
                Assert.AreEqual("Assets/Existing", settings.savePath);
            }
            finally { UnityEngine.Object.DestroyImmediate(settings); }
        }

        [TestCase(MeshLabFbxFormat.Binary)]
        [TestCase(MeshLabFbxFormat.ASCII)]
        public void ProjectPolicyNeverEmbedsTextures(MeshLabFbxFormat format)
        {
            MeshLabProjectSettings.Instance.fbxFormat = format;
            var policy = FbxWriteSettings.FromProject();
            Assert.AreEqual(format == MeshLabFbxFormat.Binary, policy.Binary);
            Assert.IsFalse(policy.EmbedTextures);
        }

        [Test]
        public void ProjectOutputOptionsSurviveTheSettingsFileRoundTrip()
        {
            var settings = ScriptableObject.CreateInstance<MeshLabProjectSettings>();
            UnityEngine.Object[] loaded = null;
            try
            {
                settings.fbxFormat = MeshLabFbxFormat.ASCII;
                string path = Path.Combine(folder, "settings.asset");
                UnityEditorInternal.InternalEditorUtility.SaveToSerializedFileAndForget(new UnityEngine.Object[] { settings }, path, true);
                loaded = UnityEditorInternal.InternalEditorUtility.LoadSerializedFileAndForget(path);
                var restored = (MeshLabProjectSettings)loaded[0];
                Assert.AreEqual(MeshLabFbxFormat.ASCII, restored.fbxFormat);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(settings);
                if (loaded != null) foreach (var item in loaded) UnityEngine.Object.DestroyImmediate(item);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void BinaryMediaDiscoverySkipsLargeGeometryPayloads(bool wide)
        {
            string path = Path.Combine(folder, "large-binary.fbx");
            using (var file = File.Create(path))
                WriteLargeBinaryMediaFixture(file, wide, 20 * 1024 * 1024);
            using var stream = new BoundedReadStream(File.OpenRead(path));
            AssertBinaryMediaDiscovery(stream);
        }

        [Test]
        public void BinaryMediaDiscoveryUses64BitOffsetsBeyondTwoGiB()
        {
            using var fixture = new VirtualFixtureStream();
            WriteLargeBinaryMediaFixture(fixture, true, 3L * 1024 * 1024 * 1024);
            using var stream = new BoundedReadStream(fixture);
            AssertBinaryMediaDiscovery(stream);
            Assert.Greater(stream.Length, int.MaxValue);
        }

        static void WriteLargeBinaryMediaFixture(Stream file, bool wide, long payload)
        {
            using (var writer = new System.IO.BinaryWriter(file, System.Text.Encoding.UTF8, true))
            {
                writer.Write(System.Text.Encoding.ASCII.GetBytes("Kaydara FBX Binary  \0\x1a\0"));
                writer.Write(wide ? 7500 : 7400);
                long objects = BeginMediaFixtureNode(writer, "Objects", wide);
                long geometry = BeginMediaFixtureNode(writer, "Geometry", wide, payload);
                file.Position += payload;
                FinishMediaFixtureNode(writer, geometry, wide);
                long texture = BeginMediaFixtureNode(writer, "Texture", wide);
                WriteMediaFixtureProperty(writer, "FileName", "authoring/map.png", wide);
                WriteMediaFixtureProperty(writer, "RelativeFilename", "maps/map.png", wide);
                FinishMediaFixtureNode(writer, texture, wide);
                long video = BeginMediaFixtureNode(writer, "Video", wide);
                WriteMediaFixtureProperty(writer, "Filename", "authoring/video.png", wide);
                WriteMediaFixtureProperty(writer, "RelativeFilename", "maps/video.png", wide);
                FinishMediaFixtureNode(writer, video, wide);
                FinishMediaFixtureNode(writer, objects, wide);
            }
        }

        static long BeginMediaFixtureNode(System.IO.BinaryWriter writer, string name, bool wide, long propertiesLength = 0)
        {
            long start = writer.BaseStream.Position;
            if (wide) { writer.Write(0L); writer.Write(propertiesLength == 0 ? 0L : 1L); writer.Write(propertiesLength); }
            else { writer.Write(0U); writer.Write(propertiesLength == 0 ? 0U : 1U); writer.Write((uint)propertiesLength); }
            writer.Write((byte)name.Length); writer.Write(System.Text.Encoding.ASCII.GetBytes(name));
            return start;
        }

        static void FinishMediaFixtureNode(System.IO.BinaryWriter writer, long start, bool wide)
        {
            long end = writer.BaseStream.Position;
            writer.BaseStream.Position = start;
            if (wide) writer.Write(end); else writer.Write((uint)end);
            writer.BaseStream.Position = end;
        }

        static void WriteMediaFixtureProperty(System.IO.BinaryWriter writer, string name, string value, bool wide)
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(value);
            long start = BeginMediaFixtureNode(writer, name, wide, 5 + bytes.Length);
            writer.Write((byte)'S'); writer.Write(bytes.Length); writer.Write(bytes);
            FinishMediaFixtureNode(writer, start, wide);
        }

        [Test]
        public void AsciiMediaDiscoveryStreamsLongGeometryAndQuotedBraces()
        {
            string path = Path.Combine(folder, "large-ascii.fbx");
            using (var writer = new StreamWriter(path))
            {
                writer.Write("Objects: {\nGeometry: 1, \"Geometry::mesh {quoted}\", \"Mesh\" {\nVertices: *10000000 {\na: ");
                string chunk = new string('7', 4096);
                for (int i = 0; i < 5120; i++) writer.Write(chunk);
                writer.Write("\n}\n}\n; Comment with ignored braces } {\nTexture: 2, \"Texture::map\", \"\" {\nFileName: \"authoring/map.png\"\nRelativeFilename: \"maps/map.png\"\n}\n");
                writer.Write("Video: 3, \"Video::map\", \"Clip\" {\nFilename: \"authoring/video.png\"\nRelativeFilename: \"maps/video.png\"\n}\n}\n");
            }
            AssertBoundedMediaDiscovery(path);
            using var reader = new StreamingOnlyFileReader(path);
            var references = new List<(string filename, string relative)>();
            FbxUvSetNames.ReadAsciiMedia(reader, references);
            Assert.AreEqual(2, references.Count);
        }

        static void AssertBoundedMediaDiscovery(string path)
        {
            using var stream = new BoundedReadStream(File.OpenRead(path));
            var references = FbxUvSetNames.ReadMediaReferences(stream);
            CollectionAssert.AreEqual(new[] { ("authoring/map.png", "maps/map.png"), ("authoring/video.png", "maps/video.png") }, references);
        }

        static void AssertBinaryMediaDiscovery(BoundedReadStream stream)
        {
            var references = FbxUvSetNames.ReadMediaReferences(stream);
            CollectionAssert.AreEqual(new[] { ("authoring/map.png", "maps/map.png"), ("authoring/video.png", "maps/video.png") }, references);
            Assert.Less(stream.BytesRead, 4096, "Binary geometry payloads must be skipped by their record offsets.");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void BinaryMediaDiscoveryReadsPathProperties(bool wide)
        {
            using var file = new MemoryStream();
            using (var writer = new BinaryWriter(file, System.Text.Encoding.UTF8, true))
            {
                writer.Write(System.Text.Encoding.ASCII.GetBytes("Kaydara FBX Binary  \0\x1a\0"));
                writer.Write(wide ? 7500 : 7400);
                long objects = BeginMediaFixtureNode(writer, "Objects", wide);
                long video = BeginMediaFixtureNode(writer, "Video", wide);
                long properties = BeginMediaFixtureNode(writer, "Properties70", wide);
                WriteMediaFixturePath(writer, "Path", "authoring/map.png", wide);
                WriteMediaFixturePath(writer, "RelPath", "maps/map.png", wide);
                FinishMediaFixtureNode(writer, properties, wide);
                FinishMediaFixtureNode(writer, video, wide);
                FinishMediaFixtureNode(writer, objects, wide);
            }
            CollectionAssert.AreEqual(new[] { ("authoring/map.png", "maps/map.png") }, FbxUvSetNames.ReadMediaReferences(file));
        }

        static void WriteMediaFixturePath(BinaryWriter writer, string name, string value, bool wide)
        {
            string[] values = { name, "KString", "XRefUrl", "", value };
            long size = values.Sum(s => 5L + System.Text.Encoding.UTF8.GetByteCount(s));
            long start = BeginMediaFixtureNode(writer, "P", wide, size);
            foreach (string item in values)
            {
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(item);
                writer.Write((byte)'S'); writer.Write(bytes.Length); writer.Write(bytes);
            }
            long end = writer.BaseStream.Position;
            writer.BaseStream.Position = start + (wide ? 8 : 4);
            if (wide) writer.Write(5L); else writer.Write(5U);
            writer.BaseStream.Position = end;
            FinishMediaFixtureNode(writer, start, wide);
        }

        [Test]
        public void AsciiMediaDiscoveryReadsLongPathProperties()
        {
            string path = "authoring/" + new string('x', 600) + "/map.png";
            string text = "Objects: {\nVideo: 1, \"Video::map\", \"Clip\" {\nProperties70: {\n"
                + "P: \"Path\", \"KString\", \"XRefUrl\", \"\", \"" + path + "\"\n"
                + "P: \"RelPath\", \"KString\", \"XRefUrl\", \"\", \"maps/map.png\"\n}\n}\n}\n";
            using var file = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));
            CollectionAssert.AreEqual(new[] { (path, "maps/map.png") }, FbxUvSetNames.ReadMediaReferences(file));
        }

        sealed class VirtualFixtureStream : Stream
        {
            readonly Dictionary<long, byte[]> records = new Dictionary<long, byte[]>();
            long length;
            public override bool CanRead => true;
            public override bool CanWrite => true;
            public override bool CanSeek => true;
            public override long Length => length;
            public override long Position { get; set; }
            public override int Read(byte[] buffer, int offset, int count)
            {
                int read = (int)Math.Min(count, Math.Max(0, length - Position));
                Array.Clear(buffer, offset, read);
                foreach (var record in records)
                {
                    long start = Math.Max(Position, record.Key), end = Math.Min(Position + read, record.Key + record.Value.Length);
                    if (end > start) Array.Copy(record.Value, (int)(start - record.Key), buffer, offset + (int)(start - Position), (int)(end - start));
                }
                Position += read; return read;
            }
            public override void Write(byte[] buffer, int offset, int count)
            {
                var copy = new byte[count]; Array.Copy(buffer, offset, copy, 0, count);
                records[Position] = copy; Position += count; length = Math.Max(length, Position);
            }
            public override long Seek(long offset, SeekOrigin origin)
            {
                Position = (origin == SeekOrigin.Begin ? 0 : origin == SeekOrigin.Current ? Position : length) + offset;
                return Position;
            }
            public override void Flush() { }
            public override void SetLength(long value) { length = value; }
        }

        sealed class StreamingOnlyFileReader : StreamReader
        {
            internal StreamingOnlyFileReader(string path) : base(path) { }
            public override string ReadLine() => throw new InvalidOperationException("Giant geometry lines must not be read as strings.");
            public override string ReadToEnd() => throw new InvalidOperationException("The entire source must not be read as a string.");
        }

        sealed class BoundedReadStream : Stream
        {
            readonly Stream source;
            internal long BytesRead;
            internal BoundedReadStream(Stream source) { this.source = source; }
            public override bool CanRead => true;
            public override bool CanWrite => false;
            public override bool CanSeek => true;
            public override long Length => source.Length;
            public override long Position { get => source.Position; set => source.Position = value; }
            public override int Read(byte[] buffer, int offset, int count)
            {
                Assert.LessOrEqual(count, 4096, "Read requests must stay bounded regardless of source length.");
                int read = source.Read(buffer, offset, count); BytesRead += read; return read;
            }
            public override long Seek(long offset, SeekOrigin origin) => source.Seek(offset, origin);
            public override void Flush() { }
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            protected override void Dispose(bool disposing) { if (disposing) source.Dispose(); base.Dispose(disposing); }
        }

        [Test]
        public void ASaveWaitsForTheTemporaryFileOfOneThatWasStopped()
        {
            string target = Path.Combine(folder, "output.fbx"), temporary = target + ".tmp";
            using var stop = new System.Threading.CancellationTokenSource();
            FbxExport.WriteTemporary(temporary, path =>
            {
                File.WriteAllText(path, "half written");
                Assert.IsTrue(FbxExport.StillWritten(target));
                Assert.Throws<IOException>(() => FbxExport.ReplaceAtomically(target, _ => Assert.Fail("two saves would write one temporary file")));
                stop.Cancel();
            }, stop.Token);
            Assert.IsFalse(File.Exists(temporary), "a stopped save's file goes once it is written");
            Assert.IsFalse(FbxExport.StillWritten(target));
        }

        // The stop can come between the worker's look for one and its write. The next save has begun by then and writes that file.
        [Test]
        public void ASaveStoppedJustBeforeItsWriteLeavesTheNextSavesTemporaryFileAlone()
        {
            string target = Path.Combine(folder, "output.fbx"), temporary = target + ".tmp";
            File.WriteAllText(temporary, "of the next save");
            FbxExport.WriteTemporary(temporary, _ => Assert.Fail("two saves would write one temporary file"), new System.Threading.CancellationToken(true));
            Assert.AreEqual("of the next save", File.ReadAllText(temporary));
            Assert.IsFalse(FbxExport.StillWritten(target));
        }

        // The editor is free between the steps of a write: only what the write itself does to the .meta is put back.
        [Test]
        public void ImportSettingsAppliedWhileTheFileIsWrittenInStepsAreKept()
        {
            const string applied = "guid: 1\nglobalScale: 2";
            string target = Path.Combine(folder, "output.fbx"), meta = target + ".meta";
            File.WriteAllText(target, "; FBX 7.4.0 project file\noriginal");
            File.WriteAllText(meta, "guid: 1");
            IEnumerator<float> Write(string temporary)
            {
                yield return .5f;
                File.WriteAllText(temporary, "; FBX 7.4.0 project file\nreplaced");
                File.WriteAllText(meta, "of the exporter");
            }
            using (var steps = FbxExport.ReplaceAtomicallySteps(target, Write))
            {
                Assert.IsTrue(steps.MoveNext());
                File.WriteAllText(meta, applied);
                Assert.IsFalse(steps.MoveNext());
            }
            StringAssert.EndsWith("replaced", File.ReadAllText(target));
            Assert.AreEqual(applied, File.ReadAllText(meta));
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        [Test]
        public void MissingForeignAbsoluteMediaReferencesRemainAuthored()
        {
            string source = Path.Combine(folder, "source"), scratch = Path.Combine(folder, "scratch");
            Directory.CreateDirectory(source); Directory.CreateDirectory(scratch);
            string[] foreign = Path.DirectorySeparatorChar == '/' ? new[] { @"C:\maps\albedo.png", "D:/maps/albedo.png", @"\\server\share\albedo.png", "//server/share/albedo.png" }
                : new[] { "/Volumes/maps/albedo.png", "/home/author/maps/albedo.png" };
            var lookup = new FbxExternalMedia.PathLookup();
            var none = new Dictionary<string, string>();
            foreach (string authored in foreign)
            foreach (var pair in new[] { (authored, (string)null), ((string)null, authored) })
            {
                var references = new List<(string, string)> { pair };
                var original = FbxExternalMedia.SourcePaths(references, source, lookup);
                var resolved = FbxExternalMedia.ResolveBinaryPaths(pair, scratch, source, none, original, false, lookup);
                CollectionAssert.AreEqual(new[] { authored }, resolved.Values);
                Assert.Throws<IOException>(() => FbxExternalMedia.ResolveBinaryPaths(pair, scratch, source, none, original, true, lookup));
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void BinaryForeignMediaRewriteKeepsTheAuthoredRoot(bool wide)
        {
            string input = Path.Combine(folder, "foreign-stage.fbx"), output = Path.Combine(folder, "foreign-rewrite.fbx");
            using (var file = File.Create(input)) WriteLargeBinaryMediaFixture(file, wide, 0);
            string foreign = Path.DirectorySeparatorChar == '/' ? @"C:\maps\albedo.png" : "/Volumes/maps/albedo.png";
            var paths = new List<IReadOnlyDictionary<string, string>>();
            foreach (string name in new[] { "map", "video" })
                paths.Add(new Dictionary<string, string> {
                    [Path.Combine(folder, "authoring", name + ".png")] = foreign,
                    [Path.Combine(folder, "maps", name + ".png")] = foreign });
            using (var source = File.OpenRead(input))
            using (var saved = File.Create(output)) FbxExternalMedia.RewriteBinary(source, saved, paths, folder, output, new FbxExternalMedia.PathLookup());
            foreach (var reference in FbxUvSetNames.ReadMediaReferences(output))
            {
                Assert.AreEqual(foreign, reference.filename);
                Assert.AreEqual(foreign, reference.relative);
            }
        }

        [Test]
        public void SdkSaveKeepsAnUnavailableForeignAbsoluteTextureReference()
        {
            string source = Source(false, external: true);
            string foreign = Path.DirectorySeparatorChar == '/' ? @"C:\maps\albedo.png" : "/Volumes/maps/albedo.png";
            string quoted = "\"" + foreign + "\"";
            string text = Regex.Replace(File.ReadAllText(source), "\"[^\"]*map\\.png\"", _ => quoted);
            File.WriteAllText(source, text);
            var before = FbxUvSetNames.ReadMediaReferences(source);
            Assert.IsNotEmpty(before);
            foreach (var reference in before) Assert.AreEqual(foreign, reference.filename);
            string destination = Path.Combine(folder, "variant"); Directory.CreateDirectory(destination);
            string output = Path.Combine(destination, "foreign-output.fbx");
            using (var document = FbxSourceDocument.Load(source)) document.SaveAtomic(output);
            var after = FbxUvSetNames.ReadMediaReferences(output);
            Assert.IsNotEmpty(after);
            foreach (var reference in after) Assert.AreEqual(foreign, reference.filename);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void BinaryFilenameRewriteStreamsOpaqueGeometryAndUpdatesOffsets(bool wide)
        {
            const int payload = 20 * 1024 * 1024;
            string input = Path.Combine(folder, "stage.fbx"), output = Path.Combine(folder, "rewrite.fbx");
            long geometryStart = 27 + 2 * (wide ? 25 : 13) + "Objects".Length + "Geometry".Length;
            using (var file = File.Create(input))
            {
                WriteLargeBinaryMediaFixture(file, wide, payload);
                file.Position = geometryStart + payload - 20;
                file.Write(new byte[] { 3, 5, 7, 11 }, 0, 4);
            }
            var paths = new List<IReadOnlyDictionary<string, string>>();
            var expected = new List<(string, string)>();
            foreach (string name in new[] { "map", "video" })
            {
                string destination = Path.Combine(folder, "durable", name + "-a-longer-filename.png");
                paths.Add(new Dictionary<string, string> {
                    [Path.Combine(folder, "authoring", name + ".png")] = destination,
                    [Path.Combine(folder, "maps", name + ".png")] = destination });
                expected.Add((destination.Replace('\\', '/'), Path.GetRelativePath(folder, destination).Replace('\\', '/')));
            }
            using (var source = new BoundedReadStream(File.OpenRead(input)))
            using (var saved = File.Create(output)) FbxExternalMedia.RewriteBinary(source, saved, paths, folder, output, new FbxExternalMedia.PathLookup());
            CollectionAssert.AreEqual(expected, FbxUvSetNames.ReadMediaReferences(output));
            CollectionAssert.AreEqual(PayloadHash(input, geometryStart, payload), PayloadHash(output, geometryStart, payload));
        }

        static byte[] PayloadHash(string path, long offset, int length)
        {
            using var hash = System.Security.Cryptography.SHA256.Create();
            using var stream = File.OpenRead(path); stream.Position = offset;
            var buffer = new byte[4096];
            while (length > 0)
            {
                int read = stream.Read(buffer, 0, Math.Min(length, buffer.Length));
                Assert.Greater(read, 0); hash.TransformBlock(buffer, 0, read, buffer, 0); length -= read;
            }
            hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0); return hash.Hash;
        }

        string Source(bool binary, bool embedded = false, bool external = false, string mediaName = "map.png")
        {
            string path = Path.Combine(folder, "source.fbx");
            using var manager = FbxManager.Create();
            var io = FbxIOSettings.Create(manager, Globals.IOSROOT); manager.SetIOSettings(io);
            io.SetBoolProp(Globals.EXP_FBX_EMBEDDED, embedded);
            var scene = FbxScene.Create(manager, "Source");
            var mesh = FbxMesh.Create(scene, "Quad_LOD0");
            mesh.InitControlPoints(4);
            var points = new[] { new FbxVector4(.123456789012345, 0, 0), new FbxVector4(1, 0, 0), new FbxVector4(1, 1, 0), new FbxVector4(0, 1, 0) };
            for (int i = 0; i < points.Length; i++) mesh.SetControlPointAt(points[i], i);
            mesh.BeginPolygon(); for (int i = 0; i < 4; i++) mesh.AddPolygon(i); mesh.EndPolygon();
            var topology = new FbxLayerChannels.Topology(mesh);
            FbxLayerChannels.WriteUv(mesh, 0, topology, Enumerable.Repeat(.234567890123456, 8).ToArray(), Enumerable.Repeat(true, 4).ToArray());
            FbxLayerChannels.WriteColor(mesh, topology, Enumerable.Repeat(.345678901234567, 16).ToArray(), Enumerable.Repeat(true, 4).ToArray());
            var node = FbxNode.Create(scene, "Quad_LOD0"); node.SetNodeAttribute(mesh); scene.GetRootNode().AddChild(node);
            if (embedded || external)
            {
                var texture = new Texture2D(2, 2);
                try { File.WriteAllBytes(Path.Combine(folder, mediaName), texture.EncodeToPNG()); }
                finally { UnityEngine.Object.DestroyImmediate(texture); }
                node.AddMaterial(FbxStructureEdit.NewMaterial(scene, "M_Quad", 1, 1, 1, "T_Quad_Albedo",
                    Path.Combine(folder, external ? "missing/" + mediaName : mediaName), mediaName, null));
            }
            using var exporter = FbxExporter.Create(manager, "Source");
            int format = new FbxWriteSettings(binary, embedded).WriterFormat(manager);
            Assert.IsTrue(exporter.Initialize(path, format, io) && exporter.SetFileExportVersion("FBX201400") && exporter.Export(scene));
            return path;
        }

        [TestCase(false, MeshLabFbxFormat.Binary)]
        [TestCase(true, MeshLabFbxFormat.Binary)]
        [TestCase(false, MeshLabFbxFormat.ASCII)]
        [TestCase(true, MeshLabFbxFormat.ASCII)]
        public void DocumentPolicyChangesContainerWithoutRebuildingPolygons(bool inputBinary, MeshLabFbxFormat outputFormat)
        {
            MeshLabProjectSettings.Instance.fbxFormat = outputFormat;
            string output = Path.Combine(folder, "output.fbx");
            using (var document = FbxSourceDocument.Load(Source(inputBinary))) document.Save(output);
            using (var document = FbxSourceDocument.Load(output))
            {
                Assert.AreEqual(outputFormat == MeshLabFbxFormat.Binary, document.Binary);
                Assert.IsFalse(document.EmbedsMedia);
                Assert.AreEqual((7, 4), (document.Major, document.Minor));
                Assert.AreEqual(4, document.Meshes[0].GetPolygonSize(0), "an authored quad remains a quad");
                Assert.AreEqual(4, document.Meshes[0].GetControlPointsCount());
            }
        }

        [TestCase(MeshLabFbxFormat.Binary)]
        [TestCase(MeshLabFbxFormat.ASCII)]
        public void RemovingEmbeddedMediaKeepsExternalMapsAfterDocumentDisposal(MeshLabFbxFormat outputFormat)
        {
            string source = Source(true, embedded: true);
            File.Delete(Path.Combine(folder, "map.png"));
            MeshLabProjectSettings.Instance.fbxFormat = outputFormat;
            string output = Path.Combine(folder, "external.fbx");
            using (var document = FbxSourceDocument.Load(source))
            {
                Assert.IsTrue(document.EmbedsMedia);
                document.SaveAtomic(output);
            }
            using (var document = FbxSourceDocument.Load(output))
            {
                Assert.IsFalse(document.EmbedsMedia);
                Assert.AreEqual(4, document.Meshes[0].GetPolygonSize(0));
                var mesh = document.Meshes[0];
                Assert.AreEqual(.123456789012345, mesh.GetControlPointAt(0).X, 1e-12);
                var topology = new FbxLayerChannels.Topology(mesh);
                foreach (double value in FbxLayerChannels.ReadUv(FbxLayerChannels.UvElements(mesh)[0], topology))
                    Assert.AreEqual(.234567890123456, value, 1e-12);
                foreach (double value in FbxLayerChannels.ReadColor(FbxLayerChannels.ColorElement(mesh), topology))
                    Assert.AreEqual(.345678901234567, value, 1e-12);
                string inspection = Path.Combine(folder, "inspection.fbx");
                document.ExportScene(document.Scene, inspection, new FbxWriteSettings(false, false).WriterFormat(document.Manager), document.Manager.GetIOSettings());
                var names = Regex.Matches(File.ReadAllText(inspection), "(?m)^\\s*(?:FileName|Filename):\\s*\"([^\"]+)\"")
                    .Cast<Match>().Select(m => m.Groups[1].Value).ToArray();
                Assert.IsNotEmpty(names);
                foreach (string name in names)
                {
                    Assert.IsTrue(File.Exists(name), name);
                    StringAssert.Contains("external.fbm", name, "uses the final filename, never the atomic .tmp or disposable extraction folder");
                }
            }
        }

        // An edit of the polygons writes the document out and reads it back: its maps are taken out of that file again.
        [TestCase(false)]
        [TestCase(true)]
        public void MapsOfAFileWhosePolygonsWereEditedAreNamedWhereTheSavePutThem(bool twice)
        {
            string source = Source(true, embedded: true), output = Path.Combine(folder, "output.fbx");
            File.Delete(Path.Combine(folder, "map.png"));
            var made = new FbxSourceDocument.MediaOwnership();
            using (var document = FbxSourceDocument.Load(source))
            {
                document.SplitPolygons(new Dictionary<int, FbxPolygonSplit>
                    { [0] = new FbxPolygonSplit { sizes = new[] { 3, 3 }, corners = new[] { 0, 1, 2, 0, 2, 3 }, polygons = new[] { 0, 0 }, splitCount = 1 } });
                if (twice) document.SmoothFromNormals(document.Meshes.ToList());
                Assert.AreEqual(2, document.Meshes[0].GetPolygonCount());
                document.SaveAtomic(output, made);
            }
            var references = FbxUvSetNames.ReadMediaReferences(output);
            Assert.IsNotEmpty(references);
            foreach (var (filename, relative) in references)
            {
                if (!string.IsNullOrEmpty(filename)) Assert.IsTrue(File.Exists(filename), filename);
                if (!string.IsNullOrEmpty(relative)) Assert.IsTrue(File.Exists(Path.Combine(folder, relative)), relative);
                StringAssert.Contains("output.fbm", filename + relative);
            }
            Assert.AreEqual(1, Directory.GetFiles(Path.Combine(folder, "output.fbm"), "*", SearchOption.AllDirectories).Length, "one map, one file");
            Assert.AreEqual(1, made.files.Count, "made once, so a rollback removes it once");
        }

        [Test]
        public void MapsTakenOutTwiceShareOnePlaceBesideTheFile()
        {
            string scratch = Path.Combine(folder, "scratch"), output = Path.Combine(folder, "output.fbx");
            foreach (string media in new[] { "input.fbm", "split.fbm" })
            {
                Directory.CreateDirectory(Path.Combine(scratch, media));
                File.WriteAllBytes(Path.Combine(scratch, media, "map.png"), new byte[] { 1, 2, 3 });
            }
            var maps = FbxExternalMedia.EmbeddedMaps(scratch, output);
            CollectionAssert.AreEquivalent(new[] { "input.fbm", "split.fbm" }, maps.Select(map => Path.GetFileName(Path.GetDirectoryName(map.file))));
            Assert.AreEqual(1, maps.Select(map => map.output).Distinct().Count());
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void MediaSaveKeepsGeometryDoublesBitForBit(bool embedded, bool probe)
        {
            string source = Source(true, embedded: embedded, external: !embedded);
            string output = Path.Combine(folder, "exact.fbx");
            using var document = FbxSourceDocument.Load(source);
            var mesh = document.Meshes[0];
            double precise = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(.234567890123456) + 1);
            mesh.SetControlPointAt(new FbxVector4(precise, precise, precise), 0);
            var topology = new FbxLayerChannels.Topology(mesh);
            FbxLayerChannels.WriteUv(mesh, 0, topology, Enumerable.Repeat(precise, 8).ToArray(), Enumerable.Repeat(true, 4).ToArray());
            FbxLayerChannels.WriteColor(mesh, topology, Enumerable.Repeat(precise, 16).ToArray(), Enumerable.Repeat(true, 4).ToArray());
            long[] before = GeometryBits(mesh);
            if (probe) document.SaveForImport(output); else document.SaveAtomic(output);
            using var saved = FbxSourceDocument.Load(output);
            CollectionAssert.AreEqual(before, GeometryBits(saved.Meshes[0]));
            Assert.AreEqual(embedded && probe, saved.EmbedsMedia);
        }

        static long[] GeometryBits(FbxMesh mesh)
        {
            var values = new List<double>();
            for (int i = 0; i < mesh.GetControlPointsCount(); i++)
            {
                var point = mesh.GetControlPointAt(i); values.Add(point.X); values.Add(point.Y); values.Add(point.Z);
            }
            var topology = new FbxLayerChannels.Topology(mesh);
            foreach (var element in FbxLayerChannels.UvElements(mesh)) values.AddRange(FbxLayerChannels.ReadUv(element, topology));
            values.AddRange(FbxLayerChannels.ReadColor(FbxLayerChannels.ColorElement(mesh), topology));
            return values.Select(BitConverter.DoubleToInt64Bits).ToArray();
        }

        [Test]
        public void TemporaryProbeKeepsAvailableEmbeddedMediaDespiteStaleExternalMap()
        {
            string source = Source(true, embedded: true), mixed = Path.Combine(folder, "mixed.fbx");
            using (var document = FbxSourceDocument.Load(source))
            {
                document.Scene.GetRootNode().GetChild(0).AddMaterial(FbxStructureEdit.NewMaterial(document.Scene,
                    "M_Missing", 1, 1, 1, "T_Missing", Path.Combine(folder, "missing.png"), "missing.png", null));
                document.Manager.GetIOSettings().SetBoolProp(Globals.EXP_FBX_EMBEDDED, true);
                document.ExportScene(document.Scene, mixed, new FbxWriteSettings(true, true).WriterFormat(document.Manager), document.Manager.GetIOSettings());
            }
            File.Delete(Path.Combine(folder, "map.png"));
            using var loaded = FbxSourceDocument.Load(mixed);
            Assert.IsTrue(loaded.EmbedsMedia);
            string probe = Path.Combine(folder, "probe.fbx");
            Assert.DoesNotThrow(() => loaded.SaveForImport(probe));
            using (var saved = FbxSourceDocument.Load(probe)) Assert.IsTrue(saved.EmbedsMedia);
        }

        // Windows does not delete a read-only file: the document's own copy must not be one.
        [Test]
        public void AReadOnlyFileIsReadAndItsScratchFolderGoesWithTheDocument()
        {
            string source = Source(true, embedded: true);
            // This document's own folder: another editor on the machine may have documents open in the same temporary folder.
            var folderOf = typeof(FbxSourceDocument).GetField("scratch", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            File.SetAttributes(source, File.GetAttributes(source) | FileAttributes.ReadOnly);
            try
            {
                string scratch;
                using (var document = FbxSourceDocument.Load(source))
                {
                    scratch = (string)folderOf.GetValue(document);
                    Assert.IsTrue(Directory.Exists(scratch));
                }
                Assert.IsFalse(Directory.Exists(scratch));
                Assert.AreNotEqual(0, (int)(File.GetAttributes(source) & FileAttributes.ReadOnly), "the file itself stays read-only");
            }
            finally { File.SetAttributes(source, FileAttributes.Normal); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ExternalSourceVariantKeepsOriginalMediaAfterScratchDisposal(bool binary)
        {
            string source = Source(binary, external: true), originalMap = Path.Combine(folder, "map.png");
            byte[] bytes = File.ReadAllBytes(originalMap);
            string relocated = Path.Combine(folder, "relocated"); Directory.CreateDirectory(Path.Combine(relocated, "missing"));
            string map = Path.Combine(relocated, "missing", "map.png"); File.WriteAllBytes(map, bytes);
            string relocatedSource = Path.Combine(relocated, "source.fbx"); File.Move(source, relocatedSource); File.Delete(originalMap);
            string destination = Path.Combine(folder, "variant"); Directory.CreateDirectory(destination);
            string output = Path.Combine(destination, "output.fbx");
            using (var document = FbxSourceDocument.Load(relocatedSource)) document.SaveAtomic(output);
            var references = FbxUvSetNames.ReadMediaReferences(output);
            Assert.IsNotEmpty(references);
            foreach (var reference in references)
            {
                if (!string.IsNullOrEmpty(reference.filename))
                    Assert.AreEqual(Path.GetFullPath(map), Path.GetFullPath(reference.filename.Replace('/', Path.DirectorySeparatorChar)));
                if (!string.IsNullOrEmpty(reference.relative))
                    Assert.AreEqual(Path.GetFullPath(map), Path.GetFullPath(Path.Combine(destination, reference.relative.Replace('/', Path.DirectorySeparatorChar))));
            }
            using var saved = FbxSourceDocument.Load(output);
            Assert.IsFalse(saved.EmbedsMedia); Assert.AreEqual(4, saved.Meshes[0].GetPolygonSize(0));
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(map));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MissingExternalVariantKeepsReferenceToOriginalDirectory(bool binary)
        {
            string source = Source(binary, external: true), originalMap = Path.Combine(folder, "map.png");
            byte[] bytes = File.ReadAllBytes(originalMap);
            string relocated = Path.Combine(folder, "relocated"); Directory.CreateDirectory(relocated);
            string moved = Path.Combine(relocated, "source.fbx"); File.Move(source, moved); File.Delete(originalMap);
            string map = Path.Combine(relocated, "missing", "map.png");
            string destination = Path.Combine(folder, "variant"); Directory.CreateDirectory(destination);
            string output = Path.Combine(destination, "output.fbx");
            using (var document = FbxSourceDocument.Load(moved)) document.SaveAtomic(output);
            Assert.IsFalse(File.Exists(map), "the texture is absent during save-as");
            var references = FbxUvSetNames.ReadMediaReferences(output);
            Assert.IsNotEmpty(references);
            foreach (var reference in references)
            {
                if (!string.IsNullOrEmpty(reference.filename))
                    Assert.AreEqual(Path.GetFullPath(map), Path.GetFullPath(reference.filename.Replace('/', Path.DirectorySeparatorChar)));
                if (!string.IsNullOrEmpty(reference.relative))
                    Assert.AreEqual(Path.GetFullPath(map), Path.GetFullPath(Path.Combine(destination, reference.relative.Replace('/', Path.DirectorySeparatorChar))));
            }
            Directory.CreateDirectory(Path.GetDirectoryName(map)); File.WriteAllBytes(map, bytes);
            foreach (var reference in references)
                if (!string.IsNullOrEmpty(reference.filename)) CollectionAssert.AreEqual(bytes, File.ReadAllBytes(reference.filename));
        }

        [Test]
        public void EmbeddedActiveFileIsRefusedBeforeExternalization()
        {
            string payload = Path.Combine(folder, "map.cs"), embedded = Path.Combine(folder, "active.fbx");
            File.WriteAllText(payload, "// inert test fixture; no executable declarations\n");
            using (var document = FbxSourceDocument.Load(Source(true)))
            {
                document.Scene.GetRootNode().GetChild(0).AddMaterial(FbxStructureEdit.NewMaterial(document.Scene,
                    "M_Active", 1, 1, 1, "T_Active", payload, "map.cs", null));
                document.Manager.GetIOSettings().SetBoolProp(Globals.EXP_FBX_EMBEDDED, true);
                document.ExportScene(document.Scene, embedded, new FbxWriteSettings(true, true).WriterFormat(document.Manager), document.Manager.GetIOSettings());
            }
            File.Delete(payload);
            using var loaded = FbxSourceDocument.Load(embedded);
            Assert.IsTrue(loaded.EmbedsMedia, "SDK accepts an inert .cs file as embedded texture content");
            string output = Path.Combine(folder, "output.fbx"); byte[] before = { 2, 3, 5 }; File.WriteAllBytes(output, before);
            Assert.Throws<IOException>(() => loaded.SaveAtomic(output));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(output));
            Assert.IsFalse(Directory.Exists(Path.Combine(folder, "output.fbm")), "no importable media is created");
        }

        [Test]
        public void PathOnlyExternalMediaSurvivesVariantSave()
        {
            string source = Source(false, external: true);
            string text = File.ReadAllText(source);
            StringAssert.Contains("P: \"Path\"", text);
            text = Regex.Replace(text, "(?m)^\\s*(?:FileName|Filename|RelativeFilename):[^\\r\\n]*\\r?\\n", "");
            File.WriteAllText(source, text);
            byte[] bytes = File.ReadAllBytes(Path.Combine(folder, "map.png"));
            string relocated = Path.Combine(folder, "relocated"); Directory.CreateDirectory(Path.Combine(relocated, "missing"));
            string map = Path.Combine(relocated, "missing/map.png"); File.WriteAllBytes(map, bytes);
            string moved = Path.Combine(relocated, "source.fbx"); File.Move(source, moved); File.Delete(Path.Combine(folder, "map.png"));
            string destination = Path.Combine(folder, "variant"); Directory.CreateDirectory(destination);
            string output = Path.Combine(destination, "output.fbx");
            using (var document = FbxSourceDocument.Load(moved)) document.SaveAtomic(output);
            var references = FbxUvSetNames.ReadMediaReferences(output);
            Assert.IsTrue(references.Any(r => !string.IsNullOrEmpty(r.filename)), "saved source must still reference its map");
            foreach (var reference in references.Where(r => !string.IsNullOrEmpty(r.filename)))
                Assert.AreEqual(Path.GetFullPath(map), Path.GetFullPath(reference.filename.Replace('/', Path.DirectorySeparatorChar)));
            using var saved = FbxSourceDocument.Load(output);
            Assert.AreEqual(4, saved.Meshes[0].GetPolygonSize(0));
            Assert.IsFalse(saved.EmbedsMedia);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MediaImportFailureLeavesTheExistingFbxAndMetadataUntouched(bool atomic)
        {
            string source = Source(true, embedded: true);
            string name = "MeshLabMediaFailure_" + Guid.NewGuid().ToString("N"), assets = "Assets/" + name;
            UnityEditor.AssetDatabase.CreateFolder("Assets", name);
            try
            {
                string output = Path.GetFullPath(assets + "/output.fbx");
                byte[] original = File.ReadAllBytes(source); File.WriteAllBytes(output, original);
                UnityEditor.AssetDatabase.ImportAsset(assets + "/output.fbx", UnityEditor.ImportAssetOptions.ForceSynchronousImport);
                byte[] metadata = File.ReadAllBytes(output + ".meta");
                using var document = FbxSourceDocument.Load(source);
                var method = typeof(FbxSourceDocument).GetMethod("SaveWithSettings", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                bool imported = false;
                Action<IEnumerable<string>> failingImport = files =>
                {
                    FbxExternalMedia.ImportMedia(files); imported = true;
                    throw new IOException("Injected texture import failure after the import batch.");
                };
                var exception = Assert.Throws<System.Reflection.TargetInvocationException>(() => method.Invoke(document,
                    new object[] { output, FbxWriteSettings.FromProject(), atomic, failingImport, null }));
                Assert.IsInstanceOf<IOException>(exception.InnerException);
                Assert.IsTrue(imported);
                CollectionAssert.AreEqual(original, File.ReadAllBytes(output));
                CollectionAssert.AreEqual(metadata, File.ReadAllBytes(output + ".meta"));
                Assert.IsFalse(Directory.Exists(Path.GetFullPath(assets + "/output.fbm")), "new maps and their metadata must roll back");
                Assert.IsFalse(File.Exists(output + ".tmp"));
            }
            finally { UnityEditor.AssetDatabase.DeleteAsset(assets); }
        }

        [Test]
        [Platform("Win")]
        public void MediaRollbackContinuesAfterLockedFileAndRetainsTheSaveError()
        {
            string source = Source(true, embedded: true), mixed = Path.Combine(folder, "two-maps.fbx");
            string second = Path.Combine(folder, "second.png");
            var texture = new Texture2D(2, 2);
            try
            {
                texture.SetPixels(Enumerable.Repeat(Color.red, 4).ToArray()); texture.Apply();
                File.WriteAllBytes(second, texture.EncodeToPNG());
            }
            finally { UnityEngine.Object.DestroyImmediate(texture); }
            using (var document = FbxSourceDocument.Load(source))
            {
                document.Scene.GetRootNode().GetChild(0).AddMaterial(FbxStructureEdit.NewMaterial(document.Scene,
                    "M_Second", 1, 1, 1, "T_Second", second, "second.png", null));
                document.Manager.GetIOSettings().SetBoolProp(Globals.EXP_FBX_EMBEDDED, true);
                document.ExportScene(document.Scene, mixed, new FbxWriteSettings(true, true).WriterFormat(document.Manager), document.Manager.GetIOSettings());
            }
            string output = Path.Combine(folder, "rollback.fbx"), metadata = output + ".meta";
            byte[] original = File.ReadAllBytes(source); File.WriteAllBytes(output, original);
            File.WriteAllText(metadata, "original metadata");
            string[] maps = null;
            FileStream locked = null;
            var originalError = new IOException("Injected save failure before the FBX commit.");
            try
            {
                using var document = FbxSourceDocument.Load(mixed);
                Action<IEnumerable<string>> failingImport = files =>
                {
                    maps = files.ToArray(); Assert.AreEqual(2, maps.Length);
                    Assert.AreNotEqual(Path.GetDirectoryName(maps[0]), Path.GetDirectoryName(maps[1]));
                    locked = new FileStream(maps[0], FileMode.Open, FileAccess.Read, FileShare.Read);
                    throw originalError;
                };
                var method = typeof(FbxSourceDocument).GetMethod("SaveWithSettings", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var exception = Assert.Throws<System.Reflection.TargetInvocationException>(() => method.Invoke(document,
                    new object[] { output, FbxWriteSettings.FromProject(), true, failingImport, null }));
                Assert.IsInstanceOf<AggregateException>(exception.InnerException);
                var errors = ((AggregateException)exception.InnerException).InnerExceptions;
                Assert.AreSame(originalError, errors[0]);
                Assert.AreEqual(2, errors.Count, "retain the original save error and the actual locked-file deletion error");
                Assert.IsInstanceOf<IOException>(errors[1]);
                Assert.IsTrue(File.Exists(maps[0]), "the failed resource remains available for manual recovery");
                Assert.IsFalse(File.Exists(maps[1]), "a deletion error must not abort cleanup of subsequent resources");
                Assert.IsFalse(Directory.Exists(Path.GetDirectoryName(maps[1])), "later empty folders must also be removed");
                CollectionAssert.AreEqual(original, File.ReadAllBytes(output));
                Assert.AreEqual("original metadata", File.ReadAllText(metadata));
            }
            finally { locked?.Dispose(); }
        }

        // In a job the same save is made in steps, the SDK's part of it on a worker.
        [TestCase(true)]
        [TestCase(false)]
        public void SaveInStepsWritesWhatTheOneCallWrites(bool embedded)
        {
            string source = Source(true, embedded, external: !embedded);
            string once = SavedTo("once", source, sliced: false), stepped = SavedTo("stepped", source, sliced: true);

            Assert.AreEqual(embedded, Directory.Exists(Path.Combine(Path.GetDirectoryName(once), "output.fbm")));
            CollectionAssert.AreEqual(FilesUnder(Path.GetDirectoryName(once)), FilesUnder(Path.GetDirectoryName(stepped)), "the file, its maps and nothing else");
            CollectionAssert.AreEqual(FbxUvSetNames.ReadMediaReferences(once).Select(r => r.relative), FbxUvSetNames.ReadMediaReferences(stepped).Select(r => r.relative));
            using var a = FbxSourceDocument.Load(once);
            using var b = FbxSourceDocument.Load(stepped);
            Assert.AreEqual((a.Major, a.Minor, a.Binary, a.EmbedsMedia), (b.Major, b.Minor, b.Binary, b.EmbedsMedia));
            Assert.AreEqual(4, b.Meshes.Single().GetPolygonSize(0));
            Assert.AreEqual(a.Meshes.Single().GetControlPointAt(0).X, b.Meshes.Single().GetControlPointAt(0).X);
        }

        string SavedTo(string name, string source, bool sliced)
        {
            string target = Path.Combine(folder, name, "output.fbx");
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            using var document = FbxSourceDocument.Load(source);
            using var steps = document.SaveAtomicSteps(target, null, sliced);
            while (steps.MoveNext()) Assert.IsFalse(File.Exists(target), "the file is put in place in the last step");
            return target;
        }

        static string[] FilesUnder(string path) => Directory.GetFiles(path, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(path, file)).OrderBy(file => file, StringComparer.Ordinal).ToArray();

        // Cancel at any moment before the file is replaced: while a worker copies the maps out, once they are imported, and
        // while a worker still writes the new file. That worker takes its temporary file away, and never that of the next save.
        [TestCase(.1f)]
        [TestCase(.4f)]
        [TestCase(.5f)]
        public void SaveStoppedBeforeTheFileIsReplacedLeavesItAndNothingBesideIt(float at)
        {
            string source = Source(true, embedded: true), target = Path.Combine(folder, "target", "output.fbx");
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            byte[] before = File.ReadAllBytes(source);
            File.WriteAllBytes(target, before);

            using (var document = FbxSourceDocument.Load(source))
            {
                using var steps = document.SaveAtomicSteps(target, null, sliced: true);
                bool reached = false;
                while (!reached && steps.MoveNext()) reached = steps.Current >= at;
                Assert.IsTrue(reached, "the save has a step there");
            }
            Assert.IsTrue(System.Threading.SpinWait.SpinUntil(() =>
            {
                UiJob.WatchLeftBehind();
                return UiJob.LeftBehind == 0;
            }, 10000), "the worker ends on its own");
            Assert.IsFalse(FbxExport.StillWritten(target));

            CollectionAssert.AreEqual(before, File.ReadAllBytes(target));
            CollectionAssert.AreEqual(new[] { "output.fbx" }, FilesUnder(Path.GetDirectoryName(target)));
            Assert.IsFalse(Directory.Exists(Path.Combine(folder, "target", "output.fbm")));

            using (var document = FbxSourceDocument.Load(source)) document.SaveAtomic(target);
            Assert.AreEqual(2, FilesUnder(Path.GetDirectoryName(target)).Length, "the next save writes the file and its map");
        }

        // The steps a caller puts before the replacement run once the new file is written; what refuses there leaves the target.
        [TestCase(false)]
        [TestCase(true)]
        public void WhatIsAskedBeforeTheReplacementIsAskedOnceTheNewFileIsWritten(bool refused)
        {
            string source = Source(true), target = Path.Combine(folder, "output.fbx");
            byte[] before = File.ReadAllBytes(source);
            File.WriteAllBytes(target, before);
            var order = new List<string>();
            IEnumerator<float> Before()
            {
                order.Add(File.Exists(target + FbxExport.TemporaryExtension) ? "steps" : "too early");
                yield return 0f;
                order.Add("steps over");
            }
            using (var document = FbxSourceDocument.Load(source))
            {
                document.BeforeReplaceSteps = Before;
                document.BeforeReplace = () =>
                {
                    order.Add("look");
                    if (refused) throw new InvalidOperationException("changed meanwhile");
                };
                using var steps = document.SaveAtomicSteps(target, null, sliced: true);
                void Run() { while (steps.MoveNext()) CollectionAssert.AreEqual(before, File.ReadAllBytes(target)); }
                if (refused) Assert.AreEqual("changed meanwhile", Assert.Throws<InvalidOperationException>(Run).Message);
                else Run();
            }
            CollectionAssert.AreEqual(new[] { "steps", "steps over", "look" }, order);
            Assert.AreEqual(refused, before.SequenceEqual(File.ReadAllBytes(target)));
            Assert.IsFalse(File.Exists(target + FbxExport.TemporaryExtension));
        }

        [Test]
        public void ExternalizedMapsAreImportedBeforeTheSavedModel()
        {
            string source = Source(true, embedded: true);
            string name = "MeshLabMediaImport_" + Guid.NewGuid().ToString("N"), assets = "Assets/" + name;
            UnityEditor.AssetDatabase.CreateFolder("Assets", name);
            try
            {
                string output = Path.GetFullPath(assets + "/output.fbx");
                using (var document = FbxSourceDocument.Load(source)) document.SaveAtomic(output);
                string[] maps = Directory.GetFiles(Path.Combine(Path.GetDirectoryName(output), "output.fbm"), "*.png", SearchOption.AllDirectories);
                Assert.IsNotEmpty(maps);
                foreach (string map in maps)
                {
                    string relative = "Assets/" + Path.GetRelativePath(Application.dataPath, map).Replace('\\', '/');
                    Assert.IsNotNull(UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(relative), "new maps must be imported without a global refresh: " + relative);
                }
                UnityEditor.AssetDatabase.ImportAsset(assets + "/output.fbx", UnityEditor.ImportAssetOptions.ForceSynchronousImport);
                Assert.IsNotNull(UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(assets + "/output.fbx"));
            }
            finally { UnityEditor.AssetDatabase.DeleteAsset(assets); }
        }

        [Test]
        public void ExistingExternalMapsAreImportedBeforeTheSavedModel()
        {
            string source = Source(true);
            string name = "MeshLabExternalImport_" + Guid.NewGuid().ToString("N"), assets = "Assets/" + name;
            UnityEditor.AssetDatabase.CreateFolder("Assets", name);
            UnityEditor.AssetDatabase.DisallowAutoRefresh();
            try
            {
                string map = assets + "/external.png", authored = Path.Combine(folder, "authored.fbx");
                byte[] bytes;
                var texture = new Texture2D(2, 2);
                try { bytes = texture.EncodeToPNG(); }
                finally { UnityEngine.Object.DestroyImmediate(texture); }
                File.WriteAllBytes(map, bytes);
                using (var document = FbxSourceDocument.Load(source))
                {
                    document.Scene.GetRootNode().GetChild(0).AddMaterial(FbxStructureEdit.NewMaterial(document.Scene,
                        "M_External", 1, 1, 1, "T_External", Path.GetFullPath(map), "external.png", null));
                    var io = document.Manager.GetIOSettings(); io.SetBoolProp(Globals.EXP_FBX_EMBEDDED, false);
                    document.ExportScene(document.Scene, authored, new FbxWriteSettings(true, false).WriterFormat(document.Manager), io);
                }
                Assert.IsNull(UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(map));
                using (var document = FbxSourceDocument.Load(authored)) document.SaveAtomic(Path.GetFullPath(assets + "/output.fbx"));
                Assert.IsNotNull(UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(map), "existing project-local external maps need pre-model import too");
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(map), "authored maps remain outside rollback ownership");
                UnityEditor.AssetDatabase.ImportAsset(assets + "/output.fbx", UnityEditor.ImportAssetOptions.ForceSynchronousImport);
                Assert.IsNotNull(UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(assets + "/output.fbx"));
            }
            finally { UnityEditor.AssetDatabase.AllowAutoRefresh(); UnityEditor.AssetDatabase.DeleteAsset(assets); }
        }

        [Test]
        public void ReusedExternalizedMapsAreImportedWithoutBecomingRollbackOwned()
        {
            string source = Source(true, embedded: true), seed = Path.Combine(folder, "seed.fbx");
            using (var document = FbxSourceDocument.Load(source)) document.Save(seed);
            string name = "MeshLabMediaReuse_" + Guid.NewGuid().ToString("N"), assets = "Assets/" + name;
            UnityEditor.AssetDatabase.CreateFolder("Assets", name);
            UnityEditor.AssetDatabase.DisallowAutoRefresh();
            try
            {
                string output = Path.GetFullPath(assets + "/output.fbx"), media = Path.GetFullPath(assets + "/output.fbm");
                string seedMedia = Path.Combine(folder, "seed.fbm");
                var existing = new Dictionary<string, byte[]>();
                foreach (string map in Directory.GetFiles(seedMedia, "*.png", SearchOption.AllDirectories))
                {
                    string path = Path.Combine(media, Path.GetRelativePath(seedMedia, map));
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllBytes(path, File.ReadAllBytes(map)); existing[path] = File.ReadAllBytes(path);
                    Assert.IsNull(UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/" + Path.GetRelativePath(Application.dataPath, path).Replace('\\', '/')));
                }
                using (var document = FbxSourceDocument.Load(source)) document.SaveAtomic(output);
                Assert.IsNotEmpty(existing);
                foreach (var pair in existing)
                {
                    string asset = "Assets/" + Path.GetRelativePath(Application.dataPath, pair.Key).Replace('\\', '/');
                    Assert.IsNotNull(UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(asset), "reused maps also need an explicit import");
                    CollectionAssert.AreEqual(pair.Value, File.ReadAllBytes(pair.Key));
                }
                if (Application.platform == RuntimePlatform.WindowsEditor)
                {
                    using var document = FbxSourceDocument.Load(source);
                    using var locked = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read);
                    Assert.Throws<IOException>(() => document.SaveAtomic(output));
                    foreach (var pair in existing) CollectionAssert.AreEqual(pair.Value, File.ReadAllBytes(pair.Key));
                }
            }
            finally { UnityEditor.AssetDatabase.AllowAutoRefresh(); UnityEditor.AssetDatabase.DeleteAsset(assets); }
        }

        [Test]
        [Platform("Win")]
        public void DeepOutputPathsUseBoundedMediaNames()
        {
            string source = Source(true, embedded: true);
            string directory = Path.Combine(folder, new string('d', 190 - folder.Length - 1));
            Directory.CreateDirectory(directory);
            string output = Path.Combine(directory, "output.fbx"), media = Path.Combine(directory, "output.fbm");
            Assert.Less(output.Length, 240, "the target FBX itself is a valid Windows path");
            Assert.Greater(Path.Combine(media, new string('h', 64), "map.png").Length, 260, "the old media layout exceeds MAX_PATH");
            using (var document = FbxSourceDocument.Load(source)) document.SaveAtomic(output);
            string[] maps = Directory.GetFiles(media, "*.png", SearchOption.AllDirectories);
            Assert.AreEqual(1, maps.Length); Assert.Less(maps[0].Length, 250);
            using var saved = FbxSourceDocument.Load(output);
            Assert.IsFalse(saved.EmbedsMedia); Assert.AreEqual(4, saved.Meshes[0].GetPolygonSize(0));
        }

        [Test]
        [Platform("Win")]
        public void DeepOutputWithLongMediaNameBoundsTheCompletePath()
        {
            string source = Source(true, embedded: true, mediaName: new string('m', 40) + ".png");
            string directory = Path.Combine(folder, new string('d', 210 - folder.Length - 1));
            Directory.CreateDirectory(directory);
            string output = Path.Combine(directory, "output.fbx");
            using (var document = FbxSourceDocument.Load(source)) document.SaveAtomic(output);
            string[] maps = Directory.GetFiles(Path.Combine(directory, "output.fbm"), "*.png", SearchOption.AllDirectories);
            Assert.AreEqual(1, maps.Length); Assert.Less(maps[0].Length, 250);
            foreach (var reference in FbxUvSetNames.ReadMediaReferences(output))
                if (!string.IsNullOrEmpty(reference.filename)) Assert.IsTrue(File.Exists(reference.filename));
        }

        [Test]
        public void ReusedMediaReferencesUseTheActualDirectoryEntryCase()
        {
            string source = Source(true, embedded: true), output = Path.Combine(folder, "output.fbx");
            using (var document = FbxSourceDocument.Load(source)) document.SaveAtomic(output);
            string map = Directory.GetFiles(Path.Combine(folder, "output.fbm"), "*.png", SearchOption.AllDirectories).Single();
            string actual = Path.Combine(Path.GetDirectoryName(map), "MAP.PNG"), temporary = map + ".rename";
            File.Move(map, temporary); File.Move(temporary, actual);
            if (!File.Exists(map)) Assert.Ignore("Fixture requires an insensitive filesystem.");
            using (var document = FbxSourceDocument.Load(source)) document.SaveAtomic(output);
            foreach (var reference in FbxUvSetNames.ReadMediaReferences(output))
            {
                if (!string.IsNullOrEmpty(reference.filename)) StringAssert.EndsWith("MAP.PNG", reference.filename);
                if (!string.IsNullOrEmpty(reference.relative)) StringAssert.EndsWith("MAP.PNG", reference.relative);
            }
        }

        [Test]
        [Platform("Win")]
        public void UnfitMediaPathRefusesBeforeChangingTheOutput()
        {
            string source = Source(true, embedded: true);
            string directory = Path.Combine(folder, new string('d', 230 - folder.Length - 1));
            Directory.CreateDirectory(directory);
            string output = Path.Combine(directory, "output.fbx");
            byte[] original = File.ReadAllBytes(source);
            File.WriteAllBytes(output, original);
            using (var document = FbxSourceDocument.Load(source))
                StringAssert.Contains("too long", Assert.Throws<IOException>(() => document.SaveAtomic(output)).Message);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(output));
            Assert.IsFalse(Directory.Exists(Path.Combine(directory, "output.fbm")));
        }

        [Test]
        public void LocalPackageRollbackDeletesImportedMediaAndItsMeta()
        {
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath("Packages/com.sasharx.unitymeshlab");
            Assert.IsNotNull(package);
            if (package.source != UnityEditor.PackageManager.PackageSource.Local
                && package.source != UnityEditor.PackageManager.PackageSource.Embedded)
                Assert.Ignore("Rollback fixture needs a writable local or embedded package.");
            string name = "MeshLabMediaRollback_" + Guid.NewGuid().ToString("N"), asset = package.assetPath + "/" + name;
            UnityEditor.AssetDatabase.CreateFolder(package.assetPath, name);
            var texture = new Texture2D(2, 2);
            try
            {
                string directory = Path.Combine(package.resolvedPath, name), file = Path.Combine(directory, "map.png");
                File.WriteAllBytes(file, texture.EncodeToPNG());
                UnityEditor.AssetDatabase.ImportAsset(asset + "/map.png", UnityEditor.ImportAssetOptions.ForceSynchronousImport);
                Assert.IsTrue(File.Exists(file + ".meta"));
                FbxExternalMedia.DeleteCreated(file);
                Assert.IsFalse(File.Exists(file)); Assert.IsFalse(File.Exists(file + ".meta"), "local-package cleanup must use AssetDatabase");
                FbxExternalMedia.DeleteCreated(directory);
                Assert.IsFalse(Directory.Exists(directory)); Assert.IsFalse(File.Exists(directory + ".meta"));
            }
            finally { UnityEngine.Object.DestroyImmediate(texture); UnityEditor.AssetDatabase.DeleteAsset(asset); }
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        [Platform("Win")]
        public void FailedAtomicExportPreservesExistingFbxAndMapsAndRemovesOnlyNewMaps(bool previousExport, bool inProject)
        {
            string source = Source(true, embedded: true), output = Path.Combine(folder, "output.fbx");
            File.Delete(Path.Combine(folder, "map.png"));
            string assetFolder = null;
            try
            {
                if (inProject)
                {
                    string name = "MeshLabMediaFailure_" + Guid.NewGuid().ToString("N");
                    UnityEditor.AssetDatabase.CreateFolder("Assets", name); assetFolder = "Assets/" + name;
                    output = Path.GetFullPath(assetFolder + "/output.fbx");
                }
                using var document = FbxSourceDocument.Load(source);
                if (previousExport) document.Save(output);
                else File.WriteAllBytes(output, File.ReadAllBytes(source));
                if (inProject) UnityEditor.AssetDatabase.ImportAsset(assetFolder + "/output.fbx");
                var original = File.ReadAllBytes(output);
                string media = Path.Combine(Path.GetDirectoryName(output), "output.fbm");
                var maps = Directory.Exists(media) ? Directory.GetFiles(media, "*", SearchOption.AllDirectories) : Array.Empty<string>();
                var bytes = maps.ToDictionary(path => path, File.ReadAllBytes);
                using (var locked = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Assert.Throws<IOException>(() => document.SaveAtomic(output));
                CollectionAssert.AreEqual(original, File.ReadAllBytes(output));
                foreach (var pair in bytes) CollectionAssert.AreEqual(pair.Value, File.ReadAllBytes(pair.Key));
                CollectionAssert.AreEquivalent(maps, Directory.Exists(media) ? Directory.GetFiles(media, "*", SearchOption.AllDirectories) : Array.Empty<string>());
                if (!previousExport) Assert.IsFalse(Directory.Exists(media), "new empty media folders must also be rolled back");
                Assert.IsFalse(File.Exists(output + ".tmp"));
            }
            finally { if (assetFolder != null) UnityEditor.AssetDatabase.DeleteAsset(assetFolder); }
        }

        [Test]
        [Platform("Win")]
        public void FailureAfterAtomicCommitKeepsTheInstalledFbxExternalMaps()
        {
            string source = Source(true, embedded: true), output = Path.Combine(folder, "committed.fbx");
            File.Delete(Path.Combine(folder, "map.png"));
            File.Copy(source, output);
            string meta = output + ".meta", originalMeta = "fileFormatVersion: 2\nguid: 991c2ef843634137bdfc6f0e7949f4de\n";
            File.WriteAllText(meta, originalMeta);
            // The .meta the exporter may leave for the temporary file, held by another program: a step after the replacement that fails.
            string leftover = output + ".tmp.meta";
            File.WriteAllText(leftover, originalMeta);
            using (var document = FbxSourceDocument.Load(source))
            using (var locked = new FileStream(leftover, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.Throws<FbxExport.PostCommitException>(() => document.SaveAtomic(output), "the housekeeping fails after the FBX rename committed");
            Assert.AreEqual(originalMeta, File.ReadAllText(meta));
            string media = Path.Combine(folder, "committed.fbm");
            Assert.IsTrue(Directory.Exists(media));
            Assert.IsNotEmpty(Directory.GetFiles(media, "*", SearchOption.AllDirectories), "installed FBX still owns the new external maps");
            using (var document = FbxSourceDocument.Load(output))
            {
                Assert.IsFalse(document.EmbedsMedia, "replacement really committed before the injected failure");
                string inspection = Path.Combine(folder, "committed-inspection.fbx");
                document.ExportScene(document.Scene, inspection, new FbxWriteSettings(false, false).WriterFormat(document.Manager), document.Manager.GetIOSettings());
                var names = Regex.Matches(File.ReadAllText(inspection), "(?m)^\\s*(?:FileName|Filename):\\s*\"([^\"]+)\"")
                    .Cast<Match>().Select(m => m.Groups[1].Value).ToArray();
                Assert.IsNotEmpty(names);
                foreach (string name in names) Assert.IsTrue(File.Exists(name), name);
            }
            var backups = Directory.GetFiles(folder, Path.GetFileName(output) + ".*.bak");
            Assert.AreEqual(1, backups.Length, "retain the old FBX on its volume until metadata restoration and cleanup succeed");
            CollectionAssert.AreEqual(File.ReadAllBytes(source), File.ReadAllBytes(backups[0]));
            File.Delete(backups[0]);
        }

        [Test]
        public void RollbackDeletesUnimportedProjectFilesAndFoldersWithoutLeavingMeta()
        {
            string name = "MeshLabUnimportedMedia_" + Guid.NewGuid().ToString("N"), assetFolder = "Assets/" + name;
            UnityEditor.AssetDatabase.CreateFolder("Assets", name);
            string fresh = Path.GetFullPath(assetFolder + "/new.fbm");
            var texture = new Texture2D(2, 2);
            try
            {
                Directory.CreateDirectory(fresh);
                string file = Path.Combine(fresh, "map.png"); File.WriteAllBytes(file, texture.EncodeToPNG());
                FbxExternalMedia.DeleteCreated(file);
                FbxExternalMedia.DeleteCreated(fresh);
                Assert.IsFalse(Directory.Exists(fresh));
                Assert.IsFalse(File.Exists(file + ".meta"));
                Assert.IsFalse(File.Exists(fresh + ".meta"));
            }
            finally { UnityEngine.Object.DestroyImmediate(texture); UnityEditor.AssetDatabase.DeleteAsset(assetFolder); }
        }

        [Test]
        [Platform("Win")]
        public void OriginalMediaMappingKeepsDistinctCaseSensitiveWindowsFiles()
        {
            var info = new System.Diagnostics.ProcessStartInfo("fsutil.exe", "file setCaseSensitiveInfo \"" + folder + "\" enable") {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            using (var process = System.Diagnostics.Process.Start(info))
            {
                process.WaitForExit();
                if (process.ExitCode != 0) Assert.Ignore("Host cannot enable per-directory case sensitivity.");
            }
            string first = Path.Combine(folder, "A.png"), second = Path.Combine(folder, "a.png");
            File.WriteAllBytes(first, new byte[] { 1 }); File.WriteAllBytes(second, new byte[] { 2 });
            Assert.AreEqual(2, Directory.GetFiles(folder, "*.png").Length, "real case-sensitive Windows directory");
            using var document = FbxSourceDocument.Load(Source(false));
            string scratch = Path.Combine(folder, "mapping"); Directory.CreateDirectory(scratch);
            string staleFirst = Path.Combine(folder, "missing", "A.png"), staleSecond = Path.Combine(folder, "missing", "a.png");
            File.WriteAllText(Path.Combine(scratch, "input.fbx"), "Objects: {\n" +
                "\tTexture: 1, \"Texture::A\", \"\" {\n\t\tFileName: \"" + staleFirst.Replace('\\', '/') + "\"\n\t\tRelativeFilename: \"A.png\"\n\t}\n" +
                "\tTexture: 2, \"Texture::a\", \"\" {\n\t\tFileName: \"" + staleSecond.Replace('\\', '/') + "\"\n\t\tRelativeFilename: \"a.png\"\n\t}\n}\n");
            var references = FbxUvSetNames.ReadMediaReferences(Path.Combine(scratch, "input.fbx"));
            var paths = FbxExternalMedia.SourcePaths(references, document.SourceDirectory, new FbxExternalMedia.PathLookup());
            Assert.AreEqual(2, paths.Count);
            Assert.AreEqual(first, paths[staleFirst]); Assert.AreEqual(second, paths[staleSecond]);
        }

        static string MediaPath(string name, string directory) => new FbxExternalMedia.PathLookup().Media(name, directory);

        // One lookup for all the records of a file answers as a new one for each record does.
        [Test]
        public void OneLookupForManyMediaPathsAnswersAsOneForEach()
        {
            string maps = Path.Combine(folder, "Maps");
            Directory.CreateDirectory(maps);
            File.WriteAllBytes(Path.Combine(maps, "Albedo.png"), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(maps, "Normal.png"), new byte[] { 2 });
            var lookup = new FbxExternalMedia.PathLookup();
            foreach (string name in new[]
            {
                "Maps/Albedo.png", @"Maps\Normal.png", "maps/ALBEDO.PNG", "Maps/Missing.png", "Gone/Albedo.png", "Maps", "Maps/../Maps/Albedo.png",
                Path.Combine(maps, "Albedo.png"), Path.Combine(folder.ToUpperInvariant(), "MAPS", "normal.png"), "Maps/Albedo.png",
            })
                Assert.AreEqual(MediaPath(name, folder), lookup.Media(name, folder), name);
            Assert.AreEqual(Path.Combine(maps, "Normal.png"), lookup.Media(@"Maps\Normal.png", folder));
        }

        [Test]
        public void AMediaPathTakesTheNameTheFilesystemHasForItsCaseAlias()
        {
            string map = Path.Combine(folder, "Map.png"), alias = Path.Combine(folder.ToUpperInvariant(), "MAP.PNG");
            File.WriteAllBytes(map, new byte[] { 1 });
            if (!File.Exists(alias)) Assert.Ignore("This filesystem has no case alias for the fixture.");
            Assert.AreEqual(map, MediaPath(alias.Replace('\\', '/'), folder));
        }

        [Test]
        public void MediaPathCaseAliasesWorkAcrossDeepDirectoryHierarchy()
        {
            string directory = folder;
            for (int i = 0; i < 50; i++) directory = Path.Combine(directory, "d");
            Directory.CreateDirectory(directory);
            string map = Path.Combine(directory, "Map.png"), alias = Path.Combine(directory.ToUpperInvariant(), "MAP.PNG");
            File.WriteAllBytes(map, new byte[] { 1 });
            if (!File.Exists(alias)) Assert.Ignore("This filesystem has no case alias for the fixture.");
            Assert.AreEqual(map, MediaPath(alias.Replace('\\', '/'), folder));
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void RebuiltFilesUseTheSelectedContainerIncludingNormalizedAtomicWrites(bool normalized, bool atomic)
        {
            MeshLabProjectSettings.Instance.fbxFormat = MeshLabFbxFormat.ASCII;
            var root = new GameObject("Quad_LOD0"); var mesh = new Mesh();
            try
            {
                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }; mesh.triangles = new[] { 0, 1, 2 };
                root.AddComponent<MeshFilter>().sharedMesh = mesh; root.AddComponent<MeshRenderer>();
                string output = Path.Combine(folder, "rebuild.fbx");
                if (atomic) FbxExport.WriteAtomic(output, root, normalized);
                else FbxExport.Write(output, root, normalizedTransforms: normalized);
                using (var document = FbxSourceDocument.Load(output))
                {
                    Assert.IsFalse(document.Binary); Assert.IsFalse(document.EmbedsMedia);
                    Assert.AreEqual(3, document.Meshes[0].GetControlPointsCount());
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(mesh); }
        }
#endif
    }
}
