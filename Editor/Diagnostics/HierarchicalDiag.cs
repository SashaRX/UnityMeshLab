// HierarchicalDiag.cs — Editor-only diagnostic probe for the inverse-hierarchical
// UV2 transfer concept. Read-only — does NOT modify any mesh, asset, or sidecar.
//
// For every face on every non-deepest LOD of the active LODGroup it finds the
// best-matching parent on the deepest LOD. v2 reports two correspondence
// modes for the same input so the operator can compare:
//
//   1. face-level (naive, v1 baseline): nearest deepest-LOD triangle by 3D
//      centroid → angle between face normals + area-ratio against THAT
//      triangle. Suffers from tessellation mismatch — a single front-face
//      of LOD0 vs a 2-tri box-face of LOD3 trivially gives ratio>1 and
//      arbitrary angle picks.
//
//   2. shell-level (v2 main signal): the 3D shells HierarchicalRepack finds
//      on the deepest LOD, by its own code and default options, then for
//      every fine face pick the K=10 nearest shells by centroid and choose
//      the one with the smallest normal angle. Reported angle is to the
//      shell's area-weighted dominant normal; reported area-ratio is against
//      TOTAL shell area (not a single triangle), since the repack packs the
//      deepest LOD at shell granularity.
//
// A face without area is no parent and is not counted, as the repack skips it.
//
// CSV gets both columns side-by-side. Console summary reports both. The
// shell-level numbers are the ones that map to the GO/STOP decision in
// the plan; face-level is kept as a sanity reference.

