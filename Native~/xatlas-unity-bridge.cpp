// xatlas-unity-bridge.cpp
// Native bridge: wraps xatlas for Unity Editor tool.
// Build with Native~/CMakeLists.txt; the pinned xatlas.cpp is included below.
// Publish plugin binaries through the build-native CI workflow.

#include "xatlas.h"
#include "meshoptimizer.h"
#include <cstring>
#include <cstdint>
#include <vector>
#include <algorithm>
#include <cmath>

// Compile the pinned implementation (reviewed shape-preservation extension) so
// the bridge can repair its UV face mask before chart construction. No internal
// xatlas types cross the exported C ABI. Do not compile xatlas.cpp separately.
#include "xatlas.cpp"

#ifdef _WIN32
#define EXPORT extern "C" __declspec(dllexport)
#else
#define EXPORT extern "C" __attribute__((visibility("default")))
#endif

static xatlas::Atlas* s_atlas = nullptr;

// The stop request for s_atlas alone: another atlas of the library (an unwrap of remesh.cpp) never sees it.
static std::atomic<bool> s_stop{false};
static bool stopRequested() { return s_stop.load(std::memory_order_relaxed); }

// How the last chart computation or pack ended (xatlasPackStatus).
enum PackStatus : int { kPackDone = 0, kPackStopped = 1, kPackAtlasTooLarge = 2 };
static std::atomic<int> s_packStatus{kPackDone};

// xatlas's own progress checks stop the 3D chart computation at its next step.
static bool stopAwareProgress(xatlas::ProgressCategory, int, void*)
{
    return !stopRequested();
}

// Diagnostic for the explicit private oneTBB experiment, zero in normal builds.
EXPORT uint64_t meshLabParallelPackingBatches()
{
#ifdef MESHLAB_TBB_PACKING
    return xatlas::internal::parallelPackingBatches.load();
#else
    return 0;
#endif
}

static void validateUvFaces(xatlas::internal::UvMesh& mesh)
{
    // Upstream uses an absolute FLT_EPSILON area cutoff. Density normalization
    // legitimately produces smaller faces; leaving them ignored makes the
    // managed orphan recovery collapse otherwise valid source UVs.
    mesh.faceIgnore.zeroOutMemory();
    for (uint32_t f = 0; f < mesh.indices.size() / 3; ++f) {
        const auto& a = mesh.texcoords[mesh.indices[f * 3]];
        const auto& b = mesh.texcoords[mesh.indices[f * 3 + 1]];
        const auto& c = mesh.texcoords[mesh.indices[f * 3 + 2]];
        if (!std::isfinite(a.x) || !std::isfinite(a.y) ||
            !std::isfinite(b.x) || !std::isfinite(b.y) ||
            !std::isfinite(c.x) || !std::isfinite(c.y)) {
            mesh.faceIgnore.set(f);
            continue;
        }
        const double ux = double(b.x) - a.x, uy = double(b.y) - a.y;
        const double vx = double(c.x) - a.x, vy = double(c.y) - a.y;
        const double wx = double(c.x) - b.x, wy = double(c.y) - b.y;
        const double area = std::abs(ux * vy - vx * uy) * 0.5;
        const double edgeScale = std::max({ux * ux + uy * uy,
            vx * vx + vy * vy, wx * wx + wy * wy});
        if (area <= edgeScale * (4.0 * DBL_EPSILON))
            mesh.faceIgnore.set(f);
    }
}

// ── Lifecycle ──

EXPORT void xatlasCreate()
{
    if (s_atlas)
        xatlas::Destroy(s_atlas);
    s_stop = false;
    s_packStatus = kPackDone;
    s_atlas = xatlas::Create();
    reinterpret_cast<xatlas::Context*>(s_atlas)->meshLabStop = &s_stop;
    xatlas::SetProgressCallback(s_atlas, stopAwareProgress, nullptr);
}

// ── Stop ──

// Asks the running chart computation or pack, on any thread, to stop at its next check (a chart,
// a row of the placement search, a face). The work then ends without output: xatlasPackStatus
// reports it stopped and the atlas holds no meshes. xatlasCreate clears the request.
EXPORT void xatlasRequestStop()
{
    s_stop = true;
}

