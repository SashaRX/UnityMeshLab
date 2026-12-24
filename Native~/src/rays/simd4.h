// simd4.h — four floats at once for the ray kernel (tree.h): SSE2 on x86-64, NEON on arm64, both in every such processor, so
// one build runs everywhere and nothing is chosen at run time. Every operation rounds once: no fused multiply-add, on which
// the watertight triangle test depends (CMakeLists.txt also keeps the compiler from making one).
#pragma once

#if defined(_MSC_VER)
#include <intrin.h>
#define MESHLAB_INLINE __forceinline
#else
#define MESHLAB_INLINE inline __attribute__((always_inline))
#endif

#if defined(__aarch64__) || defined(_M_ARM64)
#include <arm_neon.h>
#define MESHLAB_NEON 1
#else
#include <emmintrin.h>
#endif

namespace meshlab {

#if MESHLAB_NEON
struct F4 { float32x4_t v; };
struct M4 { uint32x4_t v; };    // per lane all ones or all zeros

MESHLAB_INLINE F4 Set(float a) { return { vdupq_n_f32(a) }; }
MESHLAB_INLINE F4 Load(const float* p) { return { vld1q_f32(p) }; }
MESHLAB_INLINE void Store(float* p, F4 a) { vst1q_f32(p, a.v); }
MESHLAB_INLINE F4 operator+(F4 a, F4 b) { return { vaddq_f32(a.v, b.v) }; }
MESHLAB_INLINE F4 operator-(F4 a, F4 b) { return { vsubq_f32(a.v, b.v) }; }
MESHLAB_INLINE F4 operator*(F4 a, F4 b) { return { vmulq_f32(a.v, b.v) }; }
MESHLAB_INLINE F4 operator/(F4 a, F4 b) { return { vdivq_f32(a.v, b.v) }; }
MESHLAB_INLINE F4 Min(F4 a, F4 b) { return { vminq_f32(a.v, b.v) }; }
MESHLAB_INLINE F4 Max(F4 a, F4 b) { return { vmaxq_f32(a.v, b.v) }; }
MESHLAB_INLINE M4 operator<(F4 a, F4 b) { return { vcltq_f32(a.v, b.v) }; }
MESHLAB_INLINE M4 operator<=(F4 a, F4 b) { return { vcleq_f32(a.v, b.v) }; }
MESHLAB_INLINE M4 operator==(F4 a, F4 b) { return { vceqq_f32(a.v, b.v) }; }
MESHLAB_INLINE M4 operator&(M4 a, M4 b) { return { vandq_u32(a.v, b.v) }; }
MESHLAB_INLINE M4 operator|(M4 a, M4 b) { return { vorrq_u32(a.v, b.v) }; }
MESHLAB_INLINE M4 AndNot(M4 a, M4 no) { return { vbicq_u32(a.v, no.v) }; }
MESHLAB_INLINE F4 Select(M4 m, F4 yes, F4 no) { return { vbslq_f32(m.v, yes.v, no.v) }; }
MESHLAB_INLINE int Bits(M4 m)
{
    static const int32_t lane[4] = { 0, 1, 2, 3 };
    return (int)vaddvq_u32(vshlq_u32(vshrq_n_u32(m.v, 31), vld1q_s32(lane)));
}
#else
struct F4 { __m128 v; };
struct M4 { __m128 v; };        // per lane all ones or all zeros

MESHLAB_INLINE F4 Set(float a) { return { _mm_set1_ps(a) }; }
MESHLAB_INLINE F4 Load(const float* p) { return { _mm_loadu_ps(p) }; }
MESHLAB_INLINE void Store(float* p, F4 a) { _mm_storeu_ps(p, a.v); }
MESHLAB_INLINE F4 operator+(F4 a, F4 b) { return { _mm_add_ps(a.v, b.v) }; }
MESHLAB_INLINE F4 operator-(F4 a, F4 b) { return { _mm_sub_ps(a.v, b.v) }; }
MESHLAB_INLINE F4 operator*(F4 a, F4 b) { return { _mm_mul_ps(a.v, b.v) }; }
MESHLAB_INLINE F4 operator/(F4 a, F4 b) { return { _mm_div_ps(a.v, b.v) }; }
MESHLAB_INLINE F4 Min(F4 a, F4 b) { return { _mm_min_ps(a.v, b.v) }; }
MESHLAB_INLINE F4 Max(F4 a, F4 b) { return { _mm_max_ps(a.v, b.v) }; }
MESHLAB_INLINE M4 operator<(F4 a, F4 b) { return { _mm_cmplt_ps(a.v, b.v) }; }
MESHLAB_INLINE M4 operator<=(F4 a, F4 b) { return { _mm_cmple_ps(a.v, b.v) }; }
MESHLAB_INLINE M4 operator==(F4 a, F4 b) { return { _mm_cmpeq_ps(a.v, b.v) }; }
MESHLAB_INLINE M4 operator&(M4 a, M4 b) { return { _mm_and_ps(a.v, b.v) }; }
MESHLAB_INLINE M4 operator|(M4 a, M4 b) { return { _mm_or_ps(a.v, b.v) }; }
MESHLAB_INLINE M4 AndNot(M4 a, M4 no) { return { _mm_andnot_ps(no.v, a.v) }; }
MESHLAB_INLINE F4 Select(M4 m, F4 yes, F4 no) { return { _mm_or_ps(_mm_and_ps(m.v, yes.v), _mm_andnot_ps(m.v, no.v)) }; }
MESHLAB_INLINE int Bits(M4 m) { return _mm_movemask_ps(m.v); }
#endif

MESHLAB_INLINE M4 operator>=(F4 a, F4 b) { return b <= a; }

// The lowest set lane of a mask that is not 0.
MESHLAB_INLINE int Lowest(int bits)
{
#if defined(_MSC_VER)
    unsigned long at;
    _BitScanForward(&at, (unsigned long)bits);
    return (int)at;
#else
    return __builtin_ctz((unsigned)bits);
#endif
}

} // namespace meshlab
