// tree.cpp — see tree.h.
#include "tree.h"

namespace meshlab {

V3 ClosestPoint(V3 p, V3 a, V3 b, V3 c)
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
        float da = Dot(ap, ap), db = Dot(bp, bp), dc = Dot(cp, cp);
        return da <= db && da <= dc ? a : db <= dc ? b : c;
    }
    float inv = 1 / sum;
    return Mad(Mad(a, vb * inv, ab), vc * inv, ac);
}

Tree::Tree(const V3* vertices, int vertexCount, const int* indices, int triangleCount)
{
    std::vector<int> corners((size_t)triangleCount * 3);
    std::vector<Item> items;
    items.reserve((size_t)triangleCount);
    for (int f = 0; f < triangleCount; f++)
    {
        Item item { { FLT_MAX, FLT_MAX, FLT_MAX }, f | Item::Tag, { -FLT_MAX, -FLT_MAX, -FLT_MAX }, 0 };
        bool finite = true;
        for (int k = 0; k < 3; k++)
        {
            int i = indices[(size_t)f * 3 + (size_t)k];
            if (i < 0 || i >= vertexCount) i = 0;
            corners[(size_t)f * 3 + (size_t)k] = i;
            const float at[3] = { vertices[i].x, vertices[i].y, vertices[i].z };
            for (int a = 0; a < 3; a++)
            {
                finite &= std::fabs(at[a]) < 1e18f;     // false for NaN too
                if (at[a] < item.lo[a]) item.lo[a] = at[a];
                if (at[a] > item.hi[a]) item.hi[a] = at[a];
            }
        }
        if (finite) items.push_back(item);
    }
    if (items.empty())
    {
        Node empty;
        for (int a = 0; a < 3; a++) for (int l = 0; l < 4; l++) { empty.planes[a][l] = INFINITY; empty.planes[a + 3][l] = -INFINITY; }
        for (int& c : empty.child) c = ~0;
        nodes.push_back(empty);
        return;
    }
    std::vector<BuildNode> tree = BuildTree(items);
    nodes.reserve(items.size() / 6 + 8);
    blocks.reserve(items.size() / 2 + 8);
    Widen(tree, items, vertices, corners.data(), 0);
    nodes.shrink_to_fit();
    blocks.shrink_to_fit();
}

// A leaf, or a subtree of so few triangles that one block takes them all.
static bool IsLeaf(const BuildNode& n) { return n.left < 0 || n.count <= BlockSize; }

// The wide node of a binary one: its children opened, the largest box first, until there are four.
int Tree::Widen(const std::vector<BuildNode>& tree, const std::vector<Item>& items, const V3* vertices, const int* indices, int at)
{
    int kids[4] = { at }, count = 1;
    while (count < 4)
    {
        int pick = -1;
        float largest = -1;
        for (int i = 0; i < count; i++)
        {
            const BuildNode& n = tree[(size_t)kids[i]];
            if (IsLeaf(n)) continue;
            float x = n.hi[0] - n.lo[0], y = n.hi[1] - n.lo[1], z = n.hi[2] - n.lo[2], area = x * y + y * z + z * x;
            if (area > largest) { largest = area; pick = i; }
        }
        if (pick < 0) break;
        const BuildNode& open = tree[(size_t)kids[pick]];
        kids[pick] = open.left;
        kids[count++] = open.right;
    }
    int me = (int)nodes.size();
    nodes.emplace_back();
    for (int i = 0; i < 4; i++)
    {
        for (int a = 0; a < 3; a++)
        {
            nodes[(size_t)me].planes[a][i] = i < count ? tree[(size_t)kids[i]].lo[a] : INFINITY;
            nodes[(size_t)me].planes[a + 3][i] = i < count ? tree[(size_t)kids[i]].hi[a] : -INFINITY;
        }
        int child = i >= count ? ~0 : IsLeaf(tree[(size_t)kids[i]]) ? Leaf(tree[(size_t)kids[i]], items, vertices, indices)
            : Widen(tree, items, vertices, indices, kids[i]);
        nodes[(size_t)me].child[i] = child;
    }
    return me;
}

int Tree::Leaf(const BuildNode& n, const std::vector<Item>& items, const V3* vertices, const int* indices)
{
    int first = (int)blocks.size(), count = (n.count + BlockSize - 1) / BlockSize;
    for (int k = 0; k < count; k++)
    {
        Block b;
        for (int l = 0; l < BlockSize; l++)
        {
            int at = k * BlockSize + l, f = items[(size_t)(n.start + (at < n.count ? at : n.count - 1))].Triangle();
            const int* t = indices + (size_t)f * 3;
            float (*corner[3])[4] = { b.a, b.b, b.c };
            for (int c = 0; c < 3; c++)
            {
                const V3& p = vertices[t[c]];
                corner[c][0][l] = p.x; corner[c][1][l] = p.y; corner[c][2][l] = p.z;
            }
            b.id[l] = f;
        }
        blocks.push_back(b);
    }
    return ~(first * 8 + count);
}

} // namespace meshlab
