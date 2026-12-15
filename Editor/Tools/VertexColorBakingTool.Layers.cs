// VertexColorBakingTool.Layers.cs — the Baking tab's Vertices ▸ Colours: a stack of vertex colour layers
// (Editor/VertexPaint) edited in the sidebar, shown live on the model, applied to the meshes with Undo and
// saved to the FBX. A solid colour is the stack of one solid layer, the stack it starts with; a variant is a
// stack of its own, and a colour variant one of a single solid layer, its colour edited in the list. What the stack
// paints is checked, the meshes read and the colours put on the model in the editor ticks after a change, a few ms a
// tick (a level's root holds thousands of meshes), never in a frame of the window; the stack is worked out on a
// worker after each edit, an older run cancelled between two layers.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class VertexColorBakingTool
    {
        // ── The stack and what is being edited ──
        VertexColorStack layerStack = DefaultLayerStack();
        int selectedLayer;
        readonly Dictionary<VertexColorRamp, Gradient> rampGradients = new Dictionary<VertexColorRamp, Gradient>();

        // ── The model read for the stack, and its colours ──
        List<MeshEntry> layerTargets = new List<MeshEntry>();
        VertexPaintModel layerModel;
        long? layerModelKey;
        Color[][] layerColors;
        // The stack's colours are worked out for the stack as last edited.
        Task<Color[][]> layerTask;
        CancellationTokenSource layerCancel;
        List<MeshEntry> layerTaskTargets;
        bool layerDirty, layerFailed;
        // The check of what the stack paints or the read of its meshes in flight, a step at a time; a check asked for
        // (a change told, or the last one old enough); when the next check without a change is due.
        IEnumerator<bool> layerRead;
        bool layerCheckDue;
        double layerCheckAfter;
        // The next target the preview puts its colours on; -1 while none is being put.
        int layerPreviewNext = -1;

        // How often what the stack paints is checked while nothing tells of a change:
        // at least four times the last check's length apart. Reads/uploads share the preview scheduler.
        const double LayerRecheckSeconds = 1.0;

        // ── On the model ──
        bool layerPreviewOn = true;
        readonly List<(MeshFilter filter, MeshRenderer renderer, Mesh mesh, Material[] materials)> layerPreviewBackups =
            new List<(MeshFilter, MeshRenderer, Mesh, Material[])>();
        readonly Dictionary<MeshFilter, Mesh> layerPreviewClones = new Dictionary<MeshFilter, Mesh>();
        // The model's own mesh of each filter the preview holds: what a read of the hierarchy takes for it.
        readonly Dictionary<MeshFilter, Mesh> layerPreviewOwnMeshes = new Dictionary<MeshFilter, Mesh>();
        // Meshes Apply wrote the stack into, at their revision then: what Overwrite FBX saves.
        readonly Dictionary<Mesh, int> appliedLayerMeshes = new Dictionary<Mesh, int>();

        // One solid colour over the model: what a solid fill is, and the start of any stack.
        static VertexColorStack DefaultLayerStack() => VertexColorStack.Solid(Color.white);

        // The layer of a stack of one solid layer, whose colour the variant list edits in place; null otherwise.
        static VertexColorLayer SolidLayerOf(VertexColorStack stack)
            => stack?.layers != null && stack.layers.Count == 1 && stack.layers[0] != null &&
               stack.layers[0].source == VertexColorSourceKind.Solid ? stack.layers[0] : null;

        // ── Drawing ──

        void DrawLayers()
        {
            // What the stack paints is checked in the ticks after the frame, never in it.
            if (Event.current.type == EventType.Layout) AskLayerCheck(false);
            UiSection.Draw("Stack", DrawStackSection);
            UiSection.Gap();
            var layer = SelectedLayer;
            if (layer != null)
            {
                UiSection.Draw("Layer: " + layer.name, () => DrawLayerSettings(layer));
                UiSection.Gap();
            }
            UiSection.Draw("Result", DrawLayerResult);
            UiSection.Gap();
            UiSection.Draw("Variants", DrawLayerVariants);
            DrawVariantOffer();
        }

        // ── Variants: each a stack of its own, saved as an FBX of its own ──

        readonly List<VariantExportPipeline.Variant> layerVariants = new List<VariantExportPipeline.Variant>();

        void DrawLayerVariants()
        {
            int? remove = null, load = null;
            for (int i = 0; i < layerVariants.Count; i++)
            {
                var v = layerVariants[i];
                using (UiList.Row())
                {
                    v.suffix = EditorGUILayout.TextField(v.suffix, GUILayout.Width(UiFields.FieldWidth));
                    var solid = SolidLayerOf(v.stack);
                    if (solid != null)
                    {
                        solid.color = EditorGUILayout.ColorField(new GUIContent("", "The variant's colour: a stack of this one solid layer."),
                            solid.color, true, true, false, GUILayout.Width(UiTheme.RowWideButtonWidth));
                        v.color = solid.color;
                    }
                    else
                    {
                        int count = v.stack?.layers?.Count ?? 0;
                        GUILayout.Label(count == 1 ? "1 layer" : $"{count} layers", EditorStyles.miniLabel);
                    }
                    GUILayout.FlexibleSpace();
                    if (UiActions.Row("Edit", "Put this variant's stack in the editor above (the stack there now is replaced).",
                            UiTheme.RowWideButtonWidth)) load = i;
                    if (UiActions.Row("−", "Remove this variant.", UiTheme.RowIconButtonWidth, UiRole.Danger)) remove = i;
                }
                layerVariants[i] = v;
            }
            if (load.HasValue)
            {
                layerStack = layerVariants[load.Value].stack.Clone();
                selectedLayer = layerStack.layers.Count - 1;
                rampGradients.Clear();
                RequestLayers();
            }
            if (remove.HasValue) layerVariants.RemoveAt(remove.Value);

            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Add Stack as Variant", "Keep a copy of the stack above as a variant: its own FBX and Prefab Variant on export."))
                    layerVariants.Add(new VariantExportPipeline.Variant
                    {
                        suffix = $"Variant{layerVariants.Count + 1}",
                        stack = layerStack.Clone(),
                        color = SolidLayerOf(layerStack)?.color ?? Color.white,
                    });
                if (UiActions.Button("Add Colour Variant", "A variant of one solid colour over the model: pick its colour in the list."))
                {
                    var color = layerVariants.Count > 0 ? layerVariants[layerVariants.Count - 1].color : Color.white;
                    layerVariants.Add(new VariantExportPipeline.Variant
                    {
                        suffix = $"Variant{layerVariants.Count + 1}",
                        stack = VertexColorStack.Solid(color),
                        color = color,
                    });
                }
            }

            if (layerVariants.Count == 0)
            {
                UiStatus.Note("No variants yet. Add the stack as one, change it, add again, or add plain colours: each is saved as its own FBX.");
                return;
            }
            string fbxPath = ctx?.SourceFbxPath;
            string baseName = !string.IsNullOrEmpty(fbxPath) ? System.IO.Path.GetFileNameWithoutExtension(fbxPath) : "(no FBX)";
            UiStatus.Note("Writes " + string.Join(", ", layerVariants.Select(v => $"{baseName}_{v.suffix}.fbx")) +
                ", and for a prefab's instance a Prefab Variant of that prefab showing each FBX. Collision meshes are skipped; a file there is overwritten.");
            if (UiActions.Primary("Export Variants", "Work out each variant's stack on copies of the meshes and write its FBX next to the source.",
                    UiJob.BusyReason))
                Later(() => ExecuteBakeAndExportVariants(layerVariants));
        }

        VertexColorLayer SelectedLayer =>
            selectedLayer >= 0 && selectedLayer < layerStack.layers.Count ? layerStack.layers[selectedLayer] : null;

        void DrawStackSection()
        {
            EditorGUI.BeginChangeCheck();
            layerStack.startFromExisting = UiFields.Check("Start from Existing",
                "Start from the colours the meshes carry (white where they carry none); otherwise from the base colour.",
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
                    string label = (i == selectedLayer ? "▸ " : "") + l.name + "  ·  " + l.blend + (l.opacity < 1f ? $" {l.opacity:P0}" : "");
                    if (GUILayout.Button(new GUIContent(label, "Edit this layer."), EditorStyles.label))
                        selectedLayer = i;
                    GUILayout.FlexibleSpace();
                    if (UiActions.Row("▲", "Move the layer up: over the one above it.", UiTheme.RowIconButtonWidth, UiRole.Neutral,
                            i == layerStack.layers.Count - 1 ? "It is the top layer." : null)) up = i;
                    if (UiActions.Row("▼", "Move the layer down: under the one below it.", UiTheme.RowIconButtonWidth, UiRole.Neutral,
                            i == 0 ? "It is the bottom layer." : null)) down = i;
                    if (UiActions.Row("−", "Remove the layer.", UiTheme.RowIconButtonWidth, UiRole.Danger)) remove = i;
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
            if (EditorGUI.EndChangeCheck()) RequestLayers();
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

            layer.source = UiFields.Choice("Fill", "What the layer fills with: one colour, a field through a ramp, a palette, the colours there.", layer.source);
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
            if (EditorGUI.EndChangeCheck()) RequestLayers();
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
                UiActions.Chip(ref lightmap, "Lightmap", "The baked lightmap at the vertex's lightmap UV (UV2), for lightmapped objects; a Subtractive mixed light is then not counted twice.");
                GUILayout.FlexibleSpace();
                layer.lightParts = (direct ? VertexLightParts.Direct : 0) | (ambient ? VertexLightParts.Ambient : 0) |
                                   (probes ? VertexLightParts.Probes : 0) | (lightmap ? VertexLightParts.Lightmap : 0);
            }
            layer.lightExposure = Mathf.Max(0f, UiFields.Float("Exposure", "The light times this; 1 keeps the scene's values (linear, may pass 1).", layer.lightExposure));
            if (!string.IsNullOrEmpty(layerLightingSummary)) UiStatus.Note(layerLightingSummary);
            if (UiActions.Button("Read Lights Again", "Read the scene's lights, ambient, lightmaps and probes again, after a change in the scene or a new bake.",
                    UiRole.Check, layerModel == null ? "Wait for the meshes to be read." : null))
            {
                layerModel.lighting = null;
                layerLightingSummary = null;
                RequestLayers();
            }
        }

        void DrawRamp(VertexColorRamp ramp, string label, string tooltip)
        {
            if (!rampGradients.TryGetValue(ramp, out var gradient) || gradient == null)
                rampGradients[ramp] = gradient = ramp.ToGradient();
            EditorGUI.BeginChangeCheck();
            gradient = UiFields.Ramp(label, tooltip, gradient);
            if (!EditorGUI.EndChangeCheck()) return;
            rampGradients[ramp] = gradient;
            ramp.stops = VertexColorRamp.FromGradient(gradient).stops;
        }

        static void DrawPalette(VertexColorLayer layer)
        {
            layer.paletteBy = UiFields.Choice("By", "Element: a random colour of the palette per connected piece, the same on every LOD. Submesh and Mesh: the palette in order.", layer.paletteBy);
            if (layer.paletteBy == VertexColorPaletteBy.Element)
                layer.paletteSeed = UiFields.Int("Seed", "Another seed deals the colours to the pieces again.", layer.paletteSeed);
            layer.palette ??= new List<Color>();
            int? remove = null;
            for (int i = 0; i < layer.palette.Count; i++)
                using (new EditorGUILayout.HorizontalScope())
                {
                    layer.palette[i] = UiFields.Colour("Colour " + (i + 1), "A colour of the palette.", layer.palette[i]);
                    if (UiActions.Row("−", "Remove this colour.", UiTheme.RowIconButtonWidth, UiRole.Danger,
                            layer.palette.Count <= 1 ? "A palette keeps one colour." : null)) remove = i;
                }
            if (remove.HasValue) layer.palette.RemoveAt(remove.Value);
            if (UiActions.Button("Add Colour", "Another colour in the palette."))
                layer.palette.Add(layer.palette.Count > 0 ? layer.palette[layer.palette.Count - 1] : Color.white);
        }

        static int DrawSubmeshes(int bits)
        {
            string text = bits == -1 ? "" : string.Join(", ", Enumerable.Range(0, 32).Where(s => (bits & (1 << s)) != 0));
            string edited = UiFields.Text("Submeshes", "The submeshes the layer reaches, as 0, 2; empty reaches every submesh.", text);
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
                string title = "Mask " + (i + 1) + ": " + term.field.kind + (term.enabled ? "" : " (off)");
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

        // A field's kind and settings, then its shape in a fold.
        static void DrawField(VertexColorField field, string shapeFold)
        {
            field.kind = UiFields.Choice("Field", "What the value at a vertex is read from.", field.kind);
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
                    field.seed = UiFields.Int("Seed", "Another pattern.", field.seed);
                    break;
                case VertexColorFieldKind.Element:
                    field.seed = UiFields.Int("Seed", "Another random value per piece.", field.seed);
                    break;
                case VertexColorFieldKind.Channel:
                    field.channel = UiFields.Choice("Channel", "The colour or UV component read.", field.channel);
                    break;
                case VertexColorFieldKind.Facing:
                    field.direction = UiFields.Vector("Direction", "1 where the surface faces it, 0 where it faces away.", field.direction);
                    break;
            }
            if (!UiSection.Fold(shapeFold, "Shape", false, ShapeSummary(field))) return;
            UiFields.Range("In Range", "The part of the field stretched to 0..1.", ref field.inMin, ref field.inMax, -1f, 2f, whole: false);
            field.repeat = Mathf.Max(0.01f, UiFields.Float("Repeat", "How many times the field runs over its range: with Repeat or Ping-Pong, stripes and bands.", field.repeat));
            field.wrap = UiFields.Choice("Wrap", "Past 1: held (Clamp), starting again (Repeat) or turning back (Ping-Pong).", field.wrap);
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

        static string ShapeSummary(VertexColorField f)
        {
            var parts = new List<string>();
            if (!Mathf.Approximately(f.repeat, 1f)) parts.Add($"×{f.repeat:0.##} {f.wrap}");
            if (f.cut != VertexColorCut.Smooth) parts.Add(f.cut.ToString());
            if (f.invert) parts.Add("inverted");
            return parts.Count == 0 ? null : string.Join(", ", parts);
        }

        static void DrawBlur(VertexColorBlur blur, string what)
        {
            blur.edgePasses = UiFields.IntSlider("Edge Passes", "Blur " + what + " along the mesh's edges, this many passes.", blur.edgePasses, 0, 20);
            if (blur.edgePasses > 0)
            {
                blur.edgeStrength = UiFields.Slider("Edge Strength", "How far a pass moves a vertex to its neighbours' mean.", blur.edgeStrength, 0f, 1f);
                blur.crossHardEdges = UiFields.Check("Cross Hard Edges", "The edge blur crosses hard edges.", blur.crossHardEdges);
                blur.crossUvSeams = UiFields.Check("Cross UV Seams", "The edge blur crosses UV seams.", blur.crossUvSeams);
            }
            blur.spacePasses = UiFields.IntSlider("Space Passes", "Blur " + what + " in space, this many passes: crosses every seam and gap.", blur.spacePasses, 0, 20);
            if (blur.spacePasses > 0)
            {
                blur.spaceStrength = UiFields.Slider("Space Strength", "How far a pass moves a vertex to the mean around it.", blur.spaceStrength, 0f, 1f);
                blur.spaceRadius = UiFields.Float("Space Radius", "How far around a vertex the space blur reaches, in model units.", blur.spaceRadius);
            }
        }

        static string BlurSummary(VertexColorBlur blur)
        {
            if (blur == null || !blur.IsOn) return "off";
            var parts = new List<string>();
            if (blur.edgePasses > 0) parts.Add(blur.edgePasses + " along edges");
            if (blur.spacePasses > 0) parts.Add(blur.spacePasses + " in space");
            return string.Join(", ", parts);
        }

        void DrawLayerResult()
        {
            int vertices = layerModel?.meshes.Sum(m => m.VertexCount) ?? 0;
            if (layerTargets.Count == 0)
                UiStatus.Line(UiState.Warning, "No mesh to paint: include a mesh that is not collision.");
            else if (layerFailed)
                UiStatus.Line(UiState.Error, "The stack could not be worked out: the Console says why.");
            else if (layerTask != null || layerDirty || layerRead != null)
                UiStatus.Line(UiState.Running, $"Working out {layerTargets.Count} mesh(es), {vertices:N0} vertices…");
            else if (layerColors != null)
                UiStatus.Line(UiState.Ok, $"{layerTargets.Count} mesh(es), {vertices:N0} vertices.");

            bool on = UiFields.Check("Show on Model", "Show the stack on the model as you edit. Nothing is written until Apply.", layerPreviewOn);
            if (on != layerPreviewOn)
            {
                layerPreviewOn = on;
                if (on) ShowLayerPreview(); else RestoreLayerPreview();
            }
            string blocked = layerColors == null || layerTask != null || layerDirty || layerRead != null || layerCheckDue
                ? "Wait for the stack to be worked out." : UiJob.BusyReason;
            if (UiActions.Button("Apply to Mesh", "Write the stack into the meshes' vertex colours, with Undo. Overwrite FBX saves it.", UiRole.Apply, blocked))
                ApplyLayers();
        }

        // ── The model and the work ──

        // The meshes the stack paints: the included, non-collision meshes with a filter.
        bool IsLayerTarget(MeshEntry e) => e != null && e.include && e.renderer != null && e.meshFilter != null && LayerSourceMesh(e) != null &&
                                           !MeshNaming.IsCollision(e.renderer.name);

        Mesh LayerSourceMesh(MeshEntry e) => ctx?.Assets?.GetResultMesh(e) ?? e.originalMesh ?? e.fbxMesh;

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
                Mix(root != null ? root.GetInstanceID() : 0);
            }

            internal void Add(Mesh mesh, Renderer renderer)
            {
                // A mesh or an object deleted since it was listed counts as a change.
                if (mesh == null || renderer == null) { Mix(0); Mix(0); Mix(0); Mix(0); return; }
                Mix(mesh.GetInstanceID());
                Mix(EditorUtility.GetDirtyCount(mesh));
                Mix(renderer.GetInstanceID());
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
            double now = EditorApplication.timeSinceStartup;
            layerCheckAfter = now + Math.Max(LayerRecheckSeconds, 4 * (now - started));
            if (key.Value == layerModelKey) yield break;
            RestoreLayerPreview();
            layerTargets = targets;
            layerModelKey = key.Value;
            layerModel = null;
            layerColors = null;
            RequestLayers();
        }

        Transform LayerModelRoot() => LayerModelRoot(layerTargets);

        Transform LayerModelRoot(List<MeshEntry> targets)
        {
            if (hierarchyMode && hierarchyRoot != null) return hierarchyRoot.transform;
            if (ctx?.LodGroup != null) return ctx.LodGroup.transform;
            var first = targets.FirstOrDefault()?.renderer;
            return first != null ? first.transform.root : null;
        }

        // The meshes of the targets in the model's frame, one a step; then the stack is worked out on a worker.
        IEnumerator<bool> LayerRunSteps()
        {
            layerDirty = false;
            layerFailed = false;
            var targets = layerTargets;
            if (targets.Count == 0) { layerColors = null; yield break; }
            if (layerModel == null)
            {
                var root = LayerModelRoot(targets);
                var meshes = new List<VertexPaintMesh>(targets.Count);
                for (int i = 0; i < targets.Count; i++)
                {
                    // A check took other targets meanwhile: their own run follows.
                    if (targets != layerTargets) yield break;
                    // Taken at each read with the renderer's own: a root moved between two reads moves both.
                    var worldToModel = root != null ? root.worldToLocalMatrix : Matrix4x4.identity;
                    var mesh = ReadLayerTarget(targets[i], worldToModel, i);
                    if (mesh == null) yield break;
                    meshes.Add(mesh);
                    yield return true;
                }
                layerModel = new VertexPaintModel(meshes);
            }
            StartLayerTask();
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

        UiPreviewScheduler.Work layerUpdateWork;

        void HookLayerUpdate()
        {
            layerUpdateWork ??= new UiPreviewScheduler.Work(LayerUpdate);
            if (!layerUpdateWork.IsScheduled) layerUpdateWork.Schedule();
        }

        void UnhookLayerUpdate() => layerUpdateWork?.Cancel();

        // From the editor update, a few ms a tick: takes a finished run's colours, checks what the stack paints when
        // asked, reads the meshes and starts the next run for the stack as edited, puts the colours on the model.
        UiPreviewScheduler.Result LayerUpdate(long until)
        {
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
                        layerPreviewNext = -1;
                    }
                }
                bool more = LayerBusy || layerCheckDue || layerDirty && shown && bakeKind == BakeKind.Layers;
                if (!more) UnhookLayerUpdate();
                // The sidebar's line changes when a read, a run or the preview ends.
                if (busy != LayerBusy) Repaint();
                if (!more) return UiPreviewScheduler.Result.Done;
                return layerRead != null || layerPreviewNext >= 0 || layerTask == null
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
                try { failed?.Dispose(); RestoreLayerPreview(); }
                finally { if (layerTask != null) HookLayerUpdate(); } // still observe its completion and release its token
                throw;
            }
        }

        bool LayerBusy => layerRead != null || layerPreviewNext >= 0 || layerTask != null;

        // The layers' work until the tick's share is spent: a check asked for, else the next run's read, then the preview.
        void StepLayers(long until)
        {
            if (layerRead == null && layerCheckDue)
            {
                layerCheckDue = false;
                layerRead = LayerCheckSteps();
            }
            if (layerRead == null && layerDirty && layerTask == null) layerRead = LayerRunSteps();
            while (layerRead != null && Stopwatch.GetTimestamp() < until)
                if (!layerRead.MoveNext()) layerRead = null;
            while (layerRead == null && layerPreviewNext >= 0 && Stopwatch.GetTimestamp() < until)
                StepLayerPreview();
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
                RestoreLayerPreview();
                UvtLog.Error("[Vertex Colors] The layer stack failed: " + task.Exception?.GetBaseException().Message);
            }
            else if (!task.IsCanceled && task.Result != null && layerTaskTargets == layerTargets && !layerDirty)
            {
                layerFailed = false;
                layerColors = task.Result;
                if (layerPreviewOn) ShowLayerPreview();
            }
            Repaint();
        }

        VertexPaintMesh ReadLayerMesh(MeshEntry e, Mesh source, Matrix4x4 worldToModel, int index)
            => VertexPaintMesh.Read(source, worldToModel * e.renderer.transform.localToWorldMatrix, hierarchyMode ? 0 : e.lodIndex, index);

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
            if (stack.NeedsLighting && layerModel.lighting == null) CaptureLayerLighting();
            var model = layerModel;
            var cancel = new CancellationTokenSource();
            var token = cancel.Token;
            layerCancel = cancel;
            layerTaskTargets = layerTargets;
            layerTask = Task.Run(() => VertexColorStackEval.Evaluate(stack, model, () => token.IsCancellationRequested), token);
        }

        // The scene's light for the model as read (main thread): lights, ambient, shadow casters around the
        // model, each renderer's lightmap and light probe. Read again by Read Lights Again or a new model.
        void CaptureLayerLighting()
        {
            try
            {
                var renderers = layerTargets.Select(e => e.renderer).ToList();
                var lighting = VertexSceneLighting.Capture(LayerModelRoot(), renderers, layerModel);
                layerModel.lighting = lighting;
                layerLightingSummary = lighting?.Summary ?? "No root to light: the Lighting fill is black.";
            }
            catch (Exception ex)
            {
                layerLightingSummary = "The scene's light could not be read: " + ex.Message;
                UvtLog.Error("[Vertex Colors] " + layerLightingSummary);
            }
        }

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
            RestoreLayerPreview();
            layerModel = null;
            layerModelKey = null;
            layerColors = null;
            layerDirty = false;
            layerFailed = false;
            layerTargets = new List<MeshEntry>();
        }

        // ── On the model ──

        bool CanShowLayerPreview => shown && layerPreviewOn && bakeKind == BakeKind.Layers && layerColors != null &&
                                    layerColors.Length == layerTargets.Count;

        // The colours go on the model in the ticks after this one, a few meshes a tick (LayerUpdate).
        void ShowLayerPreview()
        {
            if (!CanShowLayerPreview) return;
            layerPreviewNext = 0;
            HookLayerUpdate();
        }

        // One target's colours on the model: its clone made the first time, in place of its mesh, under the preview material.
        void StepLayerPreview()
        {
            if (!CanShowLayerPreview || layerPreviewNext >= layerTargets.Count)
            {
                layerPreviewNext = -1;
                SceneView.RepaintAll();
                return;
            }
            int i = layerPreviewNext++;
            var e = layerTargets[i];
            var filter = e.meshFilter;
            var renderer = e.renderer as MeshRenderer;
            var colors = layerColors[i];
            if (filter == null || renderer == null || colors == null) return;
            if (!layerPreviewClones.TryGetValue(filter, out var clone) || clone == null)
            {
                var source = LayerSourceMesh(e);
                if (source == null) return;
                var readable = MeshAccess.Readable(source, out bool isCopy);
                clone = isCopy ? readable : UnityEngine.Object.Instantiate(source);
                clone.hideFlags = HideFlags.HideAndDontSave;
                layerPreviewClones[filter] = clone;
                layerPreviewBackups.Add((filter, renderer, filter.sharedMesh, renderer.sharedMaterials));
                layerPreviewOwnMeshes[filter] = filter.sharedMesh;
                filter.sharedMesh = clone;
                LayerPreviewOwner(this, true);
                renderer.sharedMaterials = Enumerable.Repeat(PreviewMaterial(), renderer.sharedMaterials.Length).ToArray();
            }
            if (clone.vertexCount == colors.Length) clone.colors = colors;
        }

        // The model's own meshes go back at once (a save or another preview needs them now); the clones are destroyed
        // in the ticks after, a few a tick: a level's thousands took 100–200 ms in one call.
        void RestoreLayerPreview()
        {
            layerPreviewNext = -1;
            if (layerPreviewBackups.Count == 0 && layerPreviewClones.Count == 0) return;
            // Only what is still the preview's goes back: a mesh or a material slot the user assigned
            // meanwhile stays.
            foreach (var (filter, renderer, mesh, materials) in layerPreviewBackups)
            {
                if (filter == null) continue;
                if (layerPreviewClones.TryGetValue(filter, out var clone) && filter.sharedMesh == clone)
                    filter.sharedMesh = mesh;
                if (renderer != null)
                    renderer.sharedMaterials = PreviewSafetyGuard.MaterialsForWrite(renderer, materials, previewMaterial);
            }
            layerPreviewBackups.Clear();
            layerPreviewOwnMeshes.Clear();
            foreach (var clone in layerPreviewClones.Values)
                if (clone != null) DestroyCloneLater(clone);
            layerPreviewClones.Clear();
            LayerPreviewOwner(this, false);
            SceneView.RepaintAll();
        }

        // The filter's mesh, or the model's own under the preview's clone: what the hierarchy's list reads.
        Mesh ModelMeshOf(MeshFilter filter)
        {
            var mesh = filter.sharedMesh;
            return mesh != null && layerPreviewClones.TryGetValue(filter, out var clone) && clone == mesh &&
                   layerPreviewOwnMeshes.TryGetValue(filter, out var own) ? own : mesh;
        }

        // A clone out of the filters: its caches are told now, the mesh destroyed a few a tick (UiDestroyLater).
        static void DestroyCloneLater(Mesh clone)
        {
            VertexChannels.RaiseChanged(clone);
            UiDestroyLater.Destroy(clone);
        }

        // While its clones stand in the MeshFilters the tab is listed in PreviewMeshSwaps: a scene or prefab save,
        // a scene closing, play mode and the hub's rebuild after Undo put the model's own meshes back first, so
        // no clone is saved or read as the model's mesh; the preview comes back after the save's own delayed
        // steps, where its colours still hold.
        static void LayerPreviewOwner(VertexColorBakingTool tool, bool on)
        {
            if (on) PreviewMeshSwaps.Register(tool, tool.RestoreLayerPreviewFor, tool.CollectLayerMaterialLayers);
            else PreviewMeshSwaps.Unregister(tool);
        }

        // The authored slots under the preview material, so a material inspection reads them, not the preview.
        void CollectLayerMaterialLayers(Renderer renderer, List<PreviewSafetyGuard.MaterialLayer> layers)
        {
            foreach (var (filter, own, _, materials) in layerPreviewBackups)
                if (filter != null && own == renderer)
                    layers.Add(new PreviewSafetyGuard.MaterialLayer(previewMaterial, materials));
        }

        // showAgain: a save or play mode puts the preview back afterwards; another preview taking the
        // model (the hub's Checker, Shells or Lightmap view, its rebuild after Undo) does not.
        void RestoreLayerPreviewFor(bool showAgain)
        {
            RestoreLayerPreview();
            if (showAgain && layerPreviewOn) EditorApplication.delayCall += ShowLayerPreviewAfterSave;
        }

        // A save's own delayed steps (FbxSceneSaveGuard's Resume puts the scene edits' working meshes back) run
        // in the same delayed batch: the preview waits one batch more so its backups hold those meshes.
        void ShowLayerPreviewAfterSave() => EditorApplication.delayCall += ShowLayerPreview;

        // ── Apply ──

        void ApplyLayers()
        {
            if (layerColors == null || layerColors.Length != layerTargets.Count) return;
            // An object deleted since the check: nothing is written, what the stack paints is checked again.
            if (layerTargets.Any(e => e.renderer == null))
            {
                AskLayerCheck(true);
                UvtLog.Warn("[Vertex Colors] An object the stack paints was deleted: the stack is worked out again, then Apply.");
                Repaint();
                return;
            }
            // An object moved or a mesh edited since the last check (they run a second or more apart): the colours
            // were worked out for the old model, so nothing is written and the stack is worked out again first.
            if (LayerTargetsKey(layerTargets) != layerModelKey)
            {
                AskLayerCheck(true);
                UvtLog.Warn("[Vertex Colors] The objects the stack paints changed since it was worked out: it is worked out again, then Apply.");
                Repaint();
                return;
            }
            RestoreLayerPreview();
            appliedLayerMeshes.Clear();
            int painted = 0;
            // A mesh several objects share holds one set of colours: the first object's is written, and a
            // later object whose result differs (a palette by mesh, a ramp across instances) is named.
            var writtenBy = new Dictionary<Mesh, int>();
            var conflicts = new List<string>();
            for (int i = 0; i < layerTargets.Count; i++)
            {
                var e = layerTargets[i];
                var colors = layerColors[i];
                // Every mesh the entry shows or saves through, where it has the source's vertices.
                foreach (var mesh in new[] { LayerSourceMesh(e), e.originalMesh, e.repackedMesh, e.transferredMesh, e.fbxMesh }.Distinct())
                {
                    if (mesh == null || colors == null || mesh.vertexCount != colors.Length) continue;
                    if (writtenBy.TryGetValue(mesh, out int first))
                    {
                        if (first != i && !SameColors(layerColors[first], colors))
                            conflicts.Add($"'{mesh.name}' ({layerTargets[first].renderer.name} kept, {e.renderer.name} differs)");
                        continue;
                    }
                    writtenBy[mesh] = i;
                    Undo.RecordObject(mesh, "Apply Vertex Colour Layers");
                    VertexChannels.SetColors(mesh, colors);
                    EditorUtility.SetDirty(mesh);
                    appliedLayerMeshes[mesh] = EditorUtility.GetDirtyCount(mesh);
                    painted++;
                }
            }
            UvtLog.Info($"[Vertex Colors] Layers applied to {painted} mesh(es).");
            if (conflicts.Count > 0)
                UvtLog.Warn("[Vertex Colors] Shared meshes take one set of colours, the first object's: " + string.Join(", ", conflicts) +
                            ". Give those objects their own meshes to paint them apart.");
            // The stack keeps the colours it was worked out from: the model read before Apply stays, under the
            // meshes' new key, so the stack is not laid a second time over its own result (Start from Existing,
            // an Existing source, a channel mask). An Undo of the Apply changes the key again and reads the
            // meshes as they are then.
            layerModelKey = LayerTargetsKey(layerTargets);
            if (layerPreviewOn) ShowLayerPreview();
            Repaint();
        }

        // The colours the stack was worked out from, by every mesh Apply writes for a target, while the model
        // read before an Apply is still the one in use: a variant then starts from them, as the preview does,
        // and not from the applied result. Null when the model was not read or is out of date.
        Dictionary<Mesh, Color[]> LayerStackInput()
        {
            if (layerModel == null || layerTargets.Count != layerModel.meshes.Count ||
                layerModelKey != LayerTargetsKey(layerTargets)) return null;
            var input = new Dictionary<Mesh, Color[]>();
            for (int i = 0; i < layerTargets.Count; i++)
            {
                var e = layerTargets[i];
                var colors = layerModel.meshes[i].colors;
                int count = layerModel.meshes[i].VertexCount;
                foreach (var mesh in new[] { LayerSourceMesh(e), e.originalMesh, e.repackedMesh, e.transferredMesh, e.fbxMesh })
                    if (mesh != null && mesh.vertexCount == count && !input.ContainsKey(mesh)) input[mesh] = colors;
            }
            return input;
        }

        static bool SameColors(Color[] a, Color[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        bool IsLayerSaveEntry(MeshEntry entry)
        {
            var mesh = ctx.Assets.GetResultMesh(entry);
            return mesh != null && appliedLayerMeshes.TryGetValue(mesh, out int revision) && EditorUtility.GetDirtyCount(mesh) == revision;
        }
    }
}
