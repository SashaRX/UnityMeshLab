using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// A model's triangle limit over the parts of its collider. A part made as a proxy can give triangles: its
    /// tolerance loosened in small steps up to <see cref="MostLoosen"/> times, past which the collider is no
    /// longer the part's. Every other part (a hull, a compound, a wrap, a LOD) counts as it is.
    /// Over the limit the proxies are loosened one step at a time, each time the one that gives the most
    /// triangles for the distance it adds between the collider and the model, until the model fits or none
    /// can give more; then a part loosened further than the limit needed is taken back. The result says what
    /// the model came to: a limit that cannot be met is said, never met by a collider that left its model.
    /// Pure data, safe on a worker.
    /// </summary>
    internal static class CollisionBudget
    {
        /// <summary>A part of the model's collider.</summary>
        internal sealed class Part
        {
            /// <summary>The part's geometry and the settings its proxy was made with; null for a part that is no proxy.</summary>
            internal Vector3[] positions;
            internal int[] indices;
            internal CollisionProxy.Settings settings;
            /// <summary>The part's proxy as it was made; after <see cref="Fit"/>, the one to keep.</summary>
            internal CollisionProxy.Result proxy;
            /// <summary>The triangles of a part that is no proxy.</summary>
            internal int triangles;
            /// <summary>Set by <see cref="Fit"/>: the proxy kept is one loosened for the model's limit.</summary>
            internal bool loosened;
            /// <summary>
            /// The part's proxy at each step of its tolerance, as far as a fit built them: given back to the next fit
            /// of the same part (the same geometry and settings), which then builds only the steps missing. A fit
            /// under another limit asks for the same steps, so moving the model's limit makes nothing again.
            /// </summary>
            internal CollisionProxy.Result[] steps;

            internal int Triangles => proxy != null ? proxy.triangles : triangles;
            internal bool Gives => proxy != null && proxy.ok && positions != null && indices != null;
        }

        internal sealed class Result
        {
            /// <summary>The limit, the triangles of the parts as they were made and as they are kept.</summary>
            internal int limit, before, after;
            /// <summary>Parts whose proxy was loosened.</summary>
            internal int loosened;
            internal bool Over => limit > 0 && after > limit;
        }

        /// <summary>
        /// How many times its tolerance a part is loosened to for the model's limit, at most. Less than a part's
        /// own Max Triangles may raise it to (<see cref="CollisionProxy.MaxLoosen"/>): measured on real models,
        /// a tube still is a tube here, and a little further its loop closes into a plate.
        /// </summary>
        internal const float MostLoosen = 1.75f;

        // The steps a part's tolerance is loosened by, as multiples of it: four even ones up to the most.
        static readonly float[] Steps = MakeSteps(4);

        static float[] MakeSteps(int count)
        {
            var steps = new float[count];
            for (int i = 0; i < count; i++) steps[i] = Mathf.Pow(MostLoosen, (i + 1f) / count);
            return steps;
        }

        // A proxy on its way through the steps: the ones taken so far (the first as it was made), the next one,
        // and the part's proxy at each step, all built before the fit picks (BuildSteps).
        sealed class Giving
        {
            internal Part part;
            internal List<CollisionProxy.Result> taken = new List<CollisionProxy.Result>();
            internal CollisionProxy.Result next;
            internal int step;
            // The part's mesh as the proxy reads it, read once for all its steps.
            internal CollisionProxy.Source source;
            // The proxy at each of the steps; null for a step at or under the tolerance the part was made at.
            internal CollisionProxy.Result[] steps = new CollisionProxy.Result[Steps.Length];
            internal CollisionProxy.Result Now => taken[taken.Count - 1];
        }

        /// <summary>Loosens the parts' proxies until the model is within the limit, 0 for none.</summary>
        internal static Result Fit(int limit, IReadOnlyList<Part> parts, CancellationToken cancel = default, Action<float> progress = null, float most = MostLoosen)
        {
            var result = new Result { limit = limit };
            foreach (var part in parts) result.before += part.Triangles;
            result.after = result.before;
            if (limit <= 0 || result.before <= limit) { progress?.Invoke(1f); return result; }

            var giving = new List<Giving>();
            foreach (var part in parts)
            {
                if (!part.Gives) continue;
                var one = new Giving { part = part };
                if (part.steps != null && part.steps.Length == Steps.Length) one.steps = (CollisionProxy.Result[])part.steps.Clone();
                one.taken.Add(part.proxy);
                giving.Add(one);
            }
            BuildSteps(giving, most, cancel, progress);
            int total = result.before;
            var order = new List<Giving>();
            while (total > limit)
            {
                Giving best = null;
                float bestWorth = 0;
                foreach (var one in giving)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (one.next == null && !Next(one, most)) continue;
                    // Triangles given for each unit the collider may stand further from the model.
                    float worth = (one.Now.triangles - one.next.triangles) / Mathf.Max(one.next.raisedTo - one.Now.raisedTo, 1e-9f);
                    if (worth <= bestWorth) continue;
                    best = one;
                    bestWorth = worth;
                }
                if (best == null) break;
                total -= best.Now.triangles - best.next.triangles;
                best.taken.Add(best.next);
                best.next = null;
                order.Remove(best);
                order.Add(best);
                progress?.Invoke(BuiltShare + (1 - BuiltShare) * Mathf.Clamp01((result.before - total) / (float)(result.before - limit)));
            }

            // The last step may have given more than the limit asked for: the parts loosened first are taken
            // back as far as the model still fits.
            if (total <= limit)
                foreach (var one in order)
                {
                    for (int level = 0; level < one.taken.Count - 1; level++)
                    {
                        int with = total - one.Now.triangles + one.taken[level].triangles;
                        if (with > limit) continue;
                        total = with;
                        one.taken.RemoveRange(level + 1, one.taken.Count - level - 1);
                        break;
                    }
                }

            foreach (var one in giving)
            {
                if (one.taken.Count == 1) continue;
                one.part.proxy = one.Now;
                one.part.loosened = true;
                result.loosened++;
            }
            result.after = total;
            progress?.Invoke(1f);
            return result;
        }

        // Of the fit's progress, the share the steps' builds take: they are nearly all of its time.
        const float BuiltShare = .9f;

        /// <summary>
        /// Every part's proxy at every step past the tolerance it was made at, built on the pool's threads before
        /// the fit picks among them. The pick then only compares: what one after another took a build per step
        /// taken runs on all the cores at once. A step built and never taken is the price; each build is the same
        /// as it would be alone (the part's read mesh is only read), so the fit comes to what it came to before.
        /// </summary>
        static void BuildSteps(List<Giving> giving, float most, CancellationToken cancel, Action<float> progress)
        {
            var wanted = new List<(Giving one, int step)>();
            foreach (var one in giving)
            {
                float at = AtStep(one.Now);
                for (int step = 0; step < Steps.Length && Steps[step] <= most * 1.0001f; step++)
                    if (Steps[step] > at * 1.01f && one.steps[step] == null) wanted.Add((one, step));
            }
            var read = new List<Giving>();
            foreach (var (one, _) in wanted) if (!read.Contains(one)) read.Add(one);
            CollisionShapes.Each(read.Count, cancel, r => read[r].source = CollisionProxy.Read(read[r].part.positions, read[r].part.indices, cancel));
            var builds = wanted.FindAll(b => b.one.source.error == null);
            int done = 0;
            var gate = new object();
            CollisionShapes.Each(builds.Count, cancel, b =>
            {
                var (one, step) = builds[b];
                var settings = one.part.settings;
                settings.loosen = Steps[step];
                one.steps[step] = CollisionProxy.Build(one.source, settings, cancel);
                lock (gate) progress?.Invoke(BuiltShare * ++done / builds.Count);
            });
            foreach (var one in giving) one.part.steps = one.steps;
        }

        // How many times its tolerance a proxy was made at.
        static float AtStep(CollisionProxy.Result made) => made.tolerance > 0 ? made.raisedTo / made.tolerance : 1f;

        // The part's proxy at the next step of its tolerance that gives triangles; false when no step is left.
        static bool Next(Giving one, float most)
        {
            var now = one.Now;
            float at = AtStep(now);
            while (one.step < Steps.Length && Steps[one.step] <= most * 1.0001f)
            {
                int step = one.step++;
                // Its own limit, or a step before, took it this far already.
                if (Steps[step] <= at * 1.01f) continue;
                var made = one.steps[step];
                if (made == null || !made.ok) return false;
                if (made.triangles >= now.triangles) continue;
                one.next = made;
                return true;
            }
            return false;
        }
    }
}
