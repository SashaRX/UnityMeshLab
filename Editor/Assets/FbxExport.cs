// FbxExport.cs — the mechanics of re-saving an FBX from Mesh Lab: the export mesh for
// an entry (result geometry, the source's UV channels, the AO component, matched
// tangents), the channel re-save (into the FBX document, FbxChannelWrite), the LOD-rebuild hierarchy pieces
// (mesh replacement by name, new LOD children, stale-child pruning, hierarchy
// normalisation, collision injection and stripping, material trims), the write itself
// and the post-reimport scene relink. Tools keep the policy — dialogs, backups,
// importer locks, which entries, what to refresh — and call these.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using Autodesk.Fbx;
#endif

namespace SashaRX.MeshLab
{
    /// <summary>
    /// What a save into an FBX came to. A caller that keeps records of the file (a sidecar, the
    /// objects placed by its meshes) follows the file: both <see cref="Written"/> and
    /// <see cref="WrittenUnconfigured"/> changed it.
    /// </summary>
    internal enum FbxWriteOutcome
    {
        /// <summary>The file is as it was: the save was refused, or had nothing to write (logged either way).</summary>
        NotWritten,
        /// <summary>The file is as it was: it already holds what the save would write.</summary>
        Unchanged,
        /// <summary>Written and imported with the import settings it needs.</summary>
        Written,
        /// <summary>
        /// Written, but an import setting it needs could not be set (a read-only .meta, say) or its
        /// import failed (logged either way): the import may not show what was written (a UV1 the
        /// importer still regenerates, a material not remapped) until the cause is fixed and it is
        /// reimported or saved again.
        /// </summary>
        WrittenUnconfigured,
    }

    internal static class FbxExport
    {
        const string MetaExtension = ".meta";
        // Unity imports no file of this extension.
        internal const string TemporaryExtension = ".tmp";
        const string RelinkUndoLabel = "Relink Mesh";

        /// <summary>Explicit shading edits on selected submeshes of an FBX document.</summary>
        internal sealed class ShadingSelection
        {
            internal bool allowSourceOverwrite;
            internal readonly Dictionary<string, bool[]> submeshes = new Dictionary<string, bool[]>(StringComparer.Ordinal);
            internal readonly Dictionary<string, HashSet<string>> sourceNodes = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            internal Action<string, ImportAssetOptions> importAsset = AssetDatabase.ImportAsset;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            internal readonly FbxSourceDocument.MediaOwnership mediaOwnership = new FbxSourceDocument.MediaOwnership();
#endif
        }

        // ─────────────────────────────────────────────────────────────────
        // Names
        // ─────────────────────────────────────────────────────────────────

        /// <summary>
        /// The FBX node name an entry exports under: the FBX sub-asset's name, else the
        /// working mesh's, else the result's, else the renderer's; transient preview names
        /// ("Hidden/…") fall through to the renderer. "Mesh" when nothing is named.
        /// </summary>
        internal static string ResolveExportMeshName(MeshEntry entry, Mesh resultMesh)
        {
            if (entry?.fbxMesh != null && !string.IsNullOrEmpty(entry.fbxMesh.name))
                return entry.fbxMesh.name;

            string fallback = entry?.originalMesh != null ? entry.originalMesh.name : null;
            if (string.IsNullOrEmpty(fallback) && resultMesh != null)
                fallback = resultMesh.name;

            if (!string.IsNullOrEmpty(fallback) &&
                (fallback.StartsWith("Hidden/", StringComparison.OrdinalIgnoreCase) ||
                 fallback.StartsWith("Hidden_", StringComparison.OrdinalIgnoreCase)) &&
                entry?.renderer != null && !string.IsNullOrEmpty(entry.renderer.name))
            {
                return entry.renderer.name;
            }

            if (!string.IsNullOrEmpty(fallback)) return fallback;
            if (entry?.renderer != null && !string.IsNullOrEmpty(entry.renderer.name)) return entry.renderer.name;
            return "Mesh";
        }

        // ─────────────────────────────────────────────────────────────────
        // UV channels
        // ─────────────────────────────────────────────────────────────────

        /// <summary>
        /// Copies the UV channels <paramref name="exportMesh"/> lacks from
        /// <paramref name="sourceMesh"/> (same vertex count required). A 2D channel that is
        /// all zeros is not worth carrying; existing channels are never overwritten.
        /// </summary>
        internal static void PreserveUvChannels(Mesh exportMesh, Mesh sourceMesh)
        {
            if (exportMesh == null || sourceMesh == null) return;
            if (sourceMesh.vertexCount != exportMesh.vertexCount) return;
            for (int ch = 0; ch < 8; ch++)
            {
                var attr = (VertexAttribute)((int)VertexAttribute.TexCoord0 + ch);
                if (exportMesh.HasVertexAttribute(attr)) continue;
                if (!sourceMesh.HasVertexAttribute(attr)) continue;

                int dim = sourceMesh.GetVertexAttributeDimension(attr);
                if (dim <= 2)
                {
                    var uv = new List<Vector2>();
                    sourceMesh.GetUVs(ch, uv);
                    if (uv.Count == 0) continue;
                    bool allZero = true;
                    for (int i = 0; i < uv.Count; i++)
                        if (uv[i].x != 0f || uv[i].y != 0f) { allZero = false; break; }
                    if (allZero) continue;
                    exportMesh.SetUVs(ch, uv);
                }
                else if (dim == 3)
                {
                    var uv = new List<Vector3>();
                    sourceMesh.GetUVs(ch, uv);
                    if (uv.Count > 0) exportMesh.SetUVs(ch, uv);
                }
                else
                {
                    var uv = new List<Vector4>();
                    sourceMesh.GetUVs(ch, uv);
                    if (uv.Count > 0) exportMesh.SetUVs(ch, uv);
                }
            }
        }

        /// <summary>Replaces UV channel <paramref name="channel"/> of <paramref name="exportMesh"/> with the source's, at the source's width.</summary>
        internal static void OverwriteUvChannel(Mesh exportMesh, Mesh sourceMesh, int channel)
        {
            if (exportMesh == null || sourceMesh == null) return;
            if (channel < 0 || channel > 7) return;
            if (sourceMesh.vertexCount != exportMesh.vertexCount) return;
            var attr = (VertexAttribute)((int)VertexAttribute.TexCoord0 + channel);
            if (!sourceMesh.HasVertexAttribute(attr)) return;

            int dim = sourceMesh.GetVertexAttributeDimension(attr);
            if (dim <= 2)
            {
                var uv = new List<Vector2>();
                sourceMesh.GetUVs(channel, uv);
                if (uv.Count == exportMesh.vertexCount) exportMesh.SetUVs(channel, uv);
            }
            else if (dim == 3)
            {
                var uv = new List<Vector3>();
                sourceMesh.GetUVs(channel, uv);
                if (uv.Count == exportMesh.vertexCount) exportMesh.SetUVs(channel, uv);
            }
            else
            {
                var uv = new List<Vector4>();
                sourceMesh.GetUVs(channel, uv);
                if (uv.Count == exportMesh.vertexCount) exportMesh.SetUVs(channel, uv);
            }
        }

        /// <summary>
        /// Writes one component (0 = X, 1 = Y) of the donor's UV channel into the export
        /// mesh's, keeping the other component. A missing export channel starts as the donor's.
        /// </summary>
        internal static void MergeUvComponentFromDonor(Mesh exportMesh, Mesh donorMesh, int uvChannel, int uvComponent)
        {
            if (exportMesh == null || donorMesh == null) return;
            if (exportMesh.vertexCount != donorMesh.vertexCount) return;
            if (uvChannel < 0 || uvChannel > 7) return;
            if (uvComponent < 0 || uvComponent > 1) return;

            var donorUv = new List<Vector2>();
            donorMesh.GetUVs(uvChannel, donorUv);
            if (donorUv.Count != exportMesh.vertexCount) return;

            var exportUv = new List<Vector2>();
            exportMesh.GetUVs(uvChannel, exportUv);
            if (exportUv.Count != exportMesh.vertexCount)
                exportUv = new List<Vector2>(donorUv);

            for (int i = 0; i < exportUv.Count; i++)
            {
                var src = donorUv[i];
                var dst = exportUv[i];
                exportUv[i] = uvComponent == 0 ? new Vector2(src.x, dst.y) : new Vector2(dst.x, src.y);
            }
            exportMesh.SetUVs(uvChannel, exportUv);
        }

        /// <summary>True when the mesh carries UV channel <paramref name="channel"/> for every vertex.</summary>
        internal static bool HasUvChannelData(Mesh mesh, int channel)
        {
            if (mesh == null || channel < 0 || channel > 7) return false;
            var attr = (VertexAttribute)((int)VertexAttribute.TexCoord0 + channel);
            if (!mesh.HasVertexAttribute(attr)) return false;

            int dim = mesh.GetVertexAttributeDimension(attr);
            int vCount = mesh.vertexCount;
            if (dim <= 2)
            {
                var uv = new List<Vector2>();
                mesh.GetUVs(channel, uv);
                return uv.Count == vCount;
            }
            if (dim == 3)
            {
                var uv = new List<Vector3>();
                mesh.GetUVs(channel, uv);
                return uv.Count == vCount;
            }
            var uv4 = new List<Vector4>();
            mesh.GetUVs(channel, uv4);
            return uv4.Count == vCount;
        }

        /// <summary>
        /// The mesh of an entry that carries UV channel <paramref name="uvChannel"/>: AO
        /// is written on the working or FBX mesh, so those come first and the transfer
        /// result last (its UV1 stays authoritative while AO comes from the donor).
        /// </summary>
        internal static Mesh SelectUvDonor(MeshEntry entry, Mesh resultMesh, int uvChannel)
        {
            var candidates = new[] { entry?.originalMesh, entry?.fbxMesh, entry?.repackedMesh, entry?.transferredMesh, resultMesh };
            for (int i = 0; i < candidates.Length; i++)
                if (HasUvChannelData(candidates[i], uvChannel)) return candidates[i];
            return null;
        }

        // ─────────────────────────────────────────────────────────────────
        // The export mesh of one entry
        // ─────────────────────────────────────────────────────────────────

