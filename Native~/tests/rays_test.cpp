// rays_test.cpp — meshlab-rays against hand-worked answers: a unit square of two triangles in the XZ plane at y = 0.
#include <cmath>
#include <cstdint>
#include <cstdio>

struct V3 { float x, y, z; };
struct Ray { V3 origin, direction; float maxDistance; };
struct Hit { int triangle; float distance, u, v; };
struct Near { int triangle; float distSq; V3 point; };
struct Mask { int start, width, height, threshold; float scaleOffset[4]; int wrapU, wrapV; };
struct Uv { float u, v; };

extern "C" {
int meshLabRaysVersion();
void* meshLabRaysCreate(const V3*, int, const int*, int);
void* meshLabRaysCreateClipped(const V3*, int, const int*, int, const int*, const Uv*, const Mask*, int, const uint8_t*, int);
void meshLabRaysDestroy(void*);
int meshLabRaysOccluded1(const void*, const Ray*);
int meshLabRaysIntersect1(const void*, const Ray*, Hit*);
int meshLabRaysNearest1(const void*, const V3*, float, Near*);
int meshLabRaysOccluded(const void*, const Ray*, int, uint8_t*);
int meshLabRaysIntersectAllowed1(const void*, const Ray*, float, const uint8_t*, int, Hit*);
int meshLabRaysNearestAllowed1(const void*, const V3*, float, const uint8_t*, int, Near*);
int meshLabRaysIntersectFacing1(const void*, const Ray*, float, const V3*, int, const uint8_t*, int, const V3*, Hit*);
int meshLabRaysNearestFacing1(const void*, const V3*, float, const V3*, int, const uint8_t*, int, const V3*, float, Near*);
}

static int failures = 0;
static void Check(bool ok, const char* what) { if (!ok) { std::printf("FAIL: %s\n", what); failures++; } }

