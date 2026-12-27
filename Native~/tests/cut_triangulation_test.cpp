// The two parts CoACD gets from Native~/src/coacd: the triangulation of a cut (whole, counter-clockwise, Delaunay away from
// its edges, every edge kept) and the spread points.
#include "coacd/cut_triangulation.h"
#include "coacd/sobol.h"

#include <algorithm>
#include <cmath>
#include <cstdlib>
#include <iostream>
#include <limits>
#include <map>
#include <random>
#include <set>
#include <stdexcept>
#include <vector>

using Points = std::vector<std::array<double, 2>>;
using Edges = std::vector<std::pair<int, int>>;
using Triangles = std::vector<std::array<int, 3>>;

static void check(bool condition, const char* message) {
    if (!condition) { std::cerr << message << '\n'; std::exit(1); }
}

static double Turn(const Points& p, int a, int b, int c) {
    return (p[b][0] - p[a][0]) * (p[c][1] - p[a][1]) - (p[b][1] - p[a][1]) * (p[c][0] - p[a][0]);
}

static double Area(const Points& p, const Triangles& triangles) {
    double area = 0;
    for (const auto& t : triangles) area += Turn(p, t[0], t[1], t[2]) / 2;
    return area;
}

static double HullArea(Points p) {
    std::sort(p.begin(), p.end());
    std::vector<std::array<double, 2>> hull;
    for (int pass = 0; pass < 2; pass++) {
        const size_t start = hull.size();
        for (const auto& q : p) {
            while (hull.size() >= start + 2) {
                const auto &a = hull[hull.size() - 2], &b = hull.back();
                if ((b[0] - a[0]) * (q[1] - a[1]) - (b[1] - a[1]) * (q[0] - a[0]) > 0) break;
                hull.pop_back();
            }
            hull.push_back(q);
        }
        hull.pop_back();
        std::reverse(p.begin(), p.end());
    }
    double area = 0;
    for (size_t i = 0; i < hull.size(); i++) {
        const auto &a = hull[i], &b = hull[(i + 1) % hull.size()];
        area += (a[0] * b[1] - a[1] * b[0]) / 2;
    }
    return area;
}

static std::set<std::pair<int, int>> Sides(const Triangles& triangles) {
    std::set<std::pair<int, int>> sides;
    for (const auto& t : triangles)
        for (int k = 0; k < 3; k++)
            check(sides.insert({t[k], t[(k + 1) % 3]}).second, "two triangles share a side in one direction");
    return sides;
}

static bool Has(const std::set<std::pair<int, int>>& sides, int a, int b) {
    return sides.count({a, b}) || sides.count({b, a});
}

// A whole triangulation of the points' hull: turned one way, no gaps, no overlaps, every point used.
static std::set<std::pair<int, int>> CheckWhole(const Points& points, const Triangles& triangles) {
    std::set<int> used;
    for (const auto& t : triangles) {
        check(Turn(points, t[0], t[1], t[2]) > -1e-9, "a triangle is turned over");
        used.insert(t.begin(), t.end());
    }
    check(used.size() == points.size(), "a point is left out");
    check(std::fabs(Area(points, triangles) - HullArea(points)) < 1e-6, "the triangles do not fill the hull");
    return Sides(triangles);
}

// Away from the edges no triangle's circle holds the corner across a side.
static void CheckDelaunay(const Points& p, const Triangles& triangles, const Edges& edges) {
    std::set<std::pair<int, int>> kept;
    for (const auto& e : edges) kept.insert({std::min(e.first, e.second), std::max(e.first, e.second)});
    std::map<std::pair<int, int>, int> across;
    for (const auto& t : triangles)
        for (int k = 0; k < 3; k++) across[{t[k], t[(k + 1) % 3]}] = t[(k + 2) % 3];
    for (const auto& side : across) {
        const int a = side.first.first, b = side.first.second, c = side.second;
        const auto other = across.find({b, a});
        if (other == across.end() || kept.count({std::min(a, b), std::max(a, b)})) continue;
        const int d = other->second;
        long double m[3][3];
        const int corners[3] = {a, b, c};
        for (int i = 0; i < 3; i++) {
            m[i][0] = (long double)p[corners[i]][0] - p[d][0];
            m[i][1] = (long double)p[corners[i]][1] - p[d][1];
            m[i][2] = m[i][0] * m[i][0] + m[i][1] * m[i][1];
        }
        const long double inside = m[0][0] * (m[1][1] * m[2][2] - m[1][2] * m[2][1])
            - m[0][1] * (m[1][0] * m[2][2] - m[1][2] * m[2][0]) + m[0][2] * (m[1][0] * m[2][1] - m[1][1] * m[2][0]);
        check(inside < 1e-6, "a side away from the edges is not Delaunay");
    }
}

