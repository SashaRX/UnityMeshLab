// A four-wide tree collapsed from TriangleBvh's own nodes, and the three queries over it: what a Burst kernel written for speed
// would be (float4 only). The triangle test is Woop, Benthin, Wald 2013 in float without fused operations: the edge function of
// a shared edge is the same number with the other sign in both triangles, so no ray slips between them. Boxes keep a margin.
#pragma once
#include "simd4.h"

struct alignas(16) Wide
{
    struct alignas(64) Node { f4 lo[3], hi[3]; int child[4]; int pad[4]; };       // child: >= 0 a node, else ~(first block * 8 + blocks)
    struct alignas(16) Block { V3x4 a, ab, ac, b, c; int id[4]; };                 // 4 triangles, the last repeated in empty lanes
    std::vector<Node> nodes;
    std::vector<Block> blocks;
    const V3* verts; const int* tris; int triangleCount = 0;
    int depth = 0;
    enum { StackSize = 1024 };

    static float Area(const Node2& n) { V3 e = Sub(n.bMax, n.bMin); return e.x * e.y + e.y * e.z + e.z * e.x; }

    int Leaf(const Node2& n, const int* order)
    {
        int first = (int)blocks.size(), count = (n.triCount + 3) / 4;
        if (count == 0) return ~0;
        for (int k = 0; k < count; k++)
        {
            Block b;
            for (int l = 0; l < 4; l++)
            {
                int i = n.triStart + k * 4 + l, last = n.triStart + n.triCount - 1;
                int f = order[i < last ? i : last];
                V3 A = verts[tris[f * 3]], B = verts[tris[f * 3 + 1]], C = verts[tris[f * 3 + 2]], ab = Sub(B, A), ac = Sub(C, A);
                b.a.x[l] = A.x; b.a.y[l] = A.y; b.a.z[l] = A.z; b.b.x[l] = B.x; b.b.y[l] = B.y; b.b.z[l] = B.z;
                b.c.x[l] = C.x; b.c.y[l] = C.y; b.c.z[l] = C.z;
                b.ab.x[l] = ab.x; b.ab.y[l] = ab.y; b.ab.z[l] = ab.z; b.ac.x[l] = ac.x; b.ac.y[l] = ac.y; b.ac.z[l] = ac.z;
                b.id[l] = f;
            }
            blocks.push_back(b);
        }
        return ~(first * 8 + count);
    }

    // The range of a subtree in the order: TriangleBvh keeps a subtree's triangles together.
    static Node2 Range(const Node2* src, int at)
    {
        Node2 n = src[at]; if (n.left == -1) return n;
        int l = at, r = at; while (src[l].left != -1) l = src[l].left; while (src[r].right != -1) r = src[r].right;
        n.triStart = src[l].triStart; n.triCount = src[r].triStart + src[r].triCount - n.triStart;
        return n;
    }

    // Whether a node stays a node: a subtree of up to four triangles is one block, tested at once.
    static bool Opens(const Node2* src, int at) { return src[at].left != -1 && Range(src, at).triCount > 4; }

    int Collapse(const Node2* src, const int* order, int at, int level)
    {
        if (level > depth) depth = level;
        int kids[4] = { at }, n = 1;
        while (n < 4)
        {
            int pick = -1; float area = -1;
            for (int i = 0; i < n; i++) if (Opens(src, kids[i]) && Area(src[kids[i]]) > area) { area = Area(src[kids[i]]); pick = i; }
            if (pick < 0) break;
            int k = kids[pick]; kids[pick] = src[k].left; kids[n++] = src[k].right;
        }
        int me = (int)nodes.size(); nodes.emplace_back();
        for (int i = 0; i < 4; i++)
        {
            Node2 b; if (i < n) b = src[kids[i]];
            const float* lo = &b.bMin.x, * hi = &b.bMax.x;
            for (int a = 0; a < 3; a++) { nodes[me].lo[a][i] = i < n ? lo[a] : INFINITY; nodes[me].hi[a][i] = i < n ? hi[a] : -INFINITY; }
            int c = i >= n ? ~0 : !Opens(src, kids[i]) ? Leaf(Range(src, kids[i]), order) : Collapse(src, order, kids[i], level + 1);
            nodes[me].child[i] = c;
        }
        return me;
    }

