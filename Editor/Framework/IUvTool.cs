// IUvTool.cs — Interface for pluggable tools in Mesh Lab.
// Each tool implements this interface and is auto-discovered via reflection.

using System.Collections.Generic;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// Interface for pluggable tools in Mesh Lab.
    /// Implementations are auto-discovered via reflection in <see cref="UvToolHub.OnEnable"/>.
    /// <para><b>Lifecycle contract:</b></para>
    /// <list type="number">
    ///   <item><see cref="OnActivate"/> — tool becomes the active tab; ctx and canvas are ready.</item>
    ///   <item><see cref="OnRefresh"/> — LODGroup changed; MeshEntries rebuilt. Clear per-mesh state.</item>
    ///   <item><see cref="OnDeactivate"/> — tool is being switched away or window is closing.
    ///     Must restore any scene/preview state. May not fire on crash or domain reload —
    ///     the hub has fallback cleanup in <c>OnEnable</c>.</item>
    /// </list>
    /// </summary>
    public interface IUvTool
    {
        // ── Identity ──
        string ToolName  { get; }   // "UV2 Transfer", "Atlas Pack", etc.
        string ToolId    { get; }   // unique key for serialization
        int    ToolOrder { get; }   // order among the tabs HubTabGroups does not place (0, 10, 20...)

        // ── Lifecycle ──

        /// <summary>
        /// Called when this tool becomes the active tab.
        /// ctx and canvas are fully initialized; store references and set up canvas callbacks here.
        /// </summary>
        void OnActivate(UvToolContext ctx, UvCanvasView canvas);

        /// <summary>
        /// Called when switching to another tool or when the window closes.
        /// Must release canvas callbacks and restore any scene/preview state modified by the tool.
        /// </summary>
        void OnDeactivate();

        /// <summary>
        /// Called after the LODGroup selection changes and MeshEntries have been rebuilt.
        /// Clear any per-mesh cached state (reports, shell caches, analysis results).
        /// </summary>
        void OnRefresh();

        // ── UI ──
        void OnDrawSidebar();
        void OnDrawToolbarExtra();
        void OnDrawStatusBar();

        // ── Canvas integration ──
        void OnDrawCanvasOverlay(UvCanvasView canvas, float cx, float cy, float sz);

        /// <summary>
        /// Return fill mode entries for the canvas. Called on tool activation
        /// and when the hub refreshes fill modes.
        /// </summary>
        IEnumerable<UvCanvasView.FillModeEntry> GetFillModes();

        // ── Scene integration ──
        void OnSceneGUI(SceneView sv);

        /// <summary>Set by the hub. Invoke to trigger an editor window repaint.</summary>
        System.Action RequestRepaint { set; }
    }

    /// <summary>
    /// A tab's own run that is no <see cref="UiJob"/> (it is advanced by the tab and runs beside other tabs' jobs),
    /// as the hub's progress strip shows it: in the same place as a job, with the same Cancel. A tab never draws
    /// a progress bar or a Cancel of its own.
    /// </summary>
    internal interface IUvToolOwnWork
    {
        /// <summary>The run is in flight, on this tab or behind another.</summary>
        bool OwnWorkInFlight { get; }

        /// <summary>Its progress, 0..1; below 0 while it is not known.</summary>
        float OwnWorkFraction { get; }

        /// <summary>Where it is, in a few words, after the tab's name.</summary>
        string OwnWorkPhase { get; }

        /// <summary>Cancel was asked and the run has not ended yet.</summary>
        bool OwnWorkStopping { get; }

        /// <summary>The strip's Cancel: asks the run to stop.</summary>
        void StopOwnWork();
    }

    /// <summary>
    /// A tool whose work goes on while another tab is shown: leaving the tab never stops it. The hub
    /// draws its progress on the tool's tab and tells it when the window closes, the one moment the
    /// work is stopped for it.
    /// </summary>
    internal interface IUvToolBackground
    {
        /// <summary>Work is in flight, on this tab or behind another.</summary>
        bool Working { get; }

        /// <summary>Its progress, 0..1; below 0 while it is not known.</summary>
        float WorkProgress { get; }

        /// <summary>The window closes: stop the work and let go of what was kept for it.</summary>
        void OnWindowClosing();
    }

    /// <summary>
    /// A tool with an operation that runs across editor frames (an awaited native pack, a
    /// transfer on a worker). It reads and writes the context's entries the whole time, so
    /// the hub keeps the context still while <see cref="Busy"/> and tidies up after it when
    /// the window goes first.
    /// </summary>
    internal interface IUvToolBusy
    {
        bool Busy { get; }

        /// <summary>Runs <paramref name="action"/> on the main thread once the operation in flight is over; at once when none is.</summary>
        void WhenIdle(System.Action action);
    }

    /// <summary>
    /// A tool that lists the model's meshes in a column at the right of the canvas, behind the
    /// divider the user drags (the hub's place for the Atlas per mesh list). In place of the hub's own list.
    /// </summary>
    internal interface IUvToolMeshPanel
    {
        /// <summary>Whether the column stands now. Read on every event; worked out on Layout.</summary>
        bool HasMeshPanel { get; }

        /// <summary>The column, <paramref name="width"/> wide, in the hub's layout.</summary>
        void DrawMeshPanel(float width);
    }

    internal interface IUvToolWindowPreferences
    {
        void SaveWindowPreferences();
    }

    internal interface IUvToolRestoreWindowPreferences
    {
        void RestoreWindowPreferences();
    }

    /// <summary>Tools whose controls use the full body below the Mesh Lab tabs.</summary>
    internal interface IUvToolFullWindow
    {
        void OnDrawWindowContent();
    }

    /// <summary>
    /// Opt-in for tools that take part in the shared 3D canvas (the hub's UV | 3D
    /// switch). Without it a tool's 3D view shows the context's meshes for the
    /// preview LOD with their scene materials.
    /// </summary>
    public interface IUvTool3D
    {
        /// <summary>
        /// Fill items with what the 3D canvas should show while this tool is active and
        /// return true; return false to show the context's LOD meshes instead.
        /// Matrices must be in isolated model space: root TRS is identity, while
        /// child placements within the model remain intact. Do not pass scene matrices.
        /// </summary>
        bool Get3DContent(List<MeshViewport3D.Item> items);

        /// <summary>Draw on top of the content in the same isolated model space through the viewport's overlay API.</summary>
        void OnDraw3D(MeshViewport3D view);
    }

    /// <summary>
    /// Optional for a tool whose 3D content has a choice of level of its own (a result, the source LOD, a LOD
    /// field): the hub's LOD row picked a level, and the tool's 3D view, or what it draws in the Scene view, goes
    /// to the model's meshes of it.
    /// </summary>
    internal interface IUvToolPreviewLod
    {
        /// <summary>The LOD row was pressed on <paramref name="lod"/>, also when that level was shown already.</summary>
        void OnPreviewLodPicked(int lod);
    }

    /// <summary>Optional input before the shared viewport handles orbit and spot selection, and before Pick and Holes of its bar.</summary>
    internal interface IUvTool3DInput
    {
        void On3DInput(MeshViewport3D view, UnityEngine.Event input);
    }

    /// <summary>
    /// Opt-in for tools whose own output should fill the shared UV canvas (the hub's
    /// UV mode) instead of the context's preview-LOD meshes — the Remesh &amp; Bake
    /// result with its new atlas. The canvas treats the entries like any other: fill
    /// modes, wire, border, spot picking, checker or the entry's own preview texture.
    /// </summary>
    public interface IUvToolUvContent
    {
        /// <summary>
        /// Fill entries with what the UV canvas should show while this tool is active and
        /// return true; return false to show the context's LOD meshes instead. Keep the
        /// MeshEntry instances stable across frames so hover and selection persist.
        /// </summary>
        bool GetUvContent(List<MeshEntry> entries);
    }

    /// <summary>
    /// Opt-in marker for tools that want a right-side sidebar in addition to
    /// the standard left sidebar. The hub renders this sidebar to the right
    /// of the canvas with its own resize handle. Tools that don't implement
    /// this interface render with the canvas spanning the remaining width.
    /// </summary>
    public interface IUvToolRightSidebar
    {
        void OnDrawRightSidebar();
    }

    /// <summary>Opt-in export of a tool-owned result through the shared FBX footer buttons.</summary>
    public interface IUvToolFbxExport
    {
        bool CanExportFbx { get; }
        void ExportFbx(bool overwriteSource);
    }

    /// <summary>
    /// What the two save buttons at the foot of the sidebar mean on this tab. Without it the hub says that a save
    /// writes the tab's result, and that there is none yet while <see cref="IUvToolFbxExport.CanExportFbx"/> is false.
    /// </summary>
    internal interface IUvToolSave
    {
        /// <summary>What a save writes, in one line; null for the hub's own words.</summary>
        string SaveNote { get; }

        /// <summary>What the user has to do before there is something to save; null for the hub's own words.</summary>
        string SaveBlockedBy { get; }
    }

    /// <summary>
    /// The tab draws the save of its result itself, beside the result, under names of its own (Remesh &amp; Bake saves a
    /// new model, or replaces the whole file): the two buttons at the foot of the sidebar, which mean something else
    /// there, are not drawn a second time.
    /// </summary>
    internal interface IUvToolOwnSave { }

    /// <summary>
    /// The tab holds work on the shown model that is only in memory. While any tab does, the window keeps the model when
    /// another object is selected and says so, instead of dropping the work.
    /// </summary>
    internal interface IUvToolUnsaved
    {
        /// <summary>
        /// The work in a few words that follow "Not saved:" ("the new lightmap UVs"); null when nothing would be lost. Read
        /// several times a second: a look at a field, never a search.
        /// </summary>
        string Unsaved { get; }

        /// <summary>The user chose another model over the work: let it go.</summary>
        void DropUnsaved();
    }

    /// <summary>
    /// The tab's unsaved work is on an object of the tab's own choice, not on the model the window shows (Baking's
    /// Hierarchy Mode works on a whole root). A click on a part of that object is no change of model for this work.
    /// </summary>
    internal interface IUvToolWorkRoot
    {
        /// <summary>The object the unsaved work is on; null where it is the shown model. A look at a field.</summary>
        UnityEngine.GameObject WorkRoot { get; }

        /// <summary>The work no longer reads that object (a remeshed model is a mesh of its own): it stays when the object is read again.</summary>
        bool OutlivesRoot { get; }
    }

    /// <summary>
    /// The tab works on a model of its own choice, which the window may not show (Remesh &amp; Bake's Source root, several
    /// meshes without a LODGroup): whether it has one is the tab's to say. A lesson's step that waits for a model asks it.
    /// </summary>
    internal interface IUvToolOwnModel
    {
        /// <summary>The object the tab works on; null while none is chosen. A look at a field.</summary>
        UnityEngine.GameObject Model { get; }
    }

    /// <summary>
    /// The tab works on one model file (FBX) at a time, and an object made of several offers the choice in the window's
    /// Target fold: its Model rows are picked by a click there, the one worked on stands on the selection's band.
    /// </summary>
    internal interface IUvToolModelPick
    {
        /// <summary>
        /// Called on the window's layout pass, before anything of it is drawn: the tab reads its model here when the
        /// selection or the scene changed, and answers with the object whose levels Target lists; null for the model the
        /// window shows.
        /// </summary>
        UnityEngine.GameObject ReadModels();

        /// <summary>The file worked on now; null while none is chosen. A look at a field.</summary>
        string PickedModel { get; }

        /// <summary>What a click on the row of <paramref name="assetPath"/> does, for its tooltip.</summary>
        string PickTooltip(string assetPath);

        /// <summary>The row of <paramref name="assetPath"/> was clicked, and it is not the one worked on.</summary>
        void PickModel(string assetPath);
    }

    /// <summary>
    /// The tab's own settings go back with Unity's Undo (the Collision tab's plan). The window asks it after each Undo or
    /// Redo, on this tab or behind another: a step that was only the tab's leaves the model, and the work of the other
    /// tabs on it, as they are.
    /// </summary>
    internal interface IUvToolUndo
    {
        /// <summary>Takes back what the step changed of the tab's own settings; true where it changed any.</summary>
        bool TakeUndo();
    }

    /// <summary>Optional hooks around shared asset writes. Only the active tool is called.</summary>
    public interface IUvToolAssetLifecycle
    {
        void BeforeAssetWrite();
        void AfterAssetWrite();
    }
}
