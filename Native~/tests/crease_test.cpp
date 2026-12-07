#include <algorithm>
#include <cstdint>
#include <cstdlib>
#include <iostream>
#include <vector>

extern "C" int meshoptConstraintVersion();
extern "C" int meshoptSimplifyConstrained(const unsigned char*, uint32_t, uint32_t,
    const uint32_t*, uint32_t, const float*, uint32_t, const float*, uint32_t,
    const unsigned char*, uint32_t, float, float, uint32_t, uint32_t*, uint32_t*, float*);
extern "C" int meshoptSimplifyConstrainedUpdate(float*, uint32_t, uint32_t*, uint32_t,
    float*, const float*, uint32_t, const unsigned char*, float, float, uint32_t, uint32_t*, float*);

static void check(bool condition, const char* message) {
    if (!condition) { std::cerr << message << '\n'; std::exit(1); }
}

int main() {
    check(meshoptConstraintVersion() == 3, "constraint ABI");
    // Two perpendicular grids with independent render wedges on their crease.
    const uint32_t n = 8, panel = (n + 1) * (n + 1), count = panel * 2;
    std::vector<float> positions;
    std::vector<uint32_t> triangles;
    std::vector<unsigned char> locks(count);
    for (uint32_t side = 0; side < 2; ++side) {
        for (uint32_t y = 0; y <= n; ++y)
            for (uint32_t x = 0; x <= n; ++x) {
                positions.insert(positions.end(), {side ? 0.f : float(x) / n, float(y) / n, side ? float(x) / n : 0.f});
                if (x == 0) locks[side * panel + y * (n + 1)] = y == 0 || y == n ? 1 : 2;
            }
        for (uint32_t y = 0; y < n; ++y)
            for (uint32_t x = 0; x < n; ++x) {
                uint32_t a = side * panel + y * (n + 1) + x, b = a + 1, c = a + n + 1, d = c + 1;
                if (side) triangles.insert(triangles.end(), {a, c, b, b, c, d});
                else triangles.insert(triangles.end(), {a, b, c, b, d, c});
            }
    }
    std::vector<uint32_t> output(triangles.size());
    uint32_t outputCount = 0;
    float error = 0;
    auto runWith = [&](const std::vector<unsigned char>& flags, uint32_t options) {
        return meshoptSimplifyConstrained(reinterpret_cast<const unsigned char*>(positions.data()), count, 12,
            triangles.data(), uint32_t(triangles.size()), nullptr, 0, nullptr, 0,
            flags.data(), uint32_t(flags.size()), .02f, 1.f, options, output.data(), &outputCount, &error);
    };
    auto run = [&](const std::vector<unsigned char>& flags) { return runWith(flags, 32); };
    check(run(locks) == 0, "zero-attribute protected seam");
    check(outputCount > 0 && outputCount < triangles.size(), "protected seam reduces triangles");
    for (uint32_t side = 0; side < 2; ++side)
        for (uint32_t y : {0u, n})
            check(std::find(output.begin(), output.begin() + outputCount, side * panel + y * (n + 1)) != output.begin() + outputCount,
                "both shading-side endpoints survive zero attribute costs");
    for (auto& flag : locks) if (flag) flag = 1;
    check(run(locks) == 0, "locked crease retry");
    for (uint32_t side = 0; side < 2; ++side)
        for (uint32_t y = 0; y < n; ++y) {
            uint32_t a = side * panel + y * (n + 1), b = a + n + 1;
            if (!side) std::swap(a, b);
            bool edge = false;
            for (uint32_t t = 0; t < outputCount; t += 3)
                for (uint32_t k = 0; k < 3; ++k)
                    edge |= output[t + k] == a && output[t + (k + 1) % 3] == b;
            check(edge, "every locked oriented crease segment survives");
        }
    // Version 2: Regularize (16) and RegularizeLight (64) pass, an option the bridge does not know is refused.
    check(runWith(locks, 32 | 4 | 64) == 0 && outputCount > 0, "light regularization accepted");
    check(runWith(locks, 32 | 4 | 16) == 0 && outputCount > 0, "regularization accepted");
    // Version 3: PreserveFolds (128) and ErrorClamped (256) pass; 512 is unknown.
    check(runWith(locks, 32 | 4 | 128 | 256) == 0 && outputCount > 0, "folds and clamped error accepted");
    check(runWith(locks, 32 | 512) == 7, "unknown option rejected");
    {
        // The update call: the kept vertices may move, a locked one stays put.
        std::vector<float> moved = positions;
        std::vector<uint32_t> indices = triangles;
        uint32_t updatedCount = 0; float updatedError = 0;
        check(meshoptSimplifyConstrainedUpdate(moved.data(), count, indices.data(), uint32_t(indices.size()),
            nullptr, nullptr, 0, locks.data(), 0.f, 1.f, 32 | 4 | 128, &updatedCount, &updatedError) == 0, "update accepted");
        check(updatedCount > 0 && updatedCount < triangles.size(), "update reduces");
        for (uint32_t i = 0; i < count; ++i)
            if (locks[i] == 1)
                for (uint32_t k = 0; k < 3; ++k) check(moved[i * 3 + k] == positions[i * 3 + k], "locked vertex stays put");
        check(meshoptSimplifyConstrainedUpdate(moved.data(), count, indices.data(), uint32_t(indices.size()),
            nullptr, nullptr, 0, locks.data(), 0.f, 1.f, 512, &updatedCount, &updatedError) == 7, "update: unknown option rejected");
    }
    auto invalid = locks; invalid.pop_back();
    check(run(invalid) == 5, "lock count rejected before native read");
    invalid = locks; invalid[0] = 4;
    check(run(invalid) == 5, "unknown vertex flag rejected");
    auto saved = triangles[0]; triangles[0] = count;
    check(run(locks) == 6, "invalid index rejected before native read"); triangles[0] = saved;
    std::cout << "native crease constraints: zero attributes, oriented seams, options, lock validation passed\n";
}
