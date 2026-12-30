// UiEditTarget.cs — the levels of the selected object (EditTargetChain) as every tab shows them:
// a fold above the tab whose closed header is the chain on one line, and open, a row per level
// (the scene object, each variant, the base prefab, the model) with its icon, its kind, its name
// (a click pings it) and, on the level an operation will change, that operation's name. For a tab that works on one model
// file at a time (IUvToolModelPick) the Model rows are its choice: a click picks one, the picked one is on the band.
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static class UiEditTarget
    {
        internal const string FoldKey = "Hub.EditTarget";
        internal const string Title = "Target";

        static readonly UiStyle nameStyle = new UiStyle(() => new GUIStyle(EditorStyles.label) { clipping = TextClipping.Clip });
        static GUIStyle NameStyle => nameStyle.Value;

        static readonly UiStyle changedStyle = new UiStyle(() => new GUIStyle(EditorStyles.boldLabel) { clipping = TextClipping.Clip });
        static GUIStyle ChangedStyle => changedStyle.Value;

        /// <summary>
        /// The chain under its fold. <paramref name="changed"/>, when given, is the level the tab's
        /// operation <paramref name="operation"/> writes to: its row is bold and names the operation.
        /// <paramref name="pick"/>, when given, is the tab that works on one of the models: a click on a Model row picks
        /// it, the picked one stands on the selection's band. Nothing is drawn for an empty chain.
        /// </summary>
        internal static void Draw(EditTargetChain chain, EditTargetLink changed = null, string operation = null, IUvToolModelPick pick = null)
        {
            if (chain == null || chain.IsEmpty) return;
            if (!UiSection.Fold(FoldKey, Title, false, chain.Names)) return;
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                foreach (var link in chain.Links) Row(link, link == changed, operation, pick);
            }
        }

        /// <summary>
        /// The level <paramref name="operation"/> writes to, as a row by its button: "Writes to" and
        /// the level, a popup of the levels it may write to when there are several (the pick is kept
        /// per operation). A prefab that the edit saves at once stands in a warning under it. Returns the
        /// level it writes to now; null when the chain has none it can.
        /// </summary>
        internal static EditTargetLink Operation(EditTargetChain chain, EditOperation operation)
        {
            var choices = EditTargetChoice.Choices(operation, chain);
            var target = EditTargetChoice.Target(operation, chain);
            if (target == null)
            {
                UiStatus.Line(UiState.Skipped, $"{operation.Name}: nothing it can change is selected.");
                return null;
            }
            string tooltip = $"{operation.Name} writes to {Describe(target)}.\n{KindTooltip(target)}"
                + (SavesPrefab(target) ? "\nThe prefab is saved: Undo does not take it back, a copy of the file as it was does." : "");
            if (choices.Count == 1)
            {
                // Where a button writes, not what it did: a tick here would read as done before the press.
                UiStatus.Note($"{operation.Name} → {Describe(target)}", tooltip);
                UiLandmarks.MarkLast(operation.Name, tooltip);
                WarnSaved(target);
                return target;
            }
            var options = new string[choices.Count];
            for (int i = 0; i < choices.Count; i++) options[i] = Describe(choices[i]);
            int current = choices.IndexOf(target);
            // The guide names the popup by the operation: the whole label stands in no string of the code.
            int picked = UiFields.Popup(operation.Name + " to", tooltip, current, options, operation.Name);
            if (picked != current && picked >= 0 && picked < choices.Count)
            {
                EditTargetChoice.Keep(operation, EditTargetChoice.PickOf(choices, choices[picked]));
                target = choices[picked];
            }
            WarnSaved(target);
            return target;
        }

        // Said where the button is, not only in the popup's tooltip: Ctrl+Z after the press brings nothing back. After an edit
        // the way back stands under it.
        static void WarnSaved(EditTargetLink target)
        {
            if (!SavesPrefab(target)) return;
            UiStatus.Line(UiState.Warning, $"Changes {target.Name} at once. No Undo. The file as it was is kept.",
                "Every copy of the prefab changes. Choose Instance to change only the object in the scene, with Undo.\n\n" +
                "Before each save the prefab is copied to a folder of its own under Library/MeshLab/PrefabBackups; the newest 30 stay.");
            string backup = EditTargetWrite.BackupOf(target.AssetPath);
            if (backup == null) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Row("Show Backup", $"Opens the folder with {target.Name} as it was before the last change made here. " +
                        "README.txt in the folder says how to put it back.\n\n" + backup, UiTheme.RowWideButtonWidth,
                        blockedBy: System.IO.Directory.Exists(backup) ? null : "The backup's folder is gone"))
                    EditorUtility.RevealInFinder(System.IO.Path.Combine(backup, "README.txt"));
                UiStatus.Note($"{target.Name} before the last change");
            }
        }

        /// <summary>An edit at this level saves a prefab file, which Undo does not take back; one open in Prefab Mode is edited with Undo.</summary>
        internal static bool SavesPrefab(EditTargetLink target)
            => target != null && target.Level == EditLevel.Prefab && !target.OpenInPrefabMode;

        /// <summary>How an edit at this level can be taken back, the last sentence of its button's tooltip.</summary>
        internal static string UndoWords(EditTargetLink target) => SavesPrefab(target)
            ? $"Saves {target.Name}: every copy of it changes, and Ctrl+Z does not bring it back. The file as it was is kept (Show Backup)."
            : "One Undo step.";

        /// <summary>A level in a few words: "Instance (2 overrides)", "Variant Barrier_Red.prefab", "Model Barrier.fbx".</summary>
        internal static string Describe(EditTargetLink link)
        {
            if (link.Level == EditLevel.Instance)
                return !link.PrefabInstance ? "Scene object" : link.Overrides switch
                {
                    EditTargetLink.NotCounted or EditTargetLink.CountFailed or EditTargetLink.TooLarge or 0 => "Instance",
                    1 => "Instance (1 override)",
                    _ => $"Instance ({link.Overrides} overrides)",
                };
            return link.Kind + " " + link.Name;
        }

        static void Row(EditTargetLink link, bool changed, string operation, IUvToolModelPick pick)
        {
            bool model = pick != null && link.Level == EditLevel.Model;
            bool picked = model && IsPicked(link, pick);
            using (UiList.Row(picked, EditorWindow.focusedWindow is UvToolHub))
            {
                GUILayout.Label(Icon(link), GUILayout.Width(UiTheme.StateIconWidth), GUILayout.Height(EditorGUIUtility.singleLineHeight));
                GUILayout.Label(new GUIContent(link.Kind, KindTooltip(link)), EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                var name = new GUIContent(Name(link), Where(link) + "\n" + (model && !picked ? pick.PickTooltip(link.AssetPath) : "Click to ping it."));
                if (GUILayout.Button(name, changed ? ChangedStyle : NameStyle)) Clicked(link, model && !picked ? pick : null);
            }
            if (changed && !string.IsNullOrEmpty(operation))
                UiStatus.Line(UiState.Warning, $"{operation} changes this level.");
        }

        static bool IsPicked(EditTargetLink link, IUvToolModelPick pick)
            => string.Equals(link.AssetPath, pick.PickedModel, System.StringComparison.OrdinalIgnoreCase);

        // A model not worked on yet is picked; every other row is shown where it stands.
        static void Clicked(EditTargetLink link, IUvToolModelPick pick)
        {
            if (pick != null) pick.PickModel(link.AssetPath);
            else if (link.Root != null) EditorGUIUtility.PingObject(link.Root);
        }

        static string Where(EditTargetLink link) => link.AssetPath ?? ScenePath(link.Root);

        /// <summary>The row's name: the instance's name with its overrides, an asset's file name.</summary>
        internal static string Name(EditTargetLink link)
        {
            if (link.Level != EditLevel.Instance || !link.PrefabInstance) return link.Name;
            return link.Overrides switch
            {
                EditTargetLink.NotCounted or EditTargetLink.CountFailed or EditTargetLink.TooLarge or 0 => link.Name,
                1 => link.Name + "  (1 override)",
                _ => $"{link.Name}  ({link.Overrides} overrides)",
            };
        }

        static string KindTooltip(EditTargetLink link)
        {
            switch (link.Level)
            {
                case EditLevel.Instance:
                    if (!link.PrefabInstance) return "The object in its scene. It is no prefab instance: a change here is saved with the scene.";
                    return "The object in its scene. A change here is an override of this instance only: other instances and the prefab keep their values."
                        + (link.Overrides == EditTargetLink.TooLarge ? " Its overrides are not counted: on an instance this large counting them holds the editor." : "");
                case EditLevel.Prefab:
                    string open = link.OpenInPrefabMode ? " It is open in Prefab Mode: the stage saves it." : "";
                    return (link.Variant
                        ? "A prefab variant: a change here reaches every instance of this variant and the variants made from it."
                        : "The base prefab: a change here reaches every instance and every variant that does not override it.") + open;
                default:
                    return link.FromMeshes
                        ? "The model file the meshes come from (the prefab is no instance of it). A change here rewrites the FBX: every prefab and scene using its meshes takes it."
                        : "The model file (FBX). A change here rewrites the file: every prefab and scene using it takes it.";
            }
        }

        static GUIContent Icon(EditTargetLink link)
        {
            string icon;
            switch (link.Level)
            {
                case EditLevel.Instance: icon = link.PrefabInstance ? "Prefab Icon" : "GameObject Icon"; break;
                case EditLevel.Prefab: icon = link.Variant ? "PrefabVariant Icon" : "Prefab Icon"; break;
                default: icon = "PrefabModel Icon"; break;
            }
            var content = EditorGUIUtility.IconContent(icon);
            return content != null ? new GUIContent(content.image, link.Kind) : new GUIContent("", link.Kind);
        }

        static string ScenePath(GameObject go)
        {
            if (go == null) return "";
            var names = new System.Collections.Generic.List<string>();
            for (var t = go.transform; t != null; t = t.parent) names.Add(t.name);
            names.Reverse();
            string path = string.Join(Separator, names);
            return go.scene.IsValid() ? go.scene.name + ": " + path : path;
        }

        /// <summary>Between the names of a hierarchy path, as the Hierarchy window's search shows it.</summary>
        const string Separator = " / ";
    }
}
