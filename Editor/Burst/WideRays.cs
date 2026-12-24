#if MESHLAB_BURST && MESHLAB_COLLECTIONS
using System;
using Unity.Burst;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // Experiment (Tools~/RayCompare): a tree of four children a node collapsed from TriangleBvh's own, and its queries over four
    // boxes or four triangles at once, compiled by Burst. Tools~/RayCompare/Backends/wide.h is the same kernel in C++.
    // The triangle test is Woop, Benthin, Wald 2013 in float: the edge function of a shared edge is the same number with the
    // other sign in its two triangles, so no ray slips between them. FloatMode.Strict keeps it so (no fused operations).
    [InitializeOnLoad]
    internal static unsafe class WideRays
    {
        static WideRays() { WideRayHook.Build = bvh => new Tree(bvh); }

        const int StackSize = 1024, MaxLevels = 300;

        internal struct Node
        {
            public float4 loX, loY, loZ, hiX, hiY, hiZ;
            // A node, or ~(first block * 8 + blocks).
            public int4 child;
            public int4 pad;
        }

        // Four triangles, the last repeated in the lanes left over.
        internal struct Block
        {
            public float4 aX, aY, aZ, bX, bY, bZ, cX, cY, cZ;
            public int4 id;
        }

        internal struct Data
        {
            public Node* nodes;
            public Block* blocks;
            public int nodeCount, blockCount, deepest;
            public Vector3* vertices;
            public int* triangles;
            public byte compiled;
        }

        internal struct Source
        {
            public TriangleBvh.Node* nodes;
            public int* order;
        }

        sealed class Tree : IWideRays
        {
            readonly Data* data;
            bool compiled = true;

            internal Tree(TriangleBvh bvh)
            {
                int faces = bvh.Triangles.Length / 3;
                data = (Data*)UnsafeUtility.Malloc(sizeof(Data), 16, Unity.Collections.Allocator.Persistent);
                *data = default;
                int vertexCount = bvh.Vertices.Length;
                // At most a node per source node and a block per leaf and per four triangles; given back by the kernel's count.
                data->nodes = Alloc<Node>(faces + 1);
                data->blocks = Alloc<Block>(faces + 1);
                data->vertices = Alloc<Vector3>(vertexCount);
                data->triangles = Alloc<int>(faces * 3);
                fixed (TriangleBvh.Node* nodes = bvh.Nodes)
                fixed (int* order = bvh.TriangleOrder, triangles = bvh.Triangles)
                fixed (Vector3* vertices = bvh.Vertices)
                {
                    UnsafeUtility.MemCpy(data->vertices, vertices, (long)vertexCount * sizeof(Vector3));
                    UnsafeUtility.MemCpy(data->triangles, triangles, (long)faces * 3 * sizeof(int));
                    var source = new Source { nodes = nodes, order = order };
                    Kernel.Collapse(&source, data);
                }
                compiled = data->compiled == 1;
                if (data->deepest > MaxLevels) throw new InvalidOperationException("The tree is too deep for the kernel's stack.");
            }

            static T* Alloc<T>(int count) where T : unmanaged =>
                (T*)UnsafeUtility.Malloc((long)Math.Max(1, count) * sizeof(T), 64, Unity.Collections.Allocator.Persistent);

            public bool Compiled => compiled;
            public int Nodes => data->nodeCount;

            public void Occluded(Vector3[] origins, Vector3[] directions, float[] reach, int start, int count, byte[] blocked)
            {
                fixed (Vector3* o = origins, d = directions) fixed (float* r = reach) fixed (byte* b = blocked)
                    Kernel.Occluded(data, o, d, r, start, count, b);
            }

            public void Closest(Vector3[] origins, Vector3[] directions, float[] reach, int start, int count, int[] triangle, float[] distance)
            {
                fixed (Vector3* o = origins, d = directions) fixed (float* r = reach, t = distance) fixed (int* f = triangle)
                    Kernel.Closest(data, o, d, r, start, count, f, t);
            }

            public void Nearest(Vector3[] points, float[] reach, int start, int count, int[] triangle, float[] distSq)
            {
                fixed (Vector3* p = points) fixed (float* r = reach, s = distSq) fixed (int* f = triangle)
                    Kernel.Nearest(data, p, r, start, count, f, s);
            }

            public void Dispose()
            {
                UnsafeUtility.Free(data->nodes, Unity.Collections.Allocator.Persistent);
                UnsafeUtility.Free(data->blocks, Unity.Collections.Allocator.Persistent);
                UnsafeUtility.Free(data->vertices, Unity.Collections.Allocator.Persistent);
                UnsafeUtility.Free(data->triangles, Unity.Collections.Allocator.Persistent);
                UnsafeUtility.Free(data, Unity.Collections.Allocator.Persistent);
            }
        }

        [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard, CompileSynchronously = true)]
        static class Kernel
        {
            [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard, CompileSynchronously = true)]
            internal static void Collapse(Source* source, Data* data)
            {
                data->compiled = BurstBvh.Native();
                Emit(source, data, 0, 0);
            }

            // The triangles under a node: TriangleBvh keeps them together in its order.
            static void Range(Source* source, int at, out int start, out int count)
            {
                int l = at, r = at;
                while (source->nodes[l].left != -1) l = source->nodes[l].left;
                while (source->nodes[r].left != -1) r = source->nodes[r].right;
                start = source->nodes[l].triStart;
                count = source->nodes[r].triStart + source->nodes[r].triCount - start;
            }

            // A subtree of up to four triangles is one block, tested at once.
            static bool Opens(Source* source, int at)
            {
                if (source->nodes[at].left == -1) return false;
                Range(source, at, out _, out int count);
                return count > 4;
            }

            static float Area(in TriangleBvh.Node n)
            {
                float x = n.bMax.x - n.bMin.x, y = n.bMax.y - n.bMin.y, z = n.bMax.z - n.bMin.z;
                return x * y + y * z + z * x;
            }

            static int Emit(Source* source, Data* data, int at, int level)
            {
                data->deepest = math.max(data->deepest, level);
                int4 kids = new int4(at, -1, -1, -1);
                int n = 1;
                while (n < 4)
                {
                    int pick = -1;
                    float area = -1f;
                    for (int i = 0; i < n; i++)
                    {
                        if (!Opens(source, kids[i])) continue;
                        float a = Area(in source->nodes[kids[i]]);
                        if (a > area) { area = a; pick = i; }
                    }
                    if (pick < 0) break;
                    int k = kids[pick];
                    kids[pick] = source->nodes[k].left;
                    kids[n++] = source->nodes[k].right;
                }
                int me = data->nodeCount++;
                var node = new Node { loX = float.PositiveInfinity, loY = float.PositiveInfinity, loZ = float.PositiveInfinity,
                    hiX = float.NegativeInfinity, hiY = float.NegativeInfinity, hiZ = float.NegativeInfinity, child = ~0 };
                for (int i = 0; i < n; i++)
                {
                    var b = source->nodes[kids[i]];
                    node.loX[i] = b.bMin.x; node.loY[i] = b.bMin.y; node.loZ[i] = b.bMin.z;
                    node.hiX[i] = b.bMax.x; node.hiY[i] = b.bMax.y; node.hiZ[i] = b.bMax.z;
                    node.child[i] = Opens(source, kids[i]) ? Emit(source, data, kids[i], level + 1) : Leaf(source, data, kids[i]);
                }
                data->nodes[me] = node;
                return me;
            }

            static int Leaf(Source* source, Data* data, int at)
            {
                Range(source, at, out int start, out int count);
                int first = data->blockCount, blocks = (count + 3) / 4;
                if (blocks == 0) return ~0;
                for (int k = 0; k < blocks; k++)
                {
                    var b = new Block();
                    for (int l = 0; l < 4; l++)
                    {
                        int f = source->order[math.min(start + k * 4 + l, start + count - 1)];
                        Vector3 p = data->vertices[data->triangles[f * 3]], q = data->vertices[data->triangles[f * 3 + 1]], r = data->vertices[data->triangles[f * 3 + 2]];
                        b.aX[l] = p.x; b.aY[l] = p.y; b.aZ[l] = p.z;
                        b.bX[l] = q.x; b.bY[l] = q.y; b.bZ[l] = q.z;
                        b.cX[l] = r.x; b.cY[l] = r.y; b.cZ[l] = r.z;
                        b.id[l] = f;
                    }
                    data->blocks[data->blockCount++] = b;
                }
                return ~(first * 8 + blocks);
            }

            // Per ray: the shear of the triangle test and the slabs of the box test, the planes by index into a node's six.
            struct Line
            {
                public int kx, ky, kz;
                public float4 sx, sy, sz, ox, oy, oz;
                public float4 slabX, slabY, slabZ, invX, invY, invZ;
                public int inX, inY, inZ, outX, outY, outZ;

                internal Line(float3 o, float3 d)
                {
                    float3 a = math.abs(d);
                    kz = a.x > a.y ? (a.x > a.z ? 0 : 2) : (a.y > a.z ? 1 : 2);
                    kx = kz == 2 ? 0 : kz + 1;
                    ky = kx == 2 ? 0 : kx + 1;
                    if (d[kz] < 0f) { int t = kx; kx = ky; ky = t; }
                    float dz = d[kz] == 0f ? 1e-30f : d[kz];
                    sx = d[kx] / dz; sy = d[ky] / dz; sz = 1f / dz;
                    ox = o[kx]; oy = o[ky]; oz = o[kz];
                    float3 safe = math.select(d, math.select(new float3(1e-18f), new float3(-1e-18f), d < 0f), a < 1e-18f);
                    slabX = o.x; slabY = o.y; slabZ = o.z;
                    invX = 1f / safe.x; invY = 1f / safe.y; invZ = 1f / safe.z;
                    inX = safe.x < 0f ? 3 : 0; outX = 3 - inX;
                    inY = safe.y < 0f ? 4 : 1; outY = 5 - inY;
                    inZ = safe.z < 0f ? 5 : 2; outZ = 7 - inZ;
                }
            }

            // The children entered before reach, as bits; the far side is widened by the rounding of its operations (Ize 2013).
            static int Enter(in Line r, Node* node, float4 reach, out float4 near)
            {
                var p = (float4*)node;
                float4 x0 = (p[r.inX] - r.slabX) * r.invX, x1 = (p[r.outX] - r.slabX) * r.invX;
                float4 y0 = (p[r.inY] - r.slabY) * r.invY, y1 = (p[r.outY] - r.slabY) * r.invY;
                float4 z0 = (p[r.inZ] - r.slabZ) * r.invZ, z1 = (p[r.outZ] - r.slabZ) * r.invZ;
                near = math.max(math.max(x0, y0), math.max(z0, float4.zero));
                float4 far = math.min(math.min(x1, y1), z1) * 1.0000004f;
                return math.bitmask(near <= far & near <= reach);
            }

            static int Cross(in Line r, Block* q, float4 reach, out float4 t)
            {
                var p = (float4*)q;
                float4 az = p[r.kz] - r.oz, bz = p[3 + r.kz] - r.oz, cz = p[6 + r.kz] - r.oz;
                float4 ax = p[r.kx] - r.ox - r.sx * az, ay = p[r.ky] - r.oy - r.sy * az;
                float4 bx = p[3 + r.kx] - r.ox - r.sx * bz, by = p[3 + r.ky] - r.oy - r.sy * bz;
                float4 cx = p[6 + r.kx] - r.ox - r.sx * cz, cy = p[6 + r.ky] - r.oy - r.sy * cz;
                float4 u = cx * by - cy * bx, v = ax * cy - ay * cx, w = bx * ay - by * ax;
                bool4 inside = u >= 0f & v >= 0f & w >= 0f | u <= 0f & v <= 0f & w <= 0f;
                t = float4.zero;
                if (!math.any(inside)) return 0;
                float4 det = u + v + w;
                bool4 flat = det == 0f;
                t = (u * az + v * bz + w * cz) * r.sz / math.select(det, 1f, flat);
                return math.bitmask(inside & !flat & t >= 0f & t < reach);
            }

            [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard, CompileSynchronously = true)]
            internal static void Occluded(Data* data, Vector3* o, Vector3* d, float* reach, int start, int count, byte* blocked)
            {
                int* stack = stackalloc int[StackSize];
                for (int i = start; i < start + count; i++) blocked[i] = Blocked(data, o[i], d[i], reach[i], stack);
            }

            static byte Blocked(Data* data, float3 o, float3 d, float reach, int* stack)
            {
                if (!(reach > 0f)) return 0;
                var line = new Line(o, d);
                float4 far = reach;
                int top = 0;
                stack[top++] = 0;
                while (top > 0)
                {
                    int c = stack[--top];
                    if (c >= 0)
                    {
                        var node = data->nodes + c;
                        int m = Enter(in line, node, far, out _);
                        while (m != 0) { stack[top++] = ((int*)&node->child)[math.tzcnt(m)]; m &= m - 1; }
                        continue;
                    }
                    c = ~c;
                    for (int b = c >> 3, end = b + (c & 7); b < end; b++) if (Cross(in line, data->blocks + b, far, out _) != 0) return 1;
                }
                return 0;
            }

            struct Entry { public int child; public float t; }

            // The lanes of m onto the stack, the farthest first, so the nearest is on top.
            static void Push(Entry* stack, ref int top, Node* node, int m, float4 t)
            {
                int floor = top;
                var at = (float*)&t;
                while (m != 0)
                {
                    int l = math.tzcnt(m);
                    m &= m - 1;
                    var e = new Entry { child = ((int*)&node->child)[l], t = at[l] };
                    int k = top++;
                    while (k > floor && stack[k - 1].t < e.t) { stack[k] = stack[k - 1]; k--; }
                    stack[k] = e;
                }
            }

            [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard, CompileSynchronously = true)]
            internal static void Closest(Data* data, Vector3* o, Vector3* d, float* reach, int start, int count, int* triangle, float* distance)
            {
                var stack = stackalloc Entry[StackSize];
                for (int i = start; i < start + count; i++)
                {
                    triangle[i] = -1;
                    float far = distance[i] = reach[i];
                    if (!(far > 0f)) continue;
                    var line = new Line(o[i], d[i]);
                    int top = 0;
                    stack[top++] = default;
                    while (top > 0)
                    {
                        var e = stack[--top];
                        if (e.t > far) continue;
                        int c = e.child;
                        if (c >= 0)
                        {
                            int m = Enter(in line, data->nodes + c, far, out var near);
                            if (m != 0) Push(stack, ref top, data->nodes + c, m, near);
                            continue;
                        }
                        c = ~c;
                        for (int b = c >> 3, end = b + (c & 7); b < end; b++)
                        {
                            int m = Cross(in line, data->blocks + b, far, out var t);
                            while (m != 0)
                            {
                                int l = math.tzcnt(m);
                                m &= m - 1;
                                float at = ((float*)&t)[l];
                                if (at < far) { far = at; triangle[i] = ((int*)&data->blocks[b].id)[l]; }
                            }
                        }
                    }
                    distance[i] = far;
                }
            }

            static float4 Dot(float4 ax, float4 ay, float4 az, float4 bx, float4 by, float4 bz) => ax * bx + ay * by + az * bz;

            // The squared distance from p to four triangles: Ericson's regions, all worked out, the one that holds selected in the
            // order TriangleBvh.ClosestPointOnTriangle tests them. A triangle without area: its nearest corner.
            static float4 DistSq(Block* q, float4 px, float4 py, float4 pz)
            {
                float4 abX = q->bX - q->aX, abY = q->bY - q->aY, abZ = q->bZ - q->aZ, acX = q->cX - q->aX, acY = q->cY - q->aY, acZ = q->cZ - q->aZ;
                float4 apX = px - q->aX, apY = py - q->aY, apZ = pz - q->aZ, bpX = px - q->bX, bpY = py - q->bY, bpZ = pz - q->bZ;
                float4 cpX = px - q->cX, cpY = py - q->cY, cpZ = pz - q->cZ;
                float4 d1 = Dot(abX, abY, abZ, apX, apY, apZ), d2 = Dot(acX, acY, acZ, apX, apY, apZ);
                float4 d3 = Dot(abX, abY, abZ, bpX, bpY, bpZ), d4 = Dot(acX, acY, acZ, bpX, bpY, bpZ);
                float4 d5 = Dot(abX, abY, abZ, cpX, cpY, cpZ), d6 = Dot(acX, acY, acZ, cpX, cpY, cpZ);
                float4 va = d3 * d6 - d5 * d4, vb = d5 * d2 - d1 * d6, vc = d1 * d4 - d3 * d2, sum = va + vb + vc;
                bool4 flat = !(sum > 0f);
                float4 inv = 1f / math.select(sum, 1f, flat), v = vb * inv, w = vc * inv;
                float4 e = d4 - d3 + (d5 - d6), t = (d4 - d3) / math.select(e, 1f, e == 0f);
                bool4 bc = va <= 0f & d4 - d3 >= 0f & d5 - d6 >= 0f;
                v = math.select(v, 1f - t, bc); w = math.select(w, t, bc);
                float4 g = d2 - d6;
                bool4 ac = vb <= 0f & d2 >= 0f & d6 <= 0f;
                v = math.select(v, 0f, ac); w = math.select(w, d2 / math.select(g, 1f, g == 0f), ac);
                bool4 atC = d6 >= 0f & d5 <= d6;
                v = math.select(v, 0f, atC); w = math.select(w, 1f, atC);
                float4 h = d1 - d3;
                bool4 ab = vc <= 0f & d1 >= 0f & d3 <= 0f;
                v = math.select(v, d1 / math.select(h, 1f, h == 0f), ab); w = math.select(w, 0f, ab);
                bool4 atB = d3 >= 0f & d4 <= d3;
                v = math.select(v, 1f, atB); w = math.select(w, 0f, atB);
                bool4 atA = d1 <= 0f & d2 <= 0f;
                v = math.select(v, 0f, atA); w = math.select(w, 0f, atA);
                float4 x = apX - v * abX - w * acX, y = apY - v * abY - w * acY, z = apZ - v * abZ - w * acZ;
                float4 corners = math.min(Dot(apX, apY, apZ, apX, apY, apZ), math.min(Dot(bpX, bpY, bpZ, bpX, bpY, bpZ), Dot(cpX, cpY, cpZ, cpX, cpY, cpZ)));
                return math.select(Dot(x, y, z, x, y, z), corners, flat & !(bc | ac | atC | ab | atB | atA));
            }

            [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard, CompileSynchronously = true)]
            internal static void Nearest(Data* data, Vector3* points, float* reach, int start, int count, int* triangle, float* distSq)
            {
                var stack = stackalloc Entry[StackSize];
                for (int i = start; i < start + count; i++)
                {
                    float best = reach[i] * reach[i];
                    int found = -1;
                    float4 px = points[i].x, py = points[i].y, pz = points[i].z;
                    int top = 0;
                    stack[top++] = default;
                    while (top > 0)
                    {
                        var e = stack[--top];
                        if (e.t > best) continue;
                        int c = e.child;
                        if (c >= 0)
                        {
                            var n = data->nodes + c;
                            float4 x = math.max(0f, math.max(n->loX - px, px - n->hiX)), y = math.max(0f, math.max(n->loY - py, py - n->hiY)), z = math.max(0f, math.max(n->loZ - pz, pz - n->hiZ));
                            float4 near = x * x + y * y + z * z;
                            int m = math.bitmask(near <= best);
                            if (m != 0) Push(stack, ref top, n, m, near);
                            continue;
                        }
                        c = ~c;
                        for (int b = c >> 3, end = b + (c & 7); b < end; b++)
                        {
                            float4 s = DistSq(data->blocks + b, px, py, pz);
                            int m = math.bitmask(s <= best);
                            while (m != 0)
                            {
                                int l = math.tzcnt(m);
                                m &= m - 1;
                                float at = ((float*)&s)[l];
                                int f = ((int*)&data->blocks[b].id)[l];
                                if (at < best || at == best && f < found) { best = at; found = f; }
                            }
                        }
                    }
                    triangle[i] = found;
                    distSq[i] = best;
                }
            }
        }
    }
}
#endif
