using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Detached architectural proposal, never a production replacement decision. Broad
    /// horizontal source surfaces become coarse plates; only columns actually beneath those plates
    /// become supports. Windows, rails, bevels and capitals remain bake donors. A caller must merge
    /// complete source attribution against its current mesh and preserve every protected triangle.</summary>
    internal static class StructureProxyMajorAttachments
    {
        internal const int Revision = 2;

        [Serializable] internal sealed class Options
        {
            public bool Enabled;
            public float MinimumPlateArea = 4, MinimumPlateWidth = 2.5f, MinimumProjection = .75f;
            public float MinimumThickness = .15f, MaximumThickness = 1, MinimumTopCoverage = .65f;
            public float FootprintTolerance = .18f, HeightClusterDistance = .025f;
            public float MaximumWallGap = .4f, MaximumBodyInset = 1.5f, MaximumAnchorMove = .8f;
            public float MinimumSupportHeight = 1.5f, MinimumSupportWidth = .12f;
            public int MaximumFootprintCorners = 8, MaximumOwnerTriangles = 10000;
            public int MaximumDiagnosticSamples = 96;
        }

        internal sealed class Component
        {
            internal string Id, Kind, WallId, TemplateIdentity;
            internal Vector3[] Positions, ContactAnchors;
            internal int[] Indices, OwnerIds, SourceTriangleIds, InputTriangleIndices;
            internal float Bottom, Top, MaximumAnchorMovement;
            internal double SampledSourceToCandidateDistance, SampledCandidateToSourceDistance;
            internal bool HasSampledDeviation;
        }

        [Serializable] internal sealed class Decision
        {
            public int OwnerId, SourceTriangles, OutputTriangles, FootprintCorners, Supports;
            public bool Selected, Protected, HasSampledDeviation;
            public string Reason, WallId, TemplateIdentity;
            public double TopArea, FootprintArea, OutwardProjection, Bottom, Top, MaximumAnchorMovement;
            public double SampledSourceToCandidateDistance, SampledCandidateToSourceDistance;
            public SupportDiagnostic[] SupportEnvelopes = Array.Empty<SupportDiagnostic>();
        }

        [Serializable] internal sealed class SupportDiagnostic
        {
            public string ComponentId;
            public int Sections;
            public double SourceEnvelopeWidth, SourceEnvelopeDepth, MinimumSectionWidth, MinimumSectionDepth;
            public double OutputWidth, OutputDepth, MaximumShaftWidthExpansion, MaximumShaftDepthExpansion;
        }

        internal sealed class Result
        {
            internal readonly List<Component> Components = new List<Component>();
            internal readonly List<Decision> Decisions = new List<Decision>();
            internal int[] ReplacedOwnerIds = Array.Empty<int>(), SourceTriangleIds = Array.Empty<int>();
            internal int ProtectedOwners, TemplatesBuilt, TemplateReuses;
            internal bool Completed, DiagnosticOnly = true, RawSourceEquivalent;
            internal string Scope = "Source-derived broad attachment plates and shared plate/support anchors. " +
                "Sampled distances are diagnostics, not continuous bounds. No raw-source equivalence, " +
                "material bake, global contact, all-view silhouette or production activation is claimed.";
        }

        internal sealed class Owner
        {
            internal int Id;
            internal int[] Faces;
            internal Vector3[] Points;
            internal Bounds Bounds;
            internal string Identity;
            internal bool Protected;
        }

        internal sealed class HeightSurface
        {
            internal float Height;
            internal double Area;
            internal readonly List<Vector3> Points = new List<Vector3>();
        }

        sealed class Plate
        {
            internal Owner Owner;
            internal StructureProxyMajorFacadeScaffold.WallPanel Wall;
            internal Vector3 Along, Out, Up;
            internal List<Vector2> Footprint;
            internal float Bottom, Top, WallDistance, Projection;
            internal double SourceTopArea;
            internal Component Component;
        }

        sealed class SectionEdge
        {
            internal Vector2 A, B;
        }

        sealed class SupportEnvelope
        {
            internal Vector2 Min, Max;
            internal float MinimumWidth, MinimumDepth;
            internal int Sections;
        }

        internal static Result Build(StructureProxyInput input,
            StructureProxyMajorFacadeScaffold.WallPanel[] walls, StructureProxySettings settings,
            Options options = null, CancellationToken token = default)
        {
            options = options ?? new Options();
            var result = new Result();
            if (!options.Enabled) return result;
            Validate(input, walls, settings, options);
            token.ThrowIfCancellationRequested();
            Vector3 up = input.Up.normalized;
            var owners = ReadOwners(input, settings, token);
            var plates = new List<Plate>();
            var templates = new HashSet<string>(StringComparer.Ordinal);
            foreach (var owner in owners)
            {
                token.ThrowIfCancellationRequested();
                if (owner.Protected) { result.ProtectedOwners++; continue; }
                if (owner.Faces.Length > options.MaximumOwnerTriangles) continue;
                var surfaces = HorizontalSurfaces(input, owner, up, options, token);
                if (!surfaces.Any(s => s.Area >= options.MinimumPlateArea)) continue;
                var decision = new Decision { OwnerId = owner.Id, SourceTriangles = owner.Faces.Length,
                    TemplateIdentity = owner.Identity };
                result.Decisions.Add(decision);
                if (!TryPlate(owner, surfaces, walls, up, options, out var plate, out string reason))
                { decision.Reason = reason; continue; }
                var component = Extrude(input, owner, plate.Footprint, plate.Along, plate.Out, up,
                    plate.Bottom, plate.Top, "MajorPlate", plate.Wall.Id, 0);
                if (Protected(BoundsOf(component.Positions), settings.Regions))
                { decision.Protected = true; decision.Reason = "Proposed complete plate intersects protection."; continue; }
                plate.Component = component;
                plates.Add(plate);
                result.Components.Add(component);
                decision.Selected = true;
                decision.WallId = plate.Wall.Id;
                decision.TopArea = plate.SourceTopArea;
                decision.FootprintArea = Area(plate.Footprint);
                decision.FootprintCorners = plate.Footprint.Count;
                decision.OutwardProjection = plate.Projection;
                decision.Bottom = plate.Bottom; decision.Top = plate.Top;
                decision.Reason = "Broad outward source surface; simplified shared-corner plate. Fine profile is a bake donor.";
                if (!string.IsNullOrEmpty(owner.Identity))
                { if (templates.Add(owner.Identity)) result.TemplatesBuilt++; else result.TemplateReuses++; }
            }
            // Supports are only admitted after a plate exists. An isolated tall owner or a window
            // frame never authorizes a column. Composite source owners use a low horizontal section
            // outside the body, which separates the two portico legs from recessed door decoration.
            var claimed = new HashSet<int>(plates.Select(p => p.Owner.Id));
            foreach (var plate in plates)
            {
                token.ThrowIfCancellationRequested();
                AddCompositeSupports(input, plate, settings, options, result, token);
                foreach (var owner in owners)
                {
                    token.ThrowIfCancellationRequested();
                    if (owner.Protected || claimed.Contains(owner.Id) || owner.Faces.Length > options.MaximumOwnerTriangles) continue;
                    if (!TryColumn(input, owner, plate, options, out var column)) continue;
                    if (Protected(BoundsOf(column.Positions), settings.Regions)) continue;
                    result.Components.Add(column); claimed.Add(owner.Id);
                    var decision = result.Decisions.FirstOrDefault(d => d.OwnerId == owner.Id);
                    if (decision == null) { decision = new Decision { OwnerId = owner.Id }; result.Decisions.Add(decision); }
                    decision.SourceTriangles = owner.Faces.Length; decision.Selected = true;
                    decision.OutputTriangles = column.Indices.Length / 3; decision.WallId = plate.Wall.Id;
                    decision.TemplateIdentity = owner.Identity; decision.Bottom = column.Bottom; decision.Top = column.Top;
                    decision.MaximumAnchorMovement = column.MaximumAnchorMovement;
                    decision.Reason = "Source column footprint under an admitted plate; top shares the plate underside height.";
                }
            }
            foreach (var ownerGroup in result.Components.GroupBy(c => c.OwnerIds[0]))
            {
                token.ThrowIfCancellationRequested();
                var parts = ownerGroup.ToArray();
                Measure(input, owners[ownerGroup.Key], parts, options.MaximumDiagnosticSamples, token,
                    out double sourceDistance, out double candidateDistance);
                foreach (var component in parts)
                {
                    component.SampledSourceToCandidateDistance = sourceDistance;
                    component.SampledCandidateToSourceDistance = candidateDistance;
                    component.HasSampledDeviation = true;
                }
                var decision = result.Decisions.Single(d => d.OwnerId == ownerGroup.Key);
                decision.OutputTriangles = parts.Sum(p => p.Indices.Length / 3);
                decision.Supports = parts.Count(p => p.Kind == "MajorSupport");
                decision.SampledSourceToCandidateDistance = sourceDistance;
                decision.SampledCandidateToSourceDistance = candidateDistance;
                decision.HasSampledDeviation = true;
            }
            result.ReplacedOwnerIds = result.Components.SelectMany(c => c.OwnerIds).Distinct().OrderBy(i => i).ToArray();
            result.SourceTriangleIds = result.Components.SelectMany(c => c.SourceTriangleIds).Distinct().OrderBy(i => i).ToArray();
            result.Completed = true;
            return result;
        }

        internal static void Validate(StructureProxyInput input, StructureProxyMajorFacadeScaffold.WallPanel[] walls,
            StructureProxySettings settings, Options o)
        {
            if (input?.Positions == null || input.Indices == null || input.Indices.Length % 3 != 0 ||
                input.Owners == null || input.Nodes == null || input.FaceOwners?.Length != input.Indices.Length / 3 ||
                input.SourceTriangleIds?.Length != input.Indices.Length / 3 || settings == null || walls == null)
                throw new ArgumentException("Complete immutable source attribution, hierarchy, settings and body walls are required.");
            if (!Finite(input.Up) || input.Up.sqrMagnitude < .5f) throw new ArgumentException("Invalid source Up.");
            foreach (float value in new[] { o.MinimumPlateArea, o.MinimumPlateWidth, o.MinimumProjection,
                o.MinimumThickness, o.MaximumThickness, o.MinimumTopCoverage, o.FootprintTolerance,
                o.HeightClusterDistance, o.MaximumWallGap, o.MaximumBodyInset, o.MaximumAnchorMove,
                o.MinimumSupportHeight, o.MinimumSupportWidth })
                if (!Finite(value) || value <= 0) throw new ArgumentException("Invalid major attachment option.");
            if (o.MinimumTopCoverage > 1 || o.MinimumThickness > o.MaximumThickness ||
                o.MaximumFootprintCorners < 4 || o.MaximumOwnerTriangles < 1 || o.MaximumDiagnosticSamples < 1)
                throw new ArgumentException("Invalid major attachment resource/shape options.");
            foreach (var wall in walls)
                if (wall == null || !Finite(wall.A) || !Finite(wall.B) || !Finite(wall.Normal) ||
                    wall.Normal.sqrMagnitude < .5f || !Finite(wall.Bottom) || !Finite(wall.Top) || wall.Top <= wall.Bottom)
                    throw new ArgumentException("Invalid body wall frame.");
        }

        internal static Owner[] ReadOwners(StructureProxyInput input, StructureProxySettings settings, CancellationToken token)
        {
            var faces = new List<int>[input.Owners.Length];
            for (int o = 0; o < faces.Length; o++) faces[o] = new List<int>();
            var sourceIds = new HashSet<int>();
            for (int f = 0; f < input.Indices.Length / 3; f++)
            {
                token.ThrowIfCancellationRequested();
                int o = input.FaceOwners[f];
                if (o < 0 || o >= faces.Length || input.SourceTriangleIds[f] < 0 || !sourceIds.Add(input.SourceTriangleIds[f]))
                    throw new ArgumentException("Invalid or duplicated source attribution.");
                faces[o].Add(f);
                for (int c = 0; c < 3; c++)
                {
                    int v = input.Indices[3 * f + c];
                    if (v < 0 || v >= input.Positions.Length || !Finite(input.Positions[v]))
                        throw new ArgumentException("Invalid immutable source geometry.");
                }
            }
            var result = new Owner[faces.Length];
            for (int o = 0; o < result.Length; o++)
            {
                token.ThrowIfCancellationRequested();
                var source = input.Owners[o];
                int node = source.NodeId, steps = 0;
                if (node < 0 || node >= input.Nodes.Length) throw new ArgumentException("Invalid source owner hierarchy.");
                while (node >= 0)
                {
                    if (node >= input.Nodes.Length || steps++ >= input.Nodes.Length) throw new ArgumentException("Cyclic or invalid source hierarchy.");
                    node = input.Nodes[node].ParentId;
                }
                var points = faces[o].SelectMany(f => new[] { input.Positions[input.Indices[3 * f]],
                    input.Positions[input.Indices[3 * f + 1]], input.Positions[input.Indices[3 * f + 2]] }).ToArray();
                var bounds = BoundsOf(points);
                result[o] = new Owner { Id = o, Faces = faces[o].ToArray(), Points = points, Bounds = bounds,
                    Protected = Protected(bounds, settings.Regions),
                    Identity = string.IsNullOrEmpty(source.SourceMeshId) || string.IsNullOrEmpty(source.GeometrySignature)
                        ? null : source.SourceMeshId + "|" + source.GeometrySignature };
            }
            return result;
        }

        internal static List<HeightSurface> HorizontalSurfaces(StructureProxyInput input, Owner owner, Vector3 up,
            Options options, CancellationToken token)
        {
            var surfaces = new List<HeightSurface>();
            foreach (int f in owner.Faces)
            {
                token.ThrowIfCancellationRequested();
                Vector3 a = input.Positions[input.Indices[3 * f]], b = input.Positions[input.Indices[3 * f + 1]], c = input.Positions[input.Indices[3 * f + 2]];
                Vector3 cross = Vector3.Cross(b - a, c - a);
                float length = cross.magnitude;
                if (length < 1e-8f || Mathf.Abs(Vector3.Dot(cross, up)) < .995f * length) continue;
                float height = Vector3.Dot((a + b + c) / 3, up);
                var surface = surfaces.FirstOrDefault(s => Mathf.Abs(s.Height - height) <= options.HeightClusterDistance);
                if (surface == null) { surface = new HeightSurface { Height = height }; surfaces.Add(surface); }
                double area = length * .5;
                surface.Height = (float)((surface.Height * surface.Area + height * area) / (surface.Area + area));
                surface.Area += area;
                surface.Points.Add(a); surface.Points.Add(b); surface.Points.Add(c);
            }
            return surfaces.OrderByDescending(s => s.Height).ToList();
        }

        static bool TryPlate(Owner owner, List<HeightSurface> surfaces,
            StructureProxyMajorFacadeScaffold.WallPanel[] walls, Vector3 up, Options o,
            out Plate best, out string reason)
        {
            best = null; reason = "No broad, thick, filled outward plate connected to a body wall.";
            double bestScore = 0;
            foreach (var top in surfaces.Where(s => s.Area >= o.MinimumPlateArea))
            foreach (var wall in walls)
            {
                Vector3 along = wall.B - wall.A; along -= up * Vector3.Dot(along, up);
                if (along.sqrMagnitude < .01f) continue;
                along.Normalize();
                Vector3 outward = wall.Normal - up * Vector3.Dot(wall.Normal, up);
                if (outward.sqrMagnitude < .5f) continue;
                outward.Normalize();
                if (Mathf.Abs(Vector3.Dot(along, outward)) > .01f) continue;
                // Eave/cornice ownership belongs to the coherent roof scaffold, not attachments.
                if (top.Height < wall.Bottom + .5f || top.Height > wall.Top - .6f) continue;
                float distance = Vector3.Dot(wall.A, outward);
                var hull = Hull(top.Points.Select(p => new Vector2(Vector3.Dot(p, along), Vector3.Dot(p, outward))).ToList());
                if (hull.Count < 3) continue;
                float x0 = hull.Min(p => p.x), x1 = hull.Max(p => p.x), y0 = hull.Min(p => p.y), y1 = hull.Max(p => p.y);
                float wall0 = Vector3.Dot(wall.A, along), wall1 = Vector3.Dot(wall.B, along);
                float overlap = Mathf.Min(x1, Mathf.Max(wall0, wall1)) - Mathf.Max(x0, Mathf.Min(wall0, wall1));
                double area = Area(hull);
                if (x1 - x0 < o.MinimumPlateWidth || y1 - y0 < o.MinimumProjection || y1 - distance < o.MinimumProjection ||
                    y0 > distance + o.MaximumWallGap || y0 < distance - o.MaximumBodyInset ||
                    overlap < (x1 - x0) * .7f || area <= 0 || top.Area / area < o.MinimumTopCoverage) continue;
                var bottom = surfaces.Where(s => top.Height - s.Height >= o.MinimumThickness &&
                    top.Height - s.Height <= o.MaximumThickness && s.Area >= top.Area * .2 &&
                    s.Points.Max(p => Vector3.Dot(p, along)) - s.Points.Min(p => Vector3.Dot(p, along)) >= (x1 - x0) * .65f &&
                    s.Points.Max(p => Vector3.Dot(p, outward)) >= y0 + (y1 - y0) * .5f)
                    .OrderBy(s => s.Height).FirstOrDefault();
                if (bottom == null) continue;
                SimplifyHull(hull, o.FootprintTolerance, o.MaximumFootprintCorners);
                if (hull.Count > o.MaximumFootprintCorners) continue;
                // The rear edge shares the body's wall plane if it is merely separated by capture
                // noise. Intentional rear embed is retained instead of pulling the whole slab out.
                for (int i = 0; i < hull.Count; i++)
                    if (Mathf.Abs(hull[i].y - distance) <= o.HeightClusterDistance)
                        hull[i] = new Vector2(hull[i].x, distance);
                double score = top.Area * overlap / (x1 - x0);
                if (score <= bestScore) continue;
                bestScore = score;
                best = new Plate { Owner = owner, Wall = wall, Along = along, Out = outward, Up = up,
                    Footprint = hull, Bottom = bottom.Height, Top = top.Height, WallDistance = distance,
                    Projection = y1 - distance, SourceTopArea = top.Area };
            }
            return best != null;
        }

        static void AddCompositeSupports(StructureProxyInput input, Plate plate, StructureProxySettings settings,
            Options o, Result result, CancellationToken token)
        {
            float bottom = plate.Owner.Points.Min(p => Vector3.Dot(p, plate.Up));
            if (plate.Bottom - bottom < o.MinimumSupportHeight) return;
            var envelopes = new List<SupportEnvelope>();
            foreach (float fraction in new[] { .05f, .25f, .45f, .65f, .9f })
            {
                float height = bottom + (plate.Bottom - bottom) * fraction;
                var raw = SectionEdges(input, plate, height, token);
                var segments = ClipSections(raw, plate, o);
                var groups = SectionGroups(segments, o.HeightClusterDistance * 1.5f, token);
                foreach (var group in groups)
                {
                    if (group.Count < 4) continue;
                    float x0 = group.Min(p => p.x), x1 = group.Max(p => p.x), y0 = group.Min(p => p.y), y1 = group.Max(p => p.y);
                    if (x1 - x0 < o.MinimumSupportWidth || y1 - y0 < o.MinimumSupportWidth ||
                        x1 - x0 > (plate.Footprint.Max(p => p.x) - plate.Footprint.Min(p => p.x)) * .25f) continue;
                    // Detection clips away recessed doorway detail; once a substantial leg is
                    // identified, recover its full source depth back to the plate/body contact.
                    var matching = raw.SelectMany(e => new[] { e.A, e.B }).Where(p => p.x >= x0 - .02f && p.x <= x1 + .02f).ToArray();
                    if (matching.Length > 0) y0 = Mathf.Min(y0, matching.Min(p => p.y));
                    y0 = Mathf.Max(y0, Mathf.Max(plate.WallDistance, plate.Footprint.Min(p => p.y)));
                    var envelope = new SupportEnvelope { Min = new Vector2(x0, y0), Max = new Vector2(x1, y1),
                        MinimumWidth = x1 - x0, MinimumDepth = y1 - y0, Sections = 1 };
                    var previous = envelopes.FirstOrDefault(e => e.Max.x >= x0 - .02f && e.Min.x <= x1 + .02f &&
                        e.Max.y >= y0 - .02f && e.Min.y <= y1 + .02f);
                    if (previous == null) envelopes.Add(envelope);
                    else
                    {
                        previous.Min = Vector2.Min(previous.Min, envelope.Min); previous.Max = Vector2.Max(previous.Max, envelope.Max);
                        previous.MinimumWidth = Mathf.Min(previous.MinimumWidth, envelope.MinimumWidth);
                        previous.MinimumDepth = Mathf.Min(previous.MinimumDepth, envelope.MinimumDepth); previous.Sections++;
                    }
                }
            }
            int number = 0;
            var diagnostics = new List<SupportDiagnostic>();
            foreach (var envelope in envelopes.Where(e => e.Sections >= 3).OrderBy(e => e.Min.x))
            {
                var footprint = Rectangle(envelope.Min.x, envelope.Max.x, envelope.Min.y, envelope.Max.y);
                if (footprint.Any(p => !Inside(p, plate.Footprint, .05f))) continue;
                var component = Extrude(input, plate.Owner, footprint, plate.Along, plate.Out, plate.Up,
                    bottom, plate.Bottom, "MajorSupport", plate.Wall.Id, ++number);
                if (Protected(BoundsOf(component.Positions), settings.Regions)) continue;
                result.Components.Add(component);
                float width = envelope.Max.x - envelope.Min.x, depth = envelope.Max.y - envelope.Min.y;
                diagnostics.Add(new SupportDiagnostic { ComponentId = component.Id, Sections = envelope.Sections,
                    SourceEnvelopeWidth = width, SourceEnvelopeDepth = depth,
                    MinimumSectionWidth = envelope.MinimumWidth, MinimumSectionDepth = envelope.MinimumDepth,
                    OutputWidth = width, OutputDepth = depth,
                    MaximumShaftWidthExpansion = width - envelope.MinimumWidth,
                    MaximumShaftDepthExpansion = depth - envelope.MinimumDepth });
            }
            result.Decisions.Single(d => d.OwnerId == plate.Owner.Id).SupportEnvelopes = diagnostics.ToArray();
        }

        static List<SectionEdge> SectionEdges(StructureProxyInput input, Plate plate, float height, CancellationToken token)
        {
            var segments = new List<SectionEdge>();
            foreach (int face in plate.Owner.Faces)
            {
                token.ThrowIfCancellationRequested();
                var intersections = new List<Vector2>();
                for (int edge = 0; edge < 3; edge++)
                {
                    Vector3 a = input.Positions[input.Indices[3 * face + edge]], b = input.Positions[input.Indices[3 * face + (edge + 1) % 3]];
                    float ah = Vector3.Dot(a, plate.Up), bh = Vector3.Dot(b, plate.Up);
                    if ((ah < height) == (bh < height) || Mathf.Abs(ah - bh) < 1e-6f) continue;
                    Vector3 p = a + (b - a) * ((height - ah) / (bh - ah));
                    var q = new Vector2(Vector3.Dot(p, plate.Along), Vector3.Dot(p, plate.Out));
                    intersections.Add(q);
                }
                if (intersections.Count != 2) continue;
                segments.Add(new SectionEdge { A = intersections[0], B = intersections[1] });
            }
            return segments;
        }

        static List<SectionEdge> ClipSections(List<SectionEdge> raw, Plate plate, Options o)
        {
            var segments = new List<SectionEdge>();
            foreach (var segment in raw)
            {
                Vector2 start = segment.A, end = segment.B;
                float near = plate.WallDistance + o.MinimumProjection * .35f;
                if (start.y < near && end.y < near) continue;
                if (start.y < near) start += (end - start) * ((near - start.y) / (end.y - start.y));
                if (end.y < near) end += (start - end) * ((near - end.y) / (start.y - end.y));
                if (!Inside(start, plate.Footprint, .05f) || !Inside(end, plate.Footprint, .05f)) continue;
                segments.Add(new SectionEdge { A = start, B = end });
            }
            return segments;
        }

        static List<List<Vector2>> SectionGroups(List<SectionEdge> edges, float tolerance, CancellationToken token)
        {
            // Adjacency is edge-to-edge, not sorted vertex distance: a perfectly simple rectangular
            // column has no intermediate vertices between its two far side faces.
            var groups = new List<List<Vector2>>(); var used = new bool[edges.Count];
            float squared = tolerance * tolerance;
            for (int seed = 0; seed < edges.Count; seed++)
            {
                if (used[seed]) continue;
                var queue = new Queue<int>(); var group = new List<Vector2>(); queue.Enqueue(seed); used[seed] = true;
                while (queue.Count > 0)
                {
                    token.ThrowIfCancellationRequested();
                    var edge = edges[queue.Dequeue()]; group.Add(edge.A); group.Add(edge.B);
                    for (int i = 0; i < edges.Count; i++)
                    {
                        if (used[i]) continue;
                        var other = edges[i];
                        if ((edge.A - other.A).sqrMagnitude > squared && (edge.A - other.B).sqrMagnitude > squared &&
                            (edge.B - other.A).sqrMagnitude > squared && (edge.B - other.B).sqrMagnitude > squared) continue;
                        used[i] = true; queue.Enqueue(i);
                    }
                }
                groups.Add(group);
            }
            return groups;
        }

        static bool TryColumn(StructureProxyInput input, Owner owner, Plate plate, Options o, out Component component)
        {
            component = null;
            if (owner.Points.Length == 0) return false;
            float bottom = owner.Points.Min(p => Vector3.Dot(p, plate.Up)), top = owner.Points.Max(p => Vector3.Dot(p, plate.Up));
            if (top - bottom < o.MinimumSupportHeight || Mathf.Abs(top - plate.Bottom) > o.MaximumAnchorMove) return false;
            var points = owner.Points.Select(p => new Vector2(Vector3.Dot(p, plate.Along), Vector3.Dot(p, plate.Out))).ToArray();
            float x0 = points.Min(p => p.x), x1 = points.Max(p => p.x), y0 = points.Min(p => p.y), y1 = points.Max(p => p.y);
            float width = x1 - x0, depth = y1 - y0;
            if (width < o.MinimumSupportWidth || depth < o.MinimumSupportWidth ||
                Mathf.Max(width, depth) > (top - bottom) * .55f || y1 < plate.WallDistance + o.MinimumProjection * .35f ||
                !Inside(new Vector2((x0 + x1) * .5f, (y0 + y1) * .5f), plate.Footprint, .05f)) return false;
            var footprint = Rectangle(x0, x1, y0, y1);
            if (footprint.Any(p => !Inside(p, plate.Footprint, .25f))) return false;
            float anchoredBottom = Mathf.Abs(bottom - plate.Wall.Bottom) <= .2f ? plate.Wall.Bottom : bottom;
            component = Extrude(input, owner, footprint, plate.Along, plate.Out, plate.Up,
                anchoredBottom, plate.Bottom, "MajorSupport", plate.Wall.Id, 0);
            component.MaximumAnchorMovement = Mathf.Max(Mathf.Abs(bottom - anchoredBottom), Mathf.Abs(top - plate.Bottom));
            return true;
        }

        internal static Component Extrude(StructureProxyInput input, Owner owner, List<Vector2> footprint,
            Vector3 along, Vector3 outward, Vector3 up, float bottom, float top, string kind, string wall, int number)
        {
            int n = footprint.Count;
            var positions = new Vector3[2 * n];
            for (int i = 0; i < n; i++)
            {
                var horizontal = along * footprint[i].x + outward * footprint[i].y;
                positions[i] = horizontal + up * bottom; positions[n + i] = horizontal + up * top;
            }
            var indices = new List<int>();
            for (int i = 1; i < n - 1; i++)
            { indices.AddRange(new[] { 0, i + 1, i, n, n + i, n + i + 1 }); }
            for (int i = 0; i < n; i++)
            { int j = (i + 1) % n; indices.AddRange(new[] { i, j, n + j, i, n + j, n + i }); }
            if (Vector3.Dot(Vector3.Cross(along, outward), up) < 0)
                for (int i = 0; i < indices.Count; i += 3) { int x = indices[i + 1]; indices[i + 1] = indices[i + 2]; indices[i + 2] = x; }
            return new Component { Id = "major-attachment-" + owner.Id + "-" + kind + "-" + number,
                Kind = kind, WallId = wall, TemplateIdentity = owner.Identity, Positions = positions, Indices = indices.ToArray(),
                OwnerIds = new[] { owner.Id }, InputTriangleIndices = (int[])owner.Faces.Clone(),
                SourceTriangleIds = owner.Faces.Select(f => input.SourceTriangleIds[f]).Distinct().OrderBy(s => s).ToArray(),
                ContactAnchors = (Vector3[])positions.Clone(), Bottom = bottom, Top = top };
        }

        static List<Vector2> Rectangle(float x0, float x1, float y0, float y1) =>
            new List<Vector2> { new Vector2(x0, y0), new Vector2(x1, y0), new Vector2(x1, y1), new Vector2(x0, y1) };

        internal static List<Vector2> Hull(List<Vector2> points)
        {
            var sorted = points.Distinct().OrderBy(p => p.x).ThenBy(p => p.y).ToArray();
            var hull = new List<Vector2>();
            foreach (var p in sorted)
            { while (hull.Count >= 2 && Cross(hull[hull.Count - 1] - hull[hull.Count - 2], p - hull[hull.Count - 1]) <= 1e-5f) hull.RemoveAt(hull.Count - 1); hull.Add(p); }
            int lower = hull.Count;
            for (int i = sorted.Length - 2; i >= 0; i--)
            { var p = sorted[i]; while (hull.Count > lower && Cross(hull[hull.Count - 1] - hull[hull.Count - 2], p - hull[hull.Count - 1]) <= 1e-5f) hull.RemoveAt(hull.Count - 1); hull.Add(p); }
            if (hull.Count > 1) hull.RemoveAt(hull.Count - 1);
            return hull;
        }

        internal static void SimplifyHull(List<Vector2> hull, float tolerance, int maximumCorners)
        {
            // Never force a complex outline into the corner budget. Each deleted bevel corner is
            // tested against the ORIGINAL hull, so repeated removals cannot accumulate hidden drift.
            var original = hull.ToArray();
            while (hull.Count > 4)
            {
                int best = -1; float bestError = float.PositiveInfinity;
                for (int i = 0; i < hull.Count; i++)
                {
                    var candidate = new List<Vector2>(hull); candidate.RemoveAt(i);
                    float error = original.Max(p => PolygonDistance(p, candidate));
                    if (error < bestError) { best = i; bestError = error; }
                }
                if (best < 0 || bestError > tolerance) break;
                hull.RemoveAt(best);
                if (hull.Count <= 4) break;
            }
        }

        static float PolygonDistance(Vector2 point, List<Vector2> polygon)
        {
            if (Inside(point, polygon, 0)) return 0;
            float distance = float.PositiveInfinity;
            for (int i = 0; i < polygon.Count; i++)
            {
                Vector2 a = polygon[i], edge = polygon[(i + 1) % polygon.Count] - a;
                float t = edge.sqrMagnitude > 0 ? Mathf.Clamp01(Vector2.Dot(point - a, edge) / edge.sqrMagnitude) : 0;
                distance = Mathf.Min(distance, (point - a - edge * t).magnitude);
            }
            return distance;
        }

        internal static bool Inside(Vector2 point, List<Vector2> polygon, float margin)
        {
            for (int i = 0; i < polygon.Count; i++)
            { Vector2 edge = polygon[(i + 1) % polygon.Count] - polygon[i]; if (Cross(edge, point - polygon[i]) < -margin * edge.magnitude) return false; }
            return polygon.Count >= 3;
        }

        internal static double Area(List<Vector2> p)
        {
            // Translate before multiplying: capture coordinates can be far from the origin.
            double area = 0; if (p.Count < 3) return area;
            for (int i = 1; i < p.Count - 1; i++) area += Cross(p[i] - p[0], p[i + 1] - p[0]);
            return Math.Abs(area) * .5;
        }

        internal static void Measure(StructureProxyInput input, Owner owner, Component[] parts, int maximumSamples,
            CancellationToken token, out double sourceDistance, out double candidateDistance)
        {
            sourceDistance = candidateDistance = 0;
            int step = Math.Max(1, owner.Faces.Length / maximumSamples);
            foreach (int face in owner.Faces.Where((f, i) => i % step == 0).Take(maximumSamples))
            {
                token.ThrowIfCancellationRequested();
                Vector3 a = input.Positions[input.Indices[3 * face]], b = input.Positions[input.Indices[3 * face + 1]], c = input.Positions[input.Indices[3 * face + 2]];
                foreach (var p in new[] { a, b, c, (a + b + c) / 3 })
                {
                    double nearest = double.PositiveInfinity;
                    foreach (var part in parts) for (int f = 0; f < part.Indices.Length; f += 3)
                        nearest = Math.Min(nearest, PointTriangleDistance(p, part.Positions[part.Indices[f]], part.Positions[part.Indices[f + 1]], part.Positions[part.Indices[f + 2]]));
                    sourceDistance = Math.Max(sourceDistance, nearest);
                }
            }
            foreach (var part in parts) for (int f = 0; f < part.Indices.Length; f += 3)
            {
                token.ThrowIfCancellationRequested();
                Vector3 a = part.Positions[part.Indices[f]], b = part.Positions[part.Indices[f + 1]], c = part.Positions[part.Indices[f + 2]];
                foreach (var p in new[] { a, b, c, (a + b + c) / 3 })
                {
                    double nearest = double.PositiveInfinity;
                    foreach (int face in owner.Faces)
                        nearest = Math.Min(nearest, PointTriangleDistance(p, input.Positions[input.Indices[3 * face]], input.Positions[input.Indices[3 * face + 1]], input.Positions[input.Indices[3 * face + 2]]));
                    candidateDistance = Math.Max(candidateDistance, nearest);
                }
            }
        }

        static float PointTriangleDistance(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0 && d2 <= 0) return ap.magnitude;
            Vector3 bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0 && d4 <= d3) return bp.magnitude;
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0 && d1 >= 0 && d3 <= 0) return (p - (a + ab * (d1 / (d1 - d3)))).magnitude;
            Vector3 cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0 && d5 <= d6) return cp.magnitude;
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0) return (p - (a + ac * (d2 / (d2 - d6)))).magnitude;
            float va = d3 * d6 - d5 * d4;
            if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return (p - (b + (c - b) * ((d4 - d3) / (d4 - d3 + d5 - d6)))).magnitude;
            float sum = va + vb + vc;
            if (Mathf.Abs(sum) < 1e-20f) return Mathf.Min(ap.magnitude, Mathf.Min(bp.magnitude, cp.magnitude));
            return (p - (a + ab * (vb / sum) + ac * (vc / sum))).magnitude;
        }

        internal static Bounds BoundsOf(Vector3[] points)
        { var b = new Bounds(points.Length > 0 ? points[0] : Vector3.zero, Vector3.zero); foreach (var p in points) b.Encapsulate(p); return b; }
        internal static bool Protected(Bounds bounds, StructureProxyRegion[] regions) => regions != null && regions.Any(r =>
            (r.ProtectBoundary || r.ProtectOpenings || r.ExcludeGeometry) && bounds.Intersects(r.Bounds));
        static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
        static bool Finite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);
        static bool Finite(Vector3 p) => Finite(p.x) && Finite(p.y) && Finite(p.z);
    }
}
