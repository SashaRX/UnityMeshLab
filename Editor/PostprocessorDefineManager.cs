// PostprocessorDefineManager.cs — Sidecar UV2 Mode, and Mesh Lab's step in the import of the project's models that comes
// with it.
//
// The mode is a setting of the project (MeshLabProjectSettings, committed). The step is a class Unity finds in the compiled
// code (Uv2AssetPostprocessor): it is compiled only with the scripting define Symbol in the Player Settings, committed too,
// since Unity imports every model of a project again as such a class comes or goes. So a project without sidecars never has
// it, and Mesh Lab installed there leaves its models alone. The define is put there
// - as the mode is turned on in Project Settings, after a question that says what Unity does then (Switch);
// - as the editor starts in a project that had sidecars before the define existed (1.2.648 and older), or lost it: with the
//   mode on, or off with models whose sidecars keep their collision at the root, which holds whatever the mode.
// It is taken out as the mode is turned off, unless sidecars still keep collision at the root.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;

namespace SashaRX.MeshLab
{
    static class PostprocessorDefineManager
    {
        internal const string Symbol = "MESHLAB_SIDECAR_IMPORT";
        internal const string Title = "Sidecar UV2 Mode";

        // Kept for the user of this computer: this project's sidecars were looked through and none keeps collision at the
        // root. One that comes to do so later needs the mode on, and with it the define.
        const string LookedKey = "MeshLab.SidecarCollisionLooked";

        internal static bool IsEnabled()
        {
            return MeshLabProjectSettings.Instance.sidecarMode;
        }

        /// <summary>The setting alone; the define follows it in <see cref="Switch"/>, and at the next start of the editor.</summary>
        internal static void SetEnabled(bool enabled)
        {
            MeshLabProjectSettings.Instance.sidecarMode = enabled;
            MeshLabProjectSettings.Save();
        }

        // ── The step in the models' import ──

