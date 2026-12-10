#include <cstdint>
#include <cstdlib>
#include <iostream>

extern "C" int meshoptFilterFaces(const float*, uint32_t, const uint32_t*, uint32_t, uint32_t*);
extern "C" int meshoptPositionRemap(const float*, uint32_t, uint32_t*);

static void check(bool value, const char* message)
{
    if (!value) { std::cerr << message << '\n'; std::exit(1); }
}

int main()
{
    const float square[] = {0,0,0, 1,0,0, 1,1,0, 0,1,0};
    // A face, its repeat turned, its reverse, a degenerate one, another face.
    const uint32_t faces[] = {0,1,2, 1,2,0, 0,2,1, 0,0,3, 0,2,3};
    uint32_t out[15];
    int kept = meshoptFilterFaces(square, 4, faces, 15, out);
    check(kept == 9, "filter: the repeat and the degenerate face go, the reverse stays");
    const uint32_t expected[] = {0,1,2, 0,2,1, 0,2,3};
    for (int i = 0; i < 9; ++i) check(out[i] == expected[i], "filter: the faces kept, in their order");
    const uint32_t outOfRange[] = {0,1,4};
    check(meshoptFilterFaces(square, 4, outOfRange, 3, out) == -1, "filter: an index out of range is refused");
    check(meshoptFilterFaces(square, 4, faces, 14, out) == -1, "filter: a count not a multiple of 3 is refused");
    std::cout << "Filter faces: degenerate and repeated faces go, a reversed face stays\n";

    // Vertices 3 and 4 repeat 0 and 2; -0 meets +0.
    const float points[] = {0,0,0, 1,0,0, 1,1,0, -0.0f,0,0, 1,1,0};
    uint32_t first[5];
    check(meshoptPositionRemap(points, 5, first) == 0, "remap: done");
    const uint32_t firstExpected[] = {0,1,2,0,2};
    for (int i = 0; i < 5; ++i) check(first[i] == firstExpected[i], "remap: each vertex points at the first at its position");
    check(meshoptPositionRemap(nullptr, 5, first) == -1, "remap: a null pointer is refused");
    std::cout << "Position remap: repeated positions point at the first\n";
}