        /// <summary>
        /// The temporary mesh written for an entry: a copy of <paramref name="resultMesh"/>
        /// named <see cref="ResolveExportMeshName"/>, with the UV channels of the FBX mesh
        /// and then the working mesh carried over, UV1 taken from the working mesh when the
        /// entry has no repack or transfer result, the AO component merged from the best
        /// donor, and tangents matched to the FBX import. Added to <paramref name="tempSink"/>;
        /// the caller destroys it after the write.
        /// </summary>
        internal static Mesh BuildExportMesh(MeshEntry entry, Mesh resultMesh, SidecarStore.AoUvTarget ao, List<Mesh> tempSink)
        {
            if (tempSink == null) throw new ArgumentNullException(nameof(tempSink));
            var exportMesh = Object.Instantiate(resultMesh);
            tempSink.Add(exportMesh);
            // Without an explicit name, Object.Instantiate produces "X(Clone)" and Unity's
            // FBX Exporter falls back to the FBX scene name ("Scene") when writing the
            // FbxMesh node — every reimported mesh ends up named "Scene". Pin the canonical
            // name now so the FBX node and post-reimport mesh asset stay aligned.
            exportMesh.name = ResolveExportMeshName(entry, resultMesh);

            // UV channels from fbxMesh first (base UVs), then from originalMesh (has AO
            // and other tool modifications).
            if (entry.fbxMesh != null)
                PreserveUvChannels(exportMesh, entry.fbxMesh);
            if (entry.originalMesh != null && entry.originalMesh != entry.fbxMesh)
            {
                PreserveUvChannels(exportMesh, entry.originalMesh);
                // Only overwrite UV1 from originalMesh when there is no repack/transfer
                // result — otherwise the repacked lightmap UV in channel 1 takes priority.
                if (entry.repackedMesh == null && entry.transferredMesh == null)
                    OverwriteUvChannel(exportMesh, entry.originalMesh, 1);
            }
            // AO often lives in a UV component. Source meshes may not have that channel
            // at all, so pick the best available donor.
            if (ao.IsSet)
            {
                var donor = SelectUvDonor(entry, resultMesh, ao.channel);
                if (donor != null)
                    MergeUvComponentFromDonor(exportMesh, donor, ao.channel, ao.component);
            }
            TangentValidator.EnforceTangentsMatchOriginal(exportMesh, entry.fbxMesh, "FBX Export");
            return exportMesh;
        }

        // ─────────────────────────────────────────────────────────────────
        // Which FBX
        // ─────────────────────────────────────────────────────────────────

        /// <summary>
        /// The FBX the entries came from: the first entry's FBX sub-asset path, else the
        /// FBX behind the LODGroup's prefab source or one of its renderers, else
        /// <paramref name="fallback"/>. Null when nothing resolves.
        /// </summary>
        internal static string ResolveSourceFbxPath(IEnumerable<MeshEntry> entries, LODGroup lodGroup, string fallback)
        {
            if (entries != null)
            {
                foreach (var e in entries)
                {
                    if (e?.fbxMesh == null) continue;
                    string p = AssetDatabase.GetAssetPath(e.fbxMesh);
                    if (SidecarStore.IsFbxPath(p)) return p;
                    p = MeshSplitRecords.FileOf(e.fbxMesh);
                    if (p != null) return p;
                }
            }
            if (lodGroup != null)
            {
                var prefabSrc = PrefabUtility.GetCorrespondingObjectFromSource(lodGroup.gameObject);
                if (prefabSrc != null)
                {
                    string p = AssetDatabase.GetAssetPath(prefabSrc);
                    if (SidecarStore.IsFbxPath(p)) return p;
                }
                foreach (var r in lodGroup.GetComponentsInChildren<Renderer>(true))
                {
                    var rSrc = PrefabUtility.GetCorrespondingObjectFromSource(r);
                    if (rSrc == null) continue;
                    string p = AssetDatabase.GetAssetPath(rSrc);
                    if (SidecarStore.IsFbxPath(p)) return p;
                }
            }
            return string.IsNullOrEmpty(fallback) ? null : fallback;
        }

        /// <summary>
        /// The entries a save takes (<see cref="MeshInstances.SaveTakes"/>), grouped by the FBX they export into: the
        /// entry's own FBX when it has one, else <paramref name="sourceFbxPath"/> (generated
        /// LODs live in `.asset` files). Entries with neither are left out. A ticked entry with
        /// an older UV2 than another copy of its mesh is saved as imported (<see cref="MeshInstances.WithOlderUv2"/>).
        /// </summary>
        internal static Dictionary<string, List<(MeshEntry entry, Mesh resultMesh)>> GroupByFbx(
            IEnumerable<MeshEntry> entries, Func<MeshEntry, Mesh> resultMeshOf, string sourceFbxPath)
        {
            var groups = new Dictionary<string, List<(MeshEntry entry, Mesh resultMesh)>>();
            if (entries == null) return groups;
            var taken = MeshInstances.SaveTakes(entries);
            var older = MeshInstances.WithOlderUv2(taken);
            foreach (var e in taken)
            {
                Mesh resultMesh = older.Contains(e) ? e.fbxMesh : resultMeshOf(e);
                if (resultMesh == null) continue;
                Mesh pathMesh = e.fbxMesh ?? e.originalMesh;
                string fbxPath = pathMesh != null ? AssetDatabase.GetAssetPath(pathMesh) : null;
                // A part of a split not saved yet goes with the FBX its node came from.
                if (!SidecarStore.IsFbxPath(fbxPath)) fbxPath = MeshSplitRecords.FileOf(pathMesh) ?? sourceFbxPath;
                if (string.IsNullOrEmpty(fbxPath)) continue;
                if (!groups.TryGetValue(fbxPath, out var list))
                    groups[fbxPath] = list = new List<(MeshEntry, Mesh)>();
                list.Add((e, resultMesh));
            }
            return groups;
        }

        /// <summary>The first entry material that is not a preview shader; the collision nodes' material.</summary>
        internal static Material FirstRealMaterial(IEnumerable<MeshEntry> entries)
        {
            if (entries == null) return null;
            foreach (var e in entries)
            {
                var mat = e?.renderer != null ? e.renderer.sharedMaterial : null;
                if (mat != null && !CheckerTexturePreview.IsPreviewShader(mat.shader.name)) return mat;
            }
            return null;
        }

        internal static void ReimportWithoutSidecars(string path, Action import) => ReimportWithoutSidecars(new[] { path }, import);

        /// <summary>Runs <paramref name="import"/>, which imports the files at <paramref name="paths"/>, with their sidecars left out.</summary>
        internal static void ReimportWithoutSidecars(IReadOnlyCollection<string> paths, Action import)
        {
            var added = new List<string>(paths.Count);
            try
            {
                foreach (string path in paths)
                    if (Uv2AssetPostprocessor.bypassPaths.Add(path)) added.Add(path);
                import();
            }
            finally { foreach (string path in added) Uv2AssetPostprocessor.bypassPaths.Remove(path); }
        }

        /// <summary>
        /// Writes a model's repairs into the FBX at <paramref name="fbxPath"/> in one save and
        /// reimports it: the UV1 of <paramref name="uv1Entries"/> (only its changed corners) and
        /// the geometry of <paramref name="reshaped"/>, each replacing the FBX mesh of its name
        /// whole (node, transform and materials kept). The objects that show the file's meshes
        /// take the reimported ones. A refusal is logged and comes back as
        /// <see cref="FbxWriteOutcome.NotWritten"/>.
        /// </summary>
        internal static FbxWriteOutcome WriteRepairs(string fbxPath, IReadOnlyList<MeshEntry> uv1Entries, IReadOnlyList<Mesh> reshaped)
        {
            var outcome = FbxWriteOutcome.NotWritten;
            UiJob.RunToEnd(WriteRepairsSteps(fbxPath, uv1Entries, reshaped, o => outcome = o, sliced: false));
            return outcome;
        }

        /// <summary>
        /// <see cref="WriteRepairs"/> in the steps of a job's sliced stage when <paramref name="sliced"/>
        /// (<see cref="FbxChannelWrite.WriteSteps"/>): <paramref name="done"/> hears the outcome, and is not called when the
        /// steps are stopped first, the file then as it was.
        /// </summary>
        internal static IEnumerator<float> WriteRepairsSteps(string fbxPath, IReadOnlyList<MeshEntry> uv1Entries, IReadOnlyList<Mesh> reshaped,
            Action<FbxWriteOutcome> done, bool sliced)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (string.IsNullOrEmpty(fbxPath)) { done(FbxWriteOutcome.NotWritten); yield break; }
            uv1Entries = uv1Entries ?? Array.Empty<MeshEntry>();
            using var plan = new FbxStructurePlan();
            foreach (var mesh in reshaped ?? Array.Empty<Mesh>()) plan.reshaped.Add((mesh.name, mesh));
            if (uv1Entries.Count == 0 && plan.IsEmpty) { done(FbxWriteOutcome.Unchanged); yield break; }
            var intent = uv1Entries.Count > 0 ? FbxExportIntent.UV1 : FbxExportIntent.None;
            var bindings = CaptureSceneMeshReferences(fbxPath, uv1Entries);
            var run = new FbxChannelWrite.WriteRun();
            Exception failure = null;
            try
            {
                using var steps = FbxChannelWrite.WriteSteps(fbxPath, uv1Entries, intent, null, null, plan, null, false, null, run, sliced);
                while (true)
                {
                    bool more;
                    try { more = steps.MoveNext(); }
                    catch (Exception ex) { failure = ex; break; }
                    if (!more) break;
                    yield return steps.Current;
                }
            }
            finally { bindings?.Relink(fbxPath); }
            // A PostCommitException passes through: the file is written.
            if (failure is PostCommitException) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            if (failure != null)
            {
                UvtLog.Error($"[FBX Export] '{fbxPath}' was not written: {failure.Message}");
                UvtLog.Verbose(failure.ToString());
                done(FbxWriteOutcome.NotWritten);
                yield break;
            }
            if (run.over) done(run.outcome);
#else
            done(FbxWriteOutcome.NotWritten);
            yield break;
#endif
        }

        /// <summary>
        /// Re-saves the FBX at <paramref name="sourceFbxPath"/> (or writes a new file at
        /// <paramref name="outputFbxPath"/>) overwriting only the channels in
        /// <paramref name="intent"/>; everything else comes from the source FBX on disk.
        /// UV sets, vertex colours, normals and tangents are edited in the FBX document
        /// (<see cref="FbxChannelWrite"/>): only the changed corners of the changed channels
        /// are written, and the source importer is left alone except for switching off
        /// 'Generate Lightmap UVs' when UV1 is written. An intent with anything else in it
        /// (hierarchy, materials, collision, LOD group) is refused in the log and nothing is written.
        /// <paramref name="sceneRoot"/>'s references take the reimported meshes (source re-save only). The caller
        /// restores its previews before and its working meshes after. Returns true when
        /// the file was written with the import settings it needs;
        /// <see cref="WriteChannelsOutcome"/> tells a file written without them from one not written.
        /// </summary>
        internal static bool WriteChannels(
            string sourceFbxPath,
            IEnumerable<MeshEntry> entries,
            FbxExportIntent intent,
            string outputFbxPath,
            LODGroup sceneRoot,
            ShadingSelection shadingSelection = null)
            => WriteChannelsOutcome(sourceFbxPath, entries, intent, outputFbxPath, sceneRoot, shadingSelection) == FbxWriteOutcome.Written;

