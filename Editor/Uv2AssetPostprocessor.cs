// Uv2AssetPostprocessor.cs — Injects UV2 into imported meshes from sidecar data.
// Triggers on every FBX/model import. If a "_uv2data.asset" sidecar exists next
// to the model file, reads it and applies stored UV2 arrays to matching meshes.
// This mirrors Unity's built-in "Generate Lightmap UVs" approach: the FBX stays
// untouched on disk; UV2 lives only in the imported mesh inside Library/.

using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;

namespace SashaRX.MeshLab
{
    public class Uv2AssetPostprocessor : AssetPostprocessor
    {
        // Mesh.SetUVs only accepts channels 0..7. Channel 0 is a legitimate
        // target (AO bakes can write UV0), so the valid range starts at 0 and
        // only out-of-range values fall back to the UV2 default.
        const int MinReplayUvChannel = 0;
        const int MaxReplayUvChannel = 7;
        const int DefaultReplayUvChannel = 1;

        // Serialized sidecars are untrusted import inputs. Bound expensive candidate
        // comparisons so coincident/quantized vertices cannot make imports quadratic.
        const int MaxRemapCandidateChecks = 1000000;

        // How far apart two roundings of one position may lie: 1 mm. Farther off, a stored vertex is another vertex of the
        // model, and on a small one it may be on another chart.
        const float MaxRoundingDistance = 0.001f;

        // Run well after Bakery and other postprocessors (default order = 0).
        public override int GetPostprocessOrder() => 10000;

        // Bump whenever replay behaviour changes so Unity reimports models that
        // were processed by an older version of this postprocessor. Each bump
        // forces a full reimport, so change it at most once per release.
        public override uint GetVersion() => 4;

        /// <summary>
        /// Paths to bypass during the next reimport. When an apply of UV2 needs the
        /// raw FBX mesh (before any postprocessor modifications), it adds the FBX
        /// path here and reimports. Both OnPreprocessModel and OnPostprocessModel
        /// skip processing for bypassed paths, yielding the untouched FBX mesh.
        /// </summary>
        internal static readonly ImportMarks bypassPaths = new ImportMarks("bypass");

        /// <summary>
        /// Paths whose next import is the input of a UV2 run: the meshes as the FBX holds them, without the
        /// UV2 of the sidecar. That import may stay the model's last one, when the run is stopped or its result
        /// never saved, so unlike a bypassed one it still puts the sidecar's collision at the root's placement:
        /// scenes and prefabs are kept in place for it.
        /// </summary>
        internal static readonly ImportMarks uvInputPaths = new ImportMarks("uv-input");

        /// <summary>
        /// Paths where the FBX was overwritten with processed meshes (UV2 already baked in).
        /// OnPreprocessModel still disables generateSecondaryUV etc. to preserve the baked UV2,
        /// but OnPostprocessModel skips sidecar application to avoid corrupting the mesh
        /// with stale remap data from the old topology.
        /// </summary>
        internal static readonly ImportMarks fbxOverwritePaths = new ImportMarks("fbx-overwrite");

        /// <summary>
        /// Paths where OnPreprocessModel is allowed to modify import settings.
        /// The tool must explicitly register paths before triggering reimport.
        /// This prevents the package from silently changing import settings on
        /// FBX files that happen to have a sidecar nearby.
        /// </summary>
        internal static readonly ImportMarks managedImportPaths = new ImportMarks("managed");

        /// <summary>
        /// Paths that should replay sidecar UV data only for the current import.
        /// After OnPostprocessModel runs, UV entries are cleaned up again if
        /// persistent sidecar mode is disabled.
        /// </summary>
        internal static readonly ImportMarks transientReplayPaths = new ImportMarks("transient-replay");
        internal static readonly ImportMarks.Entries transientReplayEntries = new ImportMarks.Entries("transient-entries");

        internal static void SetTransientReplayEntries(string assetPath, List<MeshUv2Entry> entries)
        {
            if (string.IsNullOrEmpty(assetPath))
                return;

            transientReplayEntries.Set(assetPath, entries);
        }

        struct ApplyStats
        {
            public int fbxVerts;              // vertex count from fresh FBX import
            public int finalVerts;            // vertex count after meshopt + weld
            public bool remapped;             // true if position remap was used
            public bool replayUsed;           // true if deterministic replay was used
            public bool legacyUsed;           // true if legacy path was used
            public int unmatchedVerts;        // vertices with zero UV2 after remap
            public int nearestFallbackCount;  // nearest-unused fallback count
            public int nearestAnyReuseCount;  // nearest-ANY reuse fallback count
            public bool stale;                // fingerprint mismatch detected
            public MeshUv2Entry storedMesh;   // the entry whose stored vertices and faces the mesh was given; null for none
        }

        /// <summary>What one import's replay came to: how many of its meshes, and the vertices of those together.</summary>
        internal struct ReplayTotals
        {
            internal int applied;     // meshes that took their entry
            internal int fbxVerts, finalVerts;
            internal int remapped, replayed, legacy, stale;   // meshes, by how the entry met them
            internal int fallback;    // vertices whose UV came from the nearest stored one
            internal Dictionary<string, MeshUv2Entry> storedMeshes;   // by mesh name, the entries whose stored vertices and faces a mesh was given; null for none
        }

        /// <summary>
        /// Prepares ModelImporter settings before reimport. Called directly by the tool
        /// instead of OnPreprocessModel to avoid triggering mass reimport on package install.
        /// <paramref name="force"/> bypasses the opt-in gate (fbxOverwritePaths/managedImportPaths)
        /// so the CleanupTool Import Settings fixer can apply the same enforcement to any
        /// tool-managed FBX without having to pre-register it.
        /// <paramref name="lockForFbxOverwrite"/> opts in to FBX-overwrite-only enforcements
        /// (keepQuads=true, useFileScale=true, globalScale=1.0) that normalize topology and
        /// scale for the Setup → Repack → Transfer → Export round-trip. These are OFF by
        /// default because they would silently rewrite intentional user settings in
        /// non-overwrite callers (managed UV2 apply, CleanupTool scoped fixers).
        /// Without <paramref name="import"/> the settings are only written into the .meta, for a caller that imports several
        /// models in one pass (<see cref="ModelReimport"/>).
        /// </summary>
        internal static bool PrepareImportSettings(string assetPath, bool force = false, bool peek = false, bool lockForFbxOverwrite = false,
            bool import = true)
        {
            if (bypassPaths.Contains(assetPath)) return false;

            var modelImporter = AssetImporter.GetAtPath(assetPath) as ModelImporter;
            if (modelImporter == null) return false;

            if (!force)
            {
                bool isFbxOverwrite = fbxOverwritePaths.Contains(assetPath);
                bool isManaged = managedImportPaths.Contains(assetPath);
                if (!isFbxOverwrite && !isManaged) return false;
            }

            bool changed = false;
            if (modelImporter.generateSecondaryUV)
            {
                if (!peek) modelImporter.generateSecondaryUV = false;
                changed = true;
                if (!peek) UvtLog.Info($"[UV2 Preprocess] Disabled generateSecondaryUV on '{assetPath}'");
            }
            if (modelImporter.weldVertices)
            {
                if (!peek) modelImporter.weldVertices = false;
                changed = true;
                if (!peek) UvtLog.Info($"[UV2 Preprocess] Disabled weldVertices on '{assetPath}'");
            }
            if (lockForFbxOverwrite)
            {
                // Disable triangulation on (re-)import so quad topology survives a
                // Setup → Repack → Transfer → Export round-trip. Unity FBX Exporter
                // writes whatever topology the source mesh has; keepQuads=false
                // would force the new FBX back to triangles on the next import.
                if (!modelImporter.keepQuads)
                {
                    if (!peek) modelImporter.keepQuads = true;
                    changed = true;
                    if (!peek) UvtLog.Info($"[UV2 Preprocess] Enabled keepQuads on '{assetPath}'");
                }
                // Lock scale to 1:1 metres. Unity FBX Exporter always writes the
                // file in centimetres (1 m mesh → 100 cm in FBX); useFileScale=true
                // applies the cm→m conversion on import and globalScale=1.0 keeps
                // the multiplier neutral. Restoring a .meta with globalScale=0.01
                // (Maya cm preset) would otherwise shrink the re-saved model 100×.
                if (!modelImporter.useFileScale)
                {
                    if (!peek) modelImporter.useFileScale = true;
                    changed = true;
                    if (!peek) UvtLog.Info($"[UV2 Preprocess] Enabled useFileScale on '{assetPath}'");
                }
                if (!Mathf.Approximately(modelImporter.globalScale, 1f))
                {
                    if (!peek) UvtLog.Info($"[UV2 Preprocess] Reset globalScale ({modelImporter.globalScale} → 1.0) on '{assetPath}'");
                    if (!peek) modelImporter.globalScale = 1f;
                    changed = true;
                }
                // Force MikkTSpace tangent recompute on every (re-)import. Unity's
                // FBX Exporter doesn't preserve the Vector4-tangent W (handedness)
                // bit reliably across roundtrips: FBX stores Tangent + Bitangent
                // separately, and importTangents=Import would derive W from that
                // pair, which can flip on mirrored UVs. CalculateMikk recomputes
                // tangents+W from positions+normals+UV0 each time, deterministic
                // across export/import cycles regardless of what the FBX layer
                // chose to save.
                if (modelImporter.importTangents != ModelImporterTangents.CalculateMikk)
                {
                    if (!peek) UvtLog.Info($"[UV2 Preprocess] Set importTangents=CalculateMikk (was {modelImporter.importTangents}) on '{assetPath}'");
                    if (!peek) modelImporter.importTangents = ModelImporterTangents.CalculateMikk;
                    changed = true;
                }
            }
            if (modelImporter.meshCompression != ModelImporterMeshCompression.Off)
            {
                if (!peek) UvtLog.Info($"[UV2 Preprocess] Disabled meshCompression ({modelImporter.meshCompression}) on '{assetPath}'");
                if (!peek) modelImporter.meshCompression = ModelImporterMeshCompression.Off;
                changed = true;
            }
            // Unity 2022.1+ unified optimizeMeshPolygons/Vertices into meshOptimizationFlags.
            if (modelImporter.meshOptimizationFlags != 0)
            {
                if (!peek) UvtLog.Info($"[UV2 Preprocess] Cleared meshOptimizationFlags ({modelImporter.meshOptimizationFlags}) on '{assetPath}'");
                if (!peek) modelImporter.meshOptimizationFlags = 0;
                changed = true;
            }
            if (changed && !peek)
            {
                if (import) modelImporter.SaveAndReimport();
                else AssetDatabase.WriteImportSettingsIfDirty(assetPath);
                return true;
            }

            return changed;
        }