// 0: the last computation or pack ran to its end. 1: it was stopped. 2: the pack failed because
// its atlas grew past the size limit (see kMeshLabMaxAtlasPixels in xatlas.cpp).
EXPORT int xatlasPackStatus()
{
    return s_packStatus;
}

EXPORT void xatlasDestroy()
{
    if (s_atlas) {
        xatlas::Destroy(s_atlas);
        s_atlas = nullptr;
    }
}

// ── Input ──

// xatlas takes a mesh without indices for one with a triangle per three vertices, then copies them
// into buffers sized by the index count, zero: the write past them ends Unity. Such a mesh is refused.
static constexpr int kNoTriangles = int(xatlas::AddMeshError::InvalidIndexCount);

EXPORT int xatlasAddUvMesh(
    const float*    uvData,
    uint32_t        vertexCount,
    const uint32_t* indexData,
    uint32_t        indexCount,
    const uint32_t* faceMaterialData,
    uint32_t        faceCount)
{
    if (!s_atlas) return -1;
    if (indexCount == 0) return kNoTriangles;

    xatlas::UvMeshDecl decl;
    memset(&decl, 0, sizeof(decl));
    decl.vertexUvData    = uvData;
    decl.vertexCount     = vertexCount;
    decl.vertexStride    = sizeof(float) * 2;
    decl.indexData       = indexData;
    decl.indexCount       = indexCount;
    decl.indexFormat      = xatlas::IndexFormat::UInt32;
    decl.faceMaterialData = faceMaterialData;

    xatlas::AddMeshError err = xatlas::AddUvMesh(s_atlas, decl);
    if (err == xatlas::AddMeshError::Success) {
        auto* context = reinterpret_cast<xatlas::Context*>(s_atlas);
        validateUvFaces(*context->uvMeshInstances.back()->mesh);
    }
    return (int)err;
}

// Raw 3D mesh input for TRUE auto-unwrap. xatlas::ComputeCharts will
// generate charts from scratch using hard-edge detection on
// positions + normals; no UV0 hint is needed. Pair with
// xatlasComputeCharts (default ChartOptions) and xatlasPackCharts.
//
// positions: float3 per vertex (xyz)
// normals:   float3 per vertex (xyz) — may be null; xatlas will derive
//            face normals from positions in that case
// indices:   uint32 triangle index buffer
EXPORT int xatlasAddMesh(
    const float*    positions,
    const float*    normals,
    uint32_t        vertexCount,
    const uint32_t* indexData,
    uint32_t        indexCount)
{
    if (!s_atlas) return -1;
    if (indexCount == 0) return kNoTriangles;

    xatlas::MeshDecl decl;
    memset(&decl, 0, sizeof(decl));
    decl.vertexPositionData   = positions;
    decl.vertexPositionStride = sizeof(float) * 3;
    decl.vertexCount          = vertexCount;
    if (normals)
    {
        decl.vertexNormalData   = normals;
        decl.vertexNormalStride = sizeof(float) * 3;
    }
    decl.indexData    = indexData;
    decl.indexCount   = indexCount;
    decl.indexFormat  = xatlas::IndexFormat::UInt32;

    xatlas::AddMeshError err = xatlas::AddMesh(s_atlas, decl, 1);
    return (int)err;
}

// ── Processing ──

EXPORT void xatlasComputeCharts()
{
    if (!s_atlas) return;
    if (stopRequested()) { s_packStatus = kPackStopped; return; }
    xatlas::ChartOptions opts;
    xatlas::ComputeCharts(s_atlas, opts);
    if (stopRequested()) s_packStatus = kPackStopped;
}