        /// <summary>
        /// <see cref="WriteChannels"/> with what the save came to. A caller that keeps records
        /// of the file (the sidecar) follows it for <see cref="FbxWriteOutcome.WrittenUnconfigured"/>
        /// too: the file holds what was written.
        /// </summary>
        internal static FbxWriteOutcome WriteChannelsOutcome(
            string sourceFbxPath,
            IEnumerable<MeshEntry> entries,
            FbxExportIntent intent,
            string outputFbxPath,
            LODGroup sceneRoot,
            ShadingSelection shadingSelection = null)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (string.IsNullOrEmpty(sourceFbxPath) || entries == null) return FbxWriteOutcome.NotWritten;

            // The channels are written into the FBX document itself; nothing else in the file is
            // rebuilt (see FbxChannelWrite). Only outside code can ask for more here
            // (MeshAssetOperations.ExportFbxPublic, ExportIsolatedChannelsToFbx, ExportToolEntries).
            if (!FbxChannelWrite.Handles(intent))
            {
                UvtLog.Error($"[FBX Export] '{sourceFbxPath}' was not written: a save of single channels writes UV sets, vertex colours, normals and tangents, " +
                    $"and was asked for {intent}. A full save (Overwrite FBX, or ExportFbxPublic without an intent) writes the rest.");
                return FbxWriteOutcome.NotWritten;
            }
            // A PostCommitException passes through: the file is written, and the caller
            // decides what of its own follow-up (sidecar, scene) still applies.
            try { return FbxChannelWrite.WriteOutcome(sourceFbxPath, entries, intent, outputFbxPath, sceneRoot, shadingSelection: shadingSelection); }
            catch (Exception ex) when (!(ex is PostCommitException))
            {
                string outcome = shadingSelection?.allowSourceOverwrite == true ? "overwrite did not complete" : "was not written";
                UvtLog.Error($"[FBX Export] '{sourceFbxPath}' {outcome}: {ex.Message}");
                UvtLog.Verbose(ex.ToString());
                return FbxWriteOutcome.NotWritten;
            }
#else
            UvtLog.Error("[FBX Export] FBX Exporter package not installed.");
            return FbxWriteOutcome.NotWritten;
#endif
        }

        // ─────────────────────────────────────────────────────────────────
        // Writing
        // ─────────────────────────────────────────────────────────────────

        /// <summary>
        /// Writes <paramref name="root"/> to <paramref name="fbxPath"/> using project FBX settings and
        /// throws when the exporter produced nothing. For new files; a re-save of an
        /// existing asset goes through <see cref="WriteAtomic"/>.
        /// </summary>
        internal static void Write(string fbxPath, GameObject root, bool normalizedTransforms = false)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            var settings = FbxWriteSettings.FromProject();
            ExportFile(fbxPath, root, settings, normalizedTransforms);
            if (normalizedTransforms) ConvertNormalizedFile(fbxPath, settings);
            RequireFbxFile(fbxPath);
#else
            throw new InvalidOperationException("FBX Exporter package not installed.");
