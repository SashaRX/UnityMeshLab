using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    // Far-LOD proxy bench, never part of a normal run: -meshlabStructureProxyBench CASES.json
    // names imported model assets; every case runs each proxy variant through RemeshPipeline
    // (Remesh → Simplify, the path the tool takes) and writes the source and each candidate
    // as raw .bin in the same capture space, plus report.json with counts, times and
    // failures. Tools~/StructureProxyBench/silhouette.py scores the candidates.
    public sealed class StructureProxyBenchRunner
    {
        [Serializable] public sealed class Case { public string name, asset; }
        [Serializable] public sealed class Dataset { public Case[] cases; public string output; public string[] variants; }
        [Serializable] public sealed class Row
        {
            public string model, variant, status, error;
            public int sourceTriangles, triangles;
            public double seconds;
        }
        [Serializable] public sealed class Report { public List<Row> rows = new List<Row>(); }

        // px: one far-footprint pixel in capture units (largest source extent / 64), so
        // tolerances scale with the model the way the 64-pixel view does.
        internal static readonly Dictionary<string, Action<RemeshSettings, float>> Variants = new Dictionary<string, Action<RemeshSettings, float>> {
            ["hull-120"] = (s, px) => { s.sourceShape = RemeshShape.Hull; },
            ["hull-300"] = (s, px) => { s.sourceShape = RemeshShape.Hull; s.hullResolution = 40; s.hullTriangles = 300; },
            ["lod0-300"] = (s, px) => { s.sourceShape = RemeshShape.LOD0; s.voxelResolution = 96; s.trimToSource = false; s.targetTriangles = 300; s.maximumError = 1; },
            ["sp-planar"] = (s, px) => Planar(s),
            ["sp-envelope"] = (s, px) => Envelope(s),
            ["sp-envelope-fill-big"] = (s, px) => { Envelope(s); Fill(s, 12, 5); },
            ["sp-planar-px1"] = (s, px) => { Planar(s); Pixel(s, px, 1); s.structureProxy.FillSmallHoles = true; },
            ["sp-planar-px2"] = (s, px) => { Planar(s); Pixel(s, px, 2); s.structureProxy.FillSmallHoles = true; },
            ["sp-envelope-px05"] = (s, px) => { Envelope(s); Pixel(s, px, .5f); },
            ["sp-envelope-px1"] = (s, px) => { Envelope(s); Pixel(s, px, 1); },
            ["sp-envelope-px2"] = (s, px) => { Envelope(s); Pixel(s, px, 2); },
            ["sp-envelope-px1-cert"] = (s, px) => { Envelope(s); Pixel(s, px, 1); Certify(s, px); },
            ["sp-envelope-px2-cert"] = (s, px) => { Envelope(s); Pixel(s, px, 2); Certify(s, px * 2); },
        };

        // Every distance at k pixels: grid, contour simplification, plane merge, dropped
        // parts, and openings up to a few metres (windows, doors) closed as facade.
        static void Pixel(RemeshSettings s, float px, float k)
        {
            var p = s.structureProxy;
            p.CellSize = px * k * .5f;
            p.ContourTolerance = px * k;
            p.PlaneDistanceTolerance = px * k * .25f;
            p.PlaneAngleDegrees = 5 * k;
            p.MinimumComponentArea = px * px * k * k;
            Fill(s, 12, 5);
        }

        // The certified reductions (bounded boundary cleanup, coarse shell) at a pixel-scale
        // surface error instead of the 55 mm default.
        static void Certify(RemeshSettings s, float error)
        {
            var p = s.structureProxy.Persistent;
            p.EnableBoundedBoundaryCleanup = true; p.MaximumBoundedBoundarySurfaceError = error;
            p.EnableCoarseShell = true; p.MaximumCoarseShellSurfaceError = error;
        }

        // Budget raised so the bench sees what each variant produces instead of a refusal.
        static void Planar(RemeshSettings s) { s.sourceShape = RemeshShape.StructureProxy; s.structureProxy.MaxTriangleCount = 200000; }

        static void Fill(RemeshSettings s, float area, float diameter)
        {
            s.structureProxy.MaximumHoleArea = area;
            s.structureProxy.MaximumHoleDiameter = diameter;
        }

        static void Envelope(RemeshSettings s)
        {
            Planar(s);
            s.structureProxy.Algorithm = StructureProxyAlgorithm.PersistentEnvelope;
        }

        [UnityTest, Timeout(int.MaxValue)]
        public IEnumerator RunBench()
        {
            var args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "-meshlabStructureProxyBench");
            if (index < 0 || index + 1 >= args.Length) Assert.Ignore("Specify cases with -meshlabStructureProxyBench.");
            LogAssert.ignoreFailingMessages = true; // a rejected variant is a result, not a test failure
            var dataset = JsonUtility.FromJson<Dataset>(File.ReadAllText(args[index + 1]));
            var variants = dataset.variants != null && dataset.variants.Length > 0 ? dataset.variants : new List<string>(Variants.Keys).ToArray();
            var report = new Report();
            Directory.CreateDirectory(dataset.output);
            foreach (var model in dataset.cases) {
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(model.asset);
                Assert.That(asset, Is.Not.Null, model.asset);
                var root = (GameObject)PrefabUtility.InstantiatePrefab(asset);
                root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                string folder = Path.Combine(dataset.output, model.name);
                Directory.CreateDirectory(folder);
                bool sourceWritten = false;
                // Only the FBX is copied into the bench project: fill unresolved material
                // slots so capture keeps the geometry (the bench measures shape, not bake).
                var placeholder = AssetDatabase.GetBuiltinExtraResource<Material>("Default-Diffuse.mat");
                foreach (var r in root.GetComponentsInChildren<Renderer>(true)) {
                    var slots = r.sharedMaterials;
                    for (int s = 0; s < slots.Length; ++s) if (!slots[s]) slots[s] = placeholder;
                    r.sharedMaterials = slots;
                }
                var all = root.GetComponentsInChildren<Renderer>(true);
                var extent = new Bounds(); bool any = false;
                foreach (var r in RemeshSource.CollectRenderers(root, true)) { if (any) extent.Encapsulate(r.bounds); else { extent = r.bounds; any = true; } }
                float px = Mathf.Max(extent.size.x, Mathf.Max(extent.size.y, extent.size.z)) / 64f;
                var captured = RemeshSource.CollectRenderers(root, true);
                UnityEngine.Debug.Log($"[MeshLab bench] {model.name}: px {px:F3}, {all.Length} renderers, {captured.Count} captured, " +
                    $"{root.GetComponentsInChildren<LODGroup>(true).Length} LODGroups; " + string.Join(", ", Array.ConvertAll(all, r =>
                        $"{r.name}({(r.enabled ? "" : "off ")}{(r.TryGetComponent<MeshFilter>(out var f) && f.sharedMesh ? f.sharedMesh.name + " " + f.sharedMesh.vertexCount : "no mesh")})")));
                try {
                    foreach (var variant in variants) {
                        var settings = new RemeshSettings();
                        Variants[variant](settings, px);
                        var row = new Row { model = model.name, variant = variant };
                        using var pipeline = new RemeshPipeline();
                        var clock = Stopwatch.StartNew();
                        var run = pipeline.Run(root, settings, RemeshPipeline.Stage.Remesh, RemeshPipeline.Stage.Simplify);
                        while (!run.IsCompleted) yield return null;
                        row.seconds = clock.Elapsed.TotalSeconds;
                        bool ok = !run.IsFaulted && run.Result;
                        row.status = ok ? "ok" : "failed";
                        if (!ok) row.error = run.IsFaulted ? run.Exception?.GetBaseException().Message : pipeline.Status;
                        if (pipeline.Nodes.Count > 0) {
                            var node = pipeline.Primary;
                            var source = node.unfilteredSource ?? node.source;
                            row.sourceTriangles = source.indices.Length / 3;
                            if (!sourceWritten) { Write(Path.Combine(folder, "source.bin"), source.positions, source.indices); sourceWritten = true; }
                            var result = node.simplified ?? node.voxel;
                            if (ok && result != null) {
                                row.triangles = result.TriangleCount;
                                Write(Path.Combine(folder, variant + ".bin"), result.positions, result.indices);
                            }
                        }
                        report.rows.Add(row);
                        UnityEngine.Debug.Log($"[MeshLab bench] {model.name} {variant}: {row.status} {row.triangles} tris {row.seconds:F1}s {row.error}");
                        File.WriteAllText(Path.Combine(dataset.output, "report.json"), JsonUtility.ToJson(report, true));
                    }
                }
                finally { Object.DestroyImmediate(root); }
            }
        }

        static void Write(string path, Vector3[] positions, int[] indices)
        {
            using var writer = new BinaryWriter(File.Create(path));
            writer.Write(positions.Length); writer.Write(indices.Length);
            foreach (var p in positions) { writer.Write(p.x); writer.Write(p.y); writer.Write(p.z); }
            foreach (int i in indices) writer.Write(i);
        }
    }
}