    Wide(const Node2* src, const int* order, const V3* v, const int* t, int triangles) : verts(v), tris(t), triangleCount(triangles)
    {
        nodes.reserve(triangles / 4 + 8); blocks.reserve(triangles / 2 + 8);
        Collapse(src, order, 0, 0);
    }

    struct Frame { int kx, ky, kz; f4 sx, sy, sz, ox, oy, oz; };
    static Frame FrameOf(const AbiRay& r)
    {
        const float* d = &r.d.x; const float* o = &r.o.x; Frame f;
        float ax = std::fabs(d[0]), ay = std::fabs(d[1]), az = std::fabs(d[2]);
        f.kz = ax > ay ? (ax > az ? 0 : 2) : (ay > az ? 1 : 2);
        f.kx = (f.kz + 1) % 3; f.ky = (f.kx + 1) % 3;
        if (d[f.kz] < 0) { int t = f.kx; f.kx = f.ky; f.ky = t; }
        float dz = d[f.kz] == 0 ? 1e-30f : d[f.kz];
        f.sx = S(d[f.kx] / dz); f.sy = S(d[f.ky] / dz); f.sz = S(1 / dz);
        f.ox = S(o[f.kx]); f.oy = S(o[f.ky]); f.oz = S(o[f.kz]);
        return f;
    }

    // The lanes hit before maxT; t, u (weight of b), v (weight of c).
    static i4 Cross(const Frame& k, const Block& q, f4 maxT, f4& t, f4& u, f4& v)
    {
        const f4* A = &q.a.x, * B = &q.b.x, * C = &q.c.x; const f4 zero = S(0);
        f4 az = A[k.kz] - k.oz, bz = B[k.kz] - k.oz, cz = C[k.kz] - k.oz;
        f4 ax = (A[k.kx] - k.ox) - k.sx * az, ay = (A[k.ky] - k.oy) - k.sy * az;
        f4 bx = (B[k.kx] - k.ox) - k.sx * bz, by = (B[k.ky] - k.oy) - k.sy * bz;
        f4 cx = (C[k.kx] - k.ox) - k.sx * cz, cy = (C[k.ky] - k.oy) - k.sy * cz;
        f4 U = cx * by - cy * bx, V = ax * cy - ay * cx, W = bx * ay - by * ax;
        i4 in = ((U >= zero) & (V >= zero) & (W >= zero)) | ((U <= zero) & (V <= zero) & (W <= zero));
        if (!Mask(in)) return in;
        f4 det = U + V + W;
        i4 flat = det == zero;
        f4 inv = S(1) / Sel(flat, S(1), det);
        t = (U * az + V * bz + W * cz) * k.sz * inv;
        u = V * inv; v = W * inv;
        return in & ~flat & (t >= zero) & (t < maxT);
    }

    struct Slab { f4 o[3], inv[3]; int in[3], out[3]; };   // in, out: the planes of the node entered and left by, 0-2 lo, 3-5 hi
    static Slab SlabOf(const AbiRay& r)
    {
        Slab s; const float* d = &r.d.x; const float* o = &r.o.x;
        for (int a = 0; a < 3; a++)
        {
            float v = std::fabs(d[a]) < 1e-18f ? std::copysign(1e-18f, d[a]) : d[a];
            s.o[a] = S(o[a]); s.inv[a] = S(1 / v); s.in[a] = v < 0 ? a + 3 : a; s.out[a] = v < 0 ? a : a + 3;
        }
        return s;
    }
    // The children entered before maxT; the entry distances. The far side is widened by the rounding of the three operations (Ize 2013).
    static int Enter(const Slab& s, const Node& n, f4 maxT, f4& tn)
    {
        const f4* p = n.lo;
        f4 x0 = (p[s.in[0]] - s.o[0]) * s.inv[0], x1 = (p[s.out[0]] - s.o[0]) * s.inv[0];
        f4 y0 = (p[s.in[1]] - s.o[1]) * s.inv[1], y1 = (p[s.out[1]] - s.o[1]) * s.inv[1];
        f4 z0 = (p[s.in[2]] - s.o[2]) * s.inv[2], z1 = (p[s.out[2]] - s.o[2]) * s.inv[2];
        tn = Max(Max(x0, y0), Max(z0, S(0)));
        f4 tf = Min(Min(x1, y1), z1) * S(1.0000004f);
        return Mask((tn <= tf) & (tn <= maxT));
    }