static void packCharts(
    int      maxChartSize,
    uint32_t padding,
    float    texelsPerUnit,
    uint32_t resolution,
    int      bilinear,
    int      blockAlign,
    int      bruteForce,
    int      rotateCharts,
    int      rotateChartsToAxis,
    bool     preserveShape)
{
    if (!s_atlas) return;

    xatlas::PackOptions opts;
    opts.preserveChartShape = preserveShape;
    opts.maxChartSize        = maxChartSize;
    opts.padding             = padding;
    opts.texelsPerUnit       = texelsPerUnit;
    opts.resolution          = resolution;
    opts.bilinear            = (bilinear  != 0);
    opts.blockAlign          = (blockAlign != 0);
    opts.bruteForce          = (bruteForce != 0);
    opts.rotateCharts        = (rotateCharts       != 0);
    opts.rotateChartsToAxis  = (rotateChartsToAxis != 0);

    // A computation stopped before this pack leaves its charts unfinished: do not pack them.
    if (stopRequested()) { s_packStatus = kPackStopped; return; }
    xatlas::internal::s_meshLabAtlasTooLarge = false;
    xatlas::PackCharts(s_atlas, opts);
    if (stopRequested()) s_packStatus = kPackStopped;
    else if (xatlas::internal::s_meshLabAtlasTooLarge) s_packStatus = kPackAtlasTooLarge;
    else s_packStatus = kPackDone;
}

EXPORT void xatlasPackCharts(int size, uint32_t padding, float density, uint32_t resolution,
    int bilinear, int blocks, int bruteForce, int rotate, int axis)
{
    packCharts(size,padding,density,resolution,bilinear,blocks,bruteForce,rotate,axis,false);
}

EXPORT void xatlasPackChartsPreserveShape(int size, uint32_t padding, float density, uint32_t resolution,
    int bilinear, int blocks, int bruteForce, int rotate, int axis)
{
    packCharts(size,padding,density,resolution,bilinear,blocks,bruteForce,rotate,axis,true);
}

// ── Queries ──

EXPORT int      xatlasGetMeshCount()   { return s_atlas ? (int)s_atlas->meshCount : 0; }
EXPORT uint32_t xatlasGetAtlasWidth()  { return s_atlas ? s_atlas->width  : 0; }
EXPORT uint32_t xatlasGetAtlasHeight() { return s_atlas ? s_atlas->height : 0; }
EXPORT uint32_t xatlasGetChartCount()  { return s_atlas ? s_atlas->chartCount : 0; }

// ── Raw output data — C# handles all mapping ──

EXPORT int xatlasGetOutputVertexCount(int meshIndex)
{
    if (!s_atlas || meshIndex < 0 || meshIndex >= (int)s_atlas->meshCount)
        return 0;
    return (int)s_atlas->meshes[meshIndex].vertexCount;
}

EXPORT int xatlasGetOutputIndexCount(int meshIndex)
{
    if (!s_atlas || meshIndex < 0 || meshIndex >= (int)s_atlas->meshCount)
        return 0;
    return (int)s_atlas->meshes[meshIndex].indexCount;
}

// Per-output-vertex: xref (original vertex index), packed UV [0..1], chartIndex
EXPORT int xatlasGetOutputVertexData(
    int       meshIndex,
    uint32_t* outXref,
    float*    outUV,
    uint32_t* outChartIndex,
    int       maxVerts)
{
    if (!s_atlas || meshIndex < 0 || meshIndex >= (int)s_atlas->meshCount)
        return 0;

    const xatlas::Mesh& mesh = s_atlas->meshes[meshIndex];
    int count = (int)mesh.vertexCount;
    if (count > maxVerts) count = maxVerts;

    float invW = s_atlas->width  > 0 ? 1.0f / (float)s_atlas->width  : 1.0f;
    float invH = s_atlas->height > 0 ? 1.0f / (float)s_atlas->height : 1.0f;

    for (int i = 0; i < count; i++) {
        outXref[i]        = mesh.vertexArray[i].xref;
        outUV[i * 2 + 0]  = mesh.vertexArray[i].uv[0] * invW;
        outUV[i * 2 + 1]  = mesh.vertexArray[i].uv[1] * invH;
        outChartIndex[i]   = mesh.vertexArray[i].chartIndex;
    }
    return count;
}

