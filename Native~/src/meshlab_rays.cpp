// meshlab_rays.cpp — triangle ray queries through Intel Embree 4 (Apache-2.0), the native backend of TriangleRays
// (Editor/Core/TriangleRays.cs). A scene is one static triangle mesh, built once and then queried from any number of
// threads at once: occlusion (is anything on the segment), the closest hit, the nearest point. Triangles are hit from
// either side, as TriangleBvh hits them. One Embree device serves the whole process (made on first use, never released:
// Unity reloads its scripts but keeps the plugin loaded, and a device per reload would leave its threads behind).
// A scene can carry alpha-tested holes (TriangleAlphaClip: a mask per triangle, read at the corners' UVs): an occlusion
// ray crossing a triangle where its mask is below the cutoff passes on, as TriangleBvh.Occluded and the Visibility Burst
// kernel let it; the closest hit ignores the holes, as TriangleBvh.Raycast does.
// A plain C ABI of blittable structs; every entry checks its pointers and counts and answers 0 on a bad call.

#if defined(_WIN32)
#define MESHLAB_RAYS_API extern "C" __declspec(dllexport)
#else
#define MESHLAB_RAYS_API extern "C" __attribute__((visibility("default")))
#endif
#include <embree4/rtcore.h>
#include <cfloat>
#include <cmath>
#include <cstdint>
#include <mutex>
#include <new>
#include <vector>