#endif
        }

        /// <summary>The file exists, is not empty and starts like an FBX file (binary magic or the ASCII header).</summary>
        internal static bool LooksLikeFbx(string path)
        {
            var info = new FileInfo(Path.GetFullPath(path));
            if (!info.Exists || info.Length == 0) return false;
            var head = new byte[18];
            int read;
            using (var stream = info.OpenRead()) read = stream.Read(head, 0, head.Length);
            string text = System.Text.Encoding.ASCII.GetString(head, 0, read);
            return text.StartsWith("Kaydara FBX Binary", StringComparison.Ordinal) || text.StartsWith("; FBX", StringComparison.Ordinal);
        }

        static void RequireFbxFile(string path)
        {
            if (!LooksLikeFbx(path))
                throw new IOException($"The FBX writer produced an empty, missing or non-FBX file at '{path}'.");
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        // seams: the lightmap-seam pass over the written file in this call (the sync writes); the steps run it on a worker.
        static void ExportFile(string path, GameObject root, FbxWriteSettings settings, bool normalizedTransforms, bool seams = true)
        {
            GameObject exportRoot = root;
            var copies = new List<Mesh>();
            try {
                if (normalizedTransforms) {
                    exportRoot = Object.Instantiate(root);
                    exportRoot.name = root.name;
                    // Unity's exporter changes handedness by reflecting X; Unity's
                    // importer reflects Z. Rotate geometry (including its tangent frame)
                    // so this does not introduce a 180-degree turn on reimport. Keep
                    // node transforms at identity for the DCC file.
                    var orientation = Matrix4x4.Scale(new Vector3(-1, 1, -1));
                    foreach (var filter in exportRoot.GetComponentsInChildren<MeshFilter>(true)) {
                        if (filter.sharedMesh == null) continue;
                        var mesh = Object.Instantiate(filter.sharedMesh);
                        mesh.name = filter.sharedMesh.name;
                        copies.Add(mesh); filter.sharedMesh = mesh;
                        MeshTransform.BakeMatrix(mesh, orientation);
                    }
                }
                // The exporter reports a failure by returning nothing (it logs the cause itself).
                string exported = UnityEditor.Formats.Fbx.Exporter.ModelExporter.ExportObjects(path, new Object[] { exportRoot },
                    new UnityEditor.Formats.Fbx.Exporter.ExportModelOptions {
                        ExportFormat = settings.Binary ? UnityEditor.Formats.Fbx.Exporter.ExportFormat.Binary
                            : UnityEditor.Formats.Fbx.Exporter.ExportFormat.ASCII,
                        EmbedTextures = settings.EmbedTextures });
                if (string.IsNullOrEmpty(exported))
                    throw new IOException($"FBX Exporter did not write '{path}'.");
                if (seams) PreserveExportedLightmapSeams(path, settings);
            }
            finally {
                if (exportRoot != root) Object.DestroyImmediate(exportRoot);
                DestroyTempMeshes(copies);
            }
        }

        // New/rebuilt files need the same close-seam protection as channel writes.
        // Unity can merge nearby UV values even with weld and compression disabled.
        static void PreserveExportedLightmapSeams(string path, FbxWriteSettings settings)
        {
            string full = Path.GetFullPath(path);
            using var document = SeamsKeptApart(full);
            document?.Save(full, settings);
        }

        // Unity's exporter always writes centimeters/Y-up. A meter-based Max scene
        // imports that with 1% scale. Convert coordinates as well as metadata; setting
        // only UnitScaleFactor would enlarge the geometry 100 times.
        static void ConvertNormalizedFile(string path, FbxWriteSettings settings)
        {
            string fullPath = Path.GetFullPath(path);
            string converted = fullPath + ".normalized.tmp";
            string mediaScratch = Path.Combine(Path.GetTempPath(), "meshlab-fbx-" + Guid.NewGuid().ToString("N"));
            try {
                Directory.CreateDirectory(mediaScratch);
                string input = Path.Combine(mediaScratch, "input.fbx");
                File.Copy(fullPath, input);
                using var manager = FbxManager.Create();
                var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
                manager.SetIOSettings(io);
                io.SetBoolProp(Globals.EXP_FBX_EMBEDDED, settings.EmbedTextures);
                var scene = FbxScene.Create(manager, "NormalizedMeshLabExport");
                using (var importer = FbxImporter.Create(manager, "MeshLabImport")) {
                    if (!importer.Initialize(input, -1, io) || !importer.Import(scene))
                        throw new IOException("Cannot read FBX for transform normalization.");
                }
                FbxAxisSystem.Max.DeepConvertScene(scene);
                double factor = scene.GetGlobalSettings().GetSystemUnit().GetScaleFactor() / FbxSystemUnit.m.GetScaleFactor();
                var meshes = new HashSet<FbxMesh>();
                var nodes = new Stack<FbxNode>();
                nodes.Push(scene.GetRootNode());
                while (nodes.Count > 0) {
                    var node = nodes.Pop();
                    var p = node.LclTranslation.Get(); var r = node.LclRotation.Get(); var s = node.LclScaling.Get();
                    for (int axis = 0; axis < 3; ++axis)
                        if (Math.Abs(p[axis]) > 1e-6 || Math.Abs(r[axis]) > 1e-6 || Math.Abs(s[axis] - 1) > 1e-6)
                            throw new IOException("Normalized FBX contains an unbaked node transform.");
                    var mesh = node.GetMesh();
                    if (mesh != null && meshes.Add(mesh))
                        for (int i = 0; i < mesh.GetControlPointsCount(); ++i) {
                            var v = mesh.GetControlPointAt(i);
                            for (int axis = 0; axis < 3; ++axis) v[axis] *= factor;
                            mesh.SetControlPointAt(v, i);
                        }
                    for (int i = 0; i < node.GetChildCount(); ++i) nodes.Push(node.GetChild(i));
                }
                scene.GetGlobalSettings().SetSystemUnit(FbxSystemUnit.m);
                using (var exporter = FbxExporter.Create(manager, "MeshLabExport")) {
                    if (!exporter.Initialize(converted, settings.WriterFormat(manager), io) || !exporter.Export(scene))
                        throw new IOException("Cannot write normalized FBX.");
                }
                File.Copy(converted, fullPath, true);
            }
            finally {
                if (File.Exists(converted)) File.Delete(converted);
                if (Directory.Exists(mediaScratch)) Directory.Delete(mediaScratch, true);
            }
        }
#endif

        /// <summary>
        /// Writes <paramref name="root"/> to `<target>.tmp`, verifies it, and replaces the
        /// target in one rename (a plain move for a new path), keeping the target's `.meta`
        /// as it was. If the exporter throws or writes an empty file the target on disk is
        /// untouched. Throws on failure after removing the temp file.
        /// </summary>
        /// <param name="polygonsOf">
        /// The FBX whose meshes the export rebuilds (the target itself for an overwrite, a
        /// variant's source): the written file is compared with it, mesh by mesh, to warn of the
        /// quads and n-gons that became triangles. Null for new geometry, which is compared with nothing.
        /// </param>
        /// <param name="renames">The names the export gives the meshes of <paramref name="polygonsOf"/> (a hierarchy normalisation's), old to new; they are matched under the new ones.</param>
        internal static void WriteAtomic(string targetFbxPath, GameObject root, bool normalizedTransforms = false, Action committed = null,
            string polygonsOf = null, Dictionary<string, string> renames = null)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            UiJob.RunToEnd(WriteAtomicSteps(targetFbxPath, root, normalizedTransforms, committed, polygonsOf, renames, sliced: false));
#else
            throw new InvalidOperationException("FBX Exporter package not installed.");
#endif
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        /// <summary>
        /// <see cref="WriteAtomic"/> in steps: the file's polygons counted, the export through Unity's FBX Exporter (one
        /// main-thread step, which cannot be split), the lightmap-seam pass, the unit conversion and the count of the
        /// written polygons over the written file, then the replace. <paramref name="sliced"/>: the reads and edits of
        /// the files run on a worker (<see cref="UiJob.Wait"/>), the editor drawing meanwhile; else in the call that
        /// drains the steps. The root's objects are only read in the export step.
        /// </summary>
        internal static IEnumerator<float> WriteAtomicSteps(string targetFbxPath, GameObject root, bool normalizedTransforms, Action committed,
            string polygonsOf, Dictionary<string, string> renames, bool sliced)
        {
            var settings = FbxWriteSettings.FromProject();
            // A re-export builds every polygon from Unity's mesh: the quads and n-gons the file had
            // are counted before it is replaced, to say afterwards which of them are triangles now.
            Dictionary<string, (int quads, int ngons)> before = null, after = null;
            if (polygonsOf != null)
            {
                string source = PhysicalOrNull(polygonsOf);
                using var count = Piece(sliced, "Counting the file's polygons", () => CountOrNull(source, polygonsOf),
                    counted => before = RenamedCounts(counted, renames), .1f);
                while (count.MoveNext()) yield return count.Current;
            }
            using var steps = ReplaceAtomicallySteps(targetFbxPath,
                tmpRelPath => WrittenSteps(tmpRelPath, root, settings, normalizedTransforms, before != null, counted => after = counted, sliced),
                committed);
            while (true)
            {
                bool more;
                // Said once the file is the target's: also on a failure after that.
                try { more = steps.MoveNext(); }
                catch (PostCommitException) { WarnOfTriangulation(targetFbxPath, before, after); throw; }
                if (!more) break;
                yield return steps.Current;
            }
            WarnOfTriangulation(targetFbxPath, before, after);
        }

        // The export to path in one main-thread step, then the passes over the written file: the seams kept apart (the
        // document read, edited and written as pure work, its media imported through the AssetDatabase in between), then
        // the units converted and its polygons counted as pure file work.
        static IEnumerator<float> WrittenSteps(string path, GameObject root, FbxWriteSettings settings, bool normalizedTransforms,
            bool countAfter, Action<Dictionary<string, (int quads, int ngons)>> counted, bool sliced)
        {
            ExportFile(path, root, settings, normalizedTransforms, seams: false);
            yield return .5f;
            string full = Path.GetFullPath(path);
            FbxSourceDocument seams = null;
            try
            {
                using (var edit = Piece(sliced, "Keeping the lightmap seams", () => SeamsKeptApart(full), kept => seams = kept, .6f,
                           abandoned => abandoned?.Dispose()))
                    while (edit.MoveNext()) yield return edit.Current;
                if (seams != null)
                    using (var save = seams.SaveSteps(full, settings, sliced))
                        while (save.MoveNext()) yield return .6f + .1f * save.Current;
            }
            finally { seams?.Dispose(); }
            using var passes = Piece(sliced, "Converting the written file", () =>
            {
                if (normalizedTransforms) ConvertNormalizedFile(full, settings);
                return countAfter ? CountOrNull(full, path) : null;
            }, counted, .7f);
            while (passes.MoveNext()) yield return passes.Current;
        }

        // The written file with its small lightmap seams kept apart, unsaved; null when it has none to keep. Pure: safe on a worker.
        static FbxSourceDocument SeamsKeptApart(string fullPath)
        {
            var document = FbxSourceDocument.Load(fullPath);
            try
            {
                if (document.PreserveSmallUvSeams(document.Meshes, 1) > 0) return document;
            }
            catch
            {
                document.Dispose();
                throw;
            }
            document.Dispose();
            return null;
        }

        // A piece of pure work on files: on a worker inside a job's sliced step, else in this call.
        static IEnumerator<float> Piece<T>(bool sliced, string phase, Func<T> work, Action<T> take, float progress, Action<T> abandon = null)
        {
            if (!sliced)
            {
                take(work());
                yield break;
            }
            using var wait = UiJob.Wait(phase, _ => work(), take, progress, abandon);
            while (wait.MoveNext()) yield return wait.Current;
        }

        static string PhysicalOrNull(string assetPath)
        {
            try { return AssetFilePath.Physical(assetPath); }
            catch (Exception ex)
            {
                UvtLog.Verbose($"[FBX Export] '{assetPath}': its polygons could not be counted: {ex.Message}");
                return null;
            }
        }

        // The count is only for a warning: a file that is not there or cannot be read gives none. Pure: safe on a worker.
        static Dictionary<string, (int quads, int ngons)> CountOrNull(string fullPath, string label)
        {
            try
            {
                if (fullPath == null || !File.Exists(fullPath)) return null;
                return FbxPolygonChecks.LargePolygons(fullPath);
            }
            catch (Exception ex)
            {
                UvtLog.Verbose($"[FBX Export] '{label}': its polygons could not be counted: {ex.Message}");
                return null;
            }
        }
#endif

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        // The source's counts under the names the export gives its meshes.
        static Dictionary<string, (int quads, int ngons)> RenamedCounts(Dictionary<string, (int quads, int ngons)> counts,
            Dictionary<string, string> renames)
        {
            if (counts == null || renames == null || renames.Count == 0) return counts;
            var result = new Dictionary<string, (int quads, int ngons)>(StringComparer.Ordinal);
            foreach (var mesh in counts)
            {
                string name = renames.TryGetValue(mesh.Key, out string renamed) ? renamed : mesh.Key;
                result.TryGetValue(name, out var sum);
                result[name] = (sum.quads + mesh.Value.quads, sum.ngons + mesh.Value.ngons);
            }
            return result;
        }

        /// <summary>
        /// Warns of the quads and n-gons a rebuild of <paramref name="before"/>'s meshes turned
        /// into triangles in the file now at <paramref name="targetFbxPath"/>; nothing when either
        /// count is missing.
        /// </summary>
        static void WarnOfTriangulation(string targetFbxPath, Dictionary<string, (int quads, int ngons)> before,
            Dictionary<string, (int quads, int ngons)> after)
        {
            if (before == null || after == null) return;
            string lost = FbxPolygonChecks.Triangulated(before, after);
            if (lost != null)
                UvtLog.Warn($"[FBX Export] '{Path.GetFileName(targetFbxPath)}' is re-exported from Unity's meshes: {lost} of the file became triangles. " +
                    "Unity's import triangulates them (quads stay with Keep Quads on the importer; n-gons never do).");
        }
#endif

        /// <summary>
        /// Thrown by <see cref="ReplaceAtomically"/> for a failure after the target was replaced
        /// (the committed hook, the `.meta` restore, the housekeeping): the file on disk is the new
        /// one, the message says what is left to do by hand, and a caller must not report the
        /// write as not done or restore an older file over it.
        /// </summary>
        internal sealed class PostCommitException : IOException
        {
            internal PostCommitException(string message, Exception inner) : base(message, inner) { }
        }

        /// <summary>
        /// Lets <paramref name="write"/> produce the file at `<target>.tmp`, verifies it (an FBX
        /// header, not just bytes), and replaces the target in one rename (a plain move for a
        /// new path), keeping the target's `.meta` as it was. If the writer throws or writes an
        /// empty or non-FBX file the target on disk is untouched, and this throws after removing
        /// the temp file. Once the target is replaced the write has happened: what follows
        /// (<paramref name="committed"/>, the `.meta` restore, the housekeeping) runs to the end
        /// whatever fails, the previous file is kept beside the target while its `.meta` restore
        /// or the housekeeping failed, and the first failure is then thrown as a
        /// <see cref="PostCommitException"/> naming what is left to do by hand.
        /// </summary>
        internal static void ReplaceAtomically(string targetFbxPath, Action<string> write, Action committed = null)
        {
            UiJob.RunToEnd(ReplaceAtomicallySteps(targetFbxPath, tmpRelPath => { write(tmpRelPath); return Written(); }, committed));
        }

        static IEnumerator<float> Written() { yield break; }

        /// <summary>
        /// <see cref="ReplaceAtomically"/> with the write in steps (<paramref name="write"/>'s, run to their end before the
        /// file is checked and replaced); the replace and what follows it in the last step. What changes the `.meta` between
        /// the steps (import settings the user applies) stays.
        /// </summary>
        internal static IEnumerator<float> ReplaceAtomicallySteps(string targetFbxPath, Func<string, IEnumerator<float>> write, Action committed = null)
        {
            string fullPath = Path.GetFullPath(targetFbxPath);
            string metaPath = fullPath + MetaExtension;
            string tmpRelPath = targetFbxPath + TemporaryExtension;
            string tmpAbsPath = Path.GetFullPath(tmpRelPath);
            if (StillWritten(targetFbxPath))
                throw new IOException($"A save of '{Path.GetFileName(targetFbxPath)}' that was stopped is still ending. Save it again in a moment.");
            if (File.Exists(tmpAbsPath)) File.Delete(tmpAbsPath); // leftover from a crashed run
            string metaBak = null, fbxBak = null;
            bool installed = false;
            void KeepMeta()
            {
                if (!File.Exists(metaPath)) return;
                // A copy of its own for every write, so one left behind never stands in the way of the next save.
                metaBak ??= Path.Combine(Path.GetTempPath(), Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".meta.bak");
                File.Copy(metaPath, metaBak, true);
                // The copy of a read-only .meta is read-only too, and could not be deleted.
                File.SetAttributes(metaBak, FileAttributes.Normal);
            }
            try
            {
                KeepMeta();
                using (var steps = write(tmpRelPath))
                    while (steps.MoveNext())
                    {
                        // The editor is the user's between the steps: import settings applied then are kept, not taken for
                        // the write's own change of the .meta.
                        var left = FbxPolygonSplitFile.SourceFingerprint(metaPath);
                        yield return steps.Current;
                        if (FbxPolygonSplitFile.SourceFingerprint(metaPath) != left) KeepMeta();
                    }
                RequireFbxFile(tmpRelPath);

                // File.Replace needs an existing target (overwrite + backup); a fresh path
                // is a move.
                if (File.Exists(fullPath))
                {
                    // Windows requires the replacement backup on the target volume.
                    fbxBak = fullPath + "." + Guid.NewGuid().ToString("N") + ".bak";
                    File.Replace(tmpAbsPath, fullPath, fbxBak);
                }
                else
                {
                    File.Move(tmpAbsPath, fullPath);
                }
                installed = true;
            }
            finally
            {
                // A write that failed or was stopped: a leftover .tmp would block a retry.
                if (!installed)
                {
                    DropLeftover(tmpAbsPath);
                    DropLeftover(metaBak);
                }
            }
            // The target holds the new file from here on: nothing below can un-write it, so every
            // step runs; every failure is named in the one exception thrown at the end (the first
            // one as its cause), so the message carries each recovery the user has to do by hand.
            var failures = new List<string>(); Exception cause = null;
            void Failed(string what, Exception ex) { failures.Add(what); cause ??= ex; UvtLog.Verbose(ex.ToString()); }
            try
            {
                // From this point the installed FBX owns its new external media,
                // even if later metadata restoration or housekeeping fails.
                committed?.Invoke();
            }
            catch (Exception ex) { Failed($"the step after the write failed: {ex.Message}", ex); }
            bool housekeepingDone = true;
            try
            {
                // The exporter may have generated a .meta for the .tmp — strip it so the
                // AssetDatabase does not pick up a ghost asset on the next refresh.
                string tmpMetaPath = tmpAbsPath + MetaExtension;
                if (File.Exists(tmpMetaPath)) File.Delete(tmpMetaPath);
            }
            catch (Exception ex)
            {
                housekeepingDone = false;
                Failed($"delete the leftover '{tmpAbsPath + MetaExtension}' by hand: {ex.Message}", ex);
            }
            if (metaBak != null && File.Exists(metaBak))
            {
                bool metaRestored = false;
                try
                {
                    // Written only when the write changed it: one that is read-only, or held by another program, is as it was.
                    if (!ModelImportBatch.Same(metaBak, metaPath)) File.Copy(metaBak, metaPath, true);
                    metaRestored = true;
                }
                catch (Exception ex)
                {
                    // Without its .meta the asset would take a new GUID on import.
                    housekeepingDone = false;
                    Failed($"its .meta could not be restored from '{metaBak}': {ex.Message}. Copy it back by hand before the next import so the asset keeps its GUID", ex);
                }
                // The copy of the .meta is housekeeping once it is restored: one that cannot be
                // deleted (a scanner holding it) is a warning, not a failed restore.
                if (metaRestored)
                {
                    try { File.Delete(metaBak); }
                    catch (Exception ex) { UvtLog.Warn($"[FBX Export] '{targetFbxPath}' was written and its .meta restored; the copy is left at '{metaBak}': {ex.Message}"); }
                }
            }
            // The previous file stays recoverable until the .meta restore and the housekeeping
            // are done; a step that failed leaves it where it is, named in the message. A copy that
            // merely could not be deleted (a scanner holding it) is a warning: the written file and
            // its .meta are whole, and the save goes on.
            if (fbxBak != null && File.Exists(fbxBak))
            {
                if (!housekeepingDone) failures.Add($"the previous file is kept at '{fbxBak}'");
                else
                {
                    try { File.Delete(fbxBak); }
                    catch (Exception ex) { UvtLog.Warn($"[FBX Export] '{targetFbxPath}' was written; the previous file is left at '{fbxBak}': {ex.Message}"); }
                }
            }
            if (cause != null) throw new PostCommitException($"'{targetFbxPath}' was written, but {string.Join("; ", failures)}.", cause);
        }

        // The temporary files workers write now. One whose save was stopped is written on to its end and goes then: until it
        // has, another save of its target would write the same file.
        static readonly HashSet<string> Temporaries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Whether a save of <paramref name="targetFbxPath"/> that was stopped still writes its temporary file, on a worker.</summary>
        internal static bool StillWritten(string targetFbxPath)
        {
            string temporary = Path.GetFullPath(targetFbxPath + TemporaryExtension);
            lock (Temporaries) return Temporaries.Contains(temporary);
        }

        /// <summary>
        /// Writes the temporary file at <paramref name="fullPath"/> with <paramref name="write"/>, on any thread. A save
        /// <paramref name="stopped"/> meanwhile has no use for it any more, and could not delete it while it was written;
        /// one stopped before its worker came to the write writes nothing.
        /// </summary>
        internal static void WriteTemporary(string fullPath, Action<string> write, CancellationToken stopped)
        {
            // Looked at together with the note that the file is written: the save after a stopped one either sees that note
            // (StillWritten) or was let through before it, and then the stop is seen here.
            lock (Temporaries)
            {
                if (stopped.IsCancellationRequested) return;
                Temporaries.Add(fullPath);
            }
            try { write(fullPath); }
            finally
            {
                if (stopped.IsCancellationRequested) DropLeftover(fullPath);
                lock (Temporaries) Temporaries.Remove(fullPath);
            }
        }

        // Best effort, for a write that failed or was stopped: its own error is what the caller must hear.
        internal static void DropLeftover(string path)
        {
            try { if (path != null && File.Exists(path)) File.Delete(path); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { UvtLog.Verbose($"[FBX Export] '{path}' is left behind: {ex.Message}"); }
        }

        // ─────────────────────────────────────────────────────────────────
        // LOD-rebuild hierarchy
        // ─────────────────────────────────────────────────────────────────

        /// <summary>
        /// If the cloned FBX carries its visible mesh on the root object, moves it to a new
        /// child named after the mesh so the rest of the pipeline treats it as a LOD entry
        /// (<see cref="NormalizeExportHierarchy"/> then renames it to `baseName_LOD0`).
        /// Skipped when a direct child already holds that mesh.
        /// </summary>
        internal static void PromoteRootMeshToLod0Child(GameObject tempRoot)
        {
            if (tempRoot == null) return;
            var rootMf = tempRoot.GetComponent<MeshFilter>();
            if (rootMf == null || rootMf.sharedMesh == null) return;
            var rootMr = tempRoot.GetComponent<MeshRenderer>();
            var rootMesh = rootMf.sharedMesh;

            for (int ci = 0; ci < tempRoot.transform.childCount; ci++)
            {
                var existing = tempRoot.transform.GetChild(ci).GetComponent<MeshFilter>();
                if (existing != null && existing.sharedMesh == rootMesh) return;
            }

            string childName = rootMesh.name;
            if (string.IsNullOrEmpty(childName)) childName = tempRoot.name;

            var lod0 = new GameObject(childName);
            lod0.transform.SetParent(tempRoot.transform, false);
            lod0.transform.localPosition = Vector3.zero;
            lod0.transform.localRotation = Quaternion.identity;
            lod0.transform.localScale = Vector3.one;
            lod0.AddComponent<MeshFilter>().sharedMesh = rootMesh;
            if (rootMr != null)
            {
                var newMr = lod0.AddComponent<MeshRenderer>();
                RendererSettings.Copy(rootMr, newMr);
                GameObjectUtility.SetStaticEditorFlags(lod0, GameObjectUtility.GetStaticEditorFlags(tempRoot));
                Object.DestroyImmediate(rootMr);
            }
            Object.DestroyImmediate(rootMf);
        }

        /// <summary>The renderer of the highest LOD among the entries; the template for new LOD children.</summary>
        internal static Renderer FindLastLodRenderer(IEnumerable<(MeshEntry entry, Mesh resultMesh)> entries)
        {
            Renderer best = null;
            int bestLod = int.MinValue;
            foreach (var (entry, _) in entries)
            {
                if (entry?.renderer == null) continue;
                if (entry.lodIndex >= bestLod) { bestLod = entry.lodIndex; best = entry.renderer; }
            }
            return best;
        }

        /// <summary>
        /// Swaps the clone's meshes for the export meshes of the same name (MeshFilters and
        /// SkinnedMeshRenderers) and copies the matching scene renderer's settings onto the
        /// node. Returns the names that were replaced.
        /// </summary>
        internal static HashSet<string> ReplaceMeshes(GameObject tempRoot, Dictionary<string, Mesh> replacements, Dictionary<string, Renderer> rendererTemplates)
        {
            var replaced = new HashSet<string>();
            foreach (var mf in tempRoot.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null || !replacements.TryGetValue(mf.sharedMesh.name, out var replacement)) continue;
                string meshName = mf.sharedMesh.name;
                replaced.Add(meshName);
                mf.sharedMesh = replacement;
                if (rendererTemplates.TryGetValue(meshName, out var srcRenderer))
                {
                    var dstRenderer = mf.GetComponent<MeshRenderer>();
                    if (dstRenderer != null) RendererSettings.Copy(srcRenderer, dstRenderer);
                }
            }
            foreach (var smr in tempRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr.sharedMesh == null || !replacements.TryGetValue(smr.sharedMesh.name, out var replacement)) continue;
                string meshName = smr.sharedMesh.name;
                replaced.Add(meshName);
                smr.sharedMesh = replacement;
                if (rendererTemplates.TryGetValue(meshName, out var srcRenderer))
                    RendererSettings.Copy(srcRenderer, smr);
            }
            return replaced;
        }

        /// <summary>
        /// Adds a LOD child for a mesh the clone did not have (a generated LOD): a direct
        /// child named <paramref name="meshName"/> at the entry renderer's local transform,
        /// replacing any same-named child from a previous export. Renderer settings and
        /// static flags come from <paramref name="template"/> (the last LOD's renderer) or
        /// the entry's own renderer.
        /// </summary>
        internal static void AddLodChild(GameObject tempRoot, string meshName, Mesh exportMesh, Renderer entryRenderer, Renderer template)
        {
            for (int ci = tempRoot.transform.childCount - 1; ci >= 0; ci--)
            {
                var ch = tempRoot.transform.GetChild(ci);
                if (ch.name == meshName) Object.DestroyImmediate(ch.gameObject);
            }
            var child = new GameObject(meshName);
            child.transform.SetParent(tempRoot.transform, false);
            if (entryRenderer != null)
            {
                child.transform.localPosition = entryRenderer.transform.localPosition;
                child.transform.localRotation = entryRenderer.transform.localRotation;
                child.transform.localScale = entryRenderer.transform.localScale;
            }
            child.AddComponent<MeshFilter>().sharedMesh = exportMesh;
            var mr = child.AddComponent<MeshRenderer>();
            var from = template ?? entryRenderer;
            if (from != null)
            {
                RendererSettings.Copy(from, mr);
                GameObjectUtility.SetStaticEditorFlags(child, GameObjectUtility.GetStaticEditorFlags(from.gameObject));
            }
        }

        /// <summary>
        /// Destroys the clone's direct children that render a mesh outside
        /// <paramref name="validMeshNames"/> (by node name or mesh name). Collision nodes,
        /// nodes with a MeshCollider or whose mesh a collider uses, and container nodes
        /// without a mesh are kept. Must run before <see cref="NormalizeExportHierarchy"/>,
        /// which renames LOD0. Returns the number pruned.
        /// </summary>
        internal static int PruneStaleChildren(GameObject tempRoot, HashSet<string> validMeshNames)
        {
            var colliderMeshNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var colliderRootNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var mc in tempRoot.GetComponentsInChildren<MeshCollider>(true))
            {
                if (mc == null) continue;
                colliderRootNames.Add(mc.gameObject.name);
                if (mc.sharedMesh != null && !string.IsNullOrEmpty(mc.sharedMesh.name))
                    colliderMeshNames.Add(mc.sharedMesh.name);
            }

            int pruned = 0;
            for (int ci = tempRoot.transform.childCount - 1; ci >= 0; ci--)
            {
                var ch = tempRoot.transform.GetChild(ci);
                if (MeshNaming.IsCollision(ch.name)) continue;
                if (colliderRootNames.Contains(ch.name)) continue;
                var chMf = ch.GetComponent<MeshFilter>();
                if (chMf != null && chMf.sharedMesh != null && colliderMeshNames.Contains(chMf.sharedMesh.name)) continue;
                var chSmr = ch.GetComponent<SkinnedMeshRenderer>();
                string childMeshName = chMf != null && chMf.sharedMesh != null ? chMf.sharedMesh.name
                                     : chSmr != null && chSmr.sharedMesh != null ? chSmr.sharedMesh.name : null;
                // Structural/container nodes stay: removing them flattens the hierarchy
                // and can break prefabs.
                if (childMeshName == null) continue;
                // Some imports name the node differently from its mesh (root LOD0
                // especially); either name counts.
                if (validMeshNames.Contains(ch.name) || validMeshNames.Contains(childMeshName)) continue;
                UvtLog.Verbose($"[FBX Export] Pruning stale child '{ch.name}'");
                Object.DestroyImmediate(ch.gameObject);
                pruned++;
            }
            return pruned;
        }

        /// <summary>
        /// Normalizes static export geometry at the root pivot, preserving its world size
        /// and orientation with identity node transforms. The direct
        /// child named like the root renamed `_LOD0`, each LOD chain renumbered to
        /// contiguous `_LOD0.._LODN` per prefix. Accumulated transforms are baked into mesh
        /// copies before ancestors are reset. Returns oldName → newName for the renamed nodes (for the
        /// post-reimport scene relink). Every mesh copy goes to <paramref name="bakedMeshSink"/>;
        /// the caller destroys them after the write.
        /// </summary>
        internal static Dictionary<string, string> NormalizeExportHierarchy(GameObject root, List<Mesh> bakedMeshSink)
        {
            if (bakedMeshSink == null) throw new ArgumentNullException(nameof(bakedMeshSink));

            var renameMap = new Dictionary<string, string>();
            string baseName = root.name;
            string sanitizedBaseName = MeshHygieneUtility.SanitizeName(baseName);
            if (string.IsNullOrEmpty(sanitizedBaseName)) sanitizedBaseName = "Unnamed";

            BakeNormalizedStaticHierarchy(root, bakedMeshSink);

            foreach (Transform child in root.transform)
            {
                if (child.name == baseName || child.name == sanitizedBaseName)
                {
                    string oldName = child.name;
                    child.name = sanitizedBaseName + "_LOD0";
                    if (oldName != child.name) renameMap[oldName] = child.name;
                    break;
                }
            }

            // Contiguous LOD numbering PER GROUP (the child's own prefix before `_LOD<N>`),
            // so several LOD chains under one root keep their prefixes. Prevents importer
            // warnings ("_LOD1 found but no _LOD0") after inconsistent sanitising.
            var groupedLodChildren = new Dictionary<string, List<(Transform transform, int index, int siblingIndex)>>();
            var groupOrder = new List<string>();
            foreach (Transform child in root.transform)
            {
                if (MeshNaming.IsCollision(child.name)) continue;
                var mf = child.GetComponent<MeshFilter>();
                var smr = child.GetComponent<SkinnedMeshRenderer>();
                bool hasMesh = (mf != null && mf.sharedMesh != null) || (smr != null && smr.sharedMesh != null);
                if (!hasMesh) continue;

                // Any LOD index the name carries, even one the LODGroup cannot hold: this
                // pass only groups and orders children.
                if (!MeshNaming.TryParseLodSuffix(child.name, out string groupPrefix, out int parsedIndex)) continue;
                if (!groupedLodChildren.TryGetValue(groupPrefix, out var list))
                {
                    groupedLodChildren[groupPrefix] = list = new List<(Transform, int, int)>();
                    groupOrder.Add(groupPrefix);
                }
                list.Add((child, parsedIndex, child.GetSiblingIndex()));
            }
            // A mesh child named like a chain's base with no suffix (a source whose generated levels were
            // added beside it, CafeTable_Leg with CafeTable_Leg_LOD1) is that chain's LOD0, unless the chain
            // has one: renumbered without it, its first generated level would take the name _LOD0 and
            // every level would show the geometry of the next.
            foreach (Transform child in root.transform)
            {
                if (MeshNaming.IsCollision(child.name) || MeshNaming.TryParseLodSuffix(child.name, out _, out _)) continue;
                if (!groupedLodChildren.TryGetValue(child.name, out var chain) || chain.Exists(c => c.index == 0)) continue;
                var mf = child.GetComponent<MeshFilter>();
                var smr = child.GetComponent<SkinnedMeshRenderer>();
                if ((mf == null || mf.sharedMesh == null) && (smr == null || smr.sharedMesh == null)) continue;
                chain.Add((child, -1, child.GetSiblingIndex()));
            }
            foreach (var groupPrefix in groupOrder)
            {
                var list = groupedLodChildren[groupPrefix];
                list.Sort((a, b) =>
                {
                    int cmp = a.index.CompareTo(b.index);
                    return cmp != 0 ? cmp : a.siblingIndex.CompareTo(b.siblingIndex);
                });
                for (int i = 0; i < list.Count; i++)
                {
                    string normalizedName = groupPrefix + "_LOD" + i;
                    string oldName = list[i].transform.name;
                    if (oldName == normalizedName) continue;
                    list[i].transform.name = normalizedName;
                    renameMap[oldName] = normalizedName;
                }
            }

            return renameMap;
        }

        internal static void BakeNormalizedStaticHierarchy(GameObject root, List<Mesh> bakedMeshSink)
        {
            // Bone bind poses and animation cannot be preserved by a static vertex bake.
            if (root.GetComponentInChildren<SkinnedMeshRenderer>(true) != null)
                throw new InvalidOperationException("Transform normalization supports static meshes only; export skinned models without hierarchy normalization.");
            var filters = root.GetComponentsInChildren<MeshFilter>(true);
            var matrices = new Matrix4x4[filters.Length];
            var recenter = Matrix4x4.Translate(-root.transform.position);
            // Capture every accumulated matrix before changing any ancestor. This also
            // preserves shear from rotated children under non-uniformly scaled parents.
            for (int i = 0; i < filters.Length; ++i)
                matrices[i] = recenter * filters[i].transform.localToWorldMatrix;
            for (int i = 0; i < filters.Length; ++i) {
                var mesh = filters[i].sharedMesh;
                bool bake = matrices[i] != Matrix4x4.identity;
                if (mesh == null || (!bake && mesh.isReadable)) continue;
                // The exporter reads every mesh. One the save did not load (a collision node of
                // a Read/Write-off import) is read through MeshAccess, baked or not.
                var baked = mesh.isReadable ? Object.Instantiate(mesh) : MeshAccess.ReadableCopy(mesh);
                baked.name = mesh.name;
                bakedMeshSink.Add(baked);
                if (bake) MeshTransform.BakeMatrix(baked, matrices[i]);
                filters[i].sharedMesh = baked;
            }
            foreach (var t in root.GetComponentsInChildren<Transform>(true)) {
                t.localPosition = Vector3.zero;
                t.localRotation = Quaternion.identity;
                t.localScale = Vector3.one;
            }
            foreach (var group in root.GetComponentsInChildren<LODGroup>(true)) group.RecalculateBounds();
        }

        /// <summary>
        /// Captures source-local to normalized-export frames before transforms are
        /// baked, using the same recentering as BakeNormalizedStaticHierarchy.
        /// </summary>
        internal static Dictionary<string, Matrix4x4> CollisionSourceFrames(GameObject root)
        {
            var frames = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
            var ambiguous = new HashSet<string>(StringComparer.Ordinal);
            var recenter = Matrix4x4.Translate(-root.transform.position);
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                var mesh = filter.sharedMesh;
                if (!mesh || MeshNaming.IsCollision(filter.name)) continue;
                string path = CollisionHierarchyAnalyzer.RelativePath(root.transform, filter.transform);
                frames["hierarchy:" + path] = recenter * filter.transform.localToWorldMatrix;
                string key = mesh.name;
                if (ambiguous.Contains(key)) continue;
                var frame = recenter * filter.transform.localToWorldMatrix;
                if (frames.TryGetValue(key, out var previous) && previous != frame)
                {
                    frames.Remove(key);
                    ambiguous.Add(key);
                }
                else frames[key] = frame;
            }
            return frames;
        }

        /// <summary>Adds owned sidecar meshes as collision children, optionally converting
        /// source-local geometry with frames captured before normalization.</summary>
        internal static int InjectCollisionMeshes(GameObject tempRoot, List<(string meshName, List<Mesh> meshes, bool isConvex)> collisionData,
            List<Mesh> tempSink, Dictionary<string, Matrix4x4> sourceFrames = null,
            Dictionary<string, CollisionMeshEntry> collisionSources = null)
        {
            if (tempSink == null) throw new ArgumentNullException(nameof(tempSink));
            if (collisionData == null || collisionData.Count == 0) return 0;
            // The caller must release every sidecar mesh even if placement of one
            // entry fails before the remaining entries are visited.
            foreach (var collision in collisionData) tempSink.AddRange(collision.meshes);

            RemoveManagedCollisionNodes(tempRoot, collisionData, collisionSources);
            // Preserve the rebuild's existing replacement of top-level collision.
            for (int i = tempRoot.transform.childCount - 1; i >= 0; i--)
            {
                var child = tempRoot.transform.GetChild(i);
                if (MeshNaming.IsCollision(child.name)) Object.DestroyImmediate(child.gameObject);
            }

            int count = 0;
            foreach (var (colMeshName, colMeshes, isConvex) in collisionData)
            {
                if (sourceFrames != null)
                {
                    CollisionMeshEntry metadata = null;
                    collisionSources?.TryGetValue(colMeshName, out metadata);
                    string sourceName = string.IsNullOrEmpty(metadata?.sourceMeshName) ? colMeshName : metadata.sourceMeshName;
                    string frameKey = !string.IsNullOrEmpty(metadata?.sourceMeshName) && !string.IsNullOrEmpty(metadata.sourceHierarchyPath)
                        ? "hierarchy:" + metadata.sourceHierarchyPath : sourceName;
                    if (!sourceFrames.TryGetValue(frameKey, out var frame))
                    {
                        if (frameKey != sourceName)
                            throw new InvalidOperationException($"Cannot place collision '{colMeshName}': source hierarchy path '{metadata.sourceHierarchyPath}' no longer exists");
                        int matches = 0;
                        foreach (var pair in sourceFrames)
                            if (!pair.Key.StartsWith("hierarchy:", StringComparison.Ordinal) && MeshNaming.GroupKey(pair.Key) == sourceName && MeshNaming.LodIndex(pair.Key) <= 0)
                            { frame = pair.Value; ++matches; }
                        if (matches != 1)
                            throw new InvalidOperationException($"Cannot place collision '{colMeshName}': no unique source mesh frame in the FBX hierarchy");
                    }
                    foreach (var mesh in colMeshes) MeshGeometry.TransformCollisionMesh(mesh, frame);
                }
                if (colMeshes.Count == 1 && !isConvex)
                {
                    // No MeshRenderer: avoids a stale material on the node.
                    var colChild = new GameObject(colMeshName + "_COL");
                    colChild.transform.SetParent(tempRoot.transform, false);
                    colChild.AddComponent<MeshFilter>().sharedMesh = colMeshes[0];
                    count++;
                }
                else
                {
                    var container = new GameObject(colMeshName + "_COL");
                    container.transform.SetParent(tempRoot.transform, false);
                    for (int hi = 0; hi < colMeshes.Count; hi++)
                    {
                        var hullChild = new GameObject($"{colMeshName}_COL_Hull{hi}");
                        hullChild.transform.SetParent(container.transform, false);
                        hullChild.AddComponent<MeshFilter>().sharedMesh = colMeshes[hi];
                        count++;
                    }
                }
            }
            if (count > 0) UvtLog.Verbose($"[FBX Export] Added {count} collision mesh(es) from sidecar");
            return count;
        }

        static void RemoveManagedCollisionNodes(GameObject root, List<(string meshName, List<Mesh> meshes, bool isConvex)> data,
            Dictionary<string, CollisionMeshEntry> sources)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var collision in data) keys.Add(collision.meshName);
            foreach (var collision in data)
                if (sources != null && sources.TryGetValue(collision.meshName, out var entry) && entry.replacedMeshGroupKeys != null)
                    foreach (string key in entry.replacedMeshGroupKeys)
                        if (!string.IsNullOrEmpty(key)) keys.Add(key);
            var removed = new List<GameObject>();
            for (int i = 0; i < root.transform.childCount; i++)
                CollectManagedCollisionNodes(root.transform.GetChild(i), keys, removed);
            foreach (var node in removed) Object.DestroyImmediate(node);
        }

        static void CollectManagedCollisionNodes(Transform node, HashSet<string> keys, List<GameObject> removed)
        {
            foreach (string key in keys)
            {
                if (!MeshNaming.IsCollisionOf(node.name, key)) continue;
                RequireManagedCollisionChildren(node, key);
                removed.Add(node.gameObject);
                return;
            }
            for (int i = 0; i < node.childCount; i++) CollectManagedCollisionNodes(node.GetChild(i), keys, removed);
        }

        static void RequireManagedCollisionChildren(Transform node, string key)
        {
            for (int i = 0; i < node.childCount; i++)
            {
                var child = node.GetChild(i);
                if (!MeshNaming.IsCollisionOf(child.name, key))
                    throw new InvalidOperationException($"Cannot replace collision '{node.name}': unrelated child '{child.name}'");
                RequireManagedCollisionChildren(child, key);
            }
        }

        /// <summary>
        /// Gives every `_COL` node a renderer with <paramref name="fallback"/> (so the
        /// exporter does not write a default "Lit" material), or destroys its renderer
        /// when there is no material to give.
        /// </summary>
        internal static void PrepareCollisionMaterials(GameObject tempRoot, Material fallback)
        {
            foreach (var colMf in tempRoot.GetComponentsInChildren<MeshFilter>(true))
            {
                if (colMf == null || colMf.sharedMesh == null) continue;
                if (!MeshNaming.IsCollision(colMf.gameObject.name)) continue;
                var colMr = colMf.GetComponent<MeshRenderer>();
                if (fallback != null)
                {
                    if (colMr == null) colMr = colMf.gameObject.AddComponent<MeshRenderer>();
                    colMr.sharedMaterials = new[] { fallback };
                }
                else if (colMr != null)
                    Object.DestroyImmediate(colMr);
            }
        }

        /// <summary>
        /// Reduces every readable `_COL` mesh to positions, triangles, recalculated normals
        /// and (only when the source had them) synthesized tangents — no UVs or colours —
        /// after <see cref="PrepareCollisionMaterials"/>. The stripped copies go to
        /// <paramref name="tempSink"/>; a Read/Write-disabled collision sub-asset is warned
        /// about and left alone.
        /// </summary>
        internal static void StripCollisionMeshes(GameObject tempRoot, Material fallback, List<Mesh> tempSink)
        {
            if (tempSink == null) throw new ArgumentNullException(nameof(tempSink));
            PrepareCollisionMaterials(tempRoot, fallback);
            foreach (var colMf in tempRoot.GetComponentsInChildren<MeshFilter>(true))
            {
                if (colMf == null || colMf.sharedMesh == null) continue;
                if (!MeshNaming.IsCollision(colMf.gameObject.name)) continue;
                var srcCol = colMf.sharedMesh;
                if (!srcCol.isReadable)
                {
                    UvtLog.Warn($"[FBX Export] Collision mesh '{srcCol.name}' is not readable — " +
                                "skipping strip. Re-save collision to sidecar to fix.");
                    continue;
                }
                // As many submeshes as the source, before any is set: a new mesh has one.
                var stripped = new Mesh { name = srcCol.name, indexFormat = srcCol.indexFormat };
                tempSink.Add(stripped);
                stripped.SetVertices(srcCol.vertices);
                stripped.subMeshCount = srcCol.subMeshCount;
                for (int s = 0; s < srcCol.subMeshCount; s++)
                    stripped.SetIndices(srcCol.GetIndices(s), srcCol.GetTopology(s), s);
                stripped.RecalculateNormals();
                if (TangentValidator.HasTangents(srcCol))
                {
                    var normals = stripped.normals;
                    var tangents = new Vector4[normals.Length];
                    for (int ti = 0; ti < normals.Length; ti++)
                    {
                        Vector3 n = normals[ti];
                        Vector3 t = Vector3.Cross(n, Vector3.up);
                        if (t.sqrMagnitude < 0.001f) t = Vector3.Cross(n, Vector3.right);
                        t.Normalize();
                        tangents[ti] = new Vector4(t.x, t.y, t.z, 1f);
                    }
                    stripped.tangents = tangents;
                    TangentValidator.ValidateTangentsW(tangents, stripped.name, "FBX Export (collision)");
                }
                stripped.RecalculateBounds();
                colMf.sharedMesh = stripped;
            }
        }

        /// <summary>Cuts every renderer's material array down to its mesh's submesh count (no spurious default "Lit" slots).</summary>
        internal static void TrimMaterialArrays(GameObject tempRoot)
        {
            foreach (var mr in tempRoot.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (mr == null) continue;
                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                var mats = mr.sharedMaterials;
                if (mats.Length <= mf.sharedMesh.subMeshCount) continue;
                UvtLog.Verbose($"[FBX Export] Trimming materials on '{mr.gameObject.name}': {mats.Length} → {mf.sharedMesh.subMeshCount}");
                var trimmed = new Material[mf.sharedMesh.subMeshCount];
                Array.Copy(mats, trimmed, trimmed.Length);
                mr.sharedMaterials = trimmed;
            }
        }

        /// <summary>
        /// Destroys the temporary meshes an export built. DestroyImmediate on the temp root
        /// frees only GameObjects, so the copies have to be released explicitly — and only
        /// after the write, which reads them.
        /// </summary>
        internal static void DestroyTempMeshes(List<Mesh> meshes)
        {
            if (meshes == null) return;
            foreach (var mesh in meshes)
                if (mesh != null) Object.DestroyImmediate(mesh);
            meshes.Clear();
        }

        // ─────────────────────────────────────────────────────────────────
        // After the reimport
        // ─────────────────────────────────────────────────────────────────

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        internal sealed class SceneMeshBindings
        {
            readonly Dictionary<Component, (string name, Mesh previous)> bindings = new Dictionary<Component, (string, Mesh)>();

            internal void Add(Component component, string name)
            {
                if (component != null && !EditorUtility.IsPersistent(component) && !string.IsNullOrEmpty(name))
                    bindings[component] = (name, CurrentMesh(component));
            }

            static Mesh CurrentMesh(Component component) => component switch
            {
                MeshFilter filter => filter.sharedMesh,
                SkinnedMeshRenderer skin => skin.sharedMesh,
                MeshCollider collider => collider.sharedMesh,
                _ => null,
            };

            /// <summary>
            /// Every noted component takes the file's mesh of the name it showed, or of the name the
            /// export gave that mesh (<paramref name="renameMap"/>, the normalisation's renames).
            /// </summary>
            internal void Relink(string path, Dictionary<string, string> renameMap = null)
            {
                var meshes = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>()
                    .GroupBy(mesh => mesh.name, StringComparer.Ordinal).Where(group => group.Count() == 1)
                    .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
                Undo.IncrementCurrentGroup();
                int undoGroup = Undo.GetCurrentGroup();
                try
                {
                    foreach (var binding in bindings)
                        RelinkComponent(binding.Key, binding.Value.name, binding.Value.previous, meshes, renameMap, path);
                }
                finally { Undo.CollapseUndoOperations(undoGroup); }
            }

            static void RelinkComponent(Component component, string name, Mesh previous,
                Dictionary<string, Mesh> meshes, Dictionary<string, string> renameMap, string path)
            {
                if (component == null) return;
                // A scene edit stays on its renderer until a save writes its geometry, as does
                // a working copy taken from one (the by-name pass keeps them the same way).
                if (component is MeshFilter edited && SceneEditRegistry.KeepsRenderer(edited, edited.sharedMesh)) return;
                if (renameMap != null && renameMap.TryGetValue(name, out string renamed)) name = renamed;
                if (!meshes.TryGetValue(name, out var fresh)) return;
                var current = CurrentMesh(component);
                if (current == fresh || (current != null && current != previous)) return;
                Undo.RecordObject(component, RelinkUndoLabel);
                switch (component)
                {
                    case MeshFilter filter: ShowImported(filter, fresh, path); break;
                    case SkinnedMeshRenderer skin: skin.sharedMesh = fresh; break;
                    case MeshCollider collider: collider.sharedMesh = fresh; break;
                }
                PrefabUtility.RecordPrefabInstancePropertyModifications(component);
            }

            internal void Capture(string path, Component component)
            {
                var mesh = CurrentMesh(component);
                if (mesh != null && string.Equals(AssetDatabase.GetAssetPath(mesh), path, StringComparison.OrdinalIgnoreCase))
                    Add(component, mesh.name);
            }
        }

        // Capture names before reimport can invalidate the sub-assets. Include all loaded
        // instances of this file, without adopting unrelated temporary working meshes.
        internal static SceneMeshBindings CaptureSceneMeshReferences(string path, IEnumerable<MeshEntry> savedEntries)
        {
            var result = new SceneMeshBindings();
            foreach (var filter in Resources.FindObjectsOfTypeAll<MeshFilter>()) result.Capture(path, filter);
            foreach (var skin in Resources.FindObjectsOfTypeAll<SkinnedMeshRenderer>()) result.Capture(path, skin);
            foreach (var collider in Resources.FindObjectsOfTypeAll<MeshCollider>()) result.Capture(path, collider);
            foreach (var entry in savedEntries)
            {
                if (entry.fbxMesh == null || !string.Equals(AssetDatabase.GetAssetPath(entry.fbxMesh), path, StringComparison.OrdinalIgnoreCase)) continue;
                result.Add(entry.meshFilter, entry.fbxMesh.name);
                if (entry.renderer is SkinnedMeshRenderer skin) result.Add(skin, entry.fbxMesh.name);
            }
            return result;
        }