// Output index buffer (triangles referencing output vertices)
EXPORT int xatlasGetOutputIndices(
    int       meshIndex,
    uint32_t* outIndices,
    int       maxIndices)
{
    if (!s_atlas || meshIndex < 0 || meshIndex >= (int)s_atlas->meshCount)
        return 0;

    const xatlas::Mesh& mesh = s_atlas->meshes[meshIndex];
    int count = (int)mesh.indexCount;
    if (count > maxIndices) count = maxIndices;

    memcpy(outIndices, mesh.indexArray, count * sizeof(uint32_t));
    return count;
}

// ══════════════════════════════════════════════════════════════════
// meshoptimizer — full optimization pipeline (dedup + cache + overdraw + fetch)
//
// vertexData:          interleaved vertex buffer, position MUST be first 12 bytes (float3)
// vertexCount:         number of vertices in the input
// vertexStride:        bytes per vertex (must be >= 12)
// dedupStride:         bytes to compare per vertex for deduplication (0 = full vertexStride)
//                      Use this to exclude tangent/color from dedup comparison.
//                      Dedup-relevant channels (pos, normal, uvs) must be packed first in layout.
// indices:             input index buffer (triangles)
// indexCount:          number of indices (must be multiple of 3)
// overdrawThreshold:   meshopt_optimizeOverdraw threshold (typically 1.05)
// outVertexData:       caller-allocated buffer, vertexCount * vertexStride bytes
// outIndices:          caller-allocated buffer, indexCount uint32s
// outVertexCount:      receives actual vertex count after deduplication
//
// Returns: 0 = OK, 1 = null pointer, 2 = stride < 12, 3 = indexCount not multiple of 3
// ══════════════════════════════════════════════════════════════════

EXPORT int meshoptOptimize(
    const unsigned char* vertexData,
    uint32_t             vertexCount,
    uint32_t             vertexStride,
    uint32_t             dedupStride,
    const uint32_t*      indices,
    uint32_t             indexCount,
    float                overdrawThreshold,
    unsigned char*       outVertexData,
    uint32_t*            outIndices,
    uint32_t*            outVertexCount)
{
    // ── Validation ──
    if (!vertexData || !indices || !outVertexData || !outIndices || !outVertexCount)
        return 1;
    if (vertexStride < 12)
        return 2;
    if (indexCount % 3 != 0)
        return 3;
    if (vertexCount == 0 || indexCount == 0) {
        *outVertexCount = 0;
        return 0;
    }

    // ── 1. Generate vertex remap (deduplication) ──
    // If dedupStride is set, build a key-only buffer for comparison
    uint32_t actualDedupStride = (dedupStride > 0 && dedupStride <= vertexStride) ? dedupStride : vertexStride;
    
    std::vector<unsigned int> remap(vertexCount);
    size_t newVertexCount;
    
    if (actualDedupStride < vertexStride) {
        // Build compacted key buffer (only dedup-relevant bytes per vertex)
        std::vector<unsigned char> keyBuffer(vertexCount * actualDedupStride);
        for (uint32_t i = 0; i < vertexCount; i++)
            memcpy(&keyBuffer[i * actualDedupStride], &vertexData[i * vertexStride], actualDedupStride);
        
        newVertexCount = meshopt_generateVertexRemap(
            remap.data(), indices, indexCount,
            keyBuffer.data(), vertexCount, actualDedupStride);
    } else {
        newVertexCount = meshopt_generateVertexRemap(
            remap.data(), indices, indexCount,
            vertexData, vertexCount, vertexStride);
    }

    // ── 2. Apply remap to FULL vertex buffer (all channels including tangent) ──
    meshopt_remapIndexBuffer(outIndices, indices, indexCount, remap.data());
    meshopt_remapVertexBuffer(outVertexData, vertexData, vertexCount, vertexStride, remap.data());

    // ── 3. Optimize vertex cache (triangle reorder for GPU post-transform cache) ──
    meshopt_optimizeVertexCache(outIndices, outIndices, indexCount, newVertexCount);

    // ── 4. Optimize overdraw (needs position as first 12 bytes in stride) ──
    meshopt_optimizeOverdraw(outIndices, outIndices, indexCount,
        reinterpret_cast<const float*>(outVertexData),
        newVertexCount, vertexStride, overdrawThreshold);

    // ── 5. Optimize vertex fetch (reorder vertices for sequential access) ──
    meshopt_optimizeVertexFetch(outVertexData, outIndices, indexCount,
        outVertexData, newVertexCount, vertexStride);

    *outVertexCount = (uint32_t)newVertexCount;
    return 0;
}

