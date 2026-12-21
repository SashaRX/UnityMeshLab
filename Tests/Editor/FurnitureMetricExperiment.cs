using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// Opt-in PR906 measurement support. Nothing here chooses UV2 for production. A
    /// manual LOD's truth is reviewed authored UV2 in a frozen source atlas, never the
    /// nearest-surface answer that a candidate detector is asked to check.
    /// </summary>
    internal static class FurnitureMetricExperiment
    {
        internal const string UnityVersion = "6000.2.6f2";
        internal const string BaselineHead = "f818aac7dc2f1e01f61f4782517cd941c0d4ee3c";
        internal const string ImportProfile = "readable-no-weld-no-generated-uv2";
        internal const string TruthPolicy = "frozen-authored-same-atlas";
        internal const string FollowedSlide = "uv0-followed-slide";
        internal const int Atlas = 512;

        // The wrapper verifies a clean checkout descended from BaselineHead and
        // unchanged production code. A committed experiment has its own SHA.
        internal static string Head
        {
            get {
                string head = Environment.GetEnvironmentVariable("MESHLAB_METRIC_PACKAGE_HEAD");
                if (head == null || head.Length != 40 || head.Any(c => !(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')))
                    throw new InvalidDataException("Run the PowerShell wrapper to verify and record the full checkout SHA.");
                return head;
            }
        }

        [Serializable]
        internal sealed class Manifest
        {
            public int schema = 1;
            public string unityVersion = UnityVersion, packageHead, baselineHead = BaselineHead, importProfile = ImportProfile;
            public Model[] models;
        }

        [Serializable]
        internal sealed class Model
        {
            public string model, modelHash, family;
            /// <summary>A reviewer-declared model stratum, not a claim about every face.</summary>
            public bool thinPanel;
            public Pair[] manualPairs;
        }

        [Serializable]
        internal sealed class Pair
        {
            public string sourceMesh, targetMesh, sourceMeshHash, targetMeshHash;
            /// <summary>Syntactic channel checks only; the reviewer establishes correctness.</summary>
            public bool sourceUv2Valid, targetUv2Valid;
            public int sourceVertices, sourceTriangles, targetVertices, targetTriangles;
            public bool reviewed, manualLod, independentUv0;
            public string reviewer = "", truthPolicy = TruthPolicy;
            public int atlasSide = Atlas;
            /// <summary>LOD0 meshes of the target's group in the FBX; the source is named only when there is exactly one.</summary>
            public int sourceCandidates;
        }

        internal static bool Enabled => Environment.GetEnvironmentVariable("MESHLAB_METRIC_EXPERIMENT") == "1";

        internal const string InventoryOutput = "MESHLAB_METRIC_INVENTORY_OUTPUT";

        /// <summary>
        /// The inventory has its own opt-in: the corpus path alone also turns on the older
        /// furniture tests, and a run of those did not ask for an inventory.
        /// </summary>
        internal static bool InventoryRequested => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(InventoryOutput));

        internal static void RequireRuntime()
        {
            Assert.AreEqual(UnityVersion, Application.unityVersion, "This capture is pinned to the requested Unity editor.");
            Assert.IsNotEmpty(Head, "Run the PowerShell wrapper, which verifies the source checkout before setting its head.");
        }

        internal static Manifest LoadManifest()
        {
            string path = Environment.GetEnvironmentVariable("MESHLAB_METRIC_MANIFEST");
            if (string.IsNullOrEmpty(path)) return null;
            var manifest = JsonUtility.FromJson<Manifest>(File.ReadAllText(path));
            if (manifest == null || manifest.schema != 1 || manifest.unityVersion != UnityVersion
                || manifest.packageHead != Head || manifest.baselineHead != BaselineHead
                || manifest.importProfile != ImportProfile || manifest.models == null)
                throw new InvalidDataException("The manual manifest has an incompatible schema, editor, head or import profile.");
            var models = new HashSet<string>(StringComparer.Ordinal);
            foreach (var model in manifest.models) {
                if (model == null || string.IsNullOrWhiteSpace(model.model) || !models.Add(model.model))
                    throw new InvalidDataException("The manifest needs unique relative model paths.");
                var targets = new HashSet<string>(StringComparer.Ordinal);
                foreach (var pair in model.manualPairs ?? Array.Empty<Pair>())
                    if (pair == null || string.IsNullOrWhiteSpace(pair.targetMesh) || !targets.Add(pair.targetMesh))
                        throw new InvalidDataException("The manifest needs unique manual target names in " + model.model);
            }
            return manifest;
        }

        internal static Model FindModel(Manifest manifest, string model, string hash)
        {
            var found = manifest?.models.SingleOrDefault(m => m.model == model);
            if (found != null && !string.Equals(found.modelHash, hash, StringComparison.Ordinal))
                throw new InvalidDataException("The FBX hash no longer matches the review manifest: " + model);
            return found;
        }

        /// <summary>
        /// The truth policy attests to a manually authored LOD, a shared frozen UV2 atlas,
        /// and the same local coordinate frame. Hashes bind that review to this import.
        /// </summary>
        internal static void ValidateReview(Pair pair, string sourceHash, string targetHash)
        {
            if (pair == null || !pair.reviewed || !pair.manualLod || string.IsNullOrWhiteSpace(pair.reviewer))
                throw new InvalidDataException("A named reviewer must confirm the manually authored LOD and its frozen truth.");
            if (pair.truthPolicy != TruthPolicy || pair.atlasSide != Atlas)
                throw new InvalidDataException("Manual truth must share the frozen 512 atlas and local frame with LOD0.");
            if (string.IsNullOrEmpty(sourceHash) || string.IsNullOrEmpty(targetHash)
                || pair.sourceMeshHash != sourceHash || pair.targetMeshHash != targetHash)
                throw new InvalidDataException("An imported source or target mesh no longer matches its reviewed hash.");
        }

        internal static bool HasFiniteUv(Vector2[] values, int vertices, bool unitSquare)
        {
            if (vertices == 0 || values == null || values.Length != vertices) return false;
            foreach (var value in values)
                if (float.IsNaN(value.x) || float.IsNaN(value.y) || float.IsInfinity(value.x) || float.IsInfinity(value.y)
                    || (unitSquare && (value.x < 0 || value.x > 1 || value.y < 0 || value.y > 1))) return false;
            return true;
        }

        internal static SyntheticLodReference.Case AuthoredCase(LodSurface source, LodSurface target, string name)
        {
            var sourceTriangles = source.AllTriangles(); var targetTriangles = target.AllTriangles();
            if (!HasUsableUv2(source.uv2, source.positions.Length, sourceTriangles) || !HasUsableUv2(target.uv2, target.positions.Length, targetTriangles)
                || !HasFiniteUv(source.uv0, source.positions.Length, false) || !HasFiniteUv(target.uv0, target.positions.Length, false)
                || source.TriangleCount == 0 || target.TriangleCount == 0)
                throw new InvalidDataException("The reviewed pair needs finite UV0 and UV2 inside one atlas, with noncollapsed reference triangles.");
            var ids = new int[target.positions.Length];
            for (int i = 0; i < ids.Length; i++) ids[i] = i;
            return new SyntheticLodReference.Case {
                name = name, profile = "manual", geometry = "corpus-manual", independentReference = true,
                source = source, sourceTriangles = sourceTriangles,
                positions = (Vector3[])target.positions.Clone(), normals = (Vector3[])target.normals?.Clone(),
                uv0 = (Vector2[])target.uv0.Clone(), reference = (Vector2[])target.uv2.Clone(),
                triangles = targetTriangles, vertexSource = ids
            };
        }

        internal static bool HasUsableUv2(Vector2[] uv, int vertices, int[] triangles)
        {
            if (!HasFiniteUv(uv, vertices, true)) return false;
            for (int t = 0; t < triangles.Length; t += 3) {
                Vector2 a = uv[triangles[t]], b = uv[triangles[t + 1]], c = uv[triangles[t + 2]];
                double area = ((double)b.x - a.x) * ((double)c.y - a.y) - ((double)b.y - a.y) * ((double)c.x - a.x);
                if (area != 0) return true;
            }
            return false;
        }

        internal static string MeshHash(Mesh mesh)
        {
            using var hash = new TransferMeshSnapshot.ContentHash();
            hash.Add(mesh);
            return BitConverter.ToString(Convert.FromBase64String(hash.Finish())).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>Exact arrays actually measured, including stress edits, in their order.</summary>
        internal static string CaseHash(SyntheticLodReference.Case target)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(target.independentReference);
            writer.Write(target.positions.Length);
            foreach (var v in target.positions) { writer.Write(v.x); writer.Write(v.y); writer.Write(v.z); }
            writer.Write(target.normals?.Length ?? 0);
            foreach (var v in target.normals ?? Array.Empty<Vector3>()) { writer.Write(v.x); writer.Write(v.y); writer.Write(v.z); }
            foreach (var channel in new[] { target.uv0, target.reference }) {
                writer.Write(channel?.Length ?? 0);
                foreach (var uv in channel ?? Array.Empty<Vector2>()) { writer.Write(uv.x); writer.Write(uv.y); }
            }
            writer.Write(target.triangles.Length);
            foreach (int index in target.triangles) writer.Write(index);
            writer.Write(target.vertexSource.Length);
            foreach (int index in target.vertexSource) writer.Write(index);
            writer.Flush(); return TransferMeshSnapshot.Hash(stream.ToArray());
        }

        internal static void Stamp(SyntheticLodReference.Row row, string model, string hash, Model tags,
            string sourceHash = null, string targetHash = null, SyntheticLodReference.Case target = null, Pair pair = null)
        {
            row.model = model; row.modelHash = hash;
            row.family = string.IsNullOrWhiteSpace(tags?.family) ? hash : tags.family;
            row.thinPanel = tags?.thinPanel ?? false;
            row.independentUv0 = pair?.independentUv0 ?? false;
            row.unityVersion = Application.unityVersion; row.packageHead = Head;
            row.sourceMeshHash = sourceHash; row.targetMeshHash = targetHash;
            bool manual = target?.independentReference ?? row.profile == "manual";
            row.sourceAtlasMode = manual ? "frozen-authored-512" : "prepared-packed-atlas";
            row.requestedResolution = Atlas;
            row.truthSource = manual ? "reviewed-manual" : "vertex-provenance";
            if (target != null) { row.caseHash = CaseHash(target); row.referenceHash = TransferMeshSnapshot.UvHash(target.reference); }
        }

        internal static IEnumerable<(string kind, string injection, Func<SyntheticLodReference.Row> evaluate)> Operations(
            SyntheticLodReference.Case target, int width, int height, bool perFace, bool experiment)
        {
            yield return ("transfer", "none", () => SyntheticLodReference.Run(target, width, height, perFace));
            if (!experiment) yield break;
            yield return ("reference", "none", () => SyntheticLodReference.RunControl(target,
                (Vector2[])target.reference.Clone(), width, height, "none", perFace: true));
            // All UV0 scenarios are transferred and get a correct-reference control. Repeat
            // the full injected-fault suite only on the baseline to bound a private run.
            if (target.scenario == "baseline")
                foreach (string injection in SyntheticLodReferenceControls.Names(target)) {
                    if (injection == "none") continue;
                    yield return ("injected", injection, () => SyntheticLodReference.RunControl(target,
                        SyntheticLodReferenceControls.Inject(target, injection, width, height), width, height, injection, perFace: true));
                }
            if (!target.independentReference && target.scenario == SyntheticLodStressCases.Offset)
                yield return ("injected", FollowedSlide, () => SyntheticLodReference.RunControl(target,
                    InjectFollowedSlide(target, width, height), width, height, FollowedSlide, perFace: true));
        }

        /// <summary>
        /// Deliberately follows a displaced UV0. At each retained source vertex use one
        /// incident donor triangle's UV0-to-UV2 map, not a spatial nearest/facing query.
        /// This is fault construction only: the known UV2 reference stays unchanged.
        /// Curved/non-affine maps need not cancel the detector exactly; that is measured.
        /// </summary>
        internal static Vector2[] InjectFollowedSlide(SyntheticLodReference.Case target, int width, int height)
        {
            if (target.independentReference) throw new ArgumentException("A manual LOD has no retained vertex donors.", nameof(target));
            var source = target.source;
            var donor = new int[source.positions.Length];
            for (int i = 0; i < donor.Length; i++) donor[i] = -1;
            for (int t = 0; t < target.sourceTriangles.Length; t += 3)
                for (int c = 0; c < 3; c++) {
                    int v = target.sourceTriangles[t + c];
                    if (donor[v] < 0) donor[v] = t;
                }
            var uv = (Vector2[])target.reference.Clone();
            for (int v = 0; v < uv.Length; v++) {
                int retained = target.vertexSource[v], t = donor[retained];
                if (t < 0) continue;
                int a = target.sourceTriangles[t], b = target.sourceTriangles[t + 1], c = target.sourceTriangles[t + 2];
                if (SyntheticLodReference.TextureSlide(source.uv0[a], source.uv0[b], source.uv0[c], source.uv2[a], source.uv2[b], source.uv2[c],
                    target.uv0[v], source.uv0[retained], width, height, out double dx, out double dy))
                    uv[v] += new Vector2((float)(dx / width), (float)(dy / height));
            }
            return uv;
        }

        internal static string[] Files(string root)
        {
            Assert.IsTrue(Directory.Exists(root), "Corpus directory does not exist.");
            var files = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Where(p => string.Equals(Path.GetExtension(p), ".fbx", StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p, StringComparer.Ordinal).ToArray();
            Assert.That(files.Length, Is.GreaterThan(0), "No FBX in the corpus.");
            return files;
        }

        internal static string OutputPath(string variable)
        {
            string output = Environment.GetEnvironmentVariable(variable);
            Assert.IsFalse(string.IsNullOrWhiteSpace(output), "Set " + variable + " to a fresh external path.");
            output = Path.GetFullPath(output);
            string project = Path.GetDirectoryName(Application.dataPath);
            foreach (string forbidden in new[] { Application.dataPath, Path.Combine(project, "Packages") })
                Assert.IsFalse(output.StartsWith(Path.GetFullPath(forbidden) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            return output;
        }

        internal static Mesh[] ImportCopy(string path, byte[] bytes)
        {
            // Import must complete before querying the importer or loading its meshes.
            AssetDatabase.StartAssetEditing();
            try {
                File.WriteAllBytes(path, bytes);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            }
            finally { AssetDatabase.StopAssetEditing(); }
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            importer.isReadable = true; importer.generateSecondaryUV = false;
            importer.weldVertices = false; importer.SaveAndReimport();
            var meshes = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().OrderBy(m => m.name, StringComparer.Ordinal).ToArray();
            RequireUniqueNames(meshes);
            return meshes;
        }

        internal static void RequireUniqueNames(IEnumerable<Mesh> meshes)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var mesh in meshes)
                if (!names.Add(mesh.name)) throw new InvalidDataException("Ambiguous mesh name in this FBX: " + mesh.name);
        }

        internal static Model Inventory(string model, string hash, Mesh[] meshes)
        {
            RequireUniqueNames(meshes);
            var pairs = new List<Pair>();
            foreach (var target in meshes.Where(m => MeshNaming.LodIndex(m.name) > 0)) {
                string group = UvToolContext.ExtractGroupKey(target.name);
                var candidates = meshes.Where(m => MeshNaming.LodIndex(m.name) == 0 && UvToolContext.ExtractGroupKey(m.name) == group).ToArray();
                var source = candidates.Length == 1 ? candidates[0] : null;
                pairs.Add(new Pair {
                    sourceMesh = source == null ? "" : source.name, targetMesh = target.name, sourceCandidates = candidates.Length,
                    sourceMeshHash = source == null ? "" : MeshHash(source), targetMeshHash = MeshHash(target),
                    sourceUv2Valid = source != null && HasUsableUv2(source.uv2, source.vertexCount, source.triangles),
                    targetUv2Valid = HasUsableUv2(target.uv2, target.vertexCount, target.triangles),
                    sourceVertices = source == null ? 0 : source.vertexCount, targetVertices = target.vertexCount,
                    sourceTriangles = source == null ? 0 : source.triangles.Length / 3, targetTriangles = target.triangles.Length / 3
                });
            }
            return new Model { model = model, modelHash = hash, family = hash, manualPairs = pairs.ToArray() };
        }
    }
}
