// meshlab_rays.cpp — triangle ray queries, the native backend of TriangleRays (Editor/Core/TriangleRays.cs), through the
// package's own kernel (rays/tree.h). A scene is one static triangle mesh, built once and then queried from any number of
// threads at once: occlusion (is anything on the segment), the closest hit, the nearest point. Triangles are hit from
// either side, as TriangleBvh hits them, and a hit at a ray's very end is none, as there.
// A scene can carry alpha-tested holes (TriangleAlphaClip: a mask per triangle, read at the corners' UVs): an occlusion
// ray crossing a triangle where its mask is below the cutoff passes on, as TriangleBvh.Occluded and the Visibility Burst
// kernel let it; the closest hit ignores the holes, as TriangleBvh.Raycast does.
// A plain C ABI of blittable structs; every entry checks its pointers and counts and answers 0 on a bad call.

#if defined(_WIN32)
#define MESHLAB_RAYS_API extern "C" __declspec(dllexport)
#else
#define MESHLAB_RAYS_API extern "C" __attribute__((visibility("default")))
#endif
#include "rays/tree.h"
#include <cfloat>
#include <cmath>
#include <cstdint>
#include <exception>
#include <memory>
#include <vector>

namespace {

using meshlab::Dot;
using meshlab::Hit;
using meshlab::Near;
using meshlab::Ray;
using meshlab::TakeAll;
using meshlab::V3;

// TriangleAlphaClip.Mask: the first texel, the image's size, the threshold (a texel below it is a hole), uv * (x, y) + (z, w),
// the wrap of each axis (0 Repeat, 1 Clamp, 2 Mirror, 3 MirrorOnce).
struct Mask { int start, width, height, threshold; float scaleOffset[4]; int wrapU, wrapV; };   // 40 bytes
struct Uv { float u, v; };
static_assert(sizeof(Ray) == 28 && sizeof(Hit) == 16 && sizeof(Near) == 20 && sizeof(Mask) == 40, "managed ABI");

struct Scene
{
    meshlab::Tree tree;
    int triangleCount;
    // The holes, when any: per triangle its mask (-1 solid) and its corners' UVs, the masks and their texels.
    std::vector<int> maskOf;
    std::vector<Uv> uvs;
    std::vector<Mask> masks;
    std::vector<uint8_t> texels;

    Scene(const V3* vertices, int vertexCount, const int* indices, int triangles)
        : tree(vertices, vertexCount, indices, triangles), triangleCount(triangles) {}
};

// A coordinate addressed as the GPU addresses it, in double, step for step as TriangleAlphaClip.Address.
double Address(double coordinate, int wrap)
{
    if (wrap == 1) return std::fmin(std::fmax(coordinate, 0.0), 1.0);
    if (wrap == 3) return std::fmin(std::fabs(coordinate), 1.0);
    if (wrap != 2) return coordinate - std::floor(coordinate);
    double t = coordinate - 2.0 * std::floor(coordinate * 0.5);
    return t > 1.0 ? 2.0 - t : t;
}

int Index(double coordinate, int size, int wrap)
{
    double at = Address(coordinate, wrap);
    int i = (int)(at * size);
    if (i >= size) i = size - 1;
    if (i < 0) i = 0;
    return i;
}

// Whether the triangle is open at the point of weights (wa, wb, wc) of its corners: TriangleAlphaClip.Hole and Texel.
bool Hole(const Scene& s, int triangle, float wa, float wb, float wc)
{
    int m = s.maskOf[(size_t)triangle];
    if (m < 0) return false;
    const Mask& mask = s.masks[(size_t)m];
    const Uv* corner = s.uvs.data() + (size_t)triangle * 3;
    double u = (double)corner[0].u * wa + (double)corner[1].u * wb + (double)corner[2].u * wc;
    double v = (double)corner[0].v * wa + (double)corner[1].v * wb + (double)corner[2].v * wc;
    u = u * mask.scaleOffset[0] + mask.scaleOffset[2];
    v = v * mask.scaleOffset[1] + mask.scaleOffset[3];
    size_t texel = (size_t)mask.start + (size_t)Index(v, mask.height, mask.wrapV) * (size_t)mask.width + (size_t)Index(u, mask.width, mask.wrapU);
    return texel < s.texels.size() && s.texels[texel] < mask.threshold;
}

// An occlusion ray's filter: a hit on a hole is no hit, and the ray goes on.
struct TakeSolid
{
    const Scene& scene;
    bool operator()(int triangle, float u, float v) const { return !Hole(scene, triangle, 1.0f - u - v, u, v); }
};

// A query's own choice of triangles: allowed[t] != 0 takes triangle t, 0 leaves it out.
struct TakeAllowed
{
    const uint8_t* allowed;
    bool operator()(int triangle) const { return allowed[triangle] != 0; }
};

// A query that takes only the triangles facing against a direction (TriangleBvh.RaycastFacingFiltered): normals per triangle
// (normalCount of them; past the end every triangle is taken), a triangle whose dot(normal, facing) > 0 is left out unless
// either[t] != 0 (eitherCount of them; past the end 0).
struct TakeFacing
{
    const V3* normals; int normalCount;
    const uint8_t* either; int eitherCount;
    V3 facing;
    bool operator()(int t) const
    {
        if (t >= normalCount || !(Dot(normals[t], facing) > 0)) return true;
        return either && t < eitherCount && either[t];
    }
};

// Only the triangles whose normal turns toward the query's (TriangleBvh.FindNearestNormalFiltered).
struct TakeToward
{
    const V3* normals; int normalCount;
    const uint8_t* either; int eitherCount;
    V3 normal; float dotMin;
    bool operator()(int t) const
    {
        if (t >= normalCount) return true;
        float dot = Dot(normals[t], normal);
        if (either && t < eitherCount && either[t]) dot = std::fabs(dot);
        return !(dot < dotMin);
    }
};

bool Occluded(const Scene& s, const Ray& q)
{
    return s.maskOf.empty() ? s.tree.Occluded(q, TakeAll()) : s.tree.Occluded(q, TakeSolid { s });
}

// The least distance past minDistance: hits from it on are those farther than minDistance.
float Past(float minDistance) { return minDistance > 0 ? std::nextafterf(minDistance, INFINITY) : FLT_MIN; }

} // namespace

