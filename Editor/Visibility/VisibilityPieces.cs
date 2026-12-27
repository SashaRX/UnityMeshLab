// VisibilityPieces.cs — the blocking triangles of a run in the pieces its rendered views are drawn in (VisibilityRaster):
// split along the longest side of their centres until each piece is small enough to be left out of a view it is not in, the
// triangles of each cutout mask apart, each piece the arrays of one mesh. On a large level that is seconds of sorting and
// copying, so it is pure data, safe on a worker; the main thread only makes a mesh of each piece.

using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal sealed class VisibilityPieces
    {
        // Triangles of one drawn piece: the pieces outside a face's frustum or out of reach are not drawn.
        internal const int MostTriangles = 1 << 17;

        /// <summary>The arrays of one mesh, in world space.</summary>
        internal sealed class Piece
        {
            internal Piece(int mask, Vector3[] positions, Vector2[] numbers, Vector2[] maskUvs, int[] indices)
            {
                Mask = mask;
                Positions = positions;
                Numbers = numbers;
                MaskUvs = maskUvs;
                Indices = indices;
            }

            /// <summary>The cutout mask it is drawn with (VisibilityScene.clip); below 0: solid.</summary>
            internal int Mask { get; }
            internal Vector3[] Positions { get; }
            /// <summary>The number each vertex draws with, in x: 1 + its object's index, 0 for a vertex of no judged object.</summary>
            internal Vector2[] Numbers { get; }
            /// <summary>Where each vertex reads the mask; null in a scene without cutout materials.</summary>
            internal Vector2[] MaskUvs { get; }
            internal int[] Indices { get; }
        }

        readonly Queue<Piece> pieces = new Queue<Piece>();

        /// <summary>How far a view reaches: the limit it was split with or, without one, across the whole scene.</summary>
        internal float Reach { get; private set; }

        /// <summary>The pieces not taken yet.</summary>
        internal int Count => pieces.Count;

        /// <summary>The next piece in the order they are drawn in. It is let go here: a level's pieces are as large as the level.</summary>
        internal Piece Take() => pieces.Dequeue();

        /// <summary>
        /// The scene's blocking triangles in pieces of at most <paramref name="most"/>; <paramref name="maxDistance"/>: how
        /// far the player sees, 0 for no limit. Throws when cancelled.
        /// </summary>
        internal static VisibilityPieces Of(VisibilityScene scene, float maxDistance, CancellationToken cancel = default, int most = MostTriangles)
        {
            var into = new VisibilityPieces { Reach = maxDistance > 0f ? maxDistance : Across(scene) };
            cancel.ThrowIfCancellationRequested();
            new Splitter(scene, into, cancel, most).Run();
            return into;
        }

        static float Across(VisibilityScene scene)
        {
            if (scene.vertices.Length == 0) return 1000f;
            var all = new Bounds(scene.vertices[0], Vector3.zero);
            foreach (var v in scene.vertices) all.Encapsulate(v);
            return Mathf.Max(10f, all.size.magnitude);
        }

        sealed class Splitter
        {
            readonly VisibilityScene scene;
            readonly VisibilityPieces into;
            readonly CancellationToken cancel;
            readonly int most;
            // Per vertex: the number it draws with, and its index in the piece being made (-1: not in it).
            readonly int[] numbers, map;
            // The faces in the order they are split into, and their centres by face.
            readonly int[] order;
            readonly Vector3[] centres;
            readonly List<Vector3> positions = new List<Vector3>();
            readonly List<Vector2> pieceNumbers = new List<Vector2>(), maskUvs = new List<Vector2>();
            readonly List<int> used = new List<int>();

            internal Splitter(VisibilityScene scene, VisibilityPieces into, CancellationToken cancel, int most)
            {
                this.scene = scene;
                this.into = into;
                this.cancel = cancel;
                this.most = Math.Max(1, most);
                numbers = new int[scene.vertices.Length];
                for (int t = 0; t < scene.targets.Count; t++)
                {
                    var target = scene.targets[t];
                    for (int v = target.vertexStart; v < target.vertexEnd; v++) numbers[v] = t + 1;
                }
                int faces = scene.occluders.Length / 3;
                order = new int[faces];
                centres = new Vector3[faces];
                for (int f = 0; f < faces; f++)
                {
                    order[f] = f;
                    centres[f] = (scene.vertices[scene.occluders[f * 3]] + scene.vertices[scene.occluders[f * 3 + 1]] + scene.vertices[scene.occluders[f * 3 + 2]]) / 3f;
                }
                map = new int[scene.vertices.Length];
                for (int i = 0; i < map.Length; i++) map[i] = -1;
            }

            // Those of each mask apart (the solid ones first): a mesh is drawn with one mask.
            internal void Run()
            {
                int faces = order.Length;
                var clip = scene.clip;
                if (clip == null)
                {
                    Split(0, faces, -1);
                    return;
                }
                var byMask = new int[faces];
                for (int f = 0; f < faces; f++) byMask[f] = f < clip.maskOf.Length ? clip.maskOf[f] : -1;
                Array.Sort((int[])byMask.Clone(), order);
                int start = 0;
                while (start < faces)
                {
                    int mask = byMask[order[start]], end = start;
                    while (end < faces && byMask[order[end]] == mask) end++;
                    Split(start, end - start, mask);
                    start = end;
                }
            }

            // The faces in [start, start + count) of order, split along the longest side of their centres until a piece is
            // small enough.
            void Split(int start, int count, int mask)
            {
                cancel.ThrowIfCancellationRequested();
                if (count == 0) return;
                if (count <= most)
                {
                    into.pieces.Enqueue(PieceOf(start, count, mask));
                    return;
                }
                var box = new Bounds(centres[order[start]], Vector3.zero);
                for (int i = start + 1; i < start + count; i++) box.Encapsulate(centres[order[i]]);
                var extent = box.size;
                int axis = extent.x >= extent.y && extent.x >= extent.z ? 0 : extent.y >= extent.z ? 1 : 2;
                Sort(start, count, axis);
                int half = count / 2;
                Split(start, half, mask);
                Split(start + half, count - half, mask);
            }

            // The faces of the range by their centres along the axis. The arrays go before the halves are split.
            void Sort(int start, int count, int axis)
            {
                // A slice of its own: Array.Sort's range indexes both arrays alike.
                var keys = new float[count];
                var slice = new int[count];
                for (int i = 0; i < count; i++) { slice[i] = order[start + i]; keys[i] = centres[slice[i]][axis]; }
                Array.Sort(keys, slice);
                Array.Copy(slice, 0, order, start, count);
            }

            Piece PieceOf(int start, int count, int mask)
            {
                positions.Clear();
                pieceNumbers.Clear();
                maskUvs.Clear();
                used.Clear();
                var clip = scene.clip;
                var indices = new int[count * 3];
                for (int i = 0; i < indices.Length; i++)
                {
                    int v = scene.occluders[order[start + i / 3] * 3 + i % 3];
                    if (map[v] < 0)
                    {
                        map[v] = positions.Count;
                        positions.Add(scene.vertices[v]);
                        pieceNumbers.Add(new Vector2(numbers[v], 0f));
                        if (clip != null) maskUvs.Add(v < clip.uvs.Length ? clip.uvs[v] : Vector2.zero);
                        used.Add(v);
                    }
                    indices[i] = map[v];
                }
                foreach (int v in used) map[v] = -1;
                return new Piece(mask, positions.ToArray(), pieceNumbers.ToArray(), clip != null ? maskUvs.ToArray() : null, indices);
            }
        }
    }
}
