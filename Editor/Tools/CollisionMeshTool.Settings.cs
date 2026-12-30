// CollisionMeshTool.Settings.cs — what the tab keeps of the user's choices, and their Undo.
//
// The settings (Convex Pieces' values, and whether a model is cut so) are the project's, kept in its editor
// preferences; the plan (a method per part, or One Surface with its values) is the model's, kept in its sidecar with the collision it made, and
// beside that under Library/ (CollisionMeshToolPlans) from the moment it is changed. Every change of either is one
// step of Unity's Undo, through a hidden object that holds it as text (CollisionMeshToolState).

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal sealed partial class CollisionMeshTool : IUvToolUndo
    {
        /// <summary>The settings as they are written down: plain fields, so what is kept stays readable whatever the generators' own structs become.</summary>
        [Serializable]
        sealed class KeptSettings
        {
            // Per Part or Convex Pieces; One Surface is the model's own (CollisionPlan.OneSurface).
            public int mode;
            public int convexPreset, convexEngine, openMeshes;
            public float convexConcavity;
            public int convexMaxHulls, convexResolution, convexMaxVertsPerHull, convexMaxRecursionDepth;
            public bool convexShrinkWrap;
            public int convexFillMode, convexMinEdgeLength;
            public bool convexFindBestPlane;
            public float convexVolumeError, convexMaxClosedGap;
            public bool convexGroupParts;
            public float convexPartGap, convexPartAngle;
            public bool convexPrepareElements;
            public float convexBoxFill, convexElementFit;
            public int convexElementResolution, convexElementTriangles;
            public bool convexSimpleShapes;
            public float convexShapeFit, convexProjectionThickness;
            // The models whose own collision meshes stay when One Surface or Convex Pieces makes collision, by path.
            public List<string> keepExistingOf = new List<string>();
        }

        [Serializable]
        sealed class KeptPreferences
        {
            // False in what was never saved: the tab then starts with its own defaults.
            public bool saved;
            public bool livePreview = true;
            public KeptSettings settings = new KeptSettings();
        }

        KeptSettings SettingsNow() => new KeptSettings
        {
            mode = (int)otherWay,
            convexPreset = convexPreset, convexEngine = (int)convexEngine, openMeshes = (int)openMeshes, convexConcavity = convexConcavity,
            convexMaxHulls = convexMaxHulls, convexResolution = convexResolution, convexMaxVertsPerHull = convexMaxVertsPerHull,
            convexMaxRecursionDepth = convexMaxRecursionDepth, convexShrinkWrap = convexShrinkWrap, convexFillMode = convexFillMode,
            convexMinEdgeLength = convexMinEdgeLength, convexFindBestPlane = convexFindBestPlane, convexVolumeError = convexVolumeError,
            convexMaxClosedGap = convexMaxClosedGap, convexGroupParts = convexGroupParts, convexPartGap = convexPartGap,
            convexPartAngle = convexPartAngle, convexPrepareElements = convexPrepareElements, convexBoxFill = convexBoxFill,
            convexElementFit = convexElementFit, convexElementResolution = convexElementResolution, convexElementTriangles = convexElementTriangles,
            convexSimpleShapes = convexSimpleShapes, convexShapeFit = convexShapeFit, convexProjectionThickness = convexProjectionThickness,
            keepExistingOf = new List<string>(keepExistingOf),
        };

        // Written by another version, or by hand: every value is held to what its control allows.
        void Take(KeptSettings from)
        {
            otherWay = MeshLabWindowPreferences.ValidEnum((CollisionMode)from.mode, CollisionMode.Parts);
            // Until 1.2.633 One Surface was the project's way, for every model opened after.
            if (otherWay == CollisionMode.Simplified) otherWay = CollisionMode.Parts;
            mode = otherWay;
            TakeSurface();
            convexPreset = Mathf.Clamp(from.convexPreset, 0, ConvexPresets.Length - 1);
            var usual = ConvexPresets[convexPreset]();
            convexEngine = MeshLabWindowPreferences.ValidEnum((CollisionMeshBuilder.ConvexEngine)from.convexEngine, usual.engine);
            openMeshes = MeshLabWindowPreferences.ValidEnum((CollisionMeshBuilder.OpenMeshes)from.openMeshes, usual.openMeshes);
            convexConcavity = MeshLabWindowPreferences.Clamp(from.convexConcavity, CollisionCoacd.MinConcavity, .5f, usual.concavity);
            convexMaxHulls = Mathf.Clamp(from.convexMaxHulls, 1, 64);
            convexResolution = Mathf.Clamp(from.convexResolution, 10000, 1000000);
            convexMaxVertsPerHull = Mathf.Clamp(from.convexMaxVertsPerHull, 8, CollisionMeshBuilder.MaxConvexVertices);
            convexMaxRecursionDepth = Mathf.Clamp(from.convexMaxRecursionDepth, 1, CollisionMeshBuilder.MaxConvexRecursionDepth);
            convexShrinkWrap = from.convexShrinkWrap;
            convexFillMode = Mathf.Clamp(from.convexFillMode, 0, FillModeNames.Length - 1);
            convexMinEdgeLength = Mathf.Clamp(from.convexMinEdgeLength, 1, 8);
            convexFindBestPlane = from.convexFindBestPlane;
            convexVolumeError = MeshLabWindowPreferences.Clamp(from.convexVolumeError, .1f, 100f, usual.minVolumePerHull);
            convexMaxClosedGap = MeshLabWindowPreferences.Clamp(from.convexMaxClosedGap, 0f, float.MaxValue, .2f);
            convexGroupParts = from.convexGroupParts;
            convexPartGap = MeshLabWindowPreferences.Clamp(from.convexPartGap, 0f, .1f, usual.partMergeDistance);
            convexPartAngle = MeshLabWindowPreferences.Clamp(from.convexPartAngle, 0f, 90f, usual.partMergeAngle);
            convexPrepareElements = from.convexPrepareElements;
            convexBoxFill = MeshLabWindowPreferences.Clamp(from.convexBoxFill, .5f, 1f, usual.boxFillThreshold);
            convexElementFit = MeshLabWindowPreferences.Clamp(from.convexElementFit, .0001f, .1f, usual.elementFitError);
            convexElementResolution = Mathf.Clamp(from.convexElementResolution, 16, 256);
            convexElementTriangles = Mathf.Clamp(from.convexElementTriangles, 12, 4096);
            convexSimpleShapes = from.convexSimpleShapes;
            convexShapeFit = MeshLabWindowPreferences.Clamp(from.convexShapeFit, .0001f, .1f, usual.shapeFitError);
            convexProjectionThickness = MeshLabWindowPreferences.Clamp(from.convexProjectionThickness, .01f, 1f, usual.projectionThicknessRatio);
            keepExistingOf.Clear();
            if (from.keepExistingOf != null) keepExistingOf.AddRange(from.keepExistingOf);
        }

        // How a model is made whose plan does not say One Surface: Per Part, or Convex Pieces.
        CollisionMode otherWay = CollisionMode.Parts;

        CollisionPlan.OneSurface SurfaceNow() => mode == CollisionMode.Simplified ? CollisionPlan.OneSurface.Of(SimplifiedSettings()) : new CollisionPlan.OneSurface();

        // The way of the shown model, from its plan: One Surface by its values, or the way of the others. Read from a file:
        // every value is held to what its control allows.
        void TakeSurface()
        {
            if (!CollisionPlan.IsSurface(plan))
            {
                if (mode == CollisionMode.Simplified) mode = otherWay;
                return;
            }
            var own = plan.surface;
            mode = CollisionMode.Simplified;
            simplifyTriangles = Mathf.Clamp(own.triangles, 16, 4096);
            simplifyMaxError = MeshLabWindowPreferences.Clamp(own.maxError, .0005f, .05f, CollisionSimplifier.BudgetMaxError);
            simplifyFeatureAngle = MeshLabWindowPreferences.Clamp(own.featureAngle, 5f, 90f, CollisionSimplifier.DefaultFeatureAngle);
            simplifyOpenMeshes = MeshLabWindowPreferences.ValidEnum(own.openMeshes, CollisionMeshBuilder.OpenMeshes.CloseHoles);
        }

        bool preferencesRead;

        // Once for the window: what is in it since is the user's, and later than what was written down.
        void ReadPreferences()
        {
            if (preferencesRead) return;
            preferencesRead = true;
            var kept = LoadPreferences<KeptPreferences>();
            if (!kept.saved || kept.settings == null) return;
            livePreview = kept.livePreview;
            KeepFilesOnly(kept.settings);
            Take(kept.settings);
        }

        void WritePreferences()
        {
            var settings = SettingsNow();
            KeepFilesOnly(settings);
            SavePreferences(new KeptPreferences { saved = true, livePreview = livePreview, settings = settings });
        }

        // A model in no FBX is known by its object in the scene, whose number is another object's in the next session:
        // its Keep Existing lasts as long as the window.
        static void KeepFilesOnly(KeptSettings settings) => settings.keepExistingOf?.RemoveAll(model => !SidecarStore.IsFbxPath(model));

        // ── Undo ──

        // One object for the settings and one for the plan of each model changed in this window: Unity's Undo gives an
        // object back as it was, so a step on one model's plan never brings back another's.
        CollisionMeshToolState settingsState;
        // What that object held when the tab last wrote or read it. The settings themselves are no measure of an Undo: a
        // slider in percent gives its value back a rounding off, and a value out of its range is held to it.
        string settingsSeen;
        readonly Dictionary<string, CollisionMeshToolState> planStates = new Dictionary<string, CollisionMeshToolState>(StringComparer.OrdinalIgnoreCase);

        static CollisionMeshToolState NewState(string json)
        {
            var state = ScriptableObject.CreateInstance<CollisionMeshToolState>();
            state.hideFlags = HideFlags.HideAndDontSave;
            state.json = json;
            return state;
        }

        // What the settings are before the user touches one: the first change needs it to go back to.
        void WatchSettings()
        {
            settingsSeen = JsonUtility.ToJson(SettingsNow());
            if (settingsState == null) settingsState = NewState(settingsSeen);
            else settingsState.json = settingsSeen;
        }

        /// <summary>
        /// The settings were changed by a control (or by <paramref name="edit"/>, made here): one step of Undo named
        /// <paramref name="what"/>, written down, and the result held against them. One Surface and its values go into the
        /// shown model's plan, the rest is the project's.
        /// </summary>
        internal void EditSettings(string what, Action edit = null)
        {
            if (settingsState == null) WatchSettings();
            edit?.Invoke();
            if (mode != CollisionMode.Simplified) otherWay = mode;
            var surface = SurfaceNow();
            if (!surface.Is(plan.surface ??= new CollisionPlan.OneSurface())) EditPlan(what, () => plan.surface = surface);
            string now = JsonUtility.ToJson(SettingsNow());
            if (now == settingsState.json) return;
            // The object still holds what the settings were: that is what an Undo gives back.
            Undo.RegisterCompleteObjectUndo(settingsState, what);
            settingsState.json = settingsSeen = now;
            WritePreferences();
            SettingsChanged();
        }

        void SettingsChanged()
        {
            ReadReplaced();
            LookAtResult();
            Repaint();
            SceneView.RepaintAll();
        }

        /// <summary>
        /// A change of the shown model's plan: one step of Undo named <paramref name="what"/>. The rows, the preview and
        /// the result follow it.
        /// </summary>
        internal void EditPlan(string what, Action edit)
        {
            CollisionPlan.Tidy(plan);
            string before = JsonUtility.ToJson(plan);
            edit();
            PlanChanged();
            string now = JsonUtility.ToJson(plan);
            if (now == before) return;
            string model = planModel ?? "";
            if (!planStates.TryGetValue(model, out var state) || state == null) planStates[model] = state = NewState(before);
            state.json = before;
            Undo.RegisterCompleteObjectUndo(state, what);
            state.json = now;
            PlanToKeep();
        }

        // A change of the plan from a control: made after the event that drew it, so what is drawn in one pass
        // is of one plan (a method with more settings would ask for controls the layout pass never saw).
        void Change(string what, Action edit) => Later(() => EditPlan(what, edit));

        /// <summary>
        /// Takes what an Undo or a Redo gave back: the settings, and the plan of each model it touched. False, and nothing
        /// changed, where the step was not the tab's.
        /// </summary>
        public bool TakeUndo()
        {
            bool took = false;
            if (settingsState != null && settingsState.json != settingsSeen)
            {
                settingsSeen = settingsState.json;
                var undone = JsonUtility.FromJson<KeptSettings>(settingsState.json);
                if (undone != null)
                {
                    took = true;
                    Take(undone);
                    WritePreferences();
                    SettingsChanged();
                }
            }
            foreach (var pair in planStates)
            {
                if (pair.Value == null) continue;
                bool shown = string.Equals(pair.Key, planModel ?? "", StringComparison.OrdinalIgnoreCase);
                if (!shown)
                {
                    if (!sessionPlans.TryGetValue(pair.Key, out var held) || JsonUtility.ToJson(held) == pair.Value.json) continue;
                    took = true;
                    sessionPlans[pair.Key] = held = JsonUtility.FromJson<CollisionPlan.Model>(pair.Value.json);
                    WritePlan(pair.Key, held);
                    continue;
                }
                if (JsonUtility.ToJson(plan) == pair.Value.json) continue;
                took = true;
                plan = JsonUtility.FromJson<CollisionPlan.Model>(pair.Value.json);
                TakeSurface();
                // A row for a piece that was never found stands and goes with the plan.
                partRowsStale = true;
                PlanChanged();
                PlanToKeep();
            }
            return took;
        }

        // The window closes: its steps go from the Undo list with it, since nothing would answer them.
        void ForgetUndo()
        {
            foreach (var state in planStates.Values) Forget(state);
            planStates.Clear();
            Forget(settingsState);
            settingsState = null;

            void Forget(CollisionMeshToolState state)
            {
                if (state == null) return;
                Undo.ClearUndo(state);
                UnityEngine.Object.DestroyImmediate(state);
            }
        }

        // ── The plan's file ──

        /// <summary>Seconds the plan stands unchanged before it is written: a slider dragged is one file, not a hundred.</summary>
        const double PlanKeepSeconds = .5;
        double planKeepAt;

        void PlanToKeep() => planKeepAt = EditorApplication.timeSinceStartup + PlanKeepSeconds;

        // Written now where a change waits: the tab is left, the window closes, another model is shown.
        void KeepPlan()
        {
            if (planKeepAt <= 0) return;
            planKeepAt = 0;
            WritePlan(planModel, plan);
        }

        // By the model's file: a model in no FBX has none, and its plan lasts as long as the window.
        static void WritePlan(string model, CollisionPlan.Model plan)
        {
            if (SidecarStore.IsFbxPath(model)) CollisionMeshToolPlans.Save(CollisionMeshToolPlans.PathOf(model), plan, SidecarStore.CollisionPlanOf(model));
        }

        void KeepPlanWhenDue()
        {
            if (planKeepAt > 0 && EditorApplication.timeSinceStartup >= planKeepAt) KeepPlan();
        }

        // The plan of a model as it was left: chosen since its collision was saved, else the one saved with it.
        static CollisionPlan.Model KeptPlan(string model)
        {
            if (!SidecarStore.IsFbxPath(model)) return new CollisionPlan.Model();
            var saved = SidecarStore.CollisionPlanOf(model);
            return CollisionMeshToolPlans.Load(CollisionMeshToolPlans.PathOf(model), saved) ?? saved ?? new CollisionPlan.Model();
        }
    }
}
