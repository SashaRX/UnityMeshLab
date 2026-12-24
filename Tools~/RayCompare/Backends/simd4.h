// Four lanes of float, as Unity.Mathematics' float4 gives a Burst kernel: no AVX-only operation, so the same code runs on NEON.
#pragma once
#include "abi.h"
typedef float f4 __attribute__((vector_size(16)));
typedef int i4 __attribute__((vector_size(16)));
static inline f4 S(float v) { return f4{ v, v, v, v }; }
static inline f4 Sel(i4 m, f4 a, f4 b) { return (f4)((m & (i4)a) | (~m & (i4)b)); }
static inline f4 Min(f4 a, f4 b) { return Sel(a < b, a, b); }
static inline f4 Max(f4 a, f4 b) { return Sel(a > b, a, b); }
#if defined(__SSE__)
#include <immintrin.h>
static inline int Mask(i4 m) { return _mm_movemask_ps((__m128)m); }
#else
static inline int Mask(i4 m) { return (m[0] & 1) | (m[1] & 2) | (m[2] & 4) | (m[3] & 8); }
#endif
struct V3x4 { f4 x, y, z; };
static inline V3x4 operator-(const V3x4& a, const V3x4& b) { return { a.x - b.x, a.y - b.y, a.z - b.z }; }
static inline f4 Dot4(const V3x4& a, const V3x4& b) { return a.x * b.x + a.y * b.y + a.z * b.z; }

// The squared distance from p (given as p - a) to four triangles a, a + ab, a + ac: Ericson's regions, all worked out, the
// one that holds selected in the order Closest tests them. A triangle without area: its nearest corner.
static inline f4 DistSq4(const V3x4& ap, const V3x4& ab, const V3x4& ac)
{
    const f4 zero = S(0), one = S(1);
    f4 d1 = Dot4(ab, ap), d2 = Dot4(ac, ap);
    V3x4 bp = ap - ab, cp = ap - ac;
    f4 d3 = Dot4(ab, bp), d4 = Dot4(ac, bp), d5 = Dot4(ab, cp), d6 = Dot4(ac, cp);
    f4 va = d3 * d6 - d5 * d4, vb = d5 * d2 - d1 * d6, vc = d1 * d4 - d3 * d2;
    f4 sum = va + vb + vc;
    i4 flat = ~(sum > zero);
    f4 inv = one / Sel(flat, one, sum);
    f4 v = vb * inv, w = vc * inv;
    f4 e = (d4 - d3) + (d5 - d6);
    f4 t = (d4 - d3) / Sel(e == zero, one, e);
    i4 bc = (va <= zero) & (d4 - d3 >= zero) & (d5 - d6 >= zero);
    v = Sel(bc, one - t, v); w = Sel(bc, t, w);
    f4 q = d2 - d6;
    i4 edgeAc = (vb <= zero) & (d2 >= zero) & (d6 <= zero);
    v = Sel(edgeAc, zero, v); w = Sel(edgeAc, d2 / Sel(q == zero, one, q), w);
    i4 atC = (d6 >= zero) & (d5 <= d6);
    v = Sel(atC, zero, v); w = Sel(atC, one, w);
    f4 r = d1 - d3;
    i4 edgeAb = (vc <= zero) & (d1 >= zero) & (d3 <= zero);
    v = Sel(edgeAb, d1 / Sel(r == zero, one, r), v); w = Sel(edgeAb, zero, w);
    i4 atB = (d3 >= zero) & (d4 <= d3);
    v = Sel(atB, one, v); w = Sel(atB, zero, w);
    i4 atA = (d1 <= zero) & (d2 <= zero);
    v = Sel(atA, zero, v); w = Sel(atA, zero, w);
    V3x4 off { ap.x - v * ab.x - w * ac.x, ap.y - v * ab.y - w * ac.y, ap.z - v * ab.z - w * ac.z };
    f4 best = Dot4(off, off);
    i4 none = flat & ~(bc | edgeAc | atC | edgeAb | atB | atA);
    return Sel(none, Min(Dot4(ap, ap), Min(Dot4(bp, bp), Dot4(cp, cp))), best);
}