        /// <summary>
        /// The transform paths each model's clips animate in its current import (a sidecar placing
        /// collision at the root): a node they move is not placed. Clips are postprocessed before
        /// the model.
        /// </summary>
        static readonly Dictionary<string, HashSet<string>> animatedPaths = new Dictionary<string, HashSet<string>>(System.StringComparer.Ordinal);

        void OnPostprocessAnimation(GameObject root, AnimationClip clip)
        {
            if (bypassPaths.Contains(assetPath)) return;
            var placed = SidecarStore.Load(assetPath)?.collisionAtRoot;
            if (placed == null || placed.Count == 0) return;
            if (!animatedPaths.TryGetValue(assetPath, out var paths)) animatedPaths[assetPath] = paths = new HashSet<string>(System.StringComparer.Ordinal);
            paths.UnionWith(CollisionRootPlacement.TransformPaths(clip));
        }

        void OnPostprocessModel(GameObject root)
        {
            string modelPath = assetPath;
            // An import a click ran in its own call is named in the log (never one of a job's steps).
            UiHoldMeter.Imported(modelPath);
            // A model new to the project may be prepared by its recipe once the import is over
            // (PrepareOnImport: only for a recipe with Run on First Import on; nothing else here changes).
            PrepareOnImport.Imported(modelPath, assetImporter.importSettingsMissing);
            animatedPaths.TryGetValue(modelPath, out var animated);
            animatedPaths.Remove(modelPath);

            // Bypass: an apply of UV2 needs the raw FBX mesh without any modifications.
            if (bypassPaths.Remove(modelPath))
            {
                UvtLog.Verbose($"[UV2 Postprocess] Bypassed '{modelPath}' (raw FBX mesh requested)");
                return;
            }

            ReplaySidecar(root, modelPath);

            // Collision nodes the sidecar puts at the root's placement (the FBX keeps their offset).
            // Every import, FBX overwrites included: the file never has it. Listed in sidecar mode,
            // they stay placed whatever the mode until cleared, so the scene objects and prefabs
            // kept in place for them stay right. After the replay, which may write a mesh's stored
            // positions.
            CollisionRootPlacement.ApplyOnImport(root, SidecarStore.Load(modelPath)?.collisionAtRoot, modelPath, animated);
        }

        void ReplaySidecar(GameObject root, string modelPath)
        {
            // FBX overwrite: UV2 is already baked into the FBX — skip sidecar application
            // to avoid corrupting the mesh with stale remap data from the old topology.
            if (fbxOverwritePaths.Remove(modelPath))
            {
                UvtLog.Info($"[UV2 Postprocess] Skipped sidecar for '{modelPath}' (FBX overwrite — UV2 already in file)");
                return;
            }

            if (uvInputPaths.Remove(modelPath))
            {
                UvtLog.Verbose($"[UV2 Postprocess] Skipped sidecar for '{modelPath}' (read as the input of a UV2 run)");
                return;
            }

            bool persistentMode = PostprocessorDefineManager.IsEnabled();
            bool isManaged = managedImportPaths.Contains(modelPath);
            bool transientReplay = transientReplayPaths.Remove(modelPath);
            transientReplayEntries.TryGetValue(modelPath, out var transientEntries);
            if (transientReplay)
                transientReplayEntries.Remove(modelPath);

            if (!persistentMode && !isManaged && !transientReplay)
                return;

            string sidecarPath = Uv2DataAsset.GetSidecarPath(modelPath);

            // Load persistent sidecar only when needed. Temporary UV replay data lives in memory.
            var persistentData = AssetDatabase.LoadAssetAtPath<Uv2DataAsset>(sidecarPath);
            bool usingTransientEntries = transientReplay && transientEntries != null;
            if (persistentData == null && !usingTransientEntries)
            {
                managedImportPaths.Remove(modelPath);
                return;
            }

            if (!usingTransientEntries)
            {
                ApplySidecar(root, modelPath, persistentData, isManaged, false);
                return;
            }

            // An asset object of no file, for this import alone: Unity keeps one that nothing destroys, with the UV
            // arrays of every mesh, until a scene is loaded or the scripts are.
            var data = ScriptableObject.CreateInstance<Uv2DataAsset>();
            try
            {
                data.entries = transientEntries;
                if (persistentData != null && persistentData.collisionEntries != null)
                    data.collisionEntries = persistentData.collisionEntries;
                ApplySidecar(root, modelPath, data, isManaged, true);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(data);
            }
        }

        // The data's part in the import: the collision meshes left as positions and faces, then the UV2 of each mesh.
        static void ApplySidecar(GameObject root, string modelPath, Uv2DataAsset data, bool isManaged, bool transient)
        {
            // Collision stripping only runs when explicitly requested via managedImportPaths
            if (isManaged &&
                data.collisionEntries != null && data.collisionEntries.Count > 0)
            {
                var stripped = new HashSet<Mesh>();
                foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf == null || mf.sharedMesh == null) continue;
                    if (!IsManagedCollisionObjectName(mf.gameObject.name, data)) continue;
                    var mesh = mf.sharedMesh;
                    if (!stripped.Add(mesh)) continue;
                    var pos = mesh.vertices;
                    // Each submesh at its own topology: a model imported with Keep Quads has quads.
                    var faces = new (int[] indices, MeshTopology topology)[mesh.subMeshCount];
                    for (int s = 0; s < faces.Length; s++)
                        faces[s] = (mesh.GetIndices(s), mesh.GetTopology(s));
                    mesh.Clear();
                    mesh.vertices = pos;
                    mesh.subMeshCount = faces.Length;
                    for (int s = 0; s < faces.Length; s++)
                        mesh.SetIndices(faces[s].indices, faces[s].topology, s);
                    mesh.RecalculateBounds();
                }
            }

            // Consume managed registration (collision stripping above may have used it).
            managedImportPaths.Remove(modelPath);

            if (data.entries == null || data.entries.Count == 0)
                return;

            // Always apply UV2 from sidecar if entries exist — ensures persistence
            // across Unity restarts even when third-party postprocessors (e.g. Bakery
            // auto-unwrap) overwrite UV2 on every reimport. Our high postprocess order
            // (10000) guarantees we run last and our UV2 data wins.

