// A heuristic pack of an atlas without a resolution limit must never place two charts on
// one another. Equal squares leave a random search almost no free position: past the
// first chart only the column or row just outside the used area fits, so the search's
// attempts often all miss, and the chart used to land at the origin over the first one.
#include <cstdint>
#include <cstdlib>
#include <iostream>
#include <vector>

extern "C" void xatlasCreate();
extern "C" void xatlasDestroy();
extern "C" int xatlasAddUvMesh(const float*, uint32_t, const uint32_t*, uint32_t, const uint32_t*, uint32_t);
extern "C" void xatlasComputeCharts();
extern "C" void xatlasPackCharts(int, uint32_t, float, uint32_t, int, int, int, int, int);
extern "C" uint32_t xatlasGetChartCount();
extern "C" uint32_t xatlasGetAtlasWidth();
extern "C" uint32_t xatlasGetAtlasHeight();
extern "C" int xatlasGetOutputVertexCount(int);
extern "C" int xatlasGetOutputVertexData(int, uint32_t*, float*, uint32_t*, int);

static void check(bool value, const char* message)
{
    if (!value) { std::cerr << message << '\n'; std::exit(1); }
}

struct Box { float minX = 1e30f, minY = 1e30f, maxX = -1e30f, maxY = -1e30f; };

static void equalSquares(int squares, uint32_t resolution, int rotate)
{
    std::vector<float> uv;
    std::vector<uint32_t> indices, materials;
    for (int s = 0; s < squares; ++s) {
        const float o = float(s) * 2.0f; // apart in the input; every square is its own chart
        const uint32_t b = uint32_t(s) * 4;
        const float quad[] = {o, 0, o + 1, 0, o + 1, 1, o, 1};
        uv.insert(uv.end(), quad, quad + 8);
        const uint32_t tri[] = {b, b + 1, b + 2, b, b + 2, b + 3};
        indices.insert(indices.end(), tri, tri + 6);
        materials.push_back(uint32_t(s));
        materials.push_back(uint32_t(s));
    }
    xatlasCreate();
    check(xatlasAddUvMesh(uv.data(), uint32_t(uv.size() / 2), indices.data(), uint32_t(indices.size()),
        materials.data(), uint32_t(materials.size())) == 0, "squares: add mesh");
    xatlasComputeCharts();
    // No texel density and no brute force: xatlas sizes the charts for the resolution and
    // searches positions at random in an atlas that grows as it needs.
    xatlasPackCharts(0, 2, 0, resolution, 0, 0, 0, rotate, 0);
    check(xatlasGetChartCount() == uint32_t(squares), "squares: every square must become a chart");
    const int count = xatlasGetOutputVertexCount(0);
    std::vector<uint32_t> refs(count), charts(count);
    std::vector<float> out(count * 2);
    check(xatlasGetOutputVertexData(0, refs.data(), out.data(), charts.data(), count) == count, "squares: output");
    std::vector<Box> boxes(squares);
    for (int i = 0; i < count; ++i) {
        check(charts[i] < uint32_t(squares), "squares: vertex must be packed");
        Box& b = boxes[charts[i]];
        b.minX = std::min(b.minX, out[i * 2]); b.maxX = std::max(b.maxX, out[i * 2]);
        b.minY = std::min(b.minY, out[i * 2 + 1]); b.maxY = std::max(b.maxY, out[i * 2 + 1]);
    }
    const float w = float(xatlasGetAtlasWidth()), h = float(xatlasGetAtlasHeight());
    for (int a = 0; a < squares; ++a)
        for (int c = a + 1; c < squares; ++c) {
            // In pixels, less than one pixel of overlap is rounding at a shared padding edge.
            const float ox = (std::min(boxes[a].maxX, boxes[c].maxX) - std::max(boxes[a].minX, boxes[c].minX)) * w;
            const float oy = (std::min(boxes[a].maxY, boxes[c].maxY) - std::max(boxes[a].minY, boxes[c].minY)) * h;
            if (ox > 1.0f && oy > 1.0f) {
                std::cerr << "squares " << squares << " at " << resolution << " px, rotate " << rotate
                          << ": charts " << a << " and " << c << " overlap by " << ox << "x" << oy << " px\n";
                std::exit(1);
            }
        }
    xatlasDestroy();
}

int main()
{
    for (int rotate = 0; rotate <= 1; ++rotate)
        for (uint32_t resolution : {2048u, 8192u, 16384u})
            for (int squares : {2, 4, 9})
                equalSquares(squares, resolution, rotate);
    std::cout << "pack overlap: ok\n";
    return 0;
}
