using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using D = SashaRX.UnityMeshLab.PerforatedFacadeProxyDiagnostic;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Explicit detached geometry experiment. Never applies, bakes, saves, or replaces source meshes.</summary>
    internal sealed class PerforatedFacadePreviewWindow : EditorWindow
    {
        internal const string MenuPath = "Tools/Mesh Lab/Diagnostics/Perforated Facade Preview";
        internal const int MaximumSeconds = 120;
        // Bound expensive Unity readback before the managed generator's own resource checks.
        internal const int MaximumCaptureVertices = 1500000, MaximumCaptureFaces = 500000;
        internal const int MaximumCaptureRenderers = 4096, MaximumCaptureNodes = 4096, MaximumCaptureDepth = 128;
        [NonSerialized] internal bool geometryOnlyEnabled;
        [NonSerialized] internal bool includeHierarchy;
        [NonSerialized] internal bool enableWindowReceivers;
        GameObject source, capturedRoot;
        int maximumReceiverApertures = 17, preferredTriangles = 5000;
        bool capturedHierarchy, capturedReceivers, wireframe = true, wireOnly;
        int capturedApertures, capturedTarget, view;
        Matrix4x4 capturedRootMatrix;
        SourceStamp[] stamps = Array.Empty<SourceStamp>();
        D.Request request;
        D.Result result;
        StructureProxyPreviewWork<D.Result> generationWork;
        Mesh sourceMesh, baseMesh, generatedMesh;
        MeshViewport3D.Item[] sourceItems = Array.Empty<MeshViewport3D.Item>();
        MeshViewport3D.Item[] baseItems = Array.Empty<MeshViewport3D.Item>();
        MeshViewport3D.Item[] generatedItems = Array.Empty<MeshViewport3D.Item>();
        MeshViewport3D viewport;
        Vector2 controlsScroll;
        string status = "Disabled. Choose a GameObject with static MeshRenderer geometry.";
        string warnings = "";
        static readonly string[] ViewNames = { "SOURCE", "BASE", "RECEIVER OUTPUT" };
        const string CaptureScope = "Only static triangle meshes are supported. Hierarchy opt-in includes inactive/disabled static renderers and every LOD; nothing is filtered by name. Skinned, unreadable, missing, or non-triangle sources reject the entire capture.";
        const string GeometryScope = "Geometry only: material boundaries and appearance are not certified. All captured source donor geometry stays frozen. Texture/lightmap donors are not read. Receivers change surface support and windows remain blank and unbaked. Faithful baking and production publication are unavailable.";

        sealed class SourceStamp
        {
            internal Renderer Renderer;
            internal Mesh Mesh;
            internal int Dirty, RendererDirty;
            internal Matrix4x4 Matrix;
            internal string Name;
            internal bool Enabled, Active;
            internal SourceStamp(Renderer renderer, Mesh mesh)
            {
                Renderer = renderer; Mesh = mesh; Dirty = EditorUtility.GetDirtyCount(mesh);
                RendererDirty = EditorUtility.GetDirtyCount(renderer); Matrix = renderer.localToWorldMatrix;
                Name = renderer.name; Enabled = renderer.enabled; Active = renderer.gameObject.activeInHierarchy;
            }
            internal bool IsCurrent()
            {
                if (!Renderer || !Mesh || Renderer.GetComponent<MeshFilter>()?.sharedMesh != Mesh) return false;
                return EditorUtility.GetDirtyCount(Mesh) == Dirty && EditorUtility.GetDirtyCount(Renderer) == RendererDirty &&
                    Renderer.localToWorldMatrix == Matrix && Renderer.name == Name && Renderer.enabled == Enabled && Renderer.gameObject.activeInHierarchy == Active;
            }
        }

        [MenuItem(MenuPath)] static void Open() => GetWindow<PerforatedFacadePreviewWindow>("Facade Preview");
        void OnEnable()
        {
            geometryOnlyEnabled = false; includeHierarchy = false; enableWindowReceivers = false;
            maximumReceiverApertures = 17; preferredTriangles = 5000; view = 0;
            status = "Disabled. Choose a GameObject with static MeshRenderer geometry.";
            generationWork = new StructureProxyPreviewWork<D.Result>();
            Undo.undoRedoPerformed += OnExternalChange;
            EditorApplication.projectChanged += OnExternalChange;
            EditorApplication.hierarchyChanged += OnExternalChange;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeReload;
            minSize = new Vector2(650, 680);
        }
        void OnDisable()
        {
            Undo.undoRedoPerformed -= OnExternalChange;
            EditorApplication.projectChanged -= OnExternalChange;
            EditorApplication.hierarchyChanged -= OnExternalChange;
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeReload;
            generationWork?.Dispose(); Invalidate("Closed. Capture again after reopening.");
        }
        void OnBeforeReload() { generationWork?.Dispose(); Invalidate("Reloading. Capture and opt in again."); }
        void OnSelectionChange() => Invalidate("Selection changed. Capture again; stale output was discarded.");
        void OnExternalChange() => Invalidate("Project, hierarchy, or undo state changed. Capture again.");
        void SettingsChanged() => Invalidate("Settings changed. Capture again with the new policy.");
        void CancelPreview() => Invalidate("Cancelled. No partial or previous output is retained.");
        bool Busy => generationWork != null && generationWork.IsRunning;

        void OnInspectorUpdate()
        {
            if (request != null && !QuickSourceCurrent()) Invalidate("Source or policy changed. Stale output was discarded.");
            PollGeneration();
            if (Busy) Repaint();
        }
        bool QuickSourceCurrent()
        {
            if (!geometryOnlyEnabled || !source || source != capturedRoot || source.transform.localToWorldMatrix != capturedRootMatrix ||
                includeHierarchy != capturedHierarchy || enableWindowReceivers != capturedReceivers ||
                maximumReceiverApertures != capturedApertures || preferredTriangles != capturedTarget) return false;
            foreach (var stamp in stamps) if (!stamp.IsCurrent()) return false;
            return true;
        }

        void OnGUI()
        {
            controlsScroll = EditorGUILayout.BeginScrollView(controlsScroll, GUILayout.Height(Mathf.Max(320, position.height - 270)));
            EditorGUILayout.LabelField("Perforated facade: detached geometry preview", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(GeometryScope, MessageType.Warning);
            EditorGUI.BeginChangeCheck();
            geometryOnlyEnabled = EditorGUILayout.ToggleLeft("Enable geometry-only diagnostic (no scene changes)", geometryOnlyEnabled);
            source = (GameObject)EditorGUILayout.ObjectField("Source GameObject", source, typeof(GameObject), true);
            includeHierarchy = EditorGUILayout.ToggleLeft("Explicitly capture the entire selected hierarchy, including inactive objects and all LODs", includeHierarchy);
            enableWindowReceivers = EditorGUILayout.ToggleLeft("Opt in to unbaked window receivers that change surface support", enableWindowReceivers);
            maximumReceiverApertures = EditorGUILayout.IntField("Maximum receiver apertures (1-17)", maximumReceiverApertures);
            preferredTriangles = EditorGUILayout.IntField("Preferred triangle budget (not a guarantee)", preferredTriangles);
            if (EditorGUI.EndChangeCheck()) SettingsChanged();
            if (GUILayout.Button("Use selected GameObject")) { source = Selection.activeGameObject; Invalidate("Source changed. Capture explicitly."); }
            EditorGUILayout.HelpBox(CaptureScope, MessageType.Info);
            EditorGUILayout.LabelField("Metric convention", "1 Unity unit = 1 metre; root world basis must be rigid/unit scale.");
            EditorGUILayout.LabelField("Space", "Frozen root-local coordinates; rigid unit-scale root required.");
            bool validPolicy = geometryOnlyEnabled && source && maximumReceiverApertures >= 1 && maximumReceiverApertures <= 17 && preferredTriangles >= 1 && preferredTriangles <= MaximumCaptureFaces;
            using (new EditorGUI.DisabledScope(Busy || !validPolicy))
                if (GUILayout.Button("Capture complete donor geometry")) BeginCapture();
            using (new EditorGUI.DisabledScope(Busy || request == null || !validPolicy))
                if (GUILayout.Button("Generate detached BASE / RECEIVER preview (120 second time limit)")) BeginGeneration();
            using (new EditorGUI.DisabledScope(!Busy && request == null))
                if (GUILayout.Button("Cancel / discard preview")) CancelPreview();
            if (request != null) {
                EditorGUILayout.LabelField("Snapshot SHA-256", request.SourceFingerprint);
                EditorGUILayout.LabelField("Frozen source", request.SourceTriangles + " triangles / " + stamps.Length + " static renderers");
            }
            EditorGUILayout.HelpBox(status, MessageType.None);
            if (!string.IsNullOrEmpty(warnings)) EditorGUILayout.HelpBox(warnings, MessageType.Warning);
            EditorGUILayout.EndScrollView();
            DrawComparison();
        }

        D.Policy CurrentPolicy() => new D.Policy { GeometryOnlyOptIn = geometryOnlyEnabled,
            EnableWindowReceivers = enableWindowReceivers, MaximumReceiverApertures = maximumReceiverApertures, PreferredTriangles = preferredTriangles };

        List<Renderer> CollectSource()
        {
            if (!source) throw new InvalidOperationException("Choose a source GameObject.");
            var renderers = new List<Renderer>();
            var pending = new Stack<(Transform node, int depth)>(); pending.Push((source.transform, 0));
            int nodes = 0;
            while (pending.Count > 0) {
                var entry = pending.Pop();
                if (++nodes > MaximumCaptureNodes || entry.depth > MaximumCaptureDepth)
                    throw new InvalidOperationException("Source hierarchy exceeds the bounded node/depth limit.");
                foreach (var renderer in entry.node.GetComponents<Renderer>()) {
                    if (!(renderer is MeshRenderer)) throw new InvalidOperationException("Skinned and other non-static renderer types are unsupported. No pose was evaluated or modified.");
                    if (renderers.Count >= MaximumCaptureRenderers) throw new InvalidOperationException("Source exceeds 4,096 static renderers.");
                    renderers.Add(renderer);
                }
                if (!includeHierarchy) continue;
                if (entry.node.childCount > MaximumCaptureNodes - nodes - pending.Count)
                    throw new InvalidOperationException("Source hierarchy exceeds the bounded node limit.");
                for (int i = entry.node.childCount - 1; i >= 0; --i) pending.Push((entry.node.GetChild(i), entry.depth + 1));
            }
            if (renderers.Count == 0) throw new InvalidOperationException("No static renderers in the selected scope. Opt in explicitly to include children.");
            return renderers;
        }

        // Root-local capture preserves world distances only for a rigid unit basis.
        // Float rotation matrices need a small numerical orthonormality tolerance.
        // Reflections are allowed: orthonormal columns can have determinant -1.
        internal static void RequireRigidUnitMetric(Matrix4x4 matrix)
        {
            const double tolerance = 0.00001;
            const string error = "Capture requires a finite rigid unit-scale root world transform (reflection allowed). Scale/shear cannot preserve metric thresholds in root-local space. Select an appropriate existing root; no transforms were changed.";
            for (int i = 0; i < 16; ++i)
                if (float.IsNaN(matrix[i]) || float.IsInfinity(matrix[i])) throw new InvalidOperationException(error);
            if (matrix.m30 != 0 || matrix.m31 != 0 || matrix.m32 != 0 || matrix.m33 != 1)
                throw new InvalidOperationException(error);
            for (int a = 0; a < 3; ++a)
                for (int b = a; b < 3; ++b) {
                    double dot = (double)matrix[0, a] * matrix[0, b] + (double)matrix[1, a] * matrix[1, b] + (double)matrix[2, a] * matrix[2, b];
                    if (Math.Abs(dot - (a == b ? 1 : 0)) > tolerance) throw new InvalidOperationException(error);
                }
        }
        RemeshSource ReadSource(out SourceStamp[] captured)
        {
            if (!source) throw new InvalidOperationException("Choose a source GameObject.");
            RequireRigidUnitMetric(source.transform.localToWorldMatrix);
            var renderers = CollectSource();
            long vertices = 0, faces = 0;
            captured = new SourceStamp[renderers.Count];
            for (int i = 0; i < renderers.Count; ++i) {
                var renderer = renderers[i]; var filter = renderer.GetComponent<MeshFilter>(); var mesh = filter ? filter.sharedMesh : null;
                if (!mesh || !mesh.isReadable) throw new InvalidOperationException("Every static renderer requires a readable MeshFilter mesh. Import settings were not changed.");
                vertices += mesh.vertexCount;
                if (mesh.subMeshCount > 1024) throw new InvalidOperationException("Source exceeds 1,024 submeshes per mesh.");
                for (int sub = 0; sub < mesh.subMeshCount; ++sub) {
                    if (mesh.GetTopology(sub) != MeshTopology.Triangles || mesh.GetIndexCount(sub) % 3 != 0)
                        throw new InvalidOperationException("Only complete triangle topology is supported; no submesh was silently omitted.");
                    faces += mesh.GetIndexCount(sub) / 3;
                }
                if (vertices > MaximumCaptureVertices || faces > MaximumCaptureFaces)
                    throw new InvalidOperationException("Source exceeds the preview limit of 1,500,000 vertices or 500,000 triangles.");
                captured[i] = new SourceStamp(renderer, mesh);
            }
            var donor = RemeshSource.Capture(Matrix4x4.identity, renderers, geometryOnly: true, captureRoot: source.transform);
            if (donor.indices.Length / 3 != faces || donor.positions.Length != vertices || donor.structureOwners.Length != renderers.Count || donor.warnings.Length != 0)
                throw new InvalidOperationException("Capture did not retain every requested source donor unchanged. " + string.Join("; ", donor.warnings));
            return donor;
        }

        void BeginCapture()
        {
            if (!geometryOnlyEnabled || Busy) return;
            Invalidate("Capturing bounded static geometry on the main thread.");
            try {
                var donor = ReadSource(out var captured);
                var frozen = D.Capture(donor.ToStructureProxyInput(), CurrentPolicy());
                sourceMesh = CreateMesh(donor.positions, donor.indices, "SOURCE frozen donor (diagnostic only)");
                sourceItems = Items(sourceMesh); request = frozen; stamps = captured; capturedRoot = source;
                capturedHierarchy = includeHierarchy; capturedReceivers = enableWindowReceivers;
                capturedApertures = maximumReceiverApertures; capturedTarget = preferredTriangles; capturedRootMatrix = source.transform.localToWorldMatrix;
                EnsureViewport(); viewport.Frame(sourceMesh.bounds); view = 0;
                status = "Captured " + frozen.SourceTriangles + " donor triangles. Generate explicitly; no scene objects or assets changed.";
            }
            catch (Exception error) { Invalidate(error.Message); }
        }

        bool CheckCurrentSource()
        {
            try {
                if (request == null || !QuickSourceCurrent()) throw new InvalidOperationException("Source selection or policy changed.");
                // Full immutable recapture at transaction boundaries, never per repaint.
                var donor = ReadSource(out _); var fresh = D.Capture(donor.ToStructureProxyInput(), CurrentPolicy());
                if (fresh.SourceFingerprint != request.SourceFingerprint) throw new InvalidOperationException("Source geometry or provenance changed since capture.");
                return true;
            }
            catch (Exception error) { Invalidate(error.Message + " Stale output discarded; capture again."); return false; }
        }

        void BeginGeneration()
        {
            if (!geometryOnlyEnabled || Busy || request == null || !CheckCurrentSource()) return;
            ClearGenerated();
            var frozen = request; // Only immutable detached managed data crosses the worker boundary.
            if (generationWork.Start(token => D.Generate(frozen, token), MaximumSeconds * 1000))
                status = "Generating with bounded managed work and a 120 second timeout. Cancel is available; no partial output is displayed.";
        }
        void PollGeneration()
        {
            if (generationWork == null || !generationWork.TryTake(out var value, out var error)) return;
            if (error != null) { ClearGenerated(); status = error; Repaint(); return; }
            if (request == null || value == null || !value.AppliesTo(request) || !CheckCurrentSource()) return;
            try {
                if (value.MayPublish || value.BakeAvailable) throw new InvalidOperationException("Unexpected publication/bake authority. Preview refused.");
                var positions = value.CopyPositions();
                baseMesh = CreateMesh(positions, value.CopyBaseIndices(), "BASE retained / reduced geometry (diagnostic only)");
                generatedMesh = CreateMesh(positions, value.CopyGeneratedIndices(), "RECEIVER unbaked geometry (diagnostic only)");
                baseItems = Items(baseMesh); generatedItems = Items(generatedMesh); result = value;
                warnings = string.Join("\n", value.Warnings);
                status = "SOURCE " + value.SourceTriangles + " / BASE " + value.BaseTriangles + " / RECEIVER OUTPUT " + value.GeneratedTriangles + " triangles. " +
                    value.ChangedDomains + " changed domains, " + value.ReceiverDomains + " receiver domains, " + value.FilledApertures + " filled apertures, " +
                    value.BakeOnlyOwners + " bake-only owners retained in frozen donor. Work " + value.WorkUsed + ". " +
                    (value.HasChanges ? "Geometry changed; inspect all views." : "No geometry change.");
                view = enableWindowReceivers ? 2 : 1;
            }
            catch (Exception failure) { ClearGenerated(); status = failure.Message; }
            Repaint();
        }

        void DrawComparison()
        {
            using (new EditorGUILayout.HorizontalScope()) {
                view = GUILayout.Toolbar(view, ViewNames);
                wireframe = GUILayout.Toggle(wireframe, "Wire", "Button", GUILayout.Width(55));
                wireOnly = GUILayout.Toggle(wireOnly, "Wire only", "Button", GUILayout.Width(75));
                if (GUILayout.Button("Frame source", GUILayout.Width(100)) && sourceMesh) { EnsureViewport(); viewport.Frame(sourceMesh.bounds); }
            }
            if (view != 0 && result == null) EditorGUILayout.HelpBox("No generated result for this view. SOURCE is not substituted.", MessageType.Info);
            EditorGUILayout.LabelField("Shared camera, root-local coordinates, neutral geometry shading. Drag to orbit; scroll to zoom.", EditorStyles.miniLabel);
            EditorGUILayout.LabelField("BASE simplifies conservatively; RECEIVER may fill openings. Recalculated normals can differ. No faithful bake available.", EditorStyles.miniLabel);
            var rect = GUILayoutUtility.GetRect(100, 100, GUILayout.ExpandHeight(true), GUILayout.MinHeight(180));
            if (!sourceMesh) { EditorGUI.DrawRect(rect, new Color(.16f,.19f,.24f)); return; }
            var items = view == 0 ? sourceItems : result == null ? Array.Empty<MeshViewport3D.Item>() : view == 1 ? baseItems : generatedItems;
            for (int i = 0; i < items.Length; ++i) items[i].WireOnly = wireOnly;
            EnsureViewport(); viewport.Wireframe = wireframe; viewport.Draw(rect, items, null);
        }
        static MeshViewport3D.Item[] Items(Mesh mesh) => new[] { new MeshViewport3D.Item(mesh, Matrix4x4.identity) };
        void EnsureViewport() { if (viewport == null) viewport = new MeshViewport3D { RequestRepaint = Repaint, ShowGrid = false, ShowAxes = true }; }
        static Mesh CreateMesh(Vector3[] points, int[] indices, string title)
        {
            Mesh mesh = null;
            try {
                mesh = new Mesh { name = title, hideFlags = HideFlags.HideAndDontSave, indexFormat = points.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
                mesh.vertices = points; mesh.triangles = indices; mesh.RecalculateBounds(); mesh.RecalculateNormals(); return mesh;
            }
            catch { if (mesh) Object.DestroyImmediate(mesh); throw; }
        }
        void ClearGenerated()
        {
            result = null; warnings = ""; view = 0;
            if (baseMesh) { viewport?.InvalidateMesh(baseMesh); Object.DestroyImmediate(baseMesh); } baseMesh = null;
            if (generatedMesh) { viewport?.InvalidateMesh(generatedMesh); Object.DestroyImmediate(generatedMesh); } generatedMesh = null;
            baseItems = Array.Empty<MeshViewport3D.Item>(); generatedItems = Array.Empty<MeshViewport3D.Item>();
        }
        void Invalidate(string message)
        {
            generationWork?.Cancel(); ClearGenerated();
            viewport?.Dispose(); viewport = null;
            if (sourceMesh) Object.DestroyImmediate(sourceMesh); sourceMesh = null;
            sourceItems = Array.Empty<MeshViewport3D.Item>(); request = null; capturedRoot = null; stamps = Array.Empty<SourceStamp>();
            status = message; Repaint();
        }
    }
}




