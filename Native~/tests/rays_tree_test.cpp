// rays_tree_test.cpp — meshlab-rays' tree against a walk over every triangle in double, on scenes made to be awkward: boxes
// and slivers at every angle, triangles piled in one place, a mesh of one triangle, corners that are no number. And the
// promises no comparison shows: no ray slips through an edge two triangles share, the same answers from any thread.
#include <algorithm>
#include <cfloat>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <random>
#include <thread>
#include <vector>

struct V3 { float x, y, z; };
struct Ray { V3 origin, direction; float maxDistance; };
struct Hit { int triangle; float distance, u, v; };
struct Near { int triangle; float distSq; V3 point; };

extern "C" {
void* meshLabRaysCreate(const V3*, int, const int*, int);
void meshLabRaysDestroy(void*);
int meshLabRaysOccluded1(const void*, const Ray*);
int meshLabRaysOccluded(const void*, const Ray*, int, uint8_t*);
int meshLabRaysIntersect(const void*, const Ray*, int, Hit*);
int meshLabRaysNearest(const void*, const V3*, const float*, int, Near*);
int meshLabRaysIntersect1(const void*, const Ray*, Hit*);
int meshLabRaysNearest1(const void*, const V3*, float, Near*);
int meshLabRaysIntersectAllowed1(const void*, const Ray*, float, const uint8_t*, int, Hit*);
int meshLabRaysNearestAllowed1(const void*, const V3*, float, const uint8_t*, int, Near*);
int meshLabRaysIntersectFacing1(const void*, const Ray*, float, const V3*, int, const uint8_t*, int, const V3*, Hit*);
}

static int failures = 0;
static void Check(bool ok, const char* scene, const char* what)
{
    if (ok) return;
    std::printf("FAIL: %s: %s\n", scene, what);
    failures++;
}

struct D3 { double x, y, z; };
static D3 D(V3 a) { return { a.x, a.y, a.z }; }
static D3 operator-(D3 a, D3 b) { return { a.x - b.x, a.y - b.y, a.z - b.z }; }
static D3 operator+(D3 a, D3 b) { return { a.x + b.x, a.y + b.y, a.z + b.z }; }
static D3 operator*(D3 a, double s) { return { a.x * s, a.y * s, a.z * s }; }
static double Dot(D3 a, D3 b) { return a.x * b.x + a.y * b.y + a.z * b.z; }
static D3 Cross(D3 a, D3 b) { return { a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x }; }
static float Length(V3 a) { return std::sqrt(a.x * a.x + a.y * a.y + a.z * a.z); }

struct Mesh
{
    const char* name;
    std::vector<V3> v;
    std::vector<int> t;
    int Triangles() const { return (int)t.size() / 3; }
    V3 Corner(int f, int k) const { return v[(size_t)t[(size_t)f * 3 + (size_t)k]]; }
};

// The distance along the ray to a triangle, or -1; `edge` is how far inside the triangle the hit lies, as a weight.
static double Cast(const Mesh& m, int f, const Ray& r, double& edge)
{
    D3 a = D(m.Corner(f, 0)), e1 = D(m.Corner(f, 1)) - a, e2 = D(m.Corner(f, 2)) - a, d = D(r.direction);
    D3 p = Cross(d, e2);
    double det = Dot(e1, p);
    if (det == 0) return -1;
    D3 s = D(r.origin) - a, q = Cross(s, e1);
    double u = Dot(s, p) / det, v = Dot(d, q) / det;
    edge = std::min(std::min(u, v), 1 - u - v);
    return Dot(e2, q) / det;
}

static double PointSegmentSq(D3 p, D3 a, D3 b)
{
    D3 ab = b - a;
    double l = Dot(ab, ab), t = l > 0 ? std::min(1.0, std::max(0.0, Dot(p - a, ab) / l)) : 0;
    D3 d = a + ab * t - p;
    return Dot(d, d);
}

static double PointTriangleSq(const Mesh& m, int f, V3 at)
{
    D3 p = D(at), a = D(m.Corner(f, 0)), b = D(m.Corner(f, 1)), c = D(m.Corner(f, 2)), n = Cross(b - a, c - a);
    double nn = Dot(n, n), best = std::min(PointSegmentSq(p, a, b), std::min(PointSegmentSq(p, b, c), PointSegmentSq(p, c, a)));
    if (nn > 0 && Dot(Cross(b - a, p - a), n) >= 0 && Dot(Cross(c - b, p - b), n) >= 0 && Dot(Cross(a - c, p - c), n) >= 0)
    {
        double h = Dot(p - a, n);
        best = std::min(best, h * h / nn);
    }
    return best;
}