static void Ring(Points& points, Edges& edges, double x, double y, double inner, double outer, int count) {
    const int first = (int)points.size();
    for (int i = 0; i < count; i++) {
        const double angle = 6.283185307179586 * i / count, radius = i % 2 ? inner : outer;
        points.push_back({x + radius * std::cos(angle), y + radius * std::sin(angle)});
        edges.push_back({first + i, first + (i + 1) % count});
    }
}

static bool Throws(const Points& points, const Edges& edges) {
    try { meshlab::TriangulateCut(points, edges); }
    catch (const std::runtime_error&) { return true; }
    return false;
}

int main() {
    std::mt19937 random(7);
    std::uniform_real_distribution<double> unit(-1, 1);

    // Points at random, on a grid (four on one circle, many on one line) and on a circle, without edges.
    for (int round = 0; round < 200; round++) {
        Points points;
        const int count = 3 + round;
        while ((int)points.size() < count) points.push_back({unit(random), unit(random)});
        const auto triangles = meshlab::TriangulateCut(points, {});
        CheckWhole(points, triangles);
        CheckDelaunay(points, triangles, {});
    }
    for (int side = 2; side < 14; side++) {
        Points points;
        for (int i = 0; i < side * side; i++) points.push_back({double(i % side), double(i / side)});
        std::shuffle(points.begin(), points.end(), random);
        check((int)meshlab::TriangulateCut(points, {}).size() == 2 * (side - 1) * (side - 1), "a grid's triangles");
        CheckWhole(points, meshlab::TriangulateCut(points, {}));
    }

    // Edges at random that do not cross: each is a side, in pieces where it runs through a point.
    for (int round = 0; round < 300; round++) {
        Points points;
        Edges edges;
        const bool onGrid = round % 2 == 0;
        std::uniform_int_distribution<int> step(0, 9);
        std::set<std::array<double, 2>> taken;
        while (points.size() < 40) {
            std::array<double, 2> p = {unit(random), unit(random)};
            if (onGrid) p = {double(step(random)), double(step(random))};
            if (taken.insert(p).second) points.push_back(p);
        }
        std::uniform_int_distribution<int> pick(0, 39);
        for (int attempt = 0; attempt < 200; attempt++) {
            const int a = pick(random), b = pick(random);
            if (a == b) continue;
            bool crosses = false;
            for (const auto& e : edges)
                crosses |= Turn(points, a, b, e.first) * Turn(points, a, b, e.second) < 0
                    && Turn(points, e.first, e.second, a) * Turn(points, e.first, e.second, b) < 0;
            if (!crosses) edges.push_back({a, b});
        }
        const auto triangles = meshlab::TriangulateCut(points, edges);
        const auto sides = CheckWhole(points, triangles);
        Edges pieces;
        for (const auto& e : edges) {
            const double dx = points[e.second][0] - points[e.first][0], dy = points[e.second][1] - points[e.first][1];
            std::vector<std::pair<double, int>> on;
            for (int i = 0; i < (int)points.size(); i++) {
                const double along = ((points[i][0] - points[e.first][0]) * dx + (points[i][1] - points[e.first][1]) * dy) / (dx * dx + dy * dy);
                if (i == e.first || i == e.second || (onGrid && Turn(points, e.first, e.second, i) == 0 && along > 0 && along < 1))
                    on.push_back({along, i});
            }
            std::sort(on.begin(), on.end());
            for (size_t i = 0; i + 1 < on.size(); i++) {
                check(Has(sides, on[i].second, on[i + 1].second), "an edge is not a side");
                pieces.push_back({on[i].second, on[i + 1].second});
            }
        }
        if (!onGrid) CheckDelaunay(points, triangles, pieces);
    }

    // A cut as CoACD makes it: a star with two holes, its outline kept.
    {
        Points points;
        Edges edges;
        Ring(points, edges, 0, 0, .55, 1, 60);
        Ring(points, edges, -.2, 0, .05, .1, 24);
        Ring(points, edges, .25, .1, .08, .12, 30);
        const auto triangles = meshlab::TriangulateCut(points, edges);
        const auto sides = CheckWhole(points, triangles);
        for (const auto& e : edges) check(Has(sides, e.first, e.second), "the outline is not kept");
        CheckDelaunay(points, triangles, edges);
    }

    // Two edges that cross: the first stays, and the triangles the second runs through are gone, so nothing lies across it.
    {
        const Points points = {{0, 0}, {1, 1}, {1, 0}, {0, 1}, {3, 0}, {3, 1}};
        const auto triangles = meshlab::TriangulateCut(points, {{0, 1}, {2, 3}});
        const auto sides = Sides(triangles);
        check(!Has(sides, 2, 3) && std::fabs(Area(points, triangles) - 2) < 1e-6, "the crossed triangles are left out");
    }

    // The same cut is the same wherever it lies and however small it is.
    {
        Points points, moved;
        Edges edges;
        Ring(points, edges, 0, 0, .3, 1, 40);
        for (const auto& p : points) moved.push_back({p[0] * 1e-3 + 5, p[1] * 1e-3 - 7});
        check(meshlab::TriangulateCut(points, edges).size() == meshlab::TriangulateCut(moved, edges).size(), "a small cut far from zero");
    }

    check(meshlab::TriangulateCut({}, {}).empty(), "no points");
    check(meshlab::TriangulateCut({{0, 0}, {1, 1}}, {{0, 1}}).empty(), "two points");
    check(meshlab::TriangulateCut({{0, 0}, {1, 1}, {2, 2}, {3, 3}}, {{0, 3}}).empty(), "points on one line");
    check(Throws({{0, 0}, {1, 0}, {0, 1}, {1, 0}}, {}), "two points at one place are refused");
    check(Throws({{0, 0}, {1, 0}, {0, std::numeric_limits<double>::quiet_NaN()}}, {}), "a point that is not finite is refused");
    check(Throws({{0, 0}, {1, 0}, {0, 1}}, {{0, 3}}), "an edge without its point is refused");

    // The sequence's first points, and its promise: each 1/8 x 1/8 cell holds one of the first 64.
    {
        const float expected[8][2] = {{0, 0}, {.5f, .5f}, {.75f, .25f}, {.25f, .75f}, {.375f, .375f}, {.875f, .875f}, {.625f, .125f}, {.125f, .625f}};
        int seed = 0;
        for (int i = 0; i < 8; i++) {
            float point[2] = {-1, -1};
            i4_sobol(2, &seed, point);
            check(seed == i + 1 && point[0] == expected[i][0] && point[1] == expected[i][1], "the sequence's first points");
        }
        std::set<std::pair<int, int>> cells;
        seed = 0;
        for (int i = 0; i < 64; i++) {
            float point[2];
            i4_sobol(2, &seed, point);
            cells.insert({int(point[0] * 8), int(point[1] * 8)});
        }
        check(cells.size() == 64, "the points are spread evenly");
        for (int i = 0; i < 100000; i++) {
            float point[2];
            seed = i;
            i4_sobol(2, &seed, point);
            check(point[0] >= 0 && point[0] < 1 && point[1] >= 0 && point[1] < 1, "a point outside the unit square");
        }
    }
    std::cout << "cut triangulation ok\n";
    return 0;
}
