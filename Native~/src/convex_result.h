// convex_result.h
// The hulls a convex decomposition leaves, read through the ConvexDecomp_GetHull* exports
// whichever engine (V-HACD in collision.cpp, CoACD in coacd_bridge.cpp) made them.
#pragma once

#include <vector>

struct ConvexHullData
{
    std::vector<float> vertices;  // x,y,z,x,y,z,...
    std::vector<int>   indices;   // i0,i1,i2,...
    int vertexCount;
    int indexCount;
};

struct DecompResult
{
    std::vector<ConvexHullData> hulls;
};
