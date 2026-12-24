// build.cpp — see build.h.
#include "build.h"
#include "simd4.h"
#include <algorithm>
#include <atomic>
#include <cfloat>
#include <exception>
#include <new>
#include <system_error>
#include <thread>
#include <utility>

namespace meshlab {
namespace {

constexpr int Bins = 16;
constexpr float NodeCost = 1.0f, BlockCost = 1.0f;
// Below ParallelItems one thread is as fast; a subtree of JobItems is not split into two jobs.
constexpr int ParallelItems = 1 << 14, JobItems = 1 << 12, JobDepth = 7;

// The fourth lane holds nothing of use.
struct Box
{
    F4 lo = Set(FLT_MAX), hi = Set(-FLT_MAX);

    MESHLAB_INLINE void Grow(F4 otherLo, F4 otherHi) { lo = Min(lo, otherLo); hi = Max(hi, otherHi); }
};

float HalfArea(const Box& b)
{
    float e[4];
    Store(e, b.hi - b.lo);
    return e[0] * e[1] + e[1] * e[2] + e[2] * e[0];
}

// Twice the middle of an item's box along an axis: what it is sorted by.
MESHLAB_INLINE float Middle(const Item& i, int axis) { return i.lo[axis] + i.hi[axis]; }

int Blocks(int count) { return (count + BlockSize - 1) / BlockSize; }

struct Bin { Box box; int count = 0; };

class Builder
{
public:
    explicit Builder(Item* items) : items(items) {}

    std::vector<BuildNode> nodes;

    int Build(int start, int count, int depth)
    {
        int me = (int)nodes.size(), mid;
        nodes.emplace_back();
        if (!Split(nodes[(size_t)me], start, count, depth, mid)) return me;
        int left = Build(start, mid - start, depth + 1);
        int right = Build(mid, start + count - mid, depth + 1);
        nodes[(size_t)me].left = left;
        nodes[(size_t)me].right = right;
        return me;
    }

    // The node over the items: a leaf (false), or its items parted at mid for two children still to build.
    bool Split(BuildNode& node, int start, int count, int depth, int& mid)
    {
        Box box, middles;
        for (int i = start; i < start + count; i++)
        {
            F4 lo = Load(items[i].lo), hi = Load(items[i].hi);
            box.Grow(lo, hi);
            F4 middle = lo + hi;
            middles.Grow(middle, middle);
        }
        float lo[4], hi[4], from[4], to[4];
        Store(lo, box.lo); Store(hi, box.hi); Store(from, middles.lo); Store(to, middles.hi);
        for (int a = 0; a < 3; a++) { node.lo[a] = lo[a]; node.hi[a] = hi[a]; }
        node.left = node.right = -1;
        node.start = start; node.count = count;
        mid = start;
        if (count <= BlockSize) return false;

        int longest = 0;
        for (int a = 1; a < 3; a++) if (to[a] - from[a] > to[longest] - from[longest]) longest = a;
        if (depth < SplitDepth)
        {
            int axis = -1; float plane = 0;
            float cost = BestPlane(start, count, from, to, axis, plane);
            float area = HalfArea(box);
            bool cheaper = axis >= 0 && NodeCost * area + BlockCost * cost < BlockCost * area * (float)Blocks(count);
            if (cheaper) mid = Part(start, count, axis, plane);
            if (mid == start || mid == start + count)
            {
                mid = start;
                if (count <= MaxLeaf) return false;
                // No plane pays, and the leaf would be too large: the middle of the longest side.
                mid = Part(start, count, longest, from[longest] + (to[longest] - from[longest]) * 0.5f);
            }
            if (mid > start && mid < start + count) return true;
        }
        else if (count <= MaxLeaf) return false;
        // Items that all lie in one place, or a path grown too long: two halves.
        mid = start + count / 2;
        std::nth_element(items + start, items + mid, items + start + count, [longest](const Item& a, const Item& b)
        {
            float x = Middle(a, longest), y = Middle(b, longest);
            return x < y || (x == y && a.tagged < b.tagged);
        });
        return true;
    }

private:
    Item* items;

