using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public partial class UvToolHub
    {
        [Serializable]
        sealed class WindowSettings
        {
            public string toolId;
            // The tab last used in each group of the first row (HubTabGroups): what a press on the group opens.
            public string[] groupTabs = Array.Empty<string>();
            public float leftWidth = UiTheme.SidebarWidth, rightWidth = 360;
            // What the canvas keeps beside the right column: less than its rest width only where the user dragged it so.
            public float canvasLeast = UiTheme.CanvasMinWidth;
            public Vector2 leftScroll, rightScroll, tabsScroll, inspectScroll;
            public bool canvas3D;
            // The tabs whose canvas the user turned, by the way it was left.
            public string[] tabsIn3D = Array.Empty<string>(), tabsInUv = Array.Empty<string>();
            public bool inspect;
            public int projection, uvChannel = 1;
            public bool checkerColor, checkerR = true, checkerG = true;
            public float zoom = 1, fillAlpha = .25f, exposure = 1;
            public Vector2 pan;
            public bool uvWire = true, uvBorder = true, fillHidden, spot;
            public MeshViewport3D.Shading shading;
            public MeshViewport3D.Projection viewProjection;
            public MeshViewport3D.UpAxis upAxis = MeshViewport3D.UpAxis.Y;
            public bool wire, lit = true, grid = true, axes = true;
            public bool holes, xRay;
            public MeshTopologyPreview.Element element;
            public float surfaceOpacity = 1;
            public bool guide;
            public float guideWidth = UiTheme.GuideWidth;
            public Color background = new Color(.16f, .19f, .24f, 1);
        }

        // The sidebar's default before it was widened to hold its longest choices, saved with every window closed since.
        const float FormerSidebarWidth = 300f;

        /// <summary>The sidebar's width as it was saved; one never dragged takes the default of now.</summary>
        internal static float SidebarWidthOf(float saved) =>
            MeshLabWindowPreferences.Clamp(Mathf.Approximately(saved, FormerSidebarWidth) ? UiTheme.SidebarWidth : saved, 220f, 900f, UiTheme.SidebarWidth);

        void RestoreWindowSettings()
        {
            var state = MeshLabWindowPreferences.Load<WindowSettings>("Hub");
            lastInGroup.Clear();
            foreach (string id in state.groupTabs ?? Array.Empty<string>()) lastInGroup[HubTabGroups.Of(id).Id] = id;
            canvasOfTab.Clear();
            foreach (string id in state.tabsIn3D ?? Array.Empty<string>()) canvasOfTab[id] = true;
            foreach (string id in state.tabsInUv ?? Array.Empty<string>()) canvasOfTab[id] = false;
            SelectToolById(string.IsNullOrEmpty(pendingToolId) ? state.toolId : pendingToolId);
            sideW = SidebarWidthOf(state.leftWidth);
            rightSideW = MeshLabWindowPreferences.Clamp(state.rightWidth, 220, 700, 360);
            canvasLeast = MeshLabWindowPreferences.Clamp(state.canvasLeast, DraggedCanvasLeast, UiTheme.CanvasMinWidth, UiTheme.CanvasMinWidth);
            sideScroll = state.leftScroll; rightSideScroll = state.rightScroll;
            toolTabsScroll = state.tabsScroll; inspectionScroll = state.inspectScroll;
            // The tab the window was closed on comes back as it stood; another one opens its own way.
            string shown = ActiveTool?.ToolId;
            canvas3D = shown != null && shown != state.toolId ? CanvasOfTab(shown) : state.canvas3D;
            // Settings written before each tab kept its own view hold one for the window: it was this tab's.
            if (shown != null && state.canvas3D != CanvasOfTab(shown) && shown == state.toolId) canvasOfTab[shown] = state.canvas3D;
            inspectMesh = state.inspect;
            planarProjection = Mathf.Clamp(state.projection, 0, 3);
            ctx.PreviewUvChannel = preferredUvChannel = Mathf.Clamp(state.uvChannel, 0, 7);
            _checkerColorMode = state.checkerColor; _checkerShowR = state.checkerR; _checkerShowG = state.checkerG;
            canvas.Zoom = MeshLabWindowPreferences.Clamp(state.zoom, .01f, 20, 1);
            canvas.Pan = state.pan;
            canvas.FillAlpha = MeshLabWindowPreferences.Clamp(state.fillAlpha, 0, 1, .25f);
            canvas.LmExposure = MeshLabWindowPreferences.Clamp(state.exposure, 0, 2, 1);
            canvas.ShowWireframe = state.uvWire; canvas.ShowBorder = state.uvBorder;
            canvas.FillHidden = state.fillHidden; canvas.SpotMode = state.spot;
            viewport.Mode = MeshLabWindowPreferences.ValidEnum(state.shading, MeshViewport3D.Shading.Shaded);
            viewport.ViewProjection = MeshLabWindowPreferences.ValidEnum(state.viewProjection, MeshViewport3D.Projection.Perspective);
            viewport.Up = MeshLabWindowPreferences.ValidEnum(state.upAxis, MeshViewport3D.UpAxis.Y);
            viewport.Wireframe = state.wire; viewport.Lit = state.lit;
            viewport.ShowGrid = state.grid; viewport.ShowAxes = state.axes; viewport.Background = state.background;
            viewport.XRay = state.xRay;
            viewport.SurfaceOpacity = MeshLabWindowPreferences.Clamp(state.surfaceOpacity, .05f, 1, 1);
            guideOpen = state.guide;
            guideWidth = MeshLabWindowPreferences.Clamp(state.guideWidth, UiTheme.GuideMinWidth, UiTheme.GuideMaxWidth, UiTheme.GuideWidth);
            topologyPreview.ShowHoles = state.holes;
            topologyPreview.Mode = MeshLabWindowPreferences.ValidEnum(state.element, MeshTopologyPreview.Element.Off);
        }

        void SaveWindowSettings()
        {
            if (ctx == null || canvas == null || viewport == null) return;
            MeshLabWindowPreferences.Save("Hub", new WindowSettings {
                toolId = ActiveTool?.ToolId, groupTabs = lastInGroup.Values.ToArray(),
                leftWidth = sideW, rightWidth = rightSideW, canvasLeast = canvasLeast,
                leftScroll = sideScroll, rightScroll = rightSideScroll,
                tabsScroll = toolTabsScroll, inspectScroll = inspectionScroll,
                canvas3D = canvas3D, tabsIn3D = TabsLeftIn(true), tabsInUv = TabsLeftIn(false), inspect = inspectMesh, projection = planarProjection,
                // The channel the user picked, not a LOD's temporary fallback to one it has.
                uvChannel = preferredUvChannel,
                checkerColor = _checkerColorMode, checkerR = _checkerShowR, checkerG = _checkerShowG,
                zoom = canvas.Zoom, pan = canvas.Pan, fillAlpha = canvas.FillAlpha, exposure = canvas.LmExposure,
                uvWire = canvas.ShowWireframe, uvBorder = canvas.ShowBorder,
                fillHidden = canvas.FillHidden, spot = canvas.SpotMode,
                shading = viewport.Mode, viewProjection = viewport.ViewProjection, upAxis = viewport.Up,
                wire = viewport.Wireframe, lit = viewport.Lit, grid = viewport.ShowGrid,
                axes = viewport.ShowAxes, background = viewport.Background,
                holes = topologyPreview.ShowHoles, element = topologyPreview.Mode,
                xRay = viewport.XRay, surfaceOpacity = viewport.SurfaceOpacity,
                guide = guideOpen, guideWidth = guideWidth
            });
            SaveFillPreference();
            (ActiveTool as IUvToolWindowPreferences)?.SaveWindowPreferences();
        }

        string[] TabsLeftIn(bool threeD) => canvasOfTab.Where(tab => tab.Value == threeD).Select(tab => tab.Key).ToArray();

        // Fill menus differ between tools. Store the name, not a transient menu index.
        void SaveFillPreference()
        {
            if (ActiveTool == null || canvas == null) return;
            int index = canvas.ActiveFillModeIndex;
            if (index >= 0 && index < canvas.FillModes.Count)
                EditorPrefs.SetString(MeshLabWindowPreferences.Key("Fill." + ActiveTool.ToolId), canvas.FillModes[index].name);
        }

        void RestoreFillPreference()
        {
            string name = EditorPrefs.GetString(MeshLabWindowPreferences.Key("Fill." + ActiveTool.ToolId), "");
            int index = canvas.FillModes.FindIndex(mode => mode.name == name);
            if (index >= 0) canvas.ActiveFillModeIndex = index;
        }
    }
}
