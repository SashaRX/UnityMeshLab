// VertexColorBakingTool.Layers.cs — the Baking tab's Vertices ▸ Colours: a stack of vertex colour layers
// (Editor/VertexPaint) edited in the sidebar, shown live on the model, applied to the meshes with Undo and
// saved to the FBX. A solid colour is the stack of one solid layer, the stack it starts with; a variant is a
// stack of its own, and a colour variant one of a single solid layer, its colour edited in the list. What the stack
// paints is checked, the meshes read and the colours put on the model in the editor ticks after a change, a few ms a
// tick (a level's root holds thousands of meshes), never in a frame of the window; the stack is worked out on a
// worker after each edit, an older run cancelled between two layers. The model keeps its look until the stack is
// changed; the stack and the variants are kept per model between sessions (VertexColorStackStore), and with them the
// colours the meshes had before the stack was written into them (VertexColorsBefore): read again after an Apply, a save
// or a restart, a mesh that holds the stack's result gives those, so the stack is never laid over its own result.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal sealed partial class VertexColorBakingTool
    {
        // ── The stack and what is being edited ──
        VertexColorStack layerStack = DefaultLayerStack();
        // The stack as it was last taken over: a fold opened or a layer chosen counts as a change to the editor, not here.
        string layerStackText;
        int selectedLayer;
        // While a variant is open in the editor layerStack is that variant's own stack, and the model's waits here.
        VertexColorStack modelStack;
        bool modelStackInUse;
        int editedVariant = -1;
        // The stack was changed or shown for this model: it stands for the model now, in the preview and in a save. Until
        // then the model keeps its look, and a save has nothing of the stack.
        bool layerInUse;
        readonly Dictionary<VertexColorRamp, Gradient> rampGradients = new Dictionary<VertexColorRamp, Gradient>();

        // ── The model read for the stack, and its colours ──
        List<MeshEntry> layerTargets = new List<MeshEntry>();
        VertexPaintModel layerModel;
        long? layerModelKey;
        Color[][] layerColors;
        // The stack's colours are worked out for the stack as last edited.
        Task<Color[][]> layerTask;
        // What the stack does to the colours the meshes already have, in words: of the run in flight (its worker writes it),
        // and of the colours taken from the last one; null when they have none or keep them.
        string[] layerTaskChange;
        string layerChange;
        CancellationTokenSource layerCancel;
        List<MeshEntry> layerTaskTargets;
        bool layerDirty, layerFailed;
        // The check of what the stack paints or the read of its meshes in flight, a step at a time; a check asked for
        // (a change told, or the last one old enough); when the next check without a change is due.
        IEnumerator<bool> layerRead;
        bool layerCheckDue;
        double layerCheckAfter;

        // How often what the stack paints is checked while nothing tells of a change:
        // at least four times the last check's length apart. Reads/uploads share the preview scheduler.
        const double LayerRecheckSeconds = 1.0;

        // ── On the model ──
        bool layerPreviewOn = true;
        // Apply took the preview off, to show the meshes under their own materials: the next edit brings it back.
        bool layerPreviewAfterEdit;
        // The colours worked out, by the mesh they are for: a mesh several objects show takes the first one's, as Apply writes.
        readonly Dictionary<Mesh, Color[]> layerColorsByMesh = new Dictionary<Mesh, Color[]>();
        Color[][] layerColorsMapped;
        // Meshes Apply wrote the stack into, at their revision then: what Overwrite FBX saves.
        readonly Dictionary<Mesh, int> appliedLayerMeshes = new Dictionary<Mesh, int>();

        // ── The stack written into the meshes, and what they had before ──
        VertexColorsBefore layerBefore = new VertexColorsBefore();
        // The model's kept record while it is read on a worker; null once layerBefore is it.
        VertexColorStackStore.ColoursAhead layerBeforeRead;
        bool layerBeforeUnkept;
        // The scene's meshes it holds, each with the object showing it, until that one is seen saved in its scene: from then on
        // it has a name that lasts (NameLayerBefore).
        readonly HashSet<(Mesh mesh, Renderer shownBy)> layerBeforeUnnamed = new HashSet<(Mesh, Renderer)>();
        // Of the model as read: the meshes that hold what the stack wrote, the ones that hold neither that nor what was
        // there before it, and whether the last write stands on any (an Undo, an import takes it off).
        int layerResultMeshes, layerChangedMeshes;
        bool layerLastStands;
        // The colours each target carries as read, which are not the ones the stack starts from where they are its result.
        List<Color[]> layerCarried = new List<Color[]>();

        // One solid colour over the model: what a solid fill is, and the start of any stack.
        static VertexColorStack DefaultLayerStack() => VertexColorStack.Solid(Color.white);

        // The layer of a stack of one solid layer, whose colour the variant list edits in place; null otherwise.
        static VertexColorLayer SolidLayerOf(VertexColorStack stack)
            => stack?.layers != null && stack.layers.Count == 1 && stack.layers[0] != null &&
               stack.layers[0].source == VertexColorSourceKind.Solid ? stack.layers[0] : null;

        /// <summary>The stack is the one every model starts with, by what it holds.</summary>
        internal static bool IsStartStack(VertexColorStack stack) => stack != null && JsonUtility.ToJson(stack) == JsonUtility.ToJson(DefaultLayerStack());

        /// <summary>
        /// The start on a model that has colours: laid over them, white and multiplied, so that nothing of them (a baked
        /// occlusion) goes until a layer is made to change it.
        /// </summary>
        internal static void StartOverExisting(VertexColorStack stack)
        {
            stack.startFromExisting = true;
            stack.layers[0].blend = VertexColorBlend.Multiply;
        }

        // ── Drawing ──

        void DrawLayers()
        {
            // What the stack paints is checked in the ticks after the frame, never in it.
            if (Event.current.type == EventType.Layout)
            {
                AskLayerCheck(false);
                FollowLayerStack();
            }
            string variant = VariantOpen;
            UiSection.Draw(variant == null ? "Stack" : "Stack: " + variant, DrawStackSection,
                "The layers that make the vertex colours, the top one over the others. " + StackHasNoUndo, "VertexColors.Stack");
            UiSection.Gap();
            var layer = SelectedLayer;
            if (layer != null)
            {
                UiSection.Draw("Layer: " + layer.name, () => DrawLayerSettings(layer), "What the layer chosen in the stack does.", "VertexColors.Layer");
                UiSection.Gap();
            }
            UiSection.Draw("Result", DrawLayerResult, "The colours the stack comes to: see them on the model, try them in the meshes, then save them with Overwrite FBX.", "VertexColors.LayerResult");
            UiSection.Gap();
            UiSection.Draw("Variants", DrawLayerVariants, "The same model in other colours, each saved as an FBX file of its own.", "VertexColors.Variants");
            DrawVariantOffer();
        }

        // ── Variants: each a stack of its own, saved as an FBX of its own ──

        readonly List<VariantExportPipeline.Variant> layerVariants = new List<VariantExportPipeline.Variant>();

        const string StackHasNoUndo = "Undo (Ctrl+Z) does not take back a change made here.";
        const string RemovedForGood = "Undo (Ctrl+Z) does not bring it back.";

        // The name of the variant open in the stack; null: the model's own stack is there.
        string VariantOpen => editedVariant >= 0 && editedVariant < layerVariants.Count ? layerVariants[editedVariant].suffix ?? "" : null;

        void DrawLayerVariants()
        {
            int? remove = null, open = null;
            EditorGUI.BeginChangeCheck();
            for (int i = 0; i < layerVariants.Count; i++)
            {
                var v = layerVariants[i];
                using (UiList.Row())
                {
                    v.suffix = EditorGUILayout.TextField(v.suffix, GUILayout.Width(UiFields.FieldWidth));
                    Hint("The variant's name: its files are called by the model's name and this one, as in Crate_Red. Letters, digits and underscore.");
                    var solid = SolidLayerOf(v.stack);
                    if (solid != null)
                    {
                        EditorGUI.BeginChangeCheck();
                        solid.color = EditorGUILayout.ColorField(new GUIContent("", "The variant's colour: a stack of this one solid layer."),
                            solid.color, true, true, false, GUILayout.Width(UiTheme.RowWideButtonWidth));
                        // The variant open in the editor shows its new colour on the model too.
                        if (EditorGUI.EndChangeCheck() && i == editedVariant) StackChanged();
                        v.color = solid.color;
                    }
                    else
                    {
                        int count = v.stack?.layers?.Count ?? 0;
                        GUILayout.Label(count == 1 ? "1 layer" : $"{count} layers", EditorStyles.miniLabel);
                    }
                    GUILayout.FlexibleSpace();
                    if (UiActions.Row(i == editedVariant ? "Close" : "Edit", i == editedVariant
                                ? "Back to the model's own stack. The variant keeps its changes."
                                : "Open this variant in the stack above: what you change there is changed in the variant. The model's own stack is kept and comes back with Close.",
                            UiTheme.RowWideButtonWidth)) open = i == editedVariant ? -1 : i;
                    if (UiActions.Row("−", "Remove this variant. The files it was saved into stay. " + RemovedForGood, UiTheme.RowIconButtonWidth, UiRole.Danger)) remove = i;
                }
                layerVariants[i] = v;
            }
            if (EditorGUI.EndChangeCheck()) stackUnkept = true;
            if (open.HasValue) OpenVariant(open.Value);
            if (remove.HasValue) RemoveVariant(remove.Value);

            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Add Stack as Variant", "Keep a copy of the stack above as a variant: its own FBX on export."))
                    AddVariant(layerStack.Clone(), SolidLayerOf(layerStack)?.color ?? Color.white);
                if (UiActions.Button("Add Colour Variant", "A variant of one solid colour over the model: pick its colour in the list."))
                {
                    var color = layerVariants.Count > 0 ? layerVariants[layerVariants.Count - 1].color : Color.white;
                    AddVariant(VertexColorStack.Solid(color), color);
                }
            }

            if (layerVariants.Count == 0)
            {
                UiStatus.Note("No variants yet. Add the stack as one, change it and add it again, or add plain colours: each is saved as an FBX of its own.");
                DrawOutcome(variantOutcome);
                return;
            }
            string source = VariantSource(out string noSource);
            string wrong = VariantProblem(layerVariants);
            if (source != null && wrong == null)
                UiStatus.Note("Writes " + string.Join(", ", layerVariants.Select(v => VariantFileWords(source, v.suffix))) +
                    " beside the model's FBX, and for a prefab in the scene a Prefab Variant showing each. The model's own FBX does not change.");
            if (UiActions.Primary("Export Variants", "Work out each variant's colours and write it as an FBX file beside the model's. Asks before it replaces a file; Undo does not bring the old one back.",
                    wrong ?? noSource ?? UiJob.BusyReason))
                Later(() => ExecuteBakeAndExportVariants(layerVariants));
            if (wrong != null) UiStatus.Line(UiState.Error, wrong);
            else if (noSource != null) UiStatus.Line(UiState.Warning, noSource);
            DrawOutcome(variantOutcome);
        }

        void AddVariant(VertexColorStack stack, Color color)
        {
            layerVariants.Add(new VariantExportPipeline.Variant { suffix = FreeSuffix(layerVariants), stack = stack, color = color });
            stackUnkept = true;
        }

        // A tooltip on a control drawn without a label.
        static void Hint(string tooltip) => GUI.Label(GUILayoutUtility.GetLastRect(), new GUIContent("", tooltip));

        // The FBX files the meshes to paint come from, read with them (LayerCheckSteps); Hierarchy Mode may list several.
        List<string> layerFbxPaths = new List<string>();

        // The FBX the variants are made from; null with the reason when there is none, or more than one.
        string VariantSource(out string problem)
        {
            if (!hierarchyMode) return VariantSource(new[] { ctx?.SourceFbxPath }, out problem);
            if (layerModelKey.HasValue) return VariantSource(layerFbxPaths, out problem);
            problem = "Wait for the meshes to be read.";
            return null;
        }

        internal static string VariantSource(IReadOnlyCollection<string> fbxPaths, out string problem)
        {
            var files = fbxPaths.Where(SidecarStore.IsFbxPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            problem = files.Count == 0 ? "A variant is made from the model's FBX file, and these meshes come from none."
                : files.Count > 1 ? $"A variant is made from one FBX file, and the ticked meshes come from {files.Count}: tick the meshes of one model." : null;
            return problem == null ? files[0] : null;
        }

        /// <summary>The first name "Variant1", "Variant2"… no variant has.</summary>
        internal static string FreeSuffix(IReadOnlyList<VariantExportPipeline.Variant> variants)
        {
            var taken = new HashSet<string>(variants.Select(v => v.suffix), StringComparer.OrdinalIgnoreCase);
            int number = 1;
            while (taken.Contains("Variant" + number)) number++;
            return "Variant" + number;
        }

        /// <summary>What is wrong with the variants' names, in words for the list; null when each can be a file.</summary>
        internal static string VariantProblem(IReadOnlyList<VariantExportPipeline.Variant> variants)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in variants)
            {
                if (string.IsNullOrEmpty(v.suffix)) return "A variant has no name: its file is named by it.";
                if (!VariantExportPipeline.ValidateSuffix(v.suffix, out _))
                    return $"'{v.suffix}' cannot be a file's name here: use letters, digits and underscore.";
                if (!seen.Add(v.suffix)) return $"Two variants are called '{v.suffix}': give each its own name.";
            }
            return null;
        }

        // The files there are looked for about once a second while the list is drawn, not every event, and so is the prefab
        // the variants are made from.
        readonly Dictionary<string, bool> variantFiles = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        double variantFilesUntil;
        string variantPrefabPath;

        string VariantFileWords(string sourceFbxPath, string suffix)
        {
            if (EditorApplication.timeSinceStartup > variantFilesUntil)
            {
                variantFiles.Clear();
                variantFilesUntil = EditorApplication.timeSinceStartup + LayerRecheckSeconds;
                var prefab = ResolveSourcePrefab();
                variantPrefabPath = prefab != null ? AssetDatabase.GetAssetPath(prefab) : null;
            }
            return VariantFileWords(sourceFbxPath, variantPrefabPath, suffix, path =>
            {
                if (!variantFiles.TryGetValue(path, out bool there)) variantFiles[path] = there = System.IO.File.Exists(path);
                return there;
            });
        }

        /// <summary>A variant's file and, in brackets, what of it is there already and would be replaced.</summary>
        internal static string VariantFileWords(string sourceFbxPath, string sourcePrefabPath, string suffix, Func<string, bool> exists)
        {
            string fbx = VariantExportPipeline.OutputFbxPath(sourceFbxPath, suffix);
            string prefab = VariantExportPipeline.OutputPrefabPath(sourcePrefabPath, suffix);
            string replaced = exists(fbx) ? "the file there" : null;
            if (prefab != null && exists(prefab)) replaced = (replaced == null ? "" : replaced + " and ") + System.IO.Path.GetFileName(prefab);
            return System.IO.Path.GetFileName(fbx) + (replaced == null ? "" : $" (replaces {replaced})");
        }

        // A variant's own stack in the editor, or with -1 the model's again, on the model or not as it was before.
        void OpenVariant(int index)
        {
            if (index >= layerVariants.Count) index = -1;
            if (index == editedVariant) return;
            if (editedVariant < 0) { modelStack = layerStack; modelStackInUse = layerInUse; }
            editedVariant = Mathf.Max(-1, index);
            EditStack(editedVariant >= 0 ? layerVariants[editedVariant].stack : modelStack);
            layerInUse = editedVariant >= 0 || modelStackInUse;
            if (editedVariant < 0) modelStack = null;
            layerPreviewOn = true;
            applyOutcome = null;
            RequestLayers();
        }

        void RemoveVariant(int index)
        {
            if (index == editedVariant) OpenVariant(-1);
            else if (index < editedVariant) editedVariant--;
            layerVariants.RemoveAt(index);
            stackUnkept = true;
        }

        // ── The stack kept with its model ──

        // The object the stack in the editor was made for and the name it is kept under; no name: only in the window.
        GameObject stackOwner;
        string stackKey;
        bool stackRead, stackUnkept;
        // An edited stack with no name to be kept under: a scene that was never saved. It is only in the window.
        bool stackOnlyHere;
        // Tests keep their files elsewhere.
        internal string layerStackFolder;
        string StackFolder => layerStackFolder ?? VertexColorStackStore.Folder;

        // Another model: its own stack takes the place of the one in the editor, which is kept first. An edit is kept once
        // no control is held, so a drag of a slider writes one file.
        void FollowLayerStack()
        {
            // What Apply writes meanwhile is kept with the stack it was pressed for, at its end.
            if (MeshRunInFlight) return;
            var owner = SelectedObject();
            if (!stackRead || owner != stackOwner) Later(TakeLayerStack);
            else if (stackUnkept && GUIUtility.hotControl == 0) KeepLayerStack();
        }

        void TakeLayerStack()
        {
            // Asked for before Apply was pressed: the next draw after it asks again.
            if (MeshRunInFlight) return;
            var owner = SelectedObject();
            if (stackRead && owner == stackOwner) return;
            LeaveLayerStack();
            string key = VertexColorStackStore.KeyOf(owner, hierarchyMode ? null : ctx?.SourceFbxPath);
            bool sameModel = stackRead && key != null && key == stackKey;
            stackRead = true;
            stackOwner = owner;
            // Another object of the same model: what is in the editor is its stack already.
            if (sameModel) return;
            stackKey = key;
            var kept = VertexColorStackStore.Load(StackFolder, key);
            // They are of the stack kept: without it the colours there now are the start.
            layerBefore = new VertexColorsBefore();
            layerBeforeRead = kept != null ? VertexColorStackStore.LoadColoursAhead(StackFolder, key) : null;
            layerBeforeUnkept = false;
            layerBeforeUnnamed.Clear();
            stackOnlyHere = false;
            editedVariant = -1;
            modelStack = null;
            EditStack(kept?.stack ?? DefaultLayerStack());
            layerVariants.Clear();
            if (kept != null)
                foreach (var v in kept.variants)
                    layerVariants.Add(new VariantExportPipeline.Variant { suffix = v.suffix, color = v.color, stack = v.stack });
            layerInUse = false;
            layerPreviewOn = true;
            layerPreviewAfterEdit = false;
            applyOutcome = variantOutcome = null;
            variantFilesUntil = 0;
            ReadLayersAgain();
            Repaint();
        }

        // The meshes are read for the stack only once it is in: it says what they start from.
        bool LayerBeforeComing => layerBeforeRead != null && !layerBeforeRead.Ended;

        // The colours the meshes had before the stack was written into them. Whoever asks before the read is over waits for it.
        VertexColorsBefore LayerBefore
        {
            get
            {
                var read = layerBeforeRead;
                layerBeforeRead = null;
                if (read != null) layerBefore = read.Colours;
                return layerBefore;
            }
        }

        // The model or the tab is left, or the window closes: the scene may have been saved since the last check.
        void LeaveLayerStack()
        {
            foreach (var (mesh, shownBy) in layerBeforeUnnamed) NameLayerBefore(mesh, shownBy);
            KeepLayerStack();
        }

        void KeepLayerStack()
        {
            if (!stackUnkept) return;
            stackUnkept = false;
            // By the object alone: the window may already hold another model's FBX.
            stackKey ??= VertexColorStackStore.KeyOf(stackOwner, null);
            stackOnlyHere = stackKey == null;
            if (stackOnlyHere) return;
            VertexColorStackStore.Save(StackFolder, stackKey, new VertexColorKeptStack
            {
                model = stackOwner != null ? stackOwner.name : "",
                stack = modelStack ?? layerStack,
                variants = layerVariants.Select(v => new VertexColorKeptVariant { suffix = v.suffix ?? "", color = v.color, stack = v.stack }).ToList(),
            });
            if (!layerBeforeUnkept) return;
            layerBeforeUnkept = false;
            VertexColorStackStore.SaveColoursLater(StackFolder, stackKey, LayerBefore, IsLastingKey);
        }

        // The stack was written into meshes: it is kept with the colours they had, where the model has a name to keep them by.
        void KeepLayerBefore()
        {
            layerBeforeUnkept = true;
            stackKey ??= VertexColorStackStore.KeyOf(stackOwner, null);
            if (stackKey == null) return;
            stackUnkept = true;
            KeepLayerStack();
        }

        const string SessionKey = "id:";

        // What a mesh is known by in the record of the colours before: a mesh of a file by its place in it; one of the scene
        // by itself while Unity runs, and by the object showing it, which a saved scene names again.
        static List<string> ColourKeys(Mesh mesh, Renderer renderer)
        {
            if (EditorUtility.IsPersistent(mesh) && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long id))
                return new List<string> { guid + ":" + id };
            var keys = new List<string> { SessionKey + mesh.SessionId() };
            var shownBy = GlobalObjectId.GetGlobalObjectIdSlow(renderer);
            if (shownBy.identifierType != 0 && !shownBy.assetGUID.Empty()) keys.Add("in:" + shownBy);
            return keys;
        }

        // The same for a mesh of an entry, then for the entry's other meshes: a copy a transfer, a weld or an edit made of a
        // mesh that holds the stack's result carries that result, and has no record of its own.
        IEnumerable<string> ColourKeysOf(MeshEntry e, Mesh mesh) =>
            MeshesOf(e).Prepend(mesh).Append(e.sceneEditMesh).Where(of => of != null).Distinct().SelectMany(of => ColourKeys(of, e.renderer));

        static bool IsLastingKey(string key) => !key.StartsWith(SessionKey, StringComparison.Ordinal);

        void EditStack(VertexColorStack stack)
        {
            layerStack = stack;
            layerStackText = JsonUtility.ToJson(stack);
            selectedLayer = stack.layers.Count - 1;
            rampGradients.Clear();
        }

        // A change in its boxes: it stands for the model from here on, where it is another stack than before.
        void StackChanged()
        {
            string now = JsonUtility.ToJson(layerStack);
            if (now == layerStackText) return;
            layerStackText = now;
            stackUnkept = true;
            layerInUse = true;
            if (layerPreviewAfterEdit) { layerPreviewAfterEdit = false; layerPreviewOn = true; }
            applyOutcome = null;
            RequestLayers();
        }

        VertexColorLayer SelectedLayer =>
            selectedLayer >= 0 && selectedLayer < layerStack.layers.Count ? layerStack.layers[selectedLayer] : null;

        void DrawStackSection()
        {
            if (editedVariant >= 0)
            {
                UiStatus.Line(UiState.Warning, "This is the variant's own stack. While it is open, Apply and Overwrite FBX put its colours into the model itself.",
                    "Export Variants, under Variants, writes each variant into an FBX file of its own and leaves the model's file as it is.");
                if (UiActions.Button("Back to the Model's Stack", "Close the variant. It keeps its changes."))
                    Later(() => OpenVariant(-1));
            }
            DrawWrittenBefore();
            EditorGUI.BeginChangeCheck();
            layerStack.startFromExisting = UiFields.Check("Start from Existing",
                "On: the layers are laid over the colours the meshes already have (white where they have none).\nOff: over the base colour, and the colours there are replaced.",
                layerStack.startFromExisting);
            if (!layerStack.startFromExisting)
                layerStack.baseColor = UiFields.Colour("Base Colour", "The colour under the first layer.", layerStack.baseColor);

            int? remove = null, up = null, down = null;
            // Top of the stack first, as an image editor lists layers.
            for (int i = layerStack.layers.Count - 1; i >= 0; i--)
            {
                var l = layerStack.layers[i];
                using (UiList.Row())
                {
                    l.enabled = EditorGUILayout.Toggle(l.enabled, GUILayout.Width(UiTheme.CheckWidth));
                    Hint("The layer counts in the result.");
                    string label = (i == selectedLayer ? "▸ " : "") + l.name + "  ·  " + l.blend + (l.opacity < 1f ? $" {UiNumber.Of(l.opacity, "0%")}" : "");
                    if (GUILayout.Button(new GUIContent(label, "Edit this layer."), EditorStyles.label))
                        selectedLayer = i;
                    GUILayout.FlexibleSpace();
                    if (UiActions.Row("▲", "Move the layer up: over the one above it.", UiTheme.RowIconButtonWidth, UiRole.Neutral,
                            i == layerStack.layers.Count - 1 ? "It is the top layer." : null)) up = i;
                    if (UiActions.Row("▼", "Move the layer down: under the one below it.", UiTheme.RowIconButtonWidth, UiRole.Neutral,
                            i == 0 ? "It is the bottom layer." : null)) down = i;
                    if (UiActions.Row("−", "Remove the layer. " + RemovedForGood, UiTheme.RowIconButtonWidth, UiRole.Danger)) remove = i;
                }
            }
            if (up.HasValue) { Swap(up.Value, up.Value + 1); selectedLayer = up.Value + 1; }
            if (down.HasValue) { Swap(down.Value, down.Value - 1); selectedLayer = down.Value - 1; }
            if (remove.HasValue)
            {
                layerStack.layers.RemoveAt(remove.Value);
                selectedLayer = Mathf.Clamp(selectedLayer, 0, layerStack.layers.Count - 1);
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Add Layer", "A layer over the others, a solid colour to start with."))
                {
                    layerStack.layers.Add(new VertexColorLayer { name = "Layer " + (layerStack.layers.Count + 1) });
                    selectedLayer = layerStack.layers.Count - 1;
                }
                if (UiActions.Button("Duplicate", "A copy of the selected layer over it.", UiRole.Neutral,
                        SelectedLayer == null ? "Select a layer." : null))
                {
                    var copy = SelectedLayer.Clone();
                    copy.name += " copy";
                    layerStack.layers.Insert(selectedLayer + 1, copy);
                    selectedLayer++;
                }
            }

            if (UiSection.Fold("vertex_layers.final_blur", "Blur the Result", false, BlurSummary(layerStack.finalBlur)))
                DrawBlur(layerStack.finalBlur, "the whole result");
            if (!hierarchyMode)
                layerStack.matchLods = UiFields.Check("Match LODs",
                    "Every lower LOD takes LOD0's colours at its nearest point of LOD0's surface (facing its way), after the blur, so the colours do not jump when the LODs switch. Off: each LOD is worked out on its own.",
                    layerStack.matchLods);
            if (EditorGUI.EndChangeCheck()) StackChanged();
        }

        // A stack that reads the colours there, on meshes it was written into already: what it starts from.
        void DrawWrittenBefore()
        {
            if (layerModel == null || !layerStack.ReadsColours) return;
            if (layerResultMeshes > 0)
                UiStatus.Note("These meshes already hold this stack's result. It is worked out from the colours they had before it, so nothing is laid on twice. What was changed in them since is taken as it is now.");
            else if (layerChangedMeshes > 0)
                UiStatus.Line(UiState.Warning, "The vertex colours were changed after this stack was last written into them. It starts from the colours there now.",
                    "The colours from before the stack are only known while the meshes hold them or its result. Check the preview before you save: what of the stack is still in the meshes would be laid on twice.");
        }

        void Swap(int a, int b)
        {
            if (a < 0 || b < 0 || a >= layerStack.layers.Count || b >= layerStack.layers.Count) return;
            (layerStack.layers[a], layerStack.layers[b]) = (layerStack.layers[b], layerStack.layers[a]);
        }

        void DrawLayerSettings(VertexColorLayer layer)
        {
            EditorGUI.BeginChangeCheck();
            layer.name = UiFields.Text("Name", "The layer's name in the stack.", layer.name);
            layer.blend = UiFields.Choice("Blend", "How the layer mixes with the colour under it.", layer.blend);
            layer.opacity = UiFields.Slider("Opacity", "How much of the layer is laid on, times its mask.", layer.opacity, 0f, 1f);
            using (new EditorGUILayout.HorizontalScope())
            {
                UiFields.Label("Writes", "The components the layer writes; the others keep the colour under it.");
                UiActions.Chip(ref layer.writeR, "R", "The layer writes red.");
                UiActions.Chip(ref layer.writeG, "G", "The layer writes green.");
                UiActions.Chip(ref layer.writeB, "B", "The layer writes blue.");
                UiActions.Chip(ref layer.writeA, "A", "The layer writes alpha.");
                GUILayout.FlexibleSpace();
            }

            layer.source = UiFields.Choice("Fill", "What the layer fills with: one colour (Solid), a value over the model through a colour ramp (Ramp), a colour per piece (Palette), the colours already there (Existing) or the scene's light (Lighting).", layer.source);
            switch (layer.source)
            {
                case VertexColorSourceKind.Solid:
                    layer.color = UiFields.Colour("Colour", "The layer's colour.", layer.color);
                    break;
                case VertexColorSourceKind.Ramp:
                    DrawRamp(layer.ramp ??= new VertexColorRamp(), "Ramp", "The colour for each value of the field, 0 at the left, 1 at the right.");
                    DrawField(layer.field ??= new VertexColorField(), "vertex_layers.fill_shape");
                    break;
                case VertexColorSourceKind.Palette:
                    DrawPalette(layer);
                    break;
                case VertexColorSourceKind.Lighting:
                    DrawLighting(layer);
                    break;
            }
            layer.submeshes = DrawSubmeshes(layer.submeshes);

            DrawMasks(layer);
            if (UiSection.Fold("vertex_layers.source_blur", "Blur the Fill", false, BlurSummary(layer.sourceBlur)))
                DrawBlur(layer.sourceBlur ??= new VertexColorBlur(), "the layer's fill");
            if (UiSection.Fold("vertex_layers.mask_blur", "Blur the Mask", false, BlurSummary(layer.maskBlur)))
                DrawBlur(layer.maskBlur ??= new VertexColorBlur(), "the layer's mask");
            if (EditorGUI.EndChangeCheck()) StackChanged();
        }

        // A Lighting fill: the parts it adds up, the exposure, and what the scene's capture holds.
        void DrawLighting(VertexColorLayer layer)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                UiFields.Label("Light", "What the fill adds up at each vertex.");
                bool direct = (layer.lightParts & VertexLightParts.Direct) != 0;
                bool ambient = (layer.lightParts & VertexLightParts.Ambient) != 0;
                bool probes = (layer.lightParts & VertexLightParts.Probes) != 0;
                bool lightmap = (layer.lightParts & VertexLightParts.Lightmap) != 0;
                UiActions.Chip(ref direct, "Direct", "The scene's realtime and mixed lights (directional, point, spot), shadowed by the model's own LOD and the scene around it. Baked-only lights are in the lightmap.");
                UiActions.Chip(ref ambient, "Ambient", "The scene's ambient: flat, trilight or the skybox's, from Lighting settings.");
                UiActions.Chip(ref probes, "Probes", "The light probes at each object (baked probes; use instead of Ambient where the scene has them).");
                UiActions.Chip(ref lightmap, "Lightmap", "The baked lightmap where it covers the vertex, for objects with a lightmap; a Subtractive mixed light is then not counted twice.");
                GUILayout.FlexibleSpace();
                layer.lightParts = (direct ? VertexLightParts.Direct : 0) | (ambient ? VertexLightParts.Ambient : 0) |
                                   (probes ? VertexLightParts.Probes : 0) | (lightmap ? VertexLightParts.Lightmap : 0);
            }
            layer.lightExposure = Mathf.Max(0f, UiFields.Float("Exposure", "The light times this; 1 keeps the scene's values (linear, may pass 1).", layer.lightExposure));
            if (!string.IsNullOrEmpty(layerLightingSummary)) UiStatus.Note(layerLightingSummary);
            if (UiActions.Button("Read Lights Again", "Read the scene's lights, ambient, lightmaps and probes again, after a change in the scene or a new bake.",
                    UiRole.Check, layerModel == null ? "Wait for the meshes to be read." : null)) ReadLightsAgain();
        }

        void ReadLightsAgain()
        {
            layerModel.lighting = null;
            layerLightingSummary = null;
            layerLitModel = null;
            layerLight = null;
            RequestLayers();
        }

        void DrawRamp(VertexColorRamp ramp, string label, string tooltip)
        {
            if (!rampGradients.TryGetValue(ramp, out var gradient) || gradient == null)
                rampGradients[ramp] = gradient = ramp.ToGradient();
            EditorGUI.BeginChangeCheck();
            gradient = UiFields.Ramp(label, tooltip, gradient);
            if (!EditorGUI.EndChangeCheck()) return;
            rampGradients[ramp] = gradient;
            var chosen = VertexColorRamp.FromGradient(gradient);
            ramp.stops = chosen.stops;
            // The field shows what the model gets: a mode the ramp does not know goes back to the one it takes.
            ramp.mode = gradient.mode = chosen.mode;
        }

        static void DrawPalette(VertexColorLayer layer)
        {
            layer.paletteBy = UiFields.Choice("By", "Piece: a random colour of the palette for each piece of a mesh (a stretch of its surface that touches no other), the same on every LOD. Submesh and Mesh: the palette in order.", layer.paletteBy);
            if (layer.paletteBy == VertexColorPaletteBy.Element)
                layer.paletteSeed = UiFields.Int("Seed", "Another seed deals the colours to the pieces again.", layer.paletteSeed);
            layer.palette ??= new List<Color>();
            int? remove = null;
            for (int i = 0; i < layer.palette.Count; i++)
                using (new EditorGUILayout.HorizontalScope())
                {
                    layer.palette[i] = UiFields.Colour("Colour " + (i + 1), "A colour of the palette.", layer.palette[i]);
                    if (UiActions.Row("−", "Remove this colour. " + RemovedForGood, UiTheme.RowIconButtonWidth, UiRole.Danger,
                            layer.palette.Count <= 1 ? "A palette keeps one colour." : null)) remove = i;
                }
            if (remove.HasValue) layer.palette.RemoveAt(remove.Value);
            if (UiActions.Button("Add Colour", "Another colour in the palette."))
                layer.palette.Add(layer.palette.Count > 0 ? layer.palette[layer.palette.Count - 1] : Color.white);
        }

        static int DrawSubmeshes(int bits)
        {
            string text = bits == -1 ? "" : string.Join(", ", Enumerable.Range(0, 32).Where(s => (bits & (1 << s)) != 0));
            string edited = UiFields.Text("Submeshes", "The submeshes the layer reaches, as 0, 2; empty reaches every submesh. In a model imported with Keep Quads the quads and the triangles of one material are two submeshes.", text);
            if (edited == text) return bits;
            int result = 0;
            bool any = false;
            foreach (string word in edited.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries))
                if (int.TryParse(word, out int s) && s >= 0) { result |= 1 << Mathf.Min(s, 31); any = true; }
            return any ? result : -1;
        }

        void DrawMasks(VertexColorLayer layer)
        {
            layer.masks ??= new List<VertexColorMaskTerm>();
            int? remove = null;
            for (int i = 0; i < layer.masks.Count; i++)
            {
                var term = layer.masks[i];
                string title = "Mask " + (i + 1) + ": " + KindName(term.field.kind) + (term.enabled ? "" : " (off)");
                if (!UiSection.Fold("vertex_layers.mask" + i, title, true)) continue;
                term.enabled = UiFields.Check("On", "The term counts in the mask.", term.enabled);
                if (i > 0)
                    term.combine = UiFields.Choice("Join", "How the term joins the mask of the terms above it: Multiply keeps both, Max either, Min the lesser, Subtract cuts it out.", term.combine);
                DrawField(term.field ??= new VertexColorField { cut = VertexColorCut.Step }, "vertex_layers.mask_shape" + i);
                if (UiActions.Button("Remove Mask " + (i + 1), "Take this term out of the mask.", UiRole.Danger)) remove = i;
            }
            if (remove.HasValue) layer.masks.RemoveAt(remove.Value);
            if (UiActions.Button("Add Mask", "Limit the layer to where a field is past an edge, within a band, or in stripes. Terms join one under the other."))
                layer.masks.Add(new VertexColorMaskTerm());
        }

        // A field's kind as its popup names it (InspectorName).
        internal static string KindName(VertexColorFieldKind kind) => kind == VertexColorFieldKind.Element ? "Piece" : kind.ToString();

        // A field's kind and settings, then its shape in a fold.
        static void DrawField(VertexColorField field, string shapeFold)
        {
            var kind = UiFields.Choice("Field", "What the value at a vertex is read from. Piece: a random value for each piece of a mesh (a stretch of its surface that touches no other), the same on every LOD.", field.kind);
            if (kind != field.kind) ChooseField(field, kind);
            switch (field.kind)
            {
                case VertexColorFieldKind.Linear:
                    field.direction = UiFields.Vector("Direction", "0 at the side of the model's box lowest along it, 1 at the highest.", field.direction);
                    break;
                case VertexColorFieldKind.Radial:
                    field.direction = UiFields.Vector("Axis", "The axis the distance is measured from.", field.direction);
                    field.center = UiFields.Vector("Centre", "Where the axis passes, in the box's 0..1 coordinates.", field.center);
                    break;
                case VertexColorFieldKind.Spherical:
                    field.center = UiFields.Vector("Centre", "The centre, in the box's 0..1 coordinates.", field.center);
                    break;
                case VertexColorFieldKind.Noise:
                    field.frequency = UiFields.Float("Frequency", "Cycles per model unit: more is finer.", field.frequency);
                    field.octaves = UiFields.IntSlider("Octaves", "Finer noise added on top, each twice as fine.", field.octaves, 1, 8);
                    field.roughness = UiFields.Slider("Roughness", "Each octave's weight against the one before.", field.roughness, 0f, 1f);
                    field.seed = UiFields.Int("Seed", "Another pattern. 0 is one flat value on a model whose vertices all stand on whole units.", field.seed);
                    break;
                case VertexColorFieldKind.Element:
                    field.seed = UiFields.Int("Seed", "Another random value per piece.", field.seed);
                    break;
                case VertexColorFieldKind.Channel:
                    field.channel = UiFields.Choice("Channel", "The colour or UV component read.", field.channel);
                    break;
                case VertexColorFieldKind.Facing:
                    field.direction = UiFields.Vector("Direction", "1 where the surface faces it, 0.5 where it stands along it, 0 where it faces away.", field.direction);
                    break;
            }
            if (!UiSection.Fold(shapeFold, "Shape", false, ShapeSummary(field))) return;
            UiFields.Range("In Range", "The part of the field stretched to 0..1.", ref field.inMin, ref field.inMax, -1f, 2f, whole: false);
            var pattern = (VertexColorWrap)UiFields.Popup("Pattern", "Once: the field runs over the model one time.\nStripes: it starts again and again.\nMirrored Stripes: every other run goes backwards, so the stripes have no hard edge between them.",
                (int)field.wrap, PatternLabels);
            if (pattern != field.wrap) ChoosePattern(field, pattern);
            if (field.wrap != VertexColorWrap.Clamp)
                field.repeat = Mathf.Max(0.01f, UiFields.Float("Times", "How many stripes there are over the field's range.", field.repeat));
            field.cut = UiFields.Choice("Cut", "Smooth keeps the value; Step is 1 past the edge; Window is 1 between the two edges.", field.cut);
            if (field.cut != VertexColorCut.Smooth)
            {
                field.edge = UiFields.Slider(field.cut == VertexColorCut.Window ? "From" : "Edge", "Where the cut starts.", field.edge, 0f, 1f);
                if (field.cut == VertexColorCut.Window)
                    field.edgeHigh = UiFields.Slider("To", "Where the window ends.", field.edgeHigh, 0f, 1f);
                field.softness = UiFields.Slider("Softness", "The width the cut blends over; 0 cuts hard.", field.softness, 0f, 1f);
            }
            field.invert = UiFields.Check("Invert", "1 becomes 0 and 0 becomes 1.", field.invert);
        }

        // In the order of VertexColorWrap.
        static readonly string[] PatternLabels = { "Once", "Stripes", "Mirrored Stripes" };
        const float FirstStripes = 4f;

        // Half of Facing is a surface that stands along the direction: cut there, the sides of a crate would count as its top.
        // This edge takes what leans up to about 50 degrees from the direction.
        internal const float FacingEdge = .8f;
        static readonly float FirstEdge = new VertexColorField().edge;

        // At seed 0 the noise is the same value at every whole unit: a wall whose vertices stand on a 1 m grid would be one flat
        // colour.
        const int FirstNoiseSeed = 1;

        /// <summary>
        /// Another field: an edge the user did not move goes where the new one is cut well, and noise starts with a seed that
        /// shows on any model.
        /// </summary>
        internal static void ChooseField(VertexColorField field, VertexColorFieldKind kind)
        {
            float before = field.kind == VertexColorFieldKind.Facing ? FacingEdge : FirstEdge;
            if (Mathf.Approximately(field.edge, before)) field.edge = kind == VertexColorFieldKind.Facing ? FacingEdge : FirstEdge;
            if (kind == VertexColorFieldKind.Noise && field.seed == 0) field.seed = FirstNoiseSeed;
            field.kind = kind;
        }

        /// <summary>Stripes start with more than one, so that the choice shows; once is once.</summary>
        internal static void ChoosePattern(VertexColorField field, VertexColorWrap pattern)
        {
            field.wrap = pattern;
            if (pattern == VertexColorWrap.Clamp) field.repeat = 1f;
            else if (field.repeat <= 1f) field.repeat = FirstStripes;
        }

        internal static string ShapeSummary(VertexColorField f)
        {
            var parts = new List<string>();
            if (f.wrap != VertexColorWrap.Clamp) parts.Add($"{UiNumber.Of(f.repeat, "0.##")} {PatternLabels[(int)f.wrap].ToLowerInvariant()}");
            if (f.cut != VertexColorCut.Smooth) parts.Add(f.cut.ToString());
            if (f.invert) parts.Add("inverted");
            return parts.Count == 0 ? null : string.Join(", ", parts);
        }

        // As the occlusion's smoothing is named, with room for more passes: a stack made with them keeps them.
        const int MaxLayerPasses = 20;

        static void DrawBlur(VertexColorBlur blur, string what)
        {
            blur.edgePasses = UiFields.IntSlider(SmoothSurfaceLabel, $"Smooths {what} from vertex to vertex along the surface, this many times. 0: off.", blur.edgePasses, 0, MaxLayerPasses);
            if (blur.edgePasses > 0)
            {
                blur.edgeStrength = UiFields.Slider(SurfaceStrengthLabel, SurfaceStrengthTooltip, blur.edgeStrength, 0f, 1f);
                blur.crossHardEdges = UiFields.Check(CrossHardEdgesLabel, CrossHardEdgesTooltip, blur.crossHardEdges);
                blur.crossUvSeams = UiFields.Check(CrossUvSeamsLabel, CrossUvSeamsTooltip, blur.crossUvSeams);
            }
            blur.spacePasses = UiFields.IntSlider(SmoothSpaceLabel, $"Smooths {what} over everything close by, this many times, also between pieces that do not touch. 0: off.", blur.spacePasses, 0, MaxLayerPasses);
            if (blur.spacePasses > 0)
            {
                blur.spaceStrength = UiFields.Slider(SpaceStrengthLabel, SpaceStrengthTooltip, blur.spaceStrength, 0f, 1f);
                blur.spaceRadius = UiFields.Float(SpaceRadiusLabel, "How far around a vertex the smoothing reaches, in metres; on a scaled model, times its scale.", blur.spaceRadius);
            }
        }

        static string BlurSummary(VertexColorBlur blur)
        {
            if (blur == null || !blur.IsOn) return "off";
            var parts = new List<string>();
            if (blur.edgePasses > 0) parts.Add(blur.edgePasses + " along the surface");
            if (blur.spacePasses > 0) parts.Add(blur.spacePasses + " in space");
            return string.Join(", ", parts);
        }

        // The colours are for the stack as it stands now. A check of the meshes that is only due or under way changes nothing
        // of that: what does change them is seen when the check ends, and asked again by Apply and a save (LayersOutOfDate).
        bool LayerColorsWorkedOut => layerColors != null && layerColors.Length == layerTargets.Count && layerTask == null && !layerDirty;

        // They stand for the model, in the preview and in a save.
        bool LayerColorsReady => layerInUse && LayerColorsWorkedOut;

        void DrawLayerResult()
        {
            if (layerFailed)
                UiStatus.Line(UiState.Error, "The stack could not be worked out: the Console says why.");
            else if (LayerColorsWorkedOut)
                UiStatus.Line(UiState.Ok, $"{Meshes(layerTargets.Count)}, {UiNumber.Count(layerColors.Sum(c => c?.Length ?? 0))} vertices.");
            else if (layerTask != null || layerRead != null || layerDirty && layerTargets.Count > 0)
                UiStatus.Line(UiState.Running, "Working out the colours…");
            else if (layerTargets.Count == 0)
                UiStatus.Line(UiState.Warning, hierarchyMode ? "No mesh to paint: tick one in the Meshes list." : "No mesh to paint: this model has only collision meshes, or every mesh of it is left out. To take one, " + TickWords);

            bool shownOn = layerPreviewOn && layerInUse;
            bool on = UiFields.Check(ShowOnModelLabel, "Show the stack on the model, in the Scene view and in the 3D view here, instead of its materials. It comes on with the first change of the stack. Nothing is written.", shownOn);
            if (on != shownOn) Later(() => ShowStackOnModel(on));
            string blocked = !LayerColorsWorkedOut ? "Wait for the stack to be worked out." : UiJob.BusyReason;
            if (UiActions.Button(ApplyLabel, "Write the stack into the vertex colours of the meshes in memory, to see it under their own materials. Every object with these meshes shows it. It is lost when the model is imported again: Overwrite FBX saves it. Undo takes it back.", UiRole.Apply, blocked))
                Later(ApplyLayers);
            if (layerChange != null && LayerColorsWorkedOut && !applyOutcome.HasValue)
                UiStatus.Line(UiState.Warning, "These meshes already have vertex colours: " + layerChange,
                    "They may hold a baked occlusion or a mask. To keep them, turn Start from Existing on and blend with Multiply, or take the letters off under Writes.");
            DrawOutcome(applyOutcome);
            // The files a save writes: the same list as for the occlusion.
            if (hierarchyMode) DrawFbxOverwritePicker();
        }

        void ShowStackOnModel(bool on)
        {
            layerPreviewOn = on;
            layerPreviewAfterEdit = false;
            if (on) layerInUse = true;
            if (on) ShowLayerPreview(); else layerPreview.Restore();
            Repaint();
        }

        /// <summary>
        /// What <paramref name="colors"/> do to the colours the meshes carry (<paramref name="carried"/>, null where a mesh
        /// has none), in words that end a sentence: null where the meshes carry none, or keep them.
        /// </summary>
        internal static string ChangeOf(IReadOnlyList<Color[]> carried, Color[][] colors, bool overThem)
        {
            const float Step = .5f / 255f;
            var changed = new bool[4];
            for (int m = 0; m < carried.Count && colors != null && m < colors.Length; m++)
            {
                var before = carried[m];
                var after = colors[m];
                if (before == null || after == null || before.Length != after.Length) continue;
                for (int i = 0; i < before.Length; i++)
                    for (int c = 0; c < 4; c++)
                        changed[c] |= Mathf.Abs(before[i][c] - after[i][c]) > Step;
            }
            var names = new[] { "R", "G", "B", "A" }.Where((_, c) => changed[c]).ToList();
            if (names.Count == 0) return null;
            string all = names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[names.Count - 1];
            return $"{all} will be {(overThem ? "changed" : "replaced")}.";
        }

        // ── The model and the work ──

        // The meshes the stack paints: the included, non-collision meshes with a filter.
        bool IsLayerTarget(MeshEntry e) => e != null && e.include && e.renderer != null && e.meshFilter != null && LayerSourceMesh(e) != null &&
                                           !MeshNaming.IsCollision(e.renderer.name);

        Mesh LayerSourceMesh(MeshEntry e)
        {
            var result = ctx?.Assets?.GetResultMesh(e);
            return result != null ? result : e.InputMesh;
        }

        // A mesh, its revision, its renderer and where it stands in the model: a move, turn or scale within
        // the model changes the positions the fields read, so the model is read again. A hash of them all.
        struct LayerKey
        {
            long hash;
            readonly Matrix4x4 worldToModel;

            internal LayerKey(Transform root)
            {
                hash = unchecked((long)14695981039346656037UL);
                worldToModel = root != null ? root.worldToLocalMatrix : Matrix4x4.identity;
                Mix(root != null ? root.SessionId() : 0);
            }

            internal void Add(Mesh mesh, Renderer renderer)
            {
                // A mesh or an object deleted since it was listed counts as a change.
                if (mesh == null || renderer == null) { Mix(0); Mix(0); Mix(0); Mix(0); return; }
                Mix(mesh.SessionId());
                Mix(EditorUtility.GetDirtyCount(mesh));
                Mix(renderer.SessionId());
                Mix((worldToModel * renderer.transform.localToWorldMatrix).GetHashCode());
            }

            void Mix(long value) { unchecked { hash = (hash ^ value) * 1099511628211L; } }

            internal long Value => hash;
        }

        long LayerTargetsKey(List<MeshEntry> targets)
        {
            var key = new LayerKey(LayerModelRoot(targets));
            foreach (var e in targets) key.Add(e.renderer != null ? LayerSourceMesh(e) : null, e.renderer);
            return key.Value;
        }

        // A check of what the stack paints: at once (a change was told) or once the last one is old enough.
        void AskLayerCheck(bool now)
        {
            if (!now && (layerCheckDue || layerRead != null || EditorApplication.timeSinceStartup < layerCheckAfter)) return;
            layerCheckDue = true;
            HookLayerUpdate();
        }

        // The targets and their key, a few entries a step; then, when the selection or a mesh changed, the model is
        // read again and the stack worked out for it.
        IEnumerator<bool> LayerCheckSteps()
        {
            double started = EditorApplication.timeSinceStartup;
            var entries = ActiveEntries().ToList();
            var targets = new List<MeshEntry>();
            for (int i = 0; i < entries.Count; i++)
            {
                if (IsLayerTarget(entries[i])) targets.Add(entries[i]);
                if ((i & 63) == 63) yield return true;
            }
            var key = new LayerKey(LayerModelRoot(targets));
            for (int i = 0; i < targets.Count; i++)
            {
                var e = targets[i];
                key.Add(e.renderer != null ? LayerSourceMesh(e) : null, e.renderer);
                if ((i & 63) == 63) yield return true;
            }
            using (var naming = NameLayerBeforeSteps())
                while (naming.MoveNext()) yield return true;
            double now = EditorApplication.timeSinceStartup;
            layerCheckAfter = now + Math.Max(LayerRecheckSeconds, 4 * (now - started));
            // The scene was saved since: the stack has a name to be kept under.
            if (stackOnlyHere && VertexColorStackStore.KeyOf(stackOwner, null) != null) stackUnkept = true;
            if (key.Value == layerModelKey) yield break;
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; hierarchyMode && i < targets.Count; i++)
            {
                files.Add(AssetDatabase.GetAssetPath(FbxMeshOf(targets[i])));
                if ((i & 63) == 63) yield return true;
            }
            layerFbxPaths = files.Where(SidecarStore.IsFbxPath).ToList();
            layerPreview.Restore();
            layerTargets = targets;
            layerModelKey = key.Value;
            layerModel = null;
            layerColors = null;
            RequestLayers();
        }

        // Asked of the meshes written, not of the ones the stack paints now: one may have been left out since.
        IEnumerator<bool> NameLayerBeforeSteps()
        {
            var waiting = layerBeforeUnnamed.ToList();
            for (int i = 0; i < waiting.Count; i++)
            {
                if (NameLayerBefore(waiting[i].mesh, waiting[i].shownBy)) layerBeforeUnnamed.Remove(waiting[i]);
                if ((i & 63) == 63) yield return true;
            }
        }

        // An object made since its scene was saved last, or in one never saved, gets its lasting name with the next save: the
        // colours before the stack are kept under it too from then on. False while it waits for that save.
        bool NameLayerBefore(Mesh mesh, Renderer shownBy)
        {
            if (mesh == null || shownBy == null || !VertexColorStackStore.IsSaved(shownBy)) return false;
            if (LayerBefore.AlsoUnder(ColourKeys(mesh, shownBy))) layerBeforeUnkept = stackUnkept = true;
            return true;
        }

        // The mesh of the file: what tells which FBX an entry comes from.
        Mesh FbxMeshOf(MeshEntry e) => e.fbxMesh != null ? e.fbxMesh : e.meshFilter != null ? ModelMeshOf(e.meshFilter) : null;

        Transform LayerModelRoot() => LayerModelRoot(layerTargets);

        Transform LayerModelRoot(List<MeshEntry> targets)
        {
            if (hierarchyMode && hierarchyRoot != null) return hierarchyRoot.transform;
            if (ctx?.LodGroup != null) return ctx.LodGroup.transform;
            var first = targets.FirstOrDefault()?.renderer;
            return first != null ? first.transform.root : null;
        }

        // The meshes of the targets in the model's frame, one a step; then the stack is worked out on a worker. Until it is
        // started the colours there are those of the stack before (layerDirty): nothing is applied or saved meanwhile.
        IEnumerator<bool> LayerRunSteps()
        {
            layerFailed = false;
            var targets = layerTargets;
            if (targets.Count == 0) { layerDirty = false; layerColors = null; yield break; }
            if (layerModel == null)
            {
                var root = LayerModelRoot(targets);
                var meshes = new List<VertexPaintMesh>(targets.Count);
                var extent = new VertexPaintModel.Extent();
                layerResultMeshes = layerChangedMeshes = 0;
                layerLastStands = false;
                layerCarried = new List<Color[]>(targets.Count);
                for (int i = 0; i < targets.Count; i++)
                {
                    // A check took other targets meanwhile: their own run follows.
                    if (targets != layerTargets) yield break;
                    // Taken at each read with the renderer's own: a root moved between two reads moves both.
                    var worldToModel = root != null ? root.worldToLocalMatrix : Matrix4x4.identity;
                    var mesh = ReadLayerTarget(targets[i], worldToModel, i);
                    if (mesh == null) yield break;
                    meshes.Add(mesh);
                    extent.Add(mesh);
                    yield return true;
                }
                // Its elements are found on the worker, by the first layer that asks for them.
                layerModel = new VertexPaintModel(meshes, extent.bounds);
                if (!layerLastStands) ApplyIsGone(targets);
            }
            if (!layerInUse && editedVariant < 0 && layerModel.meshes.Any(m => m.colors != null) && IsStartStack(layerStack))
            {
                StartOverExisting(layerStack);
                layerStackText = JsonUtility.ToJson(layerStack);
            }
            using (var light = LayerLightSteps(targets))
                while (light.MoveNext()) yield return true;
            StartLayerTask();
        }

        // The meshes hold the stack no more (an Undo, an import): what Apply said of them is over, and the preview it took
        // off comes back, since that is what a save writes.
        void ApplyIsGone(List<MeshEntry> targets)
        {
            var applied = targets.SelectMany(MeshesOf).Where(mesh => mesh != null && appliedLayerMeshes.ContainsKey(mesh)).Distinct().ToList();
            if (applied.Count == 0) return;
            foreach (var mesh in applied) appliedLayerMeshes.Remove(mesh);
            applyOutcome = null;
            if (!layerPreviewAfterEdit) return;
            layerPreviewAfterEdit = false;
            layerPreviewOn = true;
        }

        // One target's mesh in the model's frame; null when it cannot be read (deleted since it was listed: what the
        // stack paints is checked again and its run follows; or failed: said in the Console).
        VertexPaintMesh ReadLayerTarget(MeshEntry e, Matrix4x4 worldToModel, int index)
        {
            var source = e.renderer != null ? LayerSourceMesh(e) : null;
            if (source == null)
            {
                layerDirty = true;
                AskLayerCheck(true);
                return null;
            }
            try { return ReadLayerMesh(e, source, worldToModel, index); }
            catch (Exception ex)
            {
                layerFailed = true;
                layerDirty = false;
                UvtLog.Error("[Vertex Colors] Could not read the meshes for the layers: " + ex.Message);
                return null;
            }
        }

        void RequestLayers()
        {
            layerDirty = true;
            layerCancel?.Cancel();
            HookLayerUpdate();
        }

        // The meshes are read anew, whatever read or run of them is in flight: what they start from is another now.
        void ReadLayersAgain()
        {
            layerRead = null;
            layerModel = null;
            layerColors = null;
            RequestLayers();
            AskLayerCheck(true);
        }

        UiPreviewScheduler.Work layerUpdateWork;

        void HookLayerUpdate()
        {
            layerUpdateWork ??= new UiPreviewScheduler.Work(LayerUpdate);
            if (!layerUpdateWork.IsScheduled) layerUpdateWork.Schedule();
        }

        void UnhookLayerUpdate() => layerUpdateWork?.Cancel();

        // From the editor update, a few ms a tick: takes a finished run's colours, checks what the stack paints when
        // asked, reads the meshes and starts the next run for the stack as edited.
        UiPreviewScheduler.Result LayerUpdate(long until)
        {
            // The meshes change with every step of an Apply: they are looked at again when it is over.
            if (MeshRunInFlight) return UiPreviewScheduler.Result.Wait;
            try
            {
                bool busy = LayerBusy;
                using (UiHoldMeter.Measure(ToolName + ": the colour layers"))
                {
                    if (layerTask != null && layerTask.IsCompleted) TakeLayerResult();
                    if (shown && bakeKind == BakeKind.Layers) StepLayers(until);
                    else
                    {
                        layerRead = null;
                        layerCheckDue = false;
                    }
                }
                bool more = LayerBusy || layerCheckDue || layerDirty && shown && bakeKind == BakeKind.Layers;
                if (!more) UnhookLayerUpdate();
                // The sidebar's line changes when a read or a run ends.
                if (busy != LayerBusy) Repaint();
                if (!more) return UiPreviewScheduler.Result.Done;
                return layerRead != null || layerTask == null && !LayerBeforeComing
                    ? UiPreviewScheduler.Result.Continue : UiPreviewScheduler.Result.Wait;
            }
            catch
            {
                // A scheduler stops a failing callback. Leave no dead reader or independent "hooked" flag
                // that could prevent the next edit from scheduling a fresh run; the pump reports the error.
                var failed = layerRead;
                layerRead = null;
                layerCheckDue = layerDirty = false;
                layerFailed = true;
                layerModel = null; layerModelKey = null; layerColors = null;
                layerTaskTargets = null; // a worker already running cannot publish for the failed inputs
                layerCancel?.Cancel();
                UnhookLayerUpdate();
                try { failed?.Dispose(); layerPreview.Restore(); }
                finally { if (layerTask != null) HookLayerUpdate(); } // still observe its completion and release its token
                throw;
            }
        }

        bool LayerBusy => layerRead != null || layerTask != null;

        // The layers' work until the tick's share is spent: a check asked for, else the next run's read.
        void StepLayers(long until)
        {
            if (layerRead == null && layerCheckDue)
            {
                layerCheckDue = false;
                layerRead = LayerCheckSteps();
            }
            if (layerRead == null && layerDirty && layerTask == null && !LayerBeforeComing) layerRead = LayerRunSteps();
            while (layerRead != null && Stopwatch.GetTimestamp() < until)
                if (!layerRead.MoveNext()) layerRead = null;
        }

        void TakeLayerResult()
        {
            var task = layerTask;
            layerTask = null;
            layerCancel?.Dispose();
            layerCancel = null;
            if (task.IsFaulted)
            {
                layerFailed = true;
                layerColors = null;
                layerPreview.Restore();
                UvtLog.Error("[Vertex Colors] The layer stack failed: " + task.Exception?.GetBaseException().Message);
            }
            else if (!task.IsCanceled && task.Result != null && layerTaskTargets == layerTargets && !layerDirty)
            {
                layerFailed = false;
                layerColors = task.Result;
                layerChange = layerTaskChange?[0];
                if (layerPreviewOn && layerInUse) ShowLayerPreview(); else layerPreview.Restore();
            }
            Repaint();
        }

        // Where the mesh holds what this stack wrote, with the colours from before it: they are what the stack starts from.
        VertexPaintMesh ReadLayerMesh(MeshEntry e, Mesh source, Matrix4x4 worldToModel, int index)
        {
            var read = VertexPaintMesh.Read(source, worldToModel * e.renderer.transform.localToWorldMatrix, hierarchyMode ? 0 : e.lodIndex, index);
            layerCarried.Add(read.colors);
            if (LayerBefore.IsEmpty) return read;
            var held = LayerBefore.Start(ColourKeysOf(e, source), read.colors, out read.colors, out bool lastStands);
            if (held == VertexColorsBefore.Held.Result) layerResultMeshes++;
            else if (held == VertexColorsBefore.Held.Changed) layerChangedMeshes++;
            layerLastStands |= lastStands;
            return read;
        }

        /// <summary>Tests: the check of what the stack paints, as the ticks run it, at once.</summary>
        internal void CheckLayerTargetsNow()
        {
            var check = LayerCheckSteps();
            int steps = 0;
            while (check.MoveNext()) steps++;
            UvtLog.Verbose($"[Vertex Colors] The layers' targets checked in {steps + 1} step(s).");
        }

        /// <summary>Tests: the targets' meshes read at once, as the ticks read them.</summary>
        internal VertexPaintModel ReadLayerModel()
        {
            var root = LayerModelRoot();
            var worldToModel = root != null ? root.worldToLocalMatrix : Matrix4x4.identity;
            return new VertexPaintModel(layerTargets.Select((e, i) => ReadLayerMesh(e, LayerSourceMesh(e), worldToModel, i)).ToList());
        }

        // The stack as edited now, worked out on a worker over the model read.
        void StartLayerTask()
        {
            layerDirty = false;
            var stack = layerStack.Clone();
            var model = layerModel;
            var carried = layerCarried;
            var cancel = new CancellationTokenSource();
            var token = cancel.Token;
            layerCancel = cancel;
            layerTaskTargets = layerTargets;
            var change = layerTaskChange = new string[1];
            layerTask = Task.Run(() =>
            {
                var colors = VertexColorStackEval.Evaluate(stack, model, () => token.IsCancellationRequested);
                change[0] = ChangeOf(carried, colors, stack.startFromExisting);
                return colors;
            }, token);
        }

        // The scene's light for the model as read, where the stack asks for it: lights, ambient, shadow casters around the
        // model, each renderer's lightmap and light probe, a renderer a step. Read again by Read Lights Again, which drops
        // the read in flight, or for a new model; one that failed is not tried again with every edit of the stack. The
        // lightmaps are read once a layer fills with them.
        IEnumerator<bool> LayerLightSteps(List<MeshEntry> targets)
        {
            while (layerStack.NeedsLighting && (layerLitModel != layerModel || (layerStack.LightParts & ~layerLitParts & VertexLightParts.Lightmap) != 0))
            {
                var parts = layerStack.LightParts;
                layerLight = ReadLayerLight(targets, parts);
                while (StepLayerLight()) yield return true;
                if (layerLight == null) continue;
                layerLight = null;
                layerLitModel = layerModel;
                layerLitParts = parts;
            }
        }

        IEnumerator<bool> ReadLayerLight(List<MeshEntry> targets, VertexLightParts parts)
        {
            var root = LayerModelRoot(targets);
            if (root == null)
            {
                layerLightingSummary = "No root to light: the Lighting fill is black.";
                yield break;
            }
            var model = layerModel;
            var renderers = targets.Select(e => e.renderer).ToList();
            void Take(VertexSceneLighting lighting)
            {
                model.lighting = lighting;
                layerLightingSummary = lighting.Summary;
            }
            using (var steps = model.lighting is VertexSceneLighting read
                       ? read.LightmapSteps(renderers)
                       : VertexSceneLighting.CaptureSteps(root, root.localToWorldMatrix, renderers, model, parts, Take))
                while (steps.MoveNext()) yield return true;
        }

        // False when the read is over, with the scene's light or without, or was dropped.
        bool StepLayerLight()
        {
            try { return layerLight != null && layerLight.MoveNext(); }
            catch (Exception ex)
            {
                layerLightingSummary = "The scene's light could not be read: " + ex.Message;
                UvtLog.Error("[Vertex Colors] " + layerLightingSummary);
                return false;
            }
        }

        // The read of the scene's light in flight; the model it was last done for and the parts of the light asked for then.
        IEnumerator<bool> layerLight;
        VertexPaintModel layerLitModel;
        VertexLightParts layerLitParts;
        string layerLightingSummary;

        void ForgetLayers()
        {
            layerCancel?.Cancel();
            UnhookLayerUpdate();
            layerTask = null;
            layerCancel = null;
            layerRead = null;
            layerCheckDue = false;
            layerCheckAfter = 0;
            layerPreview.Restore();
            layerModel = null;
            layerLitModel = null;
            layerLight = null;
            layerModelKey = null;
            layerColors = null;
            layerChange = null;
            layerColorsByMesh.Clear();
            layerColorsMapped = null;
            layerDirty = false;
            layerFailed = false;
            layerTargets = new List<MeshEntry>();
        }

        // ── On the model ──

        // Not while Apply writes: the meshes on the model are its own then.
        bool CanShowLayerPreview => shown && !MeshRunInFlight && layerPreviewOn && layerInUse && bakeKind == BakeKind.Layers && layerColors != null &&
                                    layerColors.Length == layerTargets.Count;

        void ShowLayerPreview()
        {
            if (!CanShowLayerPreview) return;
            var targets = new List<VertexColorPreview.Target>();
            for (int i = 0; i < layerTargets.Count; i++)
            {
                var e = layerTargets[i];
                var colors = layerColors[i];
                if (e.meshFilter == null || colors == null || !(e.renderer is MeshRenderer renderer)) continue;
                // Colours of an object's own: two objects with one mesh can have others each.
                targets.Add(new VertexColorPreview.Target(e.meshFilter, renderer, LayerSourceMesh(e), e.meshFilter,
                    copy => { if (copy.vertexCount == colors.Length) copy.colors = colors; }));
            }
            layerPreview.Show(targets);
        }

        // The filter's mesh, or the model's own under a preview's copy, the colours' or the occlusion's: what the hierarchy's
        // list reads.
        Mesh ModelMeshOf(MeshFilter filter)
        {
            var mesh = filter.sharedMesh;
            if (mesh == null) return null;
            return layerPreview.TryGetOwn(filter, mesh, out var own) || aoPreview.TryGetOwn(filter, mesh, out own) ? own : mesh;
        }

        // ── Apply ──

        // An object deleted or moved, or a mesh edited, since the last check (they run a second or more apart): the colours
        // are the old model's. Nothing is written, the stack is worked out again, and a line says so.
        bool LayersOutOfDate()
        {
            bool gone = layerTargets.Any(e => e.renderer == null);
            if (!gone && LayerTargetsKey(layerTargets) == layerModelKey) return false;
            AskLayerCheck(true);
            applyOutcome = Refused(gone
                ? "An object of the model was deleted: the colours are worked out again. Click once more when they are ready."
                : "The model changed since the colours were worked out: they are worked out again. Click once more when they are ready.");
            Repaint();
            return true;
        }

        const string ApplyLayersUndo = "Apply Vertex Colour Layers";

        // What Apply was pressed for, and how far it is: the window goes on while the meshes are written.
        sealed class LayerApply
        {
            internal List<MeshEntry> targets;
            internal VertexPaintModel model;
            internal Color[][] colors;
            // The model as it stands with what was written.
            internal long key;
            internal int results, inFbx;
            // A mesh several objects share holds one set of colours: the first object's is written, and a
            // later object whose result differs (a palette by mesh, a ramp across instances) is named.
            internal readonly Dictionary<Mesh, int> writtenBy = new Dictionary<Mesh, int>();
            internal readonly List<string> conflicts = new List<string>();
        }

        void ApplyLayers()
        {
            if (!LayerColorsWorkedOut || LayersOutOfDate()) return;
            var run = new LayerApply { targets = layerTargets, model = layerModel, colors = layerColors };
            applyOutcome = null;
            if (!RunOverMeshes("Vertex Colors", "Writing the vertex colours", () => ApplyLayerSteps(run), outcome => LayersApplied(run, outcome)))
                applyOutcome = Refused("Nothing applied. " + UiJob.BusyReason);
            Repaint();
        }

        // The stack's colours into the meshes, an object a step, all of it one step of the Undo.
        IEnumerator<float> ApplyLayerSteps(LayerApply run)
        {
            layerPreview.Restore();
            // A check in flight has seen some of the meshes as they were.
            if (layerRead != null) { layerRead = null; AskLayerCheck(true); }
            appliedLayerMeshes.Clear();
            var key = new LayerKey(LayerModelRoot(run.targets));
            using var undo = MeshHygieneUtility.BeginSlicedUndo(ApplyLayersUndo, joined: true);
            var slice = Stopwatch.StartNew();
            for (int i = 0; i < run.targets.Count; i++)
            {
                if (slice.Elapsed.TotalSeconds >= meshRunSlice)
                {
                    undo.Pause();
                    yield return (float)i / run.targets.Count;
                    undo.Resume();
                    slice.Restart();
                }
                var e = run.targets[i];
                if (e.renderer != null) WriteLayers(run, e, i);
                key.Add(e.renderer != null ? LayerSourceMesh(e) : null, e.renderer);
                run.key = key.Value;
            }
        }

        // Every mesh the entry shows or saves through takes its colours, where it has the source's vertices.
        void WriteLayers(LayerApply run, MeshEntry e, int i)
        {
            var colors = run.colors[i];
            run.results++;
            if (SidecarStore.IsFbxPath(AssetDatabase.GetAssetPath(FbxMeshOf(e)))) run.inFbx++;
            foreach (var mesh in MeshesOf(e).Distinct())
            {
                if (mesh == null || colors == null || mesh.vertexCount != colors.Length) continue;
                if (run.writtenBy.TryGetValue(mesh, out int first))
                {
                    if (first != i && !SameColors(run.colors[first], colors))
                        run.conflicts.Add($"'{mesh.name}' ({NameOf(run.targets[first])} kept, {NameOf(e)} differs)");
                    // A mesh of the scene is known by each object that shows it.
                    if (first != i && !EditorUtility.IsPersistent(mesh)) KeepBeforeOf(mesh, e, run, first);
                    continue;
                }
                run.writtenBy[mesh] = i;
                Undo.RecordObject(mesh, ApplyLayersUndo);
                VertexChannels.SetColors(mesh, colors);
                EditorUtility.SetDirty(mesh);
                // The record is closed first: the revision is the one the mesh stays at.
                Undo.FlushUndoRecordObjects();
                appliedLayerMeshes[mesh] = EditorUtility.GetDirtyCount(mesh);
                KeepBeforeOf(mesh, e, run, i);
            }
        }

        static string NameOf(MeshEntry e) => e.renderer != null ? e.renderer.name : "deleted";

        void LayersApplied(LayerApply run, UiJobOutcome outcome)
        {
            int painted = run.writtenBy.Count;
            UvtLog.Info($"[Vertex Colors] Layers applied to {painted} mesh(es).");
            if (run.conflicts.Count > 0)
                UvtLog.Warn("[Vertex Colors] Shared meshes take one set of colours, the first object's: " + string.Join(", ", run.conflicts) +
                            ". Give those objects their own meshes to paint them apart.");
            if (painted > 0) KeepLayerBefore();
            // The colours read before Apply stand for the model still: it was not read again nor let go of meanwhile.
            bool same = ReferenceEquals(layerTargets, run.targets) && ReferenceEquals(layerModel, run.model);
            if (outcome != UiJobOutcome.Done)
            {
                applyOutcome = RunStopped(outcome, AppliedInPart(run.results, run.targets.Count));
                if (!same) return;
                // The preview is back on the model with the stack's colours, and a mesh that was written is read again.
                ShowLayerPreview();
                AskLayerCheck(true);
                return;
            }
            applyOutcome = run.conflicts.Count == 0 ? AppliedOutcome(run.results, run.inFbx)
                : (UiState.Warning, AppliedOutcome(run.results, run.inFbx).text + " Objects that share a mesh take the colours of the first of them: the Console names them.");
            // Applied to be seen under the model's own materials.
            layerPreviewAfterEdit |= layerPreviewOn;
            layerPreviewOn = false;
            if (!same) return;
            // The model read before Apply stays, under the meshes' new key: the stack keeps the colours it was worked out
            // from (Start from Existing, an Existing source, a channel mask). Read again after another tab, an Undo or a
            // restart, the meshes give the same colours (layerBefore), and after an Undo of the Apply their own.
            layerModelKey = run.key;
            layerResultMeshes = run.writtenBy.Values.Distinct().Count();
            layerChangedMeshes = 0;
            layerCarried = run.colors.ToList();
            layerChange = null;
        }

        // The colours target i was worked out from and the ones written into a mesh for it.
        void KeepBeforeOf(Mesh mesh, MeshEntry shownBy, LayerApply run, int i)
        {
            if (run.model == null || i >= run.model.meshes.Count) return;
            LayerBefore.Keep(ColourKeys(mesh, shownBy.renderer), run.model.meshes[i].colors, run.colors[i]);
            if (!EditorUtility.IsPersistent(mesh)) layerBeforeUnnamed.Add((mesh, shownBy.renderer));
        }

        // The stack's colours that a save puts into each file, with the ones they were worked out from. What Apply wrote is
        // kept already, and saved as it stands when the stack is not in use.
        void AskColours(AskedSave asked)
        {
            asked.coloursBefore = LayerBefore;
            asked.stackKey = stackKey ?? VertexColorStackStore.KeyOf(stackOwner, null);
            var seen = new HashSet<Mesh>();
            for (int i = 0; i < layerTargets.Count && i < layerModel.meshes.Count; i++)
            {
                var e = layerTargets[i];
                string path = AssetDatabase.GetAssetPath(e.fbxMesh);
                if (!asked.files.ContainsKey(path) || !IsSaveEntry(e)) continue;
                var keys = seen.Add(e.fbxMesh) ? ColourKeys(e.fbxMesh, e.renderer) : new List<string>();
                // An unsaved edit of the mesh takes the saved colours too (MeshAssetOperations.SyncSceneEditChannels).
                if (e.sceneEditMesh != null && e.sceneEditMesh.vertexCount == layerColors[i]?.Length)
                {
                    keys.AddRange(ColourKeys(e.sceneEditMesh, e.renderer));
                    asked.edits.Add((e.sceneEditMesh, e.renderer));
                }
                if (keys.Count > 0) asked.colours.Add((path, keys, layerModel.meshes[i].colors, layerColors[i]));
            }
        }

        // The files hold the stack now, each on its own: a save that reached only some of them leaves the others as they were.
        void LayersSaved(AskedSave asked, IReadOnlyList<string> saved)
        {
            var files = new HashSet<string>(saved, StringComparer.OrdinalIgnoreCase);
            bool same = asked.coloursBefore == null || asked.coloursBefore == layerBefore;
            bool any = false;
            foreach (var (file, keys, before, after) in asked.colours)
            {
                if (!files.Contains(file)) continue;
                asked.coloursBefore.Keep(keys, before, after);
                any = true;
            }
            if (any && same)
            {
                layerBeforeUnnamed.UnionWith(asked.edits);
                KeepLayerBefore();
            }
            else if (any) VertexColorStackStore.SaveColoursLater(StackFolder, asked.stackKey, asked.coloursBefore, IsLastingKey);
            if (!same) return;
            if (files.Count > 0 && files.Count >= asked.files.Count && asked.stackText == layerStackText)
            {
                // All of it is in the files: the model is its own colours again until the stack is changed or shown. A stack
                // changed while the save ran stays in use.
                appliedLayerMeshes.Clear();
                layerInUse = false;
                layerPreview.Restore();
            }
            // The import may have been read before this was known.
            if (any) ReadLayersAgain();
        }

        // Every mesh an entry shows or is saved through.
        IEnumerable<Mesh> MeshesOf(MeshEntry e)
        {
            yield return LayerSourceMesh(e);
            yield return e.originalMesh;
            yield return e.repackedMesh;
            yield return e.transferredMesh;
            yield return e.fbxMesh;
        }

        // The colours of the stack for a mesh, where they stand for the model; null otherwise.
        Color[] LayerColorsOf(Mesh mesh)
        {
            if (mesh == null || !LayerColorsReady) return null;
            if (!ReferenceEquals(layerColorsMapped, layerColors))
            {
                layerColorsMapped = layerColors;
                layerColorsByMesh.Clear();
                for (int i = 0; i < layerTargets.Count; i++)
                    foreach (var of in MeshesOf(layerTargets[i]))
                        if (of != null && layerColors[i] != null && !layerColorsByMesh.ContainsKey(of)) layerColorsByMesh.Add(of, layerColors[i]);
            }
            return layerColorsByMesh.TryGetValue(mesh, out var colors) && colors.Length == mesh.vertexCount ? colors : null;
        }

        // The colours a variant's stack starts from, by every mesh Apply writes for an entry: the ones the preview's stack
        // was worked out from, never what it wrote. While the model is not read, or out of date, the meshes that hold what
        // the stack wrote are read here; the others are left to their own colours.
        Dictionary<Mesh, Color[]> LayerStackInput(List<MeshEntry> entries)
        {
            var input = new Dictionary<Mesh, Color[]>();
            if (layerModel == null || layerTargets.Count != layerModel.meshes.Count ||
                layerModelKey != LayerTargetsKey(layerTargets))
            {
                if (LayerBefore.IsEmpty) return null;
                foreach (var e in entries)
                    foreach (var mesh in MeshesOf(e))
                        if (mesh != null && !input.ContainsKey(mesh) && LayerBefore.Start(ColourKeysOf(e, mesh),
                                ColoursOf(mesh), out var start, out _) == VertexColorsBefore.Held.Result) input[mesh] = start;
                return input;
            }
            for (int i = 0; i < layerTargets.Count; i++)
            {
                var e = layerTargets[i];
                var colors = layerModel.meshes[i].colors;
                int count = layerModel.meshes[i].VertexCount;
                foreach (var mesh in MeshesOf(e))
                    if (mesh != null && mesh.vertexCount == count && !input.ContainsKey(mesh)) input[mesh] = colors;
            }
            return input;
        }

        static Color[] ColoursOf(Mesh mesh)
        {
            var readable = MeshAccess.Readable(mesh, out bool isCopy);
            try { return readable.colors is { Length: > 0 } colours ? colours : null; }
            finally { if (isCopy && readable != null) UnityEngine.Object.DestroyImmediate(readable); }
        }

        static bool SameColors(Color[] a, Color[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        // The stack in use is what the preview shows and a save writes. Without it, what an earlier Apply wrote, while the mesh
        // stands as Apply left it.
        bool IsLayerSaveEntry(MeshEntry entry)
        {
            var mesh = LayerSourceMesh(entry);
            if (layerInUse) return LayerColorsOf(mesh) != null;
            return mesh != null && appliedLayerMeshes.TryGetValue(mesh, out int revision) && EditorUtility.GetDirtyCount(mesh) == revision;
        }
    }
}
