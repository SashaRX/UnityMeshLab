// coacd_bridge.cpp
// Native bridge: CoACD convex decomposition (collision-aware, plane cuts, no voxels).
// Built without CoACD's OpenVDB preprocessing, so the input must be a closed, consistently
// wound mesh without self-intersections; anything else is answered with CoACD_NotManifold
// and the caller decomposes it with V-HACD instead.
// The hulls are read and freed through the ConvexDecomp_* exports of collision.cpp.

#include "coacd.h"
#include "convex_result.h"

#include <cmath>
#include <exception>
#include <iostream>
#include <streambuf>
#include <stdexcept>
#include <string>

#ifdef _WIN32
#define EXPORT extern "C" __declspec(dllexport)
#else
#define EXPORT extern "C" __attribute__((visibility("default")))
#endif

enum CoacdStatus
{
    CoACD_Ok = 0,
    CoACD_BadInput = 1,
    CoACD_NotManifold = 2,
    CoACD_Failed = 3,
};

// Built without spdlog, CoACD writes its progress to std::cout; set_log_level does nothing
// then. The editor's log would take every line, so std::cout is muted while it runs.
class MuteStdout
{
    struct Null : std::streambuf { int overflow(int c) override { return c; } };
    Null null;
    std::streambuf* saved;
public:
    MuteStdout() : saved(std::cout.rdbuf(&null)) {}
    ~MuteStdout() { std::cout.rdbuf(saved); }
    MuteStdout(const MuteStdout&) = delete;
    MuteStdout& operator=(const MuteStdout&) = delete;
};

static bool ValidInput(const float* vertices, int vertexCount, const int* indices, int indexCount)
{
    if (!vertices || !indices || vertexCount < 4 || indexCount < 12 || indexCount % 3 != 0)
        return false;
    for (int i = 0; i < vertexCount * 3; i++)
        if (!std::isfinite(vertices[i])) return false;
    for (int i = 0; i < indexCount; i++)
        if (indices[i] < 0 || indices[i] >= vertexCount) return false;
    return true;
}

static coacd::Mesh ToCoacd(const float* vertices, int vertexCount, const int* indices, int indexCount)
{
    coacd::Mesh mesh;
    mesh.vertices.reserve(vertexCount);
    for (int v = 0; v < vertexCount; v++)
        mesh.vertices.push_back({vertices[v * 3], vertices[v * 3 + 1], vertices[v * 3 + 2]});
    mesh.indices.reserve(indexCount / 3);
    for (int t = 0; t < indexCount; t += 3)
        mesh.indices.push_back({indices[t], indices[t + 1], indices[t + 2]});
    return mesh;
}

static DecompResult* ToResult(const std::vector<coacd::Mesh>& parts)
{
    auto* result = new DecompResult();
    result->hulls.reserve(parts.size());
    for (const auto& part : parts)
    {
        ConvexHullData hull;
        hull.vertexCount = (int)part.vertices.size();
        hull.indexCount = (int)part.indices.size() * 3;
        hull.vertices.reserve(part.vertices.size() * 3);
        for (const auto& p : part.vertices)
            for (int k = 0; k < 3; k++) hull.vertices.push_back((float)p[k]);
        hull.indices.reserve(hull.indexCount);
        for (const auto& t : part.indices)
            for (int k = 0; k < 3; k++) hull.indices.push_back(t[k]);
        result->hulls.push_back(std::move(hull));
    }
    return result;
}

// concavity: CoACD's threshold, the largest concavity a part may keep (0.01-1, relative to the
// mesh's bounds). maxHulls <= 0: no limit. maxVertsPerHull > 0 decimates each hull to that many.
// Returns a handle for the ConvexDecomp_GetHull* exports, or null with the reason in *status.
EXPORT void* CoACD_Compute(
    const float* vertices,
    int          vertexCount,
    const int*   indices,
    int          indexCount,
    double       concavity,
    int          maxHulls,
    int          maxVertsPerHull,
    unsigned int seed,
    int*         status)
{
    int ignored = 0;
    int& outStatus = status ? *status : ignored;
    if (!ValidInput(vertices, vertexCount, indices, indexCount) || !(concavity > 0) || concavity > 1)
    {
        outStatus = CoACD_BadInput;
        return nullptr;
    }
    try
    {
        MuteStdout mute;
        auto parts = coacd::CoACD(ToCoacd(vertices, vertexCount, indices, indexCount),
            concavity, maxHulls > 0 ? maxHulls : -1, "off",
            50, 2000, 20, 150, 3, false, true,
            maxVertsPerHull > 0, maxVertsPerHull > 0 ? maxVertsPerHull : 256,
            false, 0.01, "ch", seed, false);
        if (parts.empty())
        {
            outStatus = CoACD_Failed;
            return nullptr;
        }
        outStatus = CoACD_Ok;
        return ToResult(parts);
    }
    catch (const std::runtime_error& e)
    {
        outStatus = std::string(e.what()).find("manifold") != std::string::npos ? CoACD_NotManifold : CoACD_Failed;
    }
    catch (const std::exception&)
    {
        outStatus = CoACD_Failed;
    }
    return nullptr;
}