    // The cheapest plane between two bins over the three axes, by the area and the blocks on either side of it.
    float BestPlane(int start, int count, const float* from, const float* to, int& bestAxis, float& plane)
    {
        Bin bins[3][Bins];
        float scale[3]; bool wide[3];
        for (int a = 0; a < 3; a++)
        {
            float extent = to[a] - from[a];
            scale[a] = (float)Bins / extent;
            wide[a] = extent > 0 && scale[a] <= FLT_MAX;
        }
        for (int i = start; i < start + count; i++)
        {
            F4 lo = Load(items[i].lo), hi = Load(items[i].hi);
            for (int a = 0; a < 3; a++)
            {
                if (!wide[a]) continue;
                Bin& b = bins[a][std::min(Bins - 1, (int)((Middle(items[i], a) - from[a]) * scale[a]))];
                b.box.Grow(lo, hi);
                b.count++;
            }
        }
        float best = FLT_MAX;
        for (int a = 0; a < 3; a++)
        {
            if (!wide[a]) continue;
            float right[Bins]; int onRight[Bins];
            Box r; int n = 0;
            for (int b = Bins - 1; b > 0; b--)
            {
                r.Grow(bins[a][b].box.lo, bins[a][b].box.hi);
                n += bins[a][b].count;
                right[b] = n > 0 ? HalfArea(r) : 0; onRight[b] = n;
            }
            Box l; n = 0;
            for (int b = 1; b < Bins; b++)
            {
                l.Grow(bins[a][b - 1].box.lo, bins[a][b - 1].box.hi);
                n += bins[a][b - 1].count;
                if (n == 0 || onRight[b] == 0) continue;
                float cost = HalfArea(l) * (float)Blocks(n) + right[b] * (float)Blocks(onRight[b]);
                if (cost < best) { best = cost; bestAxis = a; plane = from[a] + (float)b * (to[a] - from[a]) / (float)Bins; }
            }
        }
        return best;
    }

    int Part(int start, int count, int axis, float plane)
    {
        Item* mid = std::partition(items + start, items + start + count, [=](const Item& i) { return Middle(i, axis) < plane; });
        return (int)(mid - items);
    }
};

// A subtree of the upper levels: a node split on the calling thread, or a job built whole on one of the cores.
struct Part
{
    int start, count, depth;
    BuildNode node {};
    int left = -1, right = -1, job = -1;
};

int Plan(Builder& top, std::vector<Part>& parts, std::vector<int>& jobs, int start, int count, int depth)
{
    int me = (int)parts.size(), mid;
    parts.push_back({ start, count, depth });
    if (count < JobItems || depth >= JobDepth)
    {
        parts[(size_t)me].job = (int)jobs.size();
        jobs.push_back(me);
        return me;
    }
    if (!top.Split(parts[(size_t)me].node, start, count, depth, mid)) return me;
    int left = Plan(top, parts, jobs, start, mid - start, depth + 1);
    int right = Plan(top, parts, jobs, mid, start + count - mid, depth + 1);
    parts[(size_t)me].left = left;
    parts[(size_t)me].right = right;
    return me;
}

int Emit(std::vector<BuildNode>& out, const std::vector<Part>& parts, std::vector<std::vector<BuildNode>>& built, int part)
{
    const Part& p = parts[(size_t)part];
    int me = (int)out.size();
    if (p.job >= 0)
    {
        for (BuildNode n : built[(size_t)p.job])
        {
            if (n.left >= 0) { n.left += me; n.right += me; }
            out.push_back(n);
        }
        return me;
    }
    out.push_back(p.node);
    if (p.left < 0) return me;
    int left = Emit(out, parts, built, p.left);
    int right = Emit(out, parts, built, p.right);
    out[(size_t)me].left = left;
    out[(size_t)me].right = right;
    return me;
}

} // namespace

std::vector<BuildNode> BuildTree(std::vector<Item>& items)
{
    int count = (int)items.size();
    int cores = (int)std::thread::hardware_concurrency() - 1;
    Builder top(items.data());
    if (count < ParallelItems || cores < 2)
    {
        top.nodes.reserve(items.size());
        top.Build(0, count, 0);
        return std::move(top.nodes);
    }

    std::vector<Part> parts;
    std::vector<int> jobs;
    Plan(top, parts, jobs, 0, count, 0);
    std::vector<std::vector<BuildNode>> built(jobs.size());
    std::atomic<size_t> next { 0 };
    std::atomic<bool> failed { false };
    auto work = [&]
    {
        try
        {
            for (size_t j; (j = next.fetch_add(1)) < jobs.size() && !failed;)
            {
                const Part& p = parts[(size_t)jobs[j]];
                Builder builder(items.data());
                builder.nodes.reserve((size_t)p.count);
                builder.Build(p.start, p.count, p.depth);
                built[j] = std::move(builder.nodes);
            }
        }
        catch (const std::exception&) { failed = true; }    // out of memory: told to the caller below
    };
    std::vector<std::thread> threads;
    threads.reserve((size_t)cores);
    // A system out of threads builds on those it gave, this one at least.
    try { for (int i = 1; i < std::min(cores, (int)jobs.size()); i++) threads.emplace_back(work); }
    catch (const std::system_error&) {}
    work();
    for (std::thread& t : threads) t.join();
    if (failed) throw std::bad_alloc();
    std::vector<BuildNode> nodes;
    nodes.reserve(items.size());
    Emit(nodes, parts, built, 0);
    return nodes;
}

} // namespace meshlab
