// tinybvh (MIT, github.com/jbikker/tinybvh, not in this repository: give its folder to the compiler) behind the meshlab-rays ABI.
// TINY_WIDE: BVH4_CPU, its fastest CPU layout (Moeller-Trumbore); else BVH, the two-wide one, with WATERTIGHT_TRITEST.
// TINY_HQ: spatial splits. tinybvh has no nearest-point query: on BVH4_CPU it is written here over its nodes; BVH has none.
#define TINYBVH_IMPLEMENTATION
#ifndef TINY_WIDE
#define WATERTIGHT_TRITEST
#endif
#define NO_DOUBLE_PRECISION_SUPPORT
#define NO_VOXEL_SUPPORT
#include "tiny_bvh.h"
#include "simd4.h"
namespace {
struct Scene
{
#ifdef TINY_WIDE
    typedef tinybvh::BVH4_CPU Tree;
#else
    typedef tinybvh::BVH Tree;
#endif
    Tree tree; std::vector<tinybvh::bvhvec4> verts; std::vector<uint32_t> index;
    Scene(const V3* v, int n, const int* t, int triangles) : verts((size_t)n), index(t, t + (size_t)triangles * 3)
    {
        for (int i = 0; i < n; i++) verts[(size_t)i] = tinybvh::bvhvec4(v[i].x, v[i].y, v[i].z, 0);
#ifdef TINY_HQ
        tree.BuildHQ(verts.data(), index.data(), (uint32_t)triangles);
#else
        tree.Build(verts.data(), index.data(), (uint32_t)triangles);
#endif
    }
    bool Occluded(const AbiRay& r) const
    {
        if (!(r.maxDistance > 0)) return false;
        tinybvh::Ray q({ r.o.x, r.o.y, r.o.z }, { r.d.x, r.d.y, r.d.z }, r.maxDistance);
        return tree.IsOccluded(q);
    }
    AbiHit Intersect(const AbiRay& r) const
    {
        if (!(r.maxDistance > 0)) return { -1, 0, 0, 0 };
        tinybvh::Ray q({ r.o.x, r.o.y, r.o.z }, { r.d.x, r.d.y, r.d.z }, r.maxDistance);
        q.hit.prim = 0xffffffffu;
        tree.Intersect(q);
        if (q.hit.prim == 0xffffffffu) return { -1, 0, 0, 0 };
        return { (int)q.hit.prim, q.hit.t, q.hit.u, q.hit.v };
    }
    AbiNear Nearest(V3 p, float maxDistance) const
    {
#ifdef TINY_WIDE
        bool bounded = maxDistance > 0 && maxDistance < 1e18f;
        float best = bounded ? maxDistance * maxDistance : FLT_MAX; int found = -1;
        f4 px = S(p.x), py = S(p.y), pz = S(p.z), zero = S(0);
        struct Entry { uint32_t child; float t; } stack[512]; int top = 0; stack[top++] = { 0, 0 };
        while (top)
        {
            Entry at = stack[--top];
            if (at.t > best) continue;
            if (!(at.child & Tree::LEAF_BIT))
            {
                const auto* n = (const Tree::BVHNode*)(tree.bvh4Data + at.child);
                #define L(f) (*(const f4*)n->f)
                f4 x = Max(zero, Max(L(xmin) - px, px - L(xmax))), y = Max(zero, Max(L(ymin) - py, py - L(ymax))), z = Max(zero, Max(L(zmin) - pz, pz - L(zmax)));
                #undef L
                f4 d = x * x + y * y + z * z;
                int m = Mask(d <= S(best)), base = top;
                while (m)
                {
                    int l = __builtin_ctz(m); m &= m - 1;
                    if (n->child[l] & Tree::EMPTY_BIT) continue;
                    Entry e { n->child[l], d[l] }; int k = top++;
                    while (k > base && stack[k - 1].t < e.t) { stack[k] = stack[k - 1]; k--; }
                    stack[k] = e;
                }
                continue;
            }
            const auto* q = (const tinybvh::BVHTri4Leaf*)(tree.bvh4Data + (at.child & 0x1fffffff));
            #define L(f) (*(const f4*)q->f)
            f4 d = DistSq4({ px - L(v0x), py - L(v0y), pz - L(v0z) }, { L(e1x), L(e1y), L(e1z) }, { L(e2x), L(e2y), L(e2z) });
            #undef L
            int m = Mask(d <= S(best));
            while (m) { int l = __builtin_ctz(m); m &= m - 1; int id = (int)q->primIdx[l]; if (d[l] < best || (d[l] == best && id < found)) { best = d[l]; found = id; } }
        }
        if (found < 0) return { -1, best, { 0, 0, 0 } };
        auto at = [&](int c) { const auto& w = verts[index[(size_t)found * 3 + c]]; return V3 { w.x, w.y, w.z }; };
        V3 q = Closest(p, at(0), at(1), at(2)), d = Sub(q, p);
        return { found, Dot(d, d), q };
#else
        return { -2, 0, { 0, 0, 0 } };
#endif
    }
};
}
API void* meshLabRaysCreate(const V3* v, int n, const int* t, int triangles) { return new Scene(v, n, t, triangles); }
BATCHES(Scene)
