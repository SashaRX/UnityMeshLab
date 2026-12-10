using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// A model's collider as one mesh of its own parts, none of them cut: every separate element of
    /// the model stays whole and is made as simple as the tolerance lets it be. An element a convex
    /// shape follows becomes that shape (a box, else a hull of a few corners), neighbours one shape
    /// follows are joined, an element inside another's shape is left out, and an element no convex
    /// shape follows stays a surface, simplified with no regard for its render edges, and checked
    /// afterwards so that no thin part of it is gone. Over the triangle limit the tolerance is
    /// raised step by step, and the result says how far. One measure throughout
    /// (<see cref="CollisionAir"/>). Arrays in, arrays out; the surfaces need the native
    /// simplifier. Safe on a worker.
    /// </summary>
    internal static class CollisionProxy
    {
        internal struct Settings
        {
            /// <summary>How far the collider may stand from the model, as a fraction of the model's diagonal.</summary>
            internal float tolerance;
            /// <summary>Triangles at most, 0 for no limit; over it the tolerance is raised, and the result says how far.</summary>
            internal int maxTriangles;
            /// <summary>Parts smaller than this fraction of the diagonal are left out.</summary>
            internal float minDetail;
            /// <summary>Corners of a convex part at most.</summary>
            internal int maxVertices;
            /// <summary>
            /// How many times the tolerance the first try is made at, 1 to <see cref="MaxLoosen"/> (under 1 reads as 1): what a
            /// model's triangle limit asks of a part (<see cref="CollisionBudget"/>). The part's own limit raises on from there.
            /// </summary>
            internal float loosen;

            internal static Settings Default => new Settings { tolerance = .02f, maxTriangles = 0, minDetail = .04f, maxVertices = 16 };
        }

        internal sealed class Result
        {
            internal bool ok;
            internal string error;
            internal Vector3[] positions;
            internal int[] indices;
            /// <summary>Separate elements of the model; those made boxes, hulls, kept as simplified surfaces; inside another's shape; too small.</summary>
            internal int elements, boxes, hulls, surfaces, absorbed, leftOut;
            /// <summary>Model units: the tolerance asked for, and the one the triangle limit was met at.</summary>
            internal float tolerance, raisedTo;
            internal int triangles;
            internal bool overLimit;
        }

        internal static bool ValidSettings(Settings settings) =>
            settings.tolerance > 0 && settings.tolerance <= .25f && settings.maxTriangles >= 0 &&
            settings.minDetail >= 0 && settings.minDetail <= .5f && settings.maxVertices >= 4 && settings.maxVertices <= 255 &&
            settings.loosen >= 0 && settings.loosen <= MaxLoosen * 1.0001f;

        // Over the triangle limit the tolerance is raised by half, this many times at most: past that
        // the collider is no longer the model's, and the result says the limit is not met.
        const int MaxRaises = 2;
        /// <summary>How many times the tolerance a collider is made at, at most: raised by half twice.</summary>
        internal const float MaxLoosen = 2.25f;
        // Of a thin element's mean thickness, the share its surface may be off by: a round tube keeps a section of a few sides.
        const float ThinShare = .5f;
        // Degrees: the sides of a tube of up to twelve sides meet at more than this, the turns along a bent tube at less.
        const float FoldAngle = 30f;

        const string BadSettings = "Tolerance must be over 0 and at most 25% of the size, the triangles 0 or more, corners 4-255, loosened 1-2.25×";

        /// <summary>
        /// A mesh read for its proxy: what a collider at any tolerance is made of. Read once for a part that is
        /// made at several (the model's triangle limit, <see cref="CollisionBudget"/>).
        /// </summary>
        internal sealed class Source
        {
            /// <summary>Why no collider can be made of the mesh, or null.</summary>
            internal string error;
            internal Vector3[] axes;
            internal CollisionAir air;
            internal List<CollisionPiece> elements;
            internal float diagonal;
        }

        internal static Source Read(Vector3[] positions, int[] indices)
        {
            var source = new Source();
            var repaired = CollisionOpenRepair.Repair(positions, indices, CollisionMeshBuilder.OpenMeshes.CloseHoles, 0);
            if (!CollisionShapes.HasArea(repaired.positions, repaired.indices)) { source.error = "The mesh has no faces with area"; return source; }
            source.axes = CollisionFrame.Axes(repaired.positions, repaired.indices);
            var local = new Vector3[repaired.positions.Length];
            for (int v = 0; v < local.Length; v++)
            {
                var p = repaired.positions[v];
                local[v] = new Vector3(Vector3.Dot(p, source.axes[0]), Vector3.Dot(p, source.axes[1]), Vector3.Dot(p, source.axes[2]));
            }
            source.diagonal = CollisionSimplifier.Diagonal(local);
            if (!(source.diagonal > 0)) { source.error = "The mesh has no size"; return source; }
            source.air = new CollisionAir(local, repaired.indices, CollisionPiece.ClosedTriangles(local.Length, repaired.indices));
            source.elements = CollisionPiece.Islands(local, repaired.indices);
            return source;
        }

        internal static Result Build(Vector3[] positions, int[] indices, Settings settings, CancellationToken cancel = default, Action<float> progress = null)
        {
            if (!ValidSettings(settings)) return new Result { error = BadSettings };
            return Build(Read(positions, indices), settings, cancel, progress);
        }

        internal static Result Build(Source source, Settings settings, CancellationToken cancel = default, Action<float> progress = null)
        {
            var result = new Result();
            if (!ValidSettings(settings)) { result.error = BadSettings; return result; }
            if (source.error != null) { result.error = source.error; return result; }
            float tolerance = settings.tolerance * source.diagonal;
            float detail = settings.minDetail * source.diagonal;
            result.tolerance = tolerance;
            result.elements = source.elements.Count;
            progress?.Invoke(.1f);

            float limit = tolerance * Mathf.Max(1f, settings.loosen);
            // A tolerance loosened for the model is raised on only while it stays within the most a collider is made at.
            float most = tolerance * MaxLoosen * 1.0001f;
            Made made = null;
            bool fits = false;
            for (int raise = 0; raise <= MaxRaises && !fits && (raise == 0 || limit * 1.5f <= most); raise++)
            {
                cancel.ThrowIfCancellationRequested();
                if (raise > 0) limit *= 1.5f;
                made = Make(source.elements, source.air, tolerance, limit, detail, settings.maxVertices, cancel);
                progress?.Invoke(.1f + .9f * (raise + 1) / (MaxRaises + 1));
                fits = settings.maxTriangles == 0 || made.triangles <= settings.maxTriangles;
            }
            Take(result, made, source.axes);
            result.raisedTo = limit;
            result.overLimit = !fits;
            result.ok = result.indices.Length > 0;
            if (!result.ok) result.error = "No collider could be made of the mesh";
            return result;
        }

        sealed class Made
        {
            internal List<Vector3> positions = new List<Vector3>();
            internal List<int> indices = new List<int>();
            internal int boxes, hulls, surfaces, absorbed, leftOut;
            internal int triangles => indices.Count / 3;

            internal void Add(Vector3[] points, int[] faces)
            {
                int start = positions.Count;
                positions.AddRange(points);
                foreach (int i in faces) indices.Add(start + i);
            }
        }

        // The whole collider at one limit: the elements a convex shape follows within it as shapes, the rest as surfaces.
        static Made Make(List<CollisionPiece> elements, CollisionAir air, float tolerance, float limit, float detail, int maxVertices, CancellationToken cancel)
        {
            var made = new Made();
            var convex = new List<CollisionPiece>();
            var surfaces = new List<CollisionPiece>();
            var follows = new bool[elements.Count];
            CollisionShapes.Each(elements.Count, cancel, e =>
            {
                var element = elements[e];
                follows[e] = element.Diagonal <= limit * 2 || CollisionShapes.Air(element, air, tolerance, tolerance, limit) <= limit;
            });
            for (int e = 0; e < elements.Count; e++) (follows[e] ? convex : surfaces).Add(elements[e]);

            made.absorbed = CollisionShapes.Absorb(convex, limit);
            made.absorbed += Inside(surfaces, convex, limit);
            CollisionShapes.Join(convex, air, tolerance, limit, detail, cancel);
            // Only when every part is small is the model made of its small parts.
            if (convex.Exists(p => p.Diagonal >= detail) || surfaces.Exists(p => p.Diagonal >= detail))
            {
                made.leftOut = convex.RemoveAll(p => p.Diagonal < detail);
                made.leftOut += surfaces.RemoveAll(p => p.Diagonal < detail);
            }
            foreach (var piece in convex)
            {
                cancel.ThrowIfCancellationRequested();
                var shape = CollisionShapes.Finish(piece, air, limit, maxVertices);
                if (shape == null) continue;
                made.Add(shape.positions, shape.indices);
                if (shape.kind == CollisionShapes.Kind.Box) made.boxes++; else made.hulls++;
            }
            var simplified = new (Vector3[] positions, int[] indices)[surfaces.Count];
            CollisionShapes.Each(surfaces.Count, cancel, s => simplified[s] = Surface(surfaces[s], limit));
            foreach (var surface in simplified)
            {
                made.Add(surface.positions, surface.indices);
                made.surfaces++;
            }
            return made;
        }

        // Surfaces that lie wholly inside a convex part's shape add nothing to the collider.
        static int Inside(List<CollisionPiece> surfaces, List<CollisionPiece> convex, float tolerance)
        {
            int inside = 0;
            for (int s = surfaces.Count - 1; s >= 0; s--)
            {
                var one = new List<CollisionPiece>(2);
                foreach (var shape in convex)
                {
                    if (shape.Flat || shape.volume < surfaces[s].volume) continue;
                    one.Clear();
                    one.Add(shape);
                    one.Add(surfaces[s]);
                    if (CollisionShapes.Absorb(one, tolerance) == 0) continue;
                    surfaces.RemoveAt(s);
                    inside++;
                    break;
                }
            }
            return inside;
        }

        /// <summary>
        /// An element no convex shape follows, as a surface of as few triangles as the error allows.
        /// The simplifier's error is measured where it keeps a surface; a part it collapses to
        /// nothing is gone without a trace in that number. So the element is measured against the
        /// result, and simplified again at half the error while some of it is farther than twice
        /// the error from the result; in the end it is kept as it is.
        /// </summary>
        internal static (Vector3[] positions, int[] indices) Surface(CollisionPiece element, float error)
        {
            // A tube thinner than the error would fold flat within it, a ribbon where a tube was. So it is
            // first simplified to the whole error with the edges along it kept as edges (a corner moves
            // only along its edge: the tube loses turns along its length and keeps its section), and then
            // within a share of its thickness, which leaves the section a few sides.
            float thickness = CollisionOpenRepair.Thickness(element.points, element.triangles);
            float thin = thickness > 0 ? Mathf.Min(error, thickness * ThinShare) : error;
            for (int attempt = 0; attempt < 4; attempt++, error *= .5f, thin *= .5f)
            {
                var points = element.points;
                var faces = element.triangles;
                if (thin < error && !Simplified(ref points, ref faces, error, FoldAngle)) continue;
                if (!Simplified(ref points, ref faces, thin, 180)) continue;
                if (Covers(element, points, faces, error * 2)) return (points, faces);
            }
            return (element.points, element.triangles);
        }

        static bool Simplified(ref Vector3[] points, ref int[] faces, float error, float featureAngle)
        {
            float diagonal = CollisionSimplifier.Diagonal(points);
            if (!(diagonal > 0)) return false;
            var simplified = CollisionSimplifier.Simplify(points, faces, new CollisionSimplifier.Settings
            {
                maxError = Mathf.Min(1f, error / diagonal), featureAngle = featureAngle,
                openMeshes = CollisionMeshBuilder.OpenMeshes.Leave,
            });
            if (!simplified.ok) return false;
            points = simplified.positions;
            faces = simplified.indices;
            return true;
        }

        // Every corner and every face's middle of the element within the reach of the result.
        internal static bool Covers(CollisionPiece element, Vector3[] positions, int[] indices, float reach)
        {
            var surface = new TriangleBvh(positions, indices);
            // Only whether some triangle stands within reach matters, not which is nearest:
            // the first one found does, and the last one found is tried first for the next
            // point, which most often stands beside it.
            float reachSq = reach * reach;
            int hint = -1;
            foreach (var p in element.points)
                if (!surface.AnyWithin(p, reachSq, ref hint)) return false;
            var t = element.triangles;
            for (int i = 0; i + 2 < t.Length; i += 3)
                if (!surface.AnyWithin((element.points[t[i]] + element.points[t[i + 1]] + element.points[t[i + 2]]) / 3f, reachSq, ref hint)) return false;
            return true;
        }

        static void Take(Result result, Made made, Vector3[] axes)
        {
            result.positions = new Vector3[made.positions.Count];
            for (int v = 0; v < result.positions.Length; v++) result.positions[v] = CollisionShapes.World(made.positions[v], axes);
            result.indices = made.indices.ToArray();
            result.boxes = made.boxes;
            result.hulls = made.hulls;
            result.surfaces = made.surfaces;
            result.absorbed = made.absorbed;
            result.leftOut = made.leftOut;
            result.triangles = made.triangles;
        }
    }
}