namespace {

struct V3 { float x, y, z; };
struct Ray { V3 origin, direction; float maxDistance; };      // 28 bytes
struct Hit { int triangle; float distance, u, v; };           // 16 bytes: u, v weigh the triangle's 2nd and 3rd corners
struct Near { int triangle; float distSq; V3 point; };        // 20 bytes
// TriangleAlphaClip.Mask: the first texel, the image's size, the threshold (a texel below it is a hole), uv * (x, y) + (z, w),
// the wrap of each axis (0 Repeat, 1 Clamp, 2 Mirror, 3 MirrorOnce).
struct Mask { int start, width, height, threshold; float scaleOffset[4]; int wrapU, wrapV; };   // 40 bytes
struct Uv { float u, v; };
static_assert(sizeof(Ray) == 28 && sizeof(Hit) == 16 && sizeof(Near) == 20 && sizeof(Mask) == 40, "managed ABI");

std::mutex deviceLock;
RTCDevice device = nullptr;

RTCDevice Device()
{
    std::lock_guard<std::mutex> lock(deviceLock);
    if (!device) device = rtcNewDevice(nullptr);
    return device;
}

struct Scene
{
    RTCScene scene = nullptr;
    const V3* vertices = nullptr;   // Embree's own copies, alive with the scene
    const int* indices = nullptr;
    int triangleCount = 0;
    // The holes, when any: per triangle its mask (-1 solid), per vertex its UV, the masks and their texels.
    std::vector<int> maskOf;
    std::vector<Uv> uvs;
    std::vector<Mask> masks;
    std::vector<uint8_t> texels;
    ~Scene() { if (scene) rtcReleaseScene(scene); }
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
bool Hole(const Scene& s, unsigned triangle, float wa, float wb, float wc)
{
    int m = triangle < s.maskOf.size() ? s.maskOf[triangle] : -1;
    if (m < 0) return false;
    const Mask& mask = s.masks[(size_t)m];
    const int* t = s.indices + (size_t)triangle * 3;
    const Uv &ua = s.uvs[(size_t)t[0]], &ub = s.uvs[(size_t)t[1]], &uc = s.uvs[(size_t)t[2]];
    double u = (double)ua.u * wa + (double)ub.u * wb + (double)uc.u * wc;
    double v = (double)ua.v * wa + (double)ub.v * wb + (double)uc.v * wc;
    u = u * mask.scaleOffset[0] + mask.scaleOffset[2];
    v = v * mask.scaleOffset[1] + mask.scaleOffset[3];
    size_t texel = (size_t)mask.start + (size_t)Index(v, mask.height, mask.wrapV) * (size_t)mask.width + (size_t)Index(u, mask.width, mask.wrapU);
    return texel < s.texels.size() && s.texels[texel] < mask.threshold;
}

// The occlusion filter: a hit on a hole is no hit, and the ray goes on.
void OccludedFilter(const RTCFilterFunctionNArguments* args)
{
    const auto& s = *static_cast<const Scene*>(args->geometryUserPtr);
    for (unsigned lane = 0; lane < args->N; lane++)
    {
        if (args->valid[lane] != -1) continue;
        float u = RTCHitN_u(args->hit, args->N, lane), v = RTCHitN_v(args->hit, args->N, lane);
        if (Hole(s, RTCHitN_primID(args->hit, args->N, lane), 1.0f - u - v, u, v)) args->valid[lane] = 0;
    }
}

void SetRay(RTCRay& r, const Ray& q)
{
    r.org_x = q.origin.x; r.org_y = q.origin.y; r.org_z = q.origin.z; r.tnear = 0;
    r.dir_x = q.direction.x; r.dir_y = q.direction.y; r.dir_z = q.direction.z; r.time = 0;
    r.tfar = q.maxDistance; r.mask = 0xFFFFFFFFu; r.id = 0; r.flags = 0;
}

bool Occluded(const Scene& s, const Ray& q)
{
    if (!(q.maxDistance > 0)) return false;
    RTCRay r; SetRay(r, q);
    rtcOccluded1(s.scene, &r);
    return r.tfar < 0;
}

// A query's own choice of triangles: allowed[t] != 0 takes triangle t, 0 leaves it out (null: every triangle).
struct AllowContext { RTCRayQueryContext base; const uint8_t* allowed; };

void AllowFilter(const RTCFilterFunctionNArguments* args)
{
    const auto* c = reinterpret_cast<const AllowContext*>(args->context);
    for (unsigned lane = 0; lane < args->N; lane++)
        if (args->valid[lane] == -1 && !c->allowed[RTCHitN_primID(args->hit, args->N, lane)]) args->valid[lane] = 0;
}

// A query that takes only the triangles facing against a direction (TriangleBvh.RaycastFacingFiltered): normals per triangle
// (normalCount of them; past the end every triangle is taken), a triangle whose dot(normal, facing) > 0 is left out unless
// either[t] != 0 (eitherCount of them; past the end 0).
struct FacingContext
{
    RTCRayQueryContext base;
    const V3* normals; int normalCount;
    const uint8_t* either; int eitherCount;
    V3 facing;
};

float Dot(V3 a, V3 b) { return a.x * b.x + a.y * b.y + a.z * b.z; }

bool FacingAway(const FacingContext& c, unsigned t)
{
    if ((long long)t >= c.normalCount || !(Dot(c.normals[t], c.facing) > 0)) return false;
    return !(c.either && (long long)t < c.eitherCount && c.either[t]);
}

void FacingFilter(const RTCFilterFunctionNArguments* args)
{
    const auto* c = reinterpret_cast<const FacingContext*>(args->context);
    for (unsigned lane = 0; lane < args->N; lane++)
        if (args->valid[lane] == -1 && FacingAway(*c, RTCHitN_primID(args->hit, args->N, lane))) args->valid[lane] = 0;
}

// The closest hit at minDistance or farther among the triangles facing against c.facing.
Hit IntersectFacing(const Scene& s, const Ray& q, float minDistance, const FacingContext& facing)
{
    if (!(q.maxDistance > 0)) return { -1, 0, 0, 0 };
    RTCRayHit rh; SetRay(rh.ray, q);
    if (minDistance > 0) rh.ray.tnear = minDistance;
    rh.hit.geomID = RTC_INVALID_GEOMETRY_ID; rh.hit.primID = RTC_INVALID_GEOMETRY_ID; rh.hit.instID[0] = RTC_INVALID_GEOMETRY_ID;
    FacingContext c = facing;
    rtcInitRayQueryContext(&c.base);
    RTCIntersectArguments a;
    rtcInitIntersectArguments(&a);
    a.context = &c.base;
    a.filter = FacingFilter;
    a.flags = RTC_RAY_QUERY_FLAG_INVOKE_ARGUMENT_FILTER;
    rtcIntersect1(s.scene, &rh, &a);
    if (rh.hit.geomID == RTC_INVALID_GEOMETRY_ID) return { -1, 0, 0, 0 };
    return { (int)rh.hit.primID, rh.ray.tfar, rh.hit.u, rh.hit.v };
}

// The closest hit at minDistance or farther, on the allowed triangles.
Hit Intersect(const Scene& s, const Ray& q, float minDistance = 0, const uint8_t* allowed = nullptr)
{
    if (!(q.maxDistance > 0)) return { -1, 0, 0, 0 };
    RTCRayHit rh; SetRay(rh.ray, q);
    if (minDistance > 0) rh.ray.tnear = minDistance;
    rh.hit.geomID = RTC_INVALID_GEOMETRY_ID; rh.hit.primID = RTC_INVALID_GEOMETRY_ID; rh.hit.instID[0] = RTC_INVALID_GEOMETRY_ID;
    if (allowed)
    {
        AllowContext c;
        rtcInitRayQueryContext(&c.base);
        c.allowed = allowed;
        RTCIntersectArguments a;
        rtcInitIntersectArguments(&a);
        a.context = &c.base;
        a.filter = AllowFilter;
        a.flags = RTC_RAY_QUERY_FLAG_INVOKE_ARGUMENT_FILTER;
        rtcIntersect1(s.scene, &rh, &a);
    }
    else rtcIntersect1(s.scene, &rh);
    if (rh.hit.geomID == RTC_INVALID_GEOMETRY_ID) return { -1, 0, 0, 0 };
    return { (int)rh.hit.primID, rh.ray.tfar, rh.hit.u, rh.hit.v };
}

V3 Sub(V3 a, V3 b) { return { a.x - b.x, a.y - b.y, a.z - b.z }; }
V3 Mad(V3 a, float s, V3 b) { return { a.x + s * b.x, a.y + s * b.y, a.z + s * b.z }; }

// The closest point of a triangle (Ericson, Real-Time Collision Detection 5.1.5), as TriangleBvh.ClosestPointOnTriangle.
V3 Closest(V3 p, V3 a, V3 b, V3 c)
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
    if (!(sum > 0)) // a triangle without area: its nearest corner
    {
        float da = Dot(Sub(p, a), Sub(p, a)), db = Dot(Sub(p, b), Sub(p, b)), dc = Dot(Sub(p, c), Sub(p, c));
        return da <= db && da <= dc ? a : db <= dc ? b : c;
    }
    float denom = 1 / sum;
    return Mad(Mad(a, vb * denom, ab), vc * denom, ac);
}

// facing (optional): only the triangles whose normal turns toward the query's (TriangleBvh.FindNearestNormalFiltered).
struct NearFacing { const V3* normals; int normalCount; const uint8_t* either; int eitherCount; V3 normal; float dotMin; };

struct NearContext { const Scene* scene; Near best; const uint8_t* allowed; const NearFacing* facing; };

bool FacingTaken(const NearFacing& f, unsigned t)
{
    if ((long long)t >= f.normalCount) return true;
    float dot = Dot(f.normals[t], f.normal);
    if (f.either && (long long)t < f.eitherCount && f.either[t]) dot = std::fabs(dot);
    return !(dot < f.dotMin);
}

bool NearPrimitive(RTCPointQueryFunctionArguments* args)
{
    auto& c = *static_cast<NearContext*>(args->userPtr);
    if (c.allowed && !c.allowed[args->primID]) return false;
    if (c.facing && !FacingTaken(*c.facing, args->primID)) return false;
    const int* t = c.scene->indices + (size_t)args->primID * 3;
    V3 p { args->query->x, args->query->y, args->query->z };
    V3 q = Closest(p, c.scene->vertices[t[0]], c.scene->vertices[t[1]], c.scene->vertices[t[2]]);
    V3 d = Sub(q, p);
    float distSq = Dot(d, d);
    // The lower triangle wins a tie, so the answer does not hang on the order the tree visits them in.
    if (distSq < c.best.distSq || (distSq == c.best.distSq && (int)args->primID < c.best.triangle))
    {
        c.best = { (int)args->primID, distSq, q };
        args->query->radius = std::sqrt(distSq);
        return true;
    }
    return false;
}

Near Nearest(const Scene& s, V3 p, float maxDistance, const uint8_t* allowed = nullptr, const NearFacing* facing = nullptr)
{
    bool bounded = maxDistance > 0 && maxDistance < 1e18f;
    RTCPointQuery q { p.x, p.y, p.z, 0, bounded ? maxDistance : INFINITY };
    NearContext c { &s, { -1, bounded ? maxDistance * maxDistance : FLT_MAX, { 0, 0, 0 } }, allowed, facing };
    RTCPointQueryContext context;
    rtcInitPointQueryContext(&context);
    rtcPointQuery(s.scene, &q, &context, NearPrimitive, &c);
    return c.best;
}

} // namespace