static std::mt19937 rnd(17);
static float R() { return (float)rnd() / 4294967296.0f; }
static V3 Direction()
{
    for (;;)
    {
        V3 d { R() * 2 - 1, R() * 2 - 1, R() * 2 - 1 };
        float l = Length(d);
        if (l > .1f && l <= 1) return { d.x / l, d.y / l, d.z / l };
    }
}

static void Box(Mesh& m, V3 o, V3 s)
{
    int first = (int)m.v.size();
    for (int i = 0; i < 8; i++) m.v.push_back({ o.x + (i & 1 ? s.x : 0), o.y + (i & 2 ? s.y : 0), o.z + (i & 4 ? s.z : 0) });
    for (int k : { 0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6, 0, 1, 5, 0, 5, 4, 2, 6, 7, 2, 7, 3, 0, 4, 6, 0, 6, 2, 1, 3, 7, 1, 7, 5 }) m.t.push_back(first + k);
}

static void Triangle(Mesh& m, V3 a, V3 b, V3 c)
{
    int first = (int)m.v.size();
    m.v.insert(m.v.end(), { a, b, c });
    m.t.insert(m.t.end(), { first, first + 1, first + 2 });
}

static Mesh Scattered()
{
    Mesh m { "scattered", {}, {} };
    for (int i = 0; i < 60; i++) Box(m, { R() * 20, R() * 3, R() * 20 }, { .1f + R() * 3, .1f + R() * 3, .1f + R() * 3 });
    for (int i = 0; i < 300; i++)
    {
        V3 o { R() * 20, R() * 3, R() * 20 };
        float s = i % 3 == 0 ? .02f : 1;    // a third of them slivers
        Triangle(m, o, { o.x + R() * 2 - 1, o.y + R() * 2 - 1, o.z + R() * 2 - 1 }, { o.x + (R() * 2 - 1) * s, o.y + (R() * 2 - 1) * s, o.z + (R() * 2 - 1) * s });
    }
    return m;
}

// Many triangles in one place: no plane parts them, and at a tie the lowest number answers.
static Mesh Piled()
{
    Mesh m { "piled", {}, {} };
    for (int i = 0; i < 100; i++) Triangle(m, { 8, 1, 8 }, { 12, 1, 8 }, { 8, 1, 12 });
    for (int i = 0; i < 40; i++) Triangle(m, { 5, 1, 5 }, { 5, 1, 5 }, { 5, 1, 5 });   // no area at all
    for (int i = 0; i < 40; i++) Triangle(m, { 2, 1, 2 }, { 4, 1, 2 }, { 3, 1, 2 });   // a line
    return m;
}

// Each triangle a quarter further out than the last: a plane parts only the few outermost, so the tree grows deep.
static Mesh Spread()
{
    Mesh m { "spread", {}, {} };
    float at = 1e-6f;
    for (int i = 0; i < 230; i++, at *= 1.25f) Triangle(m, { at, 0, 0 }, { at, 1, 0 }, { at, 0, 1 });
    return m;
}

static Mesh One()
{
    Mesh m { "one triangle", {}, {} };
    Triangle(m, { 8, 0, 8 }, { 14, 2, 8 }, { 8, 1, 15 });
    return m;
}

