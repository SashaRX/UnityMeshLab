// PrefabBuilderPreview.Analysis.cs — Show on Model's Edges and Problems: what the two modes look for on the
// model's meshes, once a mesh, for the drawing in the views and for the counts under the popup alike.
//
// Every level is looked at, and one mesh of a few hundred thousand triangles takes a good part of a second. The
// arrays are read on the main thread a little at a time and the search over them runs on a worker (PreviewWork); the
// model changes its looks once, when the last mesh is done. Another mode, a Restore or the model read again drops the run.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab
{
    internal partial class PrefabBuilderPreview
    {
        /// <summary>The edges of one mesh, counted by kind.</summary>
        internal readonly struct MeshEdgeReport
        {
            internal readonly string meshName;
            internal readonly EdgeAnalyzer.EdgeReport report;

            internal MeshEdgeReport(string meshName, EdgeAnalyzer.EdgeReport report)
            {
                this.meshName = meshName;
                this.report = report;
            }
        }

        /// <summary>
        /// The problems of one mesh, counted as Validate Models counts them: a tiny face is one that has an area.
        /// </summary>
        internal sealed class ProblemSummary
        {
            internal string MeshName { get; set; }
            internal int DegenerateTris { get; set; }
            internal int UnusedVerts { get; set; }
            internal int FalseSeamVerts { get; set; }
            internal int SmallFaces { get; set; }
            internal int ShortEdges { get; set; }

            internal bool Any => DegenerateTris > 0 || UnusedVerts > 0 || FalseSeamVerts > 0 || SmallFaces > 0 || ShortEdges > 0;
        }

        /// <summary>What Edges found, a report a mesh; null while the mode is off or still looking.</summary>
        internal List<MeshEdgeReport> EdgeReports { get; private set; }

        /// <summary>What Problems found, the meshes with a problem alone; null while the mode is off or still looking.</summary>
        internal List<ProblemSummary> Problems { get; private set; }

        /// <summary>The meshes the mode could not read: said in its result, never passed over as clean.</summary>
        internal List<string> UnreadMeshes { get; } = new List<string>();

        /// <summary>A mode still looks at the meshes; the model shows nothing of it yet.</summary>
        internal bool Analysing => passes != null;

        /// <summary>How many of the meshes are done, 0..1.</summary>
        internal float AnalysisProgress => passes != null && passes.Count > 0 ? (float)passesDone / passes.Count : 0f;

        /// <summary>Raised when more meshes are done, the last time with the result on the model.</summary>
        internal Action Analysed;

        // ── A mesh of a run ──

        // One entry's mesh: read on the main thread, searched on a worker, which touches no Unity object, and shown on the
        // main thread with all the others.
        abstract class MeshPass
        {
            protected readonly MeshEntry entry;
            protected readonly Mesh mesh;
            internal readonly string meshName;
            Exception refused;

            protected MeshPass(MeshEntry entry)
            {
                this.entry = entry;
                mesh = MeshOf(entry);
                meshName = mesh.name;
            }

            protected abstract void ReadMesh(PrefabBuilderPreview preview);
            protected abstract void Search();
            protected abstract void ShowFound(PrefabBuilderPreview preview, UvToolContext ctx);

            // A mesh that cannot be read stops none of the others: the result names it.
            internal void Read(PrefabBuilderPreview preview)
            {
                try { ReadMesh(preview); }
                catch (Exception ex) { refused = ex; }
            }

            internal void Find()
            {
                if (refused != null) return;
                try { Search(); }
                catch (Exception ex) { refused = ex; }
            }

            internal void Show(PrefabBuilderPreview preview, UvToolContext ctx)
            {
                if (refused != null)
                {
                    preview.UnreadMeshes.Add(meshName);
                    UvtLog.Warn($"[LOD Setup] '{meshName}' could not be read: {refused.Message}");
                }
                else if (entry.renderer != null) ShowFound(preview, ctx);
            }
        }

        // The entries a mode looks at.
        static List<MeshPass> Passes(UvToolContext ctx, Func<MeshEntry, MeshPass> of) =>
            ctx?.MeshEntries == null ? new List<MeshPass>()
                : ctx.MeshEntries.Where(e => e.include && e.renderer != null && MeshOf(e) != null).Select(of).ToList();

        // ── The run ──

        readonly PreviewWork<int> analysis = new PreviewWork<int>("[LOD Setup] Show on Model");
        List<MeshPass> passes;
        int passesDone;
        Action whenAnalysed;

        // The meshes of this run in turn. The result is shown over the meshes it was found on: when they changed meanwhile, the
        // mode starts again.
        void Analyse(UvToolContext ctx, List<MeshPass> meshes, Action show, Action again)
        {
            int version = ctx.PreviewCacheVersion;
            passes = meshes;
            passesDone = 0;
            whenAnalysed = () =>
            {
                if (ctx.PreviewCacheVersion != version) again();
                else show();
            };
            NextMeshes();
        }

        void NextMeshes()
        {
            if (passesDone >= passes.Count)
            {
                var ended = whenAnalysed;
                passes = null;
                whenAnalysed = null;
                ended();
                Analysed?.Invoke();
                return;
            }
            var meshes = passes;
            int from = passesDone;
            analysis.Enqueue(() =>
            {
                // One mesh, and the next ones while they are small: an editor update for each of a hundred bolts would take longer
                // than looking at them.
                var reading = Stopwatch.StartNew();
                int to = from;
                do meshes[to++].Read(this);
                while (to < meshes.Count && reading.Elapsed.TotalSeconds < UiPreviewScheduler.SliceSeconds);
                int read = to;
                return token =>
                {
                    for (int i = from; i < read; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        meshes[i].Find();
                    }
                    return read;
                };
            }, done =>
            {
                passesDone = done;
                if (done < meshes.Count) Analysed?.Invoke();
                NextMeshes();
            });
        }

        // The run and what a run found: gone with the mode.
        void DropAnalysis()
        {
            analysis.Cancel();
            passes = null;
            whenAnalysed = null;
            EdgeReports = null;
            Problems = null;
            UnreadMeshes.Clear();
        }

        // The same on this thread, to the end.
        void AnalyseNow(List<MeshPass> meshes)
        {
            foreach (var mesh in meshes)
            {
                mesh.Read(this);
                mesh.Find();
            }
        }

        // ── Edges ──

        /// <summary>Looks at the model's edges in the background, then draws them and reports their counts.</summary>
        internal void StartEdges(UvToolContext ctx)
        {
            Restore();
            var meshes = EdgePasses(ctx);
            Analyse(ctx, meshes, () => ShowEdges(ctx, meshes), () => StartEdges(ctx));
        }

        /// <summary>The edges of all mesh entries, looked for now, on this thread; drawn every frame from then on.</summary>
        public void BuildEdgeOverlays(UvToolContext ctx)
        {
            var meshes = EdgePasses(ctx);
            AnalyseNow(meshes);
            ShowEdges(ctx, meshes);
        }

        static List<MeshPass> EdgePasses(UvToolContext ctx) => Passes(ctx, e => new EdgePass(e));

        void ShowEdges(UvToolContext ctx, List<MeshPass> meshes)
        {
            ClearBuffers(edgeBuffers);
            edgeOverlays = new List<(int, List<EdgeSegment>, Matrix4x4, Matrix4x4)>();
            EdgeReports = new List<MeshEdgeReport>();
            shownIn = ctx;
            foreach (var mesh in meshes) mesh.Show(this, ctx);
        }

        sealed class EdgePass : MeshPass
        {
            Vector3[] positions;
            Vector2[] uv0;
            int[] triangles;
            bool[] firstHalves;
            EdgeAnalyzer.EdgeReport report;
            List<EdgeSegment> segments;

            internal EdgePass(MeshEntry entry) : base(entry) { }

            protected override void ReadMesh(PrefabBuilderPreview preview)
            {
                var readable = MeshAccess.Readable(mesh, out bool isCopy);
                try
                {
                    positions = readable.vertices;
                    uv0 = readable.uv;
                    triangles = readable.triangles;
                    firstHalves = SubmeshTopology.FirstHalves(readable);
                }
                finally { if (isCopy) Object.DestroyImmediate(readable); }
            }

            protected override void Search()
            {
                (report, segments) = FindEdges(positions, uv0, triangles, firstHalves);
                positions = null; uv0 = null; triangles = null; firstHalves = null;
            }

            protected override void ShowFound(PrefabBuilderPreview preview, UvToolContext ctx)
            {
                preview.EdgeReports.Add(new MeshEdgeReport(meshName, report));
                var placed = entry.renderer.transform;
                if (segments.Count > 0)
                    preview.edgeOverlays.Add((entry.lodIndex, segments, placed.localToWorldMatrix, ctx.PreviewMatrix(placed)));
            }
        }

        /// <summary>The edges of a mesh and their counts, from one analysis. An edge's ends are vertices of the mesh.</summary>
        internal static (EdgeAnalyzer.EdgeReport report, List<EdgeSegment> segments) FindEdges(Vector3[] positions, Vector2[] uv0, int[] triangles,
            bool[] firstHalves = null)
        {
            var report = EdgeAnalyzer.Analyze(positions, uv0, triangles, firstHalves, out var edges);
            var segments = new List<EdgeSegment>(edges.Count);
            foreach (var edge in edges.Values)
                segments.Add(new EdgeSegment { a = positions[edge.vertA], b = positions[edge.vertB], flags = edge.flags });
            return (report, segments);
        }

        // ── Problems ──

        /// <summary>
        /// Looks for each mesh's problems in the background, then colours them on the model: degenerate faces red, faces of at
        /// most <paramref name="maxFaceArea"/> m² orange, edges of at most <paramref name="maxEdgeLength"/> m magenta, weld
        /// candidates cyan; unused vertices as dots.
        /// </summary>
        internal void StartProblems(UvToolContext ctx, double maxFaceArea, double maxEdgeLength)
        {
            BeginProblems();
            var meshes = ProblemPasses(ctx, maxFaceArea, maxEdgeLength);
            Analyse(ctx, meshes, () => ShowProblems(ctx, meshes), () => StartProblems(ctx, maxFaceArea, maxEdgeLength));
        }

        /// <summary>The problems by the project's own thresholds, looked for now, on this thread.</summary>
        public void ActivateProblemPreview(UvToolContext ctx)
        {
            var defaults = ModelRequirements.Default;
            ActivateProblemPreview(ctx, defaults.maxFaceArea, defaults.maxEdgeLength);
        }

        public void ActivateProblemPreview(UvToolContext ctx, double maxFaceArea, double maxEdgeLength)
        {
            BeginProblems();
            var meshes = ProblemPasses(ctx, maxFaceArea, maxEdgeLength);
            AnalyseNow(meshes);
            ShowProblems(ctx, meshes);
        }

        static List<MeshPass> ProblemPasses(UvToolContext ctx, double maxFaceArea, double maxEdgeLength) =>
            Passes(ctx, e => new ProblemPass(e, maxFaceArea, maxEdgeLength));

        // Active from the first copy on: a reload or a refresh in the middle of a run puts the copies away too.
        void BeginProblems()
        {
            Restore();
            EnsureMaterial();
            MarkActive();
        }

        void ShowProblems(UvToolContext ctx, List<MeshPass> meshes)
        {
            unusedVertOverlays = new List<UnusedVertData>();
            Problems = new List<ProblemSummary>();
            shownIn = ctx;
            foreach (var mesh in meshes) mesh.Show(this, ctx);
            UnityEditor.SceneView.RepaintAll();
        }

        sealed class ProblemPass : MeshPass
        {
            readonly double maxFaceArea, maxEdgeLength;
            Mesh copy;
            Vector3[] positions;
            int[] triangles;
            bool[] unused;
            Func<HashSet<int>> searchFalseSeams;
            ProblemSummary summary;
            Color32[] colors;

            internal ProblemPass(MeshEntry entry, double maxFaceArea, double maxEdgeLength) : base(entry)
            {
                this.maxFaceArea = maxFaceArea;
                this.maxEdgeLength = maxEdgeLength;
            }

            protected override void ReadMesh(PrefabBuilderPreview preview)
            {
                // Everything is read of the copy the mode colours: with Read/Write off the mesh itself gives nothing.
                copy = CopyToColour(mesh);
                preview.ownedMeshes.Add(copy);
                positions = copy.vertices;
                triangles = MeshValidation.Triangles(copy);
                unused = MeshHygieneUtility.GetUnusedVertexMask(copy);
                searchFalseSeams = Uv0Analyzer.ReadFalseSeams(copy);
            }

            protected override void Search()
            {
                (summary, colors) = FindProblems(positions, triangles, unused, searchFalseSeams?.Invoke(), maxFaceArea, maxEdgeLength);
                summary.MeshName = meshName;
                searchFalseSeams = null; triangles = null;
            }

            protected override void ShowFound(PrefabBuilderPreview preview, UvToolContext ctx)
            {
                if (summary.Any) preview.Problems.Add(summary);
                if (preview.vertexColorMat == null || !CanWear(entry, out _)) return;
                preview.Wear(entry, copy, colors);
                if (summary.UnusedVerts == 0) return;
                var placed = entry.renderer.transform;
                preview.unusedVertOverlays.Add(new UnusedVertData
                {
                    lod = entry.lodIndex,
                    positions = positions,
                    mask = unused,
                    localToWorld = placed.localToWorldMatrix,
                    localToPreview = ctx.PreviewMatrix(placed)
                });
            }
        }

        /// <summary>
        /// The problems of a mesh, as counts and as a colour per vertex, by MeshValidation's thresholds and its degenerate test,
        /// the one Validate Models reports by. A vertex of several takes the colour of the worst: degenerate, short edge, tiny
        /// face, false seam.
        /// </summary>
        internal static (ProblemSummary summary, Color32[] colors) FindProblems(Vector3[] positions, int[] triangles, bool[] unused,
            HashSet<int> falseSeams, double maxFaceArea, double maxEdgeLength)
        {
            var degenerate = MeshValidation.DegenerateFaceMask(positions, triangles);
            var small = MeshValidation.SmallFaceMask(positions, triangles, maxFaceArea);
            var (shortEdges, _, onShort) = MeshValidation.ShortEdges(positions, triangles, maxEdgeLength);

            var colors = Filled(positions.Length, PrefabBuilderPalette.Healthy);
            if (falseSeams != null)
                foreach (int v in falseSeams) colors[v] = PrefabBuilderPalette.Weld;
            MarkFaces(triangles, small, colors, PrefabBuilderPalette.SmallFace);
            for (int v = 0; v < onShort.Length && v < colors.Length; v++)
                if (onShort[v]) colors[v] = PrefabBuilderPalette.ShortEdge;
            MarkFaces(triangles, degenerate, colors, PrefabBuilderPalette.Degenerate);

            return (new ProblemSummary
            {
                DegenerateTris = degenerate.Count(d => d),
                UnusedVerts = unused.Count(u => u),
                FalseSeamVerts = falseSeams?.Count ?? 0,
                SmallFaces = small.Where((s, f) => s && !degenerate[f]).Count(),
                ShortEdges = shortEdges,
            }, colors);
        }

        static void MarkFaces(int[] triangles, bool[] faces, Color32[] colors, Color32 color)
        {
            for (int f = 0; f < faces.Length; f++)
            {
                if (!faces[f]) continue;
                for (int k = 0; k < 3; k++)
                {
                    int v = triangles[f * 3 + k];
                    if (v >= 0 && v < colors.Length) colors[v] = color;
                }
            }
        }
    }
}
