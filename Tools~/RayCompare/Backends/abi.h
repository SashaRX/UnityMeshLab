// The part of the meshlab-rays ABI the comparison calls (Native~/src/meshlab_rays.cpp), for the other backends.
#pragma once
#include <cfloat>
#include <cmath>
#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <new>
#include <vector>
#define API extern "C" __attribute__((visibility("default")))
struct V3 { float x, y, z; };
struct AbiRay { V3 o, d; float maxDistance; };
struct AbiHit { int triangle; float distance, u, v; };
struct AbiNear { int triangle; float distSq; V3 point; };
// TriangleBvh.Node.
struct Node2 { V3 bMin, bMax; int left, right, triStart, triCount; };
static_assert(sizeof(AbiRay) == 28 && sizeof(AbiHit) == 16 && sizeof(AbiNear) == 20 && sizeof(Node2) == 40, "managed ABI");

static inline V3 Sub(V3 a, V3 b) { return { a.x - b.x, a.y - b.y, a.z - b.z }; }
static inline V3 Mad(V3 a, float s, V3 b) { return { a.x + s * b.x, a.y + s * b.y, a.z + s * b.z }; }
static inline float Dot(V3 a, V3 b) { return a.x * b.x + a.y * b.y + a.z * b.z; }

// meshlab_rays.cpp's Closest.
static inline V3 Closest(V3 p, V3 a, V3 b, V3 c)
{
    V3 ab = Sub(b, a), ac = Sub(c, a), ap = Sub(p, a);
    float d1 = Dot(ab, ap), d2 = Dot(ac, ap);
    if (d1 <= 0 && d2 <= 0) return a;
    V3 bp = Sub(p, b); float d3 = Dot(ab, bp), d4 = Dot(ac, bp);
    if (d3 >= 0 && d4 <= d3) return b;
    float vc = d1 * d4 - d3 * d2;
    if (vc <= 0 && d1 >= 0 && d3 <= 0) return Mad(a, d1 / (d1 - d3), ab);
    V3 cp = Sub(p, c); float d5 = Dot(ab, cp), d6 = Dot(ac, cp);
    if (d6 >= 0 && d5 <= d6) return c;
    float vb = d5 * d2 - d1 * d6;
    if (vb <= 0 && d2 >= 0 && d6 <= 0) return Mad(a, d2 / (d2 - d6), ac);
    float va = d3 * d6 - d5 * d4;
    if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return Mad(b, (d4 - d3) / ((d4 - d3) + (d5 - d6)), Sub(c, b));
    float sum = va + vb + vc;
    if (!(sum > 0))
    {
        float da = Dot(ap, ap), db = Dot(bp, bp), dc = Dot(cp, cp);
        return da <= db && da <= dc ? a : db <= dc ? b : c;
    }
    float denom = 1 / sum;
    return Mad(Mad(a, vb * denom, ab), vc * denom, ac);
}

// The batch entries over a scene type with Occluded, Intersect and Nearest.
#define BATCHES(SCENE) \
API int meshLabRaysOccluded(const void* s, const AbiRay* r, int n, uint8_t* out) { for (int i = 0; i < n; i++) out[i] = static_cast<const SCENE*>(s)->Occluded(r[i]); return 1; } \
API int meshLabRaysIntersect(const void* s, const AbiRay* r, int n, AbiHit* out) { for (int i = 0; i < n; i++) out[i] = static_cast<const SCENE*>(s)->Intersect(r[i]); return 1; } \
API int meshLabRaysNearest(const void* s, const V3* p, const float* m, int n, AbiNear* out) { for (int i = 0; i < n; i++) out[i] = static_cast<const SCENE*>(s)->Nearest(p[i], m ? m[i] : 0); return 1; } \
API void meshLabRaysDestroy(void* s) { delete static_cast<SCENE*>(s); }