// The ABI's version: the managed side refuses a library that answers another.
MESHLAB_RAYS_API int meshLabRaysVersion() { return 4; }

// A scene of the triangles, or null (no device, bad input, Embree's error). The arrays are copied: the caller's may go.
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
    RTCDevice d = Device();
    if (!d) return nullptr;
    auto* s = new (std::nothrow) Scene();
    if (!s) return nullptr;
    s->scene = rtcNewScene(d);
    if (!s->scene) { delete s; return nullptr; }
    rtcSetSceneBuildQuality(s->scene, RTC_BUILD_QUALITY_MEDIUM);
    rtcSetSceneFlags(s->scene, RTC_SCENE_FLAG_ROBUST);
    RTCGeometry g = rtcNewGeometry(d, RTC_GEOMETRY_TYPE_TRIANGLE);
    if (!g) { delete s; return nullptr; }
    // One more vertex than used: Embree reads 16 bytes at the last one.
    auto* vb = static_cast<V3*>(rtcSetNewGeometryBuffer(g, RTC_BUFFER_TYPE_VERTEX, 0, RTC_FORMAT_FLOAT3, sizeof(V3), (size_t)vertexCount + 1));
    auto* ib = static_cast<int*>(rtcSetNewGeometryBuffer(g, RTC_BUFFER_TYPE_INDEX, 0, RTC_FORMAT_UINT3, 3 * sizeof(int), (size_t)triangleCount));
    if (!vb || !ib) { rtcReleaseGeometry(g); delete s; return nullptr; }
    for (int i = 0; i < vertexCount; i++) vb[i] = vertices[i];
    vb[vertexCount] = { 0, 0, 0 };
    for (size_t i = 0; i < (size_t)triangleCount * 3; i++)
    {
        int k = indices[i];
        ib[i] = k < 0 || k >= vertexCount ? 0 : k;
    }
    s->vertices = vb;
    s->indices = ib;
    if (clipped)
    {
        bool any = false;
        s->maskOf.resize((size_t)triangleCount);
        for (int f = 0; f < triangleCount; f++)
        {
            int m = maskOf[f];
            s->maskOf[(size_t)f] = m >= 0 && m < maskCount ? m : -1;
            any |= s->maskOf[(size_t)f] >= 0;
        }
        if (any)
        {
            s->uvs.assign(uvs, uvs + vertexCount);
            s->masks.assign(masks, masks + maskCount);
            s->texels.assign(texels, texels + texelCount);
            rtcSetGeometryUserData(g, s);
            rtcSetGeometryOccludedFilterFunction(g, OccludedFilter);
        }
        else s->maskOf.clear();
    }
    // A query may bring its own filter (the triangles it takes: meshLabRaysIntersectAllowed1).
    rtcSetGeometryEnableFilterFunctionFromArguments(g, true);
    s->triangleCount = triangleCount;
    rtcCommitGeometry(g);
    rtcAttachGeometry(s->scene, g);
    rtcReleaseGeometry(g);
    rtcCommitScene(s->scene);
    if (rtcGetDeviceError(d) != RTC_ERROR_NONE) { delete s; return nullptr; }
    return s;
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
    *hit = Intersect(*static_cast<const Scene*>(scene), *ray);
    return 1;
}

