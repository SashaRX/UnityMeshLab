// tree.h — the ray kernel of meshlab-rays: a four-wide bounding volume tree over one static triangle mesh and its three
// queries (is anything on a segment, the closest hit, the nearest point). A node tests its four children at once, a leaf's
// block four triangles at once (simd4.h).
//
// Triangles are hit from either side by the watertight test of Woop, Benthin and Wald (2013): the edge function of an edge
// two triangles share is the same number with the other sign in both, and 0 counts as inside, so no ray slips between them.
// A box's far side is moved out by the rounding of its three operations (Ize 2013), so a triangle is never missed for its box.
// The answers do not hang on the tree's shape: at a tie the triangle of the lower number is named.
//
// Every query takes a filter: whether a triangle (or, for Occluded, a point of it) counts at all.
#pragma once
#include "build.h"
#include "simd4.h"
#include <cfloat>
#include <cmath>
#include <vector>

namespace meshlab {

struct Ray { V3 origin, direction; float maxDistance; };      // 28 bytes
struct Hit { int triangle; float distance, u, v; };           // 16 bytes: u, v weigh the triangle's 2nd and 3rd corners
struct Near { int triangle; float distSq; V3 point; };        // 20 bytes

MESHLAB_INLINE V3 Sub(V3 a, V3 b) { return { a.x - b.x, a.y - b.y, a.z - b.z }; }
MESHLAB_INLINE V3 Mad(V3 a, float s, V3 b) { return { a.x + s * b.x, a.y + s * b.y, a.z + s * b.z }; }
MESHLAB_INLINE float Dot(V3 a, V3 b) { return a.x * b.x + a.y * b.y + a.z * b.z; }

// The closest point of a triangle (Ericson, Real-Time Collision Detection 5.1.5), as TriangleBvh.ClosestPointOnTriangle.
V3 ClosestPoint(V3 p, V3 a, V3 b, V3 c);

// Every triangle counts.
struct TakeAll
{
    MESHLAB_INLINE bool operator()(int) const { return true; }
    MESHLAB_INLINE bool operator()(int, float, float) const { return true; }
};

class Tree
{
public:
    // Triangles with a corner that is no number, or so far out that a distance to it cannot be told, are left out.
    // Throws std::bad_alloc.
    Tree(const V3* vertices, int vertexCount, const int* indices, int triangleCount);

    // Whether a triangle crosses the ray before its maxDistance where take(triangle, u, v) lets it.
    template<class Take> bool Occluded(const Ray& ray, const Take& take) const;

    // The closest hit from `from` on, before the ray's maxDistance; triangle -1 for none.
    template<class Take> Hit Intersect(const Ray& ray, float from, const Take& take) const;

    // The nearest point closer than reach (0 or less, or past 1e18: no limit); triangle -1 for none, distSq the bound searched.
    template<class Take> Near Nearest(V3 p, float reach, const Take& take) const;

private:
    // planes: the children's low x, y, z, then the high ones.
    // child: a node's number, or ~(first block * 8 + blocks) of a leaf; an unused lane has an empty box, which nothing enters.
    struct alignas(16) Node { float planes[6][4]; int child[4]; };
    // Four triangles; a leaf's last block repeats its last triangle in the lanes left over.
    struct alignas(16) Block { float a[3][4], b[3][4], c[3][4]; int id[4]; };

    // A node taken off the stack puts four on it at most.
    static constexpr int StackSize = 3 * MaxDepth + 4;

    std::vector<Node> nodes;
    std::vector<Block> blocks;

    int Widen(const std::vector<BuildNode>& tree, const std::vector<Item>& items, const V3* vertices, const int* indices, int at);
    int Leaf(const BuildNode& n, const std::vector<Item>& items, const V3* vertices, const int* indices);

    // The ray turned to run along +z, its largest axis: per axis the vertices' order, the shear and the origin.
    struct Frame
    {
        int kx, ky, kz;
        F4 sx, sy, sz, ox, oy, oz;