            var totals = ApplyEntries(root, data);
            if (totals.applied > 0)
            {
                int saved = totals.fbxVerts - totals.finalVerts;
                float pct = totals.fbxVerts > 0 ? saved * 100f / totals.fbxVerts : 0f;
                UvtLog.Info($"[UV2 Postprocess] '{modelPath}': {totals.applied} mesh(es), " +
                            $"{totals.fbxVerts}→{totals.finalVerts} verts (−{saved}, −{pct:F1}%) | " +
                            $"replay={totals.replayed} legacy={totals.legacy} remap={totals.remapped} " +
                            $"stale={totals.stale} fallback={totals.fallback}");

                if (transient)
                {
                    UvtLog.Info($"[UV2 Postprocess] '{modelPath}': transient replay consumed; no sidecar asset changes were written.");
                    return;
                }

                // Read again once Unity's import pipeline is through: whatever changes a mesh after
                // OnPostprocessModel shows only then.
                ReplayedMeshCheck.AfterImport(modelPath, totals.storedMeshes);
            }

        }

        /// <summary>
        /// Gives each mesh of the model its entry, once however many nodes show it: a second pass would find it welded
        /// by the first, weld and remap it again, and report its FBX geometry as changed.
        /// </summary>
        internal static ReplayTotals ApplyEntries(GameObject root, Uv2DataAsset data)
        {
            var meshes = root.GetComponentsInChildren<MeshFilter>(true).Select(filter => filter.sharedMesh)
                .Concat(root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Select(skinned => skinned.sharedMesh))
                .Where(mesh => mesh != null).Distinct();
            var totals = new ReplayTotals();
            foreach (var mesh in meshes)
            {
                if (!ApplyEntryToMesh(data, mesh, out var s)) continue;
                totals.applied++;
                totals.fbxVerts += s.fbxVerts;
                totals.finalVerts += s.finalVerts;
                if (s.remapped) totals.remapped++;
                if (s.replayUsed) totals.replayed++;
                if (s.legacyUsed) totals.legacy++;
                if (s.stale) totals.stale++;
                totals.fallback += s.nearestFallbackCount + s.nearestAnyReuseCount;
                if (s.storedMesh != null)
                {
                    totals.storedMeshes ??= new Dictionary<string, MeshUv2Entry>(System.StringComparer.Ordinal);
                    totals.storedMeshes[mesh.name] = s.storedMesh;
                }
                UvtLog.Verbose($"[UV2 Postprocess] mesh '{mesh.name}': {s.fbxVerts}→{s.finalVerts} verts, " +
                               $"remapped={s.remapped}, replay={s.replayUsed}, legacy={s.legacyUsed}");
            }
            return totals;
        }

        static bool IsManagedCollisionObjectName(string objectName, Uv2DataAsset data)
        {
            if (string.IsNullOrEmpty(objectName) || data?.collisionEntries == null) return false;
            for (int i = 0; i < data.collisionEntries.Count; i++)
            {
                var entry = data.collisionEntries[i];
                if (entry == null || string.IsNullOrEmpty(entry.meshGroupKey)) continue;
                string prefix = entry.meshGroupKey + "_COL";
                if (objectName == prefix) return true;
                if (objectName.StartsWith(prefix + "_Hull")) return true;
            }
            return false;
        }

        /// <summary>Puts the vertices in the order the entry's UV2 was made on. A mesh the optimizer leaves as it is takes
        /// that UV2 by the positions saved with it; an entry without them would give each number to another vertex, so the
        /// answer is false and the mesh stays as imported.</summary>
        internal static bool OptimizeAsSaved(Mesh mesh, MeshUv2Entry entry)
        {
            var result = MeshOptimizer.Optimize(mesh);
            if (result.ok || (entry.vertPositions != null && entry.vertPositions.Length == entry.uv2.Length)) return true;
            UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': the saved UV2 is for the mesh with its vertices optimized, which was " +
                        $"not done ({result.error}), and no position data — Skipped. Make its UV2 again.");
            return false;
        }

        /// <summary>Apply weld (if flagged) + UV2 to a single mesh. Returns true on success.</summary>
        static bool ApplyEntryToMesh(Uv2DataAsset data, Mesh mesh, out ApplyStats stats)
        {
            stats = default;

            // Use robust lookup: try exact name, then fingerprint fallback
            var currentFp = MeshFingerprint.Compute(mesh);
            var entry = data.FindRobust(mesh.name, currentFp);
            if (entry == null || entry.uv2 == null) return false;

            if (!string.IsNullOrEmpty(entry.reverseTransferJson)
                && (entry.vertexRemap == null || entry.vertexRemap.Length != mesh.vertexCount)
                && !SidecarStore.ReverseLegacyTopologySafe(mesh, entry))
            {
                UvtLog.Warn($"[ReverseUV] '{mesh.name}': legacy sidecar cannot reproduce reverse topology or UV2 splits; the imported mesh was left unchanged.");
                return false;
            }

            stats.fbxVerts = mesh.vertexCount;

            // ── Schema version check ──
            if (entry.schemaVersion > Uv2DataAsset.CurrentSchemaVersion)
                UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': sidecar schema v{entry.schemaVersion} > " +
                            $"current v{Uv2DataAsset.CurrentSchemaVersion}. Consider updating the tool.");

            // ── Fingerprint validation ──
            if (entry.sourceFingerprint != null)
            {
                if (!entry.sourceFingerprint.Matches(currentFp))
                {
                    // Only mark stale if vertex/triangle counts actually differ.
                    // Hash-only mismatches (same counts) are typically caused by
                    // FBX importer floating-point non-determinism between reimports,
                    // not real geometry changes. The original remap is still valid
                    // in this case; marking stale would trigger RebuildRemapFromPositions
                    // which can't cover all opt vertices (orphans + dedup collisions),
                    // causing hundreds of unfilled vertices → mesh stretching to origin.
                    bool countsChanged = entry.sourceFingerprint.vertexCount != currentFp.vertexCount
                                      || entry.sourceFingerprint.triangleCount != currentFp.triangleCount;
                    if (countsChanged)
                    {
                        UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': FBX geometry changed since sidecar was created " +
                                    $"(verts: {entry.sourceFingerprint.vertexCount}→{currentFp.vertexCount}, " +
                                    $"tris: {entry.sourceFingerprint.triangleCount}→{currentFp.triangleCount}). " +
                                    "Sidecar may be stale.");
                        stats.stale = true;
                    }
                    else
                    {
                        UvtLog.Verbose($"[UV2 Postprocess] '{mesh.name}': fingerprint hash mismatch but " +
                                       $"vertex/triangle counts match ({currentFp.vertexCount} verts, " +
                                       $"{currentFp.triangleCount} tris) — trusting original remap " +
                                       "(likely FBX importer FP non-determinism).");
                    }
                }
            }

            bool symmetryStep = ResolveSymmetrySplitStep(entry);

            // ── Deterministic replay path (variant B) ──
            // If sidecar has a stored vertexRemap, replay the optimization
            // by table lookup instead of re-running MeshOptimizer + UvEdgeWeld.
            // This guarantees byte-identical results across Unity's verification passes.
            if (entry.vertexRemap != null && entry.vertexRemap.Length > 0)
            {
                if (entry.vertexRemap.Length != mesh.vertexCount)
                {
                    UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': remap length mismatch " +
                                $"(remap={entry.vertexRemap.Length}, mesh={mesh.vertexCount}) — falling back to legacy path.");
                }
                else
                {
                    bool ok = ReplayOptimization(mesh, entry, stats.stale);
                    if (ok)
                    {
                        stats.finalVerts = mesh.vertexCount;
                        stats.remapped = false;
                        stats.replayUsed = true;
                        if (HasGroundTruth(entry)) stats.storedMesh = entry;
                        ApplyStoredUvChannelsDirect(mesh, entry);
                        UvtLog.Verbose($"[UV2 Postprocess] '{mesh.name}': replay path includes " +
                                       $"meshopt={entry.stepMeshopt}, edgeWeld={entry.stepEdgeWeld}, symmetrySplit={symmetryStep}");
                        return true;
                    }
                    UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': replay failed — falling back to legacy path.");
                }
            }

            // ── Legacy path (no replay data in sidecar: every one written today) ──
            if (!string.IsNullOrEmpty(entry.reverseTransferJson)
                && !SidecarStore.ReverseLegacyTopologySafe(mesh, entry)) return false;
            stats.legacyUsed = true;

            // Warn if mesh was modified but has no replay data
            if (entry.welded || entry.edgeWelded || symmetryStep)
            {
                UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': mesh was modified " +
                            $"(welded={entry.welded}, edgeWelded={entry.edgeWelded}, symmetrySplit={symmetryStep}) but no replay data — " +
                            "using non-deterministic legacy path.");
            }

            if (entry.welded && !OptimizeAsSaved(mesh, entry)) return false;

            if (entry.edgeWelded)
            {
                // The weld the entry was made with, so its UV2 meets the same vertices: an entry
                // older than the edge-relative weld replays the weld without that limit.
                var welded = Uv0Analyzer.UvEdgeWeld(mesh,
                    relativeToEdges: entry.schemaVersion >= Uv2DataAsset.EdgeRelativeWeldSchemaVersion);
                if (welded != null && welded != mesh)
                {
                    try
                    {
                        var uvWidths = Enumerable.Range(0, 8).Select(ch => UvWidth(mesh, ch)).ToArray();
                        mesh.Clear();
                        mesh.indexFormat = welded.indexFormat;
                        mesh.vertices = welded.vertices;
                        mesh.normals = welded.normals;
                        mesh.tangents = welded.tangents;
                        mesh.colors = welded.colors;
                        for (int ch = 0; ch < 8; ch++)
                            CopyUvChannel(welded, mesh, ch, uvWidths[ch]);
                        mesh.boneWeights = welded.boneWeights;
                        mesh.bindposes = welded.bindposes;
                        mesh.subMeshCount = welded.subMeshCount;
                        for (int s = 0; s < welded.subMeshCount; s++)
                            mesh.SetIndices(welded.GetIndices(s), welded.GetTopology(s), s);
                        mesh.RecalculateBounds();
                    }
                    finally
                    {
                        // Its channels are copied into the imported mesh: the welded copy itself
                        // would otherwise stay in memory after every import of the model.
                        UnityEngine.Object.DestroyImmediate(welded);
                    }
                }
            }

            if (entry.uv2.Length != mesh.vertexCount)
            {
                if (entry.vertPositions == null || entry.vertPositions.Length == 0)
                {
                    UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': vertex count mismatch " +
                                    $"(mesh={mesh.vertexCount}, uv2={entry.uv2.Length}), no position data — Skipped.");
                    return false;
                }
                UvtLog.Info($"[UV2 Postprocess] '{mesh.name}': vertex count mismatch " +
                                $"(mesh={mesh.vertexCount}, uv2={entry.uv2.Length}) — will remap by position.");
            }

            stats.finalVerts = mesh.vertexCount;

            int primaryTargetUvChannel = ResolvePrimaryTargetUvChannel(entry.targetUvChannel, mesh.name);
            string primaryLabel = $"channel {primaryTargetUvChannel}";
            var primary = RemapUvSetIfNeeded(entry, entry.uv2, mesh, primaryLabel);
            var uv2 = primary.uv;
            stats.remapped = primary.remapped;
            stats.nearestFallbackCount = primary.nearestFallbackCount;
            stats.nearestAnyReuseCount = primary.nearestAnyReuseCount;
            stats.unmatchedVerts = primary.unmatchedCount;
            // A partially resolved remap is worse than no remap: it would flatten
            // the untouched tail of the channel to (0,0). RemapUvSetIfNeeded has
            // already logged the reason.
            if (uv2 == null || uv2.Length != mesh.vertexCount)
                return false;
            mesh.SetUVs(primaryTargetUvChannel, uv2);
            if (entry.HasAuxiliaryUv &&
                IsValidReplayUvChannel(entry.auxiliaryTargetUvChannel, mesh.name, "auxiliary"))
            {
                var auxiliaryUv = RemapUvSetIfNeeded(entry, entry.auxiliaryUv, mesh, $"channel {entry.auxiliaryTargetUvChannel}").uv;
                if (auxiliaryUv != null && auxiliaryUv.Length == mesh.vertexCount)
                    mesh.SetUVs(entry.auxiliaryTargetUvChannel, auxiliaryUv);
            }
            return true;
        }

        static int UvWidth(Mesh mesh, int channel)
        {
            var attribute = UnityEngine.Rendering.VertexAttribute.TexCoord0 + channel;
            return mesh.HasVertexAttribute(attribute) ? mesh.GetVertexAttributeDimension(attribute) : 0;
        }

        // A channel with the components it is to have: the weld gives its copy four in every channel past UV2.
        static void CopyUvChannel(Mesh from, Mesh to, int channel, int width)
        {
            var uv = new List<Vector4>();
            from.GetUVs(channel, uv);
            if (uv.Count == 0) return;
            if (width <= 2) to.SetUVs(channel, uv.ConvertAll(v => (Vector2)v));
            else if (width == 3) to.SetUVs(channel, uv.ConvertAll(v => (Vector3)v));
            else to.SetUVs(channel, uv);
        }

        static void ApplyStoredUvChannelsDirect(Mesh mesh, MeshUv2Entry entry)
        {
            if (mesh == null || entry?.uv2 == null) return;

            int primaryTargetUvChannel = ResolvePrimaryTargetUvChannel(entry.targetUvChannel, mesh.name);
            if (entry.uv2.Length == mesh.vertexCount)
                mesh.SetUVs(primaryTargetUvChannel, entry.uv2);

            ApplyAuxiliaryUvChannel(mesh, entry);
        }

        static void ApplyAuxiliaryUvChannel(Mesh mesh, MeshUv2Entry entry)
        {
            if (mesh == null || entry == null || !entry.HasAuxiliaryUv) return;
            if (!IsValidReplayUvChannel(entry.auxiliaryTargetUvChannel, mesh.name, "auxiliary")) return;
            if (entry.auxiliaryUv.Length != mesh.vertexCount) return;
            mesh.SetUVs(entry.auxiliaryTargetUvChannel, entry.auxiliaryUv);
        }

        static int ResolvePrimaryTargetUvChannel(int channel, string meshName)
        {
            if (channel >= MinReplayUvChannel && channel <= MaxReplayUvChannel)
                return channel;

            UvtLog.Warn($"[UV2 Postprocess] '{meshName}': sidecar primary UV channel {channel} is invalid; " +
                        "using channel 1 (UV2) instead.");
            return DefaultReplayUvChannel;
        }

        static bool IsValidReplayUvChannel(int channel, string meshName, string label)
        {
            if (channel >= MinReplayUvChannel && channel <= MaxReplayUvChannel)
                return true;

            UvtLog.Warn($"[UV2 Postprocess] '{meshName}': sidecar {label} UV channel {channel} is invalid; skipped.");
            return false;
        }

        static bool ResolveSymmetrySplitStep(MeshUv2Entry entry)
        {
            if (entry == null) return false;
            if (entry.stepSymmetrySplit) return true;

            // Backward-compatible fallback for old sidecars without explicit symmetry flag:
            // schema v0/v1 entries may still have replay data that implies topology changes.
            if (entry.schemaVersion <= 1 &&
                entry.hasReplayData &&
                entry.vertexRemap != null && entry.vertexRemap.Length > 0 &&
                !entry.stepMeshopt && !entry.stepEdgeWeld)
            {
                return true;
            }

            return false;
        }

        // Whether the entry keeps every vertex of the mesh it was made for. Only an old sidecar's does; in one written
        // now, or read back by Unity, the array is there and empty.
        internal static bool HasGroundTruth(MeshUv2Entry entry) =>
            entry.optimizedPositions != null && entry.optimizedPositions.Length > 0 &&
            entry.optimizedPositions.Length == entry.optimizedVertexCount;

        /// <summary>
        /// Deterministic mesh rebuild from stored remap table.
        /// Takes raw FBX mesh, applies stored vertex remap + triangle indices
        /// to produce the exact same optimized mesh every time.
        /// No MeshOptimizer or UvEdgeWeld calls — pure table-driven permutation.
        ///
        /// Vertex order correctness: an apply of UV2 pre-disables generateSecondaryUV
        /// before building the remap, so the reimported mesh seen here has the same
        /// vertex order as e.fbxMesh had when the remap was computed.
        /// </summary>
        static bool ReplayOptimization(Mesh mesh, MeshUv2Entry entry, bool stale = false)
        {
            int rawCount = mesh.vertexCount;
            int optCount = entry.optimizedVertexCount;
            int[] remap = entry.vertexRemap;

            if (optCount <= 0 || entry.optimizedTriangles == null || entry.submeshTriangleCounts == null)
                return false;

            // ── Stale fingerprint: rebuild remap from stored raw positions ──
            if (stale && entry.vertPositions != null && entry.vertPositions.Length > 0)
            {
                remap = RebuildRemapFromPositions(mesh, entry);
                if (remap == null)
                {
                    UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': remap rebuild failed — replay aborted.");
                    return false;
                }
            }

            // ── Hard validation ──
            // Remap length must match reimported vertex count
            if (remap.Length != rawCount)
            {
                UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': remap.Length ({remap.Length}) != " +
                            $"mesh.vertexCount ({rawCount}) — replay aborted.");
                return false;
            }

            // Check UV2 length matches optimized vertex count
            if (entry.uv2.Length != optCount)
            {
                UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': uv2.Length ({entry.uv2.Length}) != " +
                            $"optimizedVertexCount ({optCount}) — replay aborted.");
                return false;
            }

            // Validate each submesh count before it is used for allocation/copying.
            // Accumulate as long so crafted counts cannot wrap around to a valid total.
            long totalTriIndices = 0;
            foreach (int c in entry.submeshTriangleCounts)
            {
                if (c < 0 || c % 3 != 0)
                {
                    UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': invalid submesh triangle-index count " +
                                $"({c}) — replay aborted.");
                    return false;
                }

                totalTriIndices += c;
                if (totalTriIndices > entry.optimizedTriangles.Length)
                {
                    UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': submesh triangle-index counts exceed " +
                                $"optimizedTriangles.Length ({entry.optimizedTriangles.Length}) — replay aborted.");
                    return false;
                }
            }
            if (totalTriIndices != entry.optimizedTriangles.Length)
            {
                UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': sum(submeshTriCounts)={totalTriIndices} != " +
                            $"optimizedTriangles.Length={entry.optimizedTriangles.Length} — replay aborted.");
                return false;
            }

            // Validate remap bounds and check for negative indices in triangles
            for (int i = 0; i < rawCount; i++)
            {
                if (remap[i] < -1) // -1 is valid (removed vertex), anything less is corruption
                {
                    UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': remap[{i}]={remap[i]} is invalid — replay aborted.");
                    return false;
                }
                if (remap[i] >= optCount)
                {
                    UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': remap[{i}]={remap[i]} >= optCount={optCount} — replay aborted.");
                    return false;
                }
            }

            // Validate triangle indices: no negative, no out-of-range
            int maxIdx = -1;
            for (int i = 0; i < entry.optimizedTriangles.Length; i++)
            {
                int idx = entry.optimizedTriangles[i];
                if (idx < 0)
                {
                    UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': negative triangle index at [{i}] — replay aborted.");
                    return false;
                }
                if (idx > maxIdx) maxIdx = idx;
            }
            if (maxIdx >= optCount)
            {
                UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': max triangle index {maxIdx} >= " +
                            $"optimizedVertexCount {optCount} — replay aborted.");
                return false;
            }

            // ── Read all channels from raw FBX mesh ──
            var rawPos     = mesh.vertices;
            var rawNormals = mesh.normals;
            var rawTangents = mesh.tangents;
            var rawColors  = mesh.colors32;
            var rawBoneW   = mesh.boneWeights;
            var rawBindP   = mesh.bindposes;

            // Read UV channels (0–7, skip channel 1 which is UV2 — we'll write that from sidecar)
            var rawUvs = new List<Vector2>[8];
            for (int ch = 0; ch < 8; ch++)
            {
                if (ch == 1) continue; // UV2 comes from sidecar
                var attr = (UnityEngine.Rendering.VertexAttribute)((int)UnityEngine.Rendering.VertexAttribute.TexCoord0 + ch);
                if (!mesh.HasVertexAttribute(attr)) continue;
                rawUvs[ch] = new List<Vector2>();
                mesh.GetUVs(ch, rawUvs[ch]);
            }

            // ── Build optimized arrays via remap ──
            // If ground-truth vertex data is available, use it DIRECTLY for positions/normals/tangents.
            // This completely bypasses the remap for geometry, eliminating all remap-related vertex errors.
            // The remap is only used for UV channels and as a fallback for legacy color data.
            bool hasGroundTruth = HasGroundTruth(entry);

            var optPos = new Vector3[optCount];
            var optNormals = rawNormals != null && rawNormals.Length == rawCount ? new Vector3[optCount] : null;
            var optTangents = rawTangents != null && rawTangents.Length == rawCount ? new Vector4[optCount] : null;
            // Colors have two possible sources and the sidecar's optimized colors
            // are the authoritative one (they survive merges and orphans that the
            // remap cannot reconstruct). Allocating only when the RAW FBX carries
            // colors dropped them entirely for the common case of a mesh whose
            // colors were produced after import — e.g. baked vertex AO — because
            // the raw mesh has no color channel at all.
            bool hasRawColors = rawColors != null && rawColors.Length == rawCount;
            bool hasOptimizedColors = hasGroundTruth &&
                                      entry.optimizedColors != null &&
                                      entry.optimizedColors.Length == optCount;
            var optColors = hasRawColors || hasOptimizedColors ? new Color32[optCount] : null;

            var optUvs = new List<Vector2>[8];
            for (int ch = 0; ch < 8; ch++)
            {
                if (ch == 1) continue;
                if (rawUvs[ch] != null && rawUvs[ch].Count == rawCount)
                {
                    optUvs[ch] = new List<Vector2>(new Vector2[optCount]);
                }
            }

            if (hasGroundTruth)
            {
                // Positions/normals/tangents from ground truth — these don't change during
                // weld (meshopt dedup is byte-exact, EdgeWeld only removes vertices at same pos).
                System.Array.Copy(entry.optimizedPositions, optPos, optCount);
                if (optNormals != null && entry.optimizedNormals != null && entry.optimizedNormals.Length == optCount)
                    System.Array.Copy(entry.optimizedNormals, optNormals, optCount);
                if (optTangents != null && entry.optimizedTangents != null && entry.optimizedTangents.Length == optCount)
                    System.Array.Copy(entry.optimizedTangents, optTangents, optCount);
                if (hasOptimizedColors)
                    System.Array.Copy(entry.optimizedColors, optColors, optCount);

                // UV channels and legacy colors — from remap (UV0 is modified by weld,
                // so it must come from the raw FBX). Optimized colors remain authoritative
                // because merged and orphan vertices cannot always be reconstructed by remap.
                bool remapColors = optColors != null && !hasOptimizedColors && hasRawColors;
                for (int i = 0; i < rawCount; i++)
                {
                    int dst = remap[i];
                    if (dst < 0) continue;
                    if (remapColors) optColors[dst] = rawColors[i];
                    for (int ch = 0; ch < 8; ch++)
                    {
                        if (ch == 1 || optUvs[ch] == null) continue;
                        optUvs[ch][dst] = rawUvs[ch][i];
                    }
                }

                // Orphan UV0 fill (orphan positions/normals/tangents already in ground truth)
                if (entry.orphanIndices != null && entry.orphanIndices.Length > 0)
                {
                    for (int k = 0; k < entry.orphanIndices.Length; k++)
                    {
                        int dst = entry.orphanIndices[k];
                        if (dst < 0 || dst >= optCount) continue;
                        if (optUvs[0] != null && entry.orphanUv0 != null && k < entry.orphanUv0.Length)
                            optUvs[0][dst] = entry.orphanUv0[k];
                    }
                }

                UvtLog.Info($"[UV2 Postprocess] '{mesh.name}': ground-truth geometry + remap UV ({optCount} verts)");
            }
            else
            {
                // Legacy path: all data from remap
                for (int i = 0; i < rawCount; i++)
                {
                    int dst = remap[i];
                    if (dst < 0) continue;

                    optPos[dst] = rawPos[i];
                    if (optNormals != null) optNormals[dst] = rawNormals[i];
                    if (optTangents != null) optTangents[dst] = rawTangents[i];
                    if (optColors != null) optColors[dst] = rawColors[i];

                    for (int ch = 0; ch < 8; ch++)
                    {
                        if (ch == 1 || optUvs[ch] == null) continue;
                        optUvs[ch][dst] = rawUvs[ch][i];
                    }
                }

                // ── Fill orphan vertices (SymmetrySplit boundary verts, etc.) ──
                if (entry.orphanIndices != null && entry.orphanIndices.Length > 0)
                {
                    for (int k = 0; k < entry.orphanIndices.Length; k++)
                    {
                        int dst = entry.orphanIndices[k];
                        if (dst < 0 || dst >= optCount) continue;
                        if (entry.orphanPositions != null && k < entry.orphanPositions.Length)
                            optPos[dst] = entry.orphanPositions[k];
                        if (optNormals != null && entry.orphanNormals != null && k < entry.orphanNormals.Length)
                            optNormals[dst] = entry.orphanNormals[k];
                        if (optTangents != null && entry.orphanTangents != null && k < entry.orphanTangents.Length)
                            optTangents[dst] = entry.orphanTangents[k];
                        if (optUvs[0] != null && entry.orphanUv0 != null && k < entry.orphanUv0.Length)
                            optUvs[0][dst] = entry.orphanUv0[k];
                    }
                    UvtLog.Verbose($"[UV2 Postprocess] '{mesh.name}': filled {entry.orphanIndices.Length} orphan vertices from sidecar");
                }

                // ── Detect and fix unfilled vertices (would cause 3D stretching to origin) ──
                // Unfilled vertices happen when BuildVertexRemap couldn't match some raw FBX
                // vertices to optimized vertices (e.g. UvEdgeWeld averaged positions).
                // Safety net: use stored vertPositions/vertUv0 from sidecar to fill them.
                {
                    // Build set of indices actually referenced by triangles
                    var referenced = new HashSet<int>();
                    for (int i = 0; i < entry.optimizedTriangles.Length; i++)
                        referenced.Add(entry.optimizedTriangles[i]);

                    // Find unfilled referenced vertices
                    var unfilledIndices = new List<int>();
                    foreach (int idx in referenced)
                    {
                        if (idx < optCount && optPos[idx] == Vector3.zero)
                        {
                            bool allZero = true;
                            if (optNormals != null && optNormals[idx].sqrMagnitude > 0) allZero = false;
                            if (allZero && optUvs[0] != null && optUvs[0][idx].sqrMagnitude > 0) allZero = false;
                            if (allZero) unfilledIndices.Add(idx);
                        }
                    }

                    if (unfilledIndices.Count > 0 &&
                        entry.vertPositions != null && entry.vertPositions.Length > 0)
                    {
                        int fixed_ = 0;
                        int[] origRemap = entry.vertexRemap;

                        var optToRaw = new Dictionary<int, int>();
                        if (origRemap != null)
                        {
                            for (int i = 0; i < origRemap.Length; i++)
                            {
                                int dst = origRemap[i];
                                if (dst >= 0 && !optToRaw.ContainsKey(dst))
                                    optToRaw[dst] = i;
                            }
                        }

                        // The unfilled vertex takes every channel of the raw vertex it stands for.
                        void FillFromRaw(int idx, int raw)
                        {
                            optPos[idx] = rawPos[raw];
                            if (optNormals != null && rawNormals != null && raw < rawNormals.Length)
                                optNormals[idx] = rawNormals[raw];
                            if (optTangents != null && rawTangents != null && raw < rawTangents.Length)
                                optTangents[idx] = rawTangents[raw];
                            if (optColors != null && rawColors != null && raw < rawColors.Length)
                                optColors[idx] = rawColors[raw];
                            for (int ch = 0; ch < 8; ch++)
                            {
                                if (ch == 1 || optUvs[ch] == null || rawUvs[ch] == null) continue;
                                if (raw < rawUvs[ch].Count)
                                    optUvs[ch][idx] = rawUvs[ch][raw];
                            }
                        }

                        // The nearest raw vertex closer than 0.1 (squared), as a scan of every raw vertex
                        // would find it, without that scan per unfilled vertex on the import thread.
                        PointGrid rawGrid = null;
                        foreach (int idx in unfilledIndices)
                        {
                            if (optToRaw.TryGetValue(idx, out int rawIdx) && rawIdx < rawCount)
                            {
                                FillFromRaw(idx, rawIdx);
                                fixed_++;
                                continue;
                            }

                            if (idx < entry.vertPositions.Length)
                            {
                                rawGrid ??= new PointGrid(rawPos, 1e-1f);
                                int bestRaw = rawGrid.Nearest(entry.vertPositions[idx]);
                                if (bestRaw >= 0)
                                {
                                    FillFromRaw(idx, bestRaw);
                                    fixed_++;
                                }
                            }
                        }

                        if (fixed_ > 0)
                            UvtLog.Info($"[UV2 Postprocess] '{mesh.name}': fixed {fixed_}/{unfilledIndices.Count} " +
                                        "unfilled vertices from raw FBX data (remap gap safety net)");
                        int remaining = unfilledIndices.Count - fixed_;
                        if (remaining > 0)
                            UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': {remaining} referenced vertices still unfilled " +
                                        "(may cause 3D stretching)");
                    }
                    else if (unfilledIndices.Count > 0)
                    {
                        UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': {unfilledIndices.Count} referenced vertices have zero " +
                                    "position+normal+UV0 (likely unfilled — may cause 3D stretching)");
                    }
                }
            } // end legacy path

            // ── Rebuild mesh ──
            // IMPORTANT: Do NOT use mesh.Clear() here. During OnPostprocessModel, Unity
            // allows mesh modifications regardless of isReadable. However, Clear() resets
            // the mesh's internal import context, causing subsequent Set* calls to check
            // isReadable and fail when it's false. Instead, we strip triangles first
            // (so indices don't reference beyond the new vertex count), then overwrite
            // all vertex data in-place.
            var topology = SubmeshTopology.Capture(mesh);
            mesh.subMeshCount = 1;
            mesh.triangles = new int[0];

            mesh.SetVertices(optPos);
            if (optNormals != null) mesh.SetNormals(optNormals);
            if (optTangents != null) mesh.SetTangents(optTangents);
            if (optColors != null) mesh.SetColors(optColors);

            for (int ch = 0; ch < 8; ch++)
            {
                if (ch == 1 || optUvs[ch] == null) continue;
                mesh.SetUVs(ch, optUvs[ch]);
            }

            // Restore bone data
            if (rawBoneW != null && rawBoneW.Length > 0)
            {
                var optBoneW = new BoneWeight[optCount];
                for (int i = 0; i < rawCount; i++)
                {
                    int dst = remap[i];
                    if (dst >= 0) optBoneW[dst] = rawBoneW[i];
                }
                mesh.boneWeights = optBoneW;
            }
            if (rawBindP != null && rawBindP.Length > 0)
                mesh.bindposes = rawBindP;

            // ── Set submesh triangles ──
            // The recorded faces are the import's in its order: its quads take them as quads.
            if (topology != null && topology.HasLayout(entry.submeshTriangleCounts)) topology.Apply(mesh, entry.optimizedTriangles);
            else
            {
                int subCount = entry.submeshTriangleCounts.Length;
                mesh.subMeshCount = subCount;
                int offset = 0;
                for (int s = 0; s < subCount; s++)
                {
                    int len = entry.submeshTriangleCounts[s];
                    var subTris = new int[len];
                    System.Array.Copy(entry.optimizedTriangles, offset, subTris, 0, len);
                    mesh.SetTriangles(subTris, s);
                    offset += len;
                }
            }

            mesh.RecalculateBounds();
            // NOTE: Do NOT call mesh.UploadMeshData() here — during OnPostprocessModel,
            // Unity manages GPU upload internally. Calling it here can cause the
            // verification pass to detect inconsistent state ("inconsistent result" error).

            // ── DIAGNOSTIC: verify reconstruction quality ──
            {
                var finalPos = mesh.vertices;
                int zeroCount = 0;
                float maxPosDev = 0f;
                int maxPosDevIdx = -1;
                for (int i = 0; i < finalPos.Length && i < optCount; i++)
                {
                    if (finalPos[i] == Vector3.zero) zeroCount++;
                    if (hasGroundTruth)
                    {
                        float dev = Vector3.Distance(finalPos[i], entry.optimizedPositions[i]);
                        if (dev > maxPosDev) { maxPosDev = dev; maxPosDevIdx = i; }
                    }
                }

                // Check UV0 — how many vertices have zero UV0?
                var finalUv0 = new List<Vector2>();
                mesh.GetUVs(0, finalUv0);
                int zeroUv0 = 0;
                for (int i = 0; i < finalUv0.Count; i++)
                    if (finalUv0[i] == Vector2.zero) zeroUv0++;

                // Check triangles — verify they match stored data
                var finalTris = mesh.triangles;
                int triMismatch = 0;
                int triOutOfRange = 0;
                for (int i = 0; i < finalTris.Length; i++)
                {
                    if (finalTris[i] < 0 || finalTris[i] >= mesh.vertexCount) triOutOfRange++;
                    if (i < entry.optimizedTriangles.Length && finalTris[i] != entry.optimizedTriangles[i]) triMismatch++;
                }
                int triCountDiff = finalTris.Length - entry.optimizedTriangles.Length;

                var sb = new System.Text.StringBuilder();
                sb.Append($"[UV2 Postprocess] DIAG '{mesh.name}': {rawCount}→{optCount} verts (mesh.vertexCount={mesh.vertexCount}), ");
                sb.Append($"groundTruth={hasGroundTruth}, ");
                sb.Append($"zeroPos={zeroCount}, zeroUv0={zeroUv0}/{finalUv0.Count}");
                if (hasGroundTruth)
                    sb.Append($", maxPosDev={maxPosDev:E3} @idx{maxPosDevIdx}");
                sb.Append($", tris={finalTris.Length}(expected={entry.optimizedTriangles.Length}, diff={triCountDiff}, mismatch={triMismatch}, OOB={triOutOfRange})");

                // Sample a few positions for inspection
                if (optCount > 0)
                {
                    int mid = optCount / 2;
                    int last = optCount - 1;
                    sb.Append($"\n  pos[0]={optPos[0]:F4}");
                    if (hasGroundTruth) sb.Append($" gt={entry.optimizedPositions[0]:F4}");
                    sb.Append($" raw[remap→0]?");
                    sb.Append($"\n  pos[{mid}]={optPos[mid]:F4}");
                    if (hasGroundTruth) sb.Append($" gt={entry.optimizedPositions[mid]:F4}");
                    sb.Append($"\n  pos[{last}]={optPos[last]:F4}");
                    if (hasGroundTruth) sb.Append($" gt={entry.optimizedPositions[last]:F4}");
                }
                UvtLog.Info(sb.ToString());
            }

            UvtLog.Verbose($"[UV2 Postprocess] '{mesh.name}': replay {rawCount}→{optCount} verts " +
                          $"({entry.optimizedTriangles.Length / 3} tris, {entry.submeshTriangleCounts.Length} submeshes)");
            return true;
        }

        /// <summary>
        /// Rebuild the vertex remap table when the fingerprint is stale (vertex order changed).
        /// Uses stored raw FBX positions + UV0 to build an oldRaw→newRaw index mapping,
        /// then composes: newRaw[i] → oldRaw[j] → opt[originalRemap[j]].
        /// </summary>
        static int[] RebuildRemapFromPositions(Mesh mesh, MeshUv2Entry entry)
        {
            var storedPos = entry.vertPositions;
            var storedUv0 = entry.vertUv0;
            int storedCount = storedPos.Length;
            int[] origRemap = entry.vertexRemap;
            int optCount = entry.optimizedVertexCount;

            if (origRemap.Length != storedCount)
            {
                UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': stored positions ({storedCount}) != " +
                            $"original remap ({origRemap.Length}) — cannot rebuild remap.");
                return null;
            }

            var newPos = mesh.vertices;
            int newCount = newPos.Length;

            var newUv0 = new List<Vector2>();
            mesh.GetUVs(0, newUv0);
            bool hasUv0 = storedUv0 != null && storedUv0.Length == storedCount && newUv0.Count == newCount;

            // Build quantized position lookup for stored (old) raw positions
            var posLookup = new Dictionary<(int, int, int), List<int>>();
            for (int i = 0; i < storedCount; i++)
            {
                var key = QuantizePos(storedPos[i]);
                if (!posLookup.TryGetValue(key, out var list))
                {
                    list = new List<int>(2);
                    posLookup[key] = list;
                }
                list.Add(i);
            }

            // Map newRaw[i] → oldRaw[j] by position + UV0 matching.
            // Track coverage at OPTIMIZED index level (not stored raw index level).
            // Multiple raw vertices legitimately map to the same opt slot (meshopt
            // merges duplicates). Tracking at raw level would penalize these duplicates,
            // pushing them to wrong stored vertices with different origRemap values.
            // Tracking at opt level ensures each opt slot gets covered while allowing
            // legitimate duplicate mappings.
            var newRemap = new int[newCount];
            for (int i = 0; i < newCount; i++) newRemap[i] = -1;
            var coveredOpt = new bool[optCount > 0 ? optCount : 1];
            int matched = 0;
            int candidateChecksRemaining = MaxRemapCandidateChecks;

            for (int i = 0; i < newCount; i++)
            {
                var key = QuantizePos(newPos[i]);
                if (!posLookup.TryGetValue(key, out var candidates)) continue;

                int bestOld = PickBestCandidate(candidates, i, origRemap, coveredOpt,
                    hasUv0 ? newUv0 : null, storedUv0, ref candidateChecksRemaining);

                if (bestOld >= 0)
                {
                    newRemap[i] = origRemap[bestOld];
                    matched++;
                    if (origRemap[bestOld] >= 0)
                    {
                        coveredOpt[origRemap[bestOld]] = true;
                    }
                }
            }

            if (candidateChecksRemaining <= 0)
                UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': remap rebuild comparison limit reached; " +
                            "remaining vertices were left unmapped.");

            // A partial remap is unsafe: replay would leave optimized vertices at
            // their default values while still restoring triangles that reference
            // them. Abort instead of applying corrupt geometry. Do not fall back to
            // an all-pairs nearest-neighbor scan here; sidecars are imported
            // automatically, so that quadratic work can stall the Editor.
            if (matched < newCount)
            {
                UvtLog.Warn($"[UV2 Postprocess] '{mesh.name}': remap rebuild matched {matched}/{newCount} " +
                            $"({newCount - matched} unmapped) — replay aborted.");
                return null;
            }

            // Coverage diagnostic: count how many referenced opt indices are still uncovered
            int uncoveredCount = 0;
            if (entry.optimizedTriangles != null && optCount > 0)
            {
                var referenced = new HashSet<int>();
                for (int i = 0; i < entry.optimizedTriangles.Length; i++)
                    referenced.Add(entry.optimizedTriangles[i]);

                var orphanSet = new HashSet<int>();
                if (entry.orphanIndices != null)
                    for (int i = 0; i < entry.orphanIndices.Length; i++)
                        orphanSet.Add(entry.orphanIndices[i]);

                foreach (int idx in referenced)
                    if (idx < optCount && !coveredOpt[idx] && !orphanSet.Contains(idx))
                        uncoveredCount++;
            }

            UvtLog.Info($"[UV2 Postprocess] '{mesh.name}': rebuilt remap from stored positions " +
                        $"({matched}/{newCount} matched, {uncoveredCount} uncovered opt indices, stale fingerprint)");
            return newRemap;
        }

        /// <summary>
        /// Pick the best stored vertex candidate for a new raw vertex.
        /// UV0 match is the PRIMARY signal (seam splits have very different UV0).
        /// Coverage (uncovered opt slot) is a SECONDARY tiebreaker among UV0-close candidates.
        /// This prevents duplicates (same UV0) from being pushed to wrong seam splits
        /// just because their opt slot is already covered.
        /// </summary>
        static int PickBestCandidate(List<int> candidates, int newIdx, int[] origRemap, bool[] coveredOpt,
                                      List<Vector2> newUv0, Vector2[] storedUv0,
                                      ref int candidateChecksRemaining)
        {
            if (candidates.Count == 1)
            {
                // Single candidate: always use it. Multiple raw verts can safely
                // map to the same stored vert (dedup — same position, same origRemap).
                return candidates[0];
            }

            bool hasUv = newUv0 != null && storedUv0 != null;

            // Pass 1: find best UV0 distance among valid (non -1) candidates
            float bestUv0Dist = float.MaxValue;
            for (int k = 0; k < candidates.Count; k++)
            {
                if (candidateChecksRemaining-- <= 0) return -1;
                int ci = candidates[k];
                if (origRemap[ci] < 0) continue;
                float d = hasUv ? Vector2.SqrMagnitude(newUv0[newIdx] - storedUv0[ci]) : 0f;
                if (d < bestUv0Dist) bestUv0Dist = d;
            }

            // UV0 threshold: candidates within this range of the best are considered
            // "UV0-equivalent" (same seam side). Seam splits differ by >> 0.01 in UV space.
            // Use relative threshold so it works regardless of UV0 scale.
            float uvThreshold = hasUv ? bestUv0Dist + 1e-6f : float.MaxValue;

            // Pass 2: among UV0-close candidates, prefer uncovered opt slots
            int bestOld = -1;
            float bestScore = float.MaxValue;
            int bestPriority = int.MaxValue;
            // Priority: 0=UV0 close + uncovered, 1=UV0 close + covered,
            //           2=UV0 far + uncovered, 3=UV0 far + covered, 4=invalid(-1)

            for (int k = 0; k < candidates.Count; k++)
            {
                if (candidateChecksRemaining-- <= 0) return -1;
                int ci = candidates[k];
                int opt = origRemap[ci];

                float uvDist = hasUv ? Vector2.SqrMagnitude(newUv0[newIdx] - storedUv0[ci]) : 0f;
                bool uvClose = uvDist <= uvThreshold;

                int priority;
                if (opt < 0)
                    priority = 4;
                else if (uvClose && !coveredOpt[opt])
                    priority = 0; // best: good UV0 match + uncovered
                else if (uvClose)
                    priority = 1; // good UV0 match + already covered (duplicate)
                else if (!coveredOpt[opt])
                    priority = 2; // bad UV0 match + uncovered (wrong seam side)
                else
                    priority = 3; // bad UV0 match + covered

                if (priority > bestPriority) continue;
                if (priority < bestPriority || uvDist < bestScore)
                {
                    bestPriority = priority;
                    bestScore = uvDist;
                    bestOld = ci;
                }
            }

            return bestOld;
        }

        /// <summary>A stored UV set as a mesh takes it, and how the mesh's vertices met the stored ones.</summary>
        internal struct RemappedUv
        {
            internal Vector2[] uv;               // null when the remap was given up: a half-done one is worse than none
            internal bool remapped;              // false when the entry keeps no positions and its UVs are taken in order
            internal int nearestFallbackCount;   // vertices given a stored one no other vertex had, at a place rounded otherwise
            internal int nearestAnyReuseCount;   // vertices given a stored one that another vertex has too
            internal int unmatchedCount;         // vertices left at (0,0)
        }

        /// <summary>
        /// Returns the UV2 array, remapped to match the mesh's vertex order if needed.
        /// MeshOptimizer and UvEdgeWeld may reorder vertices differently between the editor
        /// workflow and the postprocessor (different starting vertex count/order from FBX reimport).
        /// This remaps UV2 by matching vertex positions so the correct UV2 reaches each vertex.
        /// </summary>
        static RemappedUv RemapUvSetIfNeeded(MeshUv2Entry entry, Vector2[] sourceUv, Mesh mesh, string channelLabel)
        {
            // No position data stored — backward compat, use UV2 as-is
            if (sourceUv == null || entry.vertPositions == null || entry.vertPositions.Length != sourceUv.Length)
                return new RemappedUv { uv = sourceUv };

            // Always remap: meshopt may reorder vertices differently between
            // editor workflow and postprocessor (e.g. 616→547→425 vs 616→587→425),
            // causing vertex order to diverge even when final counts match.
            var meshUv0 = new List<Vector2>();
            mesh.GetUVs(0, meshUv0);
            return RemapByPosition(entry, sourceUv, mesh.vertices, meshUv0, mesh.name, channelLabel);
        }

        /// <summary>
        /// <paramref name="sourceUv"/>, one for each stored position of the entry, for a mesh of these
        /// <paramref name="meshPos"/> and <paramref name="meshUv0"/>: each vertex takes the UV stored at its position, at one
        /// that several stored vertices share the one with its UV0.
        /// </summary>
        internal static RemappedUv RemapByPosition(MeshUv2Entry entry, Vector2[] sourceUv, Vector3[] meshPos,
            List<Vector2> meshUv0, string meshName, string channelLabel)
        {
            int count = meshPos.Length;
            var remap = new RemappedUv();
            bool hasUv0 = entry.vertUv0 != null &&
                          entry.vertUv0.Length == sourceUv.Length &&
                          meshUv0.Count == count;

            // Build position → candidate sidecar indices lookup
            var posLookup = new Dictionary<(int, int, int), List<int>>();
            for (int i = 0; i < entry.vertPositions.Length; i++)
            {
                var key = QuantizePos(entry.vertPositions[i]);
                if (!posLookup.TryGetValue(key, out var list))
                {
                    list = new List<int>(2);
                    posLookup[key] = list;
                }
                list.Add(i);
            }

            var result = new Vector2[count];
            var used = new bool[sourceUv.Length];
            var meshMatched = new bool[count];
            var candidateCursors = new Dictionary<(int, int, int), int>();
            int matched = 0;
            int candidateChecksRemaining = MaxRemapCandidateChecks;

            for (int i = 0; i < count; i++)
            {
                var key = QuantizePos(meshPos[i]);
                if (!posLookup.TryGetValue(key, out var candidates))
                {
                    // No match at this position — leave UV2 as zero
                    continue;
                }

                if (candidates.Count == 1)
                {
                    result[i] = sourceUv[candidates[0]];
                    used[candidates[0]] = true;
                    meshMatched[i] = true;
                    matched++;
                }
                else if (hasUv0)
                {
                    // Multiple vertices at same position — disambiguate by closest UV0
                    float bestDist = float.MaxValue;
                    int bestIdx = -1;
                    foreach (int ci in candidates)
                    {
                        if (candidateChecksRemaining-- <= 0) break;
                        if (used[ci]) continue;
                        float d = Vector2.SqrMagnitude(meshUv0[i] - entry.vertUv0[ci]);
                        if (d < bestDist)
                        {
                            bestDist = d;
                            bestIdx = ci;
                        }
                    }
                    if (bestIdx >= 0)
                    {
                        result[i] = sourceUv[bestIdx];
                        used[bestIdx] = true;
                        meshMatched[i] = true;
                        matched++;
                    }
                }

                // Missing UV0, or a deliberately huge duplicate bucket: use the
                // next unused index in this bucket. The cursor makes this linear.
                if (!meshMatched[i] && (!hasUv0 || candidateChecksRemaining <= 0))
                {
                    candidateCursors.TryGetValue(key, out int cursor);
                    while (cursor < candidates.Count)
                    {
                        int ci = candidates[cursor++];
                        if (!used[ci])
                        {
                            result[i] = sourceUv[ci];
                            used[ci] = true;
                            meshMatched[i] = true;
                            matched++;
                            break;
                        }
                    }
                    candidateCursors[key] = cursor;
                }
            }

            // Fallback pass: for vertices unmatched by quantized hash (bucket boundary
            // float rounding), find nearest unused sidecar vertex by 3D distance.
            if (matched < count)
            {
                // Found through a tree of them: a small move of the FBX's vertices leaves many to look for, and a scan of every
                // stored one for each would use up the comparisons and leave the mesh without its UV2.
                int storedCount = entry.vertPositions.Length;
                var storedIndices = Enumerable.Range(0, storedCount).ToArray();
                // Each a triangle with its three corners in one point.
                var stored = new TriangleBvh(entry.vertPositions, Enumerable.Range(0, storedCount * 3).Select(corner => corner / 3).ToArray());
                var storedUv0 = hasUv0 ? entry.vertUv0 : null;

                for (int mi = 0; mi < count && candidateChecksRemaining > 0; mi++)
                {
                    if (meshMatched[mi]) continue;
                    var uv0 = hasUv0 ? meshUv0[mi] : default;

                    // First try: a stored vertex no other has, at the place nearest to it within 1 mm.
                    int near = stored.FindNearestInGroups(meshPos[mi], MaxRoundingDistance, storedIndices,
                        i => candidateChecksRemaining-- > 0 && !used[i]).triangleIndex;
                    int bestIdx = near < 0 ? -1
                        : OneOfPlace(posLookup[QuantizePos(entry.vertPositions[near])], used, uv0, storedUv0, ref candidateChecksRemaining);
                    if (bestIdx >= 0)
                    {
                        result[mi] = sourceUv[bestIdx];
                        used[bestIdx] = true;
                        matched++;
                        remap.nearestFallbackCount++;
                        continue;
                    }

                    // Second try: the stored vertices at its own place, or at the one nearest to it, shared with those that
                    // have them. This is for a mesh with more vertices than the sidecar (e.g. meshopt produces slightly
                    // different count on reimport).
                    if (!posLookup.TryGetValue(QuantizePos(meshPos[mi]), out var place))
                    {
                        near = stored.FindNearestInGroups(meshPos[mi], float.PositiveInfinity, storedIndices,
                            _ => candidateChecksRemaining-- > 0).triangleIndex;
                        if (near >= 0) place = posLookup[QuantizePos(entry.vertPositions[near])];
                    }
                    bestIdx = place == null ? -1 : OneOfPlace(place, null, uv0, storedUv0, ref candidateChecksRemaining);
                    if (bestIdx >= 0)
                    {
                        result[mi] = sourceUv[bestIdx];
                        matched++;
                        remap.nearestAnyReuseCount++;
                    }
                }

                if (remap.nearestFallbackCount > 0)
                    UvtLog.Info($"[UV2 Postprocess] '{meshName}': {remap.nearestFallbackCount} {channelLabel} vertices matched by nearest-unused fallback");

                if (remap.nearestAnyReuseCount > 0)
                {
                    string severity = remap.nearestAnyReuseCount > 5 ? "Sidecar may be invalid." : "Acceptable.";
                    UvtLog.Warn($"[UV2 Postprocess] '{meshName}': {remap.nearestAnyReuseCount} {channelLabel} vertices used nearest-ANY fallback (reuse). {severity}");
                }
            }

            remap.unmatchedCount = count - matched;

            // Running out of comparison budget leaves the tail of `result` at
            // (0,0). Handing that back would write a half-remapped channel into
            // the mesh on every auto-reimport, so abort the replay for this entry
            // instead — same contract as the stale-remap abort.
            if (candidateChecksRemaining <= 0 && matched < count)
            {
                UvtLog.Warn($"[UV2 Postprocess] '{meshName}': {channelLabel} remap comparison limit reached " +
                            $"with {count - matched}/{count} vertices unresolved — " +
                            "replay aborted, mesh left untouched.");
                return remap;
            }

            if (matched < count)
                UvtLog.Warn($"[UV2 Postprocess] '{meshName}': {channelLabel} position remap {matched}/{count} " +
                                 "(unmatched vertices will keep zero)");

            remap.uv = result;
            remap.remapped = true;
            return remap;
        }

        // The stored vertex a mesh's vertex takes of those at one place: the one with the nearest UV0, since they are the sides of
        // a seam, each on its own chart; without UV0s (null) the first. Those in taken are passed over (null: none is). -1 when
        // all are taken, or when no comparison is left for the first of them.
        static int OneOfPlace(List<int> place, bool[] taken, Vector2 uv0, Vector2[] storedUv0, ref int candidateChecksRemaining)
        {
            int nearest = -1;
            float nearestDistance = float.MaxValue;
            foreach (int candidate in place)
            {
                if (candidateChecksRemaining-- <= 0) break;
                if (taken != null && taken[candidate]) continue;
                if (storedUv0 == null) return candidate;
                float distance = Vector2.SqrMagnitude(uv0 - storedUv0[candidate]);
                if (nearest >= 0 && distance >= nearestDistance) continue;
                nearest = candidate;
                nearestDistance = distance;
            }
            return nearest;
        }

        internal static (int, int, int) QuantizePos(Vector3 pos)
        {
            return (
                Mathf.RoundToInt(pos.x * 10000f),
                Mathf.RoundToInt(pos.y * 10000f),
                Mathf.RoundToInt(pos.z * 10000f)
            );
        }
    }
}