// The ABI's version: the managed side refuses a library that answers another.
MESHLAB_RAYS_API int meshLabRaysVersion() { return 4; }

// A scene of the triangles, or null (bad input, out of memory). The arrays are copied: the caller's may go.
// An index out of range is taken as 0 (a triangle on the first vertex), as the managed side refuses such input first.
// The holes (all null or all given): maskOf per triangle (-1 solid), uvs per vertex, the masks and their texels; a mask
// whose texels would lie outside them makes no scene.
MESHLAB_RAYS_API void* meshLabRaysCreateClipped(const V3* vertices, int vertexCount, const int* indices, int triangleCount,
    const int* maskOf, const Uv* uvs, const Mask* masks, int maskCount, const uint8_t* texels, int texelCount)
{
    if (!vertices || !indices || vertexCount <= 0 || triangleCount <= 0) return nullptr;
    bool clipped = maskOf != nullptr;
    if (clipped && (!uvs || maskCount < 0 || texelCount < 0 || (maskCount > 0 && (!masks || !texels)))) return nullptr;
    if (clipped)
        for (int m = 0; m < maskCount; m++)
        {
            const Mask& k = masks[m];
            if (k.width <= 0 || k.height <= 0 || k.start < 0 || (long long)k.start + (long long)k.width * k.height > texelCount) return nullptr;
        }
    // More than a leaf's number holds: such a mesh stays on the managed tree.
    if (triangleCount > 1 << 28) return nullptr;
    try
    {
        auto s = std::make_unique<Scene>(vertices, vertexCount, indices, triangleCount);
        if (!clipped) return s.release();
        bool any = false;
        s->maskOf.resize((size_t)triangleCount);
        for (int f = 0; f < triangleCount; f++)
        {
            int m = maskOf[f];
            s->maskOf[(size_t)f] = m >= 0 && m < maskCount ? m : -1;
            any |= s->maskOf[(size_t)f] >= 0;
        }
        if (!any) { s->maskOf.clear(); return s.release(); }
        s->uvs.resize((size_t)triangleCount * 3);
        for (size_t i = 0; i < s->uvs.size(); i++) s->uvs[i] = uvs[indices[i] < 0 || indices[i] >= vertexCount ? 0 : indices[i]];
        s->masks.assign(masks, masks + maskCount);
        s->texels.assign(texels, texels + texelCount);
        return s.release();
    }
    catch (const std::exception&) { return nullptr; }   // out of memory
}

MESHLAB_RAYS_API void* meshLabRaysCreate(const V3* vertices, int vertexCount, const int* indices, int triangleCount)
{
    return meshLabRaysCreateClipped(vertices, vertexCount, indices, triangleCount, nullptr, nullptr, nullptr, 0, nullptr, 0);
}

MESHLAB_RAYS_API void meshLabRaysDestroy(void* scene) { delete static_cast<Scene*>(scene); }

// One ray, any thread: 1 when something lies on the ray before maxDistance.
MESHLAB_RAYS_API int meshLabRaysOccluded1(const void* scene, const Ray* ray)
{
    return scene && ray && Occluded(*static_cast<const Scene*>(scene), *ray) ? 1 : 0;
}

MESHLAB_RAYS_API int meshLabRaysIntersect1(const void* scene, const Ray* ray, Hit* hit)
{
    if (!scene || !ray || !hit) return 0;
    *hit = static_cast<const Scene*>(scene)->tree.Intersect(*ray, 0, TakeAll());
    return 1;
}

