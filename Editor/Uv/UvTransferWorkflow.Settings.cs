// UvTransferWorkflow.Settings.cs — where the pipeline's settings are kept.
//
// With the model, when it has a sidecar: every save writes them there, and Prepare and the next person to open the
// model work with the same ones. Else per project, for the person at this computer (window preferences): what was set
// last on the tab is what it starts from. A model with settings of its own never changes the person's: they come back
// with the next model. A setting changed on the tab since is never put back by a mere reload of the same model.
using System;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    public partial class UvTransferWorkflow
    {
        const string PreferencesSection = "Uv2Transfer";

        // The model the settings were read for last.
        UnityEngine.Object settingsModel;
        // The settings in use came with the model. Changed on the tab since they were read or saved.
        bool settingsFromModel, settingsTouched;
        // What the person works with on a model without settings of its own; kept while a model's own are in use, and
        // while another tab is shown (its workflow reads another model's settings into the same context).
        UvTransferPipelineSettings ownSettings;
        bool ownSettingsRead, ownSettingsChanged, wasAway;
        // The settings were due while a sweep had the context for its own: read once it is over.
        bool settingsDue;

        // A run, or a sweep of the Diagnostics tab with settings of its own, reads the settings and the ticks as it goes.
        bool SettingsHeld => _pipelineInFlight || ctx != null && ctx.SettingsLent;

        // The settings are the shown tab's to keep: a workflow no window shows (Prepare, Diagnostics) starts from the defaults.
        internal virtual bool KeepsOwnSettings => false;

        internal UvTransferPipelineSettings CurrentSettings()
        {
            var settings = UvTransferPipelineSettings.Of(ctx);
            settings.analyze = stageRunAnalyzeUv0;
            settings.weld = stageRunWeldUv0;
            settings.symmetrySplit = !skipSymmetrySplitStep;
            settings.repack = stageRunRepack;
            settings.transfer = stageRunTransfer;
            settings.preOptimize = stageWeldRunMeshopt;
            settings.symmetryThreshold = (int)SymmetrySplitMode;
            settings.splitTargets = splitTargetsInSymmetryStep;
            settings.reversePrepare = reversePrepareSeed;
            settings.reverseOverlap = reversePreserveOverlap;
            settings.reverseFill = reverseFillAtlas;
            settings.reverseReach = reverseReach;
            return settings;
        }

        internal void UseSettings(UvTransferPipelineSettings settings)
        {
            if (settings == null) return;
            settings.ApplyTo(ctx);
            stageRunAnalyzeUv0 = settings.analyze;
            stageRunWeldUv0 = settings.weld;
            skipSymmetrySplitStep = !settings.symmetrySplit;
            stageRunRepack = settings.repack;
            stageRunTransfer = settings.transfer;
            stageWeldRunMeshopt = settings.preOptimize;
            UseThreshold(settings.symmetryThreshold);
            splitTargetsInSymmetryStep = settings.splitTargets;
            reversePrepareSeed = settings.reversePrepare;
            reversePreserveOverlap = settings.reverseOverlap;
            reverseFillAtlas = settings.reverseFill;
            reverseReach = settings.reverseReach;
        }

        void UseThreshold(int mode)
        {
            SymmetrySplitMode = Enum.IsDefined(typeof(SymmetrySplitShells.ThresholdMode), mode)
                ? (SymmetrySplitShells.ThresholdMode)mode : SymmetrySplitShells.ThresholdMode.LegacyFixed;
            SymmetrySplitShells.CurrentThresholdMode = SymmetrySplitMode;
        }

        /// <summary>
        /// Draws a part of the tab and notes whether a setting was changed by hand in it. Compared only on the events a
        /// person makes, never while laying out or repainting; settings that came with another model are no change.
        /// </summary>
        void WatchSettings(Action draw)
        {
            var type = Event.current.type;
            if (ctx == null || type == EventType.Layout || type == EventType.Repaint) { draw(); return; }
            var model = settingsModel;
            string before = CurrentSettings().Json();
            bool shared = ctx.LodsShareLod0Lightmap;
            int source = ctx.SourceLodIndex;
            // Drawing may end with GUIUtility.ExitGUI: what it changed is still noted.
            try { draw(); }
            finally
            {
                if (model == settingsModel)
                {
                    bool changed = before != CurrentSettings().Json();
                    settingsTouched |= changed || shared != ctx.LodsShareLod0Lightmap || source != ctx.SourceLodIndex;
                    ownSettingsChanged |= changed && !settingsFromModel;
                }
            }
        }

        // The settings the tab starts with: read now, or once the sweep that has them is over.
        void ReadSettings()
        {
            settingsDue = ctx.SettingsLent;
            if (settingsDue) return;
            ReadOwnSettings();
            TryLoadSettingsFromSidecar();
            wasAway = false;
        }

        void ReadDueSettings()
        {
            if (settingsDue && !ctx.SettingsLent && Event.current.type == EventType.Layout) ReadSettings();
        }

        // The person's settings of the last session, once: the tab has a context only when it is shown.
        void ReadOwnSettings()
        {
            if (ownSettingsRead || !KeepsOwnSettings) return;
            ownSettingsRead = true;
            UseSettings(UvTransferPipelineSettings.Read(EditorPrefs.GetString(MeshLabWindowPreferences.Key(PreferencesSection), "")));
        }

        internal void SaveOwnSettings()
        {
            if (!KeepsOwnSettings || !ownSettingsChanged || ctx == null) return;
            MeshLabWindowPreferences.Save(PreferencesSection, settingsFromModel ? ownSettings : CurrentSettings());
            ownSettingsChanged = false;
        }

        // The tab is left: what the person works with is kept, on disk when it changed and here until the tab is back.
        void LeaveOwnSettings()
        {
            // What the context holds are the sweep's, or what it put back: the person's were kept when the tab was left before.
            if (!KeepsOwnSettings || ctx == null || settingsDue) return;
            SaveOwnSettings();
            if (!settingsFromModel) ownSettings = CurrentSettings();
            wasAway = true;
        }

        void TryLoadSettingsFromSidecar()
        {
            if (ctx.SettingsLent) { settingsDue = true; return; }
            UnityEngine.Object model = ctx.LodGroup;
            if (!model) model = ctx.StandaloneRoot;
            if (!model && ctx.MeshEntries.Count > 0) model = ctx.MeshEntries[0].renderer;
            if (model != settingsModel)
            {
                settingsModel = model;
                // What the lines on the tab say of the last run and save was of the other model.
                ForgetRunProblems();
                settingsTouched = false;
                // Whose lightmap the LODs use changes the transferred UV2 and is each model's own: never inherited.
                ctx.LodsShareLod0Lightmap = false;
                if (settingsFromModel || wasAway) UseSettings(ownSettings);
                settingsFromModel = false;
            }
            // The same model read again: what was changed on the tab meanwhile stays, the sidecar has the older one.
            else if (settingsTouched) return;
            var s = SidecarStore.LoadSettings(selectedSidecarPath);
            if (s == null) return;
            if (!settingsFromModel) ownSettings = CurrentSettings();
            settingsFromModel = true;
            // A sidecar saved before every setting was kept holds only the few below.
            UseSettings(UvTransferPipelineSettings.Read(s.pipeline));
            ctx.AtlasResolution = SanitizeAtlasResolution(s.atlasResolution);
            ctx.ShellPaddingPx = SanitizePadding(s.shellPaddingPx);
            ctx.BorderPaddingPx = SanitizePadding(s.borderPaddingPx);
            ctx.RepackPerMesh = s.repackPerMesh;
            ctx.LodsShareLod0Lightmap = s.lodsShareLod0Lightmap;
            UseThreshold(s.symmetrySplitThresholdMode);
            ctx.SourceLodIndex = Mathf.Clamp(s.sourceLodIndex, 0, Mathf.Max(0, ctx.LodCount - 1));
            ctx.PipeSettings.saveNewMeshAssets = s.saveNewMeshAssets;
            if (IsSafeAssetFolderPath(s.savePath)) ctx.PipeSettings.savePath = s.savePath;
        }

        void SaveSettingsToSidecar()
        {
            settingsTouched = false;
            if (string.IsNullOrEmpty(selectedSidecarPath)) return;
            var settings = CurrentSettings();
            SidecarStore.SaveSettings(selectedSidecarPath, s =>
            {
                s.pipeline = settings.Json();
                s.atlasResolution = ctx.AtlasResolution;
                s.shellPaddingPx = ctx.ShellPaddingPx;
                s.borderPaddingPx = ctx.BorderPaddingPx;
                s.repackPerMesh = ctx.RepackPerMesh;
                s.lodsShareLod0Lightmap = ctx.LodsShareLod0Lightmap;
                s.symmetrySplitThresholdMode = (int)SymmetrySplitMode;
                s.sourceLodIndex = ctx.SourceLodIndex;
                s.saveNewMeshAssets = ctx.PipeSettings.saveNewMeshAssets;
                s.savePath = ctx.PipeSettings.savePath;
            });
            if (settingsFromModel) return;
            // From here on they are the model's; the person goes on with the same ones on the next model.
            SaveOwnSettings();
            ownSettings = settings;
            settingsFromModel = true;
        }

        /// <summary>Where the settings on the tab are kept, for the line at the end of Fine-tuning.</summary>
        internal static string SettingsPlaceWords(bool fromModel, string sidecarName) => fromModel
            ? "These settings are this model's: read from " + sidecarName + ", and saved there with the next save."
            : sidecarName != null ? "Saved with this model at the next save, in " + sidecarName + "."
            : "Kept for you on this computer, for every model of this project that has no settings of its own.";

        // The UI exposes atlas resolution as a free IntField, so the ceiling is
        // only here to keep a forged sidecar (or a typo) from turning into an
        // absurd xatlas allocation. It is deliberately far above the 4096 the
        // presets offer so manually typed values are never silently reduced.
        internal static int SanitizeAtlasResolution(int resolution) => Mathf.Clamp(resolution, 64, 16384);

        internal static int SanitizePadding(int padding) => Mathf.Clamp(padding, 0, 16);

        internal static bool IsSafeAssetFolderPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string normalized = path.Replace('\\', '/').TrimEnd('/');
            if (normalized != "Assets" && !normalized.StartsWith("Assets/", StringComparison.Ordinal))
                return false;

            var segments = normalized.Split('/');
            foreach (string segment in segments)
                if (segment.Length == 0 || segment == "." || segment == "..") return false;
            return true;
        }
    }
}
