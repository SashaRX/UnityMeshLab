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
    /// checks raise on levels whose right UV2 is known. Normally it reduces each LOD0.
    /// MESHLAB_METRIC_EXPERIMENT=1 also measures controls and independently reviewed manual
    /// targets. A finished run certifies nothing about the transfer.
    /// </summary>
    public class SyntheticLodReferenceCorpusTests
    {
        /// <summary>
        /// For every LOD0 mesh of every FBX under MESHLAB_FURNITURE_CORPUS: LOD0 onto itself,
        /// then levels reduced from it with vertices kept and with vertices moved, one JSONL row
        /// each, written to MESHLAB_SYNTHETIC_REFERENCE_OUTPUT. MESHLAB_SYNTHETIC_REFERENCE_FACES=1
        /// adds the per-face arrays (the error in texels, the truth and each check's flags).
        /// MESHLAB_SYNTHETIC_REFERENCE_STRESS=1 also measures the independent UV0/seam variants
        /// of each target. The opt-in PR906 experiment adds frozen controls, baseline UV2
        /// faults and reviewed manual pairs without changing the production algorithm.
        /// </summary>
        [UnityTest, Timeout(14400000)]
        public IEnumerator MeasureChecksOnPrivateFurnitureCorpus()
        {
            string root = Environment.GetEnvironmentVariable("MESHLAB_FURNITURE_CORPUS");
            if (string.IsNullOrEmpty(root)) Assert.Ignore("Optional furniture corpus is not configured.");
            bool experiment = FurnitureMetricExperiment.Enabled;
            if (experiment) FurnitureMetricExperiment.RequireRuntime();
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            Assert.IsTrue(Directory.Exists(root), "Corpus directory does not exist.");
            string output = Environment.GetEnvironmentVariable("MESHLAB_SYNTHETIC_REFERENCE_OUTPUT");
            Assert.IsFalse(string.IsNullOrEmpty(output), "Set MESHLAB_SYNTHETIC_REFERENCE_OUTPUT to a fresh JSONL file outside Assets/Packages.");
            output = Path.GetFullPath(output);
            string project = Path.GetDirectoryName(Application.dataPath);
            foreach (string forbidden in new[] { Application.dataPath, Path.Combine(project, "Packages") })
                Assert.IsFalse(output.StartsWith(Path.GetFullPath(forbidden) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            bool perFace = experiment || Environment.GetEnvironmentVariable("MESHLAB_SYNTHETIC_REFERENCE_FACES") == "1";
            bool stress = experiment || Environment.GetEnvironmentVariable("MESHLAB_SYNTHETIC_REFERENCE_STRESS") == "1";
            var manifest = experiment ? FurnitureMetricExperiment.LoadManifest() : null;
            var files = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Where(p => string.Equals(Path.GetExtension(p), ".fbx", StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p, StringComparer.Ordinal).ToArray();
            Assert.That(files.Length, Is.GreaterThan(0), "No FBX under " + root);
            if (manifest != null) {
                var present = new HashSet<string>(files.Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')), StringComparer.Ordinal);
                foreach (var model in manifest.models)
                    if ((model.manualPairs ?? Array.Empty<FurnitureMetricExperiment.Pair>()).Any(p => p.reviewed))
                        Assert.IsTrue(present.Contains(model.model), "Reviewed model is absent from the corpus: " + model.model);
            }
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
                    Mesh[] imported = Array.Empty<Mesh>();
                    FurnitureMetricExperiment.Model tags = null;
                    try {
                        if (experiment) {
                            tags = FurnitureMetricExperiment.FindModel(manifest, model, hash);
                            imported = FurnitureMetricExperiment.ImportCopy(path, bytes);
                        }
                        else {
                            File.WriteAllBytes(path, bytes);
                            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                            importer.isReadable = true; importer.generateSecondaryUV = false;
                            importer.weldVertices = false; importer.SaveAndReimport();
                            imported = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().ToArray();
                        }
                        sources = imported
                            .Where(m => MeshNaming.LodIndex(m.name) == 0).OrderBy(m => m.name, StringComparer.Ordinal).ToList();
                        if (sources.Count == 0) Write(writer, new SyntheticLodReference.Row { model = model, status = "excluded", error = "No LOD0 in this FBX" });
                    }
                    catch (Exception error) {
                        imported = Array.Empty<Mesh>(); sources.Clear();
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
                            string sourceHash = experiment && input != null ? FurnitureMetricExperiment.MeshHash(input.source) : null;
                            foreach (var target in targets) {
                                string referenceHash = experiment ? TransferMeshSnapshot.UvHash(target.reference) : null;
                                foreach (var operation in FurnitureMetricExperiment.Operations(target, input.atlasWidth, input.atlasHeight, perFace, experiment)) {
                                    Record(target, operation, model, hash, group, tags, sourceHash);
                                    yield return null;
                                }
                                if (experiment) Assert.AreEqual(referenceHash, TransferMeshSnapshot.UvHash(target.reference), "Frozen reference changed.");
                            }
                            if (experiment && input != null)
                                Assert.AreEqual(sourceHash, FurnitureMetricExperiment.MeshHash(input.source), "Prepared LOD0 changed during measurement.");
                        }
                        finally { input?.Dispose(); }
                    }
                    if (experiment && imported.Length > 0) {
                        var byName = imported.ToDictionary(m => m.name, StringComparer.Ordinal);
                        var manualTargets = imported.Where(m => MeshNaming.LodIndex(m.name) > 0).ToArray();
                        var reviewed = tags?.manualPairs ?? Array.Empty<FurnitureMetricExperiment.Pair>();
                        foreach (var pair in reviewed.Where(p => p.reviewed && !manualTargets.Any(m => m.name == p.targetMesh))) {
                            ++cases; ++errors;
                            Write(writer, new SyntheticLodReference.Row { model = model, profile = "manual", level = pair.targetMesh,
                                status = "error", error = "Reviewed manual target is absent from this import." });
                        }
                        foreach (var rawTarget in manualTargets) {
                            string group = UvToolContext.ExtractGroupKey(rawTarget.name);
                            var pair = reviewed.SingleOrDefault(p => p.targetMesh == rawTarget.name);
                            if (pair == null || !pair.reviewed) {
                                var skipped = new SyntheticLodReference.Row { model = model, group = group, profile = "manual", level = rawTarget.name,
                                    status = "skipped", error = "Manual truth not reviewed: frozen shared atlas and local frame are unconfirmed." };
                                FurnitureMetricExperiment.Stamp(skipped, model, hash, tags);
                                skipped.truthSource = "unreviewed";
                                Write(writer, skipped); continue;
                            }
                            var targets = new List<SyntheticLodReference.Case>();
                            Mesh rawSource = null;
                            string sourceHash = null, targetHash = null;
                            try {
                                if (!byName.TryGetValue(pair.sourceMesh, out rawSource) || MeshNaming.LodIndex(rawSource.name) != 0
                                    || UvToolContext.ExtractGroupKey(rawSource.name) != group)
                                    throw new InvalidDataException("Reviewed manual pair must name the matching LOD0 in this FBX.");
                                sourceHash = FurnitureMetricExperiment.MeshHash(rawSource);
                                targetHash = FurnitureMetricExperiment.MeshHash(rawTarget);
                                FurnitureMetricExperiment.ValidateReview(pair, sourceHash, targetHash);
                                var baseline = FurnitureMetricExperiment.AuthoredCase(new LodMeshSource(rawSource).Surface,
                                    new LodMeshSource(rawTarget).Surface, rawTarget.name);
                                targets.Add(baseline);
                                if (stress) targets.AddRange(SyntheticLodStressCases.Variants(baseline));
                            }
                            catch (Exception error) {
                                ++cases; ++errors; targets.Clear();
                                Write(writer, new SyntheticLodReference.Row { model = model, group = group, profile = "manual", level = rawTarget.name,
                                    status = "error", error = error.ToString() });
                            }
                            foreach (var target in targets) {
                                string referenceHash = TransferMeshSnapshot.UvHash(target.reference);
                                foreach (var operation in FurnitureMetricExperiment.Operations(target, FurnitureMetricExperiment.Atlas,
                                    FurnitureMetricExperiment.Atlas, perFace: true, experiment: true)) {
                                    Record(target, operation, model, hash, group, tags, sourceHash, targetHash, pair);
                                    yield return null;
                                }
                                Assert.AreEqual(referenceHash, TransferMeshSnapshot.UvHash(target.reference), "Reviewed reference changed.");
                            }
                            if (targets.Count > 0) {
                                Assert.AreEqual(sourceHash, FurnitureMetricExperiment.MeshHash(rawSource), "Imported LOD0 changed.");
                                Assert.AreEqual(targetHash, FurnitureMetricExperiment.MeshHash(rawTarget), "Imported manual LOD changed.");
                            }
                        }
                    }
                    Assert.AreEqual(hash, TransferMeshSnapshot.Hash(File.ReadAllBytes(file)), "Original FBX changed: " + model);
                    if (AssetImporter.GetAtPath(path) != null) Assert.IsTrue(AssetDatabase.DeleteAsset(path));
                    TestContext.WriteLine($"Synthetic reference: {model}; LOD0 meshes={sources.Count}; cases={cases}; errors={errors}");
                    yield return null;
                }
                Write(writer, new SyntheticLodReference.Row { status = "complete", fileCount = files.Length, caseCount = cases, errorCount = errors,
                    unityVersion = experiment ? Application.unityVersion : null, packageHead = experiment ? FurnitureMetricExperiment.Head : null });
                Assert.Greater(cases, 0); Assert.AreEqual(0, errors, "See explicit error rows in " + output);
            }
            finally {
                GroupedShellTransfer.LastTopologyIterations = iterations; GroupedShellTransfer.LastTopologyFixed = fixes;
                GroupedShellTransfer.LastTopologyCapHit = cap;
                Application.SetStackTraceLogType(LogType.Log, logTrace);
                AssetDatabase.DeleteAsset(folder);
            }

            void Record(SyntheticLodReference.Case target, (string kind, string injection, Func<SyntheticLodReference.Row> evaluate) operation,
                string model, string hash, string group, FurnitureMetricExperiment.Model tags, string sourceHash,
                string targetHash = null, FurnitureMetricExperiment.Pair pair = null)
            {
                ++cases;
                SyntheticLodReference.Row row;
                try { row = operation.evaluate(); }
                catch (Exception error) {
                    ++errors;
                    row = new SyntheticLodReference.Row { profile = target.profile, scenario = target.scenario, geometry = target.geometry,
                        level = target.name, status = "error", sampleKind = operation.kind, injection = operation.injection, error = error.ToString() };
                }
                row.model = model; row.group = group;
                if (experiment) FurnitureMetricExperiment.Stamp(row, model, hash, tags, sourceHash, targetHash, target, pair);
                Write(writer, row);
            }
        }

        /// <summary>Flushes each row so an interrupted run cannot pass for a complete one.</summary>
        static void Write(StreamWriter writer, SyntheticLodReference.Row row) => writer.WriteLine(JsonUtility.ToJson(row));
    }
}
