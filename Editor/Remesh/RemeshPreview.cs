using System;
using System.Collections.Generic;
using System.Threading;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// Right-sidebar previews for Remesh &amp; Bake: the stage picker and surface toggles
    /// for the shared 3D canvas (Fill3D / Overlay3D), and the baked maps. A model kept as a
    /// hierarchy is shown whole; one part of it is looked at closely (its textures, its UVs),
    /// picked in a list. Owns every Unity object it creates.
    /// </summary>
    internal sealed class RemeshPreview : IDisposable
    {
        internal enum View { Mesh, Maps }
        internal enum Stage { Source, Remesh, Simplified, Result, Closure }
        internal enum Channel { BaseColor, Normal, MetallicSmoothness, Occlusion, Emission }
        internal enum ClosureSurface { All, Original, Patches }

        internal sealed class Data
        {
            public readonly Mesh[] meshes = new Mesh[5]; // indexed by Stage; old persisted values stay unchanged
            public Mesh closureRims;
            /// <summary>What the holes' mesh was made of: its lids and the rest are taken from it.</summary>
            public RemeshClosurePreview closure;
            public string[] closureContourNames;
            public Vector3[][] closureContourEdges;
            public Color[] closureContourColors;
            public string[] closureContourReasons;
            public string[] closureContourInfo;
            public string closureSummary;
            public string closureSelectionWarning, closureLoopRanges;
            public bool closureReady, closureStale;
            public int sourceVertices, sourceTriangles;
            /// <summary>An original is chosen, read for its preview or not.</summary>
            public bool hasSource;
            public Matrix4x4 spaceToWorld = Matrix4x4.identity;
            /// <summary>The holes' preview holds every part in one mesh: its place, whichever part is looked at.</summary>
            public Matrix4x4 closureSpace = Matrix4x4.identity;
            // A hierarchy's parts by name, the one looked at, and the shapes of the others at the stage shown.
            public string[] partNames;
            public int part;
            public readonly List<(Mesh mesh, Matrix4x4 place)> otherParts = new List<(Mesh, Matrix4x4)>();
            /// <summary>The canvas is switched to UV: the stage's surface is not what it shows.</summary>
            public bool canvasShowsUv;
            // Turns the canvas to the 3D view; null where no window shows it.
            public Action showIn3D;
            public RemeshNative.Geometry geometry;
            public RemeshBaker.Maps maps;
            public Texture2D baseColor;
            // Remesh stage: the untrimmed remesh coloured per trim class (null without a trim).
            public Mesh trimMask;
            public Mesh syntheticMask;
            public int[] syntheticLabels;
            public int syntheticPaint;   // goes up when syntheticMask is painted anew
            // Ray travel of the bake projection (source diagonal × projection distance);
            // the Cage toggle draws the result mesh inflated by ±this along the cage
            // directions, i.e. the exact shells the projection rays start and end on.
            // Smoothing and fit mirror the bake settings; the source feeds the fit.
            public float cageDistance, cageSmoothing;
            public bool cageFit;
            public RemeshBackfaces sourceBackfaces;
            public RemeshSource source;
            public bool twoSided;
            public bool remeshReady, simplifyReady, unwrapReady, bakeReady;
            public bool remeshStale, simplifyStale, unwrapStale, bakeStale;
            public RemeshPipeline.Stage? runningStage;
            public float progress = -1;
        }

        static readonly GUIContent[] ViewNames = {
            new GUIContent("Stages", "Pick the stage the canvas shows: the original, its holes, the remesh, the simplified mesh or the finished result."),
            new GUIContent("Textures", "Look at the baked textures one by one."),
        };
        static readonly string[] MapNames = { "Base color", "Normal", "Metallic and smoothness", "Occlusion (AO)", "Emission" };
        static readonly string[] ClosureSurfaceNames = { "Everything", "Original only", "Lids only" };
        public Action RequestRepaint;
        /// <summary>The user picked another part of a hierarchy to look at.</summary>
        internal Action<int> PickPart;
        View view;
        Stage stage = Stage.Result;
        Channel channel;
        bool textured = true, bumpMap = true, cageView, trimMaskView = true, syntheticMaskView = true;
        int closureContour;
        string closureSearch = "";
        bool onlyRefusedContours;
        Mesh closureSelectionMesh;
        ClosureSurface closureSurface;
        // The holes' mesh without its lids, and the lids alone: each made when it is first shown.
        Mesh closurePartsSource, closureOriginal, closurePatches;
        readonly PreviewWork<RemeshMeshData> closureWork = new PreviewWork<RemeshMeshData>("[Remesh] Holes view");
        Mesh syntheticPartsSource, syntheticPatches;
        int syntheticPartsPaint;

        [Serializable]
        sealed class WindowSettings
        {
            public View view;
            public Stage stage = Stage.Result;
            public Channel channel;
            public bool textured = true, bumpMap = true, cageView, trimMaskView = true, syntheticMaskView = true;
            public ClosureSurface closureSurface;
        }

        internal void RestoreWindowSettings()
        {
            var state = MeshLabWindowPreferences.Load<WindowSettings>("RemeshPreview");
            view = MeshLabWindowPreferences.ValidEnum(state.view, View.Mesh);
            stage = MeshLabWindowPreferences.ValidEnum(state.stage, Stage.Result);
            channel = MeshLabWindowPreferences.ValidEnum(state.channel, Channel.BaseColor);
            textured = state.textured; bumpMap = state.bumpMap;
            cageView = state.cageView; trimMaskView = state.trimMaskView;
            syntheticMaskView = state.syntheticMaskView;
            closureSurface = MeshLabWindowPreferences.ValidEnum(state.closureSurface, ClosureSurface.All);
        }

        internal void SaveWindowSettings()
            => MeshLabWindowPreferences.Save("RemeshPreview", new WindowSettings {
                view = view, stage = stage, channel = channel, textured = textured,
                bumpMap = bumpMap, cageView = cageView, trimMaskView = trimMaskView, syntheticMaskView = syntheticMaskView,
                closureSurface = closureSurface
            });

        Material surface, partSurface;
        Material resultSurface;
        Texture2D emissionTexture;
        RenderTexture litNormalTexture;
        bool litNormalUrp;
        BuildTarget litNormalTarget;
        NormalMapEncoding litNormalEncoding;
        string resultShaderWarning;
        Mesh cageOuter, cageInner; int cageMeshId; string cageKey;
        bool cageReady;
        // The search distance is being prepared, as this column laid itself out: the canvas asks for it at its repaint,
        // between this column's layout and its repaint.
        bool cagePending;
        RemeshNative.Geometry cageGeometryRef;
        readonly PreviewWork<CageData> cageWork = new PreviewWork<CageData>("[Remesh] Cage preview");
        RemeshSource cageSourceRef; TriangleBvh cageSourceBvh;
        RemeshBaker.Maps mapSource;
        readonly Texture2D[] mapTextures = new Texture2D[5];
        // The emission is a colour of floats, and each view takes it in a form of its own: worked out for millions of
        // texels, so on a worker. The maps each was last asked for: a form is asked for once, also while it is made.
        readonly PreviewWork<ushort[]> emissionWork = new PreviewWork<ushort[]>("[Remesh] Emission preview");
        readonly PreviewWork<Color32[]> swatchWork = new PreviewWork<Color32[]>("[Remesh] Emission preview");
        RemeshBaker.Maps emissionOf, swatchOf;

        public void Show(Stage value) { stage = value; }
        internal bool IsSource => stage == Stage.Source;
        internal bool ShowsTextures => view == View.Maps;
        /// <summary>A part's shape at the stage shown; null where the stage has none of its own (the source and the holes are one mesh of every part).</summary>
        internal Mesh Shape(RemeshPipeline.Node node) =>
            stage == Stage.Remesh ? node.voxelMesh : stage == Stage.Simplified ? node.simplifiedMesh : stage == Stage.Result ? node.mesh : null;
        internal bool ShowsSyntheticFaces => stage == Stage.Simplified && syntheticMaskView;

        public void Draw(Data data)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                view = (View)UiActions.Segments((int)view, ViewNames);
                GUILayout.FlexibleSpace();
            }
            EditorGUILayout.Space(UiTheme.RowGap);
            if (view == View.Mesh) DrawMesh(data); else DrawMaps(data);
        }

        // One part of a hierarchy is looked at closely; the others are drawn beside it.
        void DrawPart(Data data)
        {
            if (data.partNames == null || data.partNames.Length < 2) return;
            int picked = UiFields.Popup("Part",
                "Keep hierarchy made every mesh a part of its own. The 3D view shows them all; the textures, the UVs and the numbers are of the part picked here.",
                data.part, data.partNames, labelWidth: UiTheme.RowLabelWidth);
            if (picked != data.part) PickPart?.Invoke(picked);
        }

        /// <summary>Drop cached per-mesh wireframes; call before destroying preview meshes.</summary>
        public void Invalidate()
        {
            ReleaseClosureParts(); closureSelectionMesh = null; closureContour = 0;
            ReleaseSyntheticParts();
            cageWork.Dispose(); cageReady = false; cageGeometryRef = null;
            if (cageOuter) Object.DestroyImmediate(cageOuter);
            if (cageInner) Object.DestroyImmediate(cageInner);
            cageOuter = cageInner = null; cageMeshId = 0; cageKey = null;
            cageSourceRef = null; cageSourceBvh = null;
            SyncMapSource(null);
            if (resultSurface) Object.DestroyImmediate(resultSurface);
            resultSurface = null;
        }

        public void Dispose()
        {
            Invalidate();
            ReleaseClosureParts();
            if (surface) Object.DestroyImmediate(surface);
            if (partSurface) Object.DestroyImmediate(partSurface);
        }

        // ── 3D ──
        // The stage mesh is shown in the hub's shared 3D canvas (UV | 3D switch): this
        // panel only picks the stage and the surface/overlay toggles; Fill3D and
        // Overlay3D feed the viewport through the tool's IUvTool3D implementation.

        // Vertical, for a narrow right column beside the canvas. Only what is specific
        // to this tool lives here: the stage, and what the stage shown has to switch: a
        // stage without lids or textures shows no switch for them. Wire, shading modes, UV
        // fill and island borders are the canvas's own controls and apply to the stage mesh
        // like to any other.
        void DrawMesh(Data data)
        {
            DrawStageButtons(data);
            if (data.canvasShowsUv)
                using (new EditorGUILayout.HorizontalScope())
                {
                    UiStatus.Line(UiState.NotRun, "The canvas shows the UVs, not the model of the stage.", "The switch UV | 3D stands at the bottom of the canvas; Tab over the canvas turns it too.");
                    if (UiActions.Row("Show 3D", "Turns the canvas to the 3D view, as its switch UV | 3D does.", UiTheme.RowButtonWidth)) data.showIn3D?.Invoke();
                }
            if (stage != Stage.Source && stage != Stage.Closure) DrawPart(data);
            bool result = stage == Stage.Result;
            if (result && data.baseColor)
                textured = UiFields.Check("Baked colour", "Shows the baked base colour on the result. Off: the plain shape, to judge the new mesh itself.", textured);
            if (result && data.maps != null)
                bumpMap = UiFields.Check("Baked normal map", "Shades the result with its baked normal map, as the saved material will. Off: only what the triangles themselves give.", bumpMap);
            if (stage == Stage.Remesh && data.trimMask)
                trimMaskView = UiFields.Check("Show trimmed faces", "Paints what Trim to original did with each face of the remesh: green stays; red is the back of an open sheet and orange its rim, both removed.", trimMaskView);
            if (stage == Stage.Simplified && data.syntheticMask)
                syntheticMaskView = UiFields.Check("Show lids", "Paints the faces that close a hole: purple is a lid, orange is part lid and part original surface, yellow is picked. Lids nobody sees, such as the bottom of a house, can be removed here.", syntheticMaskView);
            // A box and a hull are baked straight in, by their search depth: they have no such distance to draw.
            bool cage = result && data.geometry != null && data.cageDistance > 0;
            if (cage)
                cageView = UiFields.Check("Show search distance", "Draws how far the bake looks for the original from each point: orange is where it starts, blue where it stops. The original has to lie between the two; what lies outside is missed.", cageView);
            if (Event.current.type == EventType.Layout) cagePending = cageWork.IsPending;
            else if (cagePending != cageWork.IsPending) RequestRepaint?.Invoke();
            if (cageView && cage && cagePending) UiStatus.Note("Preparing the search distance…");
            var mesh = data.meshes[(int)stage];
            // Of a stage with nothing to count its tile says so.
            string meshSummary = mesh ? $"{UiNumber.Count(mesh.vertexCount)} vertices, {UiNumber.Count(Triangles(mesh))} triangles" + (data.otherParts.Count > 0 ? " in this part" : "") : null;
            if (stage == Stage.Source && data.sourceVertices > 0)
                meshSummary = $"{UiNumber.Count(data.sourceVertices)} vertices, {UiNumber.Count(data.sourceTriangles)} triangles";
            UiStatus.Note(meshSummary);
            if (ShowTrimMask(data)) UiStatus.Note("Green stays; red, the back of a sheet, and orange, its rim, are removed.");
            if (ShowsSyntheticFaces && data.syntheticMask)
                UiStatus.Note("Purple: lid. Orange: part lid, part original. Yellow: picked. Shift-click a lid to pick it; X-ray shows the hidden ones.");
            if (stage == Stage.Closure) DrawClosure(data);
            if (result && data.maps != null && data.maps.beauty && textured)
                UiStatus.Note("The scene's light is baked into the texture, so the material is unlit.");
            if (result && data.otherParts.Count > 0 && textured) UiStatus.Note("Textures are shown on the picked part; the others are plain.");
            if (result && data.twoSided && resultSurface && !resultSurface.HasProperty("_Cull"))
                UiStatus.Message(UiState.Warning, "The original shows both sides of its sheets, but the result's shader draws only the front, also after the save. Give the saved material a two-sided shader.");
            // The islands are the result's: the stages before it have no layout, and the original one of its own.
            var g = result ? data.geometry : null;
            if (g != null) {
                string coverage = data.maps != null ? $", {UiNumber.Of(100.0 * data.maps.covered / ((double)data.maps.size * data.maps.size), "0.#")}% of the texture used" : "";
                UiStatus.Note($"{UiNumber.Count(g.chartCount)} UV islands{coverage}");
            }
            if (GUI.changed) RequestRepaint?.Invoke();
        }

        void DrawClosure(Data data)
        {
            closureSurface = (ClosureSurface)UiFields.Popup("Faces shown", "What of the model the canvas shows: everything, only its own surface, or only the lids that close its holes.",
                (int)closureSurface, ClosureSurfaceNames, labelWidth: UiTheme.RowLabelWidth);
            if (closureSelectionMesh != data.meshes[(int)Stage.Closure]) { closureSelectionMesh = data.meshes[(int)Stage.Closure]; closureContour = 0; }
            DrawClosureSearch(data);
            UiStatus.Note("Grey: original. Orange and purple: lids. Cyan: the edge of a hole. Red: a hole that could not be closed.");
            UiStatus.Note(data.closureSummary ?? "Press Read Model in Remesh to look at the holes before the remesh.");
            if (!string.IsNullOrEmpty(data.closureLoopRanges)) UiStatus.Note("Hole numbers: " + data.closureLoopRanges);
            UiStatus.Message(UiState.Warning, data.closureSelectionWarning);
            if (closureContour > 0 && data.closureContourInfo != null && closureContour <= data.closureContourInfo.Length)
                UiStatus.Note(data.closureContourInfo[closureContour - 1]);
            if (data.closureContourReasons == null) return;
            if (closureContour > 0 && closureContour <= data.closureContourReasons.Length) {
                UiStatus.Message(UiState.Warning, data.closureContourReasons[closureContour - 1]);
                return;
            }
            const int named = 3;
            int refused = 0;
            for (int i = 0; i < data.closureContourReasons.Length; ++i) {
                if (string.IsNullOrEmpty(data.closureContourReasons[i])) continue;
                if (++refused <= named) UiStatus.Line(UiState.Warning, data.closureContourNames[i + 1] + ": " + data.closureContourReasons[i]);
            }
            if (refused > named) UiStatus.Note($"{refused - named} more could not be closed. Pick one in 'Hole' to read why.");
        }

        internal static Stage? PreviewStage(RemeshPipeline.Stage? running)
            => !running.HasValue ? (Stage?)null : running == RemeshPipeline.Stage.Prepare ? Stage.Closure : running == RemeshPipeline.Stage.Remesh ? Stage.Remesh :
                running == RemeshPipeline.Stage.Simplify ? Stage.Simplified : Stage.Result;

        void DrawStageButtons(Data data)
        {
            const float buttonHeight = 44, gap = 6;
            var area = GUILayoutUtility.GetRect(0, buttonHeight * 3 + gap * 2, GUILayout.ExpandWidth(true));
            var running = PreviewStage(data.runningStage);
            var stages = new[] { Stage.Source, Stage.Closure, Stage.Remesh, Stage.Simplified, Stage.Result };
            // The model as it is at the stage, never the stage's own name: the guide tells a control by its words, and a
            // stage and its button in the left column are called Remesh and Simplify.
            var labels = new[] { "Source", "Holes", "Remeshed", "Simplified", "Result" };
            var ready = new[] { data.sourceVertices > 0 || data.meshes[0], data.closureReady, data.remeshReady, data.simplifyReady, data.unwrapReady };
            var stale = new[] { false, data.closureStale, data.remeshStale, data.simplifyStale, data.unwrapStale || data.bakeStale };
            var tips = new[] {
                "The original as the remesh reads it.",
                "The holes of the original and the lids that close them, before the remesh.",
                "The new surface, before its triangles are reduced.",
                "The new mesh with its triangles reduced.",
                "The finished mesh with its UVs and baked textures.",
            };
            var titleStyle = new GUIStyle(EditorStyles.label) {
                alignment = TextAnchor.MiddleCenter, fontSize = 12, fontStyle = FontStyle.Bold,
                padding = new RectOffset(), margin = new RectOffset(), fixedHeight = 0, wordWrap = false
            };
            var stateStyle = new GUIStyle(titleStyle) { fontSize = 11, fontStyle = FontStyle.Normal };
            for (int i = 0; i < stages.Length; i++) {
                var value = stages[i];
                var r = new Rect(area.x + (i % 2) * (area.width + gap) * .5f,
                    area.y + (i / 2) * (buttonHeight + gap), (area.width - gap) * .5f, buttonHeight);
                bool working = running == value;
                var color = working ? new Color(.12f, .38f, .62f) : stale[i] ? new Color(.48f, .32f, .12f) :
                    ready[i] ? new Color(.18f, .38f, .25f) : new Color(.25f, .25f, .25f);
                EditorGUI.DrawRect(r, color);
                if (working) {
                    float width = data.progress >= 0 ? r.width * Mathf.Clamp01(data.progress) : r.width * .25f;
                    float offset = data.progress >= 0 ? 0 : (r.width - width) * Mathf.PingPong((float)EditorApplication.timeSinceStartup, 1);
                    EditorGUI.DrawRect(new Rect(r.x + offset, r.yMax - 5, width, 3), new Color(.35f, .75f, 1));
                    RequestRepaint?.Invoke();
                }
                if (stage == value) {
                    var border = new Color(1f, .55f, .15f);
                    EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 2), border);
                    EditorGUI.DrawRect(new Rect(r.x, r.yMax - 2, r.width, 2), border);
                }
                string state = working ? (data.runningStage == RemeshPipeline.Stage.Unwrap ? "Unwrapping…" : data.runningStage == RemeshPipeline.Stage.Bake ? "Baking…" : "Working…") :
                    stale[i] ? "Out of date" : ready[i] ? (value == Stage.Result ? data.bakeReady ? "Baked" : "UVs made" : "Ready") : NotThereWords(value, data.hasSource);
                if (working && data.progress >= 0) state += $" {data.progress * 100:0}%";
                titleStyle.normal.textColor = ready[i] || working ? Color.white : new Color(.75f, .75f, .75f);
                stateStyle.normal.textColor = new Color(.8f, .8f, .8f);
                GUI.Label(new Rect(r.x + 4, r.y + 5, Mathf.Max(0, r.width - 8), 17), labels[i], titleStyle);
                GUI.Label(new Rect(r.x + 4, r.y + 23, Mathf.Max(0, r.width - 8), 15), state, stateStyle);
                string tip = tips[i] + " Click to show it in the canvas.\n\nNow: " + state + ". Green: ready. Amber: a setting before it or its own changed since. Blue: being made. The orange frame marks the stage shown.";
                using (new EditorGUI.DisabledScope(!ready[i])) {
                    // Marked as off while there is nothing to show: the guide does not say to press it then.
                    UiLandmarks.Mark(labels[i], tip, r);
                    if (GUI.Button(r, new GUIContent("", tip), GUIStyle.none)) {
                        stage = value; RequestRepaint?.Invoke();
                        UiLandmarks.Pressed(labels[i]);
                    }
                }
            }
        }

        /// <summary>What a tile with nothing to show says. The original is the user's own: it is chosen and read, never made.</summary>
        internal static string NotThereWords(Stage stage, bool hasSource) => stage != Stage.Source ? "Not made yet" : hasSource ? "Not read yet" : "No model";

        bool ShowTrimMask(Data data) => trimMaskView && stage == Stage.Remesh && data.trimMask;

        // The mesh the 3D view shows for the stage: the trim mask stands in for the
        // trimmed remesh while its toggle is on.
        internal Mesh DisplayMesh(Data data)
        {
            if (stage == Stage.Closure && closureSurface != ClosureSurface.All)
                return closureSurface == ClosureSurface.Original ? ClosureOriginal(data) : ClosurePatches(data);
            return ShowTrimMask(data) ? data.trimMask : ShowsSyntheticFaces && data.syntheticMask ? data.syntheticMask : data.meshes[(int)stage];
        }

        // The lids are few beside the model: made at once.
        Mesh ClosurePatches(Data data)
        {
            SyncClosureParts(data);
            if (!closurePatches && closurePartsSource) closurePatches = data.closure?.Part(true, CancellationToken.None).ToMesh();
            return closurePatches;
        }

        // The rest is the whole model: taken on a worker, and everything is shown until it is there.
        Mesh ClosureOriginal(Data data)
        {
            SyncClosureParts(data);
            if (closureOriginal) return closureOriginal;
            var closure = data.closure;
            if (closurePartsSource && closure != null && !closureWork.IsPending)
                closureWork.Enqueue(() => token => closure.Part(false, token), part => { closureOriginal = part.ToMesh(); RequestRepaint?.Invoke(); });
            return closurePartsSource;
        }

        void SyncClosureParts(Data data)
        {
            var source = data.meshes[(int)Stage.Closure];
            if (ReferenceEquals(closurePartsSource, source)) return;
            ReleaseClosureParts(); closurePartsSource = source;
        }

        internal static Mesh ClosurePart(Mesh source, List<int> indices, string name)
        {
            var mesh = new Mesh { name = source.name + "_" + name, hideFlags = HideFlags.HideAndDontSave, indexFormat = source.indexFormat };
            var sourcePositions = source.vertices; var sourceColors = source.colors; var sourceNormals = source.normals;
            var positions = new List<Vector3>(); var colors = new List<Color>(); var normals = new List<Vector3>();
            var lookup = new Dictionary<int, int>(); var compact = new int[indices.Count];
            for (int i = 0; i < indices.Count; ++i) {
                int original = indices[i];
                if (!lookup.TryGetValue(original, out int mapped)) {
                    mapped = positions.Count; lookup.Add(original, mapped); positions.Add(sourcePositions[original]);
                    if (sourceColors.Length == sourcePositions.Length) colors.Add(sourceColors[original]);
                    if (sourceNormals.Length == sourcePositions.Length) normals.Add(sourceNormals[original]);
                }
                compact[i] = mapped;
            }
            mesh.SetVertices(positions);
            if (colors.Count > 0) mesh.SetColors(colors);
            if (normals.Count > 0) mesh.SetNormals(normals);
            mesh.SetIndices(compact, MeshTopology.Triangles, 0); mesh.RecalculateBounds(); return mesh;
        }

        void ReleaseClosureParts()
        {
            closureWork.Dispose();
            if (closureOriginal) Object.DestroyImmediate(closureOriginal);
            if (closurePatches) Object.DestroyImmediate(closurePatches);
            closurePartsSource = closureOriginal = closurePatches = null;
        }

        void DrawClosureSearch(Data data)
        {
            if (data.closureContourNames == null || data.closureContourNames.Length <= 1) return;
            closureSearch = UiFields.Text("Find hole", "Shows only the holes with these letters: a mesh's name, or a hole's number.", closureSearch, UiTheme.RowLabelWidth) ?? "";
            onlyRefusedContours = UiFields.Check("Only holes not closed", "Lists only the holes no lid could be made for. Pick one to read why.", onlyRefusedContours);
            var choices = new List<int> { 0 }; var names = new List<string> { data.closureContourNames[0] };
            for (int i = 1; i < data.closureContourNames.Length; ++i) {
                string name = data.closureContourNames[i];
                if (closureSearch.Length > 0 && name.IndexOf(closureSearch, StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (onlyRefusedContours && (data.closureContourReasons == null || i > data.closureContourReasons.Length || string.IsNullOrEmpty(data.closureContourReasons[i - 1]))) continue;
                // "Mesh / hole 3": the popup opens a mesh's holes as a submenu under its name.
                choices.Add(i); names.Add(name);
            }
            int current = UiFields.Popup("Hole", "The hole to mark in the canvas.", Mathf.Max(0, choices.IndexOf(closureContour)), names.ToArray(), labelWidth: UiTheme.RowLabelWidth);
            using (new EditorGUILayout.HorizontalScope()) {
                UiStatus.Note(choices.Count == 2 ? "1 hole listed. X-ray shows the hidden ones." : $"{UiNumber.Count(choices.Count - 1)} holes listed. X-ray shows the hidden ones.");
                string none = choices.Count <= 1 ? "No hole is listed." : null;
                if (UiActions.Row("<", "The hole before.", UiTheme.RowIconButtonWidth, blockedBy: none)) current = current <= 1 ? choices.Count - 1 : current - 1;
                if (UiActions.Row(">", "The next hole.", UiTheme.RowIconButtonWidth, blockedBy: none)) current = current >= choices.Count - 1 ? 1 : current + 1;
            }
            closureContour = choices[current];
        }

        void ReleaseSyntheticParts()
        {
            if (syntheticPatches) Object.DestroyImmediate(syntheticPatches);
            syntheticPatches = syntheticPartsSource = null;
        }

        void PrepareSyntheticParts(Data data)
        {
            if (ReferenceEquals(syntheticPartsSource, data.syntheticMask) && syntheticPartsPaint == data.syntheticPaint) return;
            ReleaseSyntheticParts(); syntheticPartsSource = data.syntheticMask; syntheticPartsPaint = data.syntheticPaint;
            if (!syntheticPartsSource || data.syntheticLabels == null) return;
            var triangles = syntheticPartsSource.triangles; var indices = new List<int>();
            for (int f = 0; f < data.syntheticLabels.Length && f < triangles.Length / 3; ++f)
                if (data.syntheticLabels[f] != 0)
                    for (int k = 0; k < 3; ++k) indices.Add(triangles[f * 3 + k]);
            syntheticPatches = ClosurePart(syntheticPartsSource, indices, "SyntheticPatches");
        }

        public bool Fill3D(Data data, List<MeshViewport3D.Item> items)
        {
            var mesh = DisplayMesh(data);
            if (!mesh) return false;
            if (!EnsureResources()) return false;
            var place = stage == Stage.Closure ? data.closureSpace : data.spaceToWorld;
            if (stage != Stage.Closure && stage != Stage.Source) {
                foreach (var (shape, at) in data.otherParts)
                    if (shape) items.Add(new MeshViewport3D.Item(shape, at, PartMaterials(shape.subMeshCount)));
            }
            // Source uses its original materials under the viewport lights. Result
            // must use the exported PBR shader under those same lights, not the
            // geometry/trim preview's camera-facing light approximation.
            if (stage == Stage.Result) {
                var material = ResultMaterial(data);
                if (material) {
                    var resultMaterials = new Material[mesh.subMeshCount];
                    for (int sub = 0; sub < resultMaterials.Length; ++sub) resultMaterials[sub] = material;
                    items.Insert(0, new MeshViewport3D.Item(mesh, place, resultMaterials));
                    return true;
                }
            }
            bool trimMask = ShowTrimMask(data);
            bool useTexture = textured && stage == Stage.Result && data.baseColor;
            surface.SetTexture("_MainTex", useTexture ? data.baseColor : null);
            surface.SetFloat("_UseTexture", useTexture ? 1 : 0);
            // Only the result stage has tangents; its baked normal map is the same
            // data the saved material gets, so the preview shows the final shading.
            var bump = bumpMap && stage == Stage.Result && data.maps != null ? MapTexture(data.maps, Channel.Normal) : null;
            surface.SetTexture("_BumpMap", bump);
            surface.SetFloat("_UseBumpMap", bump ? 1 : 0);
            // Beauty maps already contain the lighting; shading them again would
            // double it, so the surface renders unlit exactly like the saved material.
            surface.SetFloat("_Lit", stage == Stage.Result && data.maps != null && data.maps.beauty ? 0 : 1);
            surface.SetFloat("_UseVertexColor", (trimMask || ShowsSyntheticFaces || stage == Stage.Closure) && mesh.HasVertexAttribute(VertexAttribute.Color) ? 1 : 0);
            surface.SetColor("_Color", Color.white);
            var materials = new Material[mesh.subMeshCount];
            for (int sub = 0; sub < materials.Length; ++sub) materials[sub] = surface;
            // The part looked at comes first: the canvas's own tools take the first item.
            items.Insert(0, new MeshViewport3D.Item(mesh, place, materials));
            return true;
        }

        // The parts beside the one looked at: the plain surface, in a material of its own, since the other one holds
        // the picked part's textures.
        Material[] PartMaterials(int count)
        {
            if (!partSurface) {
                partSurface = new Material(surface.shader) { hideFlags = HideFlags.HideAndDontSave };
                partSurface.SetFloat("_UseTexture", 0); partSurface.SetFloat("_UseBumpMap", 0);
                partSurface.SetFloat("_UseVertexColor", 0); partSurface.SetFloat("_Lit", 1);
                partSurface.SetColor("_Color", Color.white);
            }
            var materials = new Material[count];
            for (int sub = 0; sub < count; ++sub) materials[sub] = partSurface;
            return materials;
        }

        Material ResultMaterial(Data data)
        {
            bool unlit = textured && data.baseColor && data.maps != null && data.maps.beauty;
            Shader shader;
            bool urp;
            try { shader = RemeshExporter.ResolveShader(unlit, out urp); }
            catch (InvalidOperationException ex) {
                if (resultShaderWarning != ex.Message) UvtLog.Warn("[Remesh preview] " + ex.Message);
                resultShaderWarning = ex.Message;
                return null;
            }
            resultShaderWarning = null;
            if (!resultSurface || resultSurface.shader != shader) {
                if (resultSurface) Object.DestroyImmediate(resultSurface);
                resultSurface = new Material(shader) { name = "Remesh result preview", hideFlags = HideFlags.HideAndDontSave };
            }
            SyncMapSource(data.maps);
            var maps = new Texture[5];
            maps[0] = textured ? data.baseColor : null;
            if (data.maps != null && !unlit) {
                maps[1] = bumpMap ? LitNormalTexture(data.maps, urp) : null;
                maps[2] = MapTexture(data.maps, Channel.MetallicSmoothness);
                maps[3] = MapTexture(data.maps, Channel.Occlusion);
                maps[4] = EmissionTexture(data.maps);
            }
            RemeshExporter.ConfigureMaterial(resultSurface, urp, unlit, maps);
            if (resultSurface.HasProperty("_Cull"))
                resultSurface.SetFloat("_Cull", (float)(data.twoSided ? CullMode.Off : CullMode.Back));
            return resultSurface;
        }

        /// <summary>The cage overlay for the result in the shared 3D canvas (the wire is
        /// the canvas's own, drawn by the hub's UV layer for every item).</summary>
        public void Overlay3D(Data data, MeshViewport3D view)
        {
            var mesh = DisplayMesh(data);
            if (!mesh || !EnsureResources()) return;
            if (ShowsSyntheticFaces && view.XRay) {
                PrepareSyntheticParts(data);
                view.DrawHighlightMesh(syntheticPatches, data.spaceToWorld, new Color(1,1,1,.65f), true);
            }
            if (stage == Stage.Closure && data.closureRims) {
                var lids = closureSurface != ClosureSurface.Original ? ClosurePatches(data) : null;
                if (lids)
                    view.DrawHighlightMesh(lids, data.closureSpace, new Color(1, 1, 1, .65f), true);
                var color = Color.white;
                view.DrawLineMesh(data.closureRims, data.closureSpace, color, ViewportHighlight.EdgeWidth);
                if (closureSelectionMesh == data.meshes[(int)Stage.Closure] && closureContour > 0 && data.closureContourEdges != null && closureContour <= data.closureContourEdges.Length)
                    view.DrawLines(data.closureContourEdges[closureContour - 1], data.closureSpace,
                        data.closureContourColors != null && closureContour <= data.closureContourColors.Length
                            ? ViewportHighlight.Selected : ViewportHighlight.Hole, ViewportHighlight.ActiveWidth);
            }
            if (cageView && stage == Stage.Result && data.geometry != null && data.cageDistance > 0)
                DrawCage(view, mesh, data);
        }

        bool EnsureResources()
        {
            if (surface) return true;
            var shader = Shader.Find("Hidden/MeshLab/RemeshPreview");
            if (!shader) return false;
            surface = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            return true;
        }

        // The projection cage, drawn as its two limit shells: every face corner pushed
        // ±its reach along its cage direction (outer = ray origins, inner = ray ends),
        // with one line per welded side pair so a double-sided sheet shows both of its
        // shells. Rebuilt when the mesh, the distance, the smoothing, the fit or the
        // source changes; turn the surface Wire off to read a shell alone.
        void DrawCage(MeshViewport3D view, Mesh mesh, Data data)
        {
            PrepareCage(mesh, data);
            if (!cageReady) return;
            if (cageOuter) view.DrawLineMesh(cageOuter, data.spaceToWorld, new Color(1f, 0.55f, 0.15f, 0.9f));
            if (cageInner) view.DrawLineMesh(cageInner, data.spaceToWorld, new Color(0.35f, 0.6f, 1f, 0.45f));
        }

        internal void PrepareCage(Mesh mesh, Data data)
        {
            var geometry = data.geometry;
            int id = mesh.SessionId();
            string key = $"{data.cageDistance:R}|{data.cageSmoothing:R}|{data.cageFit}|{data.sourceBackfaces}|{(data.source != null ? data.source.GetHashCode() : 0)}";
            if (id == cageMeshId && key == cageKey && ReferenceEquals(geometry, cageGeometryRef)) return;
            cageMeshId = id; cageKey = key; cageGeometryRef = geometry; cageReady = false;
            var source = data.cageFit ? data.source : null;
            float distance = data.cageDistance, smoothing = data.cageSmoothing;
            var sourceBackfaces = data.sourceBackfaces;
            cageWork.Enqueue(() => {
                if (cageOuter) Object.DestroyImmediate(cageOuter);
                if (cageInner) Object.DestroyImmediate(cageInner);
                cageOuter = cageInner = null;
                var cachedSource = ReferenceEquals(cageSourceRef, source) ? cageSourceBvh : null;
                return token => BuildCageData(geometry, source, cachedSource, distance, smoothing, sourceBackfaces, token);
            }, prepared => {
                if (!mesh) return;
                cageSourceRef = source; cageSourceBvh = prepared.source;
                cageOuter = UploadCage(mesh.name + "_CageOuter", prepared.outer, prepared.lines);
                cageInner = UploadCage(mesh.name + "_CageInner", prepared.inner, prepared.lines);
                cageReady = true;
                RequestRepaint?.Invoke();
            });
        }

        sealed class CageData { public Vector3[] outer, inner; public int[] lines; public TriangleBvh source; }

        static CageData BuildCageData(RemeshNative.Geometry geometry, RemeshSource source, TriangleBvh sourceBvh,
            float distance, float smoothing, RemeshBackfaces sourceBackfaces, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (sourceBvh == null && source?.indices != null && source.indices.Length > 0)
                sourceBvh = new TriangleBvh(source.positions, source.indices);
            Vector3[] sourceNormals = null; bool[] eitherSide = null;
            if (sourceBvh != null && source != null) {
                eitherSide = source.TwoSidedFaces(sourceBackfaces);
                sourceNormals = MeshGeometry.FaceNormals(source.positions, source.indices);
                int winding = RemeshBaker.ProbeWinding(sourceBvh, source.positions, sourceNormals, eitherSide);
                if (winding == 0) { sourceNormals = null; eitherSide = null; }
                else if (winding < 0)
                    for (int f = 0; f < sourceNormals.Length; ++f) sourceNormals[f] = -sourceNormals[f];
            }
            var cage = RemeshBaker.BuildCageWithFacing(geometry, distance, smoothing, sourceBvh, sourceNormals, eitherSide, token: token);
            token.ThrowIfCancellationRequested();
            var folds = new TriangleBvh(geometry.positions, geometry.indices);
            var outer = CageVertices(geometry, cage, 1f, folds, token);
            var inner = CageVertices(geometry, cage, -1f, folds, token);
            int corners = geometry.indices.Length;
            var lines = new List<int>(corners * 2);
            var seen = new HashSet<(int, int)>();
            for (int c = 0; c < corners; c += 3) {
                if ((c & 255) == 0) token.ThrowIfCancellationRequested();
                for (int k = 0; k < 3; ++k) {
                    int a = c + k, b = c + (k + 1) % 3;
                    int sa = cage.side[a], sb = cage.side[b];
                    if (sa == sb) continue;
                    var pair = sa < sb ? (sa, sb) : (sb, sa);
                    if (!seen.Add(pair)) continue;
                    lines.Add(a); lines.Add(b);
                }
            }
            return new CageData { outer = outer, inner = inner, lines = lines.ToArray(), source = sourceBvh };
        }

        static Vector3[] CageVertices(RemeshNative.Geometry geometry, RemeshBaker.Cage cage, float sign,
            TriangleBvh folds, CancellationToken token)
        {
            int corners = geometry.indices.Length;
            var vertices = new Vector3[corners];
            // A ray a corner, each on its own: on the cores (the tree is only read).
            System.Threading.Tasks.Parallel.For(0, corners, new System.Threading.Tasks.ParallelOptions { CancellationToken = token,
                MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, c => {
                Vector3 p = geometry.positions[geometry.indices[c]];
                Vector3 dir = cage.directions[c] * sign;
                vertices[c] = p + dir * FoldLimitedOffset(folds, p, dir, cage.reach[c]);
            });
            return vertices;
        }

        static Mesh UploadCage(string name, Vector3[] vertices, int[] lines)
        {
            if (vertices.Length == 0) return null;
            var shell = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
            shell.vertices = vertices;
            shell.SetIndices(lines, MeshTopology.Lines, 0);
            return shell;
        }

        // A uniform offset folds through itself wherever the surface is tighter than the
        // ray travel (wheel wells, fender arches) — the shell then crosses to the far
        // side and reads as noise. The offset stops short of the fold instead: the
        // segment is cast against the surface itself and keeps 85% of the unobstructed
        // reach, floored at a quarter of the full distance so the limit stays visible.
        static float FoldLimitedOffset(TriangleBvh folds, Vector3 p, Vector3 dir, float distance)
        {
            float eps = distance * 0.01f;
            var hit = folds.Raycast(p + dir * eps, dir, distance);
            if (hit.triangleIndex < 0) return distance;
            return Mathf.Max(distance * 0.25f, (hit.t + eps) * 0.85f);
        }

        static long Triangles(Mesh mesh) => MeshFaces.TriangleCount(mesh);

        // ── UV ──

        // ── Maps ──

        void DrawMaps(Data data)
        {
            DrawPart(data);
            channel = (Channel)UiFields.Popup("Texture", "The baked texture shown here. Magenta in the base colour: the bake found no original there.", (int)channel, MapNames, labelWidth: UiTheme.RowLabelWidth);
            Rect rect = GUILayoutUtility.GetAspectRect(1);
            if (data.maps == null) { UiStatus.Note("No textures yet: press Run All Stages."); return; }
            var texture = MapTexture(data.maps, channel);
            UiStatus.Note($"{data.maps.size} × {data.maps.size} px" + (!texture && swatchWork.IsPending ? ", being prepared…" : ""));
            if (texture && Event.current.type == EventType.Repaint) EditorGUI.DrawPreviewTexture(rect, texture);
        }

        Texture2D MapTexture(RemeshBaker.Maps maps, Channel which)
        {
            SyncMapSource(maps);
            int index = (int)which;
            if (mapTextures[index]) return mapTextures[index];
            Color32[] pixels;
            switch (which) {
                case Channel.BaseColor: pixels = maps.color; break;
                case Channel.Normal: pixels = maps.normal; break;
                case Channel.MetallicSmoothness: pixels = maps.metal; break;
                case Channel.Occlusion: pixels = maps.ao; break;
                default:
                    if (ReferenceEquals(swatchOf, maps)) return null;
                    swatchOf = maps;
                    Prepare(swatchWork, token => EmissionSwatch(maps.emission, token),
                        swatch => mapTextures[index] = ClampedTexture(swatch, maps.size, linear: true));
                    return mapTextures[index];
            }
            return mapTextures[index] = ClampedTexture(pixels, maps.size, linear: which != Channel.BaseColor);
        }

        static Texture2D ClampedTexture(Color32[] pixels, int size, bool linear)
        {
            var texture = TextureAssets.FromPixels(pixels, size, size, linear);
            if (texture) texture.wrapMode = TextureWrapMode.Clamp;
            return texture;
        }

        // A draw never waits: what it asks for is made on a worker, and the canvas draws again once it is there. Outside
        // one it is made at once.
        void Prepare<T>(PreviewWork<T> work, Func<CancellationToken, T> build, Action<T> upload)
        {
            if (Event.current == null) upload(build(CancellationToken.None));
            else work.Enqueue(() => build, made => { upload(made); RequestRepaint?.Invoke(); });
        }

        // How the Textures view shows it: clipped, and as colours for the eye.
        static Color32[] EmissionSwatch(Color[] emission, CancellationToken token)
        {
            var pixels = new Color32[emission.Length];
            for (int i = 0; i < pixels.Length; ++i) {
                if ((i & 65535) == 0) token.ThrowIfCancellationRequested();
                var e = emission[i];
                pixels[i] = new Color(Mathf.Clamp01(e.r), Mathf.Clamp01(e.g), Mathf.Clamp01(e.b), 1).gamma;
            }
            return pixels;
        }

        // The texels as the half floats of an RGBAHalf texture; null where nothing gives light: the material then has no
        // emission, as the saved one.
        internal static ushort[] EmissionHalves(Color[] emission, CancellationToken token)
        {
            if (!RemeshExporter.Emits(emission)) return null;
            var halves = new ushort[emission.Length * 4];
            for (int i = 0; i < emission.Length; ++i) {
                if ((i & 65535) == 0) token.ThrowIfCancellationRequested();
                for (int channel = 0; channel < 4; ++channel) halves[i * 4 + channel] = Mathf.FloatToHalf(emission[i][channel]);
            }
            return halves;
        }

        void SyncMapSource(RemeshBaker.Maps maps)
        {
            if (ReferenceEquals(maps, mapSource)) return;
            foreach (var t in mapTextures) if (t) Object.DestroyImmediate(t);
            Array.Clear(mapTextures, 0, mapTextures.Length);
            if (emissionTexture) Object.DestroyImmediate(emissionTexture);
            emissionTexture = null;
            emissionWork.Dispose(); swatchWork.Dispose();
            emissionOf = swatchOf = null;
            ReleaseLitNormal();
            mapSource = maps;
        }

        Texture LitNormalTexture(RemeshBaker.Maps maps, bool urp)
        {
            var canonical = MapTexture(maps, Channel.Normal);
            if (!canonical) return null;
            var target = EditorUserBuildSettings.activeBuildTarget;
            var encoding = RemeshNormalPreviewPacking.ActiveEncoding();
            if (litNormalTexture && litNormalUrp == urp && litNormalTarget == target && litNormalEncoding == encoding) return litNormalTexture;
            ReleaseLitNormal();
            litNormalTexture = RemeshNormalPreviewPacking.Create(canonical, urp);
            litNormalUrp = urp; litNormalTarget = target; litNormalEncoding = encoding;
            return litNormalTexture;
        }

        void ReleaseLitNormal()
        {
            if (!litNormalTexture) return;
            litNormalTexture.Release();
            Object.DestroyImmediate(litNormalTexture);
            litNormalTexture = null;
        }

        // Null while it is being made, and for a map that gives no light.
        Texture2D EmissionTexture(RemeshBaker.Maps maps)
        {
            if (ReferenceEquals(emissionOf, maps)) return emissionTexture;
            emissionOf = maps;
            if (maps.emission == null || maps.emission.Length != maps.size * maps.size) return null;
            // Emission is linear HDR, unlike the clipped swatch in the Maps panel.
            Prepare(emissionWork, token => EmissionHalves(maps.emission, token), halves => {
                if (halves == null) return;
                emissionTexture = new Texture2D(maps.size, maps.size, TextureFormat.RGBAHalf, false, true) {
                    name = "Remesh emission preview", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp
                };
                emissionTexture.SetPixelData(halves, 0);
                emissionTexture.Apply();
            });
            return emissionTexture;
        }
    }
}
