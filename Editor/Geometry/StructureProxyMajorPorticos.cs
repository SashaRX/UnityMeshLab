using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using Owner = SashaRX.UnityMeshLab.StructureProxyMajorAttachments.Owner;
using Component = SashaRX.UnityMeshLab.StructureProxyMajorAttachments.Component;
using Geometry = SashaRX.UnityMeshLab.StructureProxyMajorAttachments;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Source-derived enclosed entrance families. This explicit coarse architectural policy
    /// joins a broad cap, repeated structural columns, opaque vestibule faces and a raised platform.
    /// It does not mutate a current build. Missing-current columns are intentional source restoration.
    /// Callers must spatially clip shared current domains, preserving outside fragments/protection.</summary>
    internal static class StructureProxyMajorPorticos
    {
        internal const int Revision = 3;

        [Serializable] internal sealed class Options
        {
            public bool Enabled;
            public float MinimumCapArea = 20, MinimumCapWidth = 5, MinimumProjection = 1.5f;
            public float MaximumSeedHeightRange = .18f, MaximumMoldingDepth = 1.1f;
            public float MaximumMoldingAbove = .3f, MaximumFootprintExpansion = .4f;
            public float MaximumPanelResidual = .12f, MaximumBakedRelief = .65f;
            public float MaximumAnchorMovement = 1, FootprintTolerance = .18f;
            public int MinimumColumns = 2, MinimumWallPanels = 3, MaximumFootprintCorners = 8;
            public int MaximumDiagnosticSamples = 96;
        }

        internal sealed class ReplacementDomain
        {
            internal string Kind;
            // Convex CCW in (Along,Outward); every footprint point has dot(Up,p)=0.
            // These are geometric volume boundaries, not blanket source-owner deletion permission.
            internal Vector3[] Footprint;
            internal Vector3 Up;
            internal float Bottom, Top;
            internal int[] OwnerIds, SourceTriangleIds;
        }

        internal sealed class Family
        {
            internal string Id, WallId;
            internal Vector3 Up, Along, Outward;
            internal Vector3[] CapFootprint, VestibuleFootprint, PlatformFootprint;
            internal float PlatformBottom, PlatformTop, CapBottom, CapTop;
            internal Component[] Components;
            // Components is the standalone source proposal. NewComponents excludes near-duplicate
            // vestibule faces only when all five (or corresponding generic count) have explicit,
            // immutable retained panel references. Existing panels must not be moved or deleted.
            internal Component[] NewComponents;
            internal ExistingWallReference[] ReusedWalls = Array.Empty<ExistingWallReference>();
            internal bool UsesExistingVestibuleWalls;
            internal int[] OwnerIds, SourceTriangleIds, StructuralOwnerIds, BakeDonorOwnerIds;
            internal ReplacementDomain[] ReplacementDomains;
            internal Diagnostic Diagnostic;
        }

        internal sealed class ExistingWallReference
        {
            internal string Id;
            internal int ProposedFace;
            internal string[] InputPatchIds;
            internal int[] SourceTriangleIds, OwnerIds, Indices;
            internal Vector3[] Positions;
            internal float Bottom, Top;
            internal double MaximumProposedPlaneOffset, ProposedProjectedCoverage;
        }

        [Serializable] internal sealed class Diagnostic
        {
            public int SeedOwnerId, PlatformOwnerId, Columns, WallPanels, OutputTriangles;
            public int NewOutputTriangles, ReusedWallTriangles;
            public int[] CapOwnerIds, ColumnOwnerIds, WallOwnerIds, BakeDonorOwnerIds;
            public bool Selected;
            public string WallId, Reason;
            public float PlatformBottom, PlatformTop, CapBottom, CapTop, MaximumAnchorMovement;
            public double SourceCapArea, CapFootprintArea, SourceToCandidateSampledDistance, CandidateToSourceSampledDistance;
            public string Scope = "Coarse source-derived portico family. Opaque window/door infill and simplified " +
                "molding/capital volumes are explicit policy changes. Distances are sampled diagnostics, not bounds. " +
                "Replacement regions require spatial clipping; outside/protected current geometry must remain.";
        }

        internal sealed class Result
        {
            internal bool Completed, DiagnosticOnly = true;
            internal readonly List<Family> Families = new List<Family>();
            internal readonly List<Diagnostic> Decisions = new List<Diagnostic>();
        }

        sealed class Frame
        {
            internal StructureProxyMajorFacadeScaffold.WallPanel Wall;
            internal Vector3 Up, Along, Out;
            internal float Distance;
            internal Vector2 Project(Vector3 p) => new Vector2(Vector3.Dot(p, Along), Vector3.Dot(p, Out));
            internal float Height(Vector3 p) => Vector3.Dot(p, Up);
            internal Vector3 Lift(Vector2 p) => Along * p.x + Out * p.y;
        }

        sealed class Panel
        {
            internal Owner Owner;
            internal Vector2 Normal;
            internal float Distance;
        }

        internal static Result Build(StructureProxyInput input,
            StructureProxyMajorFacadeScaffold.WallPanel[] walls, StructureProxySettings settings,
            Options options = null, CancellationToken token = default)
        {
            var result = new Result(); options = options ?? new Options();
            if (!options.Enabled) return result;
            var geometryOptions = new Geometry.Options { Enabled = true, MinimumPlateArea = options.MinimumCapArea,
                MaximumDiagnosticSamples = options.MaximumDiagnosticSamples };
            Geometry.Validate(input, walls, settings, geometryOptions); Validate(options);
            var owners = Geometry.ReadOwners(input, settings, token); var used = new HashSet<int>();
            foreach (var owner in owners)
            {
                token.ThrowIfCancellationRequested();
                if (owner.Protected || owner.Points.Length == 0 || used.Contains(owner.Id)) continue;
                Vector3 up = input.Up.normalized;
                float low = owner.Points.Min(p => Vector3.Dot(p, up)), high = owner.Points.Max(p => Vector3.Dot(p, up));
                if (high - low > options.MaximumSeedHeightRange) continue;
                var surfaces = Geometry.HorizontalSurfaces(input, owner, up, geometryOptions, token);
                double area = surfaces.Sum(s => s.Area);
                if (area < options.MinimumCapArea) continue;
                var decision = new Diagnostic { SeedOwnerId = owner.Id, SourceCapArea = area };
                result.Decisions.Add(decision);
                Family best = null;
                foreach (var wall in walls)
                {
                    token.ThrowIfCancellationRequested();
                    if (high < wall.Bottom + 2 || high > wall.Top - 1.5f) continue;
                    var frame = MakeFrame(wall, up);
                    if (frame == null) continue;
                    var footprint = Geometry.Hull(owner.Points.Select(frame.Project).ToList());
                    if (!SeedFits(footprint, frame, area, options)) continue;
                    var family = TryFamily(input, owners, owner, frame, footprint, walls, settings, options, token);
                    if (family != null && (best == null || family.Diagnostic.Columns > best.Diagnostic.Columns)) best = family;
                }
                if (best == null) { decision.Reason = "No complete broad cap / repeated supports / vestibule / raised platform family."; continue; }
                result.Decisions.Remove(decision); result.Decisions.Add(best.Diagnostic); result.Families.Add(best);
                foreach (int id in best.StructuralOwnerIds) used.Add(id);
            }
            result.Completed = true; return result;
        }

        static Family TryFamily(StructureProxyInput input, Owner[] owners, Owner seed, Frame frame,
            List<Vector2> footprint, StructureProxyMajorFacadeScaffold.WallPanel[] retainedWalls,
            StructureProxySettings settings, Options o, CancellationToken token)
        {
            float seedTop = seed.Points.Max(frame.Height), seedBottom = seed.Points.Min(frame.Height);
            var columns = owners.Where(s => !s.Protected && s.Points.Length > 0 && s.Id != seed.Id &&
                IsColumn(s, seedBottom, footprint, frame, o)).ToArray();
            columns = columns.Where(s => !string.IsNullOrEmpty(s.Identity) && columns.Count(c => c.Identity == s.Identity) >= 2).ToArray();
            if (columns.Length < o.MinimumColumns) return null;
            float sourceFloor = Median(columns.Select(c => c.Points.Min(frame.Height)));
            if (seedBottom - sourceFloor < 2 || columns.Max(c => c.Points.Average(p => frame.Project(p).x)) -
                columns.Min(c => c.Points.Average(p => frame.Project(p).x)) < o.MinimumCapWidth * .4f) return null;
            var panels = new List<Panel>();
            foreach (var owner in owners)
            {
                token.ThrowIfCancellationRequested();
                if (owner.Protected || owner.Points.Length == 0 || columns.Contains(owner) || owner == seed) continue;
                var panel = TryPanel(input, owner, sourceFloor, seedBottom, footprint, frame, o);
                if (panel != null) panels.Add(panel);
            }
            if (panels.Count < o.MinimumWallPanels) return null;
            var platform = owners.Where(s => !s.Protected && s.Points.Length > 0 && IsPlatform(input, s,
                sourceFloor, columns, frame, footprint, o, token)).OrderBy(s => s.Points.Max(frame.Height) - s.Points.Min(frame.Height)).FirstOrDefault();
            if (platform == null) return null;
            float floor = platform.Points.Max(frame.Height), ground = platform.Points.Min(frame.Height);
            var moldings = owners.Where(s => !s.Protected && s.Points.Length > 0 && s != seed &&
                s.Points.Max(frame.Height) >= seedBottom - .15f && s.Points.Max(frame.Height) <= seedTop + o.MaximumMoldingAbove &&
                s.Points.Min(frame.Height) >= seedBottom - o.MaximumMoldingDepth &&
                s.Points.Max(frame.Height) - s.Points.Min(frame.Height) >= .15f &&
                s.Points.All(p => Geometry.Inside(frame.Project(p), footprint, o.MaximumFootprintExpansion))).ToArray();
            var capOwners = new[] { seed }.Concat(moldings).Distinct().ToArray();
            float capBottom = moldings.Length == 0 ? Median(panels.Select(p => p.Owner.Points.Max(frame.Height))) : moldings.Min(s => s.Points.Min(frame.Height));
            float capTop = capOwners.Max(s => s.Points.Max(frame.Height));
            if (capTop - capBottom < .12f || capTop - capBottom > o.MaximumMoldingDepth || capBottom - floor < 2) return null;
            var capHull = CleanHull(capOwners.SelectMany(s => s.Points).Select(frame.Project), frame, o);
            var wallHull = CleanHull(panels.SelectMany(s => s.Owner.Points).Select(frame.Project), frame, o);
            var platformHull = CleanHull(platform.Points.Select(frame.Project), frame, o);
            if (new[] { capHull, wallHull, platformHull }.Any(h => h.Count < 4 || h.Count > o.MaximumFootprintCorners)) return null;
            var structural = capOwners.Concat(columns).Concat(panels.Select(p => p.Owner)).Append(platform).Distinct().ToArray();
            var donors = owners.Where(s => !s.Protected && s.Points.Length > 0 && !structural.Contains(s) &&
                s.Points.Min(frame.Height) >= floor - .15f && s.Points.Max(frame.Height) <= capBottom + .15f &&
                s.Points.All(p => Geometry.Inside(frame.Project(p), capHull, o.MaximumBakedRelief)) &&
                s.Points.All(p => panels.Any(w => Math.Abs(Vector2.Dot(frame.Project(p), w.Normal) - w.Distance) <= o.MaximumBakedRelief))).ToArray();
            var parts = new List<Component>();
            parts.Add(Extrude(input, capOwners, capHull, frame, capBottom, capTop, "MajorPorticoCap"));
            parts.Add(Extrude(input, new[] { platform }, platformHull, frame, ground, floor, "MajorPorticoPlatform"));
            var wallPart = Walls(input, panels.Select(p => p.Owner).Concat(donors).ToArray(), wallHull, frame, floor, capBottom);
            if (wallPart == null) return null;
            parts.Add(wallPart);
            float anchor = 0;
            foreach (var column in columns)
            {
                float loX = column.Points.Min(p => frame.Project(p).x), hiX = column.Points.Max(p => frame.Project(p).x);
                float loY = column.Points.Min(p => frame.Project(p).y), hiY = column.Points.Max(p => frame.Project(p).y);
                var hull = new List<Vector2> { new Vector2(loX, loY), new Vector2(hiX, loY), new Vector2(hiX, hiY), new Vector2(loX, hiY) };
                var part = Extrude(input, new[] { column }, hull, frame, floor, capBottom, "MajorPorticoSupport");
                part.MaximumAnchorMovement = Math.Max(Math.Abs(column.Points.Min(frame.Height) - floor), Math.Abs(column.Points.Max(frame.Height) - capBottom));
                if (part.MaximumAnchorMovement > o.MaximumAnchorMovement) return null;
                anchor = Math.Max(anchor, part.MaximumAnchorMovement); parts.Add(part);
            }
            if (parts.Any(p => Geometry.Protected(Geometry.BoundsOf(p.Positions), settings.Regions))) return null;
            var all = structural.Concat(donors).Distinct().ToArray();
            var family = new Family { Id = "major-portico:" + seed.Id, WallId = frame.Wall.Id, Up = frame.Up,
                Along = frame.Along, Outward = frame.Out, Components = parts.ToArray(),
                CapFootprint = capHull.Select(frame.Lift).ToArray(), VestibuleFootprint = wallHull.Select(frame.Lift).ToArray(),
                PlatformFootprint = platformHull.Select(frame.Lift).ToArray(), CapBottom = capBottom, CapTop = capTop,
                PlatformBottom = ground, PlatformTop = floor, OwnerIds = all.Select(s => s.Id).OrderBy(i => i).ToArray(),
                SourceTriangleIds = all.SelectMany(s => s.Faces).Select(f => input.SourceTriangleIds[f]).Distinct().OrderBy(i => i).ToArray(),
                StructuralOwnerIds = structural.Select(s => s.Id).OrderBy(i => i).ToArray(), BakeDonorOwnerIds = donors.Select(s => s.Id).OrderBy(i => i).ToArray() };
            // The family domain includes projecting support bases/capitals as well as its cap.
            // A separate low platform domain prevents accidental deletion of adjacent upper bands.
            // This is a conservative selection mask, not rendered geometry or a deletion proof.
            // Never simplify or body-snap this hull: doing so can exclude projecting column corners.
            var aboveFootprint = Geometry.Hull(parts.Where(p => p.Kind != "MajorPorticoPlatform")
                .SelectMany(p => p.Positions).Select(frame.Project).ToList());
            family.ReplacementDomains = new[] {
                Domain("PorticoEnvelope", aboveFootprint, frame, floor, capTop, all, input),
                Domain("RaisedPlatform", platformHull, frame, ground, floor, new[] { platform }, input) };
            family.ReusedWalls = ExistingWalls(wallPart, retainedWalls, frame.Up, o.MaximumPanelResidual);
            family.UsesExistingVestibuleWalls = family.ReusedWalls.Length == wallPart.Indices.Length / 6;
            family.NewComponents = family.UsesExistingVestibuleWalls ? parts.Where(p => p != wallPart).ToArray() : parts.ToArray();
            Geometry.Measure(input, Combine(all), parts.ToArray(), o.MaximumDiagnosticSamples, token,
                out double sourceDistance, out double candidateDistance);
            family.Diagnostic = new Diagnostic { SeedOwnerId = seed.Id, PlatformOwnerId = platform.Id,
                Columns = columns.Length, WallPanels = panels.Count, OutputTriangles = parts.Sum(p => p.Indices.Length / 3),
                NewOutputTriangles = family.NewComponents.Sum(p => p.Indices.Length / 3),
                ReusedWallTriangles = family.UsesExistingVestibuleWalls ? family.ReusedWalls.Sum(w => w.Indices.Length / 3) : 0,
                CapOwnerIds = capOwners.Select(s => s.Id).ToArray(), ColumnOwnerIds = columns.Select(s => s.Id).ToArray(),
                WallOwnerIds = panels.Select(p => p.Owner.Id).ToArray(), BakeDonorOwnerIds = family.BakeDonorOwnerIds,
                Selected = true, WallId = frame.Wall.Id, PlatformBottom = ground, PlatformTop = floor,
                CapBottom = capBottom, CapTop = capTop, MaximumAnchorMovement = anchor,
                SourceCapArea = Geometry.HorizontalSurfaces(input, seed, frame.Up, new Geometry.Options(), token).Sum(s => s.Area),
                CapFootprintArea = Geometry.Area(capHull), SourceToCandidateSampledDistance = sourceDistance,
                CandidateToSourceSampledDistance = candidateDistance,
                Reason = "Whole source-backed enclosed portico: cap, repeated large columns, joined opaque vestibule and raised podium. " +
                    "Supports are restored even if the legacy proxy has no independent column ownership." };
            return family;
        }

        static ExistingWallReference[] ExistingWalls(Component proposed,
            StructureProxyMajorFacadeScaffold.WallPanel[] walls, Vector3 up, float maximumOffset)
        {
            var references = new List<ExistingWallReference>(); var used = new HashSet<string>(StringComparer.Ordinal);
            for (int face = 0; face < proposed.Indices.Length; face += 6)
            {
                var points = proposed.Indices.Skip(face).Take(6).Distinct().Select(i => proposed.Positions[i]).ToArray();
                Vector3 normal = Vector3.Cross(proposed.Positions[proposed.Indices[face + 1]] - proposed.Positions[proposed.Indices[face]],
                    proposed.Positions[proposed.Indices[face + 2]] - proposed.Positions[proposed.Indices[face]]).normalized;
                ExistingWallReference best = null;
                foreach (var wall in walls)
                {
                    if (used.Contains(wall.Id) || wall.SourceTriangleIds == null || wall.SourceTriangleIds.Length == 0 ||
                        wall.OwnerIds == null || wall.OwnerIds.Length == 0 || wall.TopProfile?.Length > 0 ||
                        Math.Abs(Vector3.Dot(normal, wall.Normal.normalized)) < .99f) continue;
                    double offset = points.Max(p => Math.Abs(Vector3.Dot(p - wall.A, wall.Normal.normalized)));
                    if (offset > maximumOffset) continue;
                    Vector3 along = (wall.B - wall.A).normalized;
                    var projected = Geometry.Hull(points.Select(p => new Vector2(Vector3.Dot(p, along), Vector3.Dot(p, up))).ToList());
                    double area = Geometry.Area(projected);
                    float x0 = Vector3.Dot(wall.A, along), x1 = Vector3.Dot(wall.B, along);
                    var clipped = ClipRectangle(projected, Math.Min(x0,x1),Math.Max(x0,x1),wall.Bottom,wall.Top);
                    double coverage = area > 0 ? Geometry.Area(clipped) / area : 0;
                    if (coverage < .95 || (best != null && offset >= best.MaximumProposedPlaneOffset)) continue;
                    var p = new[] { wall.A + up * wall.Bottom, wall.B + up * wall.Bottom,
                        wall.B + up * wall.Top, wall.A + up * wall.Top };
                    int[] indices = { 0,1,2,0,2,3 };
                    if (Vector3.Dot(Vector3.Cross(p[1]-p[0],p[2]-p[0]),wall.Normal) < 0) indices = new[] { 0,2,1,0,3,2 };
                    best = new ExistingWallReference { Id = wall.Id, ProposedFace = face / 6, Positions = p, Indices = indices,
                        InputPatchIds = wall.PatchIds == null ? Array.Empty<string>() : (string[])wall.PatchIds.Clone(),
                        SourceTriangleIds = (int[])wall.SourceTriangleIds.Clone(), OwnerIds = (int[])wall.OwnerIds.Clone(),
                        Bottom = wall.Bottom, Top = wall.Top, MaximumProposedPlaneOffset = offset, ProposedProjectedCoverage = coverage };
                }
                if (best != null) { references.Add(best); used.Add(best.Id); }
            }
            return references.ToArray();
        }

        static List<Vector2> ClipRectangle(List<Vector2> polygon, float x0, float x1, float y0, float y1)
        {
            var clipped = polygon;
            foreach (var edge in new[] { new Vector3(1,0,x0),new Vector3(-1,0,-x1),new Vector3(0,1,y0),new Vector3(0,-1,-y1) })
            {
                var output = new List<Vector2>();
                for (int i=0;i<clipped.Count;i++)
                {
                    Vector2 a=clipped[i],b=clipped[(i+1)%clipped.Count];float da=edge.x*a.x+edge.y*a.y-edge.z,db=edge.x*b.x+edge.y*b.y-edge.z;
                    if(da>=0)output.Add(a);if((da>=0)!=(db>=0))output.Add(a+(b-a)*(da/(da-db)));
                }
                clipped=output;
            }
            return clipped;
        }

        static bool IsColumn(Owner s, float capBottom, List<Vector2> cap, Frame f, Options o)
        {
            float lo = s.Points.Min(f.Height), hi = s.Points.Max(f.Height), height = hi - lo;
            if (height < 2 || hi > capBottom + .1f || hi < capBottom - o.MaximumAnchorMovement) return false;
            var p = s.Points.Select(f.Project).ToArray();
            float width = p.Max(q => q.x) - p.Min(q => q.x), depth = p.Max(q => q.y) - p.Min(q => q.y);
            return Math.Min(width, depth) > .15f && Math.Max(width, depth) < height * .45f &&
                p.All(q => Geometry.Inside(q, cap, .55f)) && p.Max(q => q.y) > f.Distance + o.MinimumProjection * .5f;
        }

        static Panel TryPanel(StructureProxyInput input, Owner owner, float floor, float cap,
            List<Vector2> footprint, Frame frame, Options o)
        {
            float lo = owner.Points.Min(frame.Height), hi = owner.Points.Max(frame.Height);
            if (Math.Abs(lo - floor) > .3f || hi < cap - 1 || hi > cap + .15f || hi - lo < (cap - floor) * .65f ||
                owner.Points.Any(p => !Geometry.Inside(frame.Project(p), footprint, .2f))) return null;
            Vector3 normal = Vector3.zero; float largest = 0;
            foreach (int face in owner.Faces)
            {
                Vector3 a = input.Positions[input.Indices[3 * face]], b = input.Positions[input.Indices[3 * face + 1]], c = input.Positions[input.Indices[3 * face + 2]];
                Vector3 cross = Vector3.Cross(b - a, c - a); float area = cross.magnitude;
                if (area <= largest || Math.Abs(Vector3.Dot(cross, frame.Up)) > area * .05f) continue;
                normal = cross.normalized; largest = area;
            }
            if (largest < .1f) return null;
            Vector2 n = new Vector2(Vector3.Dot(normal, frame.Along), Vector3.Dot(normal, frame.Out)).normalized;
            var points = owner.Points.Select(frame.Project).ToArray(); float d = points.Average(p => Vector2.Dot(p, n));
            if (points.Max(p => Math.Abs(Vector2.Dot(p, n) - d)) > o.MaximumPanelResidual) return null;
            return new Panel { Owner = owner, Normal = n, Distance = d };
        }

        static bool IsPlatform(StructureProxyInput input, Owner owner, float floor, Owner[] columns,
            Frame frame, List<Vector2> cap, Options o, CancellationToken token)
        {
            float lo = owner.Points.Min(frame.Height), hi = owner.Points.Max(frame.Height);
            if (Math.Abs(hi - floor) > .2f || hi - lo < .2f || hi - lo > 1.5f) return false;
            var hull = Geometry.Hull(owner.Points.Select(frame.Project).ToList());
            if (hull.Count < 3 || Geometry.Area(hull) < Geometry.Area(cap) * .8 ||
                columns.Any(c => c.Points.Any(p => !Geometry.Inside(frame.Project(p), hull, .1f)))) return false;
            double area = Geometry.HorizontalSurfaces(input, owner, frame.Up, new Geometry.Options(), token).Sum(s => s.Area);
            return area >= Geometry.Area(hull) * .65;
        }

        static Component Walls(StructureProxyInput input, Owner[] owners, List<Vector2> footprint, Frame frame, float bottom, float top)
        {
            int n = footprint.Count; var points = new Vector3[2 * n]; var indices = new List<int>();
            for (int i = 0; i < n; i++) { points[i] = frame.Lift(footprint[i]) + frame.Up * bottom; points[n + i] = frame.Lift(footprint[i]) + frame.Up * top; }
            int skipped = 0;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n; Vector2 edge = footprint[j] - footprint[i];
                Vector2 normal = new Vector2(edge.y, -edge.x).normalized;
                if (normal.y < -.9f && Math.Abs(footprint[i].y - frame.Distance) < .35f && Math.Abs(footprint[j].y - frame.Distance) < .35f)
                { skipped++; continue; }
                indices.AddRange(new[] { i, j, n + j, i, n + j, n + i });
            }
            if (skipped != 1) return null;
            if (Vector3.Dot(Vector3.Cross(frame.Along, frame.Out), frame.Up) < 0)
                for (int i = 0; i < indices.Count; i += 3) { int x = indices[i + 1]; indices[i + 1] = indices[i + 2]; indices[i + 2] = x; }
            var combined = Combine(owners);
            return new Component { Id = "portico-walls:" + combined.Id, Kind = "MajorPorticoWalls", WallId = frame.Wall.Id,
                Positions = points, Indices = indices.ToArray(), OwnerIds = owners.Select(s => s.Id).Distinct().OrderBy(i => i).ToArray(),
                SourceTriangleIds = combined.Faces.Select(f => input.SourceTriangleIds[f]).Distinct().OrderBy(i => i).ToArray(),
                InputTriangleIndices = combined.Faces, Bottom = bottom, Top = top, ContactAnchors = points };
        }

        static Component Extrude(StructureProxyInput input, Owner[] owners, List<Vector2> footprint, Frame frame,
            float bottom, float top, string kind)
        {
            var part = Geometry.Extrude(input, Combine(owners), footprint, frame.Along, frame.Out, frame.Up, bottom, top, kind, frame.Wall.Id, 0);
            part.OwnerIds = owners.Select(s => s.Id).Distinct().OrderBy(i => i).ToArray(); return part;
        }

        static Owner Combine(IEnumerable<Owner> owners)
        {
            var all = owners.ToArray(); var points = all.SelectMany(s => s.Points).ToArray();
            return new Owner { Id = all.Min(s => s.Id), Faces = all.SelectMany(s => s.Faces).Distinct().OrderBy(f => f).ToArray(),
                Points = points, Bounds = Geometry.BoundsOf(points) };
        }

        static ReplacementDomain Domain(string kind, List<Vector2> footprint, Frame frame, float bottom, float top,
            Owner[] owners, StructureProxyInput input) => new ReplacementDomain { Kind = kind,
                Footprint = footprint.Select(frame.Lift).ToArray(), Up = frame.Up, Bottom = bottom, Top = top,
                OwnerIds = owners.Select(s => s.Id).Distinct().OrderBy(i => i).ToArray(),
                SourceTriangleIds = owners.SelectMany(s => s.Faces).Select(f => input.SourceTriangleIds[f]).Distinct().OrderBy(i => i).ToArray() };

        static List<Vector2> CleanHull(IEnumerable<Vector2> points, Frame frame, Options o)
        {
            var hull = Geometry.Hull(points.ToList()); Geometry.SimplifyHull(hull, o.FootprintTolerance, o.MaximumFootprintCorners);
            for (int i = 0; i < hull.Count; i++) if (Math.Abs(hull[i].y - frame.Distance) < .3f) hull[i] = new Vector2(hull[i].x, frame.Distance);
            return Geometry.Hull(hull);
        }

        static Frame MakeFrame(StructureProxyMajorFacadeScaffold.WallPanel wall, Vector3 up)
        {
            Vector3 along = wall.B - wall.A; along -= up * Vector3.Dot(along, up);
            Vector3 outward = wall.Normal - up * Vector3.Dot(wall.Normal, up);
            if (along.sqrMagnitude < 1 || outward.sqrMagnitude < .5f) return null;
            along.Normalize(); outward.Normalize();
            if (Math.Abs(Vector3.Dot(along, outward)) > .01f) return null;
            return new Frame { Wall = wall, Up = up, Along = along, Out = outward, Distance = Vector3.Dot(wall.A, outward) };
        }

        static bool SeedFits(List<Vector2> hull, Frame frame, double sourceArea, Options o)
        {
            if (hull.Count < 3) return false;
            float x0 = hull.Min(p => p.x), x1 = hull.Max(p => p.x), y0 = hull.Min(p => p.y), y1 = hull.Max(p => p.y);
            float a = Vector3.Dot(frame.Wall.A, frame.Along), b = Vector3.Dot(frame.Wall.B, frame.Along);
            float overlap = Math.Min(x1, Math.Max(a, b)) - Math.Max(x0, Math.Min(a, b));
            return x1 - x0 >= o.MinimumCapWidth && y1 - frame.Distance >= o.MinimumProjection &&
                y0 >= frame.Distance - .5f && y0 <= frame.Distance + .5f && overlap >= (x1 - x0) * .8f &&
                sourceArea >= Geometry.Area(hull) * .65;
        }

        static float Median(IEnumerable<float> values) { var a = values.OrderBy(v => v).ToArray(); return a[a.Length / 2]; }
        static void Validate(Options o)
        {
            foreach (float v in new[] { o.MinimumCapArea, o.MinimumCapWidth, o.MinimumProjection, o.MaximumSeedHeightRange,
                o.MaximumMoldingDepth, o.MaximumMoldingAbove, o.MaximumFootprintExpansion, o.MaximumPanelResidual,
                o.MaximumBakedRelief, o.MaximumAnchorMovement, o.FootprintTolerance })
                if (float.IsNaN(v) || float.IsInfinity(v) || v <= 0) throw new ArgumentException("Invalid major portico option.");
            if (o.MinimumColumns < 2 || o.MinimumWallPanels < 3 || o.MaximumFootprintCorners < 4 || o.MaximumDiagnosticSamples < 1)
                throw new ArgumentException("Invalid portico structural/resource requirement.");
        }
    }
}
