// UvPackHierarchyTool.cs — Per-mesh UV1 pack/repack across a GameObject
// subtree, without requiring a LODGroup. For every included MeshRenderer
// under the selected root, clones the mesh and runs XatlasRepack.RepackSingle
// to write a fresh unique UV1 atlas. Apply swaps the clone into the scene;
// the shared footer saves the packed result directly through the channel writer.
// The pack runs mesh by mesh with the native pack awaited (RepackSingleAsync), so
// the editor stays live; the strip shows it with Cancel, and it goes on when the
// tab is left.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    [MeshLabTool("uv1_hierarchy", MeshLabLibraries.Uv, MeshLabLibraries.Assets)]
    public class UvPackHierarchyTool : IUvTool, IUvToolFbxExport, IUvToolBusy, IUvToolBackground
    {
        UvToolContext ctx;
        UvCanvasView canvas;
        Action requestRepaint;

        public string ToolName  => "UV1 Hierarchy";
        public string ToolId    => "uv1_hierarchy";
        public int    ToolOrder => 40;

        public Action RequestRepaint { set => requestRepaint = value; }

        // ── State ──
        GameObject hierarchyRoot;
        List<MeshEntry> hierarchyEntries = new List<MeshEntry>();
        GameObject lastSelection;
        bool entriesBuilt;
        bool meshesFoldout = true;
        Vector2 meshesScroll;
        bool fbxOverwriteFoldout = true;
        Vector2 fbxOverwriteScroll;
        Dictionary<string, bool> fbxOverwriteMap = new Dictionary<string, bool>();
        int listVisibleRows = 8;

        // Pack options
        int resolution = 1024;
        int shellPadding = 2;
        int borderPadding = 0;

        // Per-renderer packed working copies.
        // Key = entry.fbxMesh (original FBX sub-asset ref), Value = cloned mesh
        // with fresh UV1 ready to apply.
        Dictionary<Mesh, Mesh> packedMeshes = new Dictionary<Mesh, Mesh>();
        Dictionary<Mesh, RepackResult> packedResults = new Dictionary<Mesh, RepackResult>();

        // Independent backup of scene MeshFilters that had their sharedMesh
        // swapped to a packed clone. Survives hierarchyEntries rebuilds so
        // Restore still finds the applied set after the user changes
        // Selection (which would otherwise repopulate hierarchyEntries and
        // orphan the old refs).
        struct AppliedBackup
        {
            public MeshFilter mf;
            public Mesh originalFbxMesh;
            public Mesh appliedClone;
        }
        List<AppliedBackup> appliedBackups = new List<AppliedBackup>();

        bool packedAppliedToScene => appliedBackups.Count > 0;

        // The pack in flight: meshes done of all, and a stamp DestroyPackedMeshes moves on, so
        // a pack whose results were dropped meanwhile throws its clone away and stops.
        bool packing;
        int packDone, packTotal;
        int packStamp;
        bool shown;
        readonly List<Action> whenIdle = new List<Action>();

        bool IUvToolBusy.Busy => packing;

        void IUvToolBusy.WhenIdle(Action action)
        {
            if (packing) whenIdle.Add(action);
            else action();
        }

        bool IUvToolBackground.Working => packing;
        float IUvToolBackground.WorkProgress => packing && packTotal > 0 ? (float)packDone / packTotal : -1f;

        void IUvToolBackground.OnWindowClosing()
        {
            if (packing) UvProgress.RequestCancel();
            ((IUvToolBusy)this).WhenIdle(() =>
            {
                RestoreScene();
                DestroyPackedMeshes();
            });
        }

        // ── Lifecycle ──

        public void OnActivate(UvToolContext ctx, UvCanvasView canvas)
        {
            this.ctx = ctx;
            this.canvas = canvas;
            shown = true;
            var ps = MeshLabProjectSettings.Instance;
            resolution = ps.atlasResolution > 0 ? ps.atlasResolution : 1024;
            shellPadding = ps.shellPaddingPx;
            borderPadding = ps.borderPaddingPx;
            EditorApplication.hierarchyChanged += OnEditorHierarchyChanged;
        }

        public void OnDeactivate()
        {
            shown = false;
            EditorApplication.hierarchyChanged -= OnEditorHierarchyChanged;
            // The scene gets its own meshes back at once; a pack in flight goes on behind
            // the tab shown, and what it packs waits for the return.
            RestoreScene();
            if (packing) return;
            DestroyPackedMeshes();
            hierarchyEntries.Clear();
            hierarchyRoot = null;
            lastSelection = null;
            entriesBuilt = false;
            fbxOverwriteMap.Clear();
        }

        public void OnRefresh()
        {
            // ExecutePack re-selects the first packed child so the canvas shows
            // the packed UV1; that selection change routes back here via the
            // Hub. Destroying the packed meshes now would wipe results the user
            // still needs to Apply / Overwrite. Skip the destructive cleanup
            // while the new selection is still inside the packed hierarchy root
            // (mirrors the guard in RefreshEntriesIfNeeded).
            var sel = Selection.activeGameObject;
            if (packedMeshes.Count > 0 && hierarchyRoot != null && sel != null &&
                (sel == hierarchyRoot || sel.transform.IsChildOf(hierarchyRoot.transform)))
                return;

            RestoreScene();
            DestroyPackedMeshes();
        }

        void OnEditorHierarchyChanged() => entriesBuilt = false;

        // ── Entries ──

        void RefreshEntriesIfNeeded()
        {
            var sel = Selection.activeGameObject;
            if (entriesBuilt && sel == lastSelection) return;

            // Row-click sets Selection to a descendant so the canvas shows
            // that mesh's UV1 — keep the original root and list intact.
            if (entriesBuilt && hierarchyRoot != null && sel != null &&
                (sel == hierarchyRoot || sel.transform.IsChildOf(hierarchyRoot.transform)))
            {
                lastSelection = sel;
                return;
            }

            RefreshEntries();
            lastSelection = sel;
            entriesBuilt = true;
        }

        void RefreshEntries()
        {
            // Snapshot user include toggles so selection changes don't reset
            // checkboxes.
            var prevInclude = new Dictionary<int, bool>();
            foreach (var e in hierarchyEntries)
                if (e?.renderer != null)
                    prevInclude[e.renderer.GetInstanceID()] = e.include;

            hierarchyEntries.Clear();
            hierarchyRoot = Selection.activeGameObject;
            if (hierarchyRoot == null) return;

            foreach (var r in hierarchyRoot.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (MeshHygieneUtility.IsCollisionNodeName(r.name)) continue;
                var mf = r.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                if (mf.sharedMesh.vertexCount == 0) continue;

                var entry = new MeshEntry
                {
                    lodIndex = 0,
                    renderer = r,
                    meshFilter = mf,
                    originalMesh = mf.sharedMesh,
                    fbxMesh = mf.sharedMesh,
                    meshGroupKey = UvToolContext.ExtractGroupKey(r.name)
                };
                if (prevInclude.TryGetValue(r.GetInstanceID(), out var prev))
                    entry.include = prev;
                hierarchyEntries.Add(entry);
            }
        }

        void SyncFbxOverwriteMap()
            => FbxSaveSelection.Sync(hierarchyEntries, fbxOverwriteMap);

        // ── UI ──

        public void OnDrawSidebar()
        {
            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("UV1 Pack (Hierarchy)", EditorStyles.boldLabel);
            EditorGUILayout.Space(4);

            RefreshEntriesIfNeeded();
            if (hierarchyRoot == null || hierarchyEntries.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    "Select a root GameObject that has active MeshRenderer descendants.",
                    MessageType.Info);
                return;
            }

            EditorGUILayout.LabelField(
                $"Root: {hierarchyRoot.name}  ({hierarchyEntries.Count} meshes)",
                EditorStyles.miniLabel);

            DrawMeshList();
            DrawPackSettings();

            EditorGUILayout.Space(8);
            DrawPackActions();

            if (packedMeshes.Count == 0) return;

            DrawResults();
            DrawApplyRow();
            DrawFbxOverwritePicker();
        }

        void DrawMeshList()
        {
            int included = 0;
            foreach (var e in hierarchyEntries) if (e.include) included++;

            meshesFoldout = EditorGUILayout.Foldout(meshesFoldout,
                $"Meshes  ({included} / {hierarchyEntries.Count} included)", true);
            if (!meshesFoldout) return;

            EditorGUI.indentLevel++;
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("All", EditorStyles.miniButtonLeft))
                foreach (var e in hierarchyEntries) e.include = true;
            if (GUILayout.Button("None", EditorStyles.miniButtonMid))
                foreach (var e in hierarchyEntries) e.include = false;
            if (GUILayout.Button("Invert", EditorStyles.miniButtonRight))
                foreach (var e in hierarchyEntries) e.include = !e.include;
            EditorGUILayout.EndHorizontal();

            listVisibleRows = EditorGUILayout.IntSlider(
                new GUIContent("Rows", "Number of rows visible before scrolling."),
                listVisibleRows, 3, 30);

            float rowHeight = EditorGUIUtility.singleLineHeight + 4f;
            float listHeight = Mathf.Min(hierarchyEntries.Count, listVisibleRows) * rowHeight + 6f;
            meshesScroll = EditorGUILayout.BeginScrollView(meshesScroll,
                alwaysShowHorizontal: false, alwaysShowVertical: false,
                GUIStyle.none, GUI.skin.verticalScrollbar, GUI.skin.scrollView,
                GUILayout.Height(listHeight));

            foreach (var e in hierarchyEntries)
            {
                if (e == null || e.renderer == null) continue;
                bool hasUv1 = MeshHasUv1(e.originalMesh);
                string fbxName = e.fbxMesh != null
                    ? System.IO.Path.GetFileName(AssetDatabase.GetAssetPath(e.fbxMesh))
                    : null;
                string tooltip = (string.IsNullOrEmpty(fbxName) ? "" : fbxName + "\n")
                    + (hasUv1 ? "Has UV1 → will be repacked." : "No UV1 → unwrap from UV0.")
                    + "\nClick to ping in Hierarchy";

                EditorGUILayout.BeginHorizontal();
                bool next = EditorGUILayout.Toggle(e.include, GUILayout.Width(22));
                if (next != e.include) e.include = next;
                GUILayout.Space(4);
                string rowLabel = hasUv1 ? e.renderer.name : e.renderer.name + "  *";
                if (GUILayout.Button(new GUIContent(rowLabel, tooltip), EditorStyles.label))
                {
                    // Select (not just ping) so the shared UV canvas refreshes
                    // onto this mesh via ctx.RefreshStandalone and shows UV1.
                    Selection.activeGameObject = e.renderer.gameObject;
                    EditorGUIUtility.PingObject(e.renderer.gameObject);
                }
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();
            EditorGUI.indentLevel--;
        }

        void DrawPackSettings()
        {
            EditorGUILayout.Space(4);
            resolution = EditorGUILayout.IntField(
                new GUIContent("Atlas Resolution", "Target pixel resolution for the UV1 atlas."),
                resolution);
            if (resolution < 64) resolution = 64;
            shellPadding = EditorGUILayout.IntSlider(
                new GUIContent("Shell Padding", "Pixels between shells."),
                shellPadding, 0, 16);
            borderPadding = EditorGUILayout.IntSlider(
                new GUIContent("Border Padding", "Pixels of atlas-edge inset."),
                borderPadding, 0, 16);
        }

        void DrawPackActions()
        {
            var bgc = GUI.backgroundColor;
            EditorGUILayout.BeginHorizontal();
            GUI.backgroundColor = new Color(.4f, .8f, .4f);
            string blocked = packing ? "Packing…" : UiJob.BusyReason;
            using (new EditorGUI.DisabledScope(blocked != null))
            {
                if (GUILayout.Button(new GUIContent(packing ? $"Packing {packDone} / {packTotal}…" : "Pack UV1", blocked), GUILayout.Height(28)))
                    _ = ExecutePack();
            }
            GUI.backgroundColor = new Color(.9f, .3f, .3f);
            using (new EditorGUI.DisabledScope(packing || packedMeshes.Count == 0))
            {
                if (GUILayout.Button("Clear", GUILayout.Height(28)))
                {
                    RestoreScene();
                    DestroyPackedMeshes();
                    requestRepaint?.Invoke();
                }
            }
            GUI.backgroundColor = bgc;
            EditorGUILayout.EndHorizontal();
        }

        void DrawResults()
        {
            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("Results", EditorStyles.boldLabel);
            int okCount = 0, failCount = 0, totalShells = 0;
            foreach (var r in packedResults.Values)
            {
                if (r.ok) okCount++; else failCount++;
                totalShells += r.shellCount;
            }
            EditorGUILayout.LabelField(
                $"  Packed: {okCount},  Failed: {failCount},  Shells: {totalShells}",
                EditorStyles.miniLabel);
            if (failCount > 0)
            {
                foreach (var kvp in packedResults)
                    if (!kvp.Value.ok)
                        EditorGUILayout.LabelField($"  • {kvp.Key.name}: {kvp.Value.error}", EditorStyles.miniLabel);
            }
        }

        void DrawApplyRow()
        {
            var bgc = GUI.backgroundColor;
            EditorGUILayout.BeginHorizontal();
            GUI.backgroundColor = packedAppliedToScene ? new Color(.3f, .7f, 1f) : new Color(.3f, .85f, .4f);
            if (GUILayout.Button(packedAppliedToScene ? "Applied ✓" : "Apply to Mesh", GUILayout.Height(24)))
                ApplyToScene();
            GUI.backgroundColor = new Color(.6f, .6f, .6f);
            using (new EditorGUI.DisabledScope(!packedAppliedToScene))
            {
                if (GUILayout.Button("Restore", GUILayout.Height(24)))
                    RestoreScene();
            }
            GUI.backgroundColor = bgc;
            EditorGUILayout.EndHorizontal();
        }

        void DrawFbxOverwritePicker()
            => FbxSaveSelection.Draw(hierarchyEntries, fbxOverwriteMap, ref fbxOverwriteFoldout, ref fbxOverwriteScroll, listVisibleRows);

        // ── Pack ──

        // Its own catch logs any failure, so the caller lets the task go.
        async Task ExecutePack()
        {
            if (packing || UiJob.BusyReason != null) return;
            RestoreScene();
            DestroyPackedMeshes();

            var entries = hierarchyEntries.Where(e => e.include && e.renderer != null).ToList();
            if (entries.Count == 0)
            {
                UvtLog.Warn("[UV1] No meshes selected.");
                return;
            }

            var opts = new RepackOptions
            {
                padding       = (uint)Mathf.Max(0, shellPadding),
                borderPadding = (uint)Mathf.Max(0, borderPadding),
                resolution    = (uint)Mathf.Max(64, resolution),
                texelsPerUnit = 0f,
                bilinear      = true,
                blockAlign    = false,
                bruteForce    = false,
            };

            var sources = new List<Mesh>();
            foreach (var e in entries)
            {
                var src = e.fbxMesh ?? e.originalMesh;
                if (src != null && !sources.Contains(src)) sources.Add(src); // dedup shared sub-asset
            }

            int stamp = packStamp;
            int ok = 0, fail = 0;
            bool cancelled = false;
            packing = true;
            packDone = 0;
            packTotal = sources.Count;
            // A script reload would drop the awaited pack and the clones it holds.
            EditorApplication.LockReloadAssemblies();
            UvProgress.Begin($"Pack UV1 ({sources.Count} mesh{(sources.Count == 1 ? "" : "es")})", cancelable: true);
            try
            {
                foreach (var src in sources)
                {
                    if (UvProgress.CancelRequested) { cancelled = true; break; }
                    if (src == null) { packDone++; continue; }
                    UvProgress.Report((float)packDone / packTotal, src.name);

                    var clone = UnityEngine.Object.Instantiate(src);
                    clone.name = src.name;
                    clone.hideFlags = HideFlags.HideAndDontSave;

                    RepackResult res;
                    try { res = await XatlasRepack.RepackSingleAsync(clone, opts); }
                    catch
                    {
                        UnityEngine.Object.DestroyImmediate(clone);
                        throw;
                    }
                    packDone++;
                    // Clear, a change of the model or the window closing dropped the results meanwhile.
                    if (stamp != packStamp)
                    {
                        UnityEngine.Object.DestroyImmediate(clone);
                        cancelled = true;
                        break;
                    }
                    // A pack stopped by Cancel is no result.
                    if (UvProgress.CancelRequested && !res.ok)
                    {
                        UnityEngine.Object.DestroyImmediate(clone);
                        cancelled = true;
                        break;
                    }
                    packedMeshes[src] = clone;
                    packedResults[src] = res;
                    if (res.ok) ok++; else
                    {
                        fail++;
                        UvtLog.Warn($"[UV1] Pack failed for '{src.name}': {res.error}");
                    }
                    requestRepaint?.Invoke();
                }
            }
            catch (Exception ex)
            {
                UvtLog.Error("[UV1] Pack failed: " + ex.Message);
                if (UvProgress.IsActive) UvProgress.Fail(ex.Message);
            }
            finally
            {
                if (UvProgress.IsActive)
                {
                    if (cancelled || UvProgress.CancelRequested) UvProgress.Cancel();
                    else UvProgress.End();
                }
                packing = false;
                EditorApplication.UnlockReloadAssemblies();
                var waiting = whenIdle.ToArray();
                whenIdle.Clear();
                foreach (var action in waiting)
                {
                    try { action(); }
                    catch (Exception ex) { UvtLog.Error("[UV1] Cleanup after the pack failed: " + ex.Message); }
                }
            }

            UvtLog.Info(cancelled
                ? $"[UV1] Pack cancelled after {ok + fail} of {sources.Count} mesh(es): packed {ok}, failed {fail}."
                : $"[UV1] Packed {ok} mesh(es), failed {fail}.");

            // Auto-select the first packed renderer so the shared UV canvas
            // populates via UvToolHub.OnSelectionChange → ctx.RefreshStandalone.
            // Without this, a parent GameObject selected as root leaves ctx
            // empty (Refresh(null) path) and the canvas shows "No meshes".
            // Not while another tab is shown: the selection is the user's there.
            if (ok > 0 && shown && stamp == packStamp)
            {
                foreach (var e in entries)
                {
                    var src = e.fbxMesh ?? e.originalMesh;
                    if (src == null) continue;
                    if (!packedResults.TryGetValue(src, out var res) || !res.ok) continue;
                    if (e.renderer == null) continue;
                    if (Selection.activeGameObject != e.renderer.gameObject)
                        Selection.activeGameObject = e.renderer.gameObject;
                    break;
                }
            }

            requestRepaint?.Invoke();
        }

        void ApplyToScene()
        {
            if (packedMeshes.Count == 0) return;
            // Clear previous apply state (restore into old scene refs first)
            // so re-apply on a different hierarchy doesn't stack backups.
            RestoreScene();

            int applied = 0;
            foreach (var e in hierarchyEntries)
            {
                if (!e.include || e.renderer == null || e.meshFilter == null) continue;
                var src = e.fbxMesh ?? e.originalMesh;
                if (src == null) continue;
                if (!packedMeshes.TryGetValue(src, out var clone) || clone == null) continue;
                if (!packedResults.TryGetValue(src, out var res) || !res.ok) continue;

                Undo.RecordObject(e.meshFilter, "Apply UV1 Pack");
                var original = e.meshFilter.sharedMesh;
                e.meshFilter.sharedMesh = clone;
                e.originalMesh = clone; // snapshot lookup uses originalMesh
                appliedBackups.Add(new AppliedBackup
                {
                    mf = e.meshFilter,
                    originalFbxMesh = original,
                    appliedClone = clone
                });
                applied++;
            }
            UvtLog.Info($"[UV1] Applied to {applied} mesh(es).");
            SceneView.RepaintAll();
            requestRepaint?.Invoke();
        }

        void RestoreScene()
        {
            if (appliedBackups.Count == 0) return;
            int restored = 0;
            foreach (var b in appliedBackups)
            {
                if (b.mf == null) continue;
                // Only roll back if the MeshFilter still holds our applied
                // clone; external tooling may have swapped it already.
                if (b.mf.sharedMesh != b.appliedClone) continue;
                if (b.originalFbxMesh == null) continue;
                Undo.RecordObject(b.mf, "Restore Mesh");
                b.mf.sharedMesh = b.originalFbxMesh;
                restored++;
            }
            appliedBackups.Clear();
            // Also rewire any still-live hierarchyEntries so their
            // originalMesh reflects the restored state (the entries may
            // have been rebuilt against a different selection).
            foreach (var e in hierarchyEntries)
                if (e != null && e.meshFilter != null && e.meshFilter.sharedMesh != null)
                    e.originalMesh = e.meshFilter.sharedMesh;
            if (restored > 0) UvtLog.Info($"[UV1] Restored {restored} mesh(es) to original.");
            SceneView.RepaintAll();
            requestRepaint?.Invoke();
        }

        void DestroyPackedMeshes()
        {
            // If a clone is still assigned to a live MeshFilter (because the
            // user walked away without Restore), swap it back before destroy
            // to avoid leaving missing-mesh refs in the scene.
            RestoreScene();
            packStamp++;
            foreach (var m in packedMeshes.Values)
                if (m != null) UnityEngine.Object.DestroyImmediate(m);
            packedMeshes.Clear();
            packedResults.Clear();
        }

        internal List<MeshEntry> SaveEntries()
        {
            return hierarchyEntries.Where(e => e != null && e.include)
                .Select(e => (entry: e, source: e.fbxMesh ?? e.originalMesh))
                .Where(p => p.source != null && packedMeshes.ContainsKey(p.source) &&
                    packedResults.TryGetValue(p.source, out var result) && result.ok)
                .Select(p => p.entry.PreviewCopy(packedMeshes[p.source])).ToList();
        }

        public bool CanExportFbx => !UvProgress.IsActive && SaveEntries().Any(e => SidecarStore.IsFbxPath(AssetDatabase.GetAssetPath(e.fbxMesh)) &&
            (!fbxOverwriteMap.TryGetValue(AssetDatabase.GetAssetPath(e.fbxMesh), out var use) || use));
        public void ExportFbx(bool overwriteSource)
        {
            SyncFbxOverwriteMap();
            var entries = SaveEntries().Where(e => fbxOverwriteMap.TryGetValue(AssetDatabase.GetAssetPath(e.fbxMesh), out var use) && use).ToList();
            ctx.Assets.ExportToolEntries(entries, FbxExportIntent.UV1, overwriteSource);
        }

        // ── Helpers ──

        static bool MeshHasUv1(Mesh mesh)
        {
            if (mesh == null) return false;
            var list = new List<Vector2>();
            mesh.GetUVs(1, list);
            return list.Count == mesh.vertexCount && list.Count > 0;
        }

        // ── Unused IUvTool members ──

        public void OnDrawToolbarExtra() { }
        public void OnDrawStatusBar() { }
        public void OnDrawCanvasOverlay(UvCanvasView canvas, float cx, float cy, float sz) { }
        public IEnumerable<UvCanvasView.FillModeEntry> GetFillModes() { yield break; }
        public void OnSceneGUI(SceneView sv) { }
    }
}