        /// <summary>Whether this code was compiled with the step: every model's import runs it.</summary>
        internal static bool InModelImport
        {
            get
            {
#if MESHLAB_SIDECAR_IMPORT
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary><paramref name="defines"/> with <paramref name="symbol"/> added at the end or taken out; the same list when nothing changes.</summary>
        internal static string[] With(string[] defines, string symbol, bool on)
        {
            if (defines.Contains(symbol) == on) return defines;
            return on ? defines.Append(symbol).ToArray() : defines.Where(define => define != symbol).ToArray();
        }

        // Every build target's list: with one left out, a switch of the platform would import every model again, without
        // what the sidecars hold.
        static List<NamedBuildTarget> Targets()
        {
            var targets = new HashSet<NamedBuildTarget> { NamedBuildTarget.Server };
            foreach (var group in Enum.GetValues(typeof(BuildTargetGroup)).Cast<BuildTargetGroup>())
            {
                if (group == BuildTargetGroup.Unknown) continue;
                try { targets.Add(NamedBuildTarget.FromBuildTargetGroup(group)); }
                catch (ArgumentException)
                {
                    // A platform Unity has dropped is still in the enum, and has no list.
                }
            }
            return targets.ToList();
        }

        /// <summary>Puts the define into the Player Settings, or takes it out; Unity compiles the scripts and imports the models next. False when it was so already.</summary>
        internal static bool SetInModelImport(bool on)
        {
            bool changed = false;
            foreach (var target in Targets())
            {
                PlayerSettings.GetScriptingDefineSymbols(target, out string[] defines);
                var wanted = With(defines, Symbol, on);
                if (ReferenceEquals(wanted, defines)) continue;
                PlayerSettings.SetScriptingDefineSymbols(target, wanted);
                changed = true;
            }
            return changed;
        }

        internal static string QuestionOn =>
            "Turn on Sidecar UV2 Mode?\n\n"
            + "Mesh Lab then puts the saved lightmap UVs back each time Unity imports a model, so it becomes a step of every model's import. "
            + "For that Unity compiles the scripts and imports every model of this project again, once. In a large project this takes a while.\n\n"
            + $"The scripting define {Symbol} goes into the Player Settings. Save the project and commit the ProjectSettings folder, so that the others get it too.";

        /// <summary><paramref name="modeOn"/>: the mode goes off with it; else it is off already, and only the step was left.</summary>
        internal static string QuestionOff(bool modeOn) =>
            (modeOn ? "Turn off Sidecar UV2 Mode?\n\nMesh Lab leaves the import of the models with it. " : "Take Mesh Lab out of the import of the models?\n\n")
            + "For that Unity compiles the scripts and imports every model of this project again, once. "
            + "In a large project this takes a while.\n\n"
            + (modeOn ? "A lightmap UV that is only in a sidecar is no longer on its model then. The sidecars stay: with the mode on again it is back." : "The sidecars stay.");

        internal static string StaysFor(int models) =>
            $"Sidecar UV2 Mode is off.\n\nMesh Lab stays a step of the models' import: the sidecars of {MeshValidation.Plural(models, "model", "models")} keep collision at the model's origin. "
            + "To end that, select the models and use Assets > Mesh Lab > Stop Moving Collision on Import (Sidecar), then take the step out in Project Settings > Mesh Lab > Saving.";

        /// <summary>Turns the mode on or off for the user, who is told first what Unity does then; nothing changes on Cancel.</summary>
        internal static void Switch(bool on, Action after = null)
        {
            bool enabled = IsEnabled();
            var models = new List<string>();
            int placed = InModelImport ? ModelsWithPlacedCollision(models) : 0;
            if (InModelImport && (on || placed > 0))
            {
                // The postprocessor stays compiled. Its version and Unity's model hash do not change.
                if (on == enabled)
                {
                    if (!on) UiDialogs.Ask(Title, StaysFor(placed), "OK");
                    return;
                }
                SwitchWithStep(on, placed, models, after);
                return;
            }
            string offLabel = enabled ? "Turn Off" : "Take Out";
            if ((on || InModelImport) && !UiDialogs.Ask(Title, on ? QuestionOn : QuestionOff(enabled),
                on ? "Turn On" : offLabel, "Cancel")) return;
            SetEnabled(on);
            SetInModelImport(on);
            after?.Invoke();
        }

        static void SwitchWithStep(bool on, int placed, List<string> models, Action after)
        {
            string verb = on ? "Turn On" : "Turn Off";
            string question = $"{verb} {Title}?\n\nMesh Lab stays in model import. Unity will reimport "
                + MeshValidation.Plural(models.Count, "FBX", "FBX files")
                + " with saved UVs. This ends any temporary UVs on those files. The sidecars stay.";
            if (!UiDialogs.Ask(Title, question, verb, "Cancel")) return;
            void Apply()
            {
                SetEnabled(on);
                if (on) SetInModelImport(true);
            }
            void Complete()
            {
                after?.Invoke();
                if (!on) UiDialogs.Ask(Title, StaysFor(placed), "OK");
            }
            if (models.Count == 0) { Apply(); Complete(); return; }
            // Start can decline a busy editor. A cancellation before the indivisible import step changes nothing.
            ModelReimport.Start(Title, models, null, outcome =>
            {
                if (outcome == UiJobOutcome.Done) Complete();
                else if (IsEnabled() == on) UvtLog.Warn("[Sidecar] Check the affected models and reimport them before baking.");
            }, path => { if (path == models[0]) Apply(); });
        }

        static int ModelsWithPlacedCollision(List<string> models = null) =>
            InspectSidecars(AssetDatabase.FindAssets("_uv2data t:Uv2DataAsset").Select(guid => AssetDatabase.GUIDToAssetPath(guid)), models);

        // Resolve the actual project path (including .FBX casing). A collision-only file never needs a UV refresh.
        internal static int InspectSidecars(IEnumerable<string> paths, List<string> models)
        {
            const string suffix = "_uv2data.asset";
            int placed = 0;
            foreach (string path in paths)
            {
                var data = AssetDatabase.LoadAssetAtPath<Uv2DataAsset>(path);
                if (data?.collisionAtRoot?.Count > 0) placed++;
                if (models == null || data?.entries == null || data.entries.Count == 0
                    || !path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                string fbx = path.Substring(0, path.Length - suffix.Length) + ".fbx";
                string actual = AssetDatabase.GUIDToAssetPath(AssetDatabase.AssetPathToGUID(fbx));
                if (!string.IsNullOrEmpty(actual) && AssetImporter.GetAtPath(actual) is ModelImporter) models.Add(actual);
            }
            return placed;
        }

        // A project whose sidecars worked before the define existed keeps them working.
        [InitializeOnLoadMethod]
        static void AfterReload()
        {
            if (InModelImport || AssetDatabase.IsAssetImportWorkerProcess() || !MeshLabProjectSettings.Exists) return;
            // The setting is read, and the define set, before the import that follows this reload goes far.
            if (IsEnabled()) Restore("Sidecar UV2 Mode is on");
            else UiLater.Run(LookForPlacedCollision);
        }

        static void LookForPlacedCollision()
        {
            if (EditorUserSettings.GetConfigValue(LookedKey) == "1") return;
            int placed = ModelsWithPlacedCollision();
            if (placed > 0) Restore($"the sidecars of {MeshValidation.Plural(placed, "model", "models")} keep collision at the model's origin");
            else EditorUserSettings.SetConfigValue(LookedKey, "1");
        }

        static void Restore(string why)
        {
            // There already: Unity has not compiled with it yet, or could not (an error in the Console).
            if (!SetInModelImport(true)) return;
            UvtLog.Warn($"[Sidecar] {why}, so Mesh Lab is put into the import of the models: the scripting define {Symbol} is added to the Player Settings. "
                + "Unity compiles the scripts and imports the models again, once. Save the project and commit the ProjectSettings folder.");
        }
    }
}