// The closest hit at minDistance or farther among the triangles allowed takes (allowed[t] != 0; allowedCount at least the
// scene's triangles, else nothing is answered: 0).
MESHLAB_RAYS_API int meshLabRaysIntersectAllowed1(const void* scene, const Ray* ray, float minDistance, const uint8_t* allowed,
    int allowedCount, Hit* hit)
{
    if (!scene || !ray || !hit) return 0;
    const auto& s = *static_cast<const Scene*>(scene);
    if (allowed && allowedCount < s.triangleCount) return 0;
    *hit = Intersect(s, *ray, minDistance, allowed);
    return 1;
}

// The nearest point among the triangles allowed takes; maxDistance as meshLabRaysNearest1.
MESHLAB_RAYS_API int meshLabRaysNearestAllowed1(const void* scene, const V3* point, float maxDistance, const uint8_t* allowed,
    int allowedCount, Near* nearest)
{
    if (!scene || !point || !nearest) return 0;
    const auto& s = *static_cast<const Scene*>(scene);
    if (allowed && allowedCount < s.triangleCount) return 0;
    *nearest = Nearest(s, *point, maxDistance, allowed);
    return 1;
}

// The closest hit at minDistance or farther among the triangles that face against *facing (normals, either: FacingContext).
MESHLAB_RAYS_API int meshLabRaysIntersectFacing1(const void* scene, const Ray* ray, float minDistance, const V3* normals, int normalCount,
    const uint8_t* either, int eitherCount, const V3* facing, Hit* hit)
{
    if (!scene || !ray || !hit || !facing || !normals || normalCount < 0 || eitherCount < 0) return 0;
    FacingContext c {};
    c.normals = normals; c.normalCount = normalCount; c.either = either; c.eitherCount = either ? eitherCount : 0; c.facing = *facing;
    *hit = IntersectFacing(*static_cast<const Scene*>(scene), *ray, minDistance, c);
    return 1;
}

