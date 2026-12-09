using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// A part as a few convex shapes of its own elements, none of them cut: the collider of
    /// what moves and is more than one lump (a bench, a pallet truck, a pram). Each separate
    /// element is taken whole as its convex hull; an element inside another's is left to it,
    /// neighbours one shape follows within the tolerance are joined, small ones are left out,
    /// and while there are more shapes than the limit the two that one shape follows closest
    /// are joined, the result saying how far that went. A shape is a box where a box follows
    /// it, else a hull on a few corners. An element that is itself bent or hollow is closed by
    /// its hull, as one convex shape must. The elements are <see cref="CollisionElements"/>'s, the
    /// ones the plan's rows name. The joins, the boxes and the hulls are
    /// <see cref="CollisionShapes"/>'s; the measure is <see cref="CollisionAir"/>. Plain data,
    /// safe on a worker.
    /// </summary>
    internal static class CollisionCompound
    {
        internal struct Settings
        {
            /// <summary>How far a shape may stand from the part where two elements are joined, as a fraction of the part's size.</summary>
            internal float tolerance;
            /// <summary>Most shapes: past it the nearest are joined beyond the tolerance.</summary>
            internal int maxShapes;
            /// <summary>An element smaller than this fraction of the part's size gets no shape.</summary>
            internal float minDetail;
            /// <summary>Most corners of a hull.</summary>
            internal int maxVertices;

            internal static Settings Default => new Settings { tolerance = .02f, maxShapes = 8, minDetail = .04f, maxVertices = 16 };
        }

        internal sealed class Result
        {
            internal bool ok;
            internal string error;
            internal List<CollisionShapes.Shape> shapes = new List<CollisionShapes.Shape>();
            /// <summary>The part's elements, the ones inside another's shape, and the small ones left out.</summary>
            internal int elements, absorbed, leftOut;
            /// <summary>Model units: the tolerance, and how far a shape may stand from the part after the joins the limit asked for (the tolerance when it asked for none).</summary>
            internal float tolerance, joinedAt;
            internal int boxes, hulls, triangles;
            internal float diagonal;
        }

        internal static bool ValidSettings(Settings settings) =>
            settings.tolerance > 0 && settings.tolerance <= .25f && settings.maxShapes >= 1 &&
            settings.minDetail >= 0 && settings.minDetail <= .5f && settings.maxVertices >= 4 && settings.maxVertices <= 255;

        // Each element with a surface as a piece of its own, in the frame of the axes; one pass over the triangles.
        static List<CollisionPiece> Elements(Vector3[] positions, int[] indices, CollisionElements.Found found, Vector3[] axes, CancellationToken cancel)
        {
            var remap = new Dictionary<int, int>[found.count];
            var points = new List<Vector3>[found.count];
            var faces = new List<int>[found.count];
            for (int t = 0; t < found.ofTriangle.Length; t++)
            {
                int e = found.ofTriangle[t];
                if (e < 0 || !found.HasSurface(e)) continue;
                if (remap[e] == null)
                {
                    remap[e] = new Dictionary<int, int>();
                    points[e] = new List<Vector3>();
                    faces[e] = new List<int>(found.triangles[e] * 3);
                }
                for (int corner = 0; corner < 3; corner++)
                {
                    int vertex = indices[t * 3 + corner];
                    if (!remap[e].TryGetValue(vertex, out int index))
                    {
                        index = points[e].Count;
                        remap[e].Add(vertex, index);
                        var p = positions[vertex];
                        points[e].Add(new Vector3(Vector3.Dot(p, axes[0]), Vector3.Dot(p, axes[1]), Vector3.Dot(p, axes[2])));
                    }
                    faces[e].Add(index);
                }
            }
            var pieces = new List<CollisionPiece>(found.count);
            for (int e = 0; e < found.count; e++)
            {
                cancel.ThrowIfCancellationRequested();
                if (points[e] != null) pieces.Add(new CollisionPiece(points[e].ToArray(), faces[e].ToArray()));
            }
            return pieces;
        }

        /// <param name="progress">Called with 0-1 as the stages pass, from the calling thread.</param>
        internal static Result Build(Vector3[] positions, int[] indices, Settings settings, CancellationToken cancel = default, Action<float> progress = null)
        {
            var result = new Result();
            if (!ValidSettings(settings)) { result.error = "Tolerance must be over 0 and at most 25% of the size, Max Shapes 1 or more, corners 4-255"; return result; }
            var repaired = CollisionOpenRepair.Repair(positions, indices, CollisionMeshBuilder.OpenMeshes.CloseHoles, 0);
            if (!CollisionShapes.HasArea(repaired.positions, repaired.indices)) { result.error = "The mesh has no faces with area"; return result; }
            var axes = CollisionFrame.Axes(repaired.positions, repaired.indices);
            var local = new Vector3[repaired.positions.Length];
            for (int v = 0; v < local.Length; v++)
            {
                var p = repaired.positions[v];
                local[v] = new Vector3(Vector3.Dot(p, axes[0]), Vector3.Dot(p, axes[1]), Vector3.Dot(p, axes[2]));
            }
            float diagonal = CollisionSimplifier.Diagonal(local);
            if (!(diagonal > 0)) { result.error = "The mesh has no size"; return result; }
            result.diagonal = diagonal;
            float tolerance = settings.tolerance * diagonal;
            float detail = settings.minDetail * diagonal;
            result.tolerance = result.joinedAt = tolerance;
            var air = new CollisionAir(local, repaired.indices, CollisionPiece.ClosedTriangles(local.Length, repaired.indices));
            // The elements are the mesh's own (CollisionElements: vertices one by exact position), the ones its
            // rows in the plan name: the repair's weld also joins what only stands a hair from its neighbour, a
            // body on its forks, and one hull of those is around both.
            var found = CollisionElements.Find(positions, indices);
            var pieces = Elements(positions, indices, found, axes, cancel);
            result.elements = pieces.Count;
            progress?.Invoke(.1f);

            result.absorbed = CollisionShapes.Absorb(pieces, tolerance);
            CollisionShapes.Join(pieces, air, tolerance, tolerance, detail, cancel);
            // Only when every element is small is the part made of its small elements.
            if (pieces.Exists(piece => piece.Diagonal >= detail))
                result.leftOut = pieces.RemoveAll(piece => piece.Diagonal < detail);
            progress?.Invoke(.5f);
            float limit = tolerance;
            while (pieces.Count > settings.maxShapes && limit < diagonal)
            {
                cancel.ThrowIfCancellationRequested();
                limit *= 1.5f;
                CollisionShapes.Join(pieces, air, tolerance, limit, 0, cancel, settings.maxShapes);
                result.joinedAt = limit;
            }
            progress?.Invoke(.9f);

            foreach (var piece in pieces)
            {
                cancel.ThrowIfCancellationRequested();
                var shape = CollisionShapes.Finish(piece, air, tolerance, settings.maxVertices);
                if (shape == null) continue;
                for (int v = 0; v < shape.positions.Length; v++) shape.positions[v] = CollisionShapes.World(shape.positions[v], axes);
                shape.center = CollisionShapes.World(shape.center, axes);
                shape.axes = new[]
                {
                    CollisionShapes.WorldDirection(shape.axes[0], axes), CollisionShapes.WorldDirection(shape.axes[1], axes),
                    CollisionShapes.WorldDirection(shape.axes[2], axes),
                };
                result.shapes.Add(shape);
                if (shape.kind == CollisionShapes.Kind.Box) result.boxes++;
                else result.hulls++;
                result.triangles += shape.indices.Length / 3;
            }
            result.ok = result.shapes.Count > 0;
            if (!result.ok) result.error = "No shape could be made of the mesh";
            return result;
        }
    }
}
