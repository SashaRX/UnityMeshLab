// A pack must end. An atlas past the size limit fails instead of growing on, and a long pack
// ends within a second of xatlasRequestStop, called from another thread as the editor does. The
// request is the pack's alone: an unwrap of the remesher, in the same library, works through it.
#include <atomic>
#include <chrono>
#include <cstdint>
#include <cstdlib>
#include <iostream>
#include <thread>
#include <vector>

extern "C" void xatlasCreate();
extern "C" void xatlasDestroy();
extern "C" int xatlasAddUvMesh(const float*, uint32_t, const uint32_t*, uint32_t, const uint32_t*, uint32_t);
extern "C" void xatlasComputeCharts();
extern "C" void xatlasPackCharts(int, uint32_t, float, uint32_t, int, int, int, int, int);
extern "C" int xatlasGetMeshCount();
extern "C" uint32_t xatlasGetAtlasWidth();
extern "C" uint32_t xatlasGetAtlasHeight();
extern "C" void xatlasRequestStop();
extern "C" int xatlasPackStatus();
extern "C" int meshLabUnwrap(const float*, uint32_t, const uint32_t*, uint32_t, float, float,
    const float*, uint32_t, void**, uint32_t*, uint32_t*, uint32_t*);
extern "C" void meshLabRemeshDestroy(void*);

using Clock = std::chrono::steady_clock;

static void check(bool value, const char* message)
{
    if (!value) { std::cerr << message << '\n'; std::exit(1); }
}

static double seconds(Clock::time_point start)
{
    return std::chrono::duration<double>(Clock::now() - start).count();
}

// Rectangles apart in UV space, each its own chart. At one texel per unit a UV mesh's chart
// keeps its size in pixels.
struct Rects
{
    std::vector<float> uv;
    std::vector<uint32_t> indices, materials;
    float offset = 0;
    void add(float width, float height)
    {
        const uint32_t b = uint32_t(uv.size() / 2);
        const float quad[] = {offset, 0, offset + width, 0, offset + width, height, offset, height};
        uv.insert(uv.end(), quad, quad + 8);
        const uint32_t tri[] = {b, b + 1, b + 2, b, b + 2, b + 3};
        indices.insert(indices.end(), tri, tri + 6);
        const uint32_t chart = uint32_t(materials.size() / 2);
        materials.push_back(chart);
        materials.push_back(chart);
        offset += width + 10;
    }
    void load() const
    {
        xatlasCreate();
        check(xatlasAddUvMesh(uv.data(), uint32_t(uv.size() / 2), indices.data(), uint32_t(indices.size()),
            materials.data(), uint32_t(materials.size())) == 0, "add mesh");
        xatlasComputeCharts();
    }
};

static void atlasPastTheLimitFails()
{
    // Two strips across each other need over 70000 x 70000 pixels, past the 2^32 limit.
    Rects rects;
    rects.add(70000, 40);
    rects.add(40, 70000);
    rects.load();
    xatlasPackCharts(0, 0, 1.0f, 0, 0, 0, 0, 0, 0);
    check(xatlasPackStatus() == 2, "atlas past the limit: the pack must report it");
    check(xatlasGetMeshCount() == 0, "atlas past the limit: the pack must have no output");
    xatlasDestroy();
    std::cout << "atlas past the limit: refused\n";
}

static int unwrapCube()
{
    const float p[] = {0,0,0, 1,0,0, 1,1,0, 0,1,0, 0,0,1, 1,0,1, 1,1,1, 0,1,1};
    const uint32_t ix[] = {0,2,1, 0,3,2, 4,5,6, 4,6,7, 0,1,5, 0,5,4, 1,2,6, 1,6,5, 2,3,7, 2,7,6, 3,0,4, 3,4,7};
    void* handle = nullptr;
    uint32_t vertices = 0, indices = 0;
    const int code = meshLabUnwrap(p, 8, ix, 36, 1, 0, nullptr, 0, &handle, &vertices, &indices, nullptr);
    meshLabRemeshDestroy(handle);
    return code;
}

static void stopEndsALongPack()
{
    // Brute force over thousands of charts takes far longer than the stop may.
    Rects rects;
    for (int i = 0; i < 12000; ++i)
        rects.add(float(3 + i % 17), float(3 + i % 13));
    rects.load();
    std::atomic<bool> done{false};
    const auto start = Clock::now();
    std::thread pack([&] {
        xatlasPackCharts(0, 1, 1.0f, 0, 0, 0, 1, 1, 0);
        done = true;
    });
    std::this_thread::sleep_for(std::chrono::milliseconds(300));
    check(!done, "stop: the pack must still run when the stop is requested");
    const auto stop = Clock::now();
    xatlasRequestStop();
    pack.join();
    const double toStop = seconds(stop);
    check(xatlasPackStatus() == 1, "stop: the pack must report it stopped");
    check(xatlasGetMeshCount() == 0, "stop: a stopped pack must have no output");
    check(toStop < 1.0, "stop: the pack must end within a second of the request");
    check(unwrapCube() == 0, "stop: an unwrap must work while the request stands");
    xatlasDestroy();
    check(unwrapCube() == 0, "stop: an unwrap must work after the stopped session");

    // The next session starts without the request.
    Rects small;
    small.add(10, 10);
    small.load();
    xatlasPackCharts(0, 1, 1.0f, 0, 0, 0, 0, 0, 0);
    check(xatlasPackStatus() == 0 && xatlasGetMeshCount() == 1, "stop: a new session must pack again");
    xatlasDestroy();
    std::cout << "stop: ended " << toStop << " s after the request, " << seconds(start) << " s in all\n";
}

int main()
{
    atlasPastTheLimitFails();
    stopEndsALongPack();
    std::cout << "pack stop: ok\n";
    return 0;
}