// The nearest point among the triangles whose dot(normal, *normal) is dotMin or more (|dot| where either[t] != 0); maxDistance
// as meshLabRaysNearest1.
MESHLAB_RAYS_API int meshLabRaysNearestFacing1(const void* scene, const V3* point, float maxDistance, const V3* normals, int normalCount,
    const uint8_t* either, int eitherCount, const V3* normal, float dotMin, Near* nearest)
{
    if (!scene || !point || !nearest || !normal || !normals || normalCount < 0 || eitherCount < 0) return 0;
    NearFacing f { normals, normalCount, either, either ? eitherCount : 0, *normal, dotMin };
    *nearest = Nearest(*static_cast<const Scene*>(scene), *point, maxDistance, nullptr, &f);
    return 1;
}

// maxDistance <= 0 or past 1e18: no limit.
MESHLAB_RAYS_API int meshLabRaysNearest1(const void* scene, const V3* point, float maxDistance, Near* nearest)
{
    if (!scene || !point || !nearest) return 0;
    *nearest = Nearest(*static_cast<const Scene*>(scene), *point, maxDistance);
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
    for (int i = 0; i < count; i++) hits[i] = Intersect(s, rays[i]);
    return 1;
}

MESHLAB_RAYS_API int meshLabRaysNearest(const void* scene, const V3* points, const float* maxDistance, int count, Near* nearest)
{
    if (!scene || !points || !nearest || count < 0) return 0;
    const auto& s = *static_cast<const Scene*>(scene);
    for (int i = 0; i < count; i++) nearest[i] = Nearest(s, points[i], maxDistance ? maxDistance[i] : 0);
    return 1;
}
