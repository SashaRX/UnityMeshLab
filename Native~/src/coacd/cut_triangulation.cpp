// cut_triangulation.cpp
// The points are put on a grid of 2^30 steps, so which side of a line a point lies on is a sum of 64-bit integers with
// no rounding: no triangle can turn over, whatever the input. Points are added from left to right, each joined to the
// sides of the hull it sees; flips then make the triangulation Delaunay, and more flips clear the way of each edge.
#include "cut_triangulation.h"

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <deque>
#include <stdexcept>

namespace meshlab {
namespace {

constexpr int None = -1;
constexpr double GridSteps = 1073741823.0; // 2^30 - 1: a product of two differences stays under 2^60

struct Point {
    int64_t x, y;
};

// Triangle t has the sides 3t, 3t + 1 and 3t + 2; side s runs from corner[s] to the corner of the next side, with the
// triangle on its left. twin[s] is the same side seen from the other triangle, None on the hull.
class Triangulation {
public:
    explicit Triangulation(const std::vector<std::array<double, 2>>& points) {
        PutOnGrid(points);
        if (!JoinPoints()) return;
        std::vector<std::pair<int, int>> sides;
        for (int s = 0; s < (int)corner.size(); s++)
            if (s < twin[s]) sides.push_back({corner[s], corner[Next(s)]});
        MakeDelaunay(sides);
    }

    void Keep(int from, int to) {
        const int count = (int)grid.size();
        if (from < 0 || to < 0 || from >= count || to >= count) throw std::runtime_error("cut edge without its points");
        while (from != to && !corner.empty()) {
            const int reached = KeepUpToNextPoint(from, to);
            if (reached == None) {
                broken.push_back({from, to});
                return;
            }
            from = reached;
        }
    }

    std::vector<std::array<int, 3>> Triangles() const {
        std::vector<char> left(corner.size() / 3, 0);
        for (const auto& edge : broken) LeaveOutAlong(edge.first, edge.second, left);
        std::vector<std::array<int, 3>> result;
        result.reserve(left.size());
        for (size_t t = 0; t < left.size(); t++)
            if (!left[t]) result.push_back({corner[t * 3], corner[t * 3 + 1], corner[t * 3 + 2]});
        return result;
    }

private:
    std::vector<Point> grid;
    std::vector<int> corner, twin;
    std::vector<char> kept;    // by side: an edge of the cut, never flipped
    std::vector<int> leaving;  // by point: a side that starts there
    std::vector<std::pair<int, int>> broken; // the edges that cross a kept one

    static int Next(int side) { return side % 3 == 2 ? side - 2 : side + 1; }
    static int Previous(int side) { return side % 3 == 0 ? side + 2 : side - 1; }

    // Above zero: c lies left of the line from a to b. Exact.
    int64_t Turn(int a, int b, int c) const {
        const Point &p = grid[a], &q = grid[b], &r = grid[c];
        return (q.x - p.x) * (r.y - p.y) - (q.y - p.y) * (r.x - p.x);
    }

    // Whether d lies inside the circle through a, b and c (counter-clockwise). Computed in doubles; a value that rounding
    // could have turned counts as outside, so flips always come to an end.
    bool InCircle(int a, int b, int c, int d) const {
        const Point& o = grid[d];
        const double ax = double(grid[a].x - o.x), ay = double(grid[a].y - o.y);
        const double bx = double(grid[b].x - o.x), by = double(grid[b].y - o.y);
        const double cx = double(grid[c].x - o.x), cy = double(grid[c].y - o.y);
        const double aa = ax * ax + ay * ay, bb = bx * bx + by * by, cc = cx * cx + cy * cy;
        const double value = aa * (bx * cy - by * cx) + bb * (cx * ay - cy * ax) + cc * (ax * by - ay * bx);
        const double size = aa * (std::fabs(bx * cy) + std::fabs(by * cx)) + bb * (std::fabs(cx * ay) + std::fabs(cy * ax))
            + cc * (std::fabs(ax * by) + std::fabs(ay * bx));
        return value > 4e-15 * size;
    }

    void PutOnGrid(const std::vector<std::array<double, 2>>& points) {
        double low[2] = {0, 0}, high[2] = {0, 0};
        for (size_t i = 0; i < points.size(); i++)
            for (int k = 0; k < 2; k++) {
                if (!std::isfinite(points[i][k])) throw std::runtime_error("cut point is not finite");
                low[k] = i == 0 ? points[i][k] : std::min(low[k], points[i][k]);
                high[k] = i == 0 ? points[i][k] : std::max(high[k], points[i][k]);
            }
        const double size = std::max(high[0] - low[0], high[1] - low[1]);
        const double scale = size > 0 ? GridSteps / size : 0;
        if (!std::isfinite(scale)) throw std::runtime_error("cut is too small");
        grid.reserve(points.size());
        for (const auto& p : points)
            grid.push_back({(int64_t)std::llround((p[0] - low[0]) * scale), (int64_t)std::llround((p[1] - low[1]) * scale)});
        leaving.assign(points.size(), None);
    }