static void Compare(const Mesh& m)
{
    void* s = meshLabRaysCreate(m.v.data(), (int)m.v.size(), m.t.data(), m.Triangles());
    Check(s != nullptr, m.name, "scene");
    if (!s) return;
    std::vector<uint8_t> allowed((size_t)m.Triangles());
    std::vector<V3> normals((size_t)m.Triangles());
    for (int f = 0; f < m.Triangles(); f++)
    {
        allowed[(size_t)f] = R() < .5f;
        D3 a = D(m.Corner(f, 0)), n = Cross(D(m.Corner(f, 1)) - a, D(m.Corner(f, 2)) - a);
        normals[(size_t)f] = { (float)n.x, (float)n.y, (float)n.z };
    }
    int wrongHit = 0, wrongAllowed = 0, wrongFacing = 0, wrongOccluded = 0, wrongNear = 0, wrongNearAllowed = 0, hits = 0;
    const int Rays = 4000, Points = 1500;
    for (int i = 0; i < Rays; i++)
    {
        Ray r { { R() * 22 - 1, R() * 5 - 1, R() * 22 - 1 }, Direction(), i % 2 ? 4.0f : 40.0f };
        float from = i % 3 ? 0 : R() * 2;
        // The least distance over all triangles, over the allowed, over those facing; a ray too near an edge, or a hit at the
        // ray's end, has no sure answer.
        double all = 1e30, some = 1e30, facing = 1e30;
        bool sure = true;
        for (int f = 0; f < m.Triangles(); f++)
        {
            double edge = -1, t = Cast(m, f, r, edge);
            if (std::fabs(edge) < 1e-4 || std::fabs(t) < 1e-4 || std::fabs(t - from) < 1e-4 || std::fabs(t - r.maxDistance) < 1e-4) { if (t > -1e-3) sure = false; continue; }
            if (edge < 0 || t < 0 || t >= r.maxDistance) continue;
            all = std::min(all, t);
            if (t > from && allowed[(size_t)f]) some = std::min(some, t);
            if (t > from && !(Dot(D(normals[(size_t)f]), D(r.direction)) > 0)) facing = std::min(facing, t);
        }
        if (!sure) continue;
        auto right = [&](const Hit& h, double t)
        {
            if (t > 1e29) return h.triangle < 0;
            if (h.triangle < 0 || std::fabs(h.distance - t) > 1e-4 * std::max(1.0, t)) return false;
            D3 a = D(m.Corner(h.triangle, 0)), b = D(m.Corner(h.triangle, 1)), c = D(m.Corner(h.triangle, 2));
            D3 off = a * (1.0 - h.u - h.v) + b * h.u + c * h.v - (D(r.origin) + D(r.direction) * h.distance);
            return Dot(off, off) < 1e-6;
        };
        if (all < 1e29) hits++;
        Hit h {};
        meshLabRaysIntersect1(s, &r, &h);
        if (!right(h, all)) wrongHit++;
        if (meshLabRaysOccluded1(s, &r) != (all < 1e29 ? 1 : 0)) wrongOccluded++;
        meshLabRaysIntersectAllowed1(s, &r, from, allowed.data(), m.Triangles(), &h);
        if (!right(h, some) || (h.triangle >= 0 && !allowed[(size_t)h.triangle])) wrongAllowed++;
        meshLabRaysIntersectFacing1(s, &r, from, normals.data(), m.Triangles(), nullptr, 0, &r.direction, &h);
        if (!right(h, facing)) wrongFacing++;
    }
    for (int i = 0; i < Points; i++)
    {
        V3 p { R() * 22 - 1, R() * 5 - 1, R() * 22 - 1 };
        float reach = i % 2 ? 1.5f : 0;
        double all = 1e30, some = 1e30;
        for (int f = 0; f < m.Triangles(); f++)
        {
            double d = PointTriangleSq(m, f, p);
            all = std::min(all, d);
            if (allowed[(size_t)f]) some = std::min(some, d);
        }
        auto right = [&](const Near& n, double d)
        {
            if (reach > 0 && std::fabs(d - reach * reach) < 1e-3) return true;
            if (d > 1e29 || (reach > 0 && d >= reach * reach)) return n.triangle < 0;
            return n.triangle >= 0 && std::fabs(std::sqrt(n.distSq) - std::sqrt(d)) <= 1e-3 * std::max(1.0, std::sqrt(d));
        };
        Near n {};
        meshLabRaysNearest1(s, &p, reach, &n);
        if (!right(n, all)) wrongNear++;
        meshLabRaysNearestAllowed1(s, &p, reach, allowed.data(), m.Triangles(), &n);
        if (!right(n, some) || (n.triangle >= 0 && !allowed[(size_t)n.triangle])) wrongNearAllowed++;
    }
    std::printf("%s: %d triangles, %d rays hit\n", m.name, m.Triangles(), hits);
    Check(wrongHit == 0, m.name, "closest hit");
    Check(wrongOccluded == 0, m.name, "occluded");
    Check(wrongAllowed == 0, m.name, "closest hit among the allowed");
    Check(wrongFacing == 0, m.name, "closest hit on those facing");
    Check(wrongNear == 0, m.name, "nearest point");
    Check(wrongNearAllowed == 0, m.name, "nearest point among the allowed");
    meshLabRaysDestroy(s);
}

