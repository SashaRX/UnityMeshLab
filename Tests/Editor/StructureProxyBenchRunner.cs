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

        internal static readonly Dictionary<string, Action<RemeshSettings>> Variants = new Dictionary<string, Action<RemeshSettings>> {
            ["hull-120"] = s => { s.sourceShape = RemeshShape.Hull; },
            ["hull-300"] = s => { s.sourceShape = RemeshShape.Hull; s.hullResolution = 40; s.hullTriangles = 300; },
            ["lod0-300"] = s => { s.sourceShape = RemeshShape.LOD0; s.voxelResolution = 96; s.trimToSource = false; s.targetTriangles = 300; s.maximumError = 1; },
            ["sp-planar"] = s => Planar(s),
            ["sp-planar-fill"] = s => { Planar(s); Fill(s, 4, 3); s.structureProxy.FillSmallHoles = true; },
            ["sp-envelope"] = s => Envelope(s),
            ["sp-envelope-fill"] = s => { Envelope(s); Fill(s, 4, 3); },
            ["sp-envelope-fill-big"] = s => { Envelope(s); Fill(s, 12, 5); },
            ["sp-envelope-fill-cell25"] = s => { Envelope(s); Fill(s, 4, 3); s.structureProxy.CellSize = .25f; },
            ["sp-envelope-fill-coarse"] = s => { Envelope(s); Fill(s, 4, 3); s.structureProxy.Persistent.EnableCoarseShell = true; },
            ["sp-envelope-fill-primitives"] = s => { Envelope(s); Fill(s, 4, 3); s.structureProxy.Persistent.SupplementInstancePrimitives = true; },
        };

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
                var captured = RemeshSource.CollectRenderers(root, true);
                UnityEngine.Debug.Log($"[MeshLab bench] {model.name}: {all.Length} renderers, {captured.Count} captured, " +
                    $"{root.GetComponentsInChildren<LODGroup>(true).Length} LODGroups; " + string.Join(", ", Array.ConvertAll(all, r =>
                        $"{r.name}({(r.enabled ? "" : "off ")}{(r.TryGetComponent<MeshFilter>(out var f) && f.sharedMesh ? f.sharedMesh.name + " " + f.sharedMesh.vertexCount : "no mesh")})")));
                try {
                    foreach (var variant in variants) {
                        var settings = new RemeshSettings();
                        Variants[variant](settings);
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
