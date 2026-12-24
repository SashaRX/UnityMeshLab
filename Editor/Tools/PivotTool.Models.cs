// PivotTool.Models.cs — the reStruct tab: which of an object's models it works on. The tab changes one FBX at a time, and an
// object is often made of several (a car: its body, doors, wheels, each a model of its own). The models are offered in the
// window's Target fold (IUvToolModelPick): a click on one selects its object in the scene, which the tab then reads as it
// reads any selection. The selection is the only record of the choice, so the tree, the Scene view and the fold always name
// the same model. An object with one model needs no choice: that model is taken.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class PivotTool : IUvToolModelPick
    {
        /// <summary>
        /// An object with more parts than this lists no models (its walk would be felt at every change of the scene), nor one
        /// made of more models: that is a level or a group of props, and not one object to change.
        /// </summary>
        internal const int ObjectsLimit = 4000, ModelsLimit = 100;

        const string FindLabel = "Find in Open Scenes";

        // The object whose models Target lists, and the copies of models that stand in it (each file once).
        GameObject modelsRoot;
        readonly List<ModelInstances.Found> models = new List<ModelInstances.Found>();
        // The objects under it may have changed since they were walked through.
        bool modelsStale = true;
        // What a look for a copy came to, in the words of the line at the top of the tab, and the object selected then.
        string lookedLine;
        GameObject lookedFrom;

        GameObject IUvToolModelPick.ReadModels()
        {
            RestorePreferences();
            using (UiHoldMeter.Part("reading the model"))
            {
                if (stale) ReadTarget();
                else if (maybeStale) Recheck();
            }
            return modelsRoot;
        }

        string IUvToolModelPick.PickedModel => target?.fbxPath;

        string IUvToolModelPick.PickTooltip(string assetPath) => CopyOf(assetPath) != null
            ? "Click to work on this model: its object in the scene is selected."
            : "The object shows this file's meshes and holds no copy of the model itself. A click looks for one in the open scenes and selects it.";

        // After the event: the selection decides what stands below the fold in this very pass of the window.
        void IUvToolModelPick.PickModel(string assetPath) => Later(() =>
        {
            var copy = CopyOf(assetPath);
            if (copy != null) SelectCopy(copy);
            else LookForCopy(assetPath);
        });

        GameObject CopyOf(string assetPath)
        {
            foreach (var found in models)
                if (found.instance != null && string.Equals(found.path, assetPath, StringComparison.OrdinalIgnoreCase)) return found.instance;
            return null;
        }

        // The selection is what the tab reads: the model is picked by selecting its copy.
        void SelectCopy(GameObject copy)
        {
            lookedLine = null;
            Selection.activeGameObject = copy;
            EditorGUIUtility.PingObject(copy);
            MarkStale();
        }

        void LookForCopy(string assetPath)
        {
            if (UiJob.BusyReason is string busy) { LookedLine(busy); return; }
            string name = System.IO.Path.GetFileName(assetPath);
            GameObject copy = null;
            lookedLine = null;
            Run(new UiJob("reStruct")
                .InSlices($"Looking for a copy of {name} in the open scenes", () => ModelInstances.Looking(assetPath, found => copy = found))
                .Then((outcome, error) =>
                {
                    if (error != null) UvtLog.Error("[reStruct] " + error);
                    if (outcome != UiJobOutcome.Done) return;
                    if (copy != null) SelectCopy(copy);
                    else LookedLine($"No copy of '{name}' stands in the open scenes: drag it from the Project window into one.");
                }));
        }

        void LookedLine(string words)
        {
            lookedLine = words;
            lookedFrom = Selection.activeGameObject;
            Repaint();
        }

        // ── Reading ──

        /// <summary>
        /// The model to work on now: the one the selected object is a part of, else the only one that stands in it. Null with
        /// why, in the words of the empty tab. Reads the models that Target offers on the way.
        /// </summary>
        Transform FindInstance(GameObject selected, out GameObject model, out string fbxPath, out string why)
        {
            var instance = PivotMove.InstanceOf(selected, out model, out fbxPath, out why);
            ReadModelsOf(selected, instance != null ? instance.gameObject : null);
            if (instance != null) return instance;
            if (models.Count == 1) return PivotMove.InstanceOf(models[0].instance, out model, out fbxPath, out why);
            if (models.Count > 1) why = SeveralWords(modelsRoot.name, models.Count);
            return null;
        }

        internal static string SeveralWords(string name, int models)
            => $"'{name}' is made of {models} models, and this tab changes one FBX at a time.\nClick a Model row in Target above, or a part of the object in the Scene view";

        void ReadModelsOf(GameObject selected, GameObject instance)
        {
            var root = ModelInstances.RootFor(selected, instance, modelsRoot);
            if (root == modelsRoot && !modelsStale) return;
            modelsStale = false;
            bool listed = ModelInstances.Under(root, ObjectsLimit, ModelsLimit, models);
            // Too much to list: the object selected itself (a branch of a level's prefab), else the model alone, or nothing.
            if (!listed && root != selected && instance == null)
            {
                root = selected;
                listed = ModelInstances.Under(root, ObjectsLimit, ModelsLimit, models);
            }
            if (!listed)
            {
                root = instance;
                ModelInstances.Under(root, ObjectsLimit, ModelsLimit, models);
            }
            bool another = root != modelsRoot;
            modelsRoot = root;
            // The choice is in the fold: it opens when there is one to make. Read before the window draws, never in between.
            if (another && instance == null && models.Count > 1) UiFolds.Set(UiEditTarget.FoldKey, true);
        }

        // ── Drawing ──

        void DrawLooked()
        {
            // Said about the object that was selected then.
            if (lookedFrom != Selection.activeGameObject) lookedLine = null;
            if (lookedLine != null) UiStatus.Message(UiState.Warning, lookedLine);
        }

        void DrawEmpty()
        {
            if (models.Count > 1)
            {
                UiEmptyState.Draw("Choose a model", noTarget + ".");
                return;
            }
            // An FBX or a prefab picked in the Project window: its copy in the scene is a button away.
            string asset = Selection.activeObject != null && EditorUtility.IsPersistent(Selection.activeObject) ? AssetDatabase.GetAssetPath(Selection.activeObject) : null;
            bool looks = SidecarStore.IsFbxPath(asset) || asset != null && asset.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase);
            string hint = (noTarget != null ? noTarget + ".\n" : "") +
                "Click an FBX model in the Scene view or in the Hierarchy: the model itself, a prefab variant of it, or one that stands in another prefab.";
            if (UiEmptyState.Draw("No model selected", hint, looks ? FindLabel : null,
                    looks ? $"Looks for a copy of '{System.IO.Path.GetFileName(asset)}' in the open scenes and selects it." : null, UiJob.BusyReason))
                LookForCopy(asset);
        }
    }
}
