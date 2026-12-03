using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Detached diagnostic cornice strips. Exact retained roof eaves form an open
    /// chain above ordered wall tops. Unsupported gables and rupture interfaces stay open.
    /// Source-owner claims include retained fragments outside the reconstructed runs.</summary>
    internal static class StructureProxyOpenCorniceScaffold
    {
        [Serializable] internal sealed class Options
        {
            public bool Enabled, DiagnosticOnly;
            public bool RequireDominantBodyStation = true;
            public float MinimumRoofHeightFraction = .72f, MinimumRoofAreaFraction = .005f;
            public float MinimumRise = .15f, MaximumRise = 1.3f, MaximumOverhang = 2.5f;
            public float FlatTolerance = .03f, MinimumAlignment = .97f, SourceProfileMargin = .25f;
            public float MaximumMiterGap = .05f;
        }
        internal sealed class WallRun
        {
            internal string Id;
            internal int CornerA, CornerB;
            internal Vector3[] TopProfile;
            internal Vector3 Normal;
        }
        internal sealed class Section
        {
            internal string WallId;
            internal Vector3[] WallTop, RoofEave, OuterBottom;
        }
        internal sealed class RemovalPlane { internal Vector3 Normal; internal float Distance; }
        internal sealed class RemovalCell
        {
            internal string Id, WallId;
            internal RemovalPlane[] Planes;
            internal int[] SourceOwnerIds, SourceTriangleIds;
            internal RemovalPlane[][] CoveragePrisms;
            internal Vector3[] CoveragePositions;
            internal int[] CoverageIndices;
            internal Vector3 WallA, WallB, EaveA, EaveB;
        }
        internal sealed class Candidate
        {
            internal Vector3[] Positions;
            internal int[] Indices, OwnerIds, SourceTriangleIds, ReplacedCurrentTriangles;
            internal Section[] Sections;
            internal RemovalCell[] RemovalCells;
            internal int[] SourceEvidenceOwnerIds, SourceEvidenceTriangleIds, RetainedRoofCurrentTriangles;
            internal int JoinTriangleCount;
        }
        [Serializable] internal sealed class RunReport
        {
            public string WallId, Decision;
            public int EaveSegments;
            public double Rise, Overhang, Length;
        }
        [Serializable] internal sealed class Report
        {
            public bool Completed, DiagnosticOnly, GlobalWatertightnessProven;
            public string Conflict;
            public int JoinedRuns, SkippedRuns, RoofAnchors, ExactWallEndpoints, MatchedMiterCorners;
            public int UnjoinedTerminals, SmallSourceMiterSeams, ReplacedOwners, BeforeTriangles;
            public int JoinTriangles, RetainedFragmentTriangles, AfterTriangles, ProtectedOwnersSkipped, ClaimClosureOwners, ProtectedCurrentTrianglesRetained;
            public double MaximumSourceMiterGap, MaximumInternalEaveGap;
            public RunReport[] Runs = Array.Empty<RunReport>();
            public string Scope = "Ordinary flat-top runs only. Exact current roof edges and wall endpoints are retained; no gable flattening or rupture closure. Complete selected cornice owner claims include outside-run current fragments. Open terminals and existing source miter discrepancies remain explicit. No global watertightness or source-equivalence claim.";
        }
        sealed class Reject : Exception { internal Reject(string s) : base(s) { } }
        sealed class Edge { internal Vector3 A, B; }
        sealed class Run
        {
            internal WallRun Wall;
            internal Vector3 A, B, Direction, Normal;
            internal float Length, Height;
            internal List<Edge> Edges;
            internal Vector3[] Eaves, Bottoms, Inner;
        }
        sealed class Plane { internal Vector3 N; internal float D; }
        sealed class Mesh
        {
            internal readonly List<Vector3> P = new List<Vector3>();
            internal readonly List<int> Ix = new List<int>();
            readonly Dictionary<Vector3, int> map = new Dictionary<Vector3, int>();
            internal int Index(Vector3 p) { if (!map.TryGetValue(p, out int i)) { i = P.Count; P.Add(p); map[p] = i; } return i; }
            internal void Triangle(Vector3 a, Vector3 b, Vector3 c, Vector3 normal)
            {
                var cross = Vector3.Cross(b - a, c - a);
                if (cross.sqrMagnitude < 1e-16f) return;
                if (Vector3.Dot(cross, normal) < 0) { var t = b; b = c; c = t; }
                Ix.Add(Index(a)); Ix.Add(Index(b)); Ix.Add(Index(c));
            }
            internal void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n)
            { Triangle(a, b, c, n); Triangle(a, c, d, n); }
        }
        internal static bool TryBuild(StructureProxyInput input, StructureProxyResult current,
            WallRun[] walls, StructureProxySettings policy, Options options, CancellationToken token,
            out Candidate candidate, out Report report)
        {
            candidate = null; report = new Report(); var decisions = new List<RunReport>();
            try
            {
                Need(options != null && options.Enabled && options.DiagnosticOnly, "Explicit diagnostic opt-in required.");
                report.DiagnosticOnly = true;
                Need(input?.Positions != null && input.Indices != null && input.FaceOwners?.Length == input.Indices.Length / 3 && input.SourceTriangleIds?.Length == input.FaceOwners.Length, "Complete source geometry and claims required.");
                Need(current?.Positions != null && current.Indices != null && current.TrianglePatchIds?.Length == current.Indices.Length / 3 && current.Patches != null && current.PersistentEvidence?.PatchOwnerIds?.Length == current.Patches.Length, "Complete current owner claims required.");
                Need(walls != null && policy != null, "Wall profiles and protection policy required.");
                var up = input.Up.normalized; Need(up.sqrMagnitude > .9f, "Valid up required.");
                var source = Enumerable.Range(0, input.FaceOwners.Length).GroupBy(f => input.FaceOwners[f]).ToDictionary(g => g.Key, g => g.ToArray());
                var patch = current.Patches.Select((p, i) => new { p.Id, Owners = current.PersistentEvidence.PatchOwnerIds[i] }).ToDictionary(p => p.Id, p => p.Owners);
                var ownersByFace = current.TrianglePatchIds.Select(id => { Need(patch.ContainsKey(id), "Unknown current patch."); return patch[id]; }).ToArray();
                var low = input.Positions.Min(p => Vector3.Dot(p, up)); var high = input.Positions.Max(p => Vector3.Dot(p, up));
                var bounds = new Bounds(input.Positions[0], Vector3.zero); foreach (var p in input.Positions) bounds.Encapsulate(p);
                float scale = Math.Max(bounds.size.x, Math.Max(bounds.size.y, bounds.size.z));
                var roofOwners = new HashSet<int>();
                foreach (var pair in source)
                {
                    token.ThrowIfCancellationRequested(); double area = 0, upward = 0; float ownerLow = float.MaxValue;
                    foreach (int f in pair.Value)
                    {
                        var a = input.Positions[input.Indices[f * 3]]; var b = input.Positions[input.Indices[f * 3 + 1]]; var c = input.Positions[input.Indices[f * 3 + 2]];
                        var cross = Vector3.Cross(b - a, c - a); float ar = cross.magnitude * .5f;
                        area += ar; if (Vector3.Dot(cross.normalized, up) > .6f) upward += ar;
                        ownerLow = Math.Min(ownerLow, Math.Min(Vector3.Dot(a, up), Math.Min(Vector3.Dot(b, up), Vector3.Dot(c, up))));
                    }
                    if (area >= scale * scale * options.MinimumRoofAreaFraction && upward >= area * .72 && ownerLow >= low + (high - low) * options.MinimumRoofHeightFraction) roofOwners.Add(pair.Key);
                }
                // Each exact retained edge is used directly, including existing almost-coincident seams.
                var edgeCounts = new Dictionary<(Vector3, Vector3), int>(); var allEdges = new Dictionary<(Vector3, Vector3), Edge>();
                for (int f = 0; f < ownersByFace.Length; f++)
                {
                    if (ownersByFace[f].Length == 0 || !ownersByFace[f].All(roofOwners.Contains)) continue;
                    for (int j = 0; j < 3; j++)
                    {
                        var a = current.Positions[current.Indices[f * 3 + j]]; var b = current.Positions[current.Indices[f * 3 + (j + 1) % 3]];
                        var key = Key(a, b); edgeCounts.TryGetValue(key, out int count); edgeCounts[key] = count + 1; allEdges[key] = new Edge { A = a, B = b };
                    }
                }
                var boundary = allEdges.Where(e => edgeCounts[e.Key] == 1).Select(e => e.Value).ToArray();
                var flatWalls = walls.Where(w => w.TopProfile != null && w.TopProfile.Length >= 2 && w.TopProfile.All(p => Math.Abs(Vector3.Dot(p - w.TopProfile[0], up)) <= options.FlatTolerance)).ToArray();
                float bodyStation = flatWalls.OrderByDescending(w => flatWalls.Where(q => Math.Abs(Vector3.Dot(q.TopProfile[0] - w.TopProfile[0], up)) <= options.FlatTolerance).Sum(q => (q.TopProfile[q.TopProfile.Length - 1] - q.TopProfile[0]).magnitude)).Select(w => Vector3.Dot(w.TopProfile[0], up)).FirstOrDefault();
                var runs = new List<Run>();
                foreach (var wall in walls)
                {
                    token.ThrowIfCancellationRequested(); var decision = new RunReport { WallId = wall.Id }; decisions.Add(decision);
                    if (wall.TopProfile == null || wall.TopProfile.Length < 2) { decision.Decision = "Skipped: no ordered top profile."; continue; }
                    var a = wall.TopProfile[0]; var b = wall.TopProfile[wall.TopProfile.Length - 1];
                    float height = Vector3.Dot(a, up); if (wall.TopProfile.Any(p => Math.Abs(Vector3.Dot(p, up) - height) > options.FlatTolerance)) { decision.Decision = "Skipped: non-flat gable profile requires a separate finite join."; continue; }
                    if (options.RequireDominantBodyStation && Math.Abs(height - bodyStation) > options.FlatTolerance) { decision.Decision = "Skipped: top is not the dominant body station; legacy maximum-only gable is unsupported."; continue; }
                    var d = b - a; d -= up * Vector3.Dot(d, up); float length = d.magnitude;
                    if (length < .1f) { decision.Decision = "Skipped: short/invalid wall run."; continue; } d /= length;
                    var n = wall.Normal - up * Vector3.Dot(wall.Normal, up); n.Normalize();
                    var selected = new List<Edge>();
                    foreach (var edge in boundary)
                    {
                        var q = edge.B - edge.A; q -= up * Vector3.Dot(q, up); if (q.magnitude < .01f || Math.Abs(Vector3.Dot(q.normalized, d)) < options.MinimumAlignment) continue;
                        var mid = (edge.A + edge.B) * .5f; float rise = Vector3.Dot(mid, up) - height, outward = Vector3.Dot(mid - a, n);
                        float s0 = Vector3.Dot(edge.A - a, d), s1 = Vector3.Dot(edge.B - a, d);
                        if (rise < options.MinimumRise || rise > options.MaximumRise || outward < .05f || outward > options.MaximumOverhang || Math.Min(Math.Max(s0, s1), length) <= Math.Max(Math.Min(s0, s1), 0)) continue;
                        selected.Add(s0 < s1 ? edge : new Edge { A = edge.B, B = edge.A });
                    }
                    selected.Sort((x, y) => Vector3.Dot(x.A - a, d).CompareTo(Vector3.Dot(y.A - a, d)));
                    if (selected.Count == 0) { decision.Decision = "Skipped: no supported ordinary eave (central gable/low attachments are not flattened)."; continue; }
                    double gap = 0; for (int j = 1; j < selected.Count; j++) gap = Math.Max(gap, (selected[j].A - selected[j - 1].B).magnitude);
                    report.MaximumInternalEaveGap = Math.Max(report.MaximumInternalEaveGap, gap);
                    if (gap > options.MaximumMiterGap) { decision.Decision = "Skipped: disconnected/overlapping eave chain."; continue; }
                    var eaves = new List<Vector3> { selected[0].A };
                    foreach (var e in selected) { if (!eaves[eaves.Count - 1].Equals(e.A)) eaves.Add(e.A); eaves.Add(e.B); }
                    var run = new Run { Wall = wall, A = a, B = b, Direction = d, Normal = n, Length = length, Height = height, Edges = selected, Eaves = eaves.ToArray() };
                    if (Protected(run.Eaves.Concat(wall.TopProfile), policy.Regions)) { decision.Decision = "Skipped: rupture protection intersects the proposed strip."; continue; }
                    run.Bottoms = run.Eaves.Select(p => p + up * (height - Vector3.Dot(p, up))).ToArray();
                    float t0 = Vector3.Dot(run.Eaves[0] - a, d), t1 = Vector3.Dot(run.Eaves[run.Eaves.Length - 1] - a, d);
                    run.Inner = run.Eaves.Select(p => Vector3.Lerp(a, b, (Vector3.Dot(p - a, d) - t0) / (t1 - t0))).ToArray(); run.Inner[0] = a; run.Inner[run.Inner.Length - 1] = b;
                    runs.Add(run); decision.Decision = "Joined: exact current eave chain and exact wall top endpoints."; decision.EaveSegments = selected.Count;
                    decision.Rise = run.Eaves.Average(p => Vector3.Dot(p, up)) - height; decision.Overhang = run.Eaves.Average(p => Vector3.Dot(p - a, n)); decision.Length = length;
                }
                Need(runs.Count > 0, "No ordinary supported cornice runs.");
                var mesh = new Mesh(); var seamTriangles = new List<(Vector3, Vector3, Vector3, Vector3)>(); var connected = new HashSet<(string, bool)>();
                foreach (var a in runs) foreach (var b in runs)
                {
                    if (a == b || a.Wall.CornerB != b.Wall.CornerA || !a.B.Equals(b.A)) continue;
                    int last = a.Eaves.Length - 1; float gap = (a.Eaves[last] - b.Eaves[0]).magnitude;
                    report.MaximumSourceMiterGap = Math.Max(report.MaximumSourceMiterGap, gap);
                    if (gap > options.MaximumMiterGap) continue;
                    connected.Add((a.Wall.Id, true)); connected.Add((b.Wall.Id, false)); report.MatchedMiterCorners++;
                    // The lower shared corner is free to be canonical; both exact original roof
                    // anchors remain. A tiny triangular seam joins the two different source tops.
                    b.Bottoms[0] = a.Bottoms[last];
                    if (!a.Eaves[last].Equals(b.Eaves[0])) { seamTriangles.Add((a.Bottoms[last], a.Eaves[last], b.Eaves[0], (a.Normal + b.Normal).normalized)); report.SmallSourceMiterSeams++; }
                }
                foreach (var run in runs)
                {
                    for (int j = 0; j + 1 < run.Eaves.Length; j++)
                    {
                        mesh.Quad(run.Inner[j], run.Inner[j + 1], run.Bottoms[j + 1], run.Bottoms[j], -up);
                        mesh.Quad(run.Bottoms[j], run.Bottoms[j + 1], run.Eaves[j + 1], run.Eaves[j], run.Normal);
                    }
                }
                foreach (var seam in seamTriangles) mesh.Triangle(seam.Item1, seam.Item2, seam.Item3, seam.Item4);
                int joinCount = mesh.Ix.Count / 3;
                // Removal volumes run from exact eave miter to exact wall corner. Profile margin
                // applies only to source removal, never enlarges candidate silhouette.
                var volumes = runs.Select(r => Volume(r, up, options.SourceProfileMargin)).ToArray();
                var selectedOwners = new HashSet<int>(); var fullyCoveredOwners = new HashSet<int>();
                float minHeight = runs.Min(r => r.Height) - .12f, maxHeight = runs.Max(r => r.Eaves.Max(p => Vector3.Dot(p, up))) + .12f;
                foreach (var pair in source)
                {
                    token.ThrowIfCancellationRequested(); if (roofOwners.Contains(pair.Key)) continue;
                    var points = pair.Value.SelectMany(f => new[] { input.Positions[input.Indices[f * 3]], input.Positions[input.Indices[f * 3 + 1]], input.Positions[input.Indices[f * 3 + 2]] }).ToArray();
                    if (points.Min(p => Vector3.Dot(p, up)) < minHeight || points.Max(p => Vector3.Dot(p, up)) > maxHeight) continue;
                    double area = pair.Value.Sum(f => Vector3.Cross(input.Positions[input.Indices[f * 3 + 1]] - input.Positions[input.Indices[f * 3]], input.Positions[input.Indices[f * 3 + 2]] - input.Positions[input.Indices[f * 3]]).magnitude * .5);
                    if (area < 2 || !points.Any(p => volumes.Any(v => Inside(p, v)))) continue;
                    if (Protected(points, policy.Regions)) { report.ProtectedOwnersSkipped++; continue; }
                    selectedOwners.Add(pair.Key);
                    if (points.All(p => volumes.Any(v => Inside(p, v)))) fullyCoveredOwners.Add(pair.Key);
                }
                // Current coplanar patches can mix molding, rails and neighboring/protected
                // owners. Expand provenance only, then retain their outside-run geometry exactly.
                // This is not permission to simplify those extra owners.
                int[] seedOwners = selectedOwners.OrderBy(o => o).ToArray();
                int seedCount = selectedOwners.Count;
                bool changed = true; while (changed) { changed = false; foreach (var own in ownersByFace) if (own.Any(selectedOwners.Contains)) foreach (int o in own) changed |= selectedOwners.Add(o); }
                report.ClaimClosureOwners = selectedOwners.Count - seedCount;
                Need(selectedOwners.Count > 0, "No complete current cornice owner claims available.");
                var removed = new List<int>();
                for (int f = 0; f < ownersByFace.Length; f++)
                {
                    token.ThrowIfCancellationRequested(); var own = ownersByFace[f]; if (own.Length == 0 || !own.All(selectedOwners.Contains)) continue;
                    removed.Add(f); var original = Enumerable.Range(0, 3).Select(j => current.Positions[current.Indices[f * 3 + j]]).ToList();
                    var normal = Vector3.Cross(original[1] - original[0], original[2] - original[0]).normalized;
                    if (Protected(original, policy.Regions) || own.Any(roofOwners.Contains) || original.Any(p => Vector3.Dot(p, up) < minHeight))
                    { mesh.Triangle(original[0], original[1], original[2], normal); if (Protected(original, policy.Regions)) report.ProtectedCurrentTrianglesRetained++; continue; }
                    if (own.All(fullyCoveredOwners.Contains)) continue;
                    var fragments = new List<List<Vector3>> { original };
                    foreach (var volume in volumes)
                    {
                        var next = new List<List<Vector3>>(); foreach (var polygon in fragments) next.AddRange(Subtract(polygon, volume)); fragments = next;
                    }
                    foreach (var p in fragments) for (int j = 1; j + 1 < p.Count; j++) mesh.Triangle(p[0], p[j], p[j + 1], normal);
                }
                Need(removed.Count > 0, "No matching current cornice triangles.");
                for (int i = 0; i < joinCount * 3; i += 3) Need(!Protected(new[] { mesh.P[mesh.Ix[i]], mesh.P[mesh.Ix[i + 1]], mesh.P[mesh.Ix[i + 2]] }, policy.Regions), "Candidate intersects rupture protection.");
                report.JoinedRuns = runs.Count; report.SkippedRuns = decisions.Count - runs.Count; report.RoofAnchors = runs.SelectMany(r => r.Eaves).Distinct().Count(); report.ExactWallEndpoints = runs.SelectMany(r => new[] { r.A, r.B }).Distinct().Count();
                report.UnjoinedTerminals = runs.Count * 2 - connected.Count; report.JoinTriangles = joinCount; report.RetainedFragmentTriangles = mesh.Ix.Count / 3 - joinCount; report.BeforeTriangles = removed.Count; report.AfterTriangles = mesh.Ix.Count / 3; report.ReplacedOwners = selectedOwners.Count;
                var cells = runs.Select((r, i) => new RemovalCell
                {
                    Id = "ordinary-cornice-cell:" + r.Wall.Id, WallId = r.Wall.Id, WallA = r.A, WallB = r.B, EaveA = r.Eaves[0], EaveB = r.Eaves[r.Eaves.Length - 1],
                    Planes = volumes[i].Select(p => new RemovalPlane { Normal = p.N, Distance = p.D }).ToArray(),
                    SourceOwnerIds = seedOwners.Where(o => source[o].Any(f => Enumerable.Range(0, 3).Any(j => Inside(input.Positions[input.Indices[f * 3 + j]], volumes[i])))).ToArray()
                }).ToArray();
                for (int i = 0; i < cells.Length; i++)
                {
                    var cell = cells[i]; var r = runs[i];
                    cell.SourceTriangleIds = input.SourceTriangleIds.Where((id, f) => cell.SourceOwnerIds.Contains(input.FaceOwners[f])).ToArray();
                    var surface = new Mesh(); var cover = new List<RemovalPlane[]>();
                    for (int j = 0; j + 1 < r.Eaves.Length; j++)
                    {
                        surface.Quad(r.Inner[j], r.Inner[j + 1], r.Bottoms[j + 1], r.Bottoms[j], -up);
                        surface.Quad(r.Bottoms[j], r.Bottoms[j + 1], r.Eaves[j + 1], r.Eaves[j], r.Normal);
                        var q = new[] { r.Inner[j], r.Inner[j + 1], r.Bottoms[j + 1], r.Bottoms[j] }; var center = q.Aggregate(Vector3.zero, (a, b) => a + b) / 4;
                        var planes = new List<RemovalPlane>();
                        for (int k = 0; k < 4; k++)
                        {
                            var n = Vector3.Cross(q[(k + 1) % 4] - q[k], up).normalized; if (Vector3.Dot(n, center - q[k]) > 0) n = -n;
                            planes.Add(new RemovalPlane { Normal = n, Distance = Vector3.Dot(n, q[k]) });
                        }
                        planes.Add(new RemovalPlane { Normal = -up, Distance = -r.Height });
                        // Conservative solid interior: use the lower endpoint eave height,
                        // never the expanded removal mask's top margin.
                        planes.Add(new RemovalPlane { Normal = up, Distance = Math.Min(Vector3.Dot(r.Eaves[j], up), Vector3.Dot(r.Eaves[j + 1], up)) });
                        cover.Add(planes.ToArray());
                    }
                    cell.CoveragePrisms = cover.ToArray(); cell.CoveragePositions = surface.P.ToArray(); cell.CoverageIndices = surface.Ix.ToArray();
                }
                candidate = new Candidate { RetainedRoofCurrentTriangles = Enumerable.Range(0, ownersByFace.Length).Where(f => ownersByFace[f].Any(roofOwners.Contains)).ToArray(), RemovalCells = cells, SourceEvidenceOwnerIds = seedOwners, SourceEvidenceTriangleIds = input.SourceTriangleIds.Where((id, f) => seedOwners.Contains(input.FaceOwners[f])).ToArray(), Positions = mesh.P.ToArray(), Indices = mesh.Ix.ToArray(), OwnerIds = selectedOwners.OrderBy(o => o).ToArray(), SourceTriangleIds = input.SourceTriangleIds.Where((id, f) => selectedOwners.Contains(input.FaceOwners[f])).ToArray(), ReplacedCurrentTriangles = removed.ToArray(), JoinTriangleCount = joinCount, Sections = runs.Select(r => new Section { WallId = r.Wall.Id, WallTop = r.Inner, RoofEave = r.Eaves, OuterBottom = r.Bottoms }).ToArray() };
                report.Completed = true; report.Conflict = ""; return true;
            }
            catch (Reject ex) { report.Conflict = ex.Message; return false; }
            finally { report.Runs = decisions.ToArray(); }
        }
        static List<Plane> Volume(Run run, Vector3 up, float margin)
        {
            // Plan-view quadrilateral, extended sideways into old molding only. Terminal planes
            // follow the actual wall-corner/eave-corner miter instead of truncating the eave.
            var p = new[] { run.A, run.B, run.Bottoms[run.Bottoms.Length - 1], run.Bottoms[0] }; var center = p.Aggregate(Vector3.zero, (a, b) => a + b) / 4;
            var result = new List<Plane>();
            for (int i = 0; i < 4; i++)
            {
                var a = p[i]; var b = p[(i + 1) % 4]; var n = Vector3.Cross(b - a, up).normalized; if (Vector3.Dot(n, center - a) > 0) n = -n;
                // No outward extension through an open run end. Adjacent ordinary runs overlap
                // only in source removal; new meshes still meet on their shared miter.
                result.Add(new Plane { N = n, D = Vector3.Dot(n, a) + (i == 0 || i == 2 ? margin : 0) });
            }
            result.Add(new Plane { N = -up, D = -run.Height + .12f });
            result.Add(new Plane { N = up, D = run.Eaves.Max(v => Vector3.Dot(v, up)) + .12f });
            return result;
        }
        static bool Inside(Vector3 p, List<Plane> planes) => planes.All(q => Vector3.Dot(q.N, p) <= q.D + 1e-5f);
        static IEnumerable<List<Vector3>> Subtract(List<Vector3> polygon, List<Plane> planes)
        {
            if (planes.Any(p => polygon.All(v => Vector3.Dot(p.N, v) > p.D))) return new[] { polygon };
            var remaining = polygon; var outside = new List<List<Vector3>>();
            foreach (var plane in planes)
            {
                if (remaining.Count < 3) break;
                var a = Clip(remaining, plane, false); if (a.Count >= 3) outside.Add(a);
                remaining = Clip(remaining, plane, true);
            }
            return outside;
        }
        static List<Vector3> Clip(List<Vector3> p, Plane plane, bool inside)
        {
            var result = new List<Vector3>(); if (p.Count == 0) return result;
            for (int i = 0; i < p.Count; i++)
            {
                var a = p[i]; var b = p[(i + 1) % p.Count]; float da = Vector3.Dot(plane.N, a) - plane.D, db = Vector3.Dot(plane.N, b) - plane.D;
                bool ia = inside ? da <= 0 : da > 0, ib = inside ? db <= 0 : db > 0;
                if (ia) result.Add(a); if (ia != ib) result.Add(a + (b - a) * (da / (da - db)));
            }
            return result;
        }
        static (Vector3, Vector3) Key(Vector3 a, Vector3 b)
        { int c = a.x.CompareTo(b.x); if (c == 0) c = a.y.CompareTo(b.y); if (c == 0) c = a.z.CompareTo(b.z); return c <= 0 ? (a, b) : (b, a); }
        static bool Protected(IEnumerable<Vector3> points, StructureProxyRegion[] regions)
        { var p = points.ToArray(); if (p.Length == 0 || regions == null) return false; var b = new Bounds(p[0], Vector3.zero); foreach (var q in p) b.Encapsulate(q); return regions.Any(r => r.ProtectBoundary && b.Intersects(r.Bounds)); }
        static void Need(bool value, string reason) { if (!value) throw new Reject(reason); }
    }
}

