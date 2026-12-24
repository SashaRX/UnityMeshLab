// The Burst kernels Mesh Lab has today (Editor/Burst: VisibilityBurstRays.Walk, ProbeBurstRays.Ray and Nearest), line for line
// in C++: Burst itself runs only inside Unity. Clang is the same LLVM back end; built without fused or fast floating point as
// their FloatMode.Strict asks. A stand-in, not a measurement of Burst.
#include "abi.h"
namespace {
float C(const V3& v, int a) { return a == 0 ? v.x : a == 1 ? v.y : v.z; }
struct Frame
{
    int kx, ky, kz; float sx, sy, sz;
    explicit Frame(V3 d)
    {
        V3 a { std::fabs(d.x), std::fabs(d.y), std::fabs(d.z) };
        kz = a.x > a.y ? (a.x > a.z ? 0 : 2) : (a.y > a.z ? 1 : 2);
        kx = kz + 1; if (kx == 3) kx = 0;
        ky = kx + 1; if (ky == 3) ky = 0;
        if (C(d, kz) < 0) { int t = kx; kx = ky; ky = t; }
        float dz = C(d, kz); if (dz == 0) dz = 1e-30f;
        sx = C(d, kx) / dz; sy = C(d, ky) / dz; sz = 1 / dz;
    }
};
inline float Mx(float a, float b) { return a > b ? a : b; }
inline float Mn(float a, float b) { return a < b ? a : b; }
inline bool EnterSlab(float o, float d, float lo, float hi, float& tmin, float& tmax)
{
    if (std::fabs(d) < 1e-8f) return !(o < lo || o > hi);
    float inv = 1 / d, t1 = (float)(((double)lo - o) * inv), t2 = (float)(((double)hi - o) * inv);
    if (t1 > t2) { float t = t1; t1 = t2; t2 = t; }
    tmin = Mx(tmin, t1); tmax = Mn(tmax, t2);
    return !(tmin > tmax);
}
inline bool Enters(V3 o, V3 d, V3 lo, V3 hi, float maxT, float& enter)
{
    float tmin = 0, tmax = maxT; enter = 0;
    if (!EnterSlab(o.x, d.x, lo.x, hi.x, tmin, tmax) || !EnterSlab(o.y, d.y, lo.y, hi.y, tmin, tmax) || !EnterSlab(o.z, d.z, lo.z, hi.z, tmin, tmax)) return false;
    enter = tmin; return true;
}
inline bool Watertight(const Frame& k, V3 o, V3 a, V3 b, V3 c, float maxT, float& t, V3& bary)
{
    a = Sub(a, o); b = Sub(b, o); c = Sub(c, o);
    float az = C(a, k.kz), bz = C(b, k.kz), cz = C(c, k.kz);
    float ax = (float)(C(a, k.kx) - (double)k.sx * az), ay = (float)(C(a, k.ky) - (double)k.sy * az);
    float bx = (float)(C(b, k.kx) - (double)k.sx * bz), by = (float)(C(b, k.ky) - (double)k.sy * bz);
    float cx = (float)(C(c, k.kx) - (double)k.sx * cz), cy = (float)(C(c, k.ky) - (double)k.sy * cz);
    float U = (float)((double)cx * by - (double)cy * bx), V = (float)((double)ax * cy - (double)ay * cx), W = (float)((double)bx * ay - (double)by * ax);
    if ((U < 0 || V < 0 || W < 0) && (U > 0 || V > 0 || W > 0)) return false;
    float det = (float)((double)U + V + W);
    if (det == 0) return false;
    float T = (float)(U * ((double)k.sz * az) + V * ((double)k.sz * bz) + W * ((double)k.sz * cz));
    float sign = det < 0 ? -1.f : 1.f, Ts = T * sign, dets = det * sign;
    if (Ts < 0 || Ts >= (double)maxT * dets) return false;
    float rcp = 1 / det; t = T * rcp; bary = { U * rcp, V * rcp, W * rcp };
    return true;
}
// ProbeBurstRays.MonoMath.
inline float Dd(V3 a, V3 b) { return (float)((double)a.x * b.x + (double)a.y * b.y + (double)a.z * b.z); }
inline float BoxDistSq(V3 lo, V3 hi, V3 p)
{
    float dx = Mx(0, Mx(lo.x - p.x, p.x - hi.x)), dy = Mx(0, Mx(lo.y - p.y, p.y - hi.y)), dz = Mx(0, Mx(lo.z - p.z, p.z - hi.z));
    return (float)((double)dx * dx + (double)dy * dy + (double)dz * dz);
}
inline V3 MonoClosest(V3 p, V3 a, V3 b, V3 c)
{
    V3 ab = Sub(b, a), ac = Sub(c, a), ap = Sub(p, a);
    float d1 = Dd(ab, ap), d2 = Dd(ac, ap); if (d1 <= 0 && d2 <= 0) return a;
    V3 bp = Sub(p, b); float d3 = Dd(ab, bp), d4 = Dd(ac, bp); if (d3 >= 0 && d4 <= d3) return b;
    float vc = (float)((double)d1 * d4 - (double)d3 * d2);
    if (vc <= 0 && d1 >= 0 && d3 <= 0) return Mad(a, (float)(d1 / ((double)d1 - d3)), ab);
    V3 cp = Sub(p, c); float d5 = Dd(ab, cp), d6 = Dd(ac, cp); if (d6 >= 0 && d5 <= d6) return c;
    float vb = (float)((double)d5 * d2 - (double)d1 * d6);
    if (vb <= 0 && d2 >= 0 && d6 <= 0) return Mad(a, (float)(d2 / ((double)d2 - d6)), ac);
    float va = (float)((double)d3 * d6 - (double)d5 * d4); double e43 = (double)d4 - d3, e56 = (double)d5 - d6;
    if (va <= 0 && e43 >= 0 && e56 >= 0) return Mad(b, (float)(e43 / (e43 + e56)), Sub(c, b));
    float sum = (float)((double)va + vb + vc);
    if (!(sum > 0)) { float da = Dd(ap, ap), db = Dd(bp, bp), dc = Dd(cp, cp); return da <= db && da <= dc ? a : db <= dc ? b : c; }
    float denom = 1 / sum; return Mad(Mad(a, vb * denom, ab), vc * denom, ac);
}
struct Tree
{
    const Node2* nodes; const int* order; const V3* v; const int* tris; int path;
    V3 At(int f, int c) const { return v[tris[f * 3 + c]]; }
    void Children(const Node2& n, V3 o, V3 d, float maxT, int* stack, int& top) const
    {
        Node2 l = nodes[n.left], r = nodes[n.right]; float tl, tr;
        bool hl = Enters(o, d, l.bMin, l.bMax, maxT, tl), hr = Enters(o, d, r.bMin, r.bMax, maxT, tr);
        if (hl && hr) { bool first = tl <= tr; stack[top++] = first ? n.right : n.left; stack[top++] = first ? n.left : n.right; }
        else if (hl) stack[top++] = n.left; else if (hr) stack[top++] = n.right;
    }
    bool Occluded(const AbiRay& r) const
    {
        Frame k(r.d); int* stack = (int*)alloca((path + 2) * 4); int top = 0; stack[top++] = 0;
        while (top)
        {
            Node2 n = nodes[stack[--top]]; float e, t; V3 w;
            if (!Enters(r.o, r.d, n.bMin, n.bMax, r.maxDistance, e)) continue;
            if (n.left != -1) { Children(n, r.o, r.d, r.maxDistance, stack, top); continue; }
            for (int i = n.triStart; i < n.triStart + n.triCount; i++) { int f = order[i]; if (Watertight(k, r.o, At(f, 0), At(f, 1), At(f, 2), r.maxDistance, t, w)) return true; }
        }
        return false;
    }
    AbiHit Intersect(const AbiRay& r) const
    {
        Frame k(r.d); int* stack = (int*)alloca((path + 2) * 4); int top = 0; stack[top++] = 0;
        AbiHit best { -1, r.maxDistance, 0, 0 };
        while (top)
        {
            Node2 n = nodes[stack[--top]]; float e, t; V3 w;
            if (!Enters(r.o, r.d, n.bMin, n.bMax, best.distance, e)) continue;
            if (n.left != -1) { Children(n, r.o, r.d, best.distance, stack, top); continue; }
            for (int i = n.triStart; i < n.triStart + n.triCount; i++)
            {
                int f = order[i];
                if (Watertight(k, r.o, At(f, 0), At(f, 1), At(f, 2), best.distance, t, w) && t > 0) best = { f, t, w.y, w.z };
            }
        }
        return best;
    }
    AbiNear Nearest(V3 p, float m) const
    {
        AbiNear best { -1, m > 0 && m < 1e18f ? m * m : FLT_MAX, { 0, 0, 0 } };
        int* stack = (int*)alloca((path + 2) * 4); int top = 0; stack[top++] = 0;
        while (top)
        {
            Node2 n = nodes[stack[--top]];
            if (BoxDistSq(n.bMin, n.bMax, p) >= best.distSq) continue;
            if (n.left == -1)
            {
                for (int i = n.triStart; i < n.triStart + n.triCount; i++)
                {
                    int f = order[i]; V3 q = MonoClosest(p, At(f, 0), At(f, 1), At(f, 2)), d = Sub(q, p); float s = Dd(d, d);
                    if (s < best.distSq) best = { f, s, q };
                }
                continue;
            }
            Node2 l = nodes[n.left], r = nodes[n.right]; bool lf = BoxDistSq(l.bMin, l.bMax, p) < BoxDistSq(r.bMin, r.bMax, p);
            stack[top++] = lf ? n.right : n.left; stack[top++] = lf ? n.left : n.right;
        }
        return best;
    }
};
}
API void* meshLabRaysCreateFromTree(const Node2* n, const int* order, const V3* v, const int* t, int, int path) { return new Tree { n, order, v, t, path }; }
BATCHES(Tree)
