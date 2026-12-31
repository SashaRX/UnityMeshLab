using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static class FoliageNormalTransfer
    {
        internal sealed class Diagnostics
        {
            internal int renderers, faces, selected, transferred, misses, invalidHits, hemisphereFlips, duplicated, canonicalQueries;
            internal double sumDistance, maxDistance, cpuMs, gpuMs;
            internal bool gpu;
            internal double MeanDistance => transferred > 0 ? sumDistance / transferred : 0;
            internal double MissPercent => selected > 0 ? misses * 100.0 / selected : 0;
            internal void Add(Diagnostics d)
            {
                renderers += d.renderers;
                faces += d.faces;
                selected += d.selected;
                transferred += d.transferred;
                misses += d.misses;
                invalidHits += d.invalidHits;
                hemisphereFlips += d.hemisphereFlips;
                duplicated += d.duplicated;
                canonicalQueries += d.canonicalQueries;
                sumDistance += d.sumDistance;
                maxDistance = Math.Max(maxDistance, d.maxDistance);
                cpuMs += d.cpuMs;
                gpuMs += d.gpuMs;
                gpu |= d.gpu;
            }
            public override string ToString() => $"{(gpu ? "GPU" : "CPU")}: {transferred:N0}/{selected:N0} transferred, {misses:N0} misses ({MissPercent:F2}%), " +
                $"{invalidHits} invalid hits, {hemisphereFlips} flips, {duplicated} boundary copies, {canonicalQueries} canonical CPU queries; distance mean/max {MeanDistance:G4}/{maxDistance:G4}; CPU {cpuMs:F1} ms, GPU {gpuMs:F1} ms";
        }

        internal sealed class Result
        {
            internal Vector3[] normals; internal Diagnostics diagnostics;
            internal bool[] transferredVertices;
            internal FoliageTargetSnapshot.ResultArrays arrays;
        }

        internal static TriangleBvh.HitResult[] QueryCpu(TriangleBvh bvh, Vector3[] points, float reach, CancellationToken token)
        {
            var hits = new TriangleBvh.HitResult[points.Length];
            // Each point's query stands alone and writes its own hit: on the cores, the same hits.
            Parallel.For(0, points.Length, OnTheCores(token), i => hits[i] = bvh.FindNearest(points[i], reach));
            return hits;
        }

        static ParallelOptions OnTheCores(CancellationToken token) =>
            new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) };

        internal static async Task<TriangleBvh.HitResult[]> QueryGpu(GpuBvh gpu, TriangleBvh bvh, Vector3[] points, float reach, CancellationToken token, Diagnostics diagnostics = null)
        {
            var clock = Stopwatch.StartNew();
            var queries = new Vector4[points.Length];
            var dummyNormals = new Vector4[points.Length];
            var hits = new GpuBvh.NearestHit[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                queries[i] = new Vector4(points[i].x, points[i].y, points[i].z, reach);
            }

            await gpu.NearestAsync(queries, dummyNormals, queries.Length, false, hits, token);
            if (diagnostics != null)
            {
                diagnostics.gpuMs += clock.Elapsed.TotalMilliseconds;
            }

            clock.Restart();
            var result = new TriangleBvh.HitResult[hits.Length];
            int corrected = await Task.Run(() => Canonicalize(hits, bvh, points, reach, result, token), token);
            if (diagnostics != null)
            {
                diagnostics.canonicalQueries += corrected;
                diagnostics.cpuMs += clock.Elapsed.TotalMilliseconds;
            }
            return result;
        }

        // Floating-point evaluation on a shared edge can select either incident triangle.
        // Canonicalize only ambiguous edge/radius hits and misses through the existing CPU BVH;
        // report these queries rather than concealing a mixed backend or changing shared BVH semantics.
        // On a smoothed proxy those are most of the points, so they go over the cores as QueryCpu's do.
        internal static int Canonicalize(GpuBvh.NearestHit[] hits, TriangleBvh bvh, Vector3[] points, float reach,
            TriangleBvh.HitResult[] result, CancellationToken token)
        {
            int corrected = 0;
            Parallel.For(0, hits.Length, OnTheCores(token), () => 0, (i, _, count) =>
            {
                var hit = hits[i];
                if (hit.tri >= 0 && Math.Min(hit.bary.x, Math.Min(hit.bary.y, hit.bary.z)) > .0001f &&
                    Math.Abs(hit.distSq - reach * reach) > reach * reach * .00001f)
                {
                    result[i] = new TriangleBvh.HitResult { triangleIndex = hit.tri, distSq = hit.distSq, point = hit.point, barycentric = hit.bary };
                    return count;
                }
                result[i] = bvh.FindNearest(points[i], reach);
                return count + 1;
            }, count => Interlocked.Add(ref corrected, count));
            return corrected;
        }

        /// <summary>
        /// Every target's new normals, in the targets' order. Each wait for a worker or for the GPU costs an editor tick, so
        /// the targets go together: on the CPU all in one worker call, on the GPU as many as fill a batch of queries.
        /// The main thread orchestrates the GPU batches; queries and interpolation touch only captured arrays.
        /// </summary>
        internal static async Task<Result[]> Transfer(IReadOnlyList<FoliageTargetSnapshot> targets, RemeshNative.IndexedMesh proxy, TriangleBvh bvh,
            GpuBvh gpu, FoliageNormalsSettings settings, float reach, CancellationToken token)
        {
            var results = new Result[targets.Count];
            if (gpu == null)
            {
                await Task.Run(() =>
                {
                    for (int i = 0; i < results.Length; i++)
                    {
                        var clock = Stopwatch.StartNew();
                        var points = SelectedPoints(targets, i, i + 1, out var selected);
                        var hits = QueryCpu(bvh, points, reach, token);
                        results[i] = Resolve(targets[i], proxy, selected[0], hits, settings, reach, token);
                        results[i].diagnostics.cpuMs = clock.Elapsed.TotalMilliseconds;
                    }
                }, token);
                return results;
            }
            for (int start = 0, end; start < targets.Count; start = end)
            {
                token.ThrowIfCancellationRequested();
                end = BatchEnd(targets, start);
                int from = start, to = end;
                int[][] selected = null;
                var points = await Task.Run(() => SelectedPoints(targets, from, to, out selected), token);
                var queries = new Diagnostics { gpu = true };
                var hits = await QueryGpu(gpu, bvh, points, reach, token, queries);
                await Task.Run(() =>
                {
                    var clock = Stopwatch.StartNew();
                    int offset = 0;
                    for (int i = from; i < to; i++)
                    {
                        var own = new TriangleBvh.HitResult[selected[i - from].Length];
                        Array.Copy(hits, offset, own, 0, own.Length);
                        offset += own.Length;
                        results[i] = Resolve(targets[i], proxy, selected[i - from], own, settings, reach, token);
                    }
                    queries.cpuMs += clock.Elapsed.TotalMilliseconds;
                }, token);
                // The batch's times and corrections are of no one target; they are summed over the targets in the end.
                results[from].diagnostics.Add(queries);
            }
            return results;
        }

        // As many targets as one GPU batch of queries takes, one larger than that on its own.
        internal static int BatchEnd(IReadOnlyList<FoliageTargetSnapshot> targets, int start)
        {
            int end = start + 1;
            long vertices = targets[start].positions.Length;
            while (end < targets.Count && (vertices += targets[end].positions.Length) <= GpuBvh.AsyncBatch) end++;
            return end;
        }

        // The selected vertices of each target from start to end, and their positions one target after another.
        static Vector3[] SelectedPoints(IReadOnlyList<FoliageTargetSnapshot> targets, int start, int end, out int[][] selected)
        {
            selected = new int[end - start][];
            var points = new List<Vector3>();
            for (int i = start; i < end; i++)
            {
                var target = targets[i];
                var own = new List<int>();
                for (int v = 0; v < target.selectedVertices.Length; v++)
                {
                    if (!target.selectedVertices[v]) continue;
                    own.Add(v);
                    points.Add(target.positions[v]);
                }
                selected[i - start] = own.ToArray();
            }
            return points.ToArray();
        }

        internal static Result Resolve(FoliageTargetSnapshot target, RemeshNative.IndexedMesh proxy, int[] selected,
            TriangleBvh.HitResult[] hits, FoliageNormalsSettings settings, float reach, CancellationToken token)
        {
            var r = new Result { normals = (Vector3[])target.localNormals.Clone(), transferredVertices = new bool[target.localNormals.Length],
                diagnostics = new Diagnostics { renderers = 1, faces = target.selectedIndices.Length / 3, selected = selected.Length } };
            for (int k = 0; k < selected.Length; k++)
            {
                if ((k & 1023) == 0)
                {
                    token.ThrowIfCancellationRequested();
                }
                ResolveVertex(target, proxy, selected[k], hits[k], settings, reach, r);
            }
            FoliageNormalRelaxation.Apply(target, r.normals, r.transferredVertices, settings, token);
            ValidateOutput(target, r.normals);
            r.arrays = target.PrepareResult(r.normals, settings.recalculateTangents, token);
            r.diagnostics.duplicated = r.arrays.duplicates;
            return r;
        }

        static bool ValidHit(RemeshNative.IndexedMesh proxy, TriangleBvh.HitResult hit, float reach) =>
            hit.triangleIndex < proxy.TriangleCount && FiniteValues.Finite(hit.distSq) && hit.distSq >= 0 && hit.distSq <= reach * reach &&
            FiniteValues.Finite(hit.point) && FiniteValues.Finite(hit.barycentric) &&
            Math.Abs(hit.barycentric.x + hit.barycentric.y + hit.barycentric.z - 1) < .001f &&
            hit.barycentric.x >= -.001f && hit.barycentric.y >= -.001f && hit.barycentric.z >= -.001f;

        static void ResolveVertex(FoliageTargetSnapshot target, RemeshNative.IndexedMesh proxy, int v,
            TriangleBvh.HitResult hit, FoliageNormalsSettings settings, float reach, Result r)
        {
            if (hit.triangleIndex < 0)
            {
                r.diagnostics.misses++;
                return;
            }
            bool valid = ValidHit(proxy, hit, reach);
            Vector3 n = valid ? Interpolate(proxy, hit.triangleIndex, hit.barycentric) : Vector3.zero;
            if (!valid || !MeshGeometry.UsableNormal(n))
            {
                r.diagnostics.invalidHits++;
                r.diagnostics.misses++;
                return;
            }
            var original = target.captureNormals[v];
            if (settings.alignToOriginalHemisphere && Vector3.Dot(n, original) < 0)
            {
                n = -n;
                r.diagnostics.hemisphereFlips++;
            }
            n = MeshGeometry.UnitDirection(Vector3.Lerp(original, n, settings.transferBlend));
            if (!MeshGeometry.UsableNormal(n))
            {
                r.diagnostics.invalidHits++;
                r.diagnostics.misses++;
                return;
            }
            // Blend 0 and misses retain the original local value exactly.
            r.normals[v] = settings.transferBlend == 0 ? target.localNormals[v] : MeshGeometry.UnitDirection(target.normalCaptureToLocal.MultiplyVector(n));
            r.transferredVertices[v] = true;
            r.diagnostics.transferred++;
            double distance = Math.Sqrt(hit.distSq);
            r.diagnostics.sumDistance += distance;
            r.diagnostics.maxDistance = Math.Max(distance, r.diagnostics.maxDistance);
        }

        static void ValidateOutput(FoliageTargetSnapshot target, Vector3[] normals)
        {
            for (int i = 0; i < normals.Length; i++)
            {
                if (!FiniteValues.Finite(normals[i]) || Math.Abs(normals[i].magnitude - 1) > .01f)
                {
                    throw new InvalidOperationException("Output normal is not finite/unit length.");
                }

                if (!target.selectedVertices[i] && normals[i] != target.localNormals[i])
                {
                    throw new InvalidOperationException("Excluded vertex changed.");
                }
            }
        }

        internal static Vector3 Interpolate(RemeshNative.IndexedMesh proxy, int face, Vector3 bary)
        {
            int f = face * 3;
            return MeshGeometry.UnitDirection(proxy.normals[proxy.indices[f]] * bary.x + proxy.normals[proxy.indices[f + 1]] * bary.y + proxy.normals[proxy.indices[f + 2]] * bary.z);
        }
    }
}