// A closed ball seen from its middle: every ray, those aimed at an edge or a corner before all, must meet it.
static void NoLeaks()
{
    Mesh m { "ball", {}, {} };
    const int U = 96, V = 48;
    for (int j = 0; j <= V; j++)
        for (int i = 0; i < U; i++)
        {
            double a = 6.283185307179586 * i / U, b = 3.141592653589793 * j / V;
            bool pole = j == 0 || j == V;
            m.v.push_back({ pole ? 0 : (float)(3 * std::sin(b) * std::cos(a)), j == 0 ? 3.0f : j == V ? -3.0f : (float)(3 * std::cos(b)), pole ? 0 : (float)(3 * std::sin(b) * std::sin(a)) });
        }
    for (int j = 0; j < V; j++)
        for (int i = 0; i < U; i++)
        {
            int a = j * U + i, b = j * U + (i + 1) % U, c = a + U, d = b + U;
            m.t.insert(m.t.end(), { a, b, c, b, d, c });
        }
    void* s = meshLabRaysCreate(m.v.data(), (int)m.v.size(), m.t.data(), m.Triangles());
    int leaks = 0, back = 0;
    for (int i = 0; i < 200000; i++)
    {
        int f = (int)(R() * (float)m.Triangles()), k = (int)(R() * 3);
        V3 a = m.Corner(f, k), b = m.Corner(f, (k + 1) % 3), o { R() - .5f, R() - .5f, R() - .5f };
        float w = i % 5 == 0 ? 0 : R();
        V3 d { a.x + (b.x - a.x) * w - o.x, a.y + (b.y - a.y) * w - o.y, a.z + (b.z - a.z) * w - o.z };
        float l = Length(d);
        Ray r { o, { d.x / l, d.y / l, d.z / l }, 10 };
        Hit h {};
        if (!meshLabRaysOccluded1(s, &r)) leaks++;
        meshLabRaysIntersect1(s, &r, &h);
        if (h.triangle < 0 || std::fabs(h.distance - l) > 1e-3f) back++;
    }
    Check(leaks == 0, m.name, "a ray left through an edge");
    Check(back == 0, m.name, "a ray went through an edge to what is behind");
    meshLabRaysDestroy(s);
}

// A floor on whole numbers, rays straight down and aslant exactly through its corners and edges: 0 on both sides of an edge.
static void Grid()
{
    Mesh m { "floor", {}, {} };
    const int N = 20;
    for (int z = 0; z <= N; z++) for (int x = 0; x <= N; x++) m.v.push_back({ (float)x, 0, (float)z });
    for (int z = 0; z < N; z++)
        for (int x = 0; x < N; x++)
        {
            int a = z * (N + 1) + x;
            m.t.insert(m.t.end(), { a, a + N + 1, a + 1, a + 1, a + N + 1, a + N + 2 });
        }
    void* s = meshLabRaysCreate(m.v.data(), (int)m.v.size(), m.t.data(), m.Triangles());
    int leaks = 0;
    for (int z = 2; z <= 2 * N - 2; z++)
        for (int x = 2; x <= 2 * N - 2; x++)
            for (V3 d : { V3 { 0, -1, 0 }, V3 { .5f, -1, 0 }, V3 { .5f, -1, -.5f }, V3 { 0, -1, .5f } })
            {
                V3 at { x * .5f, 0, z * .5f };
                Ray r { { at.x - 2 * d.x, 2, at.z - 2 * d.z }, d, 4 };
                Hit h {};
                meshLabRaysIntersect1(s, &r, &h);
                if (!meshLabRaysOccluded1(s, &r) || h.triangle < 0 || h.distance != 2) leaks++;
            }
    Check(leaks == 0, m.name, "a ray fell through a corner or an edge");
    meshLabRaysDestroy(s);
}

// A mesh large enough to be built on the cores, asked from several threads at once.
static void Threads()
{
    Mesh m { "large", {}, {} };
    for (int i = 0; i < 4000; i++) Box(m, { R() * 100, R() * 3, R() * 100 }, { .1f + R(), .1f + R(), .1f + R() });
    const int N = 20000;
    std::vector<Ray> rays;
    std::vector<V3> points;
    for (int i = 0; i < N; i++)
    {
        rays.push_back({ { R() * 100, R() * 3, R() * 100 }, Direction(), 30 });
        points.push_back({ R() * 100, R() * 3, R() * 100 });
    }
    struct Answers { std::vector<uint8_t> blocked; std::vector<Hit> hits; std::vector<Near> near; };
    auto ask = [&](const void* s)
    {
        Answers a { std::vector<uint8_t>(N), std::vector<Hit>(N), std::vector<Near>(N) };
        meshLabRaysOccluded(s, rays.data(), N, a.blocked.data());
        meshLabRaysIntersect(s, rays.data(), N, a.hits.data());
        meshLabRaysNearest(s, points.data(), nullptr, N, a.near.data());
        return a;
    };
    auto same = [&](const Answers& a, const Answers& b)
    {
        for (size_t i = 0; i < N; i++)
            if (a.blocked[i] != b.blocked[i] || a.hits[i].triangle != b.hits[i].triangle || a.hits[i].distance != b.hits[i].distance
                || a.near[i].triangle != b.near[i].triangle || a.near[i].distSq != b.near[i].distSq) return false;
        return true;
    };
    void* first = meshLabRaysCreate(m.v.data(), (int)m.v.size(), m.t.data(), m.Triangles());
    void* second = meshLabRaysCreate(m.v.data(), (int)m.v.size(), m.t.data(), m.Triangles());
    Answers expected = ask(first), got[4];
    Check(same(expected, ask(second)), m.name, "two builds answer alike");
    std::vector<std::thread> threads;
    for (Answers& a : got) threads.emplace_back([&] { a = ask(first); });
    for (std::thread& t : threads) t.join();
    for (const Answers& a : got) Check(same(expected, a), m.name, "threads answer alike");
    meshLabRaysDestroy(first);
    meshLabRaysDestroy(second);
}

