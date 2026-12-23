// VertexColorBakingTool.Keep.cs — what the Baking tab keeps and for how long: a baked result while the meshes it was
// baked on stand as they were (another tab, a click on a part of the root, an Undo of something else change nothing for
// it), what the window says of a result that is not saved yet and of a save, the settings between sessions, and the size
// and the channels of the model the settings are for, read after a change of the model and never while drawing.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    /// <summary>A mesh as it stood when something was baked on it: another count or another box is another mesh.</summary>
    internal readonly struct BakedMeshPrint
    {
        readonly int vertices;
        readonly ulong indices;
        readonly Bounds bounds;

        internal BakedMeshPrint(Mesh mesh)
        {
            vertices = mesh.vertexCount;
            indices = VertexAOOccluders.IndexCount(mesh);
            bounds = mesh.bounds;
        }

        /// <summary>The mesh is still there and as it was.</summary>
        internal bool Holds(Mesh mesh) => mesh != null && mesh.vertexCount == vertices &&
            VertexAOOccluders.IndexCount(mesh) == indices && mesh.bounds == bounds;
    }

    internal sealed partial class VertexColorBakingTool
    {
        // ── Where a result came from ──

        // What the rays of a bake are traced by: a result baked by other values than the ones set now is out of date.
        // The device is not among them: both trace the same rays.
        (int rays, float radius, float darkness, bool ground, float groundOffset, bool skipBacks, bool byAngle, bool anyHit,
            int type, int occluders, float occluderRadius, bool collision) TraceSettings
            => (sampleCounts[sampleCountIndex], maxRadius, intensity, bakeTypeIndex == 0 && groundPlane, groundOffset,
                bakeTypeIndex == 0 && backfaceCulling, cosineWeighted, binaryHit, bakeTypeIndex,
                bakeTypeIndex == 0 ? occluderModeIndex : 0, occluderRadiusMultiplier, bakeTypeIndex == 0 && includeCollisionOccluders);

        /// <summary>What a result was made from. The Result box says this, however the settings stand now.</summary>
        sealed class AoOrigin
        {
            /// <summary>The channel the values were read from; null when they were baked.</summary>
            internal string readFrom;
            internal (int rays, float radius, float darkness, bool ground, float groundOffset, bool skipBacks, bool byAngle, bool anyHit,
                int type, int occluders, float occluderRadius, bool collision) settings;
            /// <summary>One mesh was baked again by other settings than the rest.</summary>
            internal bool mixed;
            /// <summary>What darkened it besides the meshes baked, and whether the colliders came from the sidecar.</summary>
            internal int nearby, colliders;
            internal bool savedColliders;

            internal bool Thickness => settings.type != 0;
        }
        AoOrigin aoOrigin;
        // Of the bake in flight, until its result is taken.
        AoOrigin pendingAoOrigin;

        // ── A result kept while its meshes stand ──

        Dictionary<Mesh, BakedMeshPrint> bakedPrints = new Dictionary<Mesh, BakedMeshPrint>();
        // The result is only in memory: baked or changed since the last save.
        bool aoUnsaved;
        bool resultCheckQueued;

        void PrintBakedMeshes()
        {
            bakedPrints = new Dictionary<Mesh, BakedMeshPrint>();
            foreach (var mesh in bakedRawAO.Keys)
                if (mesh != null) bakedPrints[mesh] = new BakedMeshPrint(mesh);
        }

        // The entries are read anew by whoever told of the change, after this call: the results are held against them in
        // the next editor tick.
        void CheckResultsLater()
        {
            if (resultCheckQueued) return;
            resultCheckQueued = true;
            Later(CheckResultsNow);
        }

        /// <summary>
        /// The results whose meshes are no longer the model's, or are not as they were, are let go; the rest stay, and the
        /// preview comes back on the model.
        /// </summary>
        void CheckResultsNow()
        {
            resultCheckQueued = false;
            var model = new HashSet<Mesh>();
            foreach (var e in ActiveEntries())
            {
                if (e == null || e.renderer == null) continue;
                foreach (var mesh in new[] { e.originalMesh, e.fbxMesh, e.repackedMesh, e.transferredMesh })
                    if (mesh != null) model.Add(mesh);
                // Load from Mesh takes a standalone object's mesh as it is in the scene.
                if (VertexAOOccluders.TryGetRendererMesh(e.renderer, out var now) && now != null) model.Add(now);
            }
            KeepAoOf(model);
            textureAo.KeepResultsOf(model);
            textureLight.KeepResultsOf(model);
            MeasureModel();
            if (shown && !BakeInFlight) ActivatePreview();
            Repaint();
        }

        void KeepAoOf(HashSet<Mesh> model)
        {
            if (bakedRawAO == null) return;
            var gone = bakedRawAO.Keys.Where(mesh => mesh == null || !model.Contains(mesh) ||
                bakedPrints.TryGetValue(mesh, out var print) && !print.Holds(mesh)).ToList();
            if (gone.Count == 0) return;
            int all = bakedRawAO.Count;
            bool unsaved = aoUnsaved;
            RestoreAoPreview();
            if (gone.Count == all) ClearResults();
            else
            {
                foreach (var mesh in gone)
                {
                    bakedRawAO.Remove(mesh);
                    bakedFaceAreaAO?.Remove(mesh);
                    bakedFinalAO?.Remove(mesh);
                    bakedPrints.Remove(mesh);
                }
                aoLodMapFor = null;
                CountBakedVertices();
            }
            if (!unsaved) return;
            bakeOutcome = (UiState.Warning, gone.Count == all
                ? "The meshes changed since the bake, so its result was dropped. Bake again."
                : $"{gone.Count} of {all} meshes changed since the bake: their result was dropped. Bake them again.");
        }

        void CountBakedVertices()
        {
            bakedVertexCount = 0;
            foreach (var values in bakedRawAO.Values) bakedVertexCount += values.Length;
        }

        // ── What the window asks: unsaved work, the root it is on, a save ──

        // The work on the model that would be lost with it. The colour stack is none, it is kept with the model, unless the
        // scene was never saved: then there is nothing to keep it by.
        public string Unsaved
        {
            get
            {
                string words = BakeInFlight || TextureBakeRunning ? "the bake in flight" : null;
                if (aoUnsaved) words = Joined(words, aoOrigin != null && aoOrigin.Thickness ? "the baked thickness" : "the baked occlusion");
                if (textureAo.Unsaved) words = Joined(words, "the baked occlusion texture");
                if (textureLight.Unsaved) words = Joined(words, "the baked light texture");
                if (stackOnlyHere) words = Joined(words, "the colour layers");
                return words;
            }
        }

        static string Joined(string words, string more) => words == null ? more : words + ", " + more;

        public void DropUnsaved()
        {
            CancelGpuJob();
            RestorePreview();
            ClearResults();
            textureAo.Clear();
            textureLight.Clear();
            stackOnlyHere = false;
            bakeOutcome = applyOutcome = null;
            // The list follows the selection again.
            if (hierarchyMode) ScheduleHierarchyRefresh();
        }

        // In Hierarchy Mode the work is on the listed root, whatever part of it is selected.
        public GameObject WorkRoot => hierarchyMode ? hierarchyRoot : null;

        public string SaveNote
        {
            get
            {
                if (OnTextures) return "A baked texture is a file of its own: nothing goes into the FBX here.";
                if (bakeKind == BakeKind.Layers) return "Saves the colours of the stack, as the preview shows them, into the vertex colours of the model's FBX.";
                return $"Saves the baked values, as the preview shows them, into {TargetChannelName} of the model's FBX. The rest of the file stays.";
            }
        }

        public string SaveBlockedBy
        {
            get
            {
                if (OnTextures) return $"Save the texture with '{TexturePanel.SaveLabel}' above.";
                if (bakeKind == BakeKind.AO) { if (!HoldsSaveResult) return "Nothing baked yet."; }
                else if (layerFailed) return "The stack could not be worked out: the Console says why.";
                else if (layerInUse) { if (!LayerColorsReady) return "Wait for the stack to be worked out."; }
                else if (!ActiveEntries().Any(IsSaveEntry)) return "Change the stack first: a save writes what the preview shows.";
                return hierarchyMode ? "None of the FBX files of these meshes is ticked, or they have none."
                    : "These meshes come from no FBX file: Apply writes into the meshes of the scene.";
            }
        }

        // A save of the tab's own result is over: what it wrote is no longer only in memory. written holds the models' own
        // files, also where the save went into new ones (not overwritten).
        void SaveEnded(BakeKind kind, IReadOnlyList<string> written, int files, bool overwritten)
        {
            if (written == null || written.Count == 0) return;
            if (!overwritten)
            {
                applyOutcome = (UiState.Ok, written.Count == 1 ? "Saved into a new FBX file. The model's own file did not change."
                    : $"Saved into {written.Count} new FBX files. The models' own files did not change.");
                if (kind == BakeKind.AO && written.Count >= files) aoUnsaved = false;
                Repaint();
                return;
            }
            bool whole = written.Count >= files;
            string names = string.Join(", ", written.Take(NamedFiles).Select(System.IO.Path.GetFileName)) +
                           (written.Count > NamedFiles ? $" and {written.Count - NamedFiles} more" : "");
            applyOutcome = whole ? (UiState.Ok, "Saved into " + names + ".")
                : (UiState.Warning, $"Saved into {names}. Files left as they were: {files - written.Count}.");
            if (!whole) return;
            if (kind == BakeKind.AO) aoUnsaved = false;
            else
            {
                appliedLayerMeshes.Clear();
                // The file's colours are the stack's now. Shown on, a stack that starts from the colours there would be
                // laid over its own result.
                layerInUse = false;
                RestoreLayerPreview();
            }
            Repaint();
        }

        const int NamedFiles = 3;

        // ── What the last press of a button came to, in a line under it ──

        (UiState state, string text)? bakeOutcome, applyOutcome, variantOutcome;

        static void DrawOutcome((UiState state, string text)? outcome)
        {
            if (outcome.HasValue) UiStatus.Line(outcome.Value.state, outcome.Value.text);
        }

        // A button that did nothing says why under itself, and in the Console.
        static (UiState, string) Refused(string text, UiState state = UiState.Warning)
        {
            string line = "[Baking] " + text;
            if (state == UiState.Error) UvtLog.Error(line); else UvtLog.Warn(line);
            return (state, text);
        }

        // ── The model the settings are for ──

        // The model's box, zero while it is not known, and the channels its included meshes carry: bit 0 the vertex
        // colours, bit 1 on UV0 to UV4.
        Vector3 modelSize;
        int modelChannels;

        void MeasureModel()
        {
            Bounds? box = null;
            int channels = 0;
            foreach (var e in ActiveEntries())
            {
                if (e == null || !e.include || e.renderer == null) continue;
                var bounds = e.renderer.bounds;
                if (box.HasValue) { var grown = box.Value; grown.Encapsulate(bounds); box = grown; }
                else box = bounds;
                channels |= ChannelsOf(e.originalMesh != null ? e.originalMesh : e.fbxMesh);
            }
            modelSize = box?.size ?? Vector3.zero;
            modelChannels = channels;
            FollowModelSize();
        }

        static int ChannelsOf(Mesh mesh)
        {
            if (mesh == null) return 0;
            int bits = mesh.HasVertexAttribute(VertexAttribute.Color) ? 1 : 0;
            for (int uv = 0; uv < UvTargets; uv++)
                if (mesh.HasVertexAttribute(VertexAttribute.TexCoord0 + uv)) bits |= 2 << uv;
            return bits;
        }

        const int UvTargets = 5;

        // The radius the user did not set follows the model.
        void FollowModelSize()
        {
            if (radiusAuto && modelSize != Vector3.zero) maxRadius = RadiusFor(modelSize, bakeTypeIndex != 0);
        }

        // A fifth of the diagonal, as the texture bake's own default; past 10 m the rays only cost time.
        const float RadiusShare = .2f;
        internal const float MinRadius = .01f, MaxAutoRadius = 10f;

        /// <summary>
        /// The radius to start a model of <paramref name="size"/> metres with: a fifth of its diagonal, and for
        /// <paramref name="thickness"/> its shortest side, which no part is thicker than. Two digits of it.
        /// </summary>
        internal static float RadiusFor(Vector3 size, bool thickness)
        {
            float shortest = Mathf.Min(size.x, Mathf.Min(size.y, size.z));
            float radius = thickness && shortest > MinRadius ? shortest : size.magnitude * RadiusShare;
            radius = Mathf.Clamp(radius, MinRadius, MaxAutoRadius);
            float step = Mathf.Pow(10f, Mathf.Floor(Mathf.Log10(radius)) - 1f);
            return Mathf.Clamp(Mathf.Round(radius / step) * step, MinRadius, MaxAutoRadius);
        }

        // ── The settings between sessions, per project and user ──

        [Serializable]
        sealed class SavedSettings
        {
            public bool saved;
            public int kind;
            public int channelType, channelComp;
            // The project's own channel when the user's was kept: a project that sets another gives it to everyone.
            public int projectChannelType, projectChannelComp;
            public int bakeType, rays = 2, device, occluders = (int)VertexAOOccluderMode.SameRootNearby;
            public bool radiusSet;
            public float radius = 10f, darkness = 1f, groundOffset = .01f, occluderRadius = 2f;
            public bool ground = true, skipBacks = true, byAngle = true, anyHit, collisionOccludes;
            public int surfacePasses, spacePasses;
            public float surfaceStrength = .5f, spaceStrength = .5f, spaceRadius = .1f;
            public bool crossHardEdges = true, crossUvSeams = true, matchLods = true;
            public float faceArea, brightness, contrast = 1f;
            public bool allLevels;
            public int rows = 8;
            public string textureAo = "", textureLight = "";
        }

        static readonly SavedSettings Defaults = new SavedSettings();
        // Restored once the tab is drawn; until then there is nothing of the user's to write.
        bool preferencesRestored;

        public void SaveWindowPreferences()
        {
            if (!preferencesRestored) return;
            var project = MeshLabProjectSettings.Instance;
            SavePreferences(new SavedSettings
            {
                saved = true, kind = (int)bakeKind,
                channelType = channelType, channelComp = channelComp,
                projectChannelType = project.aoChannelType, projectChannelComp = project.aoChannelComp,
                bakeType = bakeTypeIndex, rays = sampleCountIndex, device = bakeMode, occluders = occluderModeIndex,
                radiusSet = !radiusAuto, radius = maxRadius, darkness = intensity, groundOffset = groundOffset, occluderRadius = occluderRadiusMultiplier,
                ground = groundPlane, skipBacks = backfaceCulling, byAngle = cosineWeighted, anyHit = binaryHit, collisionOccludes = includeCollisionOccluders,
                surfacePasses = topoBlurIter, spacePasses = spatialBlurIter,
                surfaceStrength = topoBlurStr, spaceStrength = spatialBlurStr, spaceRadius = spatialBlurRadius,
                crossHardEdges = topoCrossHardEdges, crossUvSeams = topoCrossUvSeams, matchLods = matchLods,
                faceArea = faceAreaStrength, brightness = ppBrightness, contrast = ppContrast,
                allLevels = textureAllLevels, rows = listVisibleRows,
                textureAo = textureAo.SaveSettings(), textureLight = textureLight.SaveSettings(),
            });
        }

        void RestorePreferences()
        {
            if (preferencesRestored) return;
            preferencesRestored = true;
            var kept = LoadPreferences<SavedSettings>();
            if (!kept.saved) return;
            static float Within(float value, float min, float max, float otherwise) => MeshLabWindowPreferences.Clamp(value, min, max, otherwise);
            static int Index(int value, int count, int otherwise) => value >= 0 && value < count ? value : otherwise;

            var project = MeshLabProjectSettings.Instance;
            if (kept.projectChannelType == project.aoChannelType && kept.projectChannelComp == project.aoChannelComp)
            {
                channelType = Index(kept.channelType, channelTypeNames.Length, channelType);
                channelComp = Index(kept.channelComp, (channelType == 0 ? colorCompNames : uvCompNames).Length, 0);
            }
            bakeTypeIndex = Index(kept.bakeType, bakeTypeLabels.Length, 0);
            sampleCountIndex = Index(kept.rays, sampleCounts.Length, Defaults.rays);
            bakeMode = Index(kept.device, bakeModeLabels.Length, 0);
            occluderModeIndex = Index(kept.occluders, occluderModeLabels.Length, Defaults.occluders);
            radiusAuto = !kept.radiusSet;
            maxRadius = Within(kept.radius, MinRadius, 100f, Defaults.radius);
            intensity = Within(kept.darkness, .5f, 3f, 1f);
            groundOffset = Within(kept.groundOffset, 0f, float.MaxValue, Defaults.groundOffset);
            occluderRadiusMultiplier = Within(kept.occluderRadius, .25f, 8f, Defaults.occluderRadius);
            groundPlane = kept.ground;
            backfaceCulling = kept.skipBacks;
            cosineWeighted = kept.byAngle;
            binaryHit = kept.anyHit;
            includeCollisionOccluders = kept.collisionOccludes;
            topoBlurIter = Mathf.Clamp(kept.surfacePasses, 0, MaxSmoothPasses);
            spatialBlurIter = Mathf.Clamp(kept.spacePasses, 0, MaxSmoothPasses);
            topoBlurStr = Within(kept.surfaceStrength, 0f, 1f, Defaults.surfaceStrength);
            spatialBlurStr = Within(kept.spaceStrength, 0f, 1f, Defaults.spaceStrength);
            spatialBlurRadius = Within(kept.spaceRadius, .01f, 2f, Defaults.spaceRadius);
            topoCrossHardEdges = kept.crossHardEdges;
            topoCrossUvSeams = kept.crossUvSeams;
            matchLods = kept.matchLods;
            faceAreaStrength = Within(kept.faceArea, 0f, 1f, 0f);
            ppBrightness = Within(kept.brightness, -1f, 1f, 0f);
            ppContrast = Within(kept.contrast, 0f, 3f, 1f);
            textureAllLevels = kept.allLevels;
            listVisibleRows = Mathf.Clamp(kept.rows, 3, 30);
            textureAo.RestoreSettings(kept.textureAo);
            textureLight.RestoreSettings(kept.textureLight);
            if (Enum.IsDefined(typeof(BakeKind), kept.kind)) SetBakeKind((BakeKind)kept.kind);
            FollowModelSize();
        }

        // ── Fine-tuning ──

        bool BakeTuningIsDefault => bakeMode == Defaults.device && intensity == Defaults.darkness && groundOffset == Defaults.groundOffset
            && backfaceCulling == Defaults.skipBacks && cosineWeighted == Defaults.byAngle && binaryHit == Defaults.anyHit
            && occluderModeIndex == Defaults.occluders && occluderRadiusMultiplier == Defaults.occluderRadius
            && includeCollisionOccluders == Defaults.collisionOccludes;

        void ResetBakeTuning()
        {
            bakeMode = Defaults.device;
            intensity = Defaults.darkness;
            groundOffset = Defaults.groundOffset;
            backfaceCulling = Defaults.skipBacks;
            cosineWeighted = Defaults.byAngle;
            binaryHit = Defaults.anyHit;
            occluderModeIndex = Defaults.occluders;
            occluderRadiusMultiplier = Defaults.occluderRadius;
            includeCollisionOccluders = Defaults.collisionOccludes;
        }

        bool AdjustIsDefault => faceAreaStrength == Defaults.faceArea && topoBlurIter == Defaults.surfacePasses && spatialBlurIter == Defaults.spacePasses
            && topoBlurStr == Defaults.surfaceStrength && spatialBlurStr == Defaults.spaceStrength && spatialBlurRadius == Defaults.spaceRadius
            && topoCrossHardEdges == Defaults.crossHardEdges && topoCrossUvSeams == Defaults.crossUvSeams
            && ppBrightness == Defaults.brightness && ppContrast == Defaults.contrast && matchLods == Defaults.matchLods;

        void ResetAdjust()
        {
            faceAreaStrength = Defaults.faceArea;
            topoBlurIter = Defaults.surfacePasses;
            spatialBlurIter = Defaults.spacePasses;
            topoBlurStr = Defaults.surfaceStrength;
            spatialBlurStr = Defaults.spaceStrength;
            spatialBlurRadius = Defaults.spaceRadius;
            topoCrossHardEdges = Defaults.crossHardEdges;
            topoCrossUvSeams = Defaults.crossUvSeams;
            ppBrightness = Defaults.brightness;
            ppContrast = Defaults.contrast;
            matchLods = Defaults.matchLods;
        }
    }
}
