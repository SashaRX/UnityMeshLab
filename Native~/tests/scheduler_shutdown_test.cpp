// xatlasDestroy must return. An atlas runs its work on a pool of worker threads, and its
// destruction wakes and joins them. The wake used to be sent without the worker's lock, so a
// worker that had just found no wake and was about to sleep could miss it, and the join then
// waited forever. Small packs, each destroyed at once, hit that window about once in several
// thousand atlases (the uv-input test hung CI for hours that way): 30000 of them hung the old
// scheduler in 7 runs of 10. A hang here ends in ctest's timeout instead of passing.
#include <chrono>
#include <cstdint>
#include <cstdlib>
#include <iostream>

extern "C" void xatlasCreate();
extern "C" void xatlasDestroy();
extern "C" int xatlasAddUvMesh(const float*, uint32_t, const uint32_t*, uint32_t, const uint32_t*, uint32_t);
extern "C" void xatlasComputeCharts();
extern "C" void xatlasPackCharts(int, uint32_t, float, uint32_t, int, int, int, int, int);
extern "C" void xatlasPackChartsPreserveShape(int, uint32_t, float, uint32_t, int, int, int, int, int);
extern "C" uint32_t xatlasGetChartCount();

static void check(bool value, const char* message)
{
    if (!value) { std::cerr << message << '\n'; std::exit(1); }
}

static void pack(const float* uv, uint32_t vertexCount, const uint32_t* indices, uint32_t indexCount,
                 bool preserveShape, uint32_t expectedCharts)
{
    const uint32_t materials[] = {0, 0};
    xatlasCreate();
    check(xatlasAddUvMesh(uv, vertexCount, indices, indexCount, materials, indexCount / 3) == 0, "add mesh");
    xatlasComputeCharts();
    if (preserveShape)
        xatlasPackChartsPreserveShape(0, 2, 0, 128, 1, 1, 0, 1, 1);
    else
        xatlasPackCharts(0, 2, 0, 128, 1, 0, 1, 1, 0);
    check(xatlasGetChartCount() == expectedCharts, "chart count");
    xatlasDestroy();
}

int main()
{
    const float quad[] = {0, 0, 1e-4f, 0, 1e-4f, 1e-4f, 0, 1e-4f};
    const float skinny[] = {0, 0, 1, 0, 1, .0001f, 0, .0001f};
    const float collinear[] = {0, 0, 1, 1, 2, 2};
    const uint32_t quadIndices[] = {0, 1, 2, 0, 2, 3};
    const auto start = std::chrono::steady_clock::now();
    const int rounds = 10000;
    for (int i = 0; i < rounds; ++i) {
        pack(quad, 4, quadIndices, 6, false, 1);
        pack(collinear, 3, quadIndices, 3, false, 0);
        pack(skinny, 4, quadIndices, 6, true, 1);
    }
    const double seconds = std::chrono::duration<double>(std::chrono::steady_clock::now() - start).count();
    std::cout << "Scheduler shutdown: " << rounds * 3 << " atlases packed and destroyed in " << seconds << " s\n";
}
