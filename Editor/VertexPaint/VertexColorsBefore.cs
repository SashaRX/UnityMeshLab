// VertexColorsBefore.cs — the colours a model's meshes had before its layer stack was written into them. A stack that
// starts from the colours there (Start from Existing, an Existing fill, a mask of a colour channel) is worked out over
// these again, however often it is written and however often the meshes are read anew: over its own result it would be
// laid on twice. What the meshes hold is told by the colours themselves, not by what was pressed: an Undo of a write,
// an import that brought the file's colours back and a file saved in between all read right.
//
// Kept per mesh as pairs, newest first: the colours before a write and the ones it wrote. A component (R, G, B, A) that
// still holds what a write put there takes its colour from before that write; one written by something else since, a new
// occlusion in R say, is read as it stands. Plain data; the file beside the kept stack is VertexColorStackStore's.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal sealed class VertexColorsBefore
    {
        /// <summary>What a mesh read for the stack carries.</summary>
        internal enum Held
        {
            /// <summary>Its own colours: the stack was never written into it, or what it wrote is gone again.</summary>
            Own,
            /// <summary>What the stack wrote.</summary>
            Result,
            /// <summary>Something else than the stack wrote and than was there before it.</summary>
            Changed,
        }

        // One write of the stack into a mesh.
        sealed class Pass
        {
            // Null: the mesh had no colours.
            internal Color[] before;
            internal Color32[] after;
            // The components the write changed, a bit each; no colours before counts as white, as the stack reads them.
            internal int changed;

            internal bool Wrote(Color[] now, int c)
            {
                if (now.Length != after.Length) return false;
                for (int i = 0; i < now.Length; i++)
                    if (!Same(now[i][c], Component(after[i], c))) return false;
                return true;
            }

            internal bool StoodBefore(Color[] now, int c)
            {
                if (before == null || now.Length != before.Length) return false;
                for (int i = 0; i < now.Length; i++)
                    if (!Same(now[i][c], before[i][c])) return false;
                return true;
            }

            static float Component(Color32 colour, int c) => (c == 0 ? colour.r : c == 1 ? colour.g : c == 2 ? colour.b : colour.a) / 255f;
        }

        // An Undo or two back still finds the write it came to.
        const int PassesKept = 4;
        // A colour in the file and in an imported mesh is a byte: a step of it either way is the same colour.
        const float Step = 1.5f / 255f;
        const int All = 0b1111;

        readonly Dictionary<string, List<Pass>> passes = new Dictionary<string, List<Pass>>(StringComparer.Ordinal);

        internal bool IsEmpty => passes.Count == 0;

        /// <summary>The record as it is now, for a worker to write. A write kept once never changes: the colours are not copied.</summary>
        internal VertexColorsBefore Copy()
        {
            var copy = new VertexColorsBefore();
            foreach (var (key, kept) in passes) copy.passes[key] = new List<Pass>(kept);
            return copy;
        }

        static bool Same(float a, float b) => Mathf.Abs(Mathf.Clamp01(a) - Mathf.Clamp01(b)) <= Step;

        /// <summary>
        /// The stack wrote <paramref name="after"/> into the mesh known by <paramref name="keys"/>, worked out over
        /// <paramref name="before"/> (null: it had no colours). The arrays are kept, not copied.
        /// </summary>
        internal void Keep(IEnumerable<string> keys, Color[] before, Color[] after)
        {
            if (after == null || before != null && before.Length != after.Length) return;
            var pass = new Pass { before = before, after = new Color32[after.Length] };
            for (int i = 0; i < after.Length; i++)
            {
                pass.after[i] = after[i];
                for (int c = 0; pass.changed != All && c < 4; c++)
                    if (!Same(before == null ? 1f : before[i][c], after[i][c])) pass.changed |= 1 << c;
            }
            foreach (string key in keys)
            {
                if (!passes.TryGetValue(key, out var kept)) passes[key] = kept = new List<Pass>();
                // Written once more, an Apply and then the save of it: one write.
                kept.RemoveAll(p => p.after.Length != pass.after.Length || ReferenceEquals(p.before, pass.before) && SameBytes(p.after, pass.after));
                kept.Insert(0, pass);
                if (kept.Count > PassesKept) kept.RemoveRange(PassesKept, kept.Count - PassesKept);
            }
        }

        /// <summary>
        /// What is kept under one of <paramref name="keys"/> stands under the others too: the mesh got a name it had not when
        /// the stack was written into it. True when a name was added.
        /// </summary>
        internal bool AlsoUnder(IReadOnlyCollection<string> keys)
        {
            string known = keys.FirstOrDefault(passes.ContainsKey);
            var added = known == null ? new List<string>() : keys.Where(key => !passes.ContainsKey(key)).ToList();
            foreach (string key in added) passes[key] = new List<Pass>(passes[known]);
            return added.Count > 0;
        }

        static bool SameBytes(Color32[] a, Color32[] b)
        {
            for (int i = 0; i < a.Length; i++)
                if (a[i].r != b[i].r || a[i].g != b[i].g || a[i].b != b[i].b || a[i].a != b[i].a) return false;
            return true;
        }

        /// <summary>
        /// The colours the stack starts from on a mesh that carries <paramref name="now"/> (null: none), in
        /// <paramref name="start"/>: by the first of <paramref name="keys"/> whose record knows these colours.
        /// <paramref name="lastStands"/>: what the last write put there is on the mesh.
        /// </summary>
        internal Held Start(IEnumerable<string> keys, Color[] now, out Color[] start, out bool lastStands)
        {
            var held = Held.Own;
            foreach (string key in keys)
            {
                if (!passes.TryGetValue(key, out var kept)) continue;
                held = StartFrom(kept, now, out start, out lastStands);
                if (held != Held.Changed) return held;
            }
            start = now;
            lastStands = false;
            return held;
        }

        static Held StartFrom(List<Pass> kept, Color[] now, out Color[] start, out bool lastStands)
        {
            start = now;
            lastStands = false;
            if (now == null) return kept.Any(p => p.before == null) ? Held.Own : Held.Changed;

            var from = new Pass[4];
            bool unknown = false, wrote = false;
            for (int c = 0; c < 4; c++)
            {
                int component = c;
                from[c] = kept.FirstOrDefault(p => p.Wrote(now, component));
                if (from[c] != null) wrote |= (from[c].changed & 1 << c) != 0;
                else unknown |= !kept.Any(p => p.StoodBefore(now, component));
                lastStands |= from[c] == kept[0] && (kept[0].changed & 1 << c) != 0;
            }
            bool whole = from[0] != null && from.All(p => p == from[0]);
            // A write that changed nothing stands while the mesh is as it was; white on a mesh without colours is one.
            lastStands |= whole && from[0] == kept[0] && kept[0].changed == 0;
            wrote |= whole && from[0].before == null;
            if (!wrote) return unknown ? Held.Changed : Held.Own;
            start = StartOf(from, now);
            return Held.Result;
        }

        static Color[] StartOf(Pass[] from, Color[] now)
        {
            if (from.All(p => p == from[0])) return from[0].before;
            var start = new Color[now.Length];
            for (int i = 0; i < now.Length; i++)
            {
                var colour = now[i];
                for (int c = 0; c < 4; c++)
                    if (from[c] != null) colour[c] = from[c].before == null ? 1f : from[c].before[i][c];
                start[i] = colour;
            }
            return start;
        }

        // ── In a file ──

        const int Magic = 0x4243564D; // "MVCB"
        const int Version = 1;
        const byte NoColours = 0, OwnColours = 1, ColoursOfTheOneBefore = 2;

        /// <summary>Writes the meshes <paramref name="lasting"/> holds of: a key of this session alone is of no use in the next.</summary>
        internal void Write(BinaryWriter to, Func<string, bool> lasting)
        {
            var keys = passes.Keys.Where(lasting).ToList();
            to.Write(Magic);
            to.Write(Version);
            to.Write(keys.Count);
            foreach (string key in keys)
            {
                to.Write(key);
                to.Write(passes[key].Count);
                Color[] last = null;
                foreach (var pass in passes[key])
                {
                    to.Write(pass.after.Length);
                    to.Write(pass.changed);
                    bool same = pass.before != null && ReferenceEquals(pass.before, last);
                    to.Write(pass.before == null ? NoColours : same ? ColoursOfTheOneBefore : OwnColours);
                    if (pass.before != null && !same) to.Write(Halves(pass.before));
                    to.Write(Bytes(pass.after));
                    last = pass.before;
                }
            }
        }

        /// <summary>What <see cref="Write"/> wrote; an <see cref="InvalidDataException"/> for anything else.</summary>
        internal static VertexColorsBefore Read(BinaryReader from)
        {
            if (from.ReadInt32() != Magic || from.ReadInt32() != Version) throw new InvalidDataException("not a file of colours");
            var read = new VertexColorsBefore();
            int meshes = from.ReadInt32();
            for (int m = 0; m < meshes; m++)
            {
                string key = from.ReadString();
                int count = from.ReadInt32();
                var kept = new List<Pass>();
                Color[] last = null;
                for (int p = 0; p < count; p++)
                {
                    int vertices = from.ReadInt32();
                    int changed = from.ReadInt32();
                    byte colours = from.ReadByte();
                    if (colours == OwnColours) last = FromHalves(Exactly(from, vertices, 8));
                    else if (colours == NoColours) last = null;
                    if (colours == ColoursOfTheOneBefore && last?.Length != vertices) throw new InvalidDataException("colours are missing");
                    kept.Add(new Pass { before = last, changed = changed, after = FromBytes(Exactly(from, vertices, 4)) });
                }
                if (kept.Count > 0) read.passes[key] = kept;
            }
            return read;
        }

        static byte[] Exactly(BinaryReader from, int vertices, int each)
        {
            long length = (long)vertices * each;
            if (vertices < 0 || length > from.BaseStream.Length - from.BaseStream.Position) throw new InvalidDataException("it is cut off");
            return from.ReadBytes((int)length);
        }

        // The colours before are kept in half floats: a colour past 1 comes back as it was.
        static byte[] Halves(Color[] colours)
        {
            var bytes = new byte[colours.Length * 8];
            for (int i = 0, at = 0; i < colours.Length; i++)
                for (int c = 0; c < 4; c++)
                {
                    ushort half = Mathf.FloatToHalf(colours[i][c]);
                    bytes[at++] = (byte)half;
                    bytes[at++] = (byte)(half >> 8);
                }
            return bytes;
        }

        static Color[] FromHalves(byte[] bytes)
        {
            var colours = new Color[bytes.Length / 8];
            for (int i = 0, at = 0; i < colours.Length; i++)
                for (int c = 0; c < 4; c++, at += 2) colours[i][c] = Mathf.HalfToFloat((ushort)(bytes[at] | bytes[at + 1] << 8));
            return colours;
        }

        static byte[] Bytes(Color32[] colours)
        {
            var bytes = new byte[colours.Length * 4];
            for (int i = 0; i < colours.Length; i++)
            {
                bytes[i * 4] = colours[i].r;
                bytes[i * 4 + 1] = colours[i].g;
                bytes[i * 4 + 2] = colours[i].b;
                bytes[i * 4 + 3] = colours[i].a;
            }
            return bytes;
        }

        static Color32[] FromBytes(byte[] bytes)
        {
            var colours = new Color32[bytes.Length / 4];
            for (int i = 0; i < colours.Length; i++)
                colours[i] = new Color32(bytes[i * 4], bytes[i * 4 + 1], bytes[i * 4 + 2], bytes[i * 4 + 3]);
            return colours;
        }
    }
}
