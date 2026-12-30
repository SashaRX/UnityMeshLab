using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    /// <summary>Shared, read-only element picking and hole navigation for every tool stage.</summary>
    internal sealed class MeshTopologyPreview : IDisposable
    {
        internal enum Element { Off, Polygon, Edge, Border, Vertex }
        internal Element Mode;
        internal bool ShowHoles;
        internal Action Repaint;
        internal struct Hit
        {
            internal Mesh mesh;
            internal int index, item;
            internal Matrix4x4 matrix;
            internal bool Matches(MeshViewport3D.Item candidate, int slot) =>
                mesh && mesh == candidate.mesh && item == slot && matrix == candidate.matrix;
        }
        sealed class Cache : IDisposable
        {
            internal ViewportTopology data;
            internal Mesh boundaries, defects;
            internal Mesh vertices;
            internal bool pointsRequested;
            internal readonly PreviewWork<PreviewPoints.Data> pointsWork = new PreviewWork<PreviewPoints.Data>("[3D] Vertex preview");
            internal readonly PreviewWork<ViewportTopology> work = new PreviewWork<ViewportTopology>("[3D] Hole search");
            public void Dispose()
            {
                work.Dispose();
                pointsWork.Dispose();
                // A level holds thousands of sources: the meshes go a few a tick.
                UiDestroyLater.Destroy(boundaries);
                UiDestroyLater.Destroy(defects);
                UiDestroyLater.Destroy(vertices);
            }
        }
        readonly Dictionary<Mesh, Cache> caches = new Dictionary<Mesh, Cache>();

        // Where a shown object's vertices stand in the view, each worked out when it is first asked for: the ends of an edge
        // are shared by its neighbours, and moves of the pointer come many to one move of the camera.
        sealed class ScreenPlaces
        {
            internal readonly ViewportTopology data;
            internal readonly MeshViewport3D.Projector projector;
            readonly Vector2[] places;
            readonly bool[] asked, inFront;

            internal ScreenPlaces(ViewportTopology data, in MeshViewport3D.Projector projector)
            {
                this.data = data; this.projector = projector;
                int count = data.positions.Length;
                places = new Vector2[count]; asked = new bool[count]; inFront = new bool[count];
            }

            internal bool TryGet(int vertex, out Vector2 place)
            {
                if (!asked[vertex]) {
                    asked[vertex] = true;
                    inFront[vertex] = projector.TryProject(data.positions[vertex], out places[vertex], out _);
                }
                place = places[vertex];
                return inFront[vertex];
            }
        }
        readonly Dictionary<int, ScreenPlaces> screenPlaces = new Dictionary<int, ScreenPlaces>();   // by the item's place in the list

        /// <summary>How far from the pointer an edge or a vertex is picked, in pixels.</summary>
        internal const float PickReach = 10f;
        Hit hover, selected;
        Mesh hoverFace, selectedFace;
        string search = "";
        int selectedRim = -1;
        // The Holes list, a label for all of the boundaries and one for each shown, with what each stands for and what the
        // list was made of. The labels are not made again while that stands: open leaf cards are a boundary each, tens of
        // thousands of them on one model, and the row is drawn on every event.
        readonly List<(Mesh mesh, int item, int rim)> shownRims = new List<(Mesh, int, int)>();
        readonly List<(Mesh mesh, ViewportTopology data)> rimSources = new List<(Mesh, ViewportTopology)>();
        string rimSearch;
        GUIContent[] rimLabels = Array.Empty<GUIContent>();
        int rimDefects;
        internal MeshTopologyPreview() { VertexChannels.Changed += InvalidateMesh; VertexChannels.ManyChanged += InvalidateMeshes; }
        internal bool Active => Mode != Element.Off || ShowHoles;

        readonly UiToolbarRows rows = new UiToolbarRows();

        /// <summary>What to point at, and how the surface is seen through; <paramref name="width"/> is the canvas's (0: one row).</summary>
        internal void Toolbar(IReadOnlyList<MeshViewport3D.Item> items, MeshViewport3D viewport, float width = 0f)
        {
            rows.Begin(width);
            GUILayout.Label(new GUIContent("Pick", "Inspect geometry without changing the mesh. Border means a geometry boundary; UV seams are separate."), EditorStyles.miniLabel, GUILayout.Width(25));
            var next = (Element)EditorGUILayout.EnumPopup(Mode, EditorStyles.toolbarPopup, GUILayout.Width(85));
            UiLandmarks.MarkLast("Pick", "Choose polygons, edges or vertices to point at in the canvas: what is under the pointer is lit and its numbers are told.");
            if (next != Mode) { Mode = next; hover = selected = default; }
            rows.Next();
            ShowHoles = UiToolbar.Toggle(ShowHoles, "Holes", "Outline the holes: open borders of the surface. UV seams are not counted.", 48f);
            viewport.XRay = UiToolbar.Toggle(viewport.XRay, "X-ray", "Show highlighted polygons, edges and vertices through the model.", 48f);
            rows.Next();
            GUILayout.Label(new GUIContent("Opacity", "Make the surface see-through, to look at what is inside or behind."), EditorStyles.miniLabel, GUILayout.Width(44));
            UiLandmarks.MarkLast("Opacity", "Make the surface see-through, to look at what is inside or behind.", 74f);
            viewport.SurfaceOpacity = GUILayout.HorizontalSlider(viewport.SurfaceOpacity, .05f, 1f, GUILayout.Width(70));
            rows.Next();
            if (UiToolbar.Button("Solid", "Make the surface opaque again.", 40f)) viewport.SurfaceOpacity = 1;
            if (UiToolbar.Button("Clear", "Let go of what is picked.", 40f)) { selected = hover = default; selectedRim = -1; }
            if (rows.End()) Repaint?.Invoke();
            Prepare(items);
            if (ShowHoles) HoleToolbar(items, viewport);
        }

        internal ViewportTopology Data(Mesh mesh) => mesh && caches.TryGetValue(mesh, out var cache) ? cache.data : null;

        internal void Prepare(IReadOnlyList<MeshViewport3D.Item> items)
        {
            var active = new HashSet<Mesh>(items.Where(i => i.mesh).Select(i => i.mesh));
            foreach (var mesh in caches.Keys.Where(m => !m || !active.Contains(m)).ToArray()) InvalidateMesh(mesh);
            if (selected.mesh && !MatchesCurrentItem(selected,items)) selected = default;
            if (hover.mesh && !MatchesCurrentItem(hover,items)) hover = default;
            if (!Active) { screenPlaces.Clear(); return; }
            foreach (var item in items) {
                var mesh = item.mesh;
                if (!mesh || caches.ContainsKey(mesh)) continue;
                var cache = new Cache(); caches.Add(mesh, cache);
                cache.work.Enqueue(() => {
                    var readable=MeshAccess.Readable(mesh,out bool owned,preserveVertexLayout:true);
                    try {
                        var positions = readable.vertices; var triangles = new List<int>(); var firstHalves = new List<bool>();
                        for (int sub = 0; sub < readable.subMeshCount; ++sub) {
                            var faces = MeshFaces.Triangles(readable, sub);
                            bool quads = readable.GetTopology(sub) == MeshTopology.Quads;
                            triangles.AddRange(faces);
                            for (int f = 0; f < faces.Length / 3; ++f) firstHalves.Add(quads && f % 2 == 0);
                        }
                        var snapshot = triangles.ToArray(); var halves = firstHalves.Contains(true) ? firstHalves.ToArray() : null;
                        return token => ViewportTopology.Build(positions, snapshot, token, halves);
                    }
                    finally {if(owned && readable) Object.DestroyImmediate(readable);}
                }, data => {
                    cache.data = data;
                    cache.boundaries = Lines(data, e => e.uses == 1);
                    cache.defects = Lines(data, e => e.uses > 2 && !e.diagonal);
                    Repaint?.Invoke();
                });
            }
        }

        static Mesh Lines(ViewportTopology data, Predicate<ViewportTopology.Edge> include)
        {
            var indices = new List<int>();
            foreach (var edge in data.edges) if (include(edge)) { indices.Add(edge.a); indices.Add(edge.b); }
            if (indices.Count == 0) return null;
            var mesh = new Mesh { name = "Viewport geometry boundaries", hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
            mesh.vertices = data.positions; mesh.SetIndices(indices, MeshTopology.Lines, 0); return mesh;
        }

        /// <summary>The hole before one of <paramref name="count"/>, round the list's end; the last one while all are shown (-1).</summary>
        internal static int HoleBefore(int hole, int count) => hole <= 0 ? count - 1 : hole - 1;

        /// <summary>The hole after one of <paramref name="count"/>, round the list's end; the first one while all are shown (-1).</summary>
        internal static int HoleAfter(int hole, int count) => (hole + 1) % count;

        /// <summary>The labels of the Holes list, in step with the boundaries they stand for: all of them first, then each one
        /// the search leaves.</summary>
        internal GUIContent[] HoleLabels(IReadOnlyList<MeshViewport3D.Item> items)
        {
            if (HoleLabelsStand(items)) return rimLabels;
            rimSearch = search; rimSources.Clear(); shownRims.Clear(); rimDefects = 0;
            var labels = new List<GUIContent> { null };
            for (int item = 0; item < items.Count; ++item) {
                var mesh = items[item].mesh; var data = Data(mesh);
                rimSources.Add((mesh, data));
                if (data == null) continue;
                rimDefects += data.nonmanifoldEdges;
                string meshName = mesh.name;
                for (int rim = 0; rim < data.rims.Length; ++rim) {
                    var loop = data.rims[rim];
                    string name = $"{meshName} / #{rim} · {loop.edges.Length} edges · {(loop.closed ? "loop" : "open / branched")}";
                    if (search.Length > 0 && name.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    labels.Add(new GUIContent(name)); shownRims.Add((mesh, item, rim));
                }
            }
            labels[0] = new GUIContent($"All {shownRims.Count} boundaries");
            return rimLabels = labels.ToArray();
        }

        bool HoleLabelsStand(IReadOnlyList<MeshViewport3D.Item> items)
        {
            if (rimSearch != search || rimSources.Count != items.Count) return false;
            for (int item = 0; item < items.Count; ++item)
                if (!ReferenceEquals(rimSources[item].mesh, items[item].mesh) || !ReferenceEquals(rimSources[item].data, Data(items[item].mesh))) return false;
            return true;
        }

        void HoleToolbar(IReadOnlyList<MeshViewport3D.Item> items, MeshViewport3D viewport)
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            string nextSearch = GUILayout.TextField(search, EditorStyles.toolbarTextField, GUILayout.Width(110));
            if (nextSearch != search) { search = nextSearch; selectedRim = -1; }
            var labels = HoleLabels(items);
            if (selectedRim >= shownRims.Count) selectedRim = -1;
            if (shownRims.Count > 0) {
                selectedRim = EditorGUILayout.Popup(selectedRim + 1, labels, EditorStyles.toolbarPopup) - 1;
                if (UiToolbar.Button("<", "Choose the hole before this one in the list.", 22f, "Previous hole")) selectedRim = HoleBefore(selectedRim, shownRims.Count);
                if (UiToolbar.Button(">", "Choose the next hole in the list.", 22f, "Next hole")) selectedRim = HoleAfter(selectedRim, shownRims.Count);
                if (UiToolbar.Button("Frame hole", "Bring the chosen hole into view.", 72f,
                        blockedBy: selectedRim < 0 ? "Choose one hole first: in the list at the left, or with the arrows." : null)) {
                    var choice = shownRims[selectedRim];
                    var data = caches[choice.mesh].data;
                    var rim = data.rims[choice.rim];
                    var bounds = new Bounds(items[choice.item].matrix.MultiplyPoint3x4(data.positions[data.edges[rim.edges[0]].a]), Vector3.zero);
                    foreach (int e in rim.edges) { bounds.Encapsulate(items[choice.item].matrix.MultiplyPoint3x4(data.positions[data.edges[e].a])); bounds.Encapsulate(items[choice.item].matrix.MultiplyPoint3x4(data.positions[data.edges[e].b])); }
                    viewport.Frame(bounds);
                }
            }
            else GUILayout.Label(caches.Values.Any(c => c.work.IsPending) ? "Finding holes…" : "No matching boundaries", EditorStyles.miniLabel);
            EditorGUILayout.EndHorizontal();
            if (selectedRim >= 0) {
                var choice = shownRims[selectedRim]; var rim = caches[choice.mesh].data.rims[choice.rim];
                EditorGUILayout.LabelField($"Perimeter {UiNumber.Of(rim.length, "G4")} · {rim.Reason}", EditorStyles.miniLabel);
            }
            if (rimDefects > 0) EditorGUILayout.LabelField($"{rimDefects} non-manifold edges (red). They are separate from hole loops.", EditorStyles.miniLabel);
        }

        internal void Input(MeshViewport3D viewport, Event e, IReadOnlyList<MeshViewport3D.Item> items)
        {
            if (e.type == EventType.MouseLeaveWindow) { hover = default; Repaint?.Invoke(); return; }
            if (!Active || e.alt || e.control || e.shift || (e.type != EventType.MouseMove && e.type != EventType.MouseDown)) return;
            if (!viewport.LastRect.Contains(e.mousePosition)) { hover = default; return; }
            hover = Pick(viewport, e.mousePosition, items);
            if (e.type == EventType.MouseDown && e.button == 0) {
                selected = hover;
                if (ShowHoles && Mode == Element.Off && hover.mesh) selectedRim = shownRims.FindIndex(r => r.mesh == hover.mesh && r.item == hover.item && r.rim == hover.index);
                e.Use();
            }
            Repaint?.Invoke();
        }

        Hit Pick(MeshViewport3D viewport, Vector2 pointer, IReadOnlyList<MeshViewport3D.Item> items)
        {
            if (!viewport.TryScreenRay(pointer, out var origin, out var direction)) return default;
            Hit hit = default; float best = PickReach * PickReach, nearest = float.MaxValue;
            for (int itemIndex = 0; itemIndex < items.Count; ++itemIndex) {
                var item = items[itemIndex];
                if (!item.mesh || !caches.TryGetValue(item.mesh, out var cache) || cache.data?.bvh == null) continue;
                var inverse = item.matrix.inverse;
                var localOrigin = inverse.MultiplyPoint3x4(origin); var localDirection = inverse.MultiplyVector(direction).normalized;
                var ray = cache.data.bvh.Raycast(localOrigin, localDirection, float.MaxValue);
                if (ray.triangleIndex >= 0) {
                    float distance = Vector3.Distance(origin, item.matrix.MultiplyPoint3x4(localOrigin + localDirection * ray.t));
                    if (distance < nearest) { nearest = distance; if (Mode == Element.Polygon) hit = new Hit { mesh = item.mesh, index = cache.data.FaceOf(ray.triangleIndex), item = itemIndex, matrix = item.matrix }; }
                }
            }
            if (Mode == Element.Polygon) return hit;
            var view = viewport.WorldProjector();
            for (int itemIndex = 0; itemIndex < items.Count; ++itemIndex) {
                var item = items[itemIndex];
                if (!item.mesh || !caches.TryGetValue(item.mesh, out var cache) || cache.data == null) continue;
                var data = cache.data;
                var projector = view.Of(item.matrix);
                // A pixel more than the reach, for the rounding of the outline.
                if (!projector.MayReach(data.bounds, pointer, PickReach + 1)) continue;
                var places = PlacesOf(itemIndex, data, projector);
                if (Mode == Element.Vertex) {
                    foreach (int vertex in data.vertexRepresentatives) {
                        if (!places.TryGet(vertex, out var screen)) continue;
                        float score = (screen - pointer).sqrMagnitude;
                        if (score < best && Visible(item.matrix.MultiplyPoint3x4(data.positions[vertex]))) { best = score; hit = new Hit { mesh = item.mesh, index = vertex, item = itemIndex, matrix = item.matrix }; }
                    }
                }
                else {
                    for (int i = 0; i < data.edges.Length; ++i) {
                        var edge = data.edges[i];
                        if (edge.diagonal || (Mode == Element.Border || Mode == Element.Off) && edge.uses != 1) continue;
                        if (!places.TryGet(edge.a, out var sa) || !places.TryGet(edge.b, out var sb)) continue;
                        var ab = sb - sa; float t = Mathf.Clamp01(Vector2.Dot(pointer - sa, ab) / Mathf.Max(ab.sqrMagnitude, 1e-12f));
                        float score = (sa + ab * t - pointer).sqrMagnitude;
                        if (score >= best) continue;
                        var a = item.matrix.MultiplyPoint3x4(data.positions[edge.a]); var b = item.matrix.MultiplyPoint3x4(data.positions[edge.b]);
                        if (!Visible(Vector3.Lerp(a,b,t))) continue;
                        int index = i;
                        if (Mode == Element.Off) index = data.edgeToRim[i];
                        best = score; hit = new Hit { mesh = item.mesh, index = index, item = itemIndex, matrix = item.matrix };
                    }
                }
            }
            bool Visible(Vector3 world) => viewport.XRay || Vector3.Distance(origin, world) <= nearest + Mathf.Max(.001f, nearest * .005f);
            return hit;
        }

        ScreenPlaces PlacesOf(int item, ViewportTopology data, in MeshViewport3D.Projector projector)
        {
            if (!screenPlaces.TryGetValue(item, out var places) || !ReferenceEquals(places.data, data) || !places.projector.Same(projector))
                screenPlaces[item] = places = new ScreenPlaces(data, projector);
            return places;
        }

        internal void Draw(MeshViewport3D viewport, IReadOnlyList<MeshViewport3D.Item> items)
        {
            if (!Active) return;
            for (int itemIndex = 0; itemIndex < items.Count; ++itemIndex) {
                var item = items[itemIndex];
                if (!item.mesh || !caches.TryGetValue(item.mesh, out var cache) || cache.data == null) continue;
                if (Mode == Element.Border && !ShowHoles) viewport.DrawLineMesh(cache.boundaries, item.matrix, ViewportHighlight.Border, ViewportHighlight.EdgeWidth);
                if (Mode == Element.Edge) viewport.DrawWire(item.mesh, item.matrix, viewport.WireColor);
                if (Mode == Element.Vertex) {
                    PreparePoints(cache);
                    viewport.DrawPointMesh(cache.vertices, item.matrix, ViewportHighlight.Border, 3f);
                }
                if (ShowHoles) {
                    viewport.DrawLineMesh(cache.boundaries, item.matrix, ViewportHighlight.Hole, ViewportHighlight.EdgeWidth);
                    viewport.DrawLineMesh(cache.defects, item.matrix, ViewportHighlight.Refused, ViewportHighlight.EdgeWidth);
                    if (selectedRim >= 0 && selectedRim < shownRims.Count && shownRims[selectedRim].mesh == item.mesh && shownRims[selectedRim].item == itemIndex)
                        DrawRim(viewport, item.matrix, cache.data, shownRims[selectedRim].rim, ViewportHighlight.Selected);
                }
                DrawHit(viewport, item, itemIndex, cache.data, selected, ViewportHighlight.Selected, ref selectedFace);
                if (hover.mesh != selected.mesh || hover.index != selected.index || hover.item != selected.item || hover.matrix != selected.matrix)
                    DrawHit(viewport, item, itemIndex, cache.data, hover, ViewportHighlight.Hover, ref hoverFace);
            }
        }

        void PreparePoints(Cache cache)
        {
            if (cache.pointsRequested) return;
            cache.pointsRequested = true;
            cache.pointsWork.Enqueue(() => {
                var positions = cache.data.positions; var representatives = cache.data.vertexRepresentatives;
                return token => {
                    var points = new Vector3[representatives.Length];
                    for (int i = 0; i < points.Length; ++i) points[i] = positions[representatives[i]];
                    return PreviewPoints.Build(points, token);
                };
            }, data => { cache.vertices = data.Upload(); Repaint?.Invoke(); });
        }

        static bool MatchesCurrentItem(Hit hit, IReadOnlyList<MeshViewport3D.Item> items) =>
            hit.item >= 0 && hit.item < items.Count && hit.Matches(items[hit.item],hit.item);

        void DrawHit(MeshViewport3D viewport, MeshViewport3D.Item item, int itemIndex, ViewportTopology data, Hit hit, Color color, ref Mesh face)
        {
            if (!hit.Matches(item,itemIndex)) return;
            if (Mode == Element.Vertex) viewport.DrawPoints(new[] { data.positions[hit.index] }, item.matrix, color, ViewportHighlight.VertexSize);
            else if (Mode == Element.Polygon) {
                var p = data.FaceCorners(hit.index);
                if (!face) face = new Mesh { name = "Viewport polygon highlight", hideFlags = HideFlags.HideAndDontSave };
                face.Clear();
                face.vertices = p; face.triangles = p.Length == 4 ? new[] { 0,1,2,0,2,3 } : new[] { 0,1,2 };
                viewport.DrawHighlightMesh(face, item.matrix, ViewportHighlight.Fill(color));
                viewport.DrawLines(p.SelectMany((corner, k) => new[] { corner, p[(k + 1) % p.Length] }).ToArray(), item.matrix, color, ViewportHighlight.ActiveWidth);
            }
            else if (Mode == Element.Off) DrawRim(viewport, item.matrix, data, hit.index, color);
            else {
                var edge = data.edges[hit.index];
                viewport.DrawLines(new[] { data.positions[edge.a],data.positions[edge.b] }, item.matrix, color, ViewportHighlight.ActiveWidth);
                viewport.DrawPoints(new[] { data.positions[edge.a],data.positions[edge.b] }, item.matrix, color, ViewportHighlight.VertexSize);
            }
        }
        static void DrawRim(MeshViewport3D viewport, Matrix4x4 matrix, ViewportTopology data, int rim, Color color)
        {
            if (rim < 0 || rim >= data.rims.Length) return;
            var pairs = new List<Vector3>();
            foreach (int i in data.rims[rim].edges) { pairs.Add(data.positions[data.edges[i].a]); pairs.Add(data.positions[data.edges[i].b]); }
            viewport.DrawLines(pairs, matrix, color, ViewportHighlight.ActiveWidth);
            viewport.DrawPoints(pairs, matrix, color, ViewportHighlight.VertexSize);
        }
        void InvalidateMesh(Mesh mesh)
        {
            if (ReferenceEquals(mesh, null)) return;
            if (caches.TryGetValue(mesh, out var cache)) { cache.Dispose(); caches.Remove(mesh); screenPlaces.Clear(); }
            if (hover.mesh == mesh) hover = default;
            if (selected.mesh == mesh) selected = default;
            selectedRim = -1;
        }
        void InvalidateMeshes(IReadOnlyCollection<Mesh> meshes)
        {
            var gone = new HashSet<Mesh>(meshes);
            foreach (var mesh in caches.Keys.Where(gone.Contains).ToArray()) InvalidateMesh(mesh);
            if (!ReferenceEquals(hover.mesh, null) && gone.Contains(hover.mesh)) hover = default;
            if (!ReferenceEquals(selected.mesh, null) && gone.Contains(selected.mesh)) selected = default;
            selectedRim = -1;
        }
        internal void Clear()
        {
            foreach (var mesh in caches.Keys.ToArray()) InvalidateMesh(mesh);
            shownRims.Clear(); rimSources.Clear(); rimSearch = null;
        }
        public void Dispose()
        {
            VertexChannels.Changed -= InvalidateMesh; VertexChannels.ManyChanged -= InvalidateMeshes; Clear();
            if (hoverFace) Object.DestroyImmediate(hoverFace);
            if (selectedFace) Object.DestroyImmediate(selectedFace);
        }
    }
}