int main()
{
    Check(meshLabRaysVersion() == 4, "version");
    const V3 v[] = { { 0, 0, 0 }, { 1, 0, 0 }, { 1, 0, 1 }, { 0, 0, 1 } };
    const int t[] = { 0, 2, 1, 0, 3, 2 };
    Check(meshLabRaysCreate(v, 4, t, 0) == nullptr, "no triangles: no scene");
    void* s = meshLabRaysCreate(v, 4, t, 2);
    Check(s != nullptr, "scene");
    if (!s) return 1;

    Ray down { { .25f, 1, .75f }, { 0, -1, 0 }, 2 };
    Check(meshLabRaysOccluded1(s, &down) == 1, "down ray blocked");
    Ray up { { .25f, -1, .75f }, { 0, 1, 0 }, 2 };
    Check(meshLabRaysOccluded1(s, &up) == 1, "back face blocks too");
    Ray shortRay { { .25f, 1, .75f }, { 0, -1, 0 }, .5f };
    Check(meshLabRaysOccluded1(s, &shortRay) == 0, "segment ending above the square is clear");
    Ray beside { { 2, 1, 2 }, { 0, -1, 0 }, 2 };
    Check(meshLabRaysOccluded1(s, &beside) == 0, "ray beside the square is clear");
    Ray none { { .25f, 1, .75f }, { 0, -1, 0 }, 0 };
    Check(meshLabRaysOccluded1(s, &none) == 0, "zero length is clear");

    Hit h {};
    Check(meshLabRaysIntersect1(s, &down, &h) == 1 && h.triangle == 1 && std::fabs(h.distance - 1) < 1e-6f, "closest hit on triangle 1 at 1");
    Check(meshLabRaysIntersect1(s, &beside, &h) == 1 && h.triangle == -1, "miss answers -1");

    Near n {};
    V3 p { .75f, .5f, .25f };
    Check(meshLabRaysNearest1(s, &p, 0, &n) == 1 && n.triangle == 0 && std::fabs(n.distSq - .25f) < 1e-6f
        && std::fabs(n.point.y) < 1e-6f, "nearest point below on triangle 0");
    Check(meshLabRaysNearest1(s, &p, .4f, &n) == 1 && n.triangle == -1, "nothing within the reach");
    V3 corner { 2, 0, 2 };
    Check(meshLabRaysNearest1(s, &corner, 0, &n) == 1 && std::fabs(n.distSq - 2) < 1e-5f, "nearest corner");

    Ray rays[3] = { down, beside, up };
    uint8_t blocked[3] = { 9, 9, 9 };
    Check(meshLabRaysOccluded(s, rays, 3, blocked) == 1 && blocked[0] == 1 && blocked[1] == 0 && blocked[2] == 1, "batch");
    Check(meshLabRaysOccluded(nullptr, rays, 3, blocked) == 0, "null scene refused");

    // A query's own choice of triangles.
    const uint8_t onlyFirst[] = { 1, 0 };
    Check(meshLabRaysIntersectAllowed1(s, &down, 0, onlyFirst, 2, &h) == 1 && h.triangle == -1, "triangle 1 left out: the ray passes");
    Ray downFirst { { .75f, 1, .25f }, { 0, -1, 0 }, 2 };
    Check(meshLabRaysIntersectAllowed1(s, &downFirst, 0, onlyFirst, 2, &h) == 1 && h.triangle == 0, "triangle 0 taken");
    Check(meshLabRaysIntersectAllowed1(s, &down, 0, nullptr, 0, &h) == 1 && h.triangle == 1, "null allowed: every triangle");
    Check(meshLabRaysIntersectAllowed1(s, &down, 1.5f, nullptr, 0, &h) == 1 && h.triangle == -1, "hit nearer than minDistance skipped");
    Check(meshLabRaysIntersectAllowed1(s, &down, 0, onlyFirst, 1, &h) == 0, "allowed shorter than the triangles refused");
    const uint8_t onlySecond[] = { 0, 1 };
    Check(meshLabRaysNearestAllowed1(s, &p, 0, onlySecond, 2, &n) == 1 && n.triangle == 1, "nearest among the allowed");
    Check(meshLabRaysNearestAllowed1(s, &p, 0, nullptr, 0, &n) == 1 && n.triangle == 0, "nearest, every triangle");
    const uint8_t noneAllowed[] = { 0, 0 };
    Check(meshLabRaysNearestAllowed1(s, &p, 0, noneAllowed, 2, &n) == 1 && n.triangle == -1, "nothing allowed: nothing near");

    // Facing: both triangles face up (+y); a ray takes one only against its normal, or one that counts from either side.
    const V3 normals[] = { { 0, 1, 0 }, { 0, 1, 0 } };
    const V3 downDir { 0, -1, 0 }, upDir { 0, 1, 0 };
    Check(meshLabRaysIntersectFacing1(s, &down, 0, normals, 2, nullptr, 0, &downDir, &h) == 1 && h.triangle == 1, "facing: down ray hits the top");
    Check(meshLabRaysIntersectFacing1(s, &up, 0, normals, 2, nullptr, 0, &upDir, &h) == 1 && h.triangle == -1, "facing: up ray passes the back");
    const uint8_t secondEither[] = { 0, 1 };
    Check(meshLabRaysIntersectFacing1(s, &up, 0, normals, 2, secondEither, 2, &upDir, &h) == 1 && h.triangle == 1, "facing: either side taken from behind");
    // A ray cast back toward its origin still faces against the projection's direction.
    Check(meshLabRaysIntersectFacing1(s, &up, 0, normals, 2, nullptr, 0, &downDir, &h) == 1 && h.triangle == 1, "facing: direction apart from the ray's");
    Check(meshLabRaysIntersectFacing1(s, &up, 0, normals, 1, nullptr, 0, &upDir, &h) == 1 && h.triangle == 1, "facing: past the normals every triangle");
    V3 above { .75f, .5f, .25f }, below { .75f, -.5f, .25f };
    Check(meshLabRaysNearestFacing1(s, &above, 0, normals, 2, nullptr, 0, &upDir, 0, &n) == 1 && n.triangle == 0, "nearest facing: normals along");
    Check(meshLabRaysNearestFacing1(s, &below, 0, normals, 2, nullptr, 0, &downDir, 0, &n) == 1 && n.triangle == -1, "nearest facing: normals against");
    Check(meshLabRaysNearestFacing1(s, &below, 0, normals, 2, secondEither, 2, &downDir, 0, &n) == 1 && n.triangle == 1, "nearest facing: |dot| either side");
    Check(meshLabRaysIntersectFacing1(s, &down, 0, nullptr, 2, nullptr, 0, &downDir, &h) == 0, "facing: no normals refused");

    meshLabRaysDestroy(s);

    // Holes: the square's UVs are its XZ; a 2 × 2 mask open (0) at u < .5, v >= .5, solid (255) elsewhere, cutoff 128.
    const Uv uvs[] = { { 0, 0 }, { 1, 0 }, { 1, 1 }, { 0, 1 } };
    const int maskOf[] = { 0, 0 };
    const Mask mask { 0, 2, 2, 128, { 1, 1, 0, 0 }, 1, 1 };
    const uint8_t texels[] = { 255, 255, 0, 255 }; // rows from the bottom: (0,0) (1,0) / (0,1) (1,1)
    void* c = meshLabRaysCreateClipped(v, 4, t, 2, maskOf, uvs, &mask, 1, texels, 4);
    Check(c != nullptr, "clipped scene");
    if (c)
    {
        Ray hole { { .25f, 1, .75f }, { 0, -1, 0 }, 2 };
        Check(meshLabRaysOccluded1(c, &hole) == 0, "a ray through the hole passes");
        Ray solid { { .75f, 1, .75f }, { 0, -1, 0 }, 2 };
        Check(meshLabRaysOccluded1(c, &solid) == 1, "a ray through the solid part is blocked");
        Ray solid2 { { .25f, 1, .25f }, { 0, -1, 0 }, 2 };
        Check(meshLabRaysOccluded1(c, &solid2) == 1, "the other triangle's solid part blocks");
        Check(meshLabRaysIntersect1(c, &hole, &h) == 1 && h.triangle == 1, "the closest hit ignores holes");
        meshLabRaysDestroy(c);
    }
    const Mask outside { 2, 2, 2, 128, { 1, 1, 0, 0 }, 0, 0 };
    Check(meshLabRaysCreateClipped(v, 4, t, 2, maskOf, uvs, &outside, 1, texels, 4) == nullptr, "a mask past its texels is refused");

    std::printf(failures ? "%d failed\n" : "rays: all passed\n", failures);
    return failures ? 1 : 0;
}