    int AddTriangle(int a, int b, int c) {
        const int first = (int)corner.size();
        corner.insert(corner.end(), {a, b, c});
        twin.insert(twin.end(), 3, None);
        kept.insert(kept.end(), 3, 0);
        leaving[a] = first;
        leaving[b] = first + 1;
        leaving[c] = first + 2;
        return first;
    }

    void Link(int side, int other) {
        twin[side] = other;
        if (other != None) twin[other] = side;
    }

    // False when all points lie on one line.
    bool JoinPoints() {
        const int count = (int)grid.size();
        std::vector<int> order(count);
        for (int i = 0; i < count; i++) order[i] = i;
        std::sort(order.begin(), order.end(), [this](int a, int b) {
            return grid[a].x != grid[b].x ? grid[a].x < grid[b].x : grid[a].y < grid[b].y;
        });
        for (int i = 1; i < count; i++)
            if (grid[order[i]].x == grid[order[i - 1]].x && grid[order[i]].y == grid[order[i - 1]].y)
                throw std::runtime_error("two cut points at one place");

        int apex = 2;
        while (apex < count && Turn(order[0], order[1], order[apex]) == 0) apex++;
        if (apex >= count) return false;

        // The hull, counter-clockwise: the point after and before each, and the side that starts there.
        std::vector<int> after(count, None), before(count, None), side(count, None);
        auto join = [&](int from, int to, int s) {
            after[from] = to;
            before[to] = from;
            side[from] = s;
        };

        // The first points on one line, joined to the first one beside it.
        const int tip = order[apex];
        std::vector<int> line(order.begin(), order.begin() + apex);
        if (Turn(line[0], line[1], tip) < 0) std::reverse(line.begin(), line.end());
        int last = None;
        for (int i = 0; i + 1 < apex; i++) {
            const int first = AddTriangle(line[i], line[i + 1], tip);
            join(line[i], line[i + 1], first);
            if (last == None) join(tip, line[i], first + 2);
            else Link(last, first + 2);
            last = first + 1;
        }
        join(line[apex - 1], tip, last);

        // Every other point lies right of all before it, so it sees the hull on one or both sides of the last one.
        for (int i = apex + 1; i < count; i++) {
            const int p = order[i];
            int start = order[i - 1], end = start;
            while (Turn(before[start], start, p) < 0) start = before[start];
            while (Turn(end, after[end], p) < 0) end = after[end];
            int fan = None, firstSide = None;
            for (int a = start; a != end;) {
                const int b = after[a];
                const int first = AddTriangle(b, a, p);
                Link(first, side[a]);
                if (fan == None) firstSide = first + 1;
                else Link(fan, first + 1);
                fan = first + 2;
                a = b;
            }
            join(start, p, firstSide);
            join(p, end, fan);
        }
        return true;
    }

    // Turns the side within the two triangles it parts. Between a, b (its ends) and c, d (across): it runs from d to c after.
    void Flip(int s) {
        const int o = twin[s];
        const int sNext = Next(s), sPrevious = Previous(s), oNext = Next(o), oPrevious = Previous(o);
        const int a = corner[s], b = corner[o], c = corner[sPrevious], d = corner[oPrevious];
        const int ca = twin[sPrevious], db = twin[oPrevious];
        const char caKept = kept[sPrevious], dbKept = kept[oPrevious];
        // Triangle of s: d, b, c. Triangle of o: c, a, d.
        corner[s] = d;
        corner[o] = c;
        // Side s takes d to b, side o takes c to a; the turned side takes the places of c to a and d to b.
        Link(s, db);
        Link(o, ca);
        kept[s] = dbKept;
        kept[o] = caKept;
        twin[sPrevious] = oPrevious;
        twin[oPrevious] = sPrevious;
        kept[sPrevious] = kept[oPrevious] = 0;
        leaving[a] = oNext;
        leaving[b] = sNext;
        leaving[c] = o;
        leaving[d] = s;
    }

    bool CanFlip(int s) const {
        const int o = twin[s];
        if (o == None || kept[s]) return false;
        const int a = corner[s], b = corner[o], c = corner[Previous(s)], d = corner[Previous(o)];
        return Turn(d, b, c) > 0 && Turn(c, a, d) > 0;
    }

    // Calls look(side) for each side that starts at the point, until it answers true. A side of the hull that ends there
    // has no twin that starts there: look sees it as the side before the last one.
    template <typename Look>
    void Around(int point, Look look) const {
        const int start = leaving[point];
        int s = start;
        do {
            if (look(s)) return;
            s = twin[Previous(s)];
        } while (s != None && s != start);
        if (s == start) return;
        for (s = twin[start]; s != None; s = twin[s]) {
            s = Next(s);
            if (look(s)) return;
        }
    }

