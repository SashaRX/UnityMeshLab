using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
{
    public sealed class RemeshTopologyTests
    {
        static readonly int[] Tetrahedron = { 0, 2, 1, 0, 1, 3, 1, 2, 3, 2, 0, 3 };
        static Vector3[] TetraPositions() => new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward };

        [TestCase(UvtLog.Level.Info,true,false,false)] [TestCase(UvtLog.Level.Verbose,false,false,false)]
        [TestCase(UvtLog.Level.Verbose,true,false,true)] [TestCase(UvtLog.Level.Off,false,true,true)]
        public void SuccessfulCapCapturesRequireDiagnosticsButRefusalsRemainAvailable(
            UvtLog.Level level, bool category, bool refused, bool written)
        {
            var p = TetraPositions(); var ix = new[] {0,1,3,1,2,3,2,0,3};
            if (refused) {
                p = p.Concat(new[] {new Vector3(.2f,.2f,-.5f),new Vector3(.2f,.2f,.5f),new Vector3(.4f,.2f,0)}).ToArray();
                ix = ix.Concat(new[] {4,5,6}).ToArray();
            }
            var cap = RemeshPlanarCap.Prepare(p,ix,"0",default,continueOnRefusal:true);
            Assert.AreEqual(refused ? 1 : 0,cap.loopFailures.Count);
            var source = new RemeshSource {positions=p,indices=ix};
            string folder = Path.Combine(Path.GetTempPath(),"meshlab-cap-diagnostics-test-"+Guid.NewGuid().ToString("N"));
            var previousLevel = UvtLog.Current; var previousMask = UvtLog.EnabledCategories;
            try {
                UvtLog.Current = level; UvtLog.EnabledCategories = category ? UvtLog.Category.RemeshDiag : 0;
                string path = RemeshGeometryDiagnostics.CaptureSupport(source,cap,new RemeshSettings(),"test",folder);
                Assert.AreEqual(written,path != null);
                if (written) {
                    Assert.IsTrue(File.Exists(path));
                    using var reader = new BinaryReader(File.OpenRead(path)); reader.ReadInt32(); reader.ReadInt32();
                    var metadata = JsonUtility.FromJson<RemeshGeometryDiagnostics.FailureMetadata>(reader.ReadString());
                    Assert.AreEqual(refused ? 1 : 0,metadata.refusedLoops.Length);
                }
                else Assert.IsFalse(Directory.Exists(folder),"Quiet preparation must not create a capture directory.");
            }
            finally {
                UvtLog.Current = previousLevel; UvtLog.EnabledCategories = previousMask;
                if (Directory.Exists(folder)) Directory.Delete(folder,true);
            }
        }

        [Test]
        public void FailedSolidObserverReceivesBothAttemptsAndNeverRunsOnSuccessOrCancellation()
        {
            var opened = new RemeshNative.IndexedMesh { positions = TetraPositions(), indices = new[] { 0, 2, 1 } };
            var retry = new RemeshNative.IndexedMesh { positions = TetraPositions(), indices = new[] { 0, 1, 3 } };
            int observations = 0;
            Assert.Throws<InvalidOperationException>(() => RemeshNative.GuardVoxelSolid(opened, 1u, 128,
                CancellationToken.None, _ => retry, (first, rejected, flags, reason) => {
                    observations++; Assert.AreSame(opened, first); Assert.AreSame(retry, rejected);
                    Assert.AreEqual(0u, flags); StringAssert.Contains("boundary", reason);
                }));
            Assert.AreEqual(1, observations);
            Assert.Throws<InvalidOperationException>(() => RemeshNative.GuardVoxelSolid(opened, 0u, 128,
                CancellationToken.None, _ => throw new Exception("Unexpected retry"), (first, rejected, flags, _) => {
                    observations++; Assert.AreSame(opened, first); Assert.AreSame(opened, rejected); Assert.AreEqual(0u, flags);
                }));
            Assert.AreEqual(2, observations);
            var closed = new RemeshNative.IndexedMesh { positions = TetraPositions(), indices = (int[])Tetrahedron.Clone() };
            RemeshNative.GuardVoxelSolid(opened, 1u, 128, CancellationToken.None, _ => closed,
                (_, _, _, _) => Assert.Fail("Successful fallback must not produce a failure capture"));
            RemeshNative.GuardVoxelSolid(closed, 0u, 128, CancellationToken.None, _ => closed,
                (_, _, _, _) => Assert.Fail("Valid solid must not produce a failure capture"));
            RemeshNative.GuardVoxelSolid(opened, 2u, 128, CancellationToken.None, _ => closed,
                (_, _, _, _) => Assert.Fail("Shell bypass must not be reported as a rejected solid"));
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => RemeshNative.GuardVoxelSolid(opened, 1u, 128,
                cancellation.Token, _ => retry, (_, _, _, _) => Assert.Fail("Cancellation is not topology failure")));
        }

        [Test]
        public void FailureCaptureRoundTripsAllStagesAndPrunesOnlyCompletedFailureFiles()
        {
            string directory = Path.Combine(Path.GetTempPath(), "meshlab-failure-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try {
                string unrelated = Path.Combine(directory, "unrelated.bin"); File.WriteAllText(unrelated, "keep");
                var source = TetraPositions(); var original = (int[])Tetrahedron.Clone();
                var raw = new RemeshNative.IndexedMesh { positions = TetraPositions(), indices = new[] { 0, 2, 1 } };
                var input = new RemeshNative.IndexedMesh { positions = TetraPositions(), indices = new[] { 0, 1, 3 } };
                var metadata = new RemeshGeometryDiagnostics.FailureMetadata {
                    stage = "Simplify", node = "Synthetic tetra", reason = "invalid topology", resolution = 128,
                    initialFlags = 1, resultFlags = 0, settingsJson = JsonUtility.ToJson(new RemeshSettings { shell = true }),
                    sourceFaceOwners = new[] { 0, 0, 1, 1 }, externalContactCount = 2, firstContactAddedFace = 4, firstContactSourceFace = 2
                };
                string first = null;
                for (int i = 0; i < RemeshGeometryDiagnostics.MaxFailureCaptures + 2; i++) {
                    string path = RemeshGeometryDiagnostics.WriteFailure(directory, source, original, i == 3 ? null : raw, input, metadata);
                    if (i == 0) first = path;
                    if (i == 3) Assert.IsTrue(File.Exists(first), "Several retries must not erase the earlier model's diagnostic capture.");
                    using var reader = new BinaryReader(File.OpenRead(path));
                    Assert.AreEqual(0x524D4C42, reader.ReadInt32()); Assert.AreEqual(2, reader.ReadInt32());
                    var readMetadata = JsonUtility.FromJson<RemeshGeometryDiagnostics.FailureMetadata>(reader.ReadString());
                    Assert.AreEqual(metadata.node, readMetadata.node); Assert.AreEqual(metadata.stage, readMetadata.stage);
                    Assert.AreEqual(128, readMetadata.resolution); Assert.AreEqual(0u, readMetadata.resultFlags);
                    CollectionAssert.AreEqual(metadata.sourceFaceOwners, readMetadata.sourceFaceOwners);
                    Assert.AreEqual(2, readMetadata.externalContactCount); Assert.AreEqual(4, readMetadata.firstContactAddedFace);
                    Assert.AreEqual(2, readMetadata.firstContactSourceFace);
                    Assert.IsTrue(JsonUtility.FromJson<RemeshSettings>(readMetadata.settingsJson).shell);
                    AssertCaptureMesh(reader, source, original);
                    if (i == 3) Assert.IsFalse(reader.ReadBoolean());
                    else AssertCaptureMesh(reader, raw.positions, raw.indices);
                    AssertCaptureMesh(reader, input.positions, input.indices);
                    Assert.AreEqual(reader.BaseStream.Length, reader.BaseStream.Position);
                }
                Assert.AreEqual(RemeshGeometryDiagnostics.MaxFailureCaptures, Directory.GetFiles(directory, "remesh_failure_*.bin").Length);
                Assert.AreEqual(0, Directory.GetFiles(directory, "*.tmp").Length);
                Assert.IsTrue(File.Exists(unrelated));
                CollectionAssert.AreEqual(Tetrahedron, original);
                CollectionAssert.AreEqual(new[] { 0, 1, 3 }, input.indices);
            }
            finally { Directory.Delete(directory, true); }
        }

        [Test]
        public void FailureCaptureArchivePrunesByBytesAndNeverDeletesTheLatestOrUnrelatedFiles()
        {
            string directory = Path.Combine(Path.GetTempPath(), "meshlab-failure-bytes-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try {
                string unrelated = Path.Combine(directory, "unrelated.bin"); File.WriteAllBytes(unrelated, new byte[256]);
                string partial = Path.Combine(directory, "remesh_failure_0004.bin.tmp"); File.WriteAllBytes(partial, new byte[256]);
                string latest = Path.Combine(directory, "remesh_failure_0000.bin");
                File.WriteAllBytes(latest, new byte[70]);
                for (int i = 1; i <= 2; ++i) File.WriteAllBytes(Path.Combine(directory, $"remesh_failure_000{i}.bin"), new byte[70]);
                RemeshGeometryDiagnostics.PruneFailureCaptures(directory, latest, 32, 100);
                CollectionAssert.AreEqual(new[] { latest }, Directory.GetFiles(directory, "remesh_failure_*.bin"));
                Assert.IsTrue(File.Exists(unrelated)); Assert.IsTrue(File.Exists(partial));
                File.WriteAllBytes(latest, new byte[200]);
                RemeshGeometryDiagnostics.PruneFailureCaptures(directory, latest, 32, 100);
                Assert.IsTrue(File.Exists(latest), "Even an oversized newest capture must remain available.");
            }
            finally { Directory.Delete(directory, true); }
        }

        [Test]
        public void CapturesOfOneKindKeepTheNewestAndLeaveTheOthers()
        {
            string directory = Path.Combine(Path.GetTempPath(), "meshlab-capture-test-" + Guid.NewGuid().ToString("N"));
            try {
                string other = RemeshGeometryDiagnostics.WriteCapture("unwrap_", 3, writer => writer.Write(7), directory);
                var written = new string[5];
                for (int i = 0; i < written.Length; ++i) {
                    int content = i;
                    written[i] = RemeshGeometryDiagnostics.WriteCapture("remesh_", 3, writer => writer.Write(content), directory);
                    Assert.IsTrue(File.Exists(written[i]), "the capture just written stays, also of two in one millisecond");
                }
                Assert.AreEqual(3, Directory.GetFiles(directory, "remesh_*.bin").Length);
                Assert.AreEqual(4, BitConverter.ToInt32(File.ReadAllBytes(written[4]), 0));
                Assert.IsTrue(File.Exists(other));
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        }

        [Test]
        public void TheTopologyLineIsCancelledWithItsStageAndTakesTheCheckOfTheSolidGuard()
        {
            var level = UvtLog.Current; var categories = UvtLog.EnabledCategories;
            var source = new RemeshSource { positions = TetraPositions(), indices = (int[])Tetrahedron.Clone() };
            var closed = new RemeshNative.IndexedMesh { positions = TetraPositions(), indices = (int[])Tetrahedron.Clone() };
            try {
                UvtLog.Current = UvtLog.Level.Info; UvtLog.EnabledCategories = UvtLog.Category.RemeshDiag;
                using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
                Assert.Throws<OperationCanceledException>(() => RemeshGeometryDiagnostics.Capture(source, closed, closed, new RemeshSettings(), cancelled.Token));

                string whole = RemeshTopology.Inspect(closed.positions, closed.indices).Description;
                Assert.AreEqual(whole, RemeshNative.GuardVoxelSolid(closed, 0u, 64, default, _ => closed).checkedTopology);
                var trimmed = new RemeshNative.IndexedMesh { positions = TetraPositions(), indices = new[] { 0, 2, 1 } };
                string open = RemeshTopology.Inspect(trimmed.positions, trimmed.indices).Description;
                LogAssert.Expect(LogType.Log, new Regex(Regex.Escape($"raw voxel [{whole}]; trimmed [{open}].")));
                RemeshGeometryDiagnostics.Capture(source, closed, trimmed, new RemeshSettings(), default);
                LogAssert.Expect(LogType.Log, new Regex(Regex.Escape($"raw voxel [{open}]; trimmed [{open}].")));
                RemeshGeometryDiagnostics.Capture(source, trimmed, trimmed, new RemeshSettings(), default);
            }
            finally { UvtLog.Current = level; UvtLog.EnabledCategories = categories; }
        }

        static void AssertCaptureMesh(BinaryReader reader, Vector3[] positions, int[] indices)
        {
            Assert.IsTrue(reader.ReadBoolean());
            Assert.AreEqual(positions.Length, reader.ReadInt32()); Assert.AreEqual(indices.Length, reader.ReadInt32());
            foreach (var p in positions) {
                Assert.AreEqual(p.x, reader.ReadSingle()); Assert.AreEqual(p.y, reader.ReadSingle()); Assert.AreEqual(p.z, reader.ReadSingle());
            }
            foreach (int index in indices) Assert.AreEqual(index, reader.ReadInt32());
        }

        static void AssertCompactedTetraPositions(Vector3[] input, Vector3[] output)
        {
            // Native compaction visits the first triangle (0,2,1) first. Compare
            // scalar coordinates with a tolerance far below the apex height;
            // Vector3's approximate == treats the
            // thin apex as equal to the origin and confuses multiset assertions.
            Assert.AreEqual(4, output.Length);
            int[] order = { 0, 2, 1, 3 };
            float tolerance = input[1].magnitude * 1e-12f;
            for (int v = 0; v < order.Length; ++v) {
                Assert.AreEqual(input[order[v]].x, output[v].x, tolerance);
                Assert.AreEqual(input[order[v]].y, output[v].y, tolerance);
                Assert.AreEqual(input[order[v]].z, output[v].z, tolerance);
            }
        }

        [TestCase(1f)]
        [TestCase(.001f)]
        public void FittedSolidHoleRetriesBeforeTrimAndKeepsClosedGeometry(float scale)
        {
            var p = TetraPositions();
            for (int v = 0; v < p.Length; v++) p[v] *= scale;
            var opened = new RemeshNative.IndexedMesh { positions = p, indices = new[] { 0, 2, 1, 0, 1, 3, 1, 2, 3 } };
            var closed = new RemeshNative.IndexedMesh { positions = (Vector3[])p.Clone(), indices = (int[])Tetrahedron.Clone() };
            var original = (int[])opened.indices.Clone(); int retries = 0;
            var result = RemeshNative.GuardVoxelSolid(opened, 1u, 256, CancellationToken.None, flags => {
                Assert.AreEqual(0u, flags); retries++; return closed;
            });
            Assert.AreEqual(1, retries); Assert.AreSame(closed, result);
            var topology = RemeshTopology.Inspect(result.positions, result.indices);
            Assert.IsTrue(topology.Valid, topology.Description); Assert.AreEqual(0, topology.boundary.Count);
            CollectionAssert.AreEqual(original, opened.indices); CollectionAssert.AreEqual(p, opened.positions);
        }

        [Test]
        public void ClosedVoxelAndExplicitShellDoNotChangeGeometryOrRequestRetry()
        {
            var closed = new RemeshNative.IndexedMesh { positions = TetraPositions(), indices = (int[])Tetrahedron.Clone() };
            var sheet = new RemeshNative.IndexedMesh { positions = TetraPositions(), indices = new[] { 0, 2, 1 } };
            foreach (uint flags in new[] { 0u, 1u })
                Assert.AreSame(closed, RemeshNative.GuardVoxelSolid(closed, flags, 256, CancellationToken.None, _ => throw new Exception("Unexpected retry")));
            Assert.AreSame(sheet, RemeshNative.GuardVoxelSolid(sheet, 3u, 256, CancellationToken.None, _ => throw new Exception("Unexpected retry")));
        }

        [Test]
        public void SolidVoxelCannotPassAnUnrecoverableOpeningIntoSimplify()
        {
            var opened = new RemeshNative.IndexedMesh { positions = TetraPositions(), indices = new[] { 0, 2, 1, 0, 1, 3, 1, 2, 3 } };
            Assert.Throws<InvalidOperationException>(() => RemeshNative.GuardVoxelSolid(opened, 1u, 256, CancellationToken.None, _ => opened));
            Assert.Throws<InvalidOperationException>(() => RemeshNative.GuardVoxelSolid(opened, 0u, 256, CancellationToken.None, _ => throw new Exception("Unexpected retry")));
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() => RemeshNative.GuardVoxelSolid(opened, 1u, 256, cancelled.Token, _ => opened));
        }

        [TestCase(0u)] [TestCase(1u)]
        public void InvalidCornerVoxelUsesOneAuditedOccupancyRescue(uint flags)
        {
            var opened = new RemeshNative.IndexedMesh { positions = TetraPositions(), indices = new[] {0,2,1} };
            var closed = new RemeshNative.IndexedMesh { positions = TetraPositions(), indices = (int[])Tetrahedron.Clone() };
            int ordinary = 0, rescue = 0;
            var original = (int[])opened.indices.Clone();
            var result = RemeshNative.GuardVoxelSolid(opened,flags,64,default,_ => { ordinary++; return opened; },
                (_,_,_,_) => Assert.Fail("Successful rescue must not capture a failure."),
                () => { rescue++; return closed; });
            Assert.AreSame(closed,result); Assert.AreEqual(flags == 1 ? 1 : 0,ordinary); Assert.AreEqual(1,rescue);
            CollectionAssert.AreEqual(original,opened.indices);
            foreach (uint mode in new[] {0u,1u,2u,3u})
                Assert.AreSame(closed,RemeshNative.GuardVoxelSolid(closed,mode,64,default,_ => throw new Exception("Unexpected retry"),
                    retryManifold:() => throw new Exception("Unexpected rescue")));
            Assert.AreSame(opened,RemeshNative.GuardVoxelSolid(opened,flags|2,64,default,_ => opened,
                retryManifold:() => throw new Exception("Unexpected shell rescue")));
        }

        [Test]
        public void OccupancyRescueCannotBypassTopologyVolumeOrCancellationChecks()
        {
            var opened = new RemeshNative.IndexedMesh { positions = TetraPositions(), indices = new[] {0,2,1} };
            var flat = new RemeshNative.IndexedMesh { positions = new[] {Vector3.zero,Vector3.right,Vector3.up,Vector3.one-Vector3.forward},
                indices = (int[])Tetrahedron.Clone() };
            int captured = 0;
            foreach (var rejected in new[] {opened,flat}) {
                Assert.Throws<InvalidOperationException>(() => RemeshNative.GuardVoxelSolid(opened,0,64,default,_ => opened,
                    (first,last,flags,_) => { Assert.AreSame(opened,first); Assert.AreSame(rejected,last); Assert.AreEqual(0,flags); captured++; },
                    () => rejected));
            }
            Assert.AreEqual(2,captured);
            using var cancelled = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => RemeshNative.GuardVoxelSolid(opened,0,64,cancelled.Token,_ => opened,
                (_,_,_,_) => Assert.Fail("Cancelled rescue must not capture a failure."),
                () => { cancelled.Cancel(); return flat; }));
        }

        [TestCase(false,.001f)] [TestCase(true,.001f)]
        [TestCase(false,1f)] [TestCase(true,1f)]
        [TestCase(false,1000f)] [TestCase(true,1000f)]
        public void ThinDisconnectedSolidSurvivesVoxelRescueSimplifyAndUnwrap(bool solve, float scale)
        {
            RemeshNative.CheckAvailable();
            var cube = new[] {new Vector3(-1,-1,-1),new Vector3(1,-1,-1),new Vector3(1,1,-1),new Vector3(-1,1,-1),
                new Vector3(-1,-1,1),new Vector3(1,-1,1),new Vector3(1,1,1),new Vector3(-1,1,1)};
            var box = new[] {0,2,1,0,3,2,4,5,6,4,6,7,0,1,5,0,5,4,3,7,6,3,6,2,0,4,7,0,7,3,1,2,6,1,6,5};
            var p = cube.Select(v => v*.3f*scale).Concat(cube.Select(v =>
                (Vector3.Scale(v,new Vector3(1,.25f,.001f))+new Vector3(0,1,.217f))*scale)).ToArray();
            var ix = box.Concat(box.Select(v => v+8)).ToArray();
            var original = (Vector3[])p.Clone(); var originalI = (int[])ix.Clone();
            var settings = new RemeshSettings {voxelResolution=32,solve=solve,pruneSmallParts=false,maximumError=.02f,textureResolution=256,padding=3};
            var voxel = RemeshNative.Voxelize(p,ix,settings,default);
            var topology = RemeshTopology.Inspect(voxel.positions,voxel.indices);
            Assert.IsTrue(topology.Valid,topology.Description); Assert.AreEqual(0,topology.boundary.Count);
            CollectionAssert.AreEqual(new[] {2,2},topology.euler,"Both authored solids must survive the rescue.");
            Assert.IsTrue(RemeshTopology.ClosedVolumeFaces(voxel.positions,voxel.indices,default).All(v => v));
            var simplified = RemeshNative.Simplify(voxel,settings,default,out _);
            var uv = RemeshNative.Unwrap(simplified,settings,default);
            var atlas = UvAtlasDiagnostics.Measure(uv,default);
            Assert.IsTrue(atlas.complete); Assert.AreEqual(0,atlas.invalidFaces); Assert.AreEqual(0,atlas.pairs);
            Assert.AreEqual(0,atlas.degenerateFaces); Assert.AreEqual(0,atlas.outOfBoundsVertices);
            CollectionAssert.AreEqual(original,p); CollectionAssert.AreEqual(originalI,ix);
        }

        [Test]
        public void FittedSolidRetriesInvalidWeldsEvenWithoutBoundaryEdges()
        {
            var invalid = new RemeshNative.IndexedMesh { positions = TetraPositions(),
                indices = new[] { 0, 2, 1, 0, 1, 3, 1, 2, 3, 2, 0, 3, 0, 2, 1, 0, 1, 2 } };
            var info = RemeshTopology.Inspect(invalid.positions, invalid.indices);
            Assert.IsFalse(info.Valid); Assert.AreEqual(0, info.boundary.Count);
            var closed = new RemeshNative.IndexedMesh { positions = TetraPositions(), indices = (int[])Tetrahedron.Clone() };
            int retries = 0;
            Assert.AreSame(closed, RemeshNative.GuardVoxelSolid(invalid, 1u, 256, CancellationToken.None, flags => {
                Assert.AreEqual(0u, flags); retries++; return closed;
            }));
            Assert.AreEqual(1, retries);
        }

        [TestCase(1f)]
        [TestCase(.001f)]
        public void TrimKeepsClosedVolumeAtSharpCorner(float scale)
        {
            var source = TetraPositions(); var p = TetraPositions();
            for (int i = 0; i < p.Length; i++) { source[i] *= scale; p[i] = (p[i] * .01f + Vector3.one * .001f) * scale; }
            // This miniature closed tetrahedron sits at a source corner. Its cap's
            // outward normal has no parallel source face within the trim reach.
            var mesh = new RemeshNative.IndexedMesh { positions = p, indices = (int[])Tetrahedron.Clone() };
            var result = RemeshTrim.Trim(mesh, source, Tetrahedron, scale * .05f, CancellationToken.None);
            Assert.AreEqual(0, result.removed);
            var topology = RemeshTopology.Inspect(result.mesh.positions, result.mesh.indices);
            Assert.IsTrue(topology.Valid, topology.Description);
            Assert.AreEqual(0, topology.boundary.Count);
        }

        [Test]
        public void ClosedVolumeDetectionSeparatesVolumeFromSheetsAndOppositeCopies()
        {
            var p = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward,
                new Vector3(3, 0, 0), new Vector3(4, 0, 0), new Vector3(3, 1, 0) };
            var ix = new[] { 0, 2, 1, 0, 1, 3, 1, 2, 3, 2, 0, 3, 4, 5, 6, 4, 6, 5 };
            var closed = RemeshTopology.ClosedVolumeFaces(p, ix, CancellationToken.None);
            for (int i = 0; i < 4; i++) Assert.IsTrue(closed[i]);
            Assert.IsFalse(closed[4]); Assert.IsFalse(closed[5]);
        }

        [Test]
        public void MixedSourceKeepsClosedCornerButStillTrimsTheBackOfAnOpenSheet()
        {
            var source = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward,
                new Vector3(4, 0, 0), new Vector3(5, 0, 0), new Vector3(4, 1, 0) };
            var p = (Vector3[])source.Clone();
            for (int i = 0; i < 4; i++) p[i] = p[i] * .01f + Vector3.one * .001f;
            var input = new RemeshNative.IndexedMesh { positions = p,
                indices = new[] { 0, 2, 1, 0, 1, 3, 1, 2, 3, 2, 0, 3, 4, 5, 6, 4, 6, 5 } };
            var result = RemeshTrim.Trim(input, source, new[] { 0, 2, 1, 0, 1, 3, 1, 2, 3, 2, 0, 3, 4, 5, 6 }, .05f, CancellationToken.None);
            Assert.AreEqual(1, result.removed); Assert.AreEqual(RemeshTrim.Back, result.classes[5]);
            for (int f = 0; f < 5; f++) Assert.AreEqual(RemeshTrim.Kept, result.classes[f]);
            var topology = RemeshTopology.Inspect(result.mesh.positions, result.mesh.indices);
            Assert.IsTrue(topology.Valid, topology.Description); Assert.AreEqual(3, topology.boundary.Count);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FinPairRemovalPreservesClosedSurfaceAndDoesNotMutateInput(bool splitVertices)
        {
            var p = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward, new Vector3(.5f, -1, 0), Vector3.zero, Vector3.right };
            var ix = new[] { 0, 2, 1, 0, 1, 3, 1, 2, 3, 2, 0, 3, 0, 1, 4, splitVertices ? 6 : 1, splitVertices ? 5 : 0, 4 };
            var original = (int[])ix.Clone();
            var mesh = new RemeshNative.IndexedMesh { positions = p, indices = ix };
            var result = RemeshTopology.RemoveCollapsedFins(mesh, CancellationToken.None, out int removed);
            Assert.AreEqual(2, removed); Assert.AreEqual(4, result.TriangleCount);
            CollectionAssert.AreEqual(original, ix);
            var topology = RemeshTopology.Inspect(result.positions, result.indices);
            Assert.IsTrue(topology.Valid, topology.Description); Assert.AreEqual(0, topology.boundary.Count);
        }

        [TestCase(0u)] [TestCase(1u)]
        public void SolidVoxelGuardRepairsFinWithoutRetryAndRetainsStrictRefusal(uint flags)
        {
            var p = new[] {Vector3.zero,Vector3.right,Vector3.up,Vector3.forward,new Vector3(.5f,-1,0)};
            var ix = new[] {0,2,1,0,1,3,1,2,3,2,0,3,0,1,4,1,0,4};
            var input = new RemeshNative.IndexedMesh {positions=p,indices=ix};
            var output = RemeshNative.GuardVoxelSolid(input,flags,256,default,_=>throw new Exception("Unexpected fallback"));
            Assert.AreEqual(4,output.TriangleCount); CollectionAssert.AreEqual(ix,input.indices);
            Assert.IsTrue(RemeshTopology.Inspect(output.positions,output.indices).Valid);
            var broken = new RemeshNative.IndexedMesh {positions=p,indices=new[] {0,2,1,0,1,3,1,2,3,0,1,4,1,0,4}};
            Assert.Throws<InvalidOperationException>(()=>RemeshNative.GuardVoxelSolid(broken,flags,256,default,_=>broken));
            Assert.AreSame(input,RemeshNative.GuardVoxelSolid(input,flags|2,256,default,_=>throw new Exception("Unexpected shell fallback")));
        }

        [Test]
        public void FinRemovalDoesNotOpenNeighbouringFaceOrEraseAnIsolatedDoubleSheet()
        {
            var p = TetraPositions();
            foreach (var ix in new[] { new[] { 0, 1, 2, 0, 2, 1 }, new[] { 0, 1, 2, 0, 2, 1, 0, 1, 3 } }) {
                var mesh = new RemeshNative.IndexedMesh { positions = p, indices = ix };
                var result = RemeshTopology.RemoveCollapsedFins(mesh, CancellationToken.None, out int removed);
                Assert.AreEqual(0, removed); Assert.AreSame(mesh, result);
            }
        }

        [TestCase(false, false, false)] [TestCase(false, false, true)]
        [TestCase(false, true, false)] [TestCase(false, true, true)]
        [TestCase(true, false, false)] [TestCase(true, false, true)]
        [TestCase(true, true, false)] [TestCase(true, true, true)]
        public void SolidVoxelRepairsWholeFinPatchIndependentOfFaceOrderAndVertexSplits(bool sharedSurfaceEdge, bool reverse, bool splitVertices)
        {
            var input = FinPatch(sharedSurfaceEdge, reverse, splitVertices);
            var points = (Vector3[])input.positions.Clone(); var indices = (int[])input.indices.Clone();
            var result = RemeshTopology.RemoveCollapsedFinPatches(input, default, out int removed);
            Assert.AreEqual(4, removed); Assert.AreEqual(4, result.TriangleCount);
            AssertRetainedTetrahedron(result);
            foreach (uint flags in new[] {0u, 1u}) {
                var guarded = RemeshNative.GuardVoxelSolid(input, flags, 64, default,
                    _ => throw new Exception("A repaired closed patch must not request a native retry"));
                AssertRetainedTetrahedron(guarded);
                Assert.AreEqual(guarded.positions.Length, guarded.normals.Length);
                Assert.AreEqual(guarded.positions.Length, guarded.uv.Length);
            }
            CollectionAssert.AreEqual(points, input.positions); CollectionAssert.AreEqual(indices, input.indices);
        }

        [Test]
        public void FinPatchCannotRemoveAnAuthoredOpeningOrPassAnUnrelatedHole()
        {
            var attachedOpening = FinPatch(false, false, false);
            attachedOpening.indices = attachedOpening.indices.Skip(3).ToArray();
            Assert.AreSame(attachedOpening, RemeshTopology.RemoveCollapsedFinPatches(attachedOpening, default, out int removed));
            Assert.AreEqual(0, removed, "One unsafe edge must preserve the entire patch.");
            var unrelatedOpening = FinPatch(false, false, false);
            unrelatedOpening.indices = unrelatedOpening.indices.Take(9).Concat(unrelatedOpening.indices.Skip(12)).ToArray();
            RemeshTopology.RemoveCollapsedFinPatches(unrelatedOpening, default, out int candidateRemoved);
            Assert.AreEqual(4, candidateRemoved, "The patch itself is removable, but the whole solid is still invalid.");
            foreach (var input in new[] {attachedOpening, unrelatedOpening}) {
                var saved = (int[])input.indices.Clone();
                foreach (uint flags in new[] {0u, 1u})
                    Assert.Throws<InvalidOperationException>(() => RemeshNative.GuardVoxelSolid(input, flags, 64, default, _ => input));
                CollectionAssert.AreEqual(saved, input.indices);
            }
        }

        [Test]
        public void FinPatchPreservesIsolatedSheetsVertexOnlyContactAndSameWindingCopies()
        {
            var p = new[] {Vector3.zero, Vector3.right, Vector3.up, Vector3.forward,
                new Vector3(2, -1, 0), new Vector3(2, -2, 0), new Vector3(3, -1, 0)};
            foreach (var extra in new[] {
                new[] {4, 5, 6, 5, 4, 6}, // isolated two-sided sheet
                new[] {0, 4, 5, 4, 0, 5}, // vertex contact without a shared edge
                new[] {0, 1, 4, 0, 1, 4}, // identical winding is not a collapsed fin
                new[] {0, 1, 4, 1, 0, 4, 0, 1, 4} // ambiguous triple copy
            }) {
                var input = new RemeshNative.IndexedMesh {positions = p, indices = Tetrahedron.Concat(extra).ToArray()};
                Assert.AreSame(input, RemeshTopology.RemoveCollapsedFinPatches(input, default, out int removed));
                Assert.AreEqual(0, removed);
            }
        }

        [Test]
        public void FinPatchGuardRejectsZeroVolumeAndHonoursCancellation()
        {
            var input = FinPatch(false, false, false);
            input.positions[3] = new Vector3(.25f, .25f, 0);
            var candidate = RemeshTopology.RemoveCollapsedFinPatches(input, default, out int removed);
            Assert.AreEqual(4, removed);
            Assert.IsFalse(RemeshTopology.ClosedVolumeFaces(candidate.positions, candidate.indices, default).All(v => v));
            foreach (uint flags in new[] {0u, 1u})
                Assert.Throws<InvalidOperationException>(() => RemeshNative.GuardVoxelSolid(input, flags, 64, default, _ => input));
            var saved = (int[])input.indices.Clone();
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => RemeshTopology.RemoveCollapsedFinPatches(input, cancellation.Token, out _));
            CollectionAssert.AreEqual(saved, input.indices);
        }

        static RemeshNative.IndexedMesh FinPatch(bool sharedSurfaceEdge, bool reverse, bool splitVertices)
        {
            var p = TetraPositions().Concat(new[] {new Vector3(1, -1, 0), new Vector3(0, -1, 0)}).ToArray();
            var patch = sharedSurfaceEdge ? new[] {0, 1, 4, 1, 0, 4, 0, 1, 5, 1, 0, 5}
                : new[] {0, 1, 4, 1, 0, 4, 0, 4, 5, 4, 0, 5};
            if (reverse) patch = Enumerable.Range(0, 4).Reverse().SelectMany(f => patch.Skip(f * 3).Take(3)).ToArray();
            var ix = Tetrahedron.Concat(patch).ToArray();
            if (splitVertices) {
                p = ix.Select(v => p[v]).ToArray();
                ix = Enumerable.Range(0, ix.Length).ToArray();
            }
            return new RemeshNative.IndexedMesh {positions = p, indices = ix};
        }

        static void AssertRetainedTetrahedron(RemeshNative.IndexedMesh result)
        {
            var p = TetraPositions();
            Assert.AreEqual(Tetrahedron.Length, result.indices.Length);
            for (int i = 0; i < Tetrahedron.Length; ++i) Assert.AreEqual(p[Tetrahedron[i]], result.positions[result.indices[i]]);
            var topology = RemeshTopology.Inspect(result.positions, result.indices);
            Assert.IsTrue(topology.Valid, topology.Description); Assert.AreEqual(0, topology.boundary.Count);
            Assert.IsTrue(RemeshTopology.ClosedVolumeFaces(result.positions, result.indices, default).All(v => v));
        }

        [Test]
        public void SnapshotFindsDisconnectedVertexFansDespiteManifoldEdges()
        {
            var mesh = RemeshTopology.Inspect(new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.left, Vector3.down },
                new[] { 0, 1, 2, 0, 3, 4 });
            Assert.AreEqual(0, mesh.nonManifoldEdges); Assert.AreEqual(1, mesh.nonManifoldVertices);
            Assert.IsFalse(mesh.Valid);
        }

        [Test]
        public void BoundaryGateRejectsNewHoleAndClosingAnExistingOpening()
        {
            var p = TetraPositions();
            var closed = RemeshTopology.Inspect(p, Tetrahedron);
            var opened = RemeshTopology.Inspect(p, new[] { 0, 2, 1, 0, 1, 3, 1, 2, 3 });
            Assert.IsFalse(opened.PreservesBoundary(closed));
            Assert.IsFalse(closed.PreservesBoundary(opened));
        }

        [Test]
        public void TopologyWorkHonoursCancellation()
        {
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => RemeshTopology.Inspect(TetraPositions(), Tetrahedron, cancellation.Token));
            Assert.Throws<OperationCanceledException>(() => RemeshTopology.ClosedVolumeFaces(TetraPositions(), Tetrahedron, cancellation.Token));
        }

        static void RequireNative()
        {
            try { RemeshNative.CheckAvailable(); }
            catch (InvalidOperationException error) { Assert.Ignore(error.Message); }
        }

        [TestCase(257)]
        [TestCase(512)]
        public void WideNativeVoxelProducesClosedSurfaceAndPreparedChannels(int resolution)
        {
            RequireNative();
            var p = new[] {
                new Vector3(-1, -.04f, -.02f), new Vector3(1, -.04f, -.02f),
                new Vector3(1, .04f, -.02f), new Vector3(-1, .04f, -.02f),
                new Vector3(-1, -.04f, .02f), new Vector3(1, -.04f, .02f),
                new Vector3(1, .04f, .02f), new Vector3(-1, .04f, .02f) };
            var ix = new[] { 0,2,1, 0,3,2, 4,5,6, 4,6,7, 0,1,5, 0,5,4,
                3,7,6, 3,6,2, 0,4,7, 0,7,3, 1,2,6, 1,6,5 };
            var settings = new RemeshSettings { voxelResolution = resolution, solve = true, shell = false };
            var result = RemeshNative.Voxelize(p, ix, settings, CancellationToken.None);
            var topology = RemeshTopology.Inspect(result.positions, result.indices);
            Assert.IsTrue(topology.Valid, topology.Description);
            Assert.AreEqual(0, topology.boundary.Count);
            Assert.Greater(result.TriangleCount, 0);
            Assert.AreEqual(result.positions.Length, result.normals.Length);
            Assert.AreEqual(result.positions.Length, result.uv.Length);
            Assert.IsTrue(result.draftUv);
        }

        [Test]
        public void NativeFittedVoxelDoesNotLeaveCleanupHoleInRotatedThinBox()
        {
            RequireNative();
            // Eight source vertices reproduce a one-face native Clean deletion
            // at resolution 48. Constants retain the captured float32 positions.
            var p = new[] {
                new Vector3(-.0020011793822050095f, -.001458699000068009f, -.0001976821367861703f),
                new Vector3(.00184518878813833f, -.0011100758565589786f, -.0012387937167659402f),
                new Vector3(.0018915702821686864f, .0016025769291445613f, -.00015908811474218965f),
                new Vector3(-.001954797888174653f, .0012539536692202091f, .0008820234215818346f),
                new Vector3(-.0018915702821686864f, -.0016025769291445613f, .00015908811474218965f),
                new Vector3(.001954797888174653f, -.0012539536692202091f, -.0008820234215818346f),
                new Vector3(.0020011793822050095f, .001458699000068009f, .0001976821367861703f),
                new Vector3(-.00184518878813833f, .0011100758565589786f, .0012387937167659402f) };
            var ix = new[] { 0,2,1, 0,3,2, 4,5,6, 4,6,7, 0,1,5, 0,5,4,
                1,2,6, 1,6,5, 2,3,7, 2,7,6, 3,0,4, 3,4,7 };
            var positionsBefore = (Vector3[])p.Clone(); var indicesBefore = (int[])ix.Clone();
            var settings = new RemeshSettings { voxelResolution = 48, solve = true, shell = false };
            var fitted = RemeshNative.Voxelize(p, ix, settings, CancellationToken.None);
            var topology = RemeshTopology.Inspect(fitted.positions, fitted.indices);
            Assert.IsTrue(topology.Valid, topology.Description); Assert.AreEqual(0, topology.boundary.Count);
            Assert.Greater(fitted.TriangleCount, 0); Assert.IsTrue(settings.solve);
            var repeated = RemeshNative.Voxelize(p, ix, settings, CancellationToken.None);
            CollectionAssert.AreEqual(fitted.positions, repeated.positions); CollectionAssert.AreEqual(fitted.indices, repeated.indices);
            CollectionAssert.AreEqual(positionsBefore, p); CollectionAssert.AreEqual(indicesBefore, ix);
        }

        [Test]
        public void AggressiveNativeSimplifyRetainsNonemptyClosedVolume()
        {
            RequireNative();
            var p = TetraPositions(); var ix = (int[])Tetrahedron.Clone();
            var input = new RemeshNative.IndexedMesh { positions = p, indices = ix };
            var settings = new RemeshSettings { targetTriangles = 1, maximumError = 1, preserveFolds = false, pruneSmallParts = true };
            var result = RemeshNative.Simplify(input, settings, CancellationToken.None, out _);
            Assert.GreaterOrEqual(result.TriangleCount, 4);
            var topology = RemeshTopology.Inspect(result.positions, result.indices);
            Assert.IsTrue(topology.Valid, topology.Description); Assert.AreEqual(0, topology.boundary.Count);
            CollectionAssert.AreEqual(Tetrahedron, ix);
        }

        [Test]
        public void NativeSimplifyKeepsTheExistingBorderOfAnOpenGrid()
        {
            RequireNative();
            var p = new Vector3[25]; var ix = new int[4 * 4 * 6]; int write = 0;
            for (int y = 0; y < 5; y++) for (int x = 0; x < 5; x++) p[y * 5 + x] = new Vector3(x, y, 0);
            for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++) {
                int a = y * 5 + x;
                foreach (int v in new[] { a, a + 1, a + 6, a, a + 6, a + 5 }) ix[write++] = v;
            }
            var input = new RemeshNative.IndexedMesh { positions = p, indices = ix };
            var settings = new RemeshSettings { targetTriangles = 2, maximumError = .5f, preserveFolds = false, pruneSmallParts = false };
            var result = RemeshNative.Simplify(input, settings, CancellationToken.None, out _);
            var topology = RemeshTopology.Inspect(result.positions, result.indices);
            Assert.IsTrue(topology.Valid, topology.Description);
            Assert.IsTrue(topology.PreservesBoundary(RemeshTopology.Inspect(p, ix)));
            Assert.Less(result.TriangleCount, input.TriangleCount);
        }

        [Test]
        public void NativeAreaCleanupCannotOpenAThinClosedInput()
        {
            RequireNative();
            var p = TetraPositions(); p[3] *= 1e-8f;
            var input = new RemeshNative.IndexedMesh { positions = p, indices = (int[])Tetrahedron.Clone() };
            var settings = new RemeshSettings { targetTriangles = 4, maximumError = .01f, pruneSmallParts = false };
            var result = RemeshNative.Simplify(input, settings, CancellationToken.None, out float error);
            var topology = RemeshTopology.Inspect(result.positions, result.indices);
            Assert.IsTrue(topology.Valid, topology.Description); Assert.AreEqual(0, topology.boundary.Count);
            AssertCompactedTetraPositions(p, result.positions);
            Assert.AreEqual(4, result.TriangleCount);
            CollectionAssert.AreEqual(Tetrahedron, input.indices);
            Assert.AreEqual(0, error);
        }

        [TestCase(1f)]
        [TestCase(.001f)]
        public void NativeSimplifyDirectlyRetainsThinFacesWithoutManagedFallback(float scale)
        {
            RequireNative();
            var p = TetraPositions(); p[3] *= 1e-8f;
            for (int v = 0; v < p.Length; ++v) p[v] *= scale;
            var original = (Vector3[])p.Clone(); var ix = (int[])Tetrahedron.Clone();
            var settings = new MeshSimplifier.GeometrySettings { targetTriangles = 4, maximumError = 0 };
            var result = MeshSimplifier.SimplifyGeometry(p, ix, settings, CancellationToken.None, out float error);
            var topology = RemeshTopology.Inspect(result.positions, result.indices);
            Assert.IsTrue(topology.Valid, topology.Description); Assert.AreEqual(0, topology.boundary.Count);
            Assert.AreEqual(12, result.indices.Length); Assert.AreEqual(0, error);
            AssertCompactedTetraPositions(p, result.positions);
            CollectionAssert.AreEqual(original, p); CollectionAssert.AreEqual(Tetrahedron, ix);
        }

        [Test]
        public void ComponentGatePreservesGenusAndOnlyAllowsRequestedPartRemoval()
        {
            const int ring = 8, tube = 4;
            var p = new Vector3[ring * tube]; var ix = new int[ring * tube * 6]; int write = 0;
            for (int r = 0; r < ring; r++) for (int t = 0; t < tube; t++) {
                float u = 2 * Mathf.PI * r / ring, v = 2 * Mathf.PI * t / tube;
                p[r * tube + t] = new Vector3((2 + Mathf.Cos(v)) * Mathf.Cos(u), (2 + Mathf.Cos(v)) * Mathf.Sin(u), Mathf.Sin(v));
                int a = r * tube + t, b = ((r + 1) % ring) * tube + t;
                int c = ((r + 1) % ring) * tube + (t + 1) % tube, d = r * tube + (t + 1) % tube;
                foreach (int index in new[] { a, b, c, a, c, d }) ix[write++] = index;
            }
            var torus = RemeshTopology.Inspect(p, ix);
            var tetra = RemeshTopology.Inspect(TetraPositions(), Tetrahedron);
            Assert.IsTrue(torus.Valid, torus.Description); Assert.AreEqual(0, torus.euler[0]);
            Assert.IsTrue(torus.PreservesBoundary(tetra));
            Assert.IsFalse(tetra.PreservesComponents(torus, true));
            var twoParts = RemeshTopology.Inspect(new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward,
                Vector3.right * 4, Vector3.right * 5, Vector3.right * 4 + Vector3.up, Vector3.right * 4 + Vector3.forward },
                new[] { 0, 2, 1, 0, 1, 3, 1, 2, 3, 2, 0, 3, 4, 6, 5, 4, 5, 7, 5, 6, 7, 6, 4, 7 });
            Assert.IsTrue(tetra.PreservesComponents(twoParts, true));
            Assert.IsFalse(tetra.PreservesComponents(twoParts, false));
        }
    }
}
