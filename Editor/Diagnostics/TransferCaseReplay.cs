using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using static SashaRX.MeshLab.FiniteValues;

namespace SashaRX.MeshLab
{
    internal static class TransferCaseReplay
    {
        [Serializable] internal sealed class PairReport
        {
            public int index, changedVertices, changedMappings;
            public string target, baselineHash, replayHash, repeatHash, error, details;
            public bool baselineEqual, repeatEqual;
            public float maximumUvDelta;
        }
        [Serializable] internal sealed class PairDetails
        {
            public TransferUvQuality quality;
            public TransferMatchTrace trace;
            public GroupedShellTransfer.TransferResult result;
        }
        [Serializable] internal sealed class Report
        {
            public string capture, capturedStatus, unityVersion, folder, error;
            public bool complete;
            public List<PairReport> pairs = new List<PairReport>();
        }

        /// <summary>The manifest of a capture, refused when it is missing, too large, or of a version this code does not know; safe on a worker.</summary>
        internal static TransferCaseCapture.Manifest ReadManifest(string path)
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > TransferCaseCapture.MaxManifestBytes) throw new InvalidDataException("Missing or oversized transfer capture: " + path);
            var manifest = JsonUtility.FromJson<TransferCaseCapture.Manifest>(File.ReadAllText(file.FullName));
            if (manifest == null || (manifest.schema != 1 && manifest.schema != 2) || manifest.pairs == null || manifest.pairs.Count > TransferCaseCapture.MaxPairs)
                throw new InvalidDataException("Unsupported transfer capture: " + path);
            return manifest;
        }

        internal static async Task<Report> Replay(string manifestPath)
        {
            if (UvProgress.IsActive) throw new InvalidOperationException("Wait for the active operation to finish.");
            var file = new FileInfo(manifestPath);
            var manifest = await Task.Run(() => ReadManifest(manifestPath));
            if (UvProgress.IsActive) throw new InvalidOperationException("Wait for the active operation to finish.");
            string root = file.DirectoryName;
            UvProgress.Begin("Replay transfer capture", cancelable: true);
            int ready;
            Report report;
            try {
                UvProgress.Report(-1f, "Checking the capture's files");
                ready = await Task.Run(() => VerifyPairs(root, manifest));
                if (ready == 0) throw new InvalidDataException(LastTransferCapture.NothingToReplay);
                report = NewReport(file, manifest);
            }
            catch (OperationCanceledException) { UvProgress.Cancel(); throw; }
            catch (Exception error) { UvProgress.Fail(error.Message); throw; }
            try {
                await ReplayPairs(root, manifest, report, ready);
                report.complete = report.pairs.Count == ready && !UvProgress.CancelRequested
                    && report.pairs.TrueForAll(pair => string.IsNullOrEmpty(pair.error) && pair.baselineEqual && pair.repeatEqual);
            }
            catch (Exception error) { report.error = error.ToString(); throw; }
            finally {
                try { await SaveReport(report); }
                finally { if (UvProgress.CancelRequested) UvProgress.Cancel(); else UvProgress.End(); }
            }
            UvtLog.Info(UvtLog.Category.Benchmark, "[TransferReplay] " + Path.Combine(report.folder, "replay.json"));
            return report;
        }

        static Report NewReport(FileInfo file, TransferCaseCapture.Manifest manifest)
        {
            var report = new Report { capture = file.FullName, capturedStatus = manifest.status, unityVersion = Application.unityVersion,
                folder = Path.Combine(file.DirectoryName, "replay_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture)
                    + "_" + Guid.NewGuid().ToString("N").Substring(0, 8)) };
            Directory.CreateDirectory(report.folder);
            return report;
        }

        /// <summary>The finished pairs, each file of theirs read and checked once; safe on a worker.</summary>
        static int VerifyPairs(string root, TransferCaseCapture.Manifest manifest)
        {
            int ready = 0;
            // One source often stands in several pairs.
            var meshes = new HashSet<string>(StringComparer.Ordinal);
            void CheckMesh(string hash) { if (meshes.Add(hash)) Verify(root, hash); }
            foreach (var pair in manifest.pairs) {
                if (pair.status != "complete") continue;
                if (UvProgress.CancelRequested) throw new OperationCanceledException();
                CheckMesh(pair.sourceMesh); CheckMesh(pair.targetMesh); CheckMesh(pair.outputMesh);
                if (manifest.schema == 2) Verify(root, pair.details, "details", ".json");
                ++ready;
            }
            return ready;
        }

        static async Task ReplayPairs(string root, TransferCaseCapture.Manifest manifest, Report report, int ready)
        {
            foreach (var pair in manifest.pairs) {
                if (pair.status != "complete") continue;
                if (UvProgress.CancelRequested) break;
                UvProgress.Report((float)report.pairs.Count / ready, pair.target);
                if (manifest.schema == 2) await Task.Run(() => TransferCaseCapture.RestorePairDetails(root, pair));
                var item = await ReplayPair(root, pair, report.folder);
                report.pairs.Add(item);
                // The next pair does not need the previous capture's large diagnostic arrays.
                pair.result = null; pair.trace = null; pair.quality = null; pair.validation = null;
                pair.overlapHints = null; pair.matchHints = null;
                pair.projectionSources = null;
            }
        }

        internal static async Task SaveReport(Report report)
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(JsonUtility.ToJson(report, true));
            if (bytes.LongLength > TransferCaseCapture.MaxManifestBytes) throw new InvalidDataException("Transfer replay report exceeds the size limit.");
            await File.WriteAllBytesAsync(Path.Combine(report.folder, "replay.json"), bytes);
        }

        static async Task<PairReport> ReplayPair(string root, TransferCaseCapture.Pair pair, string folder)
        {
            var item = new PairReport { index = pair.index, target = pair.target, baselineHash = pair.baselineUvHash };
            var details = new PairDetails { trace = new TransferMatchTrace() };
            Mesh source = null, target = null, baseline = null;
            try {
                source = await LoadAsync(root, pair.sourceMesh);
                target = await LoadAsync(root, pair.targetMesh);
                baseline = await LoadAsync(root, pair.outputMesh);
                ValidateInput(source, true); ValidateInput(target, false);
                var neighbours = await LoadAtlasNeighbours(root, pair.atlasNeighbourMeshes);
                var first = await Run(pair, target, source, details.trace, neighbours);
                if (first.uv2 == null) throw new InvalidDataException("Replay produced no UV2.");
                details.result = first;
                item.replayHash = TransferMeshSnapshot.UvHash(first.uv2);
                item.baselineEqual = item.replayHash == pair.baselineUvHash;
                var expected = baseline.uv2;
                if (TransferMeshSnapshot.UvHash(expected) != pair.baselineUvHash) throw new InvalidDataException("Baseline UV2 hash disagrees with the captured output mesh.");
                if (expected.Length != first.uv2.Length) item.changedVertices = Math.Max(expected.Length, first.uv2.Length);
                else for (int i = 0; i < expected.Length; ++i) {
                    var delta = expected[i] - first.uv2[i];
                    if (!SameUvBits(expected[i], first.uv2[i])) ++item.changedVertices;
                    item.maximumUvDelta = Mathf.Max(item.maximumUvDelta, delta.magnitude);
                }
                item.changedMappings = MappingChanges(pair.result, first);
                details.quality = TransferUvQuality.Measure(target, first.uv2, Vector2.one, pair.localToWorld);
                var repeat = await Run(pair, target, source, null, neighbours);
                item.repeatHash = TransferMeshSnapshot.UvHash(repeat.uv2);
                item.repeatEqual = item.repeatHash == item.replayHash && MappingChanges(first, repeat) == 0;
            }
            catch (Exception error) { item.error = error.ToString(); }
            finally {
                if (source) UnityEngine.Object.DestroyImmediate(source);
                if (target) UnityEngine.Object.DestroyImmediate(target);
                if (baseline) UnityEngine.Object.DestroyImmediate(baseline);
            }
            // Only this pair's arrays remain alive while writing; report.pairs keeps metadata.
            try { item.details = await TransferCaseCapture.StoreDetailsAsync(folder, details); }
            catch (Exception error) { item.error = (item.error ?? "") + error; }
            return item;
        }

        /// <summary>The faces of the other meshes that shared the source atlas, as the capture stored them; null when it knows of none.</summary>
        internal static async Task<Vector2[]> LoadAtlasNeighbours(string root, string[] meshes)
        {
            if (meshes == null) return null;
            var corners = new List<Vector2>();
            foreach (string hash in meshes)
            {
                if (string.IsNullOrEmpty(hash)) continue;
                var mesh = await LoadAsync(root, hash);
                try { corners.AddRange(GroupedShellTransfer.AtlasCorners(mesh)); }
                finally { UnityEngine.Object.DestroyImmediate(mesh); }
            }
            return corners.ToArray();
        }

        static async Task<GroupedShellTransfer.TransferResult> Run(TransferCaseCapture.Pair pair, Mesh target, Mesh source, TransferMatchTrace trace,
            Vector2[] atlasNeighbours)
        {
            GroupedShellTransfer.TransferResult result;
            if (pair.preparedProjection) {
                if (pair.projectionSources == null || pair.projectionSources.Length != target.vertexCount)
                    throw new InvalidDataException("Prepared donor projection has no matching vertex ancestry.");
                result = ReverseUvTransfer.DescribeForwardProjection(target, source, pair.projectionSources);
            }
            else result = await GroupedShellTransfer.TransferAsyncWithDiagnostics(target, source, pair.overlapHints, pair.matchHints,
                pair.atlasWidth, pair.atlasHeight, trace, pair.BoundaryToleranceTexels, atlasNeighbours);
            if (pair.clamp && result.uv2 != null) XatlasRepack.ClampUvsToUnit(result.uv2);
            return result;
        }

        static int MappingChanges(GroupedShellTransfer.TransferResult a, GroupedShellTransfer.TransferResult b)
        {
            if (a == null || b == null) return -1;
            return Differences(a.targetShellToSourceShell, b.targetShellToSourceShell)
                + Differences(a.vertexToSourceShell, b.vertexToSourceShell) + Differences(a.faceToTargetShell, b.faceToTargetShell)
                + Differences(a.targetShellMethod, b.targetShellMethod) + Differences(a.targetShellStatus, b.targetShellStatus)
                + Differences(a.targetShellIssues, b.targetShellIssues);
        }

        static int Differences<T>(T[] a, T[] b)
        {
            if (a == null || b == null) return a == b ? 0 : 1;
            int changed = Math.Abs(a.Length - b.Length);
            for (int i = 0; i < Math.Min(a.Length, b.Length); ++i)
                if (!EqualityComparer<T>.Default.Equals(a[i], b[i])) ++changed;
            return changed;
        }

        /// <summary>A captured mesh: its file is read and checked on a worker, the mesh made back on the main thread.</summary>
        internal static async Task<Mesh> LoadAsync(string root, string hash)
            => TransferMeshSnapshot.Restore(await Task.Run(() => Verify(root, hash)));
        internal static byte[] Verify(string root, string hash, string directory = "meshes", string extension = ".bin")
        {
            if (hash == null || hash.Length != 64) throw new InvalidDataException("Invalid mesh hash.");
            foreach (char character in hash)
                if (!(character >= '0' && character <= '9') && !(character >= 'a' && character <= 'f'))
                    throw new InvalidDataException("Invalid mesh hash.");
            // Hash-only names cannot escape the selected capture directory.
            var file = new FileInfo(Path.Combine(root, directory, hash + extension));
            if (!file.Exists || file.Length > TransferMeshSnapshot.MaxFileBytes) throw new InvalidDataException("Missing or oversized mesh snapshot.");
            var bytes = File.ReadAllBytes(file.FullName);
            if (TransferMeshSnapshot.Hash(bytes) != hash) throw new InvalidDataException("Mesh snapshot checksum mismatch.");
            return bytes;
        }

        static void ValidateInput(Mesh mesh, bool source)
        {
            if (Array.Exists(mesh.vertices, vertex => !Finite(vertex.x) || !Finite(vertex.y) || !Finite(vertex.z)))
                throw new InvalidDataException("Non-finite mesh position.");
            var uv = mesh.uv;
            if (uv.Length != mesh.vertexCount) throw new InvalidDataException("Transfer requires full UV0.");
            CheckUv(uv);
            if (source) {
                uv = mesh.uv2;
                if (uv.Length != mesh.vertexCount) throw new InvalidDataException("Source requires full UV2.");
                CheckUv(uv);
            }
        }
        internal static void CheckUv(Vector2[] uv)
        { if (Array.Exists(uv, value => !Finite(value.x) || !Finite(value.y))) throw new InvalidDataException("Non-finite UV."); }

        internal static bool SameUvBits(Vector2 a, Vector2 b)
            => BitConverter.SingleToInt32Bits(a.x) == BitConverter.SingleToInt32Bits(b.x)
                && BitConverter.SingleToInt32Bits(a.y) == BitConverter.SingleToInt32Bits(b.y);
    }
}