// ══════════════════════════════════════════════════════════════════
// meshoptimizer — mesh simplification with attribute preservation
//
// Uses meshopt_simplifyWithAttributes to reduce triangle count while
// preserving vertex attributes (normals, UVs) weighted by importance.
//
// vertexData:          interleaved vertex buffer, position MUST be first 12 bytes (float3)
// vertexCount:         number of vertices
// vertexStride:        bytes per vertex (must be >= 12)
// indices:             input index buffer (triangles)
// indexCount:          number of indices (must be multiple of 3)
// attributes:          float array of per-vertex attributes (e.g. normal xyz + uv2 xy)
// attributeStride:     bytes per vertex in the attribute array
// attributeWeights:    importance weight per scalar attribute
// attributeCount:      number of scalar attributes (max 16)
// targetRatio:         fraction of triangles to keep (0.0–1.0)
// targetError:         maximum allowed simplification error
// options:             meshopt simplify flags (LockBorder=1, Sparse=2, ErrorAbsolute=4, Prune=8,
//                      Regularize=16, Permissive=32, RegularizeLight=64)
// outIndices:          caller-allocated buffer, indexCount uint32s (only outIndexCount used)
// outIndexCount:       receives actual output index count
// outResultError:      receives achieved error (can be NULL)
//
// Returns: 0 = OK, 1 = null pointer, 2 = stride < 12, 3 = indexCount not multiple of 3,
//          4 = attributeCount too large
// ══════════════════════════════════════════════════════════════════

static int simplifyMesh(
    const unsigned char* vertexData,
    uint32_t             vertexCount,
    uint32_t             vertexStride,
    const uint32_t*      indices,
    uint32_t             indexCount,
    const float*         attributes,
    uint32_t             attributeStride,
    const float*         attributeWeights,
    uint32_t             attributeCount,
    float                targetRatio,
    float                targetError,
    uint32_t             options,
    const unsigned char* vertexLocks,
    uint32_t*            outIndices,
    uint32_t*            outIndexCount,
    float*               outResultError)
{
    // ── Validation ──
    if (!vertexData || !indices || !outIndices || !outIndexCount)
        return 1;
    if (vertexStride < 12)
        return 2;
    if (indexCount % 3 != 0)
        return 3;
    if (attributeCount > 16)
        return 4;
    if (vertexCount == 0 || indexCount == 0) {
        *outIndexCount = 0;
        if (outResultError) *outResultError = 0.0f;
        return 0;
    }

    // Compute target index count from ratio
    size_t targetIndexCount = (size_t)(indexCount * targetRatio);
    // Round down to multiple of 3
    targetIndexCount = (targetIndexCount / 3) * 3;
    if (targetIndexCount < 3) targetIndexCount = 3;

    float resultError = 0.0f;

    size_t newIndexCount;
    if (vertexLocks || (attributes && attributeWeights && attributeCount > 0)) {
        newIndexCount = meshopt_simplifyWithAttributes(
            outIndices,
            indices, indexCount,
            reinterpret_cast<const float*>(vertexData),
            vertexCount, vertexStride,
            attributes, attributeStride,
            attributeWeights, attributeCount,
            vertexLocks,
            targetIndexCount, targetError,
            options,
            &resultError);
    } else {
        newIndexCount = meshopt_simplify(
            outIndices,
            indices, indexCount,
            reinterpret_cast<const float*>(vertexData),
            vertexCount, vertexStride,
            targetIndexCount, targetError,
            options,
            &resultError);
    }

    // ── Post-simplify optimization ──
    meshopt_optimizeVertexCache(outIndices, outIndices, newIndexCount, vertexCount);
    meshopt_optimizeOverdraw(outIndices, outIndices, newIndexCount,
        reinterpret_cast<const float*>(vertexData),
        vertexCount, vertexStride, 1.05f);

    *outIndexCount = (uint32_t)newIndexCount;
    if (outResultError) *outResultError = resultError;
    return 0;
}

