// UvToolHub.CanvasBars.cs — the two bars of the canvas: what it shows, over it (LODs, UV
// channel, spot, zoom), and how, under it (fill, wire, the preview on the model).
//
// Their words are short, so every one has a tooltip and a name the guide knows it by
// (UiToolbar); what they say in full stands in the guide's page about the window.
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public partial class UvToolHub
    {
        // ── Over the canvas ──

        // How far the two parts of the toolbar reach, as they were last drawn: whether they share a row.
        float shownPartWidth, viewPartWidth;
        bool canvasToolbarSplit;

        /// <summary>
        /// What is shown (the level, the UV channel, the picked island) and how it is looked at (light, floor, zoom).
        /// On one row where the canvas holds both, else the second under the first: a row cut at the window's edge
        /// would hide its last buttons.
        /// </summary>
        void DrawCanvasToolbar(float width)
        {
            // Settled on the layout pass alone, so that the event after it draws the same controls.
            if (Event.current.type == EventType.Layout) canvasToolbarSplit = shownPartWidth + viewPartWidth > width;
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            DrawLodButtons();
            DrawUvChannelToggle();
            DrawSpotControls();
            float shownEnd = ToolbarEnd();
            if (canvasToolbarSplit)
            {
                GUILayout.FlexibleSpace();
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            }
            DrawViewControls();
            DrawToolExtras();
            float viewEnd = ToolbarEnd();
            if (Event.current.type == EventType.Repaint)
            {
                shownPartWidth = shownEnd;
                viewPartWidth = canvasToolbarSplit ? viewEnd : viewEnd - shownEnd;
                if (shownPartWidth + viewPartWidth > width != canvasToolbarSplit) Repaint();
            }
            DrawToolbarTail();
        }

        // Where the row drawn so far ends, on Repaint.
        static float ToolbarEnd() => GUILayoutUtility.GetRect(0f, 1f, GUILayout.Width(0f)).xMax;

        // The LOD row shared by the UV and 3D canvas toolbars.
        void DrawLodButtons()
        {
            if (ctx.LodCount <= 0) return;
            for (int i = 0; i < ctx.LodCount; i++)
            {
                bool source = i == ctx.SourceLodIndex;
                using (Chosen(ctx.PreviewLod == i))
                    if (UiToolbar.Button(source ? "LOD" + i + "(S)" : "LOD" + i, source
                            ? "Show LOD" + i + " in the canvas, and hold the Scene view on it. (S) marks the source: the level the other levels are made from."
                            : "Show LOD" + i + " in the canvas, and hold the Scene view on it (Auto lets it switch by distance again).", 58f))
                        SetPreviewLod(i);
            }
            if (ctx.LodGroup != null && ctx.LodCount > 1)
                using (Chosen(!ctx.SceneLodHeld))
                    if (UiToolbar.Button("Auto", "Let the Scene view switch the levels by distance again, as the game does. A press on a level holds it there. "
                            + "The canvas goes on showing the level chosen.", 40f))
                        ctx.HoldSceneLod(-1);

            GUILayout.Space(8);
            Rect line = GUILayoutUtility.GetRect(1, 18, GUILayout.Width(1));
            EditorGUI.DrawRect(line, UiTheme.StateColor(UiState.NotRun));
            GUILayout.Space(4);
            GUILayout.Label(new GUIContent("▲ " + LodTriangles().ToString("N0"), "Triangles of the LOD shown."), TriangleCountStyle, GUILayout.Width(72));
            GUILayout.Space(4);
        }

        static GUIStyle triangleCountStyle;
        static GUIStyle TriangleCountStyle => triangleCountStyle ??= new GUIStyle(EditorStyles.toolbarButton)
        {
            normal = { textColor = UiTheme.StateColor(UiState.Ok) },
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter,
        };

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
                if (UiToolbar.Button("Frame", "Bring the whole model into view (F over the canvas).", 44f)) viewport.FrameContent();
            }
            else {
                canvas.Zoom = EditorGUILayout.Slider(canvas.Zoom, .01f, 20f, GUILayout.Width(90));
                Rect zoom = GUILayoutUtility.GetLastRect();
                const string zoomTip = "Zoom of the UV view. The mouse wheel does the same; the middle button drags the view.";
                GUI.Label(zoom, UiContent.Temp("", zoomTip));
                UiLandmarks.Mark("Zoom", zoomTip, zoom);
                if (UiToolbar.Button("Fit", "Bring the whole UV layout into view (F over the canvas).", 28f)) canvas.FitToUvBounds(ctx);
            }
        }

        static readonly GUIContent[] UpAxisLabels = {
            new GUIContent("X Up", "Use X as vertical for the perspective camera and floor."),
            new GUIContent("Y Up", "Use Y as vertical for the perspective camera and floor (Unity convention)."),
            new GUIContent("Z Up", "Use Z as vertical for the perspective camera and floor (3ds Max convention).")
        };

        long lodTrianglesKey = long.MinValue, lodTriangles;

        /// <summary>The triangles of the previewed LOD's meshes, counted again only when its meshes, the LOD or the
        /// context's version change: counted on every event, a level root's 18,493 meshes took a toolbar 30 ms.</summary>
        long LodTriangles()
        {
            var entries = ctx.ForLod(ctx.PreviewLod);
            long key;
            unchecked {
                key = ((long)ctx.PreviewCacheVersion * 31 + ctx.PreviewLod) * 31 + entries.Count;
                foreach (var e in entries) {
                    Mesh m = e.repackedMesh ?? e.originalMesh ?? e.fbxMesh;
                    key = key * 31 + (ReferenceEquals(m, null) ? 0 : m.GetInstanceID());
                }
            }
            if (key == lodTrianglesKey) return lodTriangles;
            // A mesh's count is kept while the context's version stands, so a new selection counts only its new meshes.
            if (meshTrianglesVersion != ctx.PreviewCacheVersion) { meshTriangles.Clear(); meshTrianglesVersion = ctx.PreviewCacheVersion; }
            long triangles = 0;
            foreach (var e in entries)
            {
                Mesh m = e.repackedMesh ?? e.originalMesh ?? e.fbxMesh;
                if (m == null) continue;
                int id = m.GetInstanceID();
                if (!meshTriangles.TryGetValue(id, out long count)) meshTriangles[id] = count = MeshInspection.TriangleCount(m);
                triangles += count;
            }
            if (meshTriangles.Count > 4 * entries.Count + 1024) meshTriangles.Clear();
            lodTrianglesKey = key; lodTriangles = triangles;
            return triangles;
        }

        readonly Dictionary<int, long> meshTriangles = new Dictionary<int, long>();
        int meshTrianglesVersion = int.MinValue;

        void DrawUvChannelToggle()
        {
            for (int channel = 0; channel < 8; channel++)
            {
                if (!canvas.HasPreviewChannel(ctx, channel)) continue;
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

        void DrawToolbarTail()
        {
            // ── Right side ──
            GUILayout.FlexibleSpace();

            // ── The saved UV2 of the selected model ──
            if (selectedSidecarPath != null)
            {
                using (new UiActions.TintScope(UiRole.Danger))
                    if (UiToolbar.Button("Remove Saved UV2: " + selectedResetLabel,
                            SavedUv2Removal.Tooltip))
                        ResetSelectedUv2();
                GUILayout.Space(6);
            }

            EditorGUILayout.EndHorizontal();
        }

        // ── Under the canvas ──

        static readonly string[] PreviewModeLabels = { "No preview", "Checker", "UV islands", "Lightmap" };

        void DrawStatusBar()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            DrawFillControls();
            GUILayout.Space(2);
            canvas.ShowWireframe = UiToolbar.Toggle(canvas.ShowWireframe, "Wire", "Draw the edges of the triangles.", 36f);
            canvas.ShowBorder = UiToolbar.Toggle(canvas.ShowBorder, "Borders", "Outline the UV islands and mark the seams. Turn Wire off to see only these.", 52f);
            GUILayout.Space(4);
            if (!canvas.FillHidden && UiToolbar.Bar(ref canvas.FillAlpha, .05f, .6f, "Fill " + canvas.FillAlpha.ToString("P0"), "Fill strength",
                    "How strongly the fill covers what is under it. Drag.", 80f, UiTheme.ToolbarBarFill))
                Repaint();
            GUILayout.Space(4);
            DrawPreviewModeControls();
            GUILayout.Space(6);
            DrawStatusWords();
            GUILayout.FlexibleSpace();

            // ── Tool status ──
            UiLandmarks.DrawnByWindow(false);
            ActiveTool?.OnDrawStatusBar();
            UiLandmarks.DrawnByWindow(true);

            EditorGUILayout.EndHorizontal();
        }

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

        void DrawPreviewModeControls()
        {
            UvCanvasView.PreviewMode mode;
            using (Chosen(canvas.CurrentPreviewMode != UvCanvasView.PreviewMode.Off))
                mode = (UvCanvasView.PreviewMode)UiToolbar.Popup((int)canvas.CurrentPreviewMode, PreviewModeLabels, "Scene preview",
                    "What the model wears in the Scene view: its own materials, a checker that shows the stretch of its UVs, a colour per UV island, or its baked lightmap.", 84f);
            if (mode != canvas.CurrentPreviewMode) ApplyPreviewMode(mode);
            if (canvas.CurrentPreviewMode == UvCanvasView.PreviewMode.Checker) DrawCheckerControls();
            if (canvas.CurrentPreviewMode != UvCanvasView.PreviewMode.Lightmap) return;
            GUILayout.Space(2);
            if (UiToolbar.Bar(ref canvas.LmExposure, 0f, 2f, "Exposure " + canvas.LmExposure.ToString("F2"), "Exposure",
                    "Brightness of the lightmap in the preview. Drag.", 90f, UiTheme.ToolbarExposureFill))
                Repaint();
        }

        void DrawCheckerControls()
        {
            GUILayout.Space(2);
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
            var entries = canvas.Entries(ctx);
            long vertices = 0, triangles = 0;
            foreach (var entry in entries)
            {
                Mesh mesh = canvas.DisplayMesh(ctx, entry);
                if (mesh == null) continue;
                vertices += mesh.vertexCount;
                triangles += MeshInspection.TriangleCount(mesh);
            }
            string spot = canvas.HoverHitValid
                ? $" · UV {canvas.UvSpot.x:F3}, {canvas.UvSpot.y:F3} · island {canvas.HoveredShellId}"
                : string.Empty;
            string meshes = entries.Count == 1 ? "1 mesh" : entries.Count + " meshes";
            string what = toolOwnsUvContent
                ? (ActiveTool?.ToolName ?? "Mesh") + " result"
                : $"LOD{ctx.PreviewLod} · {meshes}";
            // As wide as its words, and cut only where the canvas has no room for them.
            GUILayout.Label(new GUIContent($"{what} · {vertices:N0} vertices · {triangles:N0} triangles · UV{ctx.PreviewUvChannel}{spot}",
                "What the canvas shows: the level, its meshes and their size, the UV channel, and with Spot on the place under the pointer."),
                EditorStyles.miniLabel, GUILayout.MinWidth(0f));
        }
    }
}
