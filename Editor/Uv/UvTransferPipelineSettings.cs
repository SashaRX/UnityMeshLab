// UvTransferPipelineSettings.cs — every setting of UV2 Transfer's pipeline as one value: what is saved with a model
// (ToolSettings.pipeline in its sidecar), what a person's next model starts from (window preferences, per project), and
// what "(changed)" and Defaults on the tab compare with.
//
// The settings themselves stay where the pipeline reads them (UvToolContext, UvTransferWorkflow); this takes them from
// there and gives them back. A setting that belongs to one model alone is not here: the source LOD, and whose lightmap
// the LODs use. JSON, so a settings file saved before a field existed gives that field its default.
using System;
using UnityEngine;

namespace SashaRX.MeshLab
{
    [Serializable]
    internal sealed class UvTransferPipelineSettings
    {
        // Which stages run.
        public bool analyze = true, weld = true, symmetrySplit = true, repack = true, transfer = true;
        public bool preOptimize = true;
        public int symmetryThreshold;   // SymmetrySplitShells.ThresholdMode
        public bool splitTargets;

        // The layout's size.
        public int resolutionMode = (int)ResolutionMode.AutoFromTexelDensity;
        public float density = 10f;
        public int atlasResolution = 256, islandPadding = 2, borderPadding;
        public bool atlasPerMesh;

        // How the islands are made and packed.
        public bool bruteForce = true, rotate = true, rotateToAxis = true;
        public int oversample = 4, largestIsland;
        public bool textureAspect = true, evenDensity = true, fixStretched = true;
        public float stretchThreshold = 1.5f, coverage = .75f;
        public int relaxIterations = 50;
        public bool bilinear = true;
        public bool blockAlign;   // no setting of the tab any more: a file saved with it is still read
        public bool postPackDensity = true;
        public float texelsPerUvUnit;

        // Experimental.
        public bool cutJunctions, unfoldMirrored, sewCut;
        // Reverse UV, which only its own button runs.
        public bool reversePrepare = true, reverseOverlap, reverseFill;
        public float reverseReach = .05f;

        /// <summary>The settings a new model starts from: the package's, with the project's own for the layout's size (Project Settings).</summary>
        internal static UvTransferPipelineSettings Defaults()
        {
            var project = MeshLabProjectSettings.Instance;
            return new UvTransferPipelineSettings
            {
                density = project.StartDensity,
                atlasResolution = project.atlasResolution,
                islandPadding = project.shellPaddingPx,
                borderPadding = project.borderPaddingPx,
                atlasPerMesh = project.repackPerMesh,
            };
        }

        /// <summary>Settings saved as <paramref name="json"/>, each in the bounds its field allows; null when there are none to read.</summary>
        internal static UvTransferPipelineSettings Read(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            var read = Defaults();
            try { JsonUtility.FromJsonOverwrite(json, read); }
            catch (ArgumentException error)
            {
                UvtLog.Warn("[UV2 Transfer] The saved settings could not be read; the ones in use stay: " + error.Message);
                return null;
            }
            read.Sanitize();
            return read;
        }

        internal string Json() => JsonUtility.ToJson(this);

        void Sanitize()
        {
            if (!Enum.IsDefined(typeof(SymmetrySplitShells.ThresholdMode), symmetryThreshold)) symmetryThreshold = 0;
            if (!Enum.IsDefined(typeof(ResolutionMode), resolutionMode)) resolutionMode = (int)ResolutionMode.AutoFromTexelDensity;
            reverseReach = reverseReach > 0f ? MeshLabWindowPreferences.Clamp(reverseReach, 0f, float.MaxValue, .05f) : .05f;
            density = MeshLabWindowPreferences.Clamp(density, .5f, 100f, 10f);
            atlasResolution = UvTransferWorkflow.SanitizeAtlasResolution(atlasResolution);
            islandPadding = UvTransferWorkflow.SanitizePadding(islandPadding);
            borderPadding = UvTransferWorkflow.SanitizePadding(borderPadding);
            oversample = Mathf.ClosestPowerOfTwo(Mathf.Clamp(oversample, 1, 16));
            largestIsland = Mathf.Max(0, largestIsland);
            stretchThreshold = MeshLabWindowPreferences.Clamp(stretchThreshold, 1f, 3f, 1.5f);
            relaxIterations = Mathf.Clamp(relaxIterations, 10, 200);
            coverage = MeshLabWindowPreferences.Clamp(coverage, .3f, .95f, .75f);
            texelsPerUvUnit = MeshLabWindowPreferences.Clamp(texelsPerUvUnit, 0f, float.MaxValue, 0f);
            // The pack aligned islands to pixels of its own finer grid and the layout was scaled after it, so none of them
            // stood on a block of a compressed lightmap: a file that has it on only paid with room.
            blockAlign = false;
        }

