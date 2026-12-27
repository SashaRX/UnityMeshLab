// CDT.h
// What CoACD's clip.cpp asks of a triangulation, answered by cut_triangulation.cpp. CoACD names the CDT library
// (MPL-2.0) here; no file of that library is downloaded, compiled or copied. CMakeLists.txt puts this folder on
// CoACD's include path.
#pragma once

#include "cut_triangulation.h"

#include <array>
#include <cstddef>
#include <utility>
#include <vector>

namespace CDT {

namespace detail {
namespace defaults {
constexpr int vertexInsertionOrder = 0;
} // namespace defaults
} // namespace detail

enum class IntersectingConstraintEdges { TryResolve };

template <typename T>
struct V2d {
    T x, y;
};

struct Triangle {
    std::array<int, 3> vertices;
};

template <typename T>
class Triangulation {
public:
    std::vector<V2d<T>> vertices;
    std::vector<Triangle> triangles;

    Triangulation(int, IntersectingConstraintEdges, T) {}

    template <typename Iterator, typename GetX, typename GetY>
    void insertVertices(Iterator first, Iterator last, GetX x, GetY y) {
        for (; first != last; ++first) vertices.push_back({x(*first), y(*first)});
    }

    template <typename Iterator, typename GetStart, typename GetEnd>
    void insertEdges(Iterator first, Iterator last, GetStart start, GetEnd end) {
        for (; first != last; ++first) edges.push_back({start(*first), end(*first)});
    }

    // CoACD's last call, with every point and edge given: the triangles are made here.
    void eraseSuperTriangle() {
        std::vector<std::array<double, 2>> points;
        points.reserve(vertices.size());
        for (const auto& v : vertices) points.push_back({(double)v.x, (double)v.y});
        for (const auto& t : meshlab::TriangulateCut(points, edges)) triangles.push_back({t});
    }

private:
    std::vector<std::pair<int, int>> edges;
};

} // namespace CDT