#endif

        /// <summary>
        /// Re-binds the MeshFilters and MeshColliders under <paramref name="lodGroup"/> to
        /// the reimported FBX's sub-assets (Unity recreates them, so old references go
        /// Missing even when names did not change), by mesh name, node name or the
        /// <paramref name="renameMap"/> (optional), and renames scene nodes that the export
        /// renamed. A name several meshes of the file share binds nothing, and a renderer whose
        /// mesh cannot be named stays Missing and is reported: a guess would bind it to a
        /// neighbour's mesh. A mesh of another model file under the group (a file per LOD, each with a mesh of one
        /// name) stays as it is. Records Undo for every change.
        /// </summary>
        internal static void RelinkSceneMeshReferences(string fbxPath, Dictionary<string, string> renameMap, LODGroup lodGroup)
        {
            if (lodGroup == null) return;

            var meshByName = new Dictionary<string, Mesh>(StringComparer.OrdinalIgnoreCase);
            var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(fbxPath))
            {
                if (!(asset is Mesh mesh)) continue;
                if (meshByName.ContainsKey(mesh.name)) ambiguous.Add(mesh.name);
                else meshByName[mesh.name] = mesh;
            }
            foreach (string name in ambiguous)
            {
                meshByName.Remove(name);
                UvtLog.Warn($"[FBX Export] '{fbxPath}' has several meshes named '{name}'; renderers showing one keep their reference.");
            }
            // With no mesh to bind (none imported, or every name shared) the passes below bind
            // nothing, and the nodes the export renamed are still renamed to match the file.

            int relinked = 0;
            var root = lodGroup.transform;

            foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf == null) continue;
                // A scene edit (MeshEntry.sceneEditMesh) carries the name of the imported mesh it
                // replaced; it stays on the renderer until a save writes its geometry, as does a
                // pipeline working copy taken from one, whose release returns the renderer to it.
                if (SceneEditRegistry.KeepsRenderer(mf, mf.sharedMesh)) continue;
                if (mf.sharedMesh != null)
                {
                    // A working copy is of the file its import is of.
                    if (OfAnotherModel(SceneEditRegistry.TryGetImported(mf, mf.sharedMesh, out var imported) ? imported : mf.sharedMesh, fbxPath)) continue;
                    string meshName = mf.sharedMesh.name;
                    if (renameMap != null && renameMap.TryGetValue(meshName, out string newName)) meshName = newName;
                    if (meshByName.TryGetValue(meshName, out var freshMesh) && mf.sharedMesh != freshMesh)
                    {
                        Undo.RecordObject(mf, RelinkUndoLabel);
                        ShowImported(mf, freshMesh, fbxPath);
                        relinked++;
                    }
                    continue;
                }

                // Missing mesh — by node name, then the renamed name, then fuzzy.
                string goName = mf.gameObject.name;
                if (meshByName.TryGetValue(goName, out var match))
                {
                    Undo.RecordObject(mf, RelinkUndoLabel);
                    mf.sharedMesh = match;
                    relinked++;
                    continue;
                }
                if (renameMap != null)
                {
                    foreach (var kvp in renameMap)
                    {
                        if (goName != kvp.Key || !meshByName.TryGetValue(kvp.Value, out var renamedMesh)) continue;
                        Undo.RecordObject(mf, RelinkUndoLabel);
                        mf.sharedMesh = renamedMesh;
                        relinked++;
                        break;
                    }
                }
                if (mf.sharedMesh == null)
                    UvtLog.Warn($"[FBX Export] '{goName}' shows no mesh after the save of '{fbxPath}' and no mesh of the file carries its name; assign it by hand.");
            }

            foreach (var mc in root.GetComponentsInChildren<MeshCollider>(true))
            {
                if (mc == null) continue;
                if (mc.sharedMesh != null)
                {
                    if (OfAnotherModel(mc.sharedMesh, fbxPath)) continue;
                    string meshName = mc.sharedMesh.name;
                    if (renameMap != null && renameMap.TryGetValue(meshName, out string newName)) meshName = newName;
                    if (meshByName.TryGetValue(meshName, out var freshMesh) && mc.sharedMesh != freshMesh)
                    {
                        Undo.RecordObject(mc, "Relink Collider Mesh");
                        mc.sharedMesh = freshMesh;
                        relinked++;
                    }
                }
                else if (meshByName.TryGetValue(mc.gameObject.name, out var match))
                {
                    Undo.RecordObject(mc, "Relink Collider Mesh");
                    mc.sharedMesh = match;
                    relinked++;
                }
            }

            if (renameMap != null)
            {
                foreach (var kvp in renameMap)
                {
                    foreach (Transform child in root)
                    {
                        if (child.name != kvp.Key) continue;
                        Undo.RecordObject(child.gameObject, "Rename to match FBX");
                        child.name = kvp.Value;
                        if (PrefabUtility.IsPartOfPrefabInstance(child.gameObject)) PrefabUtility.RecordPrefabInstancePropertyModifications(child.gameObject);
                        break;
                    }
                }
            }

            if (relinked > 0)
                UvtLog.Info($"[FBX Export] Relinked {relinked} mesh reference(s) after reimport.");
        }

        /// <summary>
        /// Gives a filter the mesh of the file and, where the import cut it into other submeshes than the mesh shown
        /// before (Keep Quads puts the quads and the triangles of one material into two), its renderer the model's
        /// materials for them, when they are the ones it shows already: a slot too few leaves faces undrawn, one in
        /// another order draws them in the wrong material. A renderer with materials of its own keeps them; one
        /// material on all of it stays on all of it. While a save follows the materials itself
        /// (<see cref="MaterialSlotConsumers"/>), they are left to it.
        /// </summary>
        internal static void ShowImported(MeshFilter filter, Mesh fresh, string fbxPath)
        {
            var before = filter.sharedMesh;
            filter.sharedMesh = fresh;
            if (!filter.TryGetComponent<MeshRenderer>(out var renderer)) return;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            // Asked whatever the slots: the save learns here of the objects it is to leave alone.
            if (MaterialSlotConsumers.Follows(fbxPath, renderer, before, fresh)) return;
#endif
            if (SameSlots(before, fresh, renderer)) return;
            var own = renderer.sharedMaterials;
            // Under a preview the renderer shows no materials of its own.
            if (own.Length == 0 || !own.SequenceEqual(PreviewMaterials.Original(renderer))) return;
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            var imported = model == null ? null : model.GetComponentsInChildren<MeshRenderer>(true)
                .FirstOrDefault(r => r.TryGetComponent<MeshFilter>(out var shown) && shown.sharedMesh == fresh)?.sharedMaterials;
            Material[] wanted;
            if (imported != null && new HashSet<Material>(own).SetEquals(imported)) wanted = imported;
            else if (own.All(m => m == own[0])) wanted = Enumerable.Repeat(own[0], fresh.subMeshCount).ToArray();
            else
            {
                UvtLog.Warn($"[FBX Export] '{filter.name}': the file's mesh has {fresh.subMeshCount} submesh(es) where the renderer's materials are its own; check which material stands on which.");
                return;
            }
            if (own.SequenceEqual(wanted)) return;
            Undo.RecordObject(renderer, RelinkUndoLabel);
            renderer.sharedMaterials = wanted;
            if (PrefabUtility.IsPartOfPrefabInstance(renderer)) PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
        }

        static bool SameSlots(Mesh before, Mesh fresh, Renderer renderer)
        {
            if (before == null) return renderer.sharedMaterials.Length == fresh.subMeshCount;
            if (before.subMeshCount != fresh.subMeshCount) return false;
            for (int s = 0; s < fresh.subMeshCount; s++)
                if (before.GetTopology(s) != fresh.GetTopology(s) || before.GetIndexCount(s) > 0 != fresh.GetIndexCount(s) > 0) return false;
            return true;
        }

        // Whether a mesh is of a model file that is not the one at fbxPath. One of no model file (a working copy, a
        // generated .asset) is not: its name alone tells what it stands for.
        internal static bool OfAnotherModel(Mesh mesh, string fbxPath)
        {
            string file = AssetDatabase.GetAssetPath(mesh);
            return SidecarStore.IsFbxPath(file) && !string.Equals(file, fbxPath, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Removes the importer's external material remaps named `Lit` or `No Name` (the
        /// defaults it invents for collision-only nodes; one whose material the model shows
        /// stays, <see cref="IsStrayRemap"/>) and reimports when any were
        /// found; <paramref name="beforeReimport"/> runs first so the caller can re-arm a
        /// transient sidecar replay. Returns true when the importer changed.
        /// </summary>
        internal static bool RemoveDefaultMaterialRemaps(string fbxPath, Action beforeReimport)
        {
            var imp = AssetImporter.GetAtPath(fbxPath) as ModelImporter;
            if (imp == null) return false;
            var toRemove = new List<AssetImporter.SourceAssetIdentifier>();
            var shown = ShownMaterials(AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath));
            foreach (var kvp in imp.GetExternalObjectMap())
            {
                if (kvp.Key.type != typeof(Material)) continue;
                if (IsStrayRemap(kvp.Key.name, kvp.Value, shown)) toRemove.Add(kvp.Key);
            }
            if (toRemove.Count == 0) return false;
            beforeReimport?.Invoke();
            foreach (var key in toRemove) imp.RemoveRemap(key);
            imp.SaveAndReimport();
            return true;
        }

        /// <summary>
        /// Whether the remap of the file's material <paramref name="name"/> to <paramref name="target"/> only stands for a
        /// default material. A file may name a material of its own so too: while the model shows the target
        /// (<paramref name="shown"/>), the remap is what leads to it, and without it the model would lose that material.
        /// </summary>
        internal static bool IsStrayRemap(string name, Object target, ICollection<Material> shown) =>
            (name == "Lit" || name == "No Name") && !(target is Material material && material != null && shown.Contains(material));

        /// <summary>The materials of a model's drawn objects: those of its collision nodes are left out.</summary>
        internal static HashSet<Material> ShownMaterials(GameObject model)
        {
            var shown = new HashSet<Material>();
            if (model == null) return shown;
            foreach (var renderer in model.GetComponentsInChildren<Renderer>(true))
                if (!renderer.GetComponentsInParent<Transform>(true).Any(node => MeshNaming.IsCollision(node.name)))
                    shown.UnionWith(renderer.sharedMaterials.Where(m => m != null));
            return shown;
        }
    }
}
