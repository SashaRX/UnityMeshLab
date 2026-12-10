// ProbeAstarCache.cs — the navmesh graphs of an A* Pathfinding Project cache (AstarData.file_cachedStartup), read from its
// bytes as plain data, safe on a worker. AstarData.LoadFromCache deserializes the whole graph set into the editor on the main
// thread (718 ms on Level_Plan, 155 000 nodes, one call that cannot be split); the reader takes only what the probes and the
// Visibility tab need: each navmesh graph's triangles and whether each is walkable.
//
// The cache is a zip: meta.json (the version, the graph count, each graph's type name), and per graph i a
// graph{i}_extra.binary with its tiles as NavmeshBase.SerializeExtraInfo writes them (A* 5.2 and later):
//   tileXCount, tileZCount (int; tileXCount < 0: no tiles), then per tile slot, x fastest:
//     x, z (int; not the slot's own coordinates: the slot is a part of the larger tile at x, z, written once)
//     w, d, tris (int count, then the ints), verts (int count, then Int3 = 3 ints, world space, millimetres),
//     vertsInGraphSpace (as verts), isCut (byte; when set: preCutTags (count, uints), preCutVerts (count, Int3s),
//     preCutTris (count, ints)), nodes (int count = tris / 3; per node: penalty, flags (uint, bit 0 walkable), v0, v1, v2 (int)).
// A node's corners are the tile's verts at its three tris. Any other layout (an older or newer version that differs, a graph
// type that is no navmesh) is not guessed at: Read answers false and the caller loads the cache as A* does.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class ProbeAstarCache
    {
        /// <summary>A* stores positions in integer millimetres: Int3.PrecisionFactor.</summary>
        const float Precision = 0.001f;

        /// <summary>The navmesh graph types whose extra data is laid out as NavmeshBase writes it.</summary>
        static readonly HashSet<string> NavmeshTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            "Pathfinding.RecastGraph", "Pathfinding.NavMeshGraph",
        };

        /// <summary>The oldest version whose tiles carry the isCut byte (AstarSerializer.V5_2_0).</summary>
        static readonly Version Oldest = new Version(5, 2, 0);

        /// <summary>What a cache holds: the walkable triangles, the unwalkable ones of graphs that walk somewhere, and the
        /// graphs that walk nowhere, left out.</summary>
        internal sealed class Graphs
        {
            public readonly List<ProbeTriangle> walkable = new List<ProbeTriangle>();
            public readonly List<ProbeTriangle> unwalkable = new List<ProbeTriangle>();
            public int silent;
            public int nodes;
        }

        /// <summary>
        /// The cache's navmesh graphs, or null when its layout is not the one this reader knows (the caller then loads it as
        /// A* does). Throws OperationCanceledException when cancelled. Pure data: safe on a worker.
        /// </summary>
        internal static Graphs Read(byte[] cache, CancellationToken cancel = default)
        {
            if (cache == null || cache.Length == 0) return null;
            try
            {
                using (var zip = new ZipArchive(new MemoryStream(cache, false), ZipArchiveMode.Read))
                {
                    var meta = zip.GetEntry("meta.json");
                    if (meta == null) return null;
                    string json;
                    using (var reader = new StreamReader(meta.Open())) json = reader.ReadToEnd();
                    if (!Meta(json, out var version, out var types) || version < Oldest) return null;
                    var result = new Graphs();
                    for (int g = 0; g < types.Count; g++)
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (string.IsNullOrEmpty(types[g])) continue;
                        // A graph of another kind (grid, point, link) has no triangles: A*'s own capture skips it too.
                        if (!NavmeshTypes.Contains(types[g])) continue;
                        var entry = zip.GetEntry("graph" + g + "_extra.binary");
                        if (entry == null) continue;
                        byte[] extra;
                        using (var stream = entry.Open())
                        using (var copy = new MemoryStream(entry.Length > 0 && entry.Length < int.MaxValue ? (int)entry.Length : 0))
                        {
                            stream.CopyTo(copy);
                            extra = copy.ToArray();
                        }
                        if (!Graph(extra, result, cancel)) return null;
                    }
                    return result;
                }
            }
            catch (InvalidDataException) { return null; }
            catch (EndOfStreamException) { return null; }
            catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { return null; }
        }

        // meta.json as A* writes it ({"version": 5.4.6, "graphs": 2, "guids": [...], "typeNames": [...]}: the version is not
        // quoted, so it is no JSON a parser takes); typeNames in order, an empty or null name a graph that was null.
        internal static bool Meta(string json, out Version version, out List<string> types)
        {
            version = null;
            types = new List<string>();
            var v = MetaVersion.Match(json);
            string number = v.Success ? v.Groups[1].Value : null;
            if (number == null || !Version.TryParse(number.Contains(".") ? number : number + ".0", out version))
                return false;
            var list = MetaTypes.Match(json);
            if (!list.Success) return false;
            for (var item = MetaName.Match(list.Groups[1].Value); item.Success; item = item.NextMatch())
                types.Add(item.Groups[1].Success ? item.Groups[1].Value : null);
            return true;
        }

        static readonly TimeSpan MatchLimit = TimeSpan.FromSeconds(1);
        static readonly System.Text.RegularExpressions.Regex MetaVersion = new System.Text.RegularExpressions.Regex(
            "\"version\"\\s*:\\s*\"?([0-9]+(?:\\.[0-9]+){0,3})\"?", System.Text.RegularExpressions.RegexOptions.None, MatchLimit);
        static readonly System.Text.RegularExpressions.Regex MetaTypes = new System.Text.RegularExpressions.Regex(
            "\"typeNames\"\\s*:\\s*\\[(.*?)\\]", System.Text.RegularExpressions.RegexOptions.Singleline, MatchLimit);
        static readonly System.Text.RegularExpressions.Regex MetaName = new System.Text.RegularExpressions.Regex(
            "\"((?:[^\"\\\\]|\\\\.)*)\"|null", System.Text.RegularExpressions.RegexOptions.None, MatchLimit);

        // One graph's tiles into result. False when the bytes do not follow the layout to their end.
        static bool Graph(byte[] extra, Graphs result, CancellationToken cancel)
        {
            int at = 0;
            if (!Int(extra, ref at, out int xCount)) return false;
            if (xCount < 0) return at == extra.Length;
            if (!Int(extra, ref at, out int zCount) || zCount < 0 || (long)xCount * zCount > 1 << 24) return false;
            var walkable = new List<ProbeTriangle>();
            var unwalkable = new List<ProbeTriangle>();
            bool walks = false;
            for (int z = 0; z < zCount; z++)
                for (int x = 0; x < xCount; x++)
                {
                    if (!Int(extra, ref at, out int tx) || !Int(extra, ref at, out int tz) || tx < 0 || tz < 0) return false;
                    // A part of a larger tile: the tile is read where it starts.
                    if (tx != x || tz != z) continue;
                    if (!Int(extra, ref at, out _) || !Int(extra, ref at, out _)) return false;
                    if (!Count(extra, ref at, 4, out int trisCount, out int trisAt) || trisCount % 3 != 0) return false;
                    if (!Count(extra, ref at, 12, out int vertCount, out int vertsAt)) return false;
                    if (!Count(extra, ref at, 12, out int graphVerts, out _) || graphVerts != vertCount) return false;
                    if (at >= extra.Length) return false;
                    bool cut = extra[at++] != 0;
                    // Before the cut: its tags (uints), its vertices (Int3s) and its triangles (ints), skipped.
                    if (cut && !SkipCut(extra, ref at)) return false;
                    if (!Int(extra, ref at, out int nodeCount) || nodeCount * 3 != trisCount) return false;
                    if ((long)at + (long)nodeCount * 20 > extra.Length) return false;
                    for (int n = 0; n < nodeCount; n++)
                    {
                        if ((n & 4095) == 0) cancel.ThrowIfCancellationRequested();
                        uint flags = (uint)BitConverter.ToInt32(extra, at + 4);
                        at += 20;
                        bool walkableNode = (flags & 1u) != 0;
                        walks |= walkableNode;
                        int i0 = BitConverter.ToInt32(extra, trisAt + n * 12);
                        int i1 = BitConverter.ToInt32(extra, trisAt + n * 12 + 4);
                        int i2 = BitConverter.ToInt32(extra, trisAt + n * 12 + 8);
                        if ((uint)i0 >= (uint)vertCount || (uint)i1 >= (uint)vertCount || (uint)i2 >= (uint)vertCount) return false;
                        Add(Vertex(extra, vertsAt, i0), Vertex(extra, vertsAt, i1), Vertex(extra, vertsAt, i2), walkableNode,
                            walkableNode ? walkable : unwalkable);
                    }
                    result.nodes += nodeCount;
                }
            if (at != extra.Length) return false;
            result.walkable.AddRange(walkable);
            // A graph with no walkable node at all says nothing of where anyone walks (ProbeAstarCapture.Capturing).
            if (walks) result.unwalkable.AddRange(unwalkable);
            else if (unwalkable.Count > 0) result.silent++;
            return true;
        }

        // As ProbeAstarCapture.Add: the triangle's normal made to point up (A* winds clockwise seen from above), a triangle
        // with no area left out.
        static void Add(Vector3 a, Vector3 b, Vector3 c, bool walkable, List<ProbeTriangle> into)
        {
            var normal = Vector3.Cross(b - a, c - a);
            if (normal.sqrMagnitude < 1e-12f) return;
            if (normal.y < 0f) normal = -normal;
            into.Add(new ProbeTriangle(a, b, c, normal.normalized, walkable ? 0 : ProbeNavMeshCapture.Unwalkable, false));
        }

        // Int3 at verts[i], in metres as A*'s explicit conversion makes it (each int times the float factor).
        static Vector3 Vertex(byte[] data, int vertsAt, int i)
        {
            int at = vertsAt + i * 12;
            return new Vector3(BitConverter.ToInt32(data, at) * Precision, BitConverter.ToInt32(data, at + 4) * Precision,
                BitConverter.ToInt32(data, at + 8) * Precision);
        }

        static bool SkipCut(byte[] data, ref int at)
        {
            if (!Count(data, ref at, 4, out _, out _)) return false;
            if (!Count(data, ref at, 12, out _, out _)) return false;
            return Count(data, ref at, 4, out _, out _);
        }

        static bool Int(byte[] data, ref int at, out int value)
        {
            value = 0;
            if (at + 4 > data.Length) return false;
            value = BitConverter.ToInt32(data, at);
            at += 4;
            return true;
        }

        // A count, then count items of size bytes: where they start, at moved past them.
        static bool Count(byte[] data, ref int at, int size, out int count, out int start)
        {
            start = 0;
            if (!Int(data, ref at, out count) || count < 0 || (long)at + (long)count * size > data.Length) return false;
            start = at;
            at += count * size;
            return true;
        }
    }
}