        explicit Frame(const Ray& r)
        {
            const float d[3] = { r.direction.x, r.direction.y, r.direction.z }, o[3] = { r.origin.x, r.origin.y, r.origin.z };
            float ax = std::fabs(d[0]), ay = std::fabs(d[1]), az = std::fabs(d[2]);
            kz = ax > ay ? (ax > az ? 0 : 2) : (ay > az ? 1 : 2);
            kx = kz == 2 ? 0 : kz + 1;
            ky = kx == 2 ? 0 : kx + 1;
            if (d[kz] < 0) { int t = kx; kx = ky; ky = t; }
            float dz = d[kz] == 0 ? 1e-30f : d[kz];     // a direction of no length hits nothing anyway
            sx = Set(d[kx] / dz); sy = Set(d[ky] / dz); sz = Set(1 / dz);
            ox = Set(o[kx]); oy = Set(o[ky]); oz = Set(o[kz]);
        }
    };

    // The planes of a box the ray enters and leaves by, per axis: their place among a node's six rows, the low planes first.
    struct Slab
    {
        F4 o[3], inv[3];
        int in[3], out[3];

        explicit Slab(const Ray& r)
        {
            const float d[3] = { r.direction.x, r.direction.y, r.direction.z }, at[3] = { r.origin.x, r.origin.y, r.origin.z };
            for (int a = 0; a < 3; a++)
            {
                float v = std::fabs(d[a]) < 1e-18f ? std::copysign(1e-18f, d[a]) : d[a];
                o[a] = Set(at[a]); inv[a] = Set(1 / v);
                in[a] = v < 0 ? a + 3 : a; out[a] = v < 0 ? a : a + 3;
            }
        }
    };

    // The children the ray is in somewhere from `from` to `to`, and where it enters them.
    static MESHLAB_INLINE int Enter(const Slab& s, const Node& n, F4 from, F4 to, F4& entry)
    {
        F4 x0 = (Load(n.planes[s.in[0]]) - s.o[0]) * s.inv[0], x1 = (Load(n.planes[s.out[0]]) - s.o[0]) * s.inv[0];
        F4 y0 = (Load(n.planes[s.in[1]]) - s.o[1]) * s.inv[1], y1 = (Load(n.planes[s.out[1]]) - s.o[1]) * s.inv[1];
        F4 z0 = (Load(n.planes[s.in[2]]) - s.o[2]) * s.inv[2], z1 = (Load(n.planes[s.out[2]]) - s.o[2]) * s.inv[2];
        entry = Max(Max(x0, y0), Max(z0, from));
        F4 leave = Min(Min(x1, y1), z1) * Set(1.0000004f);
        return Bits((entry <= leave) & (entry <= to));
    }

    // The lanes of a block the ray hits from `from` to `to`, both counted; the distances t and the weights u of b, v of c.
    static MESHLAB_INLINE int Cross(const Frame& k, const Block& q, F4 from, F4 to, F4& t, F4& u, F4& v)
    {
        const F4 zero = Set(0);
        F4 az = Load(q.a[k.kz]) - k.oz, bz = Load(q.b[k.kz]) - k.oz, cz = Load(q.c[k.kz]) - k.oz;
        F4 ax = (Load(q.a[k.kx]) - k.ox) - k.sx * az, ay = (Load(q.a[k.ky]) - k.oy) - k.sy * az;
        F4 bx = (Load(q.b[k.kx]) - k.ox) - k.sx * bz, by = (Load(q.b[k.ky]) - k.oy) - k.sy * bz;
        F4 cx = (Load(q.c[k.kx]) - k.ox) - k.sx * cz, cy = (Load(q.c[k.ky]) - k.oy) - k.sy * cz;
        F4 U = cx * by - cy * bx, V = ax * cy - ay * cx, W = bx * ay - by * ax;
        M4 in = ((U >= zero) & (V >= zero) & (W >= zero)) | ((U <= zero) & (V <= zero) & (W <= zero));
        if (!Bits(in)) return 0;
        F4 det = U + V + W;
        M4 flat = det == zero;      // the ray in the triangle's plane, or a triangle without area
        F4 inv = Set(1) / Select(flat, Set(1), det);
        t = (U * az + V * bz + W * cz) * k.sz * inv;
        u = V * inv; v = W * inv;
        return Bits(AndNot(in & (t >= from) & (t <= to), flat));
    }

    static F4 NearSq(const F4 p[3], const Block& q);

    struct Entry { int child; float at; };