using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static class HierarchicalDiag
    {
        internal const string MenuPath = DiagnosticsMenu.Root + "Hierarchical Probe (Hierarchy Selection)";

        // θ thresholds in degrees. ~71% area is retained under orthographic
        // projection at θ=45°, ~50% at θ=60°. Below 30° projection is near
        // isometric — that band is the "safe" containment zone.
        static readonly float[] kThetaSamples = { 15f, 30f, 45f, 60f, 90f };

        // K-nearest shells to consider when picking the best parent for a
        // fine face. The 1st-nearest by centroid often isn't the best by
        // angle on tessellated / curved deepest LODs — searching K=10
        // gives near-optimal results in our prior debugging without
        // performance impact (sub-millisecond per fine face).
        const int kShellSearchK = 10;

        [MenuItem(MenuPath, true)]
        static bool Validate()
        {
            if (!DebugUi.Enabled || UiJob.BusyReason != null) return false;
            var go = Selection.activeGameObject;
            return go != null && go.GetComponentInParent<LODGroup>() != null;
        }

        [MenuItem(MenuPath, false, DiagnosticsMenu.Reports + 2)]
        static void RunProbe()
        {
            var lg = Selection.activeGameObject?.GetComponentInParent<LODGroup>();
            if (lg == null) return;
            ProbeAndTell(lg, (path, error) => UiDialogs.Ask("Hierarchical Probe", error == null
                ? $"Done. The Console has the summary, this file every face:\n{path}"
                : "The probe failed:\n" + error, "OK"));
        }

        /// <summary>
        /// The probe of one LODGroup as a job, its end told in the Diagnostics tab. <paramref name="told"/> gets the
        /// CSV it wrote or, with no CSV, why there is none; it is not called after a Cancel.
        /// </summary>
        internal static void ProbeAndTell(LODGroup lg, System.Action<string, string> told = null)
        {
            if (UiJob.BusyReason is string busy) { UvtLog.Warn(UvtLog.Category.Benchmark, "[HierDiag] " + busy); return; }
            string name = lg.name, path = null;
            new UiJob("Hierarchical probe of " + name)
                .InSlices("Comparing the LODs", () => Probing(lg, null, written => path = written))
                .Then((outcome, error) =>
                {
                    if (outcome == UiJobOutcome.Cancelled)
                    {
                        DiagnosticResults.Tell(DiagnosticGroup.Reports, UiState.Warning, "Hierarchical probe of " + name + ": stopped.");
                        return;
                    }
                    if (error == null)
                        DiagnosticResults.Tell(DiagnosticGroup.Reports, UiState.Ok, "Hierarchical probe of " + name + ": done. The Console has the summary.", path);
                    else
                    {
                        UvtLog.Error(UvtLog.Category.Benchmark, $"[HierDiag] Probe failed: {error.Message}\n{error.StackTrace}");
                        DiagnosticResults.Failed(DiagnosticGroup.Reports, "The hierarchical probe failed", error.Message);
                    }
                    told?.Invoke(path, error?.Message);
                })
                .Start();
        }

        // The part of the probe's progress its read of the meshes takes.
        const float kReadShare = 0.2f;

        /// <summary>
        /// The probe of a LODGroup as the steps of a job's sliced stage: a mesh read a step, then every face compared
        /// and the CSV written on a worker. The summary goes to the Console, the CSV's path to <paramref name="written"/>.
        /// With <paramref name="outputDir"/> it is <c>probe.csv</c> there (a benchmark's case), without one a file of
        /// its own under <c>BenchmarkReports/hierdiag_&lt;stamp&gt;/</c>. Throws where there is nothing to compare.
        /// </summary>
        internal static IEnumerator<float> Probing(LODGroup lg, string outputDir, System.Action<string> written)
        {
            string path = ReportPath(lg.name, outputDir);
            var levels = new Levels { name = lg.name };
            using (var read = Reading(lg, levels))
                while (read.MoveNext()) yield return kReadShare * read.Current;

            (string text, bool any) summary = default;
            using (var compare = UiJob.Wait("Comparing the LODs", token =>
                {
                    var records = levels.Compare(token);
                    WriteReport(path, records, token);
                    return (Summary(levels, records), records.Count > 0);
                }, found => summary = found, kReadShare))
                while (compare.MoveNext()) yield return Mathf.Lerp(kReadShare, 1f, levels.Compared);

            if (summary.any) UvtLog.Info(UvtLog.Category.Benchmark, summary.text);
            else UvtLog.Warn(UvtLog.Category.Benchmark, summary.text);
            written(path);
        }

        /// <summary>A LODGroup as the probe reads it: the meshes of each group it can compare.</summary>
        internal sealed class Levels
        {
            internal string name;
            internal int deepest, probed, skipped;
            /// <summary>A mesh group with its mesh by LOD level, null where a level has none; the deepest has one.</summary>
            internal readonly List<(string key, HierarchicalRepack.SourceLod[] lods)> groups = new List<(string, HierarchicalRepack.SourceLod[])>();
            int facesCompared;

            /// <summary>How much of the comparison is over, 0..1. From any thread.</summary>
            internal float Compared
            {
                get
                {
                    long faces = 0;
                    foreach (var (_, lods) in groups)
                        for (int li = 0; li < deepest; li++) faces += (lods[li]?.tris.Length ?? 0) / 3;
                    return faces == 0 ? 1f : (float)Volatile.Read(ref facesCompared) / faces;
                }
            }

            /// <summary>Every face of every finer LOD against its group's deepest one. No Unity object: for a worker.</summary>
            internal List<FaceProbeRecord> Compare(CancellationToken token)
            {
                var records = new List<FaceProbeRecord>();
                foreach (var (key, lods) in groups)
                {
                    token.ThrowIfCancellationRequested();
                    var parents = new DeepestLod(lods[deepest]);
                    if (!parents.Any) { skipped++; continue; }
                    bool any = false;
                    for (int li = 0; li < deepest; li++)
                    {
                        if (lods[li] == null) continue;
                        records.AddRange(parents.Match(key, li, lods[li], token, () => Interlocked.Increment(ref facesCompared)));
                        any = true;
                    }
                    if (any) probed++;
                }
                return records;
            }
        }

        // A mesh a step.
        static IEnumerator<float> Reading(LODGroup lg, Levels levels)
        {
            var lods = lg.GetLODs();
            if (lods.Length < 2)
                throw new System.InvalidOperationException(
                    "LODGroup needs at least 2 LOD levels for hierarchical probe.");
            levels.deepest = lods.Length - 1;

            // Group renderers across LODs by MeshGroupKey so each fine renderer
            // is paired with its deepest-LOD counterpart even when there are
            // many renderers per LOD level (e.g. multi-mesh LODGroups).
            var groups = new Dictionary<string, Renderer[]>();
            for (int li = 0; li < lods.Length; li++)
            {
                var rends = lods[li].renderers;
                if (rends == null) continue;
                foreach (var r in rends)
                {
                    if (r == null) continue;
                    string key = UvToolContext.ExtractGroupKey(r.name);
                    if (!groups.TryGetValue(key, out var arr))
                    {
                        arr = new Renderer[lods.Length];
                        groups[key] = arr;
                    }
                    arr[li] = r;
                }
            }

            if (groups.Count == 0)
                throw new System.InvalidOperationException(
                    "No renderers found under LODGroup.");

            int done = 0, total = groups.Count * lods.Length;
            foreach (var kv in groups)
            {
                if (FilterOf(kv.Value[levels.deepest]) == null)
                {
                    levels.skipped++;
                    done += lods.Length;
                    continue;
                }
                var read = new HierarchicalRepack.SourceLod[lods.Length];
                // Where every level stands now: they are compared, and one may be moved between the steps.
                var toWorld = kv.Value.Select(r => r != null ? r.transform.localToWorldMatrix : Matrix4x4.identity).ToArray();
                for (int li = levels.deepest; li >= 0; li--)
                {
                    var filter = FilterOf(kv.Value[li]);
                    if (filter != null) read[li] = HierarchicalRepack.ReadLod(filter, toWorld[li]);
                    yield return (float)++done / total;
                }
                levels.groups.Add((kv.Key, read));
            }
        }

        // The renderer's filter when it holds a mesh.
        static MeshFilter FilterOf(Renderer renderer)
        {
            var filter = renderer != null ? renderer.GetComponent<MeshFilter>() : null;
            return filter != null && filter.sharedMesh != null ? filter : null;
        }

        internal struct FaceProbeRecord
        {
            public string groupKey;
            public int    lodIndex;             // fine LOD level (0 = LOD0)
            public int    faceIndex;            // index inside fine LOD's tris[]
            // Face-level (v1): nearest deepest-LOD triangle
            public int    parentFaceIndex;
            public float  faceCentroidDistance;
            public float  faceAngleDeg;
            public float  faceAreaRatio;
            // Shell-level (v2): best-angle match among K-nearest deepest-LOD shells
            public int    parentShellIndex;
            public float  shellCentroidDistance;
            public float  shellAngleDeg;
            public float  shellAreaRatio;
            // Shell-level (v3): perpendicular distance from fine centroid to
            // parent shell's plane, normalized by the deepest-LOD mesh diagonal.
            // Distinguishes "fine face is geometrically on top of parent shell"
            // (small d_perp, projects cleanly) from "fine face is floating above
            // the parent shell" (large d_perp — promotion candidate even if
            // angle and ratio both look OK, e.g. a bolt sticking out of a wall
            // with normal parallel to the wall but offset 30cm into space).
            public float  shellPerpDistanceNorm;
            public float  fineArea;
        }

        /// <summary>
        /// The deepest LOD's mesh of a group as the faces of the finer ones are held against it: its faces and the
        /// shells the repack finds on it. Plain data, safe on a worker.
        /// </summary>
        internal sealed class DeepestLod
        {
            readonly HierarchicalRepack.Face3D[] faces;
            readonly HierarchicalRepack.Shell3D[] shells;
            readonly Vector3[] faceCentroids, shellCentroids;
            readonly float diagonal;

            internal DeepestLod(HierarchicalRepack.SourceLod lod)
            {
                faces = lod.Faces();
                faceCentroids = Centroids(lod);
                diagonal = HierarchicalRepack.Diagonal(lod.worldVerts);
                if (diagonal < 1e-6f) diagonal = 1f; // no division by zero
                var options = HierarchicalRepack.Options.Default;
                shells = HierarchicalRepack.ExtractShells(faces,
                    HierarchicalRepack.BuildCanonicalIndices(lod.worldVerts, lod.tris, diagonal),
                    options.shellNormalThresholdDeg, options.shellMergeAngleDeg, new int[faces.Length]);
                shellCentroids = new Vector3[shells.Length];
                for (int si = 0; si < shells.Length; si++)
                {
                    foreach (int f in shells[si].faceIndices)
                        shellCentroids[si] += faceCentroids[f] * faces[f].area;
                    shellCentroids[si] /= shells[si].totalArea;
                }
            }

            /// <summary>Whether any face has area, and so there is a parent to find.</summary>
            internal bool Any => shells.Length > 0;

            /// <summary>
            /// A record per face with area of a finer LOD, in the order of its triangles: the nearest single face by
            /// centroid (face-level reference), and of the K nearest shells the one with the best angle (shell-level
            /// main signal). Every face against every face, O(N×M), on all cores but one; each finds its parents alone,
            /// so the records do not depend on their number. <paramref name="compared"/> is called after each face, on
            /// any of them.
            /// </summary>
            internal List<FaceProbeRecord> Match(string groupKey, int lodIndex, HierarchicalRepack.SourceLod lod,
                CancellationToken token = default, System.Action compared = null)
            {
                var fine = lod.Faces();
                var centroids = Centroids(lod);
                var found = new FaceProbeRecord[fine.Length];
                var cores = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Mathf.Max(1, System.Environment.ProcessorCount - 1) };
                // A core's nearest shells, sorted by distance, nearest first: (distSq, shellIndex).
                Parallel.For(0, fine.Length, cores, () => new (float dsq, int si)[Mathf.Min(kShellSearchK, shells.Length)], (f, _, nearest) =>
                {
                    if (fine[f].area > 0f)
                    {
                        var record = Match(centroids[f], fine[f], nearest);
                        record.groupKey = groupKey;
                        record.lodIndex = lodIndex;
                        record.faceIndex = f;
                        found[f] = record;
                    }
                    compared?.Invoke();
                    return nearest;
                }, _ => { });
                var records = new List<FaceProbeRecord>(fine.Length);
                for (int f = 0; f < fine.Length; f++)
                    if (fine[f].area > 0f) records.Add(found[f]);
                return records;
            }

            FaceProbeRecord Match(Vector3 centroid, HierarchicalRepack.Face3D face, (float dsq, int si)[] nearest)
            {
                // (A) face-level: nearest single deepest-LOD triangle by centroid.
                int   bestFace = -1;
                float bestFaceDistSq = float.MaxValue;
                for (int g = 0; g < faces.Length; g++)
                {
                    if (faces[g].area <= 0f) continue;
                    float dsq = (centroid - faceCentroids[g]).sqrMagnitude;
                    if (dsq < bestFaceDistSq) { bestFaceDistSq = dsq; bestFace = g; }
                }

                // (B) shell-level: K nearest shells by centroid, then pick the
                //     one with the smallest angle to the fine face's normal.
                NearestShells(centroid, nearest);
                int   bestShell = -1;
                float bestShellAngle = float.MaxValue;
                float bestShellDistSq = float.MaxValue;
                foreach (var (dsq, si) in nearest)
                {
                    if (si < 0) break;
                    float angle = AngleDeg(face.normal, shells[si].dominantNormal);
                    if (angle < bestShellAngle)
                    {
                        bestShellAngle  = angle;
                        bestShell       = si;
                        bestShellDistSq = dsq;
                    }
                }

                // Perpendicular distance from fine-face centroid to the parent
                // shell's mean plane. Normalized by the deepest-LOD mesh
                // diagonal so the threshold is scale-invariant. abs(dot(...))
                // — orientation of the shell normal vs the fine face is
                // already captured by the angle metric; what we want here is
                // how far ALONG the shell's normal the fine face sits.
                float perpNorm = 0f;
                if (bestShell >= 0)
                    perpNorm = Mathf.Abs(Vector3.Dot(centroid - shellCentroids[bestShell], shells[bestShell].dominantNormal)) / diagonal;

                return new FaceProbeRecord
                {
                    parentFaceIndex        = bestFace,
                    faceCentroidDistance   = Mathf.Sqrt(bestFaceDistSq),
                    faceAngleDeg           = bestFace >= 0 ? AngleDeg(face.normal, faces[bestFace].normal) : 0f,
                    faceAreaRatio          = bestFace >= 0 ? face.area / faces[bestFace].area : 0f,
                    parentShellIndex       = bestShell,
                    shellCentroidDistance  = Mathf.Sqrt(bestShellDistSq),
                    shellAngleDeg          = bestShell >= 0 ? bestShellAngle : 0f,
                    shellAreaRatio         = bestShell >= 0 ? face.area / shells[bestShell].totalArea : float.PositiveInfinity,
                    shellPerpDistanceNorm  = perpNorm,
                    fineArea               = face.area,
                };
            }

            void NearestShells(Vector3 centroid, (float dsq, int si)[] nearest)
            {
                for (int k = 0; k < nearest.Length; k++) nearest[k] = (float.MaxValue, -1);
                for (int si = 0; si < shells.Length; si++)
                {
                    float dsq = (centroid - shellCentroids[si]).sqrMagnitude;
                    // Insertion into the sorted nearest ones.
                    if (dsq >= nearest[nearest.Length - 1].dsq) continue;
                    int pos = nearest.Length - 1;
                    while (pos > 0 && nearest[pos - 1].dsq > dsq)
                    {
                        nearest[pos] = nearest[pos - 1];
                        pos--;
                    }
                    nearest[pos] = (dsq, si);
                }
            }

            static float AngleDeg(Vector3 a, Vector3 b) => Mathf.Acos(Mathf.Clamp(Vector3.Dot(a, b), -1f, 1f)) * Mathf.Rad2Deg;

            static Vector3[] Centroids(HierarchicalRepack.SourceLod lod)
            {
                var centroids = new Vector3[lod.tris.Length / 3];
                for (int f = 0; f < centroids.Length; f++)
                    centroids[f] = (lod.worldVerts[lod.tris[f * 3]] + lod.worldVerts[lod.tris[f * 3 + 1]] + lod.worldVerts[lod.tris[f * 3 + 2]]) / 3f;
                return centroids;
            }
        }

        // The CSV of a run, not made yet. The main thread's: it asks where the project is.
        static string ReportPath(string lgName, string outputDir)
        {
            // One probe per case: the subfolder identifies the technique.
            if (!string.IsNullOrEmpty(outputDir)) return Path.Combine(outputDir, "probe.csv");
            // Never write into the BenchmarkReports/ root — every run gets its
            // own dated subfolder, matching the unified benchmark layout.
            string stamp = System.DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
            return Path.Combine(SweepRunner.ReportsRoot(), $"hierdiag_{stamp}",
                $"hierdiag_{stamp}_{SweepRunner.SanitizeForPath(string.IsNullOrEmpty(lgName) ? "unnamed" : lgName)}.csv");
        }

        static void WriteReport(string path, List<FaceProbeRecord> records, CancellationToken token)
        {
            var sb = new StringBuilder();
            sb.AppendLine("groupKey,lodIndex,faceIndex," +
                          "parentFaceIndex,faceCentroidDistance,faceAngleDeg,faceAreaRatio," +
                          "parentShellIndex,shellCentroidDistance,shellAngleDeg,shellAreaRatio," +
                          "shellPerpDistanceNorm,fineArea");
            var inv = CultureInfo.InvariantCulture;
            foreach (var r in records)
            {
                sb.Append(CsvUtil.Escape(r.groupKey)).Append(',');
                sb.Append(r.lodIndex.ToString(inv)).Append(',');
                sb.Append(r.faceIndex.ToString(inv)).Append(',');
                sb.Append(r.parentFaceIndex.ToString(inv)).Append(',');
                sb.Append(r.faceCentroidDistance.ToString("R", inv)).Append(',');
                sb.Append(r.faceAngleDeg.ToString("R", inv)).Append(',');
                sb.Append(r.faceAreaRatio.ToString("R", inv)).Append(',');
                sb.Append(r.parentShellIndex.ToString(inv)).Append(',');
                sb.Append(r.shellCentroidDistance.ToString("R", inv)).Append(',');
                sb.Append(r.shellAngleDeg.ToString("R", inv)).Append(',');
                sb.Append(r.shellAreaRatio.ToString("R", inv)).Append(',');
                sb.Append(r.shellPerpDistanceNorm.ToString("R", inv)).Append(',');
                sb.Append(r.fineArea.ToString("R", inv));
                sb.AppendLine();
            }
            token.ThrowIfCancellationRequested();
            WholeFile.WriteAllText(path, sb.ToString());
        }

        static string Summary(Levels levels, List<FaceProbeRecord> records)
        {
            if (records.Count == 0)
                return $"[HierDiag] {levels.name}: 0 face records " +
                    $"(groups probed={levels.probed}, skipped={levels.skipped}).";

            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine($"[HierDiag] '{levels.name}' — {records.Count} fine faces " +
                $"probed against deepest LOD (idx={levels.deepest}). " +
                $"groups: {levels.probed} probed, {levels.skipped} skipped.");

            // Mode A: face-level (naive v1 baseline)
            sb.AppendLine("  FACE-LEVEL (v1: nearest deepest triangle):");
            EmitCoverage(sb, records, r => r.faceAngleDeg);
            EmitRatioStats(sb, records, r => r.faceAreaRatio, "    ");

            // Mode B: shell-level (v2 main signal — matches what HierarchicalRepack would do)
            sb.AppendLine("  SHELL-LEVEL (v2: K=10 nearest shells, best angle):");
            EmitCoverage(sb, records, r => r.shellAngleDeg);
            EmitRatioStats(sb, records, r => r.shellAreaRatio, "    ");

            // Mode C: shell-level perpendicular offset (v3 — distinguishes
            // "fine face is glued to parent shell" from "floating in space
            // above the parent shell"). Threshold buckets correspond to the
            // promotion-criterion proposal in the conversation: <1% = tight,
            // <5% = within typical thickness, <15% = clearly attached, >=15%
            // = promotion candidate (floating detail without geometric parent).
            sb.AppendLine("  SHELL-PERP (v3: |dot(fine.c - shell.c, shell.n)| / meshDiagonal):");
            EmitPerpStats(sb, records, "    ");

            // Combined promotion verdict using the proposed default thresholds:
            //   θ > 60°  OR  ratio > 1.5  OR  perpNorm > 0.05
            // → promote (face gets its own atlas slot rather than projecting
            // into a parent shell).
            int promote = 0;
            foreach (var r in records)
                if (r.shellAngleDeg > 60f || r.shellAreaRatio > 1.5f || r.shellPerpDistanceNorm > 0.05f)
                    promote++;
            float promPct = 100f * promote / records.Count;
            sb.AppendLine($"  PROMOTION (default thresholds θ>60° | ratio>1.5 | perp>5%): " +
                $"{promote}/{records.Count} ({promPct:F1}%) faces would be promoted to their own atlas slot");

            // Per-LOD shell-level breakdown
            var byLod = records.GroupBy(r => r.lodIndex).OrderBy(g => g.Key);
            foreach (var g in byLod)
            {
                int n = g.Count();
                float mAng = g.Average(r => r.shellAngleDeg);
                int s30 = g.Count(r => r.shellAngleDeg < 30f);
                int s60 = g.Count(r => r.shellAngleDeg < 60f);
                float mPerp = g.Average(r => r.shellPerpDistanceNorm);
                int p1 = g.Count(r => r.shellPerpDistanceNorm < 0.01f);
                int p5 = g.Count(r => r.shellPerpDistanceNorm < 0.05f);
                sb.AppendLine($"  LOD{g.Key}: {n,6} faces  shell-θ mean={mAng,5:F1}°  " +
                    $"θ<30°: {100f * s30 / n:F1}%  θ<60°: {100f * s60 / n:F1}%  " +
                    $"perp mean={mPerp,6:F3}  <1%: {100f * p1 / n:F1}%  <5%: {100f * p5 / n:F1}%");
            }

            return sb.ToString();
        }

        static void EmitPerpStats(StringBuilder sb, List<FaceProbeRecord> records, string indent)
        {
            var vals = new List<float>(records.Count);
            foreach (var r in records)
            {
                float v = r.shellPerpDistanceNorm;
                if (!float.IsInfinity(v) && !float.IsNaN(v)) vals.Add(v);
            }
            if (vals.Count == 0) return;
            vals.Sort();
            int total = vals.Count;
            int under1pct  = 0; foreach (var x in vals) if (x < 0.01f) under1pct++;
            int under5pct  = 0; foreach (var x in vals) if (x < 0.05f) under5pct++;
            int under15pct = 0; foreach (var x in vals) if (x < 0.15f) under15pct++;
            sb.AppendLine($"{indent}distribution: p50={Percentile(vals, 0.50):F4}  p90={Percentile(vals, 0.90):F4}  " +
                $"p99={Percentile(vals, 0.99):F4}  max={vals[vals.Count - 1]:F4}");
            sb.AppendLine($"{indent}  <1% mesh diag (glued):   {under1pct,7} / {total} ({100f * under1pct / total:F1}%)");
            sb.AppendLine($"{indent}  <5% mesh diag (attached):{under5pct,7} / {total} ({100f * under5pct / total:F1}%)");
            sb.AppendLine($"{indent}  <15% mesh diag (close):  {under15pct,7} / {total} ({100f * under15pct / total:F1}%)");
            sb.AppendLine($"{indent}  >=15% (floating):        {total - under15pct,7} / {total} ({100f * (total - under15pct) / total:F1}%)");
        }

        static void EmitCoverage(StringBuilder sb, List<FaceProbeRecord> records,
            System.Func<FaceProbeRecord, float> getAngle)
        {
            int total = records.Count;
            foreach (var theta in kThetaSamples)
            {
                int within = 0;
                foreach (var r in records) if (getAngle(r) < theta) within++;
                float pct = 100f * within / total;
                sb.AppendLine($"    θ <{theta,5:F1}°: {within,7} / {total} " +
                              $"({pct,5:F1}%)  retained-area ≥ {Mathf.Cos(theta * Mathf.Deg2Rad) * 100f:F0}%");
            }
        }

        static void EmitRatioStats(StringBuilder sb, List<FaceProbeRecord> records,
            System.Func<FaceProbeRecord, float> getRatio, string indent)
        {
            var ratios = new List<float>(records.Count);
            foreach (var r in records)
            {
                float v = getRatio(r);
                if (!float.IsInfinity(v) && !float.IsNaN(v)) ratios.Add(v);
            }
            if (ratios.Count == 0) return;
            ratios.Sort();
            int over = 0; foreach (var x in ratios) if (x > 1.0f) over++;
            sb.AppendLine($"{indent}area ratio (fine/parent): " +
                $"p50={Percentile(ratios, 0.50):F3}  p90={Percentile(ratios, 0.90):F3}  p99={Percentile(ratios, 0.99):F3}  " +
                $"max={ratios[ratios.Count - 1]:F3}");
            sb.AppendLine($"{indent}  fine LARGER than parent (ratio>1): " +
                $"{over}/{ratios.Count} ({100f * over / ratios.Count:F1}%) → promotion candidates");
        }

        static float Percentile(List<float> sorted, double share)
            => sorted[(int)System.Math.Round(share * (sorted.Count - 1))];
    }
}
