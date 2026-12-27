// cut_triangulation.h
// Constrained Delaunay triangulation of the points and edges of a flat cut, for CoACD (see CDT.h).
#pragma once

#include <array>
#include <utility>
#include <vector>

namespace meshlab {

/// The triangles, counter-clockwise, that fill the convex hull of the points with the edges kept as sides. An edge that
/// runs through a point is kept in pieces. Edges that cross cannot both be kept: the first one stays, and the triangles
/// the later one runs through are left out. Points on one line give no triangles.
/// Throws std::runtime_error for a point that is not finite, for two points at one place (closer than a billionth of
/// the cut's size) and for an edge of points that are not there.
std::vector<std::array<int, 3>> TriangulateCut(const std::vector<std::array<double, 2>>& points,
                                               const std::vector<std::pair<int, int>>& edges);

} // namespace meshlab
