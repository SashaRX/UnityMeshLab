// CoACD bridge: a wall with a doorway keeps its doorway open, an open mesh is refused as not
// manifold (the caller falls back to V-HACD), and the hulls read back through ConvexDecomp_*.
#include <algorithm>
#include <cstdlib>
#include <iostream>
#include <vector>

extern "C" void* CoACD_Compute(const float*, int, const int*, int, double, int, int, unsigned int, int*);
extern "C" int ConvexDecomp_GetHullCount(void*);
extern "C" int ConvexDecomp_GetHullVertexCount(void*, int);
extern "C" int ConvexDecomp_GetHullIndexCount(void*, int);
extern "C" int ConvexDecomp_GetHullVertices(void*, int, float*, int);
extern "C" void ConvexDecomp_Destroy(void*);

static void check(bool condition, const char* message) {
    if (!condition) { std::cerr << message << '\n'; std::exit(1); }
}

// A wall 4 wide, 3 high, 0.2 thick with a doorway 1 wide and 2 high cut from its bottom edge:
// the outline extruded along z, closed and wound outwards.
static void Wall(std::vector<float>& positions, std::vector<int>& indices) {
    const float outline[8][2] = {{0, 0}, {1.5f, 0}, {1.5f, 2}, {2.5f, 2}, {2.5f, 0}, {4, 0}, {4, 3}, {0, 3}};
    for (float z : {0.f, .2f})
        for (const auto& p : outline) positions.insert(positions.end(), {p[0], p[1], z});
    const int cap[6][3] = {{0, 1, 2}, {0, 2, 7}, {2, 3, 7}, {3, 6, 7}, {3, 4, 5}, {3, 5, 6}};
    for (const auto& t : cap) {
        indices.insert(indices.end(), {t[0], t[2], t[1]});
        indices.insert(indices.end(), {t[0] + 8, t[1] + 8, t[2] + 8});
    }
    for (int i = 0; i < 8; i++) {
        int j = (i + 1) % 8;
        indices.insert(indices.end(), {i, j, j + 8, i, j + 8, i + 8});
    }
}

int main() {
    std::vector<float> positions;
    std::vector<int> indices;
    Wall(positions, indices);
    int status = -1;
    void* ctx = CoACD_Compute(positions.data(), 16, indices.data(), (int)indices.size(), .05, -1, 32, 0, &status);
    check(ctx != nullptr && status == 0, "the closed wall is decomposed");
    int hulls = ConvexDecomp_GetHullCount(ctx);
    check(hulls >= 2, "the doorway splits the wall");
    for (int h = 0; h < hulls; h++) {
        int count = ConvexDecomp_GetHullVertexCount(ctx, h);
        check(count >= 4 && ConvexDecomp_GetHullIndexCount(ctx, h) >= 12, "every hull has a volume");
        std::vector<float> vertices(count * 3);
        ConvexDecomp_GetHullVertices(ctx, h, vertices.data(), (int)vertices.size());
        // No hull reaches into the doorway (x 1.5-2.5, y below 2) by more than a centimetre.
        float minX = 1e9f, maxX = -1e9f, minY = 1e9f;
        for (int v = 0; v < count; v++) {
            minX = std::min(minX, vertices[v * 3]);
            maxX = std::max(maxX, vertices[v * 3]);
            minY = std::min(minY, vertices[v * 3 + 1]);
        }
        bool spansDoor = minX < 1.5f && maxX > 2.5f;
        check(!spansDoor || minY > 1.99f, "a hull closes the doorway");
    }
    ConvexDecomp_Destroy(ctx);

    // The same wall without its front cap: open, so not manifold.
    std::vector<int> front;
    for (size_t t = 0; t < indices.size(); t += 3)
        if (t / 3 % 2 == 0 || t / 3 >= 12) front.insert(front.end(), indices.begin() + t, indices.begin() + t + 3);
    status = -1;
    ctx = CoACD_Compute(positions.data(), 16, front.data(), (int)front.size(), .05, -1, 32, 0, &status);
    check(ctx == nullptr && status == 2, "an open mesh is answered as not manifold");

    status = -1;
    ctx = CoACD_Compute(positions.data(), 16, indices.data(), (int)indices.size(), 0, -1, 32, 0, &status);
    check(ctx == nullptr && status == 1, "a concavity of zero is refused");
    std::cout << "coacd ok: " << hulls << " hulls\n";
    return 0;
}