    // A side between the two points, from either of its triangles; None when there is none.
    int SideBetween(int from, int to) const {
        int found = None;
        Around(from, [&](int s) {
            if (corner[Next(s)] == to) found = s;
            else if (corner[Previous(s)] == to) found = Previous(s);
            return found != None;
        });
        return found;
    }

    void KeepSide(int s) {
        kept[s] = 1;
        if (twin[s] != None) kept[twin[s]] = 1;
    }

    void MakeDelaunay(std::vector<std::pair<int, int>>& sides) {
        while (!sides.empty()) {
            const auto ends = sides.back();
            sides.pop_back();
            const int s = SideBetween(ends.first, ends.second);
            if (s == None || !CanFlip(s)) continue;
            const int o = twin[s];
            const int a = corner[s], b = corner[o], c = corner[Previous(s)], d = corner[Previous(o)];
            if (!InCircle(a, b, c, d)) continue;
            Flip(s);
            sides.insert(sides.end(), {{a, d}, {d, b}, {b, c}, {c, a}});
        }
    }

    // Whether p lies on the way from one point to the other, given that the three are on one line.
    bool Ahead(int from, int to, int p) const {
        const Point &a = grid[from], &b = grid[to], &c = grid[p];
        return (b.x - a.x) * (c.x - a.x) + (b.y - a.y) * (c.y - a.y) > 0;
    }

    // The way from one point toward another, as far as the first point on it (end): the sides it runs through, or the
    // side it runs along, with nothing crossed.
    struct Way {
        std::vector<int> crossed;
        int along = None, end = None;
    };

    Way Walk(int from, int to) const {
        Way way;
        int s = None;
        Around(from, [&](int leaves) {
            const int right = corner[Next(leaves)], left = corner[Previous(leaves)];
            const int64_t toRight = Turn(from, right, to), toLeft = Turn(from, left, to);
            if (toRight == 0 && Ahead(from, to, right)) {
                way.along = leaves;
                way.end = right;
            } else if (toLeft == 0 && Ahead(from, to, left)) {
                way.along = Previous(leaves);
                way.end = left;
            } else if (toRight > 0 && toLeft < 0) {
                s = Next(leaves);
            } else {
                return false;
            }
            return true;
        });
        while (s != None && way.end == None) {
            way.crossed.push_back(s);
            const int o = twin[s];
            if (o == None) break; // past the hull, where no point is
            const int across = corner[Previous(o)];
            const int64_t turn = Turn(from, to, across);
            if (turn == 0) way.end = across;
            else s = turn > 0 ? Next(o) : Previous(o); // the corner is left of the way: it leaves through the right side
        }
        return way;
    }

    // Makes the edge a side as far as the first point on it, and answers that point; None when a kept edge is in the way.
    int KeepUpToNextPoint(int from, int to) {
        const Way way = Walk(from, to);
        if (way.along != None) {
            KeepSide(way.along);
            return way.end;
        }
        if (way.end == None) return None;
        std::deque<std::pair<int, int>> crossing;
        for (int s : way.crossed) {
            if (kept[s]) return None;
            crossing.push_back({corner[s], corner[Next(s)]});
        }

        // A side whose two triangles do not make a convex shape waits until its neighbours are turned.
        std::vector<std::pair<int, int>> turned;
        size_t waits = 0;
        while (!crossing.empty()) {
            const auto ends = crossing.front();
            crossing.pop_front();
            const int s = SideBetween(ends.first, ends.second);
            if (s == None || !CanFlip(s)) {
                crossing.push_back(ends);
                if (++waits > crossing.size()) throw std::runtime_error("cut edge could not be kept");
                continue;
            }
            waits = 0;
            const int c = corner[Previous(s)], d = corner[Previous(twin[s])];
            Flip(s);
            const int64_t sideOfC = Turn(from, way.end, c), sideOfD = Turn(from, way.end, d);
            if ((sideOfC > 0 && sideOfD < 0) || (sideOfC < 0 && sideOfD > 0)) crossing.push_back({c, d});
            else turned.push_back({c, d});
        }
        const int edge = SideBetween(from, way.end);
        if (edge == None) throw std::runtime_error("cut edge could not be kept");
        KeepSide(edge);
        MakeDelaunay(turned);
        return way.end;
    }

    void LeaveOutAlong(int from, int to, std::vector<char>& left) const {
        while (from != to) {
            const Way way = Walk(from, to);
            for (int s : way.crossed) {
                left[s / 3] = 1;
                if (twin[s] != None) left[twin[s] / 3] = 1;
            }
            if (way.end == None) return;
            from = way.end;
        }
    }
};

} // namespace

std::vector<std::array<int, 3>> TriangulateCut(const std::vector<std::array<double, 2>>& points,
                                               const std::vector<std::pair<int, int>>& edges) {
    Triangulation triangulation(points);
    for (const auto& edge : edges) triangulation.Keep(edge.first, edge.second);
    return triangulation.Triangles();
}

} // namespace meshlab