static void Odd()
{
    // Corners that are no number, or without end, take their triangle out and nothing else with it.
    Mesh m = One();
    Triangle(m, { NAN, 0, 0 }, { 1, 0, 0 }, { 0, 1, 0 });
    Triangle(m, { INFINITY, 0, 0 }, { 1, 0, 0 }, { 0, 1, 0 });
    void* s = meshLabRaysCreate(m.v.data(), (int)m.v.size(), m.t.data(), m.Triangles());
    Ray r { { 9, 5, 9 }, { 0, -1, 0 }, 10 };
    Hit h {};
    Check(meshLabRaysIntersect1(s, &r, &h) == 1 && h.triangle == 0, "odd", "the whole triangle answers beside broken ones");
    Ray broken { { NAN, 5, 9 }, { 0, -1, 0 }, 10 }, still { { 9, 5, 9 }, { 0, 0, 0 }, 10 };
    Check(meshLabRaysOccluded1(s, &broken) == 0, "odd", "a ray from no number hits nothing");
    Check(meshLabRaysOccluded1(s, &still) == 0, "odd", "a ray without a direction hits nothing");
    Ray endless { { 9, 5, 9 }, { 0, -1, 0 }, INFINITY };
    Check(meshLabRaysOccluded1(s, &endless) == 1, "odd", "a ray without an end");
    meshLabRaysDestroy(s);
    int only[] = { 3, 4, 5 };
    s = meshLabRaysCreate(m.v.data(), (int)m.v.size(), only, 1);
    V3 p { 0, 0, 0 };
    Near n {};
    Check(s && meshLabRaysOccluded1(s, &r) == 0 && meshLabRaysNearest1(s, &p, 0, &n) == 1 && n.triangle == -1, "odd", "nothing but a broken triangle: nothing there");
    meshLabRaysDestroy(s);

    // At a tie the lowest number answers.
    Mesh piled = Piled();
    s = meshLabRaysCreate(piled.v.data(), (int)piled.v.size(), piled.t.data(), piled.Triangles());
    Ray down { { 9, 5, 9 }, { 0, -1, 0 }, 10 };
    V3 above { 9, 2, 9 };
    Check(meshLabRaysIntersect1(s, &down, &h) == 1 && h.triangle == 0, "piled", "closest hit: the lowest of a hundred alike");
    Check(meshLabRaysNearest1(s, &above, 0, &n) == 1 && n.triangle == 0, "piled", "nearest point: the lowest of a hundred alike");
    // A hit at the ray's very end is none, one a hair before it is.
    Ray touching { { 9, 5, 9 }, { 0, -1, 0 }, 4 }, past { { 9, 5, 9 }, { 0, -1, 0 }, std::nextafterf(4, 5) };
    Check(meshLabRaysOccluded1(s, &touching) == 0 && meshLabRaysOccluded1(s, &past) == 1, "piled", "the ray's end");
    // A ray from the surface itself: a hit at 0, past which a least distance goes on.
    Ray on { { 9, 1, 9 }, { 0, -1, 0 }, 4 };
    Check(meshLabRaysIntersect1(s, &on, &h) == 1 && h.triangle == 0 && h.distance == 0, "piled", "a ray from the surface");
    Check(meshLabRaysIntersectAllowed1(s, &on, 0, nullptr, 0, &h) == 1 && h.triangle == -1, "piled", "a ray leaving the surface");
    meshLabRaysDestroy(s);
}

int main()
{
    Compare(Scattered());
    Compare(Piled());
    Compare(Spread());
    Compare(One());
    NoLeaks();
    Grid();
    Threads();
    Odd();
    std::printf(failures ? "%d failed\n" : "rays tree: all passed\n", failures);
    return failures ? 1 : 0;
}