// The closest hit farther than minDistance (0 or less: than the origin) among the triangles allowed takes (allowed[t] != 0,
// null: every triangle; allowedCount at least the scene's triangles, else nothing is answered: 0).
MESHLAB_RAYS_API int meshLabRaysIntersectAllowed1(const void* scene, const Ray* ray, float minDistance, const uint8_t* allowed,
    int allowedCount, Hit* hit)
{
    if (!scene || !ray || !hit) return 0;
    const auto& s = *static_cast<const Scene*>(scene);
    if (allowed && allowedCount < s.triangleCount) return 0;
    float from = Past(minDistance);
    *hit = allowed ? s.tree.Intersect(*ray, from, TakeAllowed { allowed }) : s.tree.Intersect(*ray, from, TakeAll());
    return 1;
}

// The nearest point among the triangles allowed takes; maxDistance as meshLabRaysNearest1.
MESHLAB_RAYS_API int meshLabRaysNearestAllowed1(const void* scene, const V3* point, float maxDistance, const uint8_t* allowed,
    int allowedCount, Near* nearest)
{
    if (!scene || !point || !nearest) return 0;
    const auto& s = *static_cast<const Scene*>(scene);
    if (allowed && allowedCount < s.triangleCount) return 0;
    *nearest = allowed ? s.tree.Nearest(*point, maxDistance, TakeAllowed { allowed }) : s.tree.Nearest(*point, maxDistance, TakeAll());
    return 1;
}

// The closest hit farther than minDistance (0 or less: from the origin on) among the triangles that face against *facing
// (normals, either: TakeFacing).
MESHLAB_RAYS_API int meshLabRaysIntersectFacing1(const void* scene, const Ray* ray, float minDistance, const V3* normals, int normalCount,
    const uint8_t* either, int eitherCount, const V3* facing, Hit* hit)
{
    if (!scene || !ray || !hit || !facing || !normals || normalCount < 0 || eitherCount < 0) return 0;
    TakeFacing take { normals, normalCount, either, either ? eitherCount : 0, *facing };
    *hit = static_cast<const Scene*>(scene)->tree.Intersect(*ray, minDistance > 0 ? Past(minDistance) : 0, take);
    return 1;
}

// The nearest point among the triangles whose dot(normal, *normal) is dotMin or more (|dot| where either[t] != 0); maxDistance
// as meshLabRaysNearest1.
MESHLAB_RAYS_API int meshLabRaysNearestFacing1(const void* scene, const V3* point, float maxDistance, const V3* normals, int normalCount,
    const uint8_t* either, int eitherCount, const V3* normal, float dotMin, Near* nearest)
{
    if (!scene || !point || !nearest || !normal || !normals || normalCount < 0 || eitherCount < 0) return 0;
    TakeToward take { normals, normalCount, either, either ? eitherCount : 0, *normal, dotMin };
    *nearest = static_cast<const Scene*>(scene)->tree.Nearest(*point, maxDistance, take);
    return 1;
}

// maxDistance <= 0 or past 1e18: no limit.
MESHLAB_RAYS_API int meshLabRaysNearest1(const void* scene, const V3* point, float maxDistance, Near* nearest)
{
    if (!scene || !point || !nearest) return 0;
    *nearest = static_cast<const Scene*>(scene)->tree.Nearest(*point, maxDistance, TakeAll());
    return 1;
}

// Batches: count rays (points) in, count answers out; one call for a block of a worker's queries.
MESHLAB_RAYS_API int meshLabRaysOccluded(const void* scene, const Ray* rays, int count, uint8_t* blocked)
{
    if (!scene || !rays || !blocked || count < 0) return 0;
    const auto& s = *static_cast<const Scene*>(scene);
    for (int i = 0; i < count; i++) blocked[i] = Occluded(s, rays[i]) ? 1 : 0;
    return 1;
}

MESHLAB_RAYS_API int meshLabRaysIntersect(const void* scene, const Ray* rays, int count, Hit* hits)
{
    if (!scene || !rays || !hits || count < 0) return 0;
    const auto& s = *static_cast<const Scene*>(scene);
    for (int i = 0; i < count; i++) hits[i] = s.tree.Intersect(rays[i], 0, TakeAll());
    return 1;
}

MESHLAB_RAYS_API int meshLabRaysNearest(const void* scene, const V3* points, const float* maxDistance, int count, Near* nearest)
{
    if (!scene || !points || !nearest || count < 0) return 0;
    const auto& s = *static_cast<const Scene*>(scene);
    for (int i = 0; i < count; i++) nearest[i] = s.tree.Nearest(points[i], maxDistance ? maxDistance[i] : 0, TakeAll());
    return 1;
}