    struct Entry { int child; float t; };
    // Pushes the lanes of m, the farthest first, so the nearest is on top.
    static void Push(Entry* stack, int& top, const Node& n, int m, f4 t)
    {
        int base = top;
        while (m)
        {
            int l = __builtin_ctz(m); m &= m - 1;
            Entry e { n.child[l], t[l] };
            int at = top++;
            while (at > base && stack[at - 1].t < e.t) { stack[at] = stack[at - 1]; at--; }
            stack[at] = e;
        }
    }

    bool Occluded(const AbiRay& r) const
    {
        if (!(r.maxDistance > 0)) return false;
        Slab s = SlabOf(r); Frame k = FrameOf(r); f4 maxT = S(r.maxDistance);
        int stack[StackSize]; int top = 0; stack[top++] = 0;
        while (top)
        {
            int c = stack[--top];
            if (c >= 0)
            {
                f4 tn; const Node& n = nodes[c]; int m = Enter(s, n, maxT, tn);
                while (m) { stack[top++] = n.child[__builtin_ctz(m)]; m &= m - 1; }
                continue;
            }
            c = ~c;
            for (int i = c >> 3, e = i + (c & 7); i < e; i++) { f4 t, u, v; if (Mask(Cross(k, blocks[i], maxT, t, u, v))) return true; }
        }
        return false;
    }

    AbiHit Intersect(const AbiRay& r) const
    {
        AbiHit best { -1, 0, 0, 0 };
        if (!(r.maxDistance > 0)) return best;
        Slab s = SlabOf(r); Frame k = FrameOf(r); float far = r.maxDistance;
        Entry stack[StackSize]; int top = 0; stack[top++] = { 0, 0 };
        while (top)
        {
            Entry at = stack[--top];
            if (at.t > far) continue;
            int c = at.child;
            if (c >= 0) { f4 tn; const Node& n = nodes[c]; int m = Enter(s, n, S(far), tn); if (m) Push(stack, top, n, m, tn); continue; }
            c = ~c;
            for (int i = c >> 3, e = i + (c & 7); i < e; i++)
            {
                f4 t, u, v; int m = Mask(Cross(k, blocks[i], S(far), t, u, v));
                while (m) { int l = __builtin_ctz(m); m &= m - 1; if (t[l] < far) { far = t[l]; best = { blocks[i].id[l], t[l], u[l], v[l] }; } }
            }
        }
        return best;
    }

    AbiNear Nearest(V3 p, float maxDistance) const
    {
        bool bounded = maxDistance > 0 && maxDistance < 1e18f;
        float best = bounded ? maxDistance * maxDistance : FLT_MAX; int found = -1;
        f4 px = S(p.x), py = S(p.y), pz = S(p.z), zero = S(0);
        Entry stack[StackSize]; int top = 0; stack[top++] = { 0, 0 };
        while (top)
        {
            Entry at = stack[--top];
            if (at.t > best) continue;
            int c = at.child;
            if (c >= 0)
            {
                const Node& n = nodes[c];
                f4 x = Max(zero, Max(n.lo[0] - px, px - n.hi[0])), y = Max(zero, Max(n.lo[1] - py, py - n.hi[1])), z = Max(zero, Max(n.lo[2] - pz, pz - n.hi[2]));
                f4 d = x * x + y * y + z * z;
                int m = Mask(d <= S(best));
                if (m) Push(stack, top, n, m, d);
                continue;
            }
            c = ~c;
            for (int i = c >> 3, e = i + (c & 7); i < e; i++)
            {
                const Block& q = blocks[i];
                f4 d = DistSq4({ px - q.a.x, py - q.a.y, pz - q.a.z }, q.ab, q.ac);
                int m = Mask(d <= S(best));
                while (m) { int l = __builtin_ctz(m); m &= m - 1; if (d[l] < best || (d[l] == best && q.id[l] < found)) { best = d[l]; found = q.id[l]; } }
            }
        }
        if (found < 0) return { -1, best, { 0, 0, 0 } };
        V3 q = Closest(p, verts[tris[found * 3]], verts[tris[found * 3 + 1]], verts[tris[found * 3 + 2]]), d = Sub(q, p);
        return { found, Dot(d, d), q };
    }
};