    // Puts the lanes of `bits` on the stack, the farthest first, so the nearest is on top.
    static MESHLAB_INLINE void Push(Entry* stack, int& top, const Node& n, int bits, F4 at)
    {
        float t[4];
        Store(t, at);
        int base = top;
        for (; bits; bits &= bits - 1)
        {
            int l = Lowest(bits), k = top++;
            for (; k > base && stack[k - 1].at < t[l]; k--) stack[k] = stack[k - 1];
            stack[k] = { n.child[l], t[l] };
        }
    }

    // The largest float below maxDistance: hits up to it are those before maxDistance.
    static float Before(float maxDistance) { return std::nextafterf(maxDistance, 0.0f); }
};

template<class Take> bool Tree::Occluded(const Ray& ray, const Take& take) const
{
    if (!(ray.maxDistance > 0)) return false;
    Slab s(ray);
    Frame k(ray);
    F4 zero = Set(0), to = Set(Before(ray.maxDistance));
    int stack[StackSize], top = 0;
    stack[top++] = 0;
    while (top)
    {
        int c = stack[--top];
        if (c >= 0)
        {
            const Node& n = nodes[(size_t)c];
            F4 entry;
            for (int bits = Enter(s, n, zero, to, entry); bits; bits &= bits - 1) stack[top++] = n.child[Lowest(bits)];
            continue;
        }
        c = ~c;
        for (int i = c >> 3, end = i + (c & 7); i < end; i++)
        {
            F4 t, u, v;
            int bits = Cross(k, blocks[(size_t)i], zero, to, t, u, v);
            if (!bits) continue;
            float us[4], vs[4];
            Store(us, u); Store(vs, v);
            for (; bits; bits &= bits - 1)
            {
                int l = Lowest(bits);
                if (take(blocks[(size_t)i].id[l], us[l], vs[l])) return true;
            }
        }
    }
    return false;
}

template<class Take> Hit Tree::Intersect(const Ray& ray, float from, const Take& take) const
{
    Hit best { -1, 0, 0, 0 };
    if (!(ray.maxDistance > 0)) return best;
    Slab s(ray);
    Frame k(ray);
    float to = Before(ray.maxDistance);
    // A box may end a rounding short of a hit in it.
    F4 first = Set(from), boxFirst = Set(from * 0.99999f);
    Entry stack[StackSize];
    int top = 0;
    stack[top++] = { 0, 0 };
    while (top)
    {
        Entry e = stack[--top];
        if (e.at > to) continue;
        if (e.child >= 0)
        {
            const Node& n = nodes[(size_t)e.child];
            F4 entry;
            int bits = Enter(s, n, boxFirst, Set(to), entry);
            if (bits) Push(stack, top, n, bits, entry);
            continue;
        }
        int c = ~e.child;
        for (int i = c >> 3, end = i + (c & 7); i < end; i++)
        {
            const Block& q = blocks[(size_t)i];
            F4 t, u, v;
            int bits = Cross(k, q, first, Set(to), t, u, v);
            if (!bits) continue;
            float ts[4], us[4], vs[4];
            Store(ts, t); Store(us, u); Store(vs, v);
            for (; bits; bits &= bits - 1)
            {
                int l = Lowest(bits), id = q.id[l];
                bool closer = best.triangle < 0 || ts[l] < to || (ts[l] == to && id < best.triangle);
                if (!closer || !take(id)) continue;
                to = ts[l];
                best = { id, ts[l], us[l], vs[l] };
            }
        }
    }
    return best;
}

template<class Take> Near Tree::Nearest(V3 p, float reach, const Take& take) const
{
    bool bounded = reach > 0 && reach < 1e18f;
    float best = bounded ? reach * reach : FLT_MAX;
    Near none { -1, best, { 0, 0, 0 } };
    const F4 at[3] = { Set(p.x), Set(p.y), Set(p.z) }, zero = Set(0);
    int found = -1, foundBlock = 0, foundLane = 0;
    Entry stack[StackSize];
    int top = 0;
    stack[top++] = { 0, 0 };
    while (top)
    {
        Entry e = stack[--top];
        if (e.at > best) continue;
        if (e.child >= 0)
        {
            const Node& n = nodes[(size_t)e.child];
            F4 x = Max(zero, Max(Load(n.planes[0]) - at[0], at[0] - Load(n.planes[3])));
            F4 y = Max(zero, Max(Load(n.planes[1]) - at[1], at[1] - Load(n.planes[4])));
            F4 z = Max(zero, Max(Load(n.planes[2]) - at[2], at[2] - Load(n.planes[5])));
            F4 d = x * x + y * y + z * z;
            int bits = Bits(d <= Set(best));
            if (bits) Push(stack, top, n, bits, d);
            continue;
        }
        int c = ~e.child;
        for (int i = c >> 3, end = i + (c & 7); i < end; i++)
        {
            const Block& q = blocks[(size_t)i];
            F4 d = NearSq(at, q);
            int bits = Bits(d <= Set(best));
            if (!bits) continue;
            float ds[4];
            Store(ds, d);
            for (; bits; bits &= bits - 1)
            {
                int l = Lowest(bits), id = q.id[l];
                if (!(ds[l] < best || (ds[l] == best && id < found)) || !take(id)) continue;
                best = ds[l]; found = id; foundBlock = i; foundLane = l;
            }
        }
    }
    if (found < 0) return none;
    // The point itself, worked out for the one triangle found.
    const Block& q = blocks[(size_t)foundBlock];
    int l = foundLane;
    V3 point = ClosestPoint(p, { q.a[0][l], q.a[1][l], q.a[2][l] }, { q.b[0][l], q.b[1][l], q.b[2][l] }, { q.c[0][l], q.c[1][l], q.c[2][l] });
    V3 d = Sub(point, p);
    return { found, Dot(d, d), point };
}

// The squared distances from p to a block's triangles: Ericson's regions as in ClosestPoint, all worked out, the one that
// holds selected in the order ClosestPoint tests them.
MESHLAB_INLINE F4 Tree::NearSq(const F4 p[3], const Block& q)
{
    const F4 zero = Set(0), one = Set(1);
    F4 ab[3], ac[3], ap[3], bp[3], cp[3];
    for (int k = 0; k < 3; k++)
    {
        F4 a = Load(q.a[k]);
        ab[k] = Load(q.b[k]) - a; ac[k] = Load(q.c[k]) - a; ap[k] = p[k] - a;
        bp[k] = ap[k] - ab[k]; cp[k] = ap[k] - ac[k];
    }
    auto dot = [](const F4 a[3], const F4 b[3]) { return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]; };
    F4 d1 = dot(ab, ap), d2 = dot(ac, ap), d3 = dot(ab, bp), d4 = dot(ac, bp), d5 = dot(ab, cp), d6 = dot(ac, cp);
    F4 va = d3 * d6 - d5 * d4, vb = d5 * d2 - d1 * d6, vc = d1 * d4 - d3 * d2;
    F4 sum = va + vb + vc;
    M4 area = zero < sum;
    F4 inv = one / Select(area, sum, one);
    F4 v = vb * inv, w = vc * inv;                                                   // inside
    F4 e = (d4 - d3) + (d5 - d6), t = (d4 - d3) / Select(e == zero, one, e);
    M4 bc = (va <= zero) & (d4 - d3 >= zero) & (d5 - d6 >= zero);
    v = Select(bc, one - t, v); w = Select(bc, t, w);
    F4 g = d2 - d6;
    M4 edgeAc = (vb <= zero) & (d2 >= zero) & (d6 <= zero);
    v = Select(edgeAc, zero, v); w = Select(edgeAc, d2 / Select(g == zero, one, g), w);
    M4 atC = (d6 >= zero) & (d5 <= d6);
    v = Select(atC, zero, v); w = Select(atC, one, w);
    F4 h = d1 - d3;
    M4 edgeAb = (vc <= zero) & (d1 >= zero) & (d3 <= zero);
    v = Select(edgeAb, d1 / Select(h == zero, one, h), v); w = Select(edgeAb, zero, w);
    M4 atB = (d3 >= zero) & (d4 <= d3);
    v = Select(atB, one, v); w = Select(atB, zero, w);
    M4 atA = (d1 <= zero) & (d2 <= zero);
    v = Select(atA, zero, v); w = Select(atA, zero, w);
    F4 off[3];
    for (int k = 0; k < 3; k++) off[k] = ap[k] - v * ab[k] - w * ac[k];
    // A triangle without area that no region took: its nearest corner.
    M4 taken = area | bc | edgeAc | atC | edgeAb | atB | atA;
    return Select(taken, dot(off, off), Min(dot(ap, ap), Min(dot(bp, bp), dot(cp, cp))));
}

} // namespace meshlab