// Keep the existing entry point/ABI for other callers and older packages.
EXPORT int meshoptSimplify(
    const unsigned char* vertices, uint32_t vertexCount, uint32_t vertexStride,
    const uint32_t* indices, uint32_t indexCount,
    const float* attributes, uint32_t attributeStride,
    const float* weights, uint32_t attributeCount,
    float ratio, float error, uint32_t options,
    uint32_t* output, uint32_t* outputCount, float* outputError)
{
    return simplifyMesh(vertices, vertexCount, vertexStride, indices, indexCount,
        attributes, attributeStride, weights, attributeCount, ratio, error, options,
        nullptr, output, outputCount, outputError);
}

// 1: Lock/Protect flags with LockBorder, Sparse, ErrorAbsolute, Prune and Permissive.
// 2: also Regularize and RegularizeLight (meshoptimizer v1.3). Managed code that passes
//    them asks for 2 first, so an older plugin refuses the call instead of asserting.
// 3: also PreserveFolds and ErrorClamped, and meshoptSimplifyConstrainedUpdate
//    (meshopt_simplifyWithUpdate: the kept vertices moved to where they fit best).
EXPORT int meshoptConstraintVersion() { return 3; }

// The options the constrained call accepts, by meshoptimizer's own names.
static const uint32_t ConstrainedOptions =
    meshopt_SimplifyLockBorder | meshopt_SimplifySparse | meshopt_SimplifyErrorAbsolute |
    meshopt_SimplifyPrune | meshopt_SimplifyRegularize | meshopt_SimplifyPermissive |
    meshopt_SimplifyRegularizeLight | meshopt_SimplifyPreserveFolds | meshopt_SimplifyErrorClamped;

// One Lock/Protect byte per render vertex; positional wedges are tagged together
// by the caller. Locks still apply when all attribute costs are zero.
EXPORT int meshoptSimplifyConstrained(
    const unsigned char* vertices, uint32_t vertexCount, uint32_t vertexStride,
    const uint32_t* indices, uint32_t indexCount,
    const float* attributes, uint32_t attributeStride,
    const float* weights, uint32_t attributeCount,
    const unsigned char* locks, uint32_t lockCount,
    float ratio, float error, uint32_t options,
    uint32_t* output, uint32_t* outputCount, float* outputError)
{
    if (!vertices || !indices || !output || !outputCount || !locks) return 1;
    if (vertexStride < 12 || vertexStride > 256 || vertexStride % 4 != 0) return 2;
    if (indexCount % 3 != 0) return 3;
    if (attributeCount > 16 || (attributeCount && (!attributes || !weights ||
        attributeStride < attributeCount * 4 || attributeStride > 256 || attributeStride % 4 != 0))) return 4;
    if (lockCount != vertexCount) return 5;
    for (uint32_t i = 0; i < vertexCount; ++i)
        if (locks[i] & ~(meshopt_SimplifyVertex_Lock | meshopt_SimplifyVertex_Protect)) return 5;
    for (uint32_t i = 0; i < indexCount; ++i)
        if (indices[i] >= vertexCount) return 6;
    // Accept only the flags exposed by our managed ABI, preventing native asserts.
    if (!(ratio >= 0 && ratio <= 1) || !(error >= 0) || !std::isfinite(error) || (options & ~ConstrainedOptions)) return 7;
    for (uint32_t i = 0; i < vertexCount; ++i) {
        const float* position = reinterpret_cast<const float*>(vertices + size_t(i) * vertexStride);
        for (uint32_t k = 0; k < 3; ++k) if (!std::isfinite(position[k])) return 7;
        for (uint32_t k = 0; k < attributeCount; ++k)
            if (!std::isfinite(attributes[size_t(i) * (attributeStride / 4) + k])) return 7;
    }
    for (uint32_t k = 0; k < attributeCount; ++k)
        if (!(weights[k] >= 0) || !std::isfinite(weights[k])) return 7;
    return simplifyMesh(vertices, vertexCount, vertexStride, indices, indexCount,
        attributes, attributeStride, weights, attributeCount, ratio, error, options,
        locks, output, outputCount, outputError);
}

