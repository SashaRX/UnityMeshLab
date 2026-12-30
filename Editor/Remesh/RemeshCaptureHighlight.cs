using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// Scene-view paint of what the remesh stage will capture under the source root,
    /// built from a geometry-only capture (no material or texture reads): kept parts
    /// green, parts the size filter drops orange, rods the section filter drops red,
    /// renderers the capture skips (LOD1+, collision, disabled) grey. Drawn over the
    /// scene with a depth offset so the paint wins the z-fight against the originals.
    /// The model is read a few meshes an editor tick and measured on a worker, once: another limit
    /// of the filter only holds the measures against it and colours the same mesh again.
    /// </summary>
    internal sealed class RemeshCaptureHighlight : IDisposable
    {
        static readonly Color Kept = new Color(0.25f, 0.85f, 0.35f);
        static readonly Color Small = new Color(1f, 0.6f, 0.1f);
        static readonly Color Rod = new Color(0.95f, 0.2f, 0.2f);
        static readonly Color Excluded = new Color(0.4f, 0.4f, 0.4f);

        // The part filter's settings, as they stood when the paint was asked for.
        readonly struct Limits
        {
            internal readonly float minSize, minRodVoxels;
            internal readonly int resolution;
            internal Limits(RemeshSettings s)
            {
                minSize = s.minPartSize; minRodVoxels = s.minRodVoxels;
                resolution = s.sourceShape == RemeshShape.Hull ? s.hullResolution : s.voxelResolution;
            }
        }

        // What one read of the model found: the state it stood in, and the join of what was read, for a worker.
        sealed class Scan
        {
            internal Hash128 state;
            internal Func<CancellationToken, Geometry> join;
        }

        // The model as it was read, in the root's space: what no limit of the filter changes.
        sealed class Geometry
        {
            internal List<(Mesh mesh, Matrix4x4 matrix)> excluded;
            // The parts of the weld, or of each mesh with Keep hierarchy, in the order of the vertices.
            internal readonly List<RemeshSource.Parts> pieces = new List<RemeshSource.Parts>();
            internal bool weld;
            internal int vertexCount;
            // Held until the mesh is made of them.
            internal Vector3[] vertices;
            internal int[] indices;
            internal string error;
        }

        sealed class Painting
        {
            internal Geometry geometry;
            internal Color32[] colors;
            internal readonly long[] faces = new long[3];   // by PartKept, PartSmall, PartRod
            internal int skippedNodes;
        }

        readonly PreviewWork<Geometry> measuring = new PreviewWork<Geometry>("[Remesh] Left-out parts");
        readonly PreviewWork<Painting> painting = new PreviewWork<Painting>("[Remesh] Left-out parts");
        readonly UiPreviewScheduler.Work ticks;
        IEnumerator<bool> steps;
        Scan scan;
        bool lookAgain;
        GameObject sourceRoot;
        string captureKey;
        bool lod0Only, keepHierarchy;
        Limits limits;
        // The state the model was last read in, whether or not it is measured yet.
        Hash128? readState;
        // The geometry last measured, and the one the mesh is made of.
        Geometry geometry, shown;
        Mesh painted;
        Material paint, grey;

        /// <summary>Called when the paint, its summary or its error changed.</summary>
        public Action Changed { get; set; }
        /// <summary>What the paint was last asked for; kept with an error, which stands until the source or a setting changes.</summary>
        public string Key { get; private set; }
        /// <summary>The paint in words; empty until there is one. An older one stands until the next is there, as the paint does.</summary>
        public string Summary { get; private set; } = "";
        public string Error { get; private set; }
        /// <summary>Whether the model is being looked over, read, measured or painted.</summary>
        internal bool IsReading => lookAgain || steps != null || measuring.IsPending || painting.IsPending;
        internal Mesh PreviewMesh => painted;

        public RemeshCaptureHighlight() { ticks = new UiPreviewScheduler.Work(ReadSome); }

        public static string KeyFor(GameObject root, RemeshSettings s) =>
            $"{CaptureKeyFor(root, s)}|{s.sourceShape}|{s.voxelResolution}|{s.hullResolution}|{s.minPartSize:R}|{s.minRodVoxels:R}";

        static string CaptureKeyFor(GameObject root, RemeshSettings s) => $"{(root ? root.SessionId() : 0)}|{s.lod0Only}|{s.keepHierarchy}";

        /// <summary>Asks for the paint of root under the given settings, and answers at once: cheap to call while drawing.</summary>
        public void Request(GameObject root, RemeshSettings settings)
        {
            if (!root || Key == KeyFor(root, settings)) return;
            if (Take(root, settings)) ticks.Schedule();
            else if (geometry != null) QueuePainting();
        }

        /// <summary>Builds the paint for root under the given settings in this call (main thread): it holds the editor on a large model.</summary>
        public void Build(GameObject root, RemeshSettings settings)
        {
            Clear();
            if (!root) return;
            Take(root, settings);
            try {
                var found = new Scan();
                using (var all = Steps(found).GetEnumerator())
                    while (all.MoveNext()) { /* every step at once */ }
                geometry = found.join(CancellationToken.None);
                if (geometry.error != null) Fail(geometry.error); else Show(Paint(geometry, limits, CancellationToken.None));
            }
            catch (Exception e) { Fail(e.Message); }
        }

        /// <summary>The hierarchy changed, here or anywhere in the scenes: the model is looked over, and read again only
        /// where it is no longer the one that was read.</summary>
        public void LookAgain()
        {
            if (Key == null) return;
            if (Error != null) { Key = null; return; }   // the next request tries it again
            lookAgain = true;
            ticks.Schedule();
        }

        // Whether the model has to be read: other limits alone leave what was read as it is.
        bool Take(GameObject root, RemeshSettings settings)
        {
            string wanted = CaptureKeyFor(root, settings);
            bool read = wanted != captureKey;
            if (read) Clear();
            Key = KeyFor(root, settings);
            limits = new Limits(settings);
            captureKey = wanted; sourceRoot = root;
            lod0Only = settings.lod0Only; keepHierarchy = settings.keepHierarchy;
            lookAgain |= read;
            return read;
        }

        UiPreviewScheduler.Result ReadSome(long until)
        {
            // An import under way has only a part of the meshes.
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return UiPreviewScheduler.Result.Wait;
            if (!sourceRoot) { Clear(); Changed?.Invoke(); return UiPreviewScheduler.Result.Done; }
            try {
                if (steps == null) {
                    if (!lookAgain) return UiPreviewScheduler.Result.Done;
                    lookAgain = false;
                    scan = new Scan();
                    steps = Steps(scan).GetEnumerator();
                }
                bool more;
                do more = steps.MoveNext(); while (more && Stopwatch.GetTimestamp() < until);
                if (more) return UiPreviewScheduler.Result.Continue;
            }
            catch (Exception e) { Fail(e.Message); return UiPreviewScheduler.Result.Done; }
            var read = scan;
            StopSteps();
            if (read.join != null) measuring.Enqueue(() => read.join, Arrive);
            return lookAgain ? UiPreviewScheduler.Result.Continue : UiPreviewScheduler.Result.Done;
        }

        // Which renderers are taken and which are not, and, unless all stand as they were last read, their points and faces.
        IEnumerable<bool> Steps(Scan found)
        {
            var root = sourceRoot;
            var included = new List<Renderer>();
            foreach (bool step in RemeshSource.CollectRendererSteps(root, lod0Only, included)) yield return step;
            var taken = new HashSet<Renderer>(included);
            var excluded = new List<(Mesh, Matrix4x4)>();
            var placements = new Dictionary<Transform, Matrix4x4?>();
            var files = new Dictionary<Mesh, string>();
            foreach (var renderer in root.GetComponentsInChildren<Renderer>()) {
                var mesh = renderer ? RemeshSource.MeshOf(renderer) : null;
                if (mesh) {
                    var placement = PreviewSpace.LocalToRoot(renderer.transform, root.transform, placements);
                    bool takes = taken.Contains(renderer);
                    if (!takes) excluded.Add((mesh, placement));
                    AppendState(ref found.state, renderer, mesh, placement, takes, files);
                }
                yield return true;
            }
            if (readState == found.state) yield break;
            var pieces = new List<(Func<CancellationToken, RemeshSource> join, Matrix4x4 toRoot)>();
            using (var reads = new RemeshSource.SharedReads()) {
                if (keepHierarchy)
                    foreach (var renderer in included) {
                        if (!renderer) continue;
                        // A mesh with nothing to read is one the run names as left out.
                        var join = RemeshSource.GeometryReading(new[] { renderer }, renderer.transform, false, reads, out var one);
                        foreach (bool step in one) yield return step;
                        if (renderer) pieces.Add((join, PreviewSpace.LocalToRoot(renderer.transform, root.transform, placements)));
                    }
                else if (included.Count > 0) {
                    // A model with nothing to read stops the run: the paint says so before it.
                    var join = RemeshSource.GeometryReading(included, root.transform, true, reads, out var whole);
                    foreach (bool step in whole) yield return step;
                    pieces.Add((join, Matrix4x4.identity));
                }
            }
            readState = found.state;
            bool weld = !keepHierarchy;
            found.join = token => Join(pieces, excluded, weld, token);
        }

        static void AppendState(ref Hash128 state, Renderer renderer, Mesh mesh, Matrix4x4 placement, bool takes, Dictionary<Mesh, string> files)
        {
            state.Append(renderer.SessionId());
            state.Append(takes ? 1 : 0);
            state.Append(ref placement);
            RemeshPipeline.AppendPreparationMesh(ref state, mesh);
            if (takes && renderer is SkinnedMeshRenderer skin) RemeshPipeline.AppendPreparationPose(ref state, skin);
            // A file imported again can move a mesh's points and leave its counts and bounds as they were.
            if (!files.TryGetValue(mesh, out string file)) {
                string path = AssetDatabase.GetAssetPath(mesh);
                files[mesh] = file = string.IsNullOrEmpty(path) ? "" : AssetDatabase.GetAssetDependencyHash(path).ToString();
            }
            state.Append(file);
        }

        static Geometry Join(List<(Func<CancellationToken, RemeshSource> join, Matrix4x4 toRoot)> pieces,
            List<(Mesh, Matrix4x4)> excluded, bool weld, CancellationToken token)
        {
            var result = new Geometry { excluded = excluded, weld = weld };
            try {
                var vertices = new List<Vector3>(); var indices = new List<int>();
                foreach (var (join, toRoot) in pieces) {
                    token.ThrowIfCancellationRequested();
                    var source = join(token);
                    var parts = source?.MeasureParts(token);
                    if (parts == null) continue;
                    int first = vertices.Count;
                    foreach (var p in source.positions) vertices.Add(toRoot.MultiplyPoint3x4(p));
                    foreach (int index in source.indices) indices.Add(first + index);
                    result.pieces.Add(parts);
                }
                result.vertices = vertices.ToArray(); result.indices = indices.ToArray();
                result.vertexCount = result.vertices.Length;
            }
            catch (Exception e) when (!(e is OperationCanceledException)) { result.error = e.Message; }
            return result;
        }

        void Arrive(Geometry measured)
        {
            if (measured.error != null) { Fail(measured.error); return; }
            geometry = measured;
            QueuePainting();
        }

        void QueuePainting()
        {
            var of = geometry; var under = limits;
            painting.Enqueue(() => token => Paint(of, under, token), Show);
        }

        static Painting Paint(Geometry of, Limits under, CancellationToken token)
        {
            var result = new Painting { geometry = of, colors = new Color32[of.vertexCount] };
            var palette = new Color32[] { Kept, Small, Rod };
            int vertex = 0;
            foreach (var parts in of.pieces) {
                token.ThrowIfCancellationRequested();
                var verdicts = parts.Verdicts(under.minSize, under.minRodVoxels, under.resolution);
                bool keepsAny = false;
                for (int part = 0; part < verdicts.Length; ++part) keepsAny |= verdicts[part] == RemeshSource.PartKept && parts.faces[part] > 0;
                if (!keepsAny) {
                    // The pipeline refuses a filter that would empty the weld: everything stays. A node whose every
                    // part fails the filter it skips.
                    if (of.weld) Array.Clear(verdicts, 0, verdicts.Length); else ++result.skippedNodes;
                }
                for (int part = 0; part < verdicts.Length; ++part) result.faces[verdicts[part]] += parts.faces[part];
                foreach (int part in parts.ofVertex) result.colors[vertex++] = palette[verdicts[part]];
            }
            return result;
        }

        void Show(Painting result)
        {
            if (shown != result.geometry) {
                DropMesh();
                shown = result.geometry;
                if (shown.vertexCount > 0) {
                    painted = new Mesh { name = "RemeshCaptureHighlight", hideFlags = HideFlags.HideAndDontSave,
                        indexFormat = shown.vertexCount > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
                    painted.SetVertices(shown.vertices); painted.SetColors(result.colors);
                    painted.SetIndices(shown.indices, MeshTopology.Triangles, 0, false);
                    painted.RecalculateNormals(); painted.RecalculateBounds();
                }
                shown.vertices = null; shown.indices = null;
            }
            else if (painted) painted.SetColors(result.colors);
            Summary = $"{UiNumber.Count(result.faces[RemeshSource.PartKept])} triangles kept, {UiNumber.Count(result.faces[RemeshSource.PartSmall])} in small parts, " +
                $"{UiNumber.Count(result.faces[RemeshSource.PartRod])} in thin parts; " + RemeshPipeline.Count(shown.excluded.Count, "object") + " ignored" +
                (result.skippedNodes > 0 ? "; " + RemeshPipeline.Count(result.skippedNodes, "whole mesh", "whole meshes") + " left out" : "") + ".";
            Changed?.Invoke();
        }

        // The error keeps the key it belongs to: dropped with it, the next draw would read the whole model again, without end.
        void Fail(string message)
        {
            string key = Key;
            Clear();
            Key = key; Error = message;
            Changed?.Invoke();
        }

        /// <summary>Draws the paint in the current Scene view (Repaint event only).</summary>
        public void Draw()
        {
            if (Event.current.type != EventType.Repaint) return;
            if (!EnsureMaterials()) return;
            var toWorld = sourceRoot ? sourceRoot.transform.localToWorldMatrix : Matrix4x4.identity;
            if (painted) { paint.SetPass(0); Graphics.DrawMeshNow(painted, toWorld); }
            if (shown == null || shown.excluded.Count == 0) return;
            grey.SetPass(0);
            foreach (var (mesh, matrix) in shown.excluded) {
                if (!mesh) continue;
                for (int sub = 0; sub < mesh.subMeshCount; ++sub)
                    if (MeshFaces.Is(mesh.GetTopology(sub))) Graphics.DrawMeshNow(mesh, toWorld * matrix, sub);
            }
        }

        // Capture and isolated preview share the same root-local coordinates.
        internal bool FillPreview(List<MeshViewport3D.Item> items)
        {
            if (!painted || !EnsureMaterials()) return false;
            items.Add(new MeshViewport3D.Item(painted, Matrix4x4.identity, new[] { paint }));
            return true;
        }

        bool EnsureMaterials()
        {
            if (paint && grey) return true;
            var shader = Shader.Find("Hidden/MeshLab/RemeshPreview");
            if (!shader) return false;
            paint = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            paint.SetFloat("_UseVertexColor", 1); paint.SetFloat("_Lit", 1); paint.SetFloat("_DepthOffset", -1);
            grey = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            grey.SetColor("_Color", Excluded); grey.SetFloat("_Lit", 1); grey.SetFloat("_DepthOffset", -1);
            return true;
        }

        void StopSteps()
        {
            steps?.Dispose();
            steps = null; scan = null;
        }

        void DropMesh()
        {
            if (painted) Object.DestroyImmediate(painted);
            painted = null; shown = null;
        }

        public void Clear()
        {
            ticks.Cancel();
            StopSteps();
            measuring.Cancel(); painting.Cancel();
            DropMesh();
            geometry = null; readState = null; lookAgain = false;
            sourceRoot = null; captureKey = null;
            Summary = ""; Key = null; Error = null;
        }

        public void Dispose()
        {
            Clear();
            if (paint) Object.DestroyImmediate(paint);
            if (grey) Object.DestroyImmediate(grey);
            paint = grey = null;
        }
    }
}
