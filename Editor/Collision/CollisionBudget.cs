using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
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

        // A proxy on its way through the steps: the ones taken so far (the first as it was made) and the next one,
        // built when it is first asked about.
        sealed class Giving
        {
            internal Part part;
            internal List<CollisionProxy.Result> taken = new List<CollisionProxy.Result>();
            internal CollisionProxy.Result next;
            internal int step;
            // The part's mesh as the proxy reads it, read once for all its steps.
            internal CollisionProxy.Source source;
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
                one.taken.Add(part.proxy);
                giving.Add(one);
            }
            int total = result.before;
            var order = new List<Giving>();
            while (total > limit)
            {
                Giving best = null;
                float bestWorth = 0;
                foreach (var one in giving)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (one.next == null && !Next(one, most, cancel)) continue;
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
                progress?.Invoke(Mathf.Clamp01((result.before - total) / (float)(result.before - limit)));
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

        // The part's proxy at the next step of its tolerance that gives triangles; false when no step is left.
        static bool Next(Giving one, float most, CancellationToken cancel)
        {
            var now = one.Now;
            float at = now.tolerance > 0 ? now.raisedTo / now.tolerance : 1f;
            while (one.step < Steps.Length && Steps[one.step] <= most * 1.0001f)
            {
                cancel.ThrowIfCancellationRequested();
                float step = Steps[one.step++];
                // Its own limit, or a step before, took it this far already.
                if (step <= at * 1.01f) continue;
                var settings = one.part.settings;
                settings.loosen = step;
                one.source ??= CollisionProxy.Read(one.part.positions, one.part.indices);
                var made = CollisionProxy.Build(one.source, settings, cancel);
                if (!made.ok) return false;
                if (made.triangles >= now.triangles) continue;
                one.next = made;
                return true;
            }
            return false;
        }
    }
}
