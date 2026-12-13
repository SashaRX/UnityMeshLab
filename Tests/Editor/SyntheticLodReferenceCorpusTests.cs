using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// Optional private corpus run of <see cref="SyntheticLodReference"/>: what the tool's
    /// checks raise on levels whose right UV2 is known. It reads only each FBX's LOD0 meshes
    /// (the levels are made here), and a finished run certifies nothing about the transfer.
    /// </summary>
    public class SyntheticLodReferenceCorpusTests
    {
        /// <summary>
        /// For every LOD0 mesh of every FBX under MESHLAB_FURNITURE_CORPUS: LOD0 onto itself,
        /// then levels reduced from it with vertices kept and with vertices moved, one JSONL row
        /// each, written to MESHLAB_SYNTHETIC_REFERENCE_OUTPUT. MESHLAB_SYNTHETIC_REFERENCE_FACES=1
        /// adds the per-face arrays (the error in texels, the truth and each check's flags).
        /// MESHLAB_SYNTHETIC_REFERENCE_STRESS=1 also measures the independent UV0/seam variants
        /// of each target. Controlled UV2 faults belong to the separate analytic stress suite.
        /// </summary>
        [UnityTest, Timeout(3600000)]
        public IEnumerator MeasureChecksOnPrivateFurnitureCorpus()
        {
            string root = Environment.GetEnvironmentVariable("MESHLAB_FURNITURE_CORPUS");
            if (string.IsNullOrEmpty(root)) Assert.Ignore("Optional furniture corpus is not configured.");
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            Assert.IsTrue(Directory.Exists(root), "Corpus directory does not exist.");
            string output = Environment.GetEnvironmentVariable("MESHLAB_SYNTHETIC_REFERENCE_OUTPUT");
            Assert.IsFalse(string.IsNullOrEmpty(output), "Set MESHLAB_SYNTHETIC_REFERENCE_OUTPUT to a fresh JSONL file outside Assets/Packages.");
            output = Path.GetFullPath(output);
            string project = Path.GetDirectoryName(Application.dataPath);
            foreach (string forbidden in new[] { Application.dataPath, Path.Combine(project, "Packages") })
                Assert.IsFalse(output.StartsWith(Path.GetFullPath(forbidden) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            bool perFace = Environment.GetEnvironmentVariable("MESHLAB_SYNTHETIC_REFERENCE_FACES") == "1";
            bool stress = Environment.GetEnvironmentVariable("MESHLAB_SYNTHETIC_REFERENCE_STRESS") == "1";
            var files = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Where(p => string.Equals(Path.GetExtension(p), ".fbx", StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p, StringComparer.Ordinal).ToArray();
            Assert.That(files.Length, Is.GreaterThan(0), "No FBX under " + root);
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            using var writer = new StreamWriter(new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
            writer.AutoFlush = true;
            string folder = "Assets/SyntheticReference_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring(7));
            int errors = 0, cases = 0;
            int iterations = GroupedShellTransfer.LastTopologyIterations, fixes = GroupedShellTransfer.LastTopologyFixed;
            bool cap = GroupedShellTransfer.LastTopologyCapHit;
            var logTrace = Application.GetStackTraceLogType(LogType.Log);
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            try {
                foreach (string file in files) {
                    string model = Path.GetRelativePath(root, file).Replace('\\', '/');
                    byte[] bytes = File.ReadAllBytes(file);
                    string hash = TransferMeshSnapshot.Hash(bytes), path = folder + "/source.fbx";
                    var sources = new List<Mesh>();
                    try {
                        File.WriteAllBytes(path, bytes);
                        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                        var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                        importer.isReadable = true; importer.generateSecondaryUV = false;
                        importer.weldVertices = false; importer.SaveAndReimport();
                        sources = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>()
                            .Where(m => MeshNaming.LodIndex(m.name) == 0).OrderBy(m => m.name, StringComparer.Ordinal).ToList();
                        if (sources.Count == 0) Write(writer, new SyntheticLodReference.Row { model = model, status = "excluded", error = "No LOD0 in this FBX" });
                    }
                    catch (Exception error) {
                        ++errors; Write(writer, new SyntheticLodReference.Row { model = model, status = "error", error = error.ToString() });
                    }
                    foreach (var lod0 in sources) {
                        string group = UvToolContext.ExtractGroupKey(lod0.name);
                        var targets = new List<SyntheticLodReference.Case>();
                        TransferBenchmark.Input input = null;
                        try {
                            // The corpus audit's preparation: UV0 edges welded, triangles put in
                            // order, the lightmap packed at 512. LOD0 stands in for the target the
                            // preparation asks for; only its prepared source is read.
                            input = TransferBenchmarkAssets.Prepare(new TransferBenchmarkAssets.Pair {
                                settings = new TransferBenchmarkAssets.Case { asset = path, weldUv0 = true, preOptimize = true },
                                source = lod0, target = lod0, name = model + "/" + lod0.name
                            });
                            var surface = new LodMeshSource(input.source).Surface;
                            var skipped = new List<string>();
                            targets.Add(SyntheticLodReference.Identity(surface, group + " LOD0"));
                            targets.AddRange(SyntheticLodReference.Levels(surface, group, SyntheticLodReference.DefaultErrors, skipped));
                            targets.AddRange(SyntheticLodReference.Levels(surface, group, SyntheticLodReference.DefaultErrors, skipped, moved: true));
                            foreach (var baseline in targets) baseline.geometry = "corpus";
                            if (stress)
                                foreach (var baseline in targets.ToArray()) targets.AddRange(SyntheticLodStressCases.Variants(baseline));
                            foreach (string line in skipped)
                                Write(writer, new SyntheticLodReference.Row { model = model, group = group, status = "skipped", level = line });
                        }
                        catch (Exception error) {
                            ++errors; targets.Clear();
                            Write(writer, new SyntheticLodReference.Row { model = model, group = group, status = "error", error = error.ToString() });
                        }
                        try {
                            foreach (var target in targets) {
                                ++cases;
                                try {
                                    var row = SyntheticLodReference.Run(target, input.atlasWidth, input.atlasHeight, perFace);
                                    row.model = model; row.group = group; Write(writer, row);
                                }
                                catch (Exception error) {
                                    ++errors;
                                    Write(writer, new SyntheticLodReference.Row { model = model, group = group, profile = target.profile, scenario = target.scenario, geometry = target.geometry,
                                        level = target.name, status = "error", error = error.ToString() });
                                }
                                yield return null;
                            }
                        }
                        finally { input?.Dispose(); }
                    }
                    Assert.AreEqual(hash, TransferMeshSnapshot.Hash(File.ReadAllBytes(file)), "Original FBX changed: " + model);
                    Assert.IsTrue(AssetDatabase.DeleteAsset(path));
                    TestContext.WriteLine($"Synthetic reference: {model}; LOD0 meshes={sources.Count}; cases={cases}; errors={errors}");
                    yield return null;
                }
                Write(writer, new SyntheticLodReference.Row { status = "complete", fileCount = files.Length, caseCount = cases, errorCount = errors });
                Assert.Greater(cases, 0); Assert.AreEqual(0, errors, "See explicit error rows in " + output);
            }
            finally {
                GroupedShellTransfer.LastTopologyIterations = iterations; GroupedShellTransfer.LastTopologyFixed = fixes;
                GroupedShellTransfer.LastTopologyCapHit = cap;
                Application.SetStackTraceLogType(LogType.Log, logTrace);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        /// <summary>Flushes each row so an interrupted run cannot pass for a complete one.</summary>
        static void Write(StreamWriter writer, SyntheticLodReference.Row row) => writer.WriteLine(JsonUtility.ToJson(row));
    }
}
