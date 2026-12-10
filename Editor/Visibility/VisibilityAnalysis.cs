// VisibilityAnalysis.cs — which objects of a VisibilityScene the player can see from anywhere they can stand. Points
// are spread over each object's surface by area; a point is seen when a straight line from it to an eye on the NavMesh
// meets no blocking triangle on the way (and, unless back faces count, the eye is in front of its face). An object is
// judged by the share of its points seen from at least one eye. Pure data in and out: safe on a worker.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal enum VisibilityState { Hidden, MostlyHidden, Visible }

    internal sealed class VisibilityResult
    {
        public VisibilityTarget target;
        public VisibilityState state;
        public int samples, seen;
        // Hidden, and a place the player stands on is over it with no floor of a lower storey beneath it: sunk under the ground.
        public bool underGround;
        // The nearest eye that saw a point of it, metres; -1 when none did.
        public float nearestSeen = -1f;
        // The eyes (indices into the scene's eyes) a line of sight from one of its points reached, and, rendered on the GPU,
        // those whose views showed it (up to VisibilityRaster.EyesKept of them, spread over all); empty when nothing saw it.
        // Every eye a point reached is not tried: a point stops at the first, so the list is the eyes found, not all.
        public int[] seenFrom = Array.Empty<int>();
        public float Share => samples == 0 ? 0f : seen / (float)samples;
    }

    /// <summary>Progress of a run, written by the worker and read by the tab.</summary>
    internal sealed class VisibilityProgress
    {
        public volatile string stage = "";
        public int done, total;
        public long rays;
        // Of those, the ones a recent blocker answered without the scene's tree, and the ones cast for objects found hidden.
        public long blockerHits, hiddenRays;
        // Seconds spent rendering the views and casting the rays.
        public double renderSeconds, castSeconds;
        // Seconds spent building the tree of the blocking triangles (Embree's scene or TriangleBvh).
        public double buildSeconds;
        // Objects whose lines ran in the Burst kernel, and those where it fell back to its managed copy (an object with no line
        // in reach is in neither).
        public int burstObjects, burstManaged;
        // Whether the run's lines ran in Embree (the meshlab-rays plugin), else whether it had the Burst kernel (com.unity.burst
        // in the project, its compilation on).
        public bool embreeOn, burstOn;
        // Objects no rendered view showed, confirmed hidden by checking every eye in reach.
        public int byRender;
        // Of those, the ones called hidden from their nearest eyes alone (VisibilitySettings.trustViews).
        public int trustedHidden;
        public float Fraction => total <= 0 ? 0f : Mathf.Clamp01(done / (float)total);
    }

    internal static class VisibilityAnalysis
    {
        // An eye stays this far under a ceiling it would be in.
        const float CeilingGap = .1f;

        /// <summary>
        /// render, when given, renders the views from the eyes (on the main thread: VisibilityRaster) and blocks until they
        /// are done; null from it means the GPU could not, and every line of sight is a ray.
        /// </summary>
        public static List<VisibilityResult> Run(VisibilityScene scene, VisibilitySettings settings, VisibilityProgress progress, CancellationToken cancel,
            Func<Vector3[], CancellationToken, VisibilitySeen> render = null)
        {
            progress.stage = "Indexing the scene's triangles";
            // Embree (meshlab-rays) when the plugin loads, else TriangleBvh for the Burst kernel or the C# loop.
            // Released when the run ends: Parallel.For returns (or throws) only after every query is over.
            var buildClock = System.Diagnostics.Stopwatch.StartNew();
            using var bvh = TriangleRays.Build(scene.vertices, scene.occluders, scene.clip, cancel);
            progress.buildSeconds = buildClock.Elapsed.TotalSeconds;
            cancel.ThrowIfCancellationRequested();

            progress.stage = "Placing the eyes";
            var eyes = Eyes(scene.ground, settings, bvh, cancel);
            scene.eyes = eyes;

            VisibilitySeen seen = null;
            if (render != null && eyes.Length > 0)
            {
                progress.stage = "Rendering the views from the eyes";
                progress.done = 0;
                progress.total = eyes.Length;
                var renderClock = System.Diagnostics.Stopwatch.StartNew();
                seen = render(eyes, cancel);
                progress.renderSeconds = renderClock.Elapsed.TotalSeconds;
                cancel.ThrowIfCancellationRequested();
            }

            progress.stage = "Casting rays";
            progress.embreeOn = bvh.Native;
            progress.burstOn = !bvh.Native && VisibilityRayAcceleration.Kernel != null;
            progress.done = 0;
            progress.total = scene.targets.Count;
            var results = new VisibilityResult[scene.targets.Count];
            var options = new ParallelOptions { CancellationToken = cancel };
            var castClock = System.Diagnostics.Stopwatch.StartNew();
            Parallel.For(0, scene.targets.Count, options, i =>
            {
                results[i] = Judge(i, scene, eyes, seen, settings, bvh, progress, cancel);
                Interlocked.Increment(ref progress.done);
            });
            progress.castSeconds = castClock.Elapsed.TotalSeconds;

            foreach (var result in results)
            {
                cancel.ThrowIfCancellationRequested();
                if (result.state == VisibilityState.Hidden)
                    result.underGround = scene.floor != null
                        ? Under(result.target.bounds, scene.floor, scene.floorSpacing * .5f)
                        : Under(result.target.bounds, scene.ground, scene.spacingUsed * .5f);
            }
            return new List<VisibilityResult>(results);
        }

        // Standing, crouching (when lower than standing) and at the top of a jump; a height already in the list is left out.
        internal static List<float> EyeHeights(VisibilitySettings settings)
        {
            float stand = Mathf.Max(.05f, settings.eyeHeight);
            var heights = new List<float> { stand };
            if (settings.crouchEyeHeight > .05f && settings.crouchEyeHeight < stand - .01f)
                heights.Add(settings.crouchEyeHeight);
            if (settings.jumpHeight > .01f)
                heights.Add(stand + settings.jumpHeight);
            return heights;
        }

        // An eye at each height over each place, lowered under a ceiling that is closer.
        internal static Vector3[] Eyes(Vector3[] ground, VisibilitySettings settings, TriangleRays bvh, CancellationToken cancel = default)
        {
            var heights = EyeHeights(settings);
            var eyes = new Vector3[ground.Length * heights.Count];
            for (int g = 0; g < ground.Length; g++)
            {
                if ((g & 255) == 0) cancel.ThrowIfCancellationRequested();
                var start = ground[g] + Vector3.up * .05f;
                for (int h = 0; h < heights.Count; h++)
                {
                    float height = heights[h];
                    var hit = bvh.Raycast(start, Vector3.up, height);
                    float lift = hit.triangleIndex >= 0 ? Mathf.Max(.05f, hit.t - CeilingGap) : height - .05f;
                    eyes[g * heights.Count + h] = start + Vector3.up * lift;
                }
            }
            return eyes;
        }

        // The views showed nothing of an object narrower than this many pixels from its nearest eye only by chance: it falls
        // between their pixels.
        const float ReliablePixels = 3f;

        static VisibilityResult Judge(int index, VisibilityScene scene, Vector3[] eyes, VisibilitySeen seen, VisibilitySettings settings, TriangleRays bvh,
            VisibilityProgress progress, CancellationToken cancel)
        {
            var target = scene.targets[index];
            var result = new VisibilityResult { target = target, state = VisibilityState.Hidden };
            var (points, normals) = Samples(target.triangles, scene.vertices, Mathf.Max(1, settings.samplesPerObject), index);
            result.samples = points.Length;
            if (points.Length == 0) return result;

            // Eyes in reach of the object, the nearest first: a visible object is usually seen from close by.
            float maxDistance = settings.maxDistance > 0f ? settings.maxDistance : float.MaxValue;
            float radius = target.bounds.extents.magnitude;
            var centre = target.bounds.center;
            // The rendered views choose which eyes to try first. A missing pixel is not proof of occlusion: even a large
            // object can be seen only through a subpixel gap from a distant eye. Unshown objects start with nearby eyes;
            // if none sees a sample, the remaining eyes must be tried before the object can be called hidden.
            int[] shownFrom = seen?.eyes[index];
            bool unshown = seen != null && shownFrom == null && !target.seeThrough && !Narrow(target.bounds, eyes, maxDistance, seen.pixelAngle);
            if (unshown) shownFrom = NearestEyes(eyes, centre, radius, maxDistance, VerifyEyes, cancel);
            // Its glass or open door was not drawn: the eyes that see only that part are in no list, so it takes them all.
            if (target.seeThrough) shownFrom = null;
            long rays = 0;
            float nearest = float.MaxValue;
            // The kernel chosen once for the run (Run), so every object of it runs its lines the same way.
            var from = new Sightings(points.Length) { kernel = progress.burstOn ? VisibilityRayAcceleration.sees : null };
            result.seen = Cast(points, normals, eyes, shownFrom, centre, radius, maxDistance, settings.backFaces, bvh, cancel, ref rays, ref nearest, from);
            // Both the nearest-eye prefix and the rendered-eye reservoir are incomplete. When neither reaches a sample,
            // continue with the other eyes without casting any of the prefix's rays twice. Positive results keep their
            // sampled share; a Hidden result has the same eye coverage as rays alone.
            bool shown = seen != null && !unshown && shownFrom != null;
            // Trust the views: an object none of them showed is hidden once its nearest eyes see none of its points.
            bool trusted = unshown && settings.trustViews;
            if (result.seen == 0 && !trusted && shownFrom != null && shownFrom.Length < eyes.Length)
                result.seen = Cast(points, normals, eyes, null, centre, radius, maxDistance, settings.backFaces, bvh, cancel,
                    ref rays, ref nearest, from, shownFrom);
            result.state = result.seen == 0 ? VisibilityState.Hidden
                : result.Share < settings.mostlyHiddenShare ? VisibilityState.MostlyHidden : VisibilityState.Visible;
            // A view showed a pixel of it that no point of it reached: a sliver may show.
            if (result.seen == 0 && shown && Sliver(target, scene.vertices, eyes, shownFrom, maxDistance, settings.backFaces, bvh, cancel, ref rays, ref nearest, from))
                result.state = VisibilityState.MostlyHidden;
            // The places that saw it: the eyes its rays reached and, confirmed by a line of sight, those whose views showed it
            // (the views' own list: an object with glass keeps it, though its rays took every eye).
            // Those rays only mark the places, they judge nothing: they are kept out of the run's ray count, which measures the
            // judgement. A point that missed every eye of a pass is not tried again: that pass took the views' eyes in reach.
            Interlocked.Add(ref progress.blockerHits, from.blockerHits);
            if (from.called && from.managed) Interlocked.Increment(ref progress.burstManaged);
            else if (from.called) Interlocked.Increment(ref progress.burstObjects);
            if (result.state != VisibilityState.Hidden)
                result.seenFrom = SeenFrom(Confirm(seen?.eyes[index], from, (points, normals), eyes, settings, bvh, cancel));
            // The nearest sight stays the judgement's, as a run without views finds it: the places marked can be nearer.
            Interlocked.Add(ref progress.rays, rays);
            if (result.state == VisibilityState.Hidden) Interlocked.Add(ref progress.hiddenRays, rays);
            if (nearest < float.MaxValue) result.nearestSeen = nearest;
            if (unshown && result.seen == 0) Interlocked.Increment(ref progress.byRender);
            if (trusted && result.seen == 0) Interlocked.Increment(ref progress.trustedHidden);
            return result;
        }

        // What an object's rays found: the eyes they reached, and its points that reached none of the eyes they tried. A
        // missed point was tried from every eye of the rendered views in reach (the first pass takes those, or every eye).
        // blockers: the triangles that blocked its lines lately, tried before the scene's tree (the walls, floor and ceiling
        // around a hidden object block nearly all of them); blockerHits: the lines they answered.
        internal sealed class Sightings
        {
            public readonly HashSet<int> eyes = new HashSet<int>();
            public readonly bool[] missed;
            public readonly int[] blockers = Blockers();
            public long blockerHits;
            // The Burst kernel its lines run in (null: the managed loop), and whether it ever fell back to managed code.
            public VisibilityRayAcceleration.SeesFunc kernel;
            public bool called, managed;

            public Sightings(int samples) { missed = new bool[samples]; }

            // How many recent blockers an object keeps: a room's walls, floor and ceiling, a few triangles each.
            const int RecentBlockers = 16;

            static int[] Blockers()
            {
                var recent = new int[RecentBlockers];
                for (int i = 0; i < recent.Length; i++) recent[i] = -1;
                return recent;
            }
        }

        // Adds to the sightings' eyes those of the rendered views (null: none) that a line of sight from one of the object's
        // points reaches, as the analysis counts one: within the view distance, in front of its face unless back faces count.
        // A view's pixel alone is not enough: the views draw back faces, and a view's corner reaches past the view distance.
        // The points that missed are not tried again.
        internal static HashSet<int> Confirm(int[] rendered, Sightings sight, (Vector3[] points, Vector3[] normals) samples,
            Vector3[] eyes, VisibilitySettings settings, TriangleRays bvh, CancellationToken cancel)
        {
            if (rendered == null) return sight.eyes;
            foreach (int e in rendered)
            {
                cancel.ThrowIfCancellationRequested();
                if (!sight.eyes.Contains(e) && Reaches(e, sight, samples, eyes, settings, bvh, cancel)) sight.eyes.Add(e);
            }
            return sight.eyes;
        }

        // Whether a line of sight from one of the points (but those the sightings say missed; null: none) reaches the eye.
        internal static bool Reaches(int eye, Sightings sight, (Vector3[] points, Vector3[] normals) samples, Vector3[] eyes,
            VisibilitySettings settings, TriangleRays bvh, CancellationToken cancel)
        {
            float maxDistance = settings.maxDistance > 0f ? settings.maxDistance : float.MaxValue;
            var only = new[] { eye };
            long rays = 0;
            float nearest = float.MaxValue;
            for (int s = 0; s < samples.points.Length; s++)
            {
                if (sight != null && sight.missed[s]) continue;
                if (Sees(samples.points[s], samples.normals[s], eyes, only, maxDistance, settings.backFaces, bvh, cancel,
                    ref rays, ref nearest, sight))
                    return true;
            }
            return false;
        }

        // The eyes in ascending order.
        internal static int[] SeenFrom(HashSet<int> eyes)
        {
            var sorted = new int[eyes.Count];
            eyes.CopyTo(sorted);
            Array.Sort(sorted);
            return sorted;
        }

        // Faces of an object a view showed that are tried for a sliver, the nearest to the eyes that showed it first.
        const int SliverFaces = 1024;

        // Whether an object a view showed, though none of its points reached an eye, shows a sliver. Back faces counting, the
        // view's pixel is enough (a view draws a back as well as a front), from an eye in reach: a view's corner reaches past
        // the view distance. Otherwise its points missed it or the view showed only a back: points on each of its faces (a
        // corner of a large object out of the ground, its points all on the buried rest) are tried from the eyes that showed
        // it, and only a front reached counts. A wrong "never seen" turns off what the player sees.
        static bool Sliver(VisibilityTarget target, Vector3[] vertices, Vector3[] eyes, int[] shownFrom, float maxDistance, bool backFaces,
            TriangleRays bvh, CancellationToken cancel, ref long rays, ref float nearest, Sightings from)
        {
            if (backFaces) return InReach(target.bounds, eyes, shownFrom, maxDistance);
            var sorted = Nearest(eyes, shownFrom, target.bounds.center, target.bounds.extents.magnitude, maxDistance, cancel, null);
            if (sorted.Length == 0) return false;
            var (points, normals) = FacePoints(target.triangles, vertices, SliverFaces, eyes, sorted);
            for (int s = 0; s < points.Length; s++)
            {
                if ((s & 7) == 0) cancel.ThrowIfCancellationRequested();
                if (Sees(points[s], normals[s], eyes, sorted, maxDistance, false, bvh, cancel, ref rays, ref nearest, from)) return true;
            }
            return false;
        }

        // Where on a face its points lie, as weights of its corners: the middle, and one towards each corner.
        static readonly Vector3[] FaceWeights =
        {
            new Vector3(1f / 3f, 1f / 3f, 1f / 3f), new Vector3(.7f, .15f, .15f), new Vector3(.15f, .7f, .15f), new Vector3(.15f, .15f, .7f),
        };

        // How many of the eyes (the nearest to the object first) choose the faces of an object with more than the limit.
        const int FaceChoiceEyes = 16;

        // Points on every face of the triangles with an area, with their faces' normals. More faces than the limit: the limit
        // nearest to the first of the eyes (a part that shows is usually the part towards whoever sees it).
        internal static (Vector3[] points, Vector3[] normals) FacePoints(int[] triangles, Vector3[] vertices, int limit, Vector3[] eyes, int[] toward)
        {
            int faces = triangles.Length / 3;
            var chosen = new int[faces];
            for (int f = 0; f < faces; f++) chosen[f] = f;
            if (faces > limit && toward != null && toward.Length > 0)
            {
                int near = Math.Min(FaceChoiceEyes, toward.Length);
                var keys = new float[faces];
                for (int f = 0; f < faces; f++)
                {
                    var centre = (vertices[triangles[f * 3]] + vertices[triangles[f * 3 + 1]] + vertices[triangles[f * 3 + 2]]) / 3f;
                    float best = float.MaxValue;
                    for (int e = 0; e < near; e++) best = Mathf.Min(best, (eyes[toward[e]] - centre).sqrMagnitude);
                    keys[f] = best;
                }
                Array.Sort(keys, chosen);
            }
            int taken = Math.Min(faces, Math.Max(1, limit));
            var points = new List<Vector3>(taken * FaceWeights.Length);
            var normals = new List<Vector3>(points.Capacity);
            for (int i = 0; i < taken; i++)
            {
                int f = chosen[i];
                Vector3 a = vertices[triangles[f * 3]], b = vertices[triangles[f * 3 + 1]], c = vertices[triangles[f * 3 + 2]];
                var normal = Vector3.Cross(b - a, c - a);
                if (normal.sqrMagnitude < 1e-12f) continue;
                normal.Normalize();
                foreach (var w in FaceWeights)
                {
                    points.Add(a * w.x + b * w.y + c * w.z);
                    normals.Add(normal);
                }
            }
            return (points.ToArray(), normals.ToArray());
        }

        // How many points reach one of the eyes (all of them when which is null), the nearest first; the nearest sight kept.
        // except contains eyes already tried for every sample by a pass that saw nothing. The eyes reached and the points that
        // reached none go into from.
        static int Cast(Vector3[] points, Vector3[] normals, Vector3[] eyes, int[] which, Vector3 centre, float radius, float maxDistance,
            bool backFaces, TriangleRays bvh, CancellationToken cancel, ref long rays, ref float nearest, Sightings from, int[] except = null)
        {
            var sorted = Nearest(eyes, which, centre, radius, maxDistance, cancel, except);
            int seen = 0;
            for (int s = 0; s < points.Length; s++)
            {
                if ((s & 7) == 0) cancel.ThrowIfCancellationRequested();
                if (Sees(points[s], normals[s], eyes, sorted, maxDistance, backFaces, bvh, cancel, ref rays, ref nearest, from)) seen++;
                else if (from != null) from.missed[s] = true;
            }
            return seen;
        }

        // The eyes in reach of the bounds' sphere, the nearest first.
        static int[] Nearest(Vector3[] eyes, int[] which, Vector3 centre, float radius, float maxDistance,
            CancellationToken cancel, int[] except)
        {
            int candidates = which?.Length ?? eyes.Length;
            var order = new List<int>(Math.Min(candidates, 4096));
            var distance = new List<float>(order.Capacity);
            var tried = except == null ? null : new HashSet<int>(except);
            for (int c = 0; c < candidates; c++)
            {
                if ((c & 255) == 0) cancel.ThrowIfCancellationRequested();
                int e = which != null ? which[c] : c;
                if (tried != null && tried.Contains(e)) continue;
                float d = Vector3.Distance(eyes[e], centre);
                if (d - radius > maxDistance) continue;
                order.Add(e);
                distance.Add(d);
            }
            var keys = distance.ToArray();
            var sorted = order.ToArray();
            Array.Sort(keys, sorted);
            return sorted;
        }

        // Whether a straight line from the point reaches one of the eyes, in front of its face unless back faces count; the eye
        // it reached goes into from, whose recent blockers are tried first (null: none).
        static bool Sees(Vector3 p, Vector3 n, Vector3[] eyes, int[] sorted, float maxDistance, bool backFaces, TriangleRays bvh,
            CancellationToken cancel, ref long rays, ref float nearest, Sightings from)
        {
            if (bvh.Native) return SeesNative(p, n, eyes, sorted, maxDistance, backFaces, bvh, cancel, ref rays, ref nearest, from);
            if (from?.kernel != null)
                return SeesInKernel(new VisibilityRayAcceleration.Query { point = p, normal = n, maxDistance = maxDistance, backFaces = backFaces },
                    eyes, sorted, bvh, cancel, ref rays, ref nearest, from);
            for (int i = 0; i < sorted.Length; i++)
            {
                if ((i & 255) == 0) cancel.ThrowIfCancellationRequested();
                int e = sorted[i];
                if (!VisibilityLine.Cast(p, n, eyes[e], maxDistance, backFaces, out var start, out var direction, out float reach, out float length))
                    continue;
                rays++;
                bool blocked = from != null
                    ? bvh.Managed.Occluded(start, direction, reach, from.blockers, ref from.blockerHits)
                    : bvh.Managed.Occluded(start, direction, reach);
                if (blocked) continue;
                nearest = Mathf.Min(nearest, length);
                from?.eyes.Add(e);
                return true;
            }
            return false;
        }

        // Sees, its lines in Embree: the same eyes in the same order, each line one occlusion query (no recent blockers: the
        // plugin's tree answers a blocked line about as fast as a cache of them would).
        static bool SeesNative(Vector3 p, Vector3 n, Vector3[] eyes, int[] sorted, float maxDistance, bool backFaces, TriangleRays bvh,
            CancellationToken cancel, ref long rays, ref float nearest, Sightings from)
        {
            for (int i = 0; i < sorted.Length; i++)
            {
                if ((i & 1023) == 0) cancel.ThrowIfCancellationRequested();
                int e = sorted[i];
                if (!VisibilityLine.Cast(p, n, eyes[e], maxDistance, backFaces, out var start, out var direction, out float reach, out float length))
                    continue;
                rays++;
                if (bvh.Occluded(start, direction, reach)) continue;
                nearest = Mathf.Min(nearest, length);
                from?.eyes.Add(e);
                return true;
            }
            return false;
        }

        // Eyes a kernel takes at once: the run's cancellation is checked between slices.
        const int KernelSlice = 4096;

        // Sees, its lines in the Burst kernel: the same eyes in the same order, the same answer.
        static bool SeesInKernel(VisibilityRayAcceleration.Query query, Vector3[] eyes, int[] sorted, TriangleRays bvh,
            CancellationToken cancel, ref long rays, ref float nearest, Sightings from)
        {
            for (int start = 0; start < sorted.Length; start += KernelSlice)
            {
                cancel.ThrowIfCancellationRequested();
                query.start = start;
                query.count = Math.Min(KernelSlice, sorted.Length - start);
                var answer = from.kernel(bvh.Managed, eyes, sorted, from.blockers, in query);
                from.called = true;
                rays += answer.rays;
                from.blockerHits += answer.hits;
                if (!answer.native) from.managed = true;
                if (answer.eye < 0) continue;
                nearest = Mathf.Min(nearest, answer.length);
                from.eyes.Add(answer.eye);
                return true;
            }
            return false;
        }

        static bool InReach(Bounds bounds, Vector3[] eyes, int[] which, float maxDistance)
        {
            foreach (int e in which)
                if (maxDistance >= float.MaxValue || bounds.SqrDistance(eyes[e]) <= maxDistance * maxDistance) return true;
            return false;
        }

        // The first eyes to try for an object no view showed, not a limit on proving that it is hidden.
        const int VerifyEyes = 256;

        // Up to count eyes in reach of the bounds' sphere, nearest first not needed (the caller sorts): a bounded max-heap.
        static int[] NearestEyes(Vector3[] eyes, Vector3 centre, float radius, float maxDistance, int count, CancellationToken cancel)
        {
            var heap = new int[count];
            var keys = new float[count];
            int n = 0;
            for (int e = 0; e < eyes.Length; e++)
            {
                if ((e & 255) == 0) cancel.ThrowIfCancellationRequested();
                float d = (eyes[e] - centre).sqrMagnitude;
                float reach = maxDistance + radius;
                if (maxDistance < float.MaxValue && d > reach * reach) continue;
                if (n < count)
                {
                    int i = n++;
                    heap[i] = e;
                    keys[i] = d;
                    while (i > 0)
                    {
                        int p = (i - 1) / 2;
                        if (keys[p] >= keys[i]) break;
                        Swap(heap, keys, p, i);
                        i = p;
                    }
                }
                else if (d < keys[0])
                {
                    heap[0] = e;
                    keys[0] = d;
                    int i = 0;
                    while (true)
                    {
                        int l = i * 2 + 1, r = l + 1, top = i;
                        if (l < n && keys[l] > keys[top]) top = l;
                        if (r < n && keys[r] > keys[top]) top = r;
                        if (top == i) break;
                        Swap(heap, keys, top, i);
                        i = top;
                    }
                }
            }
            Array.Resize(ref heap, n);
            return heap;
        }

        static void Swap(int[] heap, float[] keys, int a, int b)
        {
            (heap[a], heap[b]) = (heap[b], heap[a]);
            (keys[a], keys[b]) = (keys[b], keys[a]);
        }

        // Whether an object is narrower than ReliablePixels from its nearest eye in reach: its middle side (a pipe's width, a
        // plate's breadth) against the angle of a pixel.
        static bool Narrow(Bounds bounds, Vector3[] eyes, float maxDistance, float pixelAngle)
        {
            var size = bounds.size;
            float a = size.x, b = size.y, c = size.z;
            float middle = Mathf.Max(Mathf.Min(a, b), Mathf.Min(Mathf.Max(a, b), c));
            float nearest = float.MaxValue;
            foreach (var eye in eyes)
                nearest = Mathf.Min(nearest, Mathf.Sqrt(bounds.SqrDistance(eye)));
            if (nearest > maxDistance) return false;
            return middle < ReliablePixels * pixelAngle * Mathf.Max(nearest, Near);
        }

        const float Near = .05f;

        // Points spread over the triangles by area (seeded by the object, so a run repeats), with their faces' normals.
        internal static (Vector3[] points, Vector3[] normals) Samples(int[] triangles, Vector3[] vertices, int count, int seed)
        {
            int faces = triangles.Length / 3;
            var cumulative = new double[faces];
            double total = 0;
            for (int f = 0; f < faces; f++)
            {
                Vector3 a = vertices[triangles[f * 3]], b = vertices[triangles[f * 3 + 1]], c = vertices[triangles[f * 3 + 2]];
                total += Vector3.Cross(b - a, c - a).magnitude * .5;
                cumulative[f] = total;
            }
            if (faces == 0 || total <= 1e-12)
                return (Array.Empty<Vector3>(), Array.Empty<Vector3>());

            var random = new SampleSequence(unchecked((uint)seed * 7919u + 17u));
            var points = new Vector3[count];
            var normals = new Vector3[count];
            for (int s = 0; s < count; s++)
            {
                // Stratified along the cumulative area: every part of a large object gets its share.
                double pick = (s + random.Next()) / count * total;
                int f = Array.BinarySearch(cumulative, pick);
                if (f < 0) f = ~f;
                f = Math.Min(f, faces - 1);
                Vector3 a = vertices[triangles[f * 3]], b = vertices[triangles[f * 3 + 1]], c = vertices[triangles[f * 3 + 2]];
                float r1 = Mathf.Sqrt((float)random.Next()), r2 = (float)random.Next();
                points[s] = a * (1f - r1) + b * (r1 * (1f - r2)) + c * (r1 * r2);
                normals[s] = Vector3.Cross(b - a, c - a).normalized;
            }
            return (points, normals);
        }

        // A repeatable sequence in [0, 1) for spreading points (xorshift32): no security role, only the same points on every run.
        struct SampleSequence
        {
            uint state;
            public SampleSequence(uint seed) { state = seed == 0 ? 0x9E3779B9u : seed; }

            public double Next()
            {
                state ^= state << 13;
                state ^= state >> 17;
                state ^= state << 5;
                return state / 4294967296.0;
            }
        }

        // Whether the object is under the ground: a place the player stands on is above it, within its outline on the ground
        // (widened by half the places' spacing, so a small object between two places is not missed), and none of those places
        // is a floor under another floor of the same column with the object standing over it. An object hidden on a building's
        // lower storey has its storey's floor below and the upper one above; one sunk under the ground, even on a slope (one
        // place per column), has no floor beneath it, and a floor inside its height (a large buried object around a basement)
        // is not one it stands on.
        internal static bool Under(Bounds bounds, Vector3[] ground, float margin)
        {
            Vector3 min = bounds.min, max = bounds.max;
            // The columns of the places over it, so each place under its top is one lookup (a slope under a large object holds
            // thousands of each).
            var above = new HashSet<(int, int)>();
            var below = new List<Vector3>();
            foreach (var g in ground)
            {
                if (g.x < min.x - margin || g.x > max.x + margin || g.z < min.z - margin || g.z > max.z + margin) continue;
                if (g.y > max.y + AboveGap) above.Add(Column(g));
                else if (g.y < max.y && g.y <= min.y + FloorReach) below.Add(g);
            }
            if (above.Count == 0) return false;
            foreach (var floor in below)
                if (above.Contains(Column(floor))) return false;
            return true;
        }

        // How far over an object's top a place stands to be over it, metres.
        const float AboveGap = .05f;
        // How far over an object's bottom a floor beneath it may lie (the NavMesh floats over the floor, an object sinks into
        // it), metres.
        const float FloorReach = .5f;
        // Places of one grid column (two floors of a building) share x and z exactly; a column is keyed to this, metres.
        const float SameColumn = 1e-3f;

        static (int, int) Column(Vector3 place) => (Mathf.RoundToInt(place.x / SameColumn), Mathf.RoundToInt(place.z / SameColumn));
    }
}
