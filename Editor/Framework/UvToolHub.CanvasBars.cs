// UvToolHub.CanvasBars.cs — the two bars of the canvas: what it shows, over it (LODs, UV
// channel, spot, zoom), and how, under it (fill, wire, the preview on the model).
//
// Their words are short, so every one has a tooltip and a name the guide knows it by
// (UiToolbar); what they say in full stands in the guide's page about the window.
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    public partial class UvToolHub
    {
        // ── Over the canvas ──

        readonly UiToolbarRows canvasRows = new UiToolbarRows();

        /// <summary>
        /// What is shown (the level, the UV channel, the picked island) and how it is looked at (light, floor, zoom).
        /// On one row where the canvas holds them all, else on as many as they need: a row cut at the window's edge
        /// would hide its last buttons.
        /// </summary>
        void DrawCanvasToolbar(float width)
        {
            canvasRows.Begin(width);
            DrawLodButtons();
            canvasRows.Next();
            DrawUvChannelToggle();
            canvasRows.Next();
            DrawSpotControls();
            canvasRows.Next();
            DrawViewControls();
            canvasRows.Next();
            DrawToolExtras();
            DrawSavedUv2Reset();
            if (canvasRows.End()) Repaint();
        }

        // The LOD row shared by the UV and 3D canvas toolbars. A narrow canvas has no room for all of it: each button may
        // begin a further row, so that none of them is cut.
        void DrawLodButtons()
        {
            if (ctx.LodCount <= 0) return;
            for (int i = 0; i < ctx.LodCount; i++)
            {
                if (i > 0) canvasRows.Next();
                bool source = i == ctx.SourceLodIndex;
                using (Chosen(ctx.PreviewLod == i))
                    if (UiToolbar.Button(source ? "LOD" + i + "(S)" : "LOD" + i, source
                            ? "Show LOD" + i + " in the canvas, and hold the Scene view on it. (S) marks the source: the level the other levels are made from."
                            : "Show LOD" + i + " in the canvas, and hold the Scene view on it (Auto lets it switch by distance again).", 58f))
                        SetPreviewLod(i);
            }
            if (ctx.LodGroup != null && ctx.LodCount > 1)
            {
                canvasRows.Next();
                using (Chosen(!ctx.SceneLodHeld))
                    if (UiToolbar.Button("Auto", "Let the Scene view switch the levels by distance again, as the game does. A press on a level holds it there. "
                            + "The canvas goes on showing the level chosen.", 40f))
                        ctx.HoldSceneLod(-1);
            }

            canvasRows.Next();
            GUILayout.Space(8);
            Rect line = GUILayoutUtility.GetRect(1, 18, GUILayout.Width(1));
            EditorGUI.DrawRect(line, UiTheme.StateColor(UiState.NotRun));
            GUILayout.Space(4);
            GUILayout.Label(new GUIContent("▲ " + UiNumber.Count(ShownTriangles()), "Triangles of what the canvas shows."), TriangleCountStyle, GUILayout.Width(72));
            GUILayout.Space(4);
        }

        static readonly UiStyle triangleCountStyle = new UiStyle(() => new GUIStyle(EditorStyles.toolbarButton)
        {
            normal = { textColor = UiTheme.StateColor(UiState.Ok) },
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter,
        });
        static GUIStyle TriangleCountStyle => triangleCountStyle.Value;

        // The button of a row that is chosen stands in the primary colour.
        static UiActions.TintScope Chosen(bool on) => new UiActions.TintScope(on ? UiRole.Primary : UiRole.Neutral);

        void DrawViewControls()
        {
            if (canvas3D || UseGeometry2D) {
                viewport.Lit = UiToolbar.Toggle(viewport.Lit, "Lit", "Light the model, or show its colours flat.", 30f);
                viewport.ShowGrid = UiToolbar.Toggle(viewport.ShowGrid, canvas3D ? "Floor" : "Grid", "Show or hide the reference grid in the preview.", 40f);
                if (canvas3D) {
                    viewport.Up = (MeshViewport3D.UpAxis)EditorGUILayout.Popup((int)viewport.Up, UpAxisLabels,
                        EditorStyles.toolbarPopup, GUILayout.Width(60));
                    UiLandmarks.MarkLast("Up axis", "Which axis of the model points up in the 3D view.");
                }
                canvasRows.Next();
                if (UiToolbar.Button("Frame", "Bring the whole model into view (F over the canvas).", 44f)) viewport.FrameContent();
            }
            else {
                // Dragged by its logarithm: twice as near is the same way along the bar everywhere.
                float zoom = Mathf.Log(Mathf.Max(MinZoom, canvas.Zoom));
                if (UiToolbar.Bar(ref zoom, Mathf.Log(MinZoom), Mathf.Log(MaxZoom), "Zoom " + UiNumber.Of(canvas.Zoom, "0.##"), "Zoom",
                        "Zoom of the UV view. Drag. The mouse wheel over the view does the same; the middle button moves the view.", 80f, UiTheme.ToolbarBarFill)) {
                    canvas.Zoom = Mathf.Exp(zoom);
                    Repaint();
                }
                if (UiToolbar.Button("Fit", "Bring the whole UV layout into view (F over the canvas).", 28f)) canvas.FitToUvBounds(ctx);
            }
        }

        const float MinZoom = .01f, MaxZoom = 20f;

        static readonly GUIContent[] UpAxisLabels = {
            new GUIContent("X Up", "Use X as vertical for the perspective camera and floor."),
            new GUIContent("Y Up", "Use Y as vertical for the perspective camera and floor (Unity convention)."),
            new GUIContent("Z Up", "Use Z as vertical for the perspective camera and floor (3ds Max convention).")
        };

        long shownTrianglesKey = long.MinValue, shownTriangles;

        /// <summary>The triangles of the meshes shown, a tab's own (the collision alone) as the model's, so that the count
        /// agrees with the bar under the canvas. Counted again only when the meshes or the context's version change: counted
        /// on every event, a level root's 18,493 meshes took a toolbar 30 ms.</summary>
        long ShownTriangles()
        {
            long key;
            unchecked {
                key = (long)ctx.PreviewCacheVersion * 31 + viewportItems.Count;
                foreach (var item in viewportItems)
                    key = key * 31 + (ReferenceEquals(item.mesh, null) ? 0 : item.mesh.SessionId());
            }
            if (key == shownTrianglesKey) return shownTriangles;
            long triangles = 0;
            foreach (var item in viewportItems)
                if (item.mesh != null) triangles += KeptTriangles(item.mesh);
            if (meshTriangles.Count > 4 * viewportItems.Count + 1024) meshTriangles.Clear();
            shownTrianglesKey = key; shownTriangles = triangles;
            return triangles;
        }

        // A mesh's count is kept while the context's version stands, so a new selection counts only its new meshes.
        long KeptTriangles(Mesh mesh)
        {
            if (meshTrianglesVersion != ctx.PreviewCacheVersion) { meshTriangles.Clear(); meshTrianglesVersion = ctx.PreviewCacheVersion; }
            int id = mesh.SessionId();
            if (!meshTriangles.TryGetValue(id, out long count)) meshTriangles[id] = count = MeshInspection.TriangleCount(mesh);
            return count;
        }

        readonly Dictionary<int, long> meshTriangles = new Dictionary<int, long>();
        int meshTrianglesVersion = int.MinValue;

        void DrawUvChannelToggle()
        {
            bool first = true;
            for (int channel = 0; channel < 8; channel++)
            {
                if (!canvas.HasPreviewChannel(ctx, channel)) continue;
                if (!first) canvasRows.Next();
                first = false;
                bool active = ctx.PreviewUvChannel == channel;
                using (Chosen(active))
                    if (UiToolbar.Button(UvChannelLabel(channel), UvChannelTooltip(channel), channel == 1 ? LightmapChannelWidth : 34f) && !active)
                        OnPreviewChannelChanged(channel);
            }
            GUILayout.Space(6);
        }

        // The tabs call the lightmap's channel UV2, as scripts do: its button says which one that is.
        internal static string UvChannelLabel(int channel) => channel == 1 ? "UV1 (lightmap)" : "UV" + channel;
        const float LightmapChannelWidth = 92f;

        /// <summary>
        /// What a UV channel holds, in the numbers of Unity's shaders and of its scripts, one apart: "UV2" of the
        /// UV2 Transfer tab is this row's UV1.
        /// </summary>
        internal static string UvChannelTooltip(int channel) => channel switch
        {
            0 => "Texture UVs: where the model's textures lie (mesh.uv).",
            1 => "Lightmap UVs: where the baked light lies (mesh.uv2 in scripts, so also called UV2). UV2 Transfer makes them.",
            _ => $"UV channel {channel} (mesh.uv{channel + 1} in scripts).",
        };

        void DrawSpotControls()
        {
            bool spot = UiToolbar.Toggle(canvas.SpotMode, "Spot",
                "Light the UV island under the pointer. A click picks it: it stays lit when you turn between UV and 3D. In UV2 Transfer the Scene view shows the place too.", 52f);
            if (spot != canvas.SpotMode)
            {
                canvas.SpotMode = spot;
                if (!canvas.SpotMode) canvas.ClearHoverState();
                SceneView.RepaintAll();
            }
            bool locked = UiToolbar.Toggle(canvas.LockSelection, "Lock", "Keep the picked UV island while the pointer moves over others.", 40f);
            if (locked != canvas.LockSelection) canvas.SetSelectionLock(locked);
            using (new EditorGUI.DisabledScope(!canvas.HasSelectedShell))
                if (UiToolbar.Button("Clear", "Let go of the picked UV island.", 42f)) canvas.ClearSpotSelection();
            GUILayout.Space(6);
        }

        void DrawToolExtras()
        {
            UiLandmarks.DrawnByWindow(false);
            ActiveTool?.OnDrawToolbarExtra();
            UiLandmarks.DrawnByWindow(true);
        }

        // The saved UV2 of the selected model, at the far end of the row.
        void DrawSavedUv2Reset()
        {
            if (selectedSidecarPath == null) return;
            string label = "Remove Saved UV2: " + selectedResetLabel;
            canvasRows.Next(EditorStyles.toolbarButton.CalcSize(UiContent.Temp(label, null)).x + SavedUv2ResetGap);
            GUILayout.FlexibleSpace();
            using (new UiActions.TintScope(UiRole.Danger))
                if (UiToolbar.Button(label, SavedUv2Removal.Tooltip)) ResetSelectedUv2();
            GUILayout.Space(SavedUv2ResetGap);
        }

        const float SavedUv2ResetGap = 6f;

        // ── Under the canvas ──

        static readonly string[] PreviewModeLabels = { "No UV preview", "Checker", "UV islands", "Lightmap" };

        readonly UiToolbarRows statusRows = new UiToolbarRows();

        // The bar stands in an area of its own under the canvas: how tall it is has to be known before it is drawn.
        float StatusBarHeight(float width) =>
            statusRows.RowsIn(width) * Mathf.Max(EditorStyles.toolbar.fixedHeight, EditorGUIUtility.singleLineHeight);

        void DrawStatusBar(float width)
        {
            statusRows.Begin(width);
            DrawFillControls();
            GUILayout.Space(2);
            statusRows.Next();
            canvas.ShowWireframe = UiToolbar.Toggle(canvas.ShowWireframe, "Wire", "Draw the edges of the triangles.", 36f);
            canvas.ShowBorder = UiToolbar.Toggle(canvas.ShowBorder, "Borders", "Outline the UV islands and mark the seams. Turn Wire off to see only these.", 52f);
            GUILayout.Space(4);
            statusRows.Next();
            if (!canvas.FillHidden && UiToolbar.Bar(ref canvas.FillAlpha, .05f, .6f, "Fill " + Percent(canvas.FillAlpha), "Fill strength",
                    "How strongly the fill covers what is under it. Drag.", 80f, UiTheme.ToolbarBarFill))
                Repaint();
            GUILayout.Space(4);
            statusRows.Next();
            DrawPreviewModeControls();
            GUILayout.Space(6);
            DrawStatusWords();
            GUILayout.FlexibleSpace();

            // ── Tool status ── (in the words' part: its width changes while a tab works, and the rows are not to jump by it)
            UiLandmarks.DrawnByWindow(false);
            ActiveTool?.OnDrawStatusBar();
            UiLandmarks.DrawnByWindow(true);

            if (statusRows.End()) Repaint();
        }

        // "25%": a share as the window writes it, on every computer alike.
        static string Percent(double share, string format = "0") => UiNumber.Of(share * 100, format) + "%";

        void DrawFillControls()
        {
            var modes = canvas.FillModes;
            if (modes == null || modes.Count == 0) return;
            var names = modes.Select(m => m.name).ToArray();
            int current = canvas.ActiveFillModeIndex;
            if (current < 0 || current >= names.Length) current = 0;
            int next = UiToolbar.Popup(current, names, "Fill", "What the UV islands are coloured by.", 80f);
            if (next != canvas.ActiveFillModeIndex) canvas.ActiveFillModeIndex = next;

            bool visible = !canvas.FillHidden;
            bool show = UiToolbar.Toggle(visible, visible ? "◉" : "○", "Show or hide the fill.", 22f, "Show fill");
            if (show != visible) canvas.FillHidden = !show;
        }

        // "No UV preview" with the popup's arrow.
        const float PreviewModeWidth = 100f;

        void DrawPreviewModeControls()
        {
            UvCanvasView.PreviewMode mode;
            using (Chosen(canvas.CurrentPreviewMode != UvCanvasView.PreviewMode.Off))
                mode = (UvCanvasView.PreviewMode)UiToolbar.Popup((int)canvas.CurrentPreviewMode, PreviewModeLabels, "Scene preview",
                    "Shows the model's UVs on it in the Scene view: a checker for their stretch, a colour per UV island, or its baked lightmap. "
                    + "No UV preview leaves it as it is.", PreviewModeWidth);
            if (mode != canvas.CurrentPreviewMode) ApplyPreviewMode(mode);
            if (canvas.CurrentPreviewMode == UvCanvasView.PreviewMode.Checker) DrawCheckerControls();
            if (canvas.CurrentPreviewMode != UvCanvasView.PreviewMode.Lightmap) return;
            GUILayout.Space(2);
            statusRows.Next();
            if (UiToolbar.Bar(ref canvas.LmExposure, 0f, 2f, "Exposure " + UiNumber.Of(canvas.LmExposure, "F2"), "Exposure",
                    "Brightness of the lightmap in the preview. Drag.", 90f, UiTheme.ToolbarExposureFill))
                Repaint();
        }

        void DrawCheckerControls()
        {
            GUILayout.Space(2);
            statusRows.Next();
            using (Chosen(_checkerColorMode))
                if (UiToolbar.Button(_checkerColorMode ? "Color" : "Squares", "The checker as squares, or the UV position itself as a colour: U in red, V in green.", 54f))
                {
                    _checkerColorMode = !_checkerColorMode;
                    ShowCheckerAgain();
                }
            if (!_checkerColorMode) return;
            // One of the two always stays: with both off there is nothing to see.
            if (UiToolbar.Pick(_checkerShowR, "R", "Show U, the position across the UV square: red, grey when it is alone.", 20f))
            {
                _checkerShowR = !_checkerShowR;
                _checkerShowG |= !_checkerShowR;
                ShowCheckerAgain();
            }
            if (UiToolbar.Pick(_checkerShowG, "G", "Show V, the position up the UV square: green, grey when it is alone.", 20f))
            {
                _checkerShowG = !_checkerShowG;
                _checkerShowR |= !_checkerShowG;
                ShowCheckerAgain();
            }
        }

        void ShowCheckerAgain()
        {
            ApplyPreviewMode(UvCanvasView.PreviewMode.Off);
            ApplyPreviewMode(UvCanvasView.PreviewMode.Checker);
        }

        void DrawStatusWords()
        {
            // No model is no level with nought meshes: the canvas over the bar says so in words.
            if (UvCanvasView.NoModel(ctx) && !toolOwnsUvContent)
            {
                statusRows.Next(1f);
                return;
            }
            var entries = canvas.Entries(ctx);
            long vertices = 0, triangles = 0;
            // A long list, a level's root, is not counted anew on every event.
            bool many = entries.Count > UvCanvasView.FewEntries;
            foreach (var entry in entries)
            {
                Mesh mesh = canvas.DisplayMesh(ctx, entry);
                if (mesh == null) continue;
                vertices += mesh.vertexCount;
                triangles += many ? KeptTriangles(mesh) : MeshInspection.TriangleCount(mesh);
            }
            string spot = canvas.HoverHitValid
                ? $" · UV {UiNumber.Of(canvas.UvSpot.x, "F3")}, {UiNumber.Of(canvas.UvSpot.y, "F3")} · island {canvas.HoveredShellId}"
                : string.Empty;
            string meshes = entries.Count == 1 ? "1 mesh" : entries.Count + " meshes";
            string what = toolOwnsUvContent
                ? (ActiveTool?.ToolName ?? "Mesh") + " result"
                : $"LOD{ctx.PreviewLod} · {meshes}";
            // An earlier tab's channel stays chosen on a mesh that has none: the bar names only one that is shown.
            string channel = canvas.HasPreviewChannel(ctx, ctx.PreviewUvChannel) ? $" · UV{ctx.PreviewUvChannel}" : string.Empty;
            string counts = $"{what} · {UiNumber.Count(vertices)} vertices · {UiNumber.Count(triangles)} triangles{channel}";
            string words = counts + spot;
            // A row of their own where the buttons leave no room for them; the place under the pointer is not counted, or the
            // rows would jump as it moves.
            statusRows.Next(EditorStyles.miniLabel.CalcSize(UiContent.Temp(counts, null)).x + StatusWordsGap);
            // As wide as its words, and cut only where the canvas has no room for them: never under the level and its meshes,
            // which a tab's own words beside them would push out of the bar.
            float least = EditorStyles.miniLabel.CalcSize(UiContent.Temp(what, null)).x;
            GUILayout.Label(new GUIContent(words, words + "\n\n"
                + "What the canvas shows: the level, its meshes and their size, the UV channel, and with Spot on the place under the pointer."),
                EditorStyles.miniLabel, GUILayout.MinWidth(least));
        }

        // The label's own margins beside its words.
        const float StatusWordsGap = 8f;
    }
}