// Drops degenerate triangles (two corners at one position) and repeats of an earlier
// triangle in the same winding; a triangle and its reverse both stay (a two-sided wall).
// Positions are float3. Returns the indices kept, written to output (indexCount long),
// or -1 on bad input: a null pointer, a count not a multiple of 3, an index out of range.
EXPORT int meshoptFilterFaces(
    const float* positions, uint32_t vertexCount,
    const uint32_t* indices, uint32_t indexCount,
    uint32_t* output)
{
    if (!positions || !indices || !output || indexCount % 3 != 0) return -1;
    for (uint32_t i = 0; i < indexCount; ++i)
        if (indices[i] >= vertexCount) return -1;
    return int(meshopt_filterIndexBuffer(output, indices, indexCount,
        positions, vertexCount, sizeof(float) * 3, sizeof(float) * 3));
}

// meshopt_generatePositionRemap on float3 positions (tightly packed): destination[i] is the first
// vertex at i's position, i itself when no earlier one has it. Coordinates are compared as floats.
// 0 when done, -1 on a null pointer.
EXPORT int meshoptPositionRemap(const float* positions, uint32_t vertexCount, uint32_t* destination)
{
    if (!positions || !destination) return -1;
    meshopt_generatePositionRemap(destination, positions, vertexCount, sizeof(float) * 3);
    return 0;
}

// meshopt_simplifyWithUpdate with the constrained call's checks: positions (float3, tightly
// packed), attributes (attributeCount floats a vertex) and indices are updated in place.
// The kept vertices move to where they fit the source best; a Locked vertex stays put.
EXPORT int meshoptSimplifyConstrainedUpdate(
    float* positions, uint32_t vertexCount,
    uint32_t* indices, uint32_t indexCount,
    float* attributes, const float* weights, uint32_t attributeCount,
    const unsigned char* locks,
    float ratio, float error, uint32_t options,
    uint32_t* outputCount, float* outputError)
{
    if (!positions || !indices || !outputCount || !locks) return 1;
    if (indexCount % 3 != 0) return 3;
    if (attributeCount > 16 || (attributeCount && (!attributes || !weights))) return 4;
    for (uint32_t i = 0; i < vertexCount; ++i)
        if (locks[i] & ~(meshopt_SimplifyVertex_Lock | meshopt_SimplifyVertex_Protect)) return 5;
    for (uint32_t i = 0; i < indexCount; ++i)
        if (indices[i] >= vertexCount) return 6;
    if (!(ratio >= 0 && ratio <= 1) || !(error >= 0) || !std::isfinite(error) || (options & ~ConstrainedOptions)) return 7;
    for (size_t i = 0; i < size_t(vertexCount) * 3; ++i) if (!std::isfinite(positions[i])) return 7;
    for (size_t i = 0; i < size_t(vertexCount) * attributeCount; ++i) if (!std::isfinite(attributes[i])) return 7;
    for (uint32_t k = 0; k < attributeCount; ++k)
        if (!(weights[k] >= 0) || !std::isfinite(weights[k])) return 7;
    if (vertexCount == 0 || indexCount == 0) {
        *outputCount = 0;
        if (outputError) *outputError = 0.0f;
        return 0;
    }
    size_t target = (size_t(indexCount * ratio) / 3) * 3;
    if (target < 3) target = 3;
    float resultError = 0.0f;
    size_t count = meshopt_simplifyWithUpdate(indices, indexCount, positions, vertexCount, 12,
        attributeCount ? attributes : nullptr, attributeCount * 4, attributeCount ? weights : nullptr, attributeCount,
        locks, target, error, options, &resultError);
    *outputCount = uint32_t(count);
    if (outputError) *outputError = resultError;
    return 0;
}
