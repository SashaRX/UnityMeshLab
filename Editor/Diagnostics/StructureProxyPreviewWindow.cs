using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using S = SashaRX.UnityMeshLab.StructureProxyPreviewSource;
using D = SashaRX.UnityMeshLab.StructureProxyOpenSheetGeometryDiagnostic;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Opt-in detached preview only. No live/default remesh pipeline, scene mutation or asset output.</summary>
    internal sealed class StructureProxyPreviewWindow : EditorWindow
    {
        // Deliberately not serialized: reload/reopen requires a fresh explicit opt-in and capture.
        [NonSerialized] internal bool geometryOnlyEnabled;
        [NonSerialized] internal bool declaredSingleSheet;
        Object source;
        Mesh capturedMesh;
        int capturedDirtyCount;
        S.Catalog catalog;
        S.Domain[] domains = Array.Empty<S.Domain>();
        int selectedDomain = -1, targetTriangles = 2;
        float allowedDistance = 0.01f;
        string status = "Disabled. Choose a readable Mesh asset or a MeshFilter to inspect.";
        string captureIdentity;
        Vector2 domainScroll, controlsScroll;
        bool showMapping, wireframe = true, wireOnly;
        StructureProxyPreviewView view;
        StructureProxyPreviewWork<S.Catalog> captureWork;
        StructureProxyPreviewWork<D.Result> generationWork;
        D.Request generationRequest;
        D.Result result;
        StructureProxyPreviewMeshes meshes;
        MeshViewport3D viewport;
        internal const string MenuPath = "Tools/Mesh Lab/Diagnostics/Open-sheet Proxy Preview";
        internal const int MaximumSeconds = 30;

        [MenuItem(MenuPath)]
        static void Open() => GetWindow<StructureProxyPreviewWindow>("Proxy Preview");

        void OnEnable()
        {
            geometryOnlyEnabled = false; declaredSingleSheet = false;
            status = "Disabled. Choose a readable Mesh asset or a MeshFilter to inspect.";
            view = StructureProxyPreviewView.Source; selectedDomain = -1; domainScroll = Vector2.zero;
            catalog = null; result = null; generationRequest = null; capturedMesh = null; domains = Array.Empty<S.Domain>();
            captureWork = new StructureProxyPreviewWork<S.Catalog>();
            generationWork = new StructureProxyPreviewWork<D.Result>();
            meshes = new StructureProxyPreviewMeshes();
            Undo.undoRedoPerformed += OnExternalChange;
            EditorApplication.projectChanged += OnExternalChange;
            minSize = new Vector2(600, 620);
        }
        void OnDisable()
        {
            Undo.undoRedoPerformed -= OnExternalChange;
            EditorApplication.projectChanged -= OnExternalChange;
            captureWork?.Dispose(); generationWork?.Dispose();
            ClearDisplay(); catalog = null; result = null; generationRequest = null;
            domains = Array.Empty<S.Domain>(); capturedMesh = null;
        }
        void OnSelectionChange() => Invalidate("Selection changed. Capture the chosen source again before generating.");
        void OnExternalChange() => Invalidate("Project or undo state changed. Capture the source again before generating.");
        bool Busy => captureWork != null && captureWork.IsRunning || generationWork != null && generationWork.IsRunning;

        void OnInspectorUpdate()
        {
            if (capturedMesh && (ResolveMesh(source) != capturedMesh || EditorUtility.GetDirtyCount(capturedMesh) != capturedDirtyCount))
                Invalidate("Source changed since capture. No stale result is retained.");
            if (!capturedMesh && (catalog != null || Busy)) Invalidate("Source was removed. No result can be published.");
            PollCapture(); PollGeneration();
            if (Busy) Repaint();
        }

        void OnGUI()
        {
            controlsScroll = EditorGUILayout.BeginScrollView(controlsScroll, GUILayout.Height(Mathf.Max(250, position.height - 270)));
            EditorGUILayout.LabelField("Open-sheet proxy: detached geometry preview", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(D.ScopeWarning, MessageType.Warning);
            bool enabled = EditorGUILayout.ToggleLeft("Enable geometry-only diagnostic (exact-coordinate connectivity)", geometryOnlyEnabled);
            if (enabled != geometryOnlyEnabled) { geometryOnlyEnabled = enabled; Invalidate("Policy changed. Capture again."); }
            using (new EditorGUI.DisabledScope(Busy)) {
                var picked = EditorGUILayout.ObjectField("Source Mesh / MeshFilter", source, typeof(Object), true);
                if (picked != source) { Invalidate("Source changed. Capture to list components."); source = picked; }
                if (GUILayout.Button("Use current selection")) { Invalidate("Source changed. Capture to list components."); source = Selection.activeObject; }
            }
            string selectionIssue = SelectionIssue(source);
            if (selectionIssue != null) EditorGUILayout.HelpBox(selectionIssue, MessageType.Info);
            EditorGUILayout.LabelField("Coordinates", "Mesh-local units; scene transform is not applied to either view.");
            EditorGUILayout.HelpBox(S.ScopeWarning, MessageType.Info);
            using (new EditorGUI.DisabledScope(!geometryOnlyEnabled || Busy || !ResolveMesh(source)))
                if (GUILayout.Button("Capture source and list all components")) BeginCapture();
            if (Busy && GUILayout.Button("Cancel pending work")) {
                captureWork.Cancel(); generationWork.Cancel(); status = "Cancellation requested. No partial generated result is published.";
            }
            DrawDomains(); DrawGenerationControls();
            EditorGUILayout.HelpBox(status, MessageType.None);
            EditorGUILayout.EndScrollView();
            DrawComparison();
        }

        static string SelectionIssue(Object value)
        {
            if (!value) return "Choose a readable Mesh asset, a MeshFilter, or a GameObject with its own MeshFilter. Child hierarchies and skinned sources are not automatically substituted.";
            var mesh = ResolveMesh(value);
            if (!mesh) return "Unsupported selection: no direct Mesh/MeshFilter source. Select a Mesh sub-asset or a GameObject's own MeshFilter; skinned meshes and child hierarchies are not captured.";
            if (!mesh.isReadable) return "This mesh is CPU-unreadable. Capture will reject it; import settings are not changed automatically.";
            return null;
        }

        static Mesh ResolveMesh(Object value)
        {
            if (!value) return null;
            if (value is Mesh mesh) return mesh;
            if (value is MeshFilter filter) return filter.sharedMesh;
            if (value is GameObject gameObject) { var component = gameObject.GetComponent<MeshFilter>(); return component ? component.sharedMesh : null; }
            return null;
        }

        static void ReadGeometry(Mesh mesh, out Vector3[] positions, out int[][] submeshes)
        {
            if (!mesh || !mesh.isReadable) throw new InvalidOperationException("Source mesh is missing or CPU-unreadable. No import settings were changed.");
            if (mesh.vertexCount > S.MaximumVertices || mesh.subMeshCount > S.MaximumSubmeshes)
                throw new InvalidOperationException("Source exceeds diagnostic capture limits (1,000,000 vertices, 1,024 submeshes).");
            long indexCount = 0;
            for (int sub = 0; sub < mesh.subMeshCount; ++sub) {
                if (mesh.GetTopology(sub) != MeshTopology.Triangles)
                    throw new InvalidOperationException("Submesh " + sub + " is not triangle topology. Nothing was silently omitted.");
                indexCount += mesh.GetIndexCount(sub);
                if (indexCount > S.MaximumTriangles * 3L) throw new InvalidOperationException("Source exceeds 1,000,000 triangles.");
            }
            positions = mesh.vertices; submeshes = new int[mesh.subMeshCount][];
            for (int sub = 0; sub < submeshes.Length; ++sub) submeshes[sub] = mesh.GetIndices(sub, true);
        }

        void BeginCapture()
        {
            if (!geometryOnlyEnabled || Busy) return;
            Invalidate("Capturing detached geometry. Original assets and scene objects are never modified.");
            try {
                var mesh = ResolveMesh(source);
                ReadGeometry(mesh, out var points, out var submeshes);
                string identity = AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long fileId)
                    ? guid + ":" + fileId : "session-mesh:" + mesh.GetInstanceID() + ":" + mesh.name;
                capturedMesh = mesh; capturedDirtyCount = EditorUtility.GetDirtyCount(mesh); captureIdentity = identity;
                captureWork.Start(token => S.Capture(points, submeshes, identity, true, token), MaximumSeconds * 1000);
            }
            catch (Exception exception) { Invalidate(exception.Message); }
        }

        void PollCapture()
        {
            if (captureWork == null || !captureWork.TryTake(out var value, out var error)) return;
            if (error != null) { status = error; Repaint(); return; }
            if (!CheckCurrentGeometry(value.GeometrySignature)) return;
            catalog = value; domains = value.Domains;
            status = value.VertexCount + " original vertices, " + value.TriangleCount + " triangles; " + domains.Length + " components. Select one explicitly.";
            Repaint();
        }

        void DrawDomains()
        {
            if (catalog == null) return;
            EditorGUILayout.LabelField("Source mapping", captureIdentity);
            EditorGUILayout.LabelField("Snapshot SHA-256", catalog.GeometrySignature);
            domainScroll = EditorGUILayout.BeginScrollView(domainScroll, GUILayout.Height(110));
            // Draw only visible rows, so a source containing many isolated faces remains usable.
            const float rowHeight = 22;
            int first = Math.Min(Math.Max(0, domains.Length - 1), Math.Max(0, (int)(domainScroll.y / rowHeight) - 1));
            int end = Math.Min(domains.Length, first + 8);
            GUILayout.Space(first * rowHeight);
            for (int i = first; i < end; ++i) {
                var domain = domains[i];
                string label = "Submesh " + domain.Submesh + " / component " + domain.Component + ": " + domain.TriangleCount + " triangles, " + domain.OriginalVertexCount + " vertices" + (domain.IsWithinLimits ? " [candidate]" : " [over limit]");
                using (new EditorGUI.DisabledScope(Busy))
                    if (GUILayout.Toggle(selectedDomain == i, label, "Button", GUILayout.Height(rowHeight)) && selectedDomain != i) SelectDomain(i);
            }
            GUILayout.Space((domains.Length - end) * rowHeight);
            EditorGUILayout.EndScrollView();
            if (selectedDomain < 0) return;
            var selected = domains[selectedDomain];
            EditorGUILayout.HelpBox(selected.Reason, selected.IsWithinLimits ? MessageType.Info : MessageType.Warning);
            showMapping = EditorGUILayout.Foldout(showMapping, "Original face mapping (submesh-concatenated, zero-based)");
            if (showMapping) {
                var ids = selected.FaceOrdinals;
                EditorGUILayout.SelectableLabel(string.Join(", ", ids.Take(64)) + (ids.Length > 64 ? " ... (" + ids.Length + " total)" : ""), GUILayout.Height(35));
                if (GUILayout.Button("Copy complete face mapping")) EditorGUIUtility.systemCopyBuffer = string.Join(",", ids);
            }
        }

        void SelectDomain(int index)
        {
            generationWork.Cancel(); result = null; generationRequest = null; declaredSingleSheet = false;
            selectedDomain = index; ClearDisplay(); view = StructureProxyPreviewView.Source;
            targetTriangles = Math.Max(1, domains[index].TriangleCount / 2);
            if (!domains[index].IsWithinLimits) { status = domains[index].Reason; return; }
            try {
                catalog.DomainGeometry(index, out var points, out var faces);
                meshes.SetSource(points, faces); EnsureViewport(); viewport.Frame(meshes.Source.bounds);
                status = "SOURCE shows the selected original component. No generated mesh yet.";
            }
            catch (Exception exception) { status = exception.Message; ClearDisplay(); }
        }

        void DrawGenerationControls()
        {
            if (selectedDomain < 0 || catalog == null) return;
            using (new EditorGUI.DisabledScope(Busy)) {
                EditorGUI.BeginChangeCheck();
                declaredSingleSheet = EditorGUILayout.ToggleLeft("I declare this component is one intended sheet; coordinate coincidence alone is not proof", declaredSingleSheet);
                allowedDistance = EditorGUILayout.FloatField("Allowed distance (mesh-local units)", allowedDistance);
                targetTriangles = EditorGUILayout.IntField("Requested triangle target", targetTriangles);
                if (EditorGUI.EndChangeCheck()) { ClearGenerated(); status = "Settings changed. Generate again to certify these values."; }
            }
            bool valid = geometryOnlyEnabled && declaredSingleSheet && domains[selectedDomain].IsWithinLimits &&
                !float.IsNaN(allowedDistance) && !float.IsInfinity(allowedDistance) && allowedDistance >= 0 && targetTriangles >= 1;
            using (new EditorGUI.DisabledScope(Busy || !valid))
                if (GUILayout.Button("Generate detached preview (30 second time limit)")) BeginGeneration();
        }

        void BeginGeneration()
        {
            if (!geometryOnlyEnabled || !declaredSingleSheet || Busy || catalog == null || selectedDomain < 0) return;
            if (!CheckCurrentGeometry(catalog.GeometrySignature)) return;
            ClearGenerated();
            try {
                generationRequest = catalog.BindDomain(selectedDomain, allowedDistance, targetTriangles, declaredSingleSheet);
                var request = generationRequest;
                generationWork.Start(token => D.Generate(request, maximumCaptureWork: 10000000,
                    maximumGenerationWork: 10000000, maximumAttempts: 2000, maximumSteps: 256, token: token), MaximumSeconds * 1000);
                status = "Generating with bounded work and cancellation. This may stop above the requested triangle target.";
            }
            catch (Exception exception) { status = exception.Message; }
        }

        void PollGeneration()
        {
            if (generationWork == null || !generationWork.TryTake(out var value, out var error)) return;
            if (error != null) { status = error; Repaint(); return; }
            if (catalog == null || !CheckCurrentGeometry(catalog.GeometrySignature)) return;
            if (generationRequest == null || !value.AppliesTo(generationRequest)) { ClearGenerated(); status = "Stale request binding rejected."; return; }
            result = value;
            if (!value.HasGeometry) { status = value.Reason; Repaint(); return; }
            try {
                meshes.SetGenerated(value.Positions.Select(p => new Vector3(p.X, p.Y, p.Z)).ToArray(), value.Indices);
                status = "SOURCE " + domains[selectedDomain].TriangleCount + " → GENERATED " + value.Indices.Length / 3 + " triangles. Certified geometric distance bound ≈ " +
                    value.Certificate.PropagatedBound.ToDouble().ToString("G9") + " mesh-local units (rounded display; allowed " + generationRequest.AllowedDistance.ToString("G9") + "). " +
                    "Target " + generationRequest.TargetTriangles + "; " + value.Certificate.CertifiedSteps + " certified steps. Geometry only.";
                view = StructureProxyPreviewView.Generated;
            }
            catch (Exception exception) { ClearGenerated(); status = exception.Message; }
            Repaint();
        }

        bool CheckCurrentGeometry(string signature)
        {
            try {
                if (!capturedMesh || ResolveMesh(source) != capturedMesh) throw new InvalidOperationException("Source selection changed.");
                ReadGeometry(capturedMesh, out var points, out var submeshes);
                if (S.Fingerprint(points, submeshes) != signature) throw new InvalidOperationException("Source geometry changed since capture.");
                return true;
            }
            catch (Exception exception) { Invalidate(exception.Message + " Capture again; stale output was discarded."); return false; }
        }

        void DrawComparison()
        {
            using (new EditorGUILayout.HorizontalScope()) {
                view = (StructureProxyPreviewView)GUILayout.Toolbar((int)view, new[] { "SOURCE", "GENERATED" });
                wireframe = GUILayout.Toggle(wireframe, "Wire", "Button", GUILayout.Width(55));
                wireOnly = GUILayout.Toggle(wireOnly, "Wire only", "Button", GUILayout.Width(75));
                if (GUILayout.Button("Frame source", GUILayout.Width(100)) && meshes.Source) { EnsureViewport(); viewport.Frame(meshes.Source.bounds); }
            }
            bool certified = result != null && result.HasGeometry;
            if (view == StructureProxyPreviewView.Generated && !certified)
                EditorGUILayout.HelpBox("No certified generated result. SOURCE remains available; no substitute is shown here.", MessageType.Info);
            EditorGUILayout.LabelField("One shared camera and identity transform for both views. Drag to orbit; scroll to zoom. Neutral geometry shading only.", EditorStyles.miniLabel);
            EditorGUILayout.LabelField("Both views are frozen snapshots. Recapture source edits. Normals are recalculated per index; seam smoothing can differ.", EditorStyles.miniLabel);
            var rect = GUILayoutUtility.GetRect(100, 100, GUILayout.ExpandHeight(true), GUILayout.MinHeight(180));
            if (meshes.Source) {
                EnsureViewport(); viewport.Wireframe = wireframe;
                viewport.Draw(rect, meshes.Items(view, certified, wireOnly), null);
            }
            else EditorGUI.DrawRect(rect, new Color(0.16f, 0.19f, 0.24f));
        }

        void EnsureViewport()
        { if (viewport == null) viewport = new MeshViewport3D { RequestRepaint = Repaint, ShowGrid = false, ShowAxes = true }; }
        void ClearGenerated()
        {
            result = null; generationRequest = null;
            if (meshes != null && meshes.Generated) { viewport?.InvalidateMesh(meshes.Generated); meshes.ClearGenerated(); }
            view = StructureProxyPreviewView.Source;
        }
        void ClearDisplay()
        { viewport?.Dispose(); viewport = null; meshes?.Dispose(); }
        void Invalidate(string message)
        {
            captureWork?.Cancel(); generationWork?.Cancel();
            ClearDisplay(); catalog = null; result = null; generationRequest = null;
            domains = Array.Empty<S.Domain>(); selectedDomain = -1; capturedMesh = null; declaredSingleSheet = false; domainScroll = Vector2.zero;
            status = message; Repaint();
        }
    }
}
