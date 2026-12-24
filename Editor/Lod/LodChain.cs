using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>What stopped a level where it stands.</summary>
    internal enum LodLimit
    {
        /// <summary>The level reached its triangle ceiling within the error it is allowed.</summary>
        Ceiling,
        /// <summary>The surface itself: fewer triangles would move it further than the error allows.</summary>
        Tolerance,
        ShapeEdge,
        Uv0Seam,
        Uv2Seam,
        ColorSeam,
        MaterialBorder
    }

    /// <summary>The settings of a chain of generated levels.</summary>
    internal struct LodChainSettings
    {
        /// <summary>The absolute LOD number of the first generated level.</summary>
        public int firstLod;
        /// <summary>Per generated level: its triangle ceiling as a share of the source's triangles.</summary>
        public float[] ratios;
        /// <summary>
        /// Per generated level: the share of the screen's height the object fills when the
        /// level starts to show (the transition height of the level before it).
        /// </summary>
        public float[] entryHeights;
        /// <summary>The object's size on screen terms (the LODGroup's size), in the mesh's units.</summary>
        public float objectSize;
        /// <summary>The error a level may make, in pixels of a screen <see cref="screenHeight"/> pixels high.</summary>
        public float pixelError;
        /// <summary>Per generated level: its own pixel error in place of <see cref="pixelError"/>; null, or a value of zero or less, takes that.</summary>
        public float[] pixelErrors;
        public int screenHeight;
        /// <summary>When above zero, the error as a share of the mesh's diagonal instead of pixels.</summary>
        public float diagonalError;
        /// <summary>How far past its error a level may go to reach its ceiling (2: twice).</summary>
        public float allowance;
        public LodFeatures.Settings features;
        public bool prune;
        /// <summary>
        /// The first LOD number whose shape edges may go when they alone hold the level above its
        /// ceiling (0: never). Far off a shape edge is a pixel's shading; the level's error is
        /// still measured on the surfaces, so its silhouette stays within the error.
        /// </summary>
        public int freeShapeEdgesFrom;
        /// <summary>
        /// A level still far above its ceiling (more than <see cref="LodChain.Near"/> times it) is
        /// taken nearer, one thing let go at a time while it stays within its allowance: small
        /// parts pruned, then vertex colour, lightmap (UV2) and texture (UV0) seams, then shape
        /// edges. The level says what it let go. Material borders always stay.
        /// </summary>
        public bool reachRatio;
        public LodRegularize regularize;
        public float normalWeight;
        /// <summary>The kept vertices move to where they fit the source best (meshopt_simplifyWithUpdate).</summary>
        public bool update;
        /// <summary>Fold lines between opposite-facing triangles are kept.</summary>
        public bool preserveFolds;
        /// <summary>The normals' cost is clamped to the error's scale.</summary>
        public bool clampAttributes;
        /// <summary>
        /// A source with quads (Keep Quads): each level is also tried from the source without the edge loops its error can
        /// do without (<see cref="LodQuadLoops"/>), and takes the lighter of the two. Nothing else is given up for it.
        /// </summary>
        public bool quadLoops;

        internal static LodChainSettings Default(int count, int firstLod = 1)
        {
            var ratios = new float[count];
            var heights = new float[count];
            for (int i = 0; i < count; i++)
            {
                ratios[i] = Mathf.Pow(1f / 3, firstLod + i);
                heights[i] = .5f * Mathf.Pow(.5f, firstLod + i - 1);
            }
            return new LodChainSettings
            {
                firstLod = firstLod, ratios = ratios, entryHeights = heights,
                pixelError = 1, screenHeight = 1080, allowance = 2,
                features = LodFeatures.Settings.Default, prune = true, freeShapeEdgesFrom = 1, reachRatio = true,
                regularize = LodRegularize.Off, normalWeight = 1,
                update = true, preserveFolds = true, clampAttributes = true, quadLoops = true
            };
        }
    }

    /// <summary>One generated level.</summary>
    internal sealed class LodLevel
    {
        public int lod;
        /// <summary>The level's vertices and triangles.</summary>
        public LodMesh mesh;
        public int sourceTriangles, ceiling, triangles;
        /// <summary>The error the level may make and the one it made (measured on the surfaces), in the mesh's units.</summary>
        public float tolerance, error;
        /// <summary>One pixel at the level's entry height, in the mesh's units; zero when the error is not set in pixels.</summary>
        public float pixel;
        public LodLimit limit;
        /// <summary>The level went past its error (up to the allowance) to reach its ceiling.</summary>
        public bool overTolerance;
        /// <summary>The level has as many triangles as the one before: that one already stands at the shape's minimum for this error.</summary>
        public bool noLighter;
        public int shapeEdges, shapeEdgesKept, runs;
        /// <summary>No reduction stayed within the error as measured: the level is the source's surface.</summary>
        public bool unreduced;
        /// <summary>The level's shape edges were let go: kept, they held it above its ceiling.</summary>
        public bool shapeEdgesFreed;
        /// <summary>
        /// For a level above its ceiling: about how many triangles it would have without what
        /// holds it (<see cref="limit"/>), at the same error; zero when nothing let go makes it
        /// lighter by enough (<see cref="LodChain.Holds"/>).
        /// </summary>
        public int trianglesWithoutHold;
        /// <summary>Where seams of more kinds meet and hold the level only together: the kinds besides <see cref="limit"/>; else null.</summary>
        public LodLimit[] alsoHeldBy;
        /// <summary>What the level let go to come nearer its ceiling (<see cref="LodChainSettings.reachRatio"/>): seams no longer kept; shape edges are <see cref="shapeEdgesFreed"/>.</summary>
        public LodFeatures.Holds released;
        /// <summary>
        /// Seams that a try let go for the ceiling and that came back: without them the level was no lighter within its error,
        /// so they are not what holds it.
        /// </summary>
        public LodFeatures.Holds refused;
        /// <summary>Small parts were pruned to come nearer its ceiling (a level before LOD2 keeps them otherwise).</summary>
        public bool pruned;
        /// <summary>How many triangles the level had before it let anything go for its ceiling; zero when it let nothing go.</summary>
        public int trianglesKeepingAll;
        /// <summary>How many whole edge loops of the source's quads were taken out before the reduction; zero when it is lighter without.</summary>
        public int quadLoops;
        public double milliseconds;

        internal float ErrorPixels => pixel > 0 ? error / pixel : 0;
    }

    /// <summary>
    /// The levels of a chain from one source: each reduced from the source with an error that
    /// grows with the level's distance and a triangle ceiling that falls, every level lighter
    /// than the one before. A level that cannot reach its ceiling within its error (and the
    /// allowance) stops at the error and says what holds it. Pure data: runs on a worker.
    /// </summary>
    internal static class LodChain
    {
        internal static float[] Tolerances(LodSurface surface, LodChainSettings settings)
        {
            int count = settings.ratios.Length;
            var tolerances = new float[count];
            for (int i = 0; i < count; i++)
                tolerances[i] = settings.diagonalError > 0
                    ? settings.diagonalError * surface.Diagonal
                    : PixelError(settings, i) * Pixel(settings, i);
            for (int i = 1; i < count; i++) tolerances[i] = Mathf.Max(tolerances[i], tolerances[i - 1]);
            return tolerances;
        }

        /// <summary>The error in pixels level <paramref name="level"/> of the chain may make.</summary>
        internal static float PixelError(LodChainSettings settings, int level) =>
            settings.pixelErrors != null && level < settings.pixelErrors.Length && settings.pixelErrors[level] > 0
                ? settings.pixelErrors[level] : settings.pixelError;

        static float Pixel(LodChainSettings settings, int level)
        {
            float entry = settings.entryHeights != null && level < settings.entryHeights.Length ? settings.entryHeights[level] : 0;
            if (entry <= 0 || settings.screenHeight <= 0 || settings.objectSize <= 0) return 0;
            return settings.objectSize / (entry * settings.screenHeight);
        }

        internal static LodLevel[] Run(LodSurface surface, LodChainSettings settings, CancellationToken cancel = default) =>
            Run(new LodFeatures(surface, settings.features, cancel), settings, cancel);

        internal static LodLevel[] Run(LodFeatures features, LodChainSettings settings, CancellationToken cancel = default) =>
            Run(features, Distance(features.surface), settings, cancel);

        /// <summary>The measure a chain holds its levels to, built once for a source: a chain run again (a preview) takes it again.</summary>
        internal static LodDistance Distance(LodSurface surface) => new LodDistance(surface.positions, surface.AllTriangles());

        /// <summary>
        /// The chain on features and a measure made before (<see cref="Distance"/>): both are only read, so
        /// one source's runs one after another (a live preview) share them.
        /// </summary>
        internal static LodLevel[] Run(LodFeatures features, LodDistance distance, LodChainSettings settings, CancellationToken cancel = default)
        {
            var surface = features.surface;
            if (settings.objectSize <= 0) settings.objectSize = surface.Size;
            var tolerances = Tolerances(surface, settings);
            var levels = new LodLevel[settings.ratios.Length];
            var search = new Search(features, distance, cancel);
            var quads = settings.quadLoops && LodQuadLoops.HasQuads(features) ? new LodQuadLoops(features) : null;
            int quadRuns = 0;
            int sourceTriangles = surface.TriangleCount;
            int previous = sourceTriangles;
            for (int i = 0; i < levels.Length; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var clock = Stopwatch.StartNew();
                int lod = settings.firstLod + i;
                int ceiling = Mathf.Max(1, Mathf.FloorToInt(sourceTriangles * settings.ratios[i]));
                ceiling = Mathf.Min(ceiling, Mathf.Max(1, previous - 1));
                var pass = new LodReducer.Pass
                {
                    ceiling = ceiling, error = tolerances[i],
                    lockCorners = lod <= 1, prune = settings.prune && lod >= 2,
                    regularize = settings.regularize, normalWeight = settings.normalWeight,
                    update = settings.update, preserveFolds = settings.preserveFolds, clampAttributes = settings.clampAttributes
                };
                int runsBefore = search.Runs + quadRuns;
                bool mayFree = settings.freeShapeEdgesFrom > 0 && lod >= settings.freeShapeEdgesFrom;
                var level = search.Level(pass, settings.allowance, previous, mayFree, settings.reachRatio && settings.prune);
                float allowed = tolerances[i] * Mathf.Max(1, settings.allowance) * Slack;
                // A level never heavier than the one before, nor past its allowance as measured:
                // the level before stands in (its error is within this one's), else a verified run.
                if (i > 0 && (level.triangles > previous || level.error > allowed))
                    level = Repeat(levels[i - 1], ceiling, level);
                else if (level.error > allowed)
                    level = search.Verified(pass, allowed);
                // A level that needed its allowance to come down to its ceiling stands there: nothing lighter is asked of it.
                if (quads != null && level.limit != LodLimit.Ceiling)
                    level = WithoutLoops(quads, features, distance, pass, settings, mayFree, previous, level, ref quadRuns, cancel) ?? level;
                level.lod = lod;
                level.sourceTriangles = sourceTriangles;
                level.tolerance = tolerances[i];
                level.pixel = settings.diagonalError > 0 ? 0 : Pixel(settings, i);
                level.runs = search.Runs + quadRuns - runsBefore;
                level.milliseconds = clock.Elapsed.TotalMilliseconds;
                level.noLighter = i > 0 && level.triangles >= previous;
                level.overTolerance = level.error > tolerances[i] * Slack;
                levels[i] = level;
                previous = level.triangles;
            }
            return levels;
        }

        /// <summary>
        /// Any thread: <paramref name="work"/> for each number of <paramref name="order"/>, begun in that order and up to
        /// <paramref name="most"/> at once, but never on every core: the editor keeps one. Each writes what is its own alone.
        /// What one throws comes out as it was thrown, a cancel before a failure.
        /// </summary>
        internal static void SideBySide(IReadOnlyList<int> order, int most, CancellationToken cancel, Action<int> work)
        {
            if (order.Count == 1) { cancel.ThrowIfCancellationRequested(); work(order[0]); return; }
            var options = new ParallelOptions
            {
                CancellationToken = cancel,
                MaxDegreeOfParallelism = Math.Max(1, Math.Min(most, Environment.ProcessorCount - 1))
            };
            try { Parallel.ForEach(Partitioner.Create(order, EnumerablePartitionerOptions.NoBuffering), options, work); }
            catch (AggregateException failed)
            {
                var causes = failed.Flatten().InnerExceptions;
                ExceptionDispatchInfo.Capture(causes.FirstOrDefault(cause => cause is OperationCanceledException) ?? causes[0]).Throw();
            }
        }

        /// <summary>
        /// The level made from the source without the edge loops the error can do without, where that is lighter than
        /// <paramref name="level"/> and stays within the error, or within the one that level made past it; else null.
        /// The loops go by an estimate, the distance of the points they take along to the edges in their place: what is
        /// left is measured, and the error the loops may make is lowered when it does not hold.
        /// </summary>
        static LodLevel WithoutLoops(LodQuadLoops quads, LodFeatures features, LodDistance distance, LodReducer.Pass pass, LodChainSettings settings,
            bool mayFree, int previous, LodLevel level, ref int runs, CancellationToken cancel)
        {
            float allowed = Mathf.Max(pass.error * Slack, level.error), error = pass.error;
            var left = default(LodQuadLoops.Result);
            for (int attempt = 0; attempt < Attempts; attempt++)
            {
                left = quads.Take(error, pass.ceiling, cancel);
                if (left.loops == 0) return null;
                float measured = distance.Measure(left.surface.positions, left.surface.AllTriangles(), false);
                if (measured <= allowed) break;
                error *= Mathf.Clamp(allowed / measured * .9f, .1f, .9f);
                left.loops = 0;
            }
            // Few loops on a dense mesh change next to nothing, and a run costs what the whole source costs.
            if (left.loops == 0 || (features.surface.TriangleCount - left.surface.TriangleCount) * LoopShare < features.surface.TriangleCount) return null;
            var search = new Search(new LodFeatures(left.surface, features.settings, cancel), distance, cancel);
            var made = search.Level(pass, settings.allowance, previous, mayFree, settings.reachRatio && settings.prune);
            runs += search.Runs;
            // Lighter by enough to be worth other faces, and with no seam or small part given up that the level keeps. Hard
            // edges may go here as they may there (freeShapeEdgesFrom): the error still bounds the shape.
            if (made.triangles >= level.triangles * .98f || made.error > allowed || (made.released & ~level.released) != 0
                || made.pruned && !level.pruned) return null;
            for (int v = 0; v < made.mesh.vertexSource.Length; v++) made.mesh.vertexSource[v] = features.workSource[made.mesh.vertexSource[v]];
            // Its triangles stand in twice the submeshes: a material's quads and its triangles apart.
            made.mesh.JoinSubmeshes(features.surface.submeshes.Length);
            made.shapeEdges = features.shapeEdges.Count;
            made.shapeEdgesKept = KeptShapeEdges(features, made.mesh);
            made.quadLoops = left.loops;
            return made;
        }

        /// <summary>
        /// The level before, standing in for <paramref name="tried"/>, which could not be lighter within its allowance: what
        /// holds it is what held the try, with what it would have without that where that is lighter.
        /// </summary>
        internal static LodLevel Repeat(LodLevel before, int ceiling, LodLevel tried) => new LodLevel
        {
            mesh = before.mesh, ceiling = ceiling, triangles = before.triangles, error = before.error,
            limit = tried.limit, shapeEdges = before.shapeEdges, shapeEdgesKept = before.shapeEdgesKept,
            unreduced = before.unreduced, shapeEdgesFreed = before.shapeEdgesFreed,
            trianglesWithoutHold = tried.trianglesWithoutHold < before.triangles ? tried.trianglesWithoutHold : 0, alsoHeldBy = tried.alsoHeldBy,
            released = before.released, pruned = before.pruned, trianglesKeepingAll = before.trianglesKeepingAll, quadLoops = before.quadLoops
        };

        /// <summary>A level more than this many times its ceiling is far from it: what holds it is let go (<see cref="LodChainSettings.reachRatio"/>).</summary>
        internal const float Near = 1.5f;

        /// <summary>How far past its limit a measured error may be: sampling and float noise.</summary>
        const float Slack = 1.02f;
        /// <summary>Runs for one limit at most.</summary>
        const int Attempts = 3;
        /// <summary>Runs for one level at most, over all its limits.</summary>
        const int LevelRuns = 6;
        /// <summary>Runs for a level again without its shape edges at most.</summary>
        const int FreedRuns = 3;
        /// <summary>One in so many of the source's triangles must go with its edge loops for a level to be made without them.</summary>
        const int LoopShare = 20;
        /// <summary>One in so many of a level's triangles must go with a kind of edge for the edges to be what holds the level.</summary>
        const int HoldShare = 10;

        /// <summary>
        /// Whether what was let go holds a level of <paramref name="triangles"/> above its ceiling
        /// that would have <paramref name="without"/> without it: it does when the level then reaches
        /// its <paramref name="ceiling"/>, or a good part of its triangles goes. A level of 2,006
        /// that would have 1,958 without its hard edges, far above a ceiling of 1,000, is not held by
        /// them: named as what holds it, they send the user to a setting that changes next to nothing.
        /// </summary>
        internal static bool Holds(int triangles, int without, int ceiling) =>
            without < triangles && (without <= ceiling || triangles - without >= triangles / HoldShare);

        /// <summary>
        /// The runs of a chain. meshoptimizer's error is an estimate (it runs short along a
        /// curved border): each outcome is measured on the surfaces, and the next run's error
        /// scaled by what the last measurement showed; the scale carries on to the next limit
        /// and level, so a chain soon runs once a limit.
        /// </summary>
        sealed class Search
        {
            readonly LodFeatures features;
            readonly LodReducer reducer;
            readonly LodDistance distance;
            readonly CancellationToken cancel;
            /// <summary>meshoptimizer's error for a measured limit of one.</summary>
            float scale = 1;

            internal Search(LodFeatures features, LodDistance distance, CancellationToken cancel)
            {
                this.features = features;
                reducer = new LodReducer(features);
                this.distance = distance;
                this.cancel = cancel;
            }

            internal int Runs => reducer.Runs;

            /// <summary>
            /// One level: as light as its error allows; when that misses the ceiling, the
            /// ceiling within the allowance; when the level would be no lighter than the one
            /// before, one triangle fewer within the allowance; otherwise the level at its
            /// error, with what holds it. When shape edges hold it above its ceiling and
            /// <paramref name="mayFree"/>, the same again without them (three runs more at most), taken
            /// when lighter.
            /// </summary>
            internal LodLevel Level(LodReducer.Pass pass, float allowance, int previous, bool mayFree = false, bool mayPrune = false)
            {
                var level = Freed(pass, allowance, previous, mayFree);
                if (mayPrune) level = Reached(pass, allowance, previous, level, mayFree);
                Explain(pass, level);
                return level;
            }

            /// <summary>
            /// A level far above its ceiling taken nearer: one thing more let go a run at a time
            /// (small parts pruned, vertex colour, UV2 and UV0 seams, shape edges where
            /// <paramref name="mayFree"/>), each kept while it makes the level lighter within its
            /// allowance, until the level is near its ceiling. Material borders always stay: past
            /// one, a triangle would take another material's place.
            /// </summary>
            LodLevel Reached(LodReducer.Pass pass, float allowance, int previous, LodLevel level, bool mayFree)
            {
                if (level.unreduced || level.triangles <= level.ceiling * Near) return level;
                var steps = new List<(bool prune, LodFeatures.Holds hold)>();
                if (!pass.prune) steps.Add((true, LodFeatures.Holds.None));
                if (features.colorSeamEdges > 0) steps.Add((false, LodFeatures.Holds.ColorSeam));
                if (features.settings.uv2Seams == LodUv2Seams.Keep && features.uv2SeamEdges > 0) steps.Add((false, LodFeatures.Holds.Uv2Seam));
                if (features.uv0SeamEdges > 0) steps.Add((false, LodFeatures.Holds.Uv0Seam));
                if (mayFree && !level.shapeEdgesFreed && features.shapeEdges.Count > 0) steps.Add((false, LodFeatures.Holds.ShapeEdge));
                float allowed = pass.error * Mathf.Max(1, allowance) * Slack;
                int keepingAll = level.triangles;
                var release = level.shapeEdgesFreed ? LodFeatures.Holds.ShapeEdge : LodFeatures.Holds.None;
                var best = level;
                var bestRelease = release;
                bool bestPruned = false;
                var trial = pass;
                // Cumulative: where seams of two kinds meet, one let go alone takes nothing away,
                // so what did not help stays let go for the next try; the level takes the last
                // try that helped, with what it let go up to there.
                foreach (var step in steps)
                {
                    if (best.triangles <= best.ceiling * Near) break;
                    trial.prune |= step.prune;
                    release |= step.hold;
                    bool corners = pass.lockCorners && (release & LodFeatures.Holds.ShapeEdge) == 0;
                    var run = Strict(trial, allowance, previous, features.VertexFlags(corners, release), release, FreedRuns);
                    // A try that takes almost nothing away is not worth what it lets go.
                    if (run.triangles > best.triangles * .95f || run.error > allowed) continue;
                    best = run;
                    bestRelease = release;
                    bestPruned = trial.prune && !pass.prune;
                }
                // Shape edges are left out: a larger hard edge angle is what helps a level they hold.
                if (best.triangles > best.ceiling * Near) best.refused = release & ~bestRelease & ~LodFeatures.Holds.ShapeEdge;
                if (best == level) return level;
                best.shapeEdgesFreed = (bestRelease & LodFeatures.Holds.ShapeEdge) != 0;
                best.released = bestRelease & ~LodFeatures.Holds.ShapeEdge;
                best.pruned = bestPruned;
                best.trianglesKeepingAll = keepingAll;
                return best;
            }

            LodLevel Freed(LodReducer.Pass pass, float allowance, int previous, bool mayFree)
            {
                var level = Strict(pass, allowance, previous, features.VertexFlags(pass.lockCorners), LodFeatures.Holds.None, LevelRuns);
                if (!mayFree || level.triangles <= pass.ceiling || level.limit != LodLimit.ShapeEdge) return level;
                // Corners are where shape edges meet: they go with them.
                var freed = Strict(pass, allowance, previous, features.VertexFlags(false, keepShapeEdges: false), LodFeatures.Holds.ShapeEdge, FreedRuns);
                if (freed.triangles >= level.triangles || freed.error > pass.error * Mathf.Max(1, allowance) * Slack)
                {
                    // Without its shape edges the level is no lighter: what held it then holds it still.
                    if (freed.limit != LodLimit.Tolerance && freed.limit != LodLimit.Ceiling) level.limit = freed.limit;
                    return level;
                }
                freed.shapeEdgesFreed = true;
                return freed;
            }

            /// <summary>
            /// What holds a level above its ceiling, found by trying: one run at the level's error
            /// for each kind of protected vertex let go (corners go with shape edges), then for each
            /// pair, then for all of them, until one is lighter by enough (<see cref="Holds"/>): where
            /// seams of two kinds meet, a vertex is locked by either, so one let go alone may take
            /// nothing away. The lightest release holds the level, and the level says how light it
            /// would be without it. When all of them together take only a few triangles away, the
            /// surface itself holds the level. The level itself is unchanged.
            /// </summary>
            void Explain(LodReducer.Pass pass, LodLevel level)
            {
                if (level.triangles <= level.ceiling || level.unreduced) return;
                var freed = level.released | (level.shapeEdgesFreed ? LodFeatures.Holds.ShapeEdge : LodFeatures.Holds.None);
                var kinds = new List<(LodLimit limit, LodFeatures.Holds hold)>();
                if ((freed & LodFeatures.Holds.ShapeEdge) == 0 && features.shapeEdges.Count > 0) kinds.Add((LodLimit.ShapeEdge, LodFeatures.Holds.ShapeEdge));
                if ((freed & LodFeatures.Holds.Uv0Seam) == 0 && features.uv0SeamEdges > 0) kinds.Add((LodLimit.Uv0Seam, LodFeatures.Holds.Uv0Seam));
                if ((freed & LodFeatures.Holds.Uv2Seam) == 0 && features.settings.uv2Seams == LodUv2Seams.Keep && features.uv2SeamEdges > 0) kinds.Add((LodLimit.Uv2Seam, LodFeatures.Holds.Uv2Seam));
                if ((freed & LodFeatures.Holds.ColorSeam) == 0 && features.colorSeamEdges > 0) kinds.Add((LodLimit.ColorSeam, LodFeatures.Holds.ColorSeam));
                if (features.materialEdges > 0) kinds.Add((LodLimit.MaterialBorder, LodFeatures.Holds.MaterialBorder));
                if (kinds.Count == 0) return;
                var trial = pass;
                trial.ceiling = level.ceiling;
                trial.error = pass.error * scale;
                trial.prune |= level.pruned;
                var stages = new List<List<int[]>> { new List<int[]>(), new List<int[]>(), new List<int[]>() };
                for (int a = 0; a < kinds.Count; a++)
                {
                    stages[0].Add(new[] { a });
                    for (int b = a + 1; b < kinds.Count; b++) stages[1].Add(new[] { a, b });
                }
                if (kinds.Count > 2)
                {
                    var all = new int[kinds.Count];
                    for (int k = 0; k < all.Length; k++) all[k] = k;
                    stages[2].Add(all);
                }
                bool littleGained = false;
                foreach (var stage in stages)
                {
                    int best = level.triangles;
                    int[] holder = null;
                    var without = Without(trial, freed, kinds, stage);
                    // The first of the lightest, in the order they stand in.
                    for (int t = 0; t < without.Length; t++)
                        if (without[t] < best) { best = without[t]; holder = stage[t]; }
                    if (holder == null) continue;
                    if (!Holds(level.triangles, best, level.ceiling)) { littleGained = true; continue; }
                    var held = LodFeatures.Holds.None;
                    foreach (int k in holder) held |= kinds[k].hold;
                    // Counted in triangles they hold it; let go for the ceiling, the level went past its error: that holds it.
                    if ((held & ~level.refused) == 0)
                    {
                        level.limit = LodLimit.Tolerance;
                        return;
                    }
                    level.limit = kinds[holder[0]].limit;
                    level.alsoHeldBy = holder.Length > 1 ? new LodLimit[holder.Length - 1] : null;
                    for (int k = 1; k < holder.Length; k++) level.alsoHeldBy[k - 1] = kinds[holder[k]].limit;
                    level.trianglesWithoutHold = best;
                    return;
                }
                // The same where nothing let go takes a triangle away and the level was tried without its seams already.
                if (littleGained || level.refused != LodFeatures.Holds.None) level.limit = LodLimit.Tolerance;
            }

            /// <summary>Trial runs at once at most: each works on a copy of the whole source.</summary>
            const int Trials = 4;

            // How many triangles a run leaves without each of the sets, on top of what is let go already.
            int[] Without(LodReducer.Pass trial, LodFeatures.Holds freed, List<(LodLimit limit, LodFeatures.Holds hold)> kinds, List<int[]> sets)
            {
                var triangles = new int[sets.Count];
                SideBySide(Enumerable.Range(0, sets.Count).ToArray(), Trials, cancel, t =>
                {
                    var release = freed;
                    foreach (int k in sets[t]) release |= kinds[k].hold;
                    bool corners = trial.lockCorners && (release & LodFeatures.Holds.ShapeEdge) == 0;
                    triangles[t] = reducer.Run(trial, features.VertexFlags(corners, release), cancel).triangles;
                });
                return triangles;
            }

            LodLevel Strict(LodReducer.Pass pass, float allowance, int previous, byte[] flags, LodFeatures.Holds released, int budget)
            {
                var free = Within(pass, flags, 1, pass.error, ref budget);
                if (free.within && free.outcome.triangles <= pass.ceiling)
                    return Finish(free, pass.ceiling, LodLimit.Tolerance, pass.error);
                // More error took nothing more away: the protected edges and seams hold the level, not the error.
                if (allowance > 1 && !free.saturated && budget > 0)
                {
                    float widest = pass.error * allowance;
                    var reached = Within(pass, flags, pass.ceiling, widest, ref budget);
                    if (reached.within && reached.outcome.triangles <= pass.ceiling)
                        return Finish(reached, pass.ceiling, LodLimit.Ceiling, pass.error);
                    if (free.outcome.triangles >= previous && previous > 1 && budget > 0)
                    {
                        var lighter = Within(pass, flags, previous - 1, widest, ref budget);
                        if (lighter.within && lighter.outcome.triangles < previous)
                            return Finish(lighter, pass.ceiling, Holding(features, free.outcome.indices, released), pass.error);
                    }
                }
                return Finish(free, pass.ceiling, Holding(features, free.outcome.indices, released), pass.error);
            }

            /// <summary>
            /// The first level within <paramref name="allowed"/> as measured: runs at a quarter of
            /// the error and less until one is; the source itself when none is. The runs go as light as
            /// their error lets them; the level is told by the ceiling it was asked for.
            /// </summary>
            internal LodLevel Verified(LodReducer.Pass pass, float allowed)
            {
                var flags = features.VertexFlags(pass.lockCorners);
                int ceiling = pass.ceiling;
                pass.ceiling = 1;
                float error = pass.error;
                for (int attempt = 0; attempt < Attempts; attempt++)
                {
                    error *= .25f;
                    pass.error = error;
                    var run = new Try { outcome = reducer.Run(pass, flags, cancel) };
                    run.measured = Measure(run.outcome, pass.prune);
                    if (run.measured <= allowed) return Finish(run, ceiling, Holding(features, run.outcome.indices), allowed);
                }
                var source = new Try { outcome = new LodReducer.Outcome { indices = features.workIndices, triangles = features.workIndices.Length / 3 } };
                var level = Finish(source, ceiling, LodLimit.Tolerance, allowed);
                level.unreduced = true;
                return level;
            }

            struct Try
            {
                public LodReducer.Outcome outcome;
                public float measured;
                public bool within;
                /// <summary>A run with more error made the level no lighter.</summary>
                public bool saturated;
            }

            /// <summary>
            /// The lightest run down to <paramref name="target"/> triangles whose measured error
            /// stays within <paramref name="limit"/>: past it, the error is scaled down by how
            /// far (the last time to half); well within it and short of the target, up once.
            /// None within: the last run, marked so.
            /// </summary>
            Try Within(LodReducer.Pass pass, byte[] flags, int target, float limit, ref int budget)
            {
                pass.ceiling = target;
                float error = limit * scale;
                Try best = default, last = default;
                int attempts = Mathf.Min(Attempts, budget);
                for (int attempt = 0; attempt < attempts; attempt++)
                {
                    budget--;
                    pass.error = error;
                    last.outcome = reducer.Run(pass, flags, cancel);
                    last.measured = Measure(last.outcome, pass.prune);
                    last.within = last.measured <= limit * Slack;
                    if (last.within)
                    {
                        if (best.within && last.outcome.triangles >= best.outcome.triangles) { best.saturated = true; break; }
                        best = last; scale = error / limit;
                        if (last.outcome.triangles <= target || last.measured > limit * .8f || last.outcome.error <= 0) break;
                        error *= Mathf.Min(2, limit / Mathf.Max(last.measured, 1e-9f) * .95f);
                    }
                    else
                    {
                        error *= Mathf.Clamp(limit / last.measured * .9f, .1f, .9f);
                        if (attempt == attempts - 2 && !best.within) error *= .5f;
                    }
                }
                return best.within ? best : last;
            }

            float Measure(LodReducer.Outcome outcome, bool piecesMayGo)
            {
                var mesh = reducer.Mesh(outcome);
                return distance.Measure(mesh.Positions(reducer.Surface), mesh.AllTriangles(), piecesMayGo);
            }

            LodLevel Finish(Try run, int ceiling, LodLimit limit, float tolerance)
            {
                var level = new LodLevel
                {
                    mesh = reducer.Mesh(run.outcome),
                    ceiling = ceiling, triangles = run.outcome.triangles, error = run.measured,
                    limit = limit, overTolerance = run.measured > tolerance * Slack, shapeEdges = features.shapeEdges.Count
                };
                level.shapeEdgesKept = KeptShapeEdges(features, run.outcome.indices);
                return level;
            }
        }

        /// <summary>
        /// What holds a level that stopped at its error: the kind of protected vertex most of
        /// the kept vertices are, or the surface itself when most are free.
        /// </summary>
        internal static LodLimit Holding(LodFeatures features, uint[] indices, LodFeatures.Holds released = LodFeatures.Holds.None)
        {
            var kept = new HashSet<int>();
            foreach (uint index in indices) kept.Add(features.workSlot[index]);
            int shape = 0, uv0 = 0, uv2 = 0, color = 0, material = 0, free = 0;
            bool shapeEdgesFree = (released & LodFeatures.Holds.ShapeEdge) != 0;
            bool uv0Held = (released & LodFeatures.Holds.Uv0Seam) == 0;
            bool uv2Held = features.settings.uv2Seams == LodUv2Seams.Keep && (released & LodFeatures.Holds.Uv2Seam) == 0;
            bool colorHeld = (released & LodFeatures.Holds.ColorSeam) == 0;
            foreach (int slot in kept)
            {
                var hold = features.slotHold[slot];
                if ((hold & LodFeatures.Holds.MaterialBorder) != 0) material++;
                else if (!shapeEdgesFree && (hold & LodFeatures.Holds.ShapeEdge) != 0) shape++;
                else if (uv0Held && (hold & LodFeatures.Holds.Uv0Seam) != 0) uv0++;
                else if (uv2Held && (hold & LodFeatures.Holds.Uv2Seam) != 0) uv2++;
                else if (colorHeld && (hold & LodFeatures.Holds.ColorSeam) != 0) color++;
                else free++;
            }
            var counts = new[] { (free, LodLimit.Tolerance), (shape, LodLimit.ShapeEdge), (uv0, LodLimit.Uv0Seam),
                (uv2, LodLimit.Uv2Seam), (color, LodLimit.ColorSeam), (material, LodLimit.MaterialBorder) };
            var most = counts[0];
            foreach (var entry in counts) if (entry.Item1 > most.Item1) most = entry;
            return most.Item2;
        }

        /// <summary>The source's shape edges the level keeps whole: both ends and the edge between them.</summary>
        static int KeptShapeEdges(LodFeatures features, LodMesh mesh)
        {
            // By the source vertices a level's stand for: the features' own first of each point.
            var workOf = new Dictionary<int, uint>();
            for (int w = 0; w < features.workSource.Length; w++) workOf[features.workSource[w]] = (uint)w;
            return KeptShapeEdges(features, Array.ConvertAll(mesh.AllTriangles(), v => workOf[mesh.vertexSource[v]]));
        }

        static int KeptShapeEdges(LodFeatures features, uint[] indices)
        {
            var edges = new HashSet<long>(PackedKeyComparer.Instance);
            for (int i = 0; i + 2 < indices.Length; i += 3)
                for (int k = 0; k < 3; k++)
                {
                    int a = features.workSlot[indices[i + k]], b = features.workSlot[indices[i + (k + 1) % 3]];
                    if (a == b) continue;
                    edges.Add(a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a);
                }
            int kept = 0;
            foreach (var (a, b) in features.shapeEdges)
                if (edges.Contains(((long)a << 32) | (uint)b)) kept++;
            return kept;
        }
    }
}
