// build.h — the binary tree the four-wide one (tree.h) is made from: a binned surface-area-heuristic build (Wald 2007) over
// the triangles' boxes, the upper levels split on the calling thread, the subtrees below them on the cores. The tree is the
// same whatever the number of threads.
#pragma once
#include <vector>

namespace meshlab {

struct V3 { float x, y, z; };

// A triangle's box and its number. The build reorders these, so a subtree's triangles end up side by side. It adds the rows
// as four floats, the number with them: tagged, since a small number read as a float is a denormal, which halves its speed.
struct Item
{
    float lo[3]; int tagged;
    float hi[3]; int unused;

    static constexpr int Tag = 1 << 30;     // numbers go up to 1 << 28 (a leaf's number holds no more)
    int Triangle() const { return tagged & ~Tag; }
};

struct BuildNode
{
    float lo[3], hi[3];
    int left, right;            // -1 for a leaf
    int start, count;           // the subtree's items, a leaf or not
};

// Triangles a tree test takes at once: a leaf costs its blocks, not its triangles.
constexpr int BlockSize = 4;
constexpr int MaxLeaf = 2 * BlockSize;
// No path from the root is longer: past SplitDepth levels every split halves the items, and their number fits in 31 bits.
constexpr int SplitDepth = 64, MaxDepth = SplitDepth + 32;

// The nodes over the items (at least one), the root first, reordering them.
std::vector<BuildNode> BuildTree(std::vector<Item>& items);

} // namespace meshlab