        /// <summary>The settings <paramref name="context"/> holds; the stages' own are the caller's.</summary>
        internal static UvTransferPipelineSettings Of(UvToolContext context) => new UvTransferPipelineSettings
        {
            resolutionMode = (int)context.RepackResolutionMode, density = context.LightmapDensity,
            atlasResolution = context.AtlasResolution, islandPadding = context.ShellPaddingPx, borderPadding = context.BorderPaddingPx,
            atlasPerMesh = context.RepackPerMesh,
            bruteForce = context.XatlasBruteForce, rotate = context.XatlasRotateCharts, rotateToAxis = context.XatlasRotateChartsToAxis,
            oversample = Mathf.Max(1, context.InternalOversample), largestIsland = context.XatlasMaxChartSize,
            textureAspect = context.CorrectSourceTextureAspect, evenDensity = context.NormalizeTexelDensity,
            fixStretched = context.ReparameterizeStretchedShells, stretchThreshold = context.StretchThreshold,
            relaxIterations = context.ArapIterations, coverage = context.TargetUvCoverage,
            bilinear = context.XatlasBilinear, blockAlign = context.XatlasBlockAlign,
            postPackDensity = context.PostPackDensityCorrection, texelsPerUvUnit = context.XatlasTexelsPerUnit,
            cutJunctions = context.CutNarrowUvJunctions, unfoldMirrored = context.UnfoldMirroredUvShells, sewCut = context.SewCutUvShells,
        };

        internal void ApplyTo(UvToolContext context)
        {
            context.RepackResolutionMode = (ResolutionMode)resolutionMode; context.LightmapDensity = density;
            context.AtlasResolution = atlasResolution; context.ShellPaddingPx = islandPadding; context.BorderPaddingPx = borderPadding;
            context.RepackPerMesh = atlasPerMesh;
            context.XatlasBruteForce = bruteForce; context.XatlasRotateCharts = rotate; context.XatlasRotateChartsToAxis = rotateToAxis;
            context.InternalOversample = oversample; context.XatlasMaxChartSize = largestIsland;
            context.CorrectSourceTextureAspect = textureAspect; context.NormalizeTexelDensity = evenDensity;
            context.ReparameterizeStretchedShells = fixStretched; context.StretchThreshold = stretchThreshold;
            context.ArapIterations = relaxIterations; context.TargetUvCoverage = coverage;
            context.XatlasBilinear = bilinear; context.XatlasBlockAlign = blockAlign;
            context.PostPackDensityCorrection = postPackDensity; context.XatlasTexelsPerUnit = texelsPerUvUnit;
            context.CutNarrowUvJunctions = cutJunctions; context.UnfoldMirroredUvShells = unfoldMirrored; context.SewCutUvShells = sewCut;
        }

        /// <summary>
        /// The same settings with those that stand outside Fine-tuning taken from <paramref name="other"/>: the size a
        /// person sets at the top of the tab, the one atlas per mesh of the meshes' list, the experimental ones.
        /// </summary>
        internal UvTransferPipelineSettings WithShownFrom(UvTransferPipelineSettings other)
        {
            var copy = (UvTransferPipelineSettings)MemberwiseClone();
            copy.density = other.density;
            copy.atlasResolution = other.atlasResolution;
            copy.atlasPerMesh = other.atlasPerMesh;
            copy.cutJunctions = other.cutJunctions;
            copy.unfoldMirrored = other.unfoldMirrored;
            copy.sewCut = other.sewCut;
            copy.reversePrepare = other.reversePrepare;
            copy.reverseOverlap = other.reverseOverlap;
            copy.reverseFill = other.reverseFill;
            copy.reverseReach = other.reverseReach;
            return copy;
        }

        /// <summary>How many of the experimental settings are on.</summary>
        internal int Experimental => (cutJunctions ? 1 : 0) + (unfoldMirrored ? 1 : 0) + (sewCut ? 1 : 0);
    }
}
