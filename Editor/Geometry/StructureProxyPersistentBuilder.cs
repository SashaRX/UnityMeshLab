using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Source-provenance-aware architectural reconstruction. Primary regions aggregate
    /// ALL coplanar height support before selection. Small connecting planes are recovered through
    /// welded source edges, never asset labels, fixed heights or hand-picked triangle identifiers.</summary>
    internal static partial class StructureProxyPersistentBuilder
    {
        internal const int Revision = 29;
        sealed class Evidence
        {
            internal Bounds Bounds;
            internal float SpanU, SpanV, Height;
            internal bool Primary, Exterior, Protected, Selected;
            internal string Reason;
            internal readonly HashSet<int> Owners = new HashSet<int>();
        }
        struct EdgeUse { internal int First, Second, Count; }
        struct SupportEdge { internal Vector3 A, B; internal int Face; }

        // Bounds hierarchy only prunes impossible contacts. Sorted query results preserve the
        // original deterministic plane order and the first-six-constraints acceptance rule.
        sealed class ContactIndex
        {
            sealed class Node { internal Bounds Bounds; internal Node Left, Right; internal int[] Ids; }
            readonly Node root;
            readonly Evidence[] evidence;
            internal ContactIndex(Evidence[] evidence, CancellationToken token)
            {
                this.evidence = evidence; var ids = new List<int>();
                for (int i = 0; i < evidence.Length; ++i) if (evidence[i].Selected) ids.Add(i);
                root = Build(ids.ToArray(), token);
            }
            Node Build(int[] ids, CancellationToken token)
            {
                token.ThrowIfCancellationRequested(); if (ids.Length == 0) return null;
                var n = new Node { Bounds = evidence[ids[0]].Bounds };
                foreach (int id in ids) n.Bounds.Encapsulate(evidence[id].Bounds);
                if (ids.Length <= 8) { n.Ids = ids; return n; }
                var size = n.Bounds.size; int axis = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2;
                Array.Sort(ids, (a, b) => { int c = evidence[a].Bounds.center[axis].CompareTo(evidence[b].Bounds.center[axis]); return c != 0 ? c : a.CompareTo(b); });
                int split = ids.Length / 2; var left = new int[split]; var right = new int[ids.Length - split];
                Array.Copy(ids, left, split); Array.Copy(ids, split, right, 0, right.Length);
                n.Left = Build(left, token); n.Right = Build(right, token); return n;
            }
            internal List<int> Query(Vector3 p, float squaredReach, CancellationToken token)
            {
                var result = new List<int>(); var pending = new Stack<Node>(); if (root != null) pending.Push(root);
                while (pending.Count != 0)
                {
                    token.ThrowIfCancellationRequested(); var n = pending.Pop(); if (n.Bounds.SqrDistance(p) > squaredReach) continue;
                    if (n.Ids != null) { foreach (int id in n.Ids) if (evidence[id].Bounds.SqrDistance(p) <= squaredReach) result.Add(id); }
                    else { pending.Push(n.Left); pending.Push(n.Right); }
                }
                result.Sort(); return result;
            }
            internal List<int> QueryBounds(Bounds query, CancellationToken token)
            {
                var result = new List<int>(); var pending = new Stack<Node>(); if (root != null) pending.Push(root);
                while (pending.Count != 0)
                {
                    token.ThrowIfCancellationRequested(); var n = pending.Pop(); if (!n.Bounds.Intersects(query)) continue;
                    if (n.Ids != null) { foreach (int id in n.Ids) if (evidence[id].Bounds.Intersects(query)) result.Add(id); }
                    else { pending.Push(n.Left); pending.Push(n.Right); }
                }
                result.Sort(); return result;
            }
        }

        internal static void ValidateSettings(StructureProxySettings settings)
        {
            StructureProxyBuilder.ValidateSettings(settings);
            if (settings.Algorithm != StructureProxyAlgorithm.PlanarReconstruction && settings.Algorithm != StructureProxyAlgorithm.PersistentEnvelope)
                throw new ArgumentException("Unknown structure proxy algorithm.");
            var p = settings.Persistent;
            if (p == null) throw new ArgumentException("Persistent envelope settings are missing.");
            if (!Finite(p.DominantSpanFraction) || p.DominantSpanFraction <= 0 || p.DominantSpanFraction > 1 ||
                !Finite(p.MinimumAreaFraction) || p.MinimumAreaFraction < 0 || p.MinimumAreaFraction > 1 ||
                p.ExteriorSamplesPerPatch < 1 || p.ExteriorSamplesPerPatch > 128 ||
                !Finite(p.MaximumSlabThicknessRatio) || p.MaximumSlabThicknessRatio <= 0 || p.MaximumSlabThicknessRatio > 1 ||
                !Finite(p.MaximumJoinDistance) || p.MaximumJoinDistance < 0 ||
                !Finite(p.MaximumJoinResidual) || p.MaximumJoinResidual < 0)
                throw new ArgumentException("Invalid persistent envelope limits.");
            if (p.EnableCoarseShell && (!Finite(p.MaximumCoarseShellSurfaceError) || p.MaximumCoarseShellSurfaceError < 0))
                throw new ArgumentException("Maximum coarse-shell surface error must be finite and nonnegative in capture-local geometry units.");
        }

        internal static StructureProxyResult Build(StructureProxyInput input, StructureProxySettings settings,
            CancellationToken token = default) => BuildCore(input, settings, token, null);

        // Transient read-only capture. No seed is proposed, selected or published by this overload.
        internal static StructureProxyResult Build(StructureProxyInput input, StructureProxySettings settings,
            CancellationToken token, out IReadOnlyList<FastDomainSeed> seeds)
        {
            seeds = Array.Empty<FastDomainSeed>();
            var captured = new List<FastDomainSeed>();
            var result = BuildCore(input, settings, token, captured);
            seeds = captured.AsReadOnly();
            return result;
        }

        static StructureProxyResult BuildCore(StructureProxyInput input, StructureProxySettings settings,
            CancellationToken token, List<FastDomainSeed> captured)
        {
            token.ThrowIfCancellationRequested(); ValidateSettings(settings); ValidateInput(input, token);
            var faces = StructureProxyBuilder.ReadFaces(input.Positions, input.Indices, settings, token, out int omitted);
            var patches = StructureProxyBuilder.GroupPlanes(faces, settings, token);
            var report = new StructureProxyPersistentReport { PlaneGroups = patches.Count };
            var output = new StructureProxyGridMesher.Output(); var patchReports = new List<StructureProxyPatchReport>();
            var reasons = new List<string>(); var sourceIds = new List<int[]>(); var ownerIds = new List<int[]>();
            // Keep the complete selected source family, including merged domains and every band.
            var admittedFamilies = settings.Persistent.EnableCoarseShell ? new List<StructureProxyBuilder.Patch>() : null;
            if (faces.Count == 0) return Finish(input, output, patchReports, report, reasons, sourceIds, ownerIds, omitted, settings);
            var bounds = new Bounds(faces[0].A, Vector3.zero);
            foreach (var f in faces) { bounds.Encapsulate(f.A); bounds.Encapsulate(f.B); bounds.Encapsulate(f.C); }
            float scale = Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z));
            if (!Finite(scale) || scale <= 0) throw new ArgumentException("Invalid structural source extent.");
            float span = Mathf.Max(settings.CellSize * 2, scale * settings.Persistent.DominantSpanFraction);
            float minimumArea = Mathf.Max(settings.CellSize * settings.CellSize, scale * scale * settings.Persistent.MinimumAreaFraction);
            // A row of disconnected ornaments must not become a building-sized primitive merely
            // because its triangles share a plane. Establish edge-connected support first.
            float transitionArea = Mathf.Max(settings.CellSize * settings.CellSize * 4, minimumArea * .1f);
            patches = ConnectedDomains(patches, input, settings.Persistent.RecoverSourceTransitions ? transitionArea : minimumArea, settings.MaxPlaneComparisons, token);
            report.ConnectedDomains = patches.Count;
            var evidence = new Evidence[patches.Count]; var facePatch = new int[input.Indices.Length / 3];
            for (int i = 0; i < facePatch.Length; ++i) facePatch[i] = -1;
            var ownerSlab = new bool[input.Owners.Length]; var ownerVisible = new bool[input.Owners.Length];
            var up = input.Up.normalized;
            for (int owner = 0; owner < ownerSlab.Length; ++owner) ownerSlab[owner] = IsHorizontalSlab(input.Owners[owner], up, span, settings.Persistent.MaximumSlabThicknessRatio);
            // Source BVH is read-only. Clear samples are evidence, not a certificate of full coverage.
            var bvh = settings.Persistent.RequireExteriorEvidence || settings.Persistent.EnableSharedPlaneJoins
                ? new TriangleBvh(input.Positions, input.Indices) : null;
            for (int i = 0; i < patches.Count; ++i)
            {
                token.ThrowIfCancellationRequested(); var patch = patches[i]; var e = Analyze(patch, input, up, settings);
                evidence[i] = e; foreach (var f in patch.Faces) facePatch[f.SourceIndex] = i;
                // A long exterior return wall can have substantial measured support while one
                // dimension is narrower than the scene-relative span. Use occupied source area,
                // never the bounding rectangle. Require at least a half-span width and twice the
                // dominant square area so thin trim and undersized disconnected sheets stay omitted.
                bool broadSupport = e.SpanU >= span && e.SpanV >= span ||
                    Mathf.Min(e.SpanU, e.SpanV) >= span * .5f && patch.Report.SourceArea >= 2 * span * span;
                e.Primary = broadSupport && patch.Report.SourceArea >= minimumArea;
                // Protection constrains reconstruction operations, not structural selection.
                // Tiny rubble inside a broad break mask must not become thousands of forced planes.
                if (!e.Primary) continue;
                e.Exterior = !settings.Persistent.RequireExteriorEvidence || Exterior(patch, bvh, up, settings, scale * 3, report, token);
                if (!e.Exterior) { ++report.RejectedInteriorPatches; continue; }
                e.Selected = true; e.Reason = "dominant exterior plane with all-height source support"; ++report.PrimaryPatches;
                foreach (int owner in e.Owners) ownerVisible[owner] = true;
            }
            if (settings.Persistent.PreserveSlabOwners)
                for (int i = 0; i < patches.Count; ++i)
                {
                    token.ThrowIfCancellationRequested(); var e = evidence[i]; if (e.Selected) continue;
                    foreach (int owner in e.Owners)
                        if (ownerSlab[owner] && ownerVisible[owner])
                        { e.Selected = true; e.Reason = "border of a source owner with broad exposed horizontal support"; ++report.SlabPatches; break; }
                }
            long totalCells = 0;
            int finalDomainOrdinal = 0;
            // Separate optional exact-raster-retopology pool; admission/recovery remains unchanged.
            long rasterRetopologyRemaining = Math.Max(0, settings.MaxPlaneComparisons);
            for (int pass = 0; pass < (settings.Persistent.RecoverSourceTransitions ? 2 : 1); ++pass)
            {
            if (pass == 1)
            {
                RecoverTransitions(input, output, patches, evidence, span, transitionArea, bvh, up, scale * 3, settings, report, token);
                // Rebuild the selected union after recovery, rather than stacking a new cap over
                // already classified separate domains. Aperture classification sees the final union.
                output.Positions.Clear(); output.Indices.Clear(); output.PatchIds.Clear();
                patchReports.Clear(); reasons.Clear(); sourceIds.Clear(); ownerIds.Clear(); totalCells = 0;
                admittedFamilies?.Clear();
                report.ExactBoundaryDomains = report.ExactBoundaryInputTriangles = report.ExactBoundaryOutputTriangles = 0;
                report.BoundedBoundaryDomains = report.BoundedBoundaryInputTriangles = report.BoundedBoundaryOutputTriangles = 0;
                report.MaximumBoundaryErrorBound = report.MaximumBoundarySampleError = 0; report.ExactContourRecoveries = 0;
                report.PlanarUnionDomains = report.PlanarUnionInputTriangles = report.PlanarUnionOutputTriangles = 0;
                report.PlanarUnionFilledHoles = report.PlanarUnionRemovedComponents = 0;
                report.MaximumPlanarUnionSupportedErrorBound = report.MaximumPlanarUnionSampleError = 0;
                report.PlanarUnionBoundedBoundaryVerticesRemoved=0;report.MaximumPlanarUnionBoundaryDisplacement=0;report.PlanarUnionBoundaryProjectedAreaChange=0;
                report.BoundedBoundaryTopologyScope=null;
                report.PlanarUnionPolicyCertifiedDomains=0;report.MaximumPlanarUnionPolicySurfaceErrorBound=0;report.MaximumPlanarUnionPolicySampleError=0;report.PlanarUnionPolicyReferenceScope=null;
            }
            foreach (var group in SelectedCoplanarDomains(patches, evidence, up, settings.Persistent.FlattenFacadeOpenings))
            {
                token.ThrowIfCancellationRequested(); var patch = MergeSelectedDomain(patches, evidence, group);
                var e = Analyze(patch, input, up, settings);
                var policy = CopyPolicy(settings);
                bool facade = Mathf.Abs(Vector3.Dot(patch.Normal, up)) < .2f && e.Height >= span;
                if (facade && settings.Persistent.FlattenFacadeOpenings)
                {
                    // Explicit finite aperture limits are required; zero disables filling rather
                    // than silently treating an entire building-scale hole as an ordinary window.
                    policy.FillSmallHoles = settings.MaximumHoleArea > 0 && settings.MaximumHoleDiameter > 0;
                    policy.MaximumHoleArea = settings.MaximumHoleArea;
                    policy.MaximumHoleDiameter = settings.MaximumHoleDiameter;
                }
                patch.Report.GeometryKind = facade ? "OpaquePersistentFacade" : "SourceSupportedEnvelopePlane";
                int firstCapturedDomain = captured == null ? 0 : captured.Count;
                var capturedParent = captured != null && (!settings.Persistent.RecoverSourceTransitions || pass == 1)
                    ? new FastPatchSnapshot(patch, input, token) : null;
                var remainingHoles = new List<float>();
                foreach (var domain in StructureProxyGridMesher.PartitionEmptyBands(patch, policy, token))
                {
                    bool captureFinal = captured != null && (!settings.Persistent.RecoverSourceTransitions || pass == 1);
                    int domainOrdinal = captureFinal ? finalDomainOrdinal++ : -1;
                    int fastPositionStart = output.Positions.Count, fastIndexStart = output.Indices.Count;
                    bool exactFast = StructureProxyExactDomain.TryEmit(domain, policy, output, token, out int corners,
                        out bool bounded, out float errorBound, out float sampledError);
                    if (exactFast || StructureProxySimpleDomain.TryEmit(domain, policy, output, token, out corners,
                            out bounded, out errorBound, out sampledError))
                    {
                        if (captureFinal)
                            captured.Add(new FastDomainSeed(domainOrdinal, pass, exactFast, domain, capturedParent, input, policy,
                                settings.Persistent.MaximumBoundedBoundarySurfaceError, output, fastPositionStart, fastIndexStart,
                                bounded, errorBound, sampledError, token));
                        if (bounded)
                        {
                            ++report.BoundedBoundaryDomains; report.BoundedBoundaryInputTriangles += domain.Faces.Count;
                            report.BoundedBoundaryOutputTriangles += corners - 2;
                            report.MaximumBoundaryErrorBound = Mathf.Max(report.MaximumBoundaryErrorBound, errorBound);
                            report.MaximumBoundarySampleError = Mathf.Max(report.MaximumBoundarySampleError, sampledError);
                        }
                        else { ++report.ExactBoundaryDomains; report.ExactBoundaryInputTriangles += domain.Faces.Count; report.ExactBoundaryOutputTriangles += corners - 2; }
                        patch.Report.OutputTriangles += corners - 2;
                        patch.Report.OriginalBoundaryVertices += corners; patch.Report.SimplifiedBoundaryVertices += corners;
                        continue;
                    }
                    int unionStart = output.Indices.Count;
                    if (StructureProxyPlanarUnion.TryEmit(domain, policy, output, token, out var union,
                        settings.Persistent.EnableBoundedBoundaryCleanup,settings.Persistent.MaximumBoundedBoundarySurfaceError))
                    {
                        int triangles = (output.Indices.Count - unionStart) / 3;
                        ++report.PlanarUnionDomains; report.PlanarUnionInputTriangles += domain.Faces.Count;
                        report.PlanarUnionOutputTriangles += triangles;
                        report.PlanarUnionFilledHoles += union.FilledHoles;
                        report.PlanarUnionRemovedComponents += union.RemovedComponents;
                        // Bounds apply to the supported source union, not intentionally filled apertures.
                        report.MaximumPlanarUnionSupportedErrorBound = Mathf.Max(report.MaximumPlanarUnionSupportedErrorBound, union.SupportedSurfaceErrorBound);
                        report.MaximumPlanarUnionSampleError = Mathf.Max(report.MaximumPlanarUnionSampleError, union.MeasuredSampleError);
                        report.PlanarUnionBoundedBoundaryVerticesRemoved+=union.BoundedBoundaryVerticesRemoved;
                        report.MaximumPlanarUnionBoundaryDisplacement=Mathf.Max(report.MaximumPlanarUnionBoundaryDisplacement,union.BoundaryDisplacementBound);
                        report.PlanarUnionBoundaryProjectedAreaChange+=union.BoundaryProjectedAreaChange;
                        if(union.HasPolicySurfaceErrorBound){
                            report.PlanarUnionPolicyCertifiedDomains++;
                            report.MaximumPlanarUnionPolicySurfaceErrorBound=Mathf.Max(report.MaximumPlanarUnionPolicySurfaceErrorBound,union.PolicySurfaceErrorBound);
                            report.MaximumPlanarUnionPolicySampleError=Mathf.Max(report.MaximumPlanarUnionPolicySampleError,union.MeasuredPolicySampleError);
                            report.PlanarUnionPolicyReferenceScope="Certified filled-policy domains only: frozen post-policy occupied caps, including approved fills.";
                            patch.Report.PolicySurfaceCertifiedDomains++;
                            patch.Report.MaximumPolicySurfaceErrorBound=Mathf.Max(patch.Report.MaximumPolicySurfaceErrorBound,union.PolicySurfaceErrorBound);
                            patch.Report.MaximumPolicySampleError=Mathf.Max(patch.Report.MaximumPolicySampleError,union.MeasuredPolicySampleError);
                            patch.Report.PolicyReferenceScope=report.PlanarUnionPolicyReferenceScope;
                            patch.Report.SourceDiagnosticScope="Per-domain source diagnostics use pre-policy source unions for filled domains and final output for no-fill opt-in domains; policy diagnostics are separate.";
                        }
                        if(union.BoundedBoundaryVerticesRemoved>0){
                            report.BoundedBoundaryTopologyScope="Individual plane caps only; no retained-neighbor seam certificate.";
                            patch.Report.BoundedBoundaryVerticesRemoved+=union.BoundedBoundaryVerticesRemoved;
                            patch.Report.BoundaryDisplacementBound=Mathf.Max(patch.Report.BoundaryDisplacementBound,union.BoundaryDisplacementBound);
                            patch.Report.BoundaryProjectedAreaChange+=union.BoundaryProjectedAreaChange;
                            if(!patch.Report.GeometryKind.EndsWith("+BoundedBoundaryApproximation",StringComparison.Ordinal))patch.Report.GeometryKind+="+BoundedBoundaryApproximation";
                        }
                        patch.Report.OutputTriangles += triangles;
                        patch.Report.FilledHoles += union.FilledHoles;
                        patch.Report.RemovedComponents += union.RemovedComponents;
                        patch.Report.OriginalBoundaryVertices += union.BoundaryVertices;
                        patch.Report.SimplifiedBoundaryVertices += union.BoundaryVertices;
                        remainingHoles.AddRange(union.EnclosedHoleAreas);
                        continue;
                    }
                    var grid = StructureProxyGridMesher.Rasterize(domain, policy, ref totalCells, token);
                    grid.ApplyPolicy(domain, policy, token);
                    remainingHoles.AddRange(grid.RemainingEnclosedHoleAreas);
                    int p0 = output.Positions.Count, i0 = output.Indices.Count, id0 = output.PatchIds.Count;
                    int interiorWorkLimit = settings.Persistent.EnableBoundedBoundaryCleanup &&
                        (!settings.Persistent.RecoverSourceTransitions || pass == 1)
                        ? (int)Math.Min(int.MaxValue, rasterRetopologyRemaining) : 0;
                    try { grid.Emit(domain, policy, output, token, interiorWorkLimit); }
                    catch (InvalidOperationException error) when (policy.ContourTolerance > 0 && settings.Persistent.ExactContourRecovery && IsContourRejection(error))
                    {
                        // Transparent exact-contour recovery: never original triangles, hulls or rectangle fallback.
                        output.Positions.RemoveRange(p0, output.Positions.Count - p0);
                        output.Indices.RemoveRange(i0, output.Indices.Count - i0);
                        output.PatchIds.RemoveRange(id0, output.PatchIds.Count - id0);
                        var exact = CopyPolicy(policy); exact.ContourTolerance = 0;
                        grid.Emit(domain, exact, output, token, interiorWorkLimit); ++report.ExactContourRecoveries;
                    }
                    rasterRetopologyRemaining = Math.Max(0, rasterRetopologyRemaining - grid.InteriorRetopologyWork);
                    if (grid.InteriorRetopologyAttempted) ++report.RasterInteriorRetopologyAttempts;
                    report.RasterInteriorRetopologyWork += grid.InteriorRetopologyWork;
                    report.RasterInteriorRetopologyRemovedVertices += grid.InteriorRetopologyRemovedVertices;
                    report.RasterInteriorRetopologySavedTriangles += grid.InteriorRetopologyRemovedVertices * 2;
                    if (grid.InteriorRetopologyRemovedVertices > 0 && !patch.Report.GeometryKind.EndsWith("+ExactInteriorRetopology", StringComparison.Ordinal))
                        patch.Report.GeometryKind += "+ExactInteriorRetopology";
                    patch.Report.OutputTriangles += (output.Indices.Count - i0) / 3;
                    patch.Report.OccupiedCells += grid.OccupiedCount; patch.Report.FilledHoles += grid.FilledHoles;
                    patch.Report.RemovedComponents += grid.RemovedComponents;
                    patch.Report.OriginalBoundaryVertices += grid.OriginalBoundaryVertices;
                    patch.Report.SimplifiedBoundaryVertices += grid.SimplifiedBoundaryVertices;
                }
                patch.Report.RemainingEnclosedHoleAreas = remainingHoles.ToArray();
                if (capturedParent != null)
                {
                    // Later sibling bands may update the same parent report. Freeze its complete
                    // pre-join/pre-assembly state before exposing any immutable diagnostic seeds.
                    var finalParent = capturedParent.WithFinalReport(patch.Report);
                    for (int i = firstCapturedDomain; i < captured.Count; i++)
                    { token.ThrowIfCancellationRequested(); captured[i] = captured[i].WithFinalParent(finalParent); }
                }
                patchReports.Add(patch.Report); reasons.Add(group.Count > 1 ? "occupied union of selected coplanar source domains before aperture policy" : evidence[group[0]].Reason);
                var sources = new HashSet<int>(); foreach (var f in patch.Faces) sources.Add(input.SourceTriangleIds[f.SourceIndex]);
                sourceIds.Add(Sorted(sources)); ownerIds.Add(Sorted(e.Owners));
                admittedFamilies?.Add(patch);
            }
            }
            for (int i = 0; i < patches.Count; ++i)
            {
                if (!evidence[i].Selected)
                {
                    omitted += patches[i].Faces.Count;
                    if (evidence[i].Protected) { ++report.OmittedProtectedPatches; report.OmittedProtectedSourceTriangles += patches[i].Faces.Count; report.OmittedProtectedSourceArea += patches[i].Report.SourceArea; }
                }
                else if (evidence[i].Protected) { ++report.ProtectedPatches; report.RetainedProtectedSourceArea += patches[i].Report.SourceArea; }
            }
            if (settings.Persistent.EnableSharedPlaneJoins && settings.Persistent.MaximumJoinDistance > 0)
                JoinBoundaries(output, patches, evidence, facePatch, bvh, settings, report, token);
            if (settings.Persistent.EnableCoarseShell)
                StructureProxyCoarseShellAssembly.Apply(input, settings, admittedFamilies, output,
                    patchReports, reasons, sourceIds, ownerIds, report, token);
            return Finish(input, output, patchReports, report, reasons, sourceIds, ownerIds, omitted, settings);
        }

        /// <summary>EXPERIMENTAL detached per-domain proposal, never called by production
        /// reconstruction. Its local proof does not certify assembly contacts or coherent-profile
        /// interfaces, so it must not replace an admitted fast cap without additional proof.
        /// The pool measures only PlanarUnion work; outputs remain detached.</summary>
        internal static bool TryImproveFastCandidate(StructureProxyBuilder.Patch domain,
            StructureProxySettings policy, StructureProxyGridMesher.Output fast, float explicitLimit,
            ref long remainingWork, CancellationToken token, out StructureProxyGridMesher.Output alternative,
            out StructureProxyPlanarUnion.Evidence proof)
        {
            token.ThrowIfCancellationRequested();
            alternative = null; proof = new StructureProxyPlanarUnion.Evidence();
            if (remainingWork <= 0 || fast.Indices.Count <= 3) return false;
            var candidatePolicy = CopyPolicy(policy);
            // Fast APIs admit only one unmodified occupied source domain. Never introduce
            // a new aperture/component policy merely because an alternative uses a union.
            candidatePolicy.FillSmallHoles = false;
            candidatePolicy.MinimumComponentArea = 0;
            // Work.Check charges its rejecting probe as well. Reserve that probe so the
            // measured total, including exhaustion, cannot exceed the optional pool.
            candidatePolicy.MaxPlaneComparisons = (int)Math.Min(int.MaxValue, remainingWork - 1);
            var candidate = new StructureProxyGridMesher.Output();
            bool valid = StructureProxyPlanarUnion.TryEmit(domain, candidatePolicy, candidate, token,
                out proof, true, explicitLimit);
            remainingWork = Math.Max(0, remainingWork - proof.WorkComparisons);
            token.ThrowIfCancellationRequested();
            if (!valid || !proof.HasGlobalSurfaceErrorBound || proof.FilledHoles != 0 ||
                proof.RemovedComponents != 0 || !Finite(proof.ErrorBound) || proof.ErrorBound > explicitLimit ||
                candidate.Indices.Count == 0 ||
                candidate.Indices.Count >= fast.Indices.Count) return false;
            alternative = candidate;
            return true;
        }

        internal static void AppendCandidate(StructureProxyGridMesher.Output candidate,
            StructureProxyGridMesher.Output output, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            int start = output.Positions.Count;
            // No cancellable operation after publication begins: cancellation can only leave
            // the whole detached candidate unpublished, never half an appended triangle list.
            output.Positions.AddRange(candidate.Positions);
            foreach (int index in candidate.Indices) output.Indices.Add(start + index);
            output.PatchIds.AddRange(candidate.PatchIds);
        }

        static Evidence Analyze(StructureProxyBuilder.Patch patch, StructureProxyInput input, Vector3 up, StructureProxySettings settings)
        {
            var e = new Evidence { Bounds = new Bounds(patch.Faces[0].A, Vector3.zero) };
            float u0 = float.MaxValue, v0 = float.MaxValue, h0 = float.MaxValue, u1 = float.MinValue, v1 = float.MinValue, h1 = float.MinValue;
            foreach (var f in patch.Faces)
            {
                e.Owners.Add(input.FaceOwners[f.SourceIndex]);
                foreach (var p in new[] { f.A, f.B, f.C })
                {
                    e.Bounds.Encapsulate(p); float u = Vector3.Dot(p, patch.U), v = Vector3.Dot(p, patch.V), h = Vector3.Dot(p, up);
                    u0 = Mathf.Min(u0, u); u1 = Mathf.Max(u1, u); v0 = Mathf.Min(v0, v); v1 = Mathf.Max(v1, v); h0 = Mathf.Min(h0, h); h1 = Mathf.Max(h1, h);
                }
            }
            foreach (var region in settings.Regions) if ((region.ProtectOpenings || region.ProtectBoundary) && region.Bounds.Intersects(e.Bounds)) e.Protected = true;
            e.SpanU = u1 - u0; e.SpanV = v1 - v0; e.Height = h1 - h0; return e;
        }

        static List<List<int>> SelectedCoplanarDomains(List<StructureProxyBuilder.Patch> patches, Evidence[] evidence, Vector3 up, bool flattenFacades)
        {
            // Equal fitted planes originate from one geometric group. Selection still happened on
            // connected components; only occupied selected support is unioned, never their bbox.
            var groups = new Dictionary<(Vector3, float), List<int>>(); var ordered = new List<List<int>>();
            for (int i = 0; i < patches.Count; ++i) if (evidence[i].Selected)
            {
                // Aperture union is a facade policy. Keep independent roof/slab domains so their
                // validated exact/bounded source caps are not replaced by raster staircases.
                if (!flattenFacades || Mathf.Abs(Vector3.Dot(patches[i].Normal, up)) >= .2f)
                { ordered.Add(new List<int> { i }); continue; }
                var key = (patches[i].Normal, patches[i].Distance);
                if (!groups.TryGetValue(key, out var group)) { group = new List<int>(); groups.Add(key, group); ordered.Add(group); }
                group.Add(i);
            }
            return ordered;
        }

        static StructureProxyBuilder.Patch MergeSelectedDomain(List<StructureProxyBuilder.Patch> patches, Evidence[] evidence, List<int> group)
        {
            int representative = group[0]; foreach (int id in group) if (evidence[id].Primary) { representative = id; break; }
            var original = patches[representative]; var merged = new StructureProxyBuilder.Patch {
                Normal = original.Normal, Distance = original.Distance, U = original.U, V = original.V };
            merged.Report.Id = original.Report.Id; merged.Report.Normal = original.Normal; merged.Report.PlaneDistance = original.Distance;
            foreach (int id in group)
            { merged.Faces.AddRange(patches[id].Faces); merged.Report.SourceArea += patches[id].Report.SourceArea; merged.Report.SourceTriangles += patches[id].Faces.Count; }
            return merged;
        }

        static List<StructureProxyBuilder.Patch> ConnectedDomains(List<StructureProxyBuilder.Patch> patches,
            StructureProxyInput input, float minimumArea, int workLimit, CancellationToken token)
        {
            var welded = MeshGeometry.WeldPositions(input.Positions, out _);
            var result = new List<StructureProxyBuilder.Patch>();
            foreach (var patch in patches)
            {
                token.ThrowIfCancellationRequested();
                if (patch.Faces.Count < 2 || patch.Report.SourceArea < minimumArea) { result.Add(patch); continue; }
                int count = patch.Faces.Count; var parent = new int[count]; for (int i = 0; i < count; ++i) parent[i] = i;
                var edges = new Dictionary<(int, int), int>();
                var support = new List<SupportEdge>();
                for (int f = 0; f < count; ++f)
                {
                    if ((f & 255) == 0) token.ThrowIfCancellationRequested();
                    int source = patch.Faces[f].SourceIndex * 3;
                    for (int k = 0; k < 3; ++k)
                    {
                        int a = welded[input.Indices[source + k]], b = welded[input.Indices[source + (k + 1) % 3]];
                        if (a == b) continue; var edge = (Math.Min(a, b), Math.Max(a, b));
                        if (edges.TryGetValue(edge, out int neighbour))
                        { int r = Root(parent, f), s = Root(parent, neighbour); if (r != s) parent[Math.Max(r, s)] = Math.Min(r, s); }
                        else { edges.Add(edge, f); support.Add(new SupportEdge { A = input.Positions[input.Indices[source + k]], B = input.Positions[input.Indices[source + (k + 1) % 3]], Face = f }); }
                    }
                }
                JoinSplitEdges(support, parent, workLimit, token);
                var components = new Dictionary<int, List<StructureProxyBuilder.Face>>();
                for (int f = 0; f < count; ++f)
                {
                    int root = Root(parent, f); if (!components.TryGetValue(root, out var component)) components.Add(root, component = new List<StructureProxyBuilder.Face>());
                    component.Add(patch.Faces[f]);
                }
                if (components.Count == 1) { result.Add(patch); continue; }
                var ordered = new List<List<StructureProxyBuilder.Face>>(components.Values);
                foreach (var component in ordered) component.Sort((a, b) => a.SourceIndex.CompareTo(b.SourceIndex));
                ordered.Sort((a, b) => a[0].SourceIndex.CompareTo(b[0].SourceIndex));
                foreach (var component in ordered)
                {
                    var domain = new StructureProxyBuilder.Patch { Normal = patch.Normal, U = patch.U, V = patch.V, Distance = patch.Distance };
                    domain.Faces.AddRange(component); domain.Report.Id = patch.Report.Id + ":connected:" + component[0].SourceIndex;
                    domain.Report.Normal = patch.Normal; domain.Report.PlaneDistance = patch.Distance;
                    domain.Report.SourceTriangles = component.Count;
                    foreach (var face in component) domain.Report.SourceArea += face.Area;
                    result.Add(domain);
                }
            }
            return result;
        }

        // Source meshes often split one wall edge at a UV seam or a floor junction. Require
        // positive-length collinear overlap, not vertex contact or merely nearby bounding boxes.
        static void JoinSplitEdges(List<SupportEdge> edges, int[] parent, int workLimit, CancellationToken token)
        {
            var evidence = new Evidence[edges.Count]; float scale = 1;
            foreach (var edge in edges) scale = Mathf.Max(scale, (edge.B - edge.A).magnitude);
            float epsilon = scale * 2e-6f;
            for (int i = 0; i < edges.Count; ++i)
            { var b = new Bounds(edges[i].A, Vector3.zero); b.Encapsulate(edges[i].B); b.Expand(epsilon * 2); evidence[i] = new Evidence { Bounds = b, Selected = true }; }
            var index = new ContactIndex(evidence, token); int comparisons = 0;
            for (int i = 0; i < edges.Count; ++i)
            {
                token.ThrowIfCancellationRequested(); var a = edges[i]; var vector = a.B - a.A; float length = vector.magnitude;
                if (length <= epsilon) continue; var direction = vector / length;
                foreach (int j in index.QueryBounds(evidence[i].Bounds, token))
                {
                    if (j <= i || Root(parent, a.Face) == Root(parent, edges[j].Face)) continue;
                    if (++comparisons > workLimit) throw new InvalidOperationException("Connected support edge-overlap work limit exceeded.");
                    var b = edges[j]; var va = b.A - a.A; var vb = b.B - a.A;
                    if (Vector3.Cross(direction, va).magnitude > epsilon || Vector3.Cross(direction, vb).magnitude > epsilon) continue;
                    float t0 = Vector3.Dot(va, direction), t1 = Vector3.Dot(vb, direction);
                    if (Mathf.Min(length, Mathf.Max(t0, t1)) - Mathf.Max(0, Mathf.Min(t0, t1)) <= epsilon) continue;
                    int r = Root(parent, a.Face), s = Root(parent, b.Face); parent[Math.Max(r, s)] = Math.Min(r, s);
                }
            }
        }

        static int Root(int[] parent, int i)
        {
            while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; }
            return i;
        }

        // Build validates the complete captured hierarchy before this mapping. Names and distant
        // ancestors never establish connectivity; mixed-owner domains cannot lend sibling identity.
        internal static int RecoveryAssemblyId(StructureProxyInput input, HashSet<int> owners)
        {
            if (owners == null || owners.Count != 1 || input?.Owners == null || input.Nodes == null) return -1;
            foreach (int owner in owners)
            {
                if (owner < 0 || owner >= input.Owners.Length) return -1;
                int node = input.Owners[owner].NodeId;
                if (node < 0 || node >= input.Nodes.Length) return -1;
                int parent = input.Nodes[node].ParentId;
                if (parent < 0 || parent >= input.Nodes.Length) return -1;
                return input.Nodes[parent].ParentId >= 0 ? parent : -1;
            }
            return -1;
        }

        static bool IsHorizontalSlab(StructureProxySourceOwner owner, Vector3 up, float span, float maximumRatio)
        {
            var dimensions = new (float size, Vector3 axis)[3]; var size = owner.LocalBounds.size;
            for (int i = 0; i < 3; ++i)
            { var axis = Vector3.zero; axis[i] = 1; dimensions[i] = (owner.LocalToCapture.MultiplyVector(axis * size[i]).magnitude, axis); }
            Array.Sort(dimensions, (a, b) => a.size.CompareTo(b.size));
            if (dimensions[1].size < span || dimensions[2].size < span || dimensions[1].size <= 0 || dimensions[0].size / dimensions[1].size > maximumRatio) return false;
            var normal = owner.LocalToCapture.inverse.transpose.MultiplyVector(dimensions[0].axis).normalized;
            return Mathf.Abs(Vector3.Dot(normal, up)) > .65f;
        }

        static bool Exterior(StructureProxyBuilder.Patch patch, TriangleBvh bvh, Vector3 up, StructureProxySettings settings,
            float distance, StructureProxyPersistentReport report, CancellationToken token)
        {
            int count = Math.Min(settings.Persistent.ExteriorSamplesPerPatch, patch.Faces.Count); bool clear = false;
            float epsilon = Mathf.Max(1e-4f, settings.PlaneDistanceTolerance + settings.CellSize * .05f);
            for (int i = 0; i < count; ++i)
            {
                token.ThrowIfCancellationRequested(); var f = patch.Faces[i * patch.Faces.Count / count]; var p = (f.A + f.B + f.C) / 3;
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    // Normal-only visibility rejects open courtyards: their opposite wall blocks
                    // both horizontal rays. Test finite upward directions from the same surface side.
                    for (int sky = 0; sky < 3; ++sky)
                    {
                        ++report.ExteriorSamples;
                        var direction = (patch.Normal * sign + up * (sky == 0 ? 0 : sky == 1 ? 1 : 4)).normalized;
                        if (bvh.Raycast(p + patch.Normal * sign * epsilon, direction, distance).triangleIndex < 0)
                        { clear = true; ++report.ExteriorClearSamples; }
                    }
                }
            }
            return clear;
        }

        static void RecoverTransitions(StructureProxyInput input, StructureProxyGridMesher.Output output, List<StructureProxyBuilder.Patch> patches,
            Evidence[] evidence, float span, float minimumArea, TriangleBvh sourceBvh, Vector3 up, float rayDistance, StructureProxySettings settings,
            StructureProxyPersistentReport report, CancellationToken token)
        {
            if (output.Indices.Count == 0) return;
            var positions = output.Positions.ToArray(); var indices = output.Indices.ToArray();
            var target = new TriangleBvh(positions, indices); var welded = MeshGeometry.WeldPositions(positions, out _);
            var byId = new Dictionary<string, int>(); for (int i = 0; i < patches.Count; ++i) byId[patches[i].Report.Id] = i;
            var uses = new Dictionary<(int, int), (SupportEdge edge, int count)>();
            for (int f = 0; f < indices.Length; f += 3)
            {
                token.ThrowIfCancellationRequested(); int patch = byId[output.PatchIds[f / 3]];
                for (int k = 0; k < 3; ++k)
                {
                    int a = indices[f + k], b = indices[f + (k + 1) % 3];
                    var key = (Math.Min(welded[a], welded[b]), Math.Max(welded[a], welded[b]));
                    if (uses.TryGetValue(key, out var use)) uses[key] = (use.edge, use.count + 1);
                    else uses.Add(key, (new SupportEdge { A = positions[a], B = positions[b], Face = patch }, 1));
                }
            }
            var boundary = new List<SupportEdge>();
            foreach (var use in uses.Values) if (use.count == 1 && evidence[use.edge.Face].Primary) boundary.Add(use.edge);
            var boxes = new Evidence[boundary.Count];
            float tolerance = settings.PlaneDistanceTolerance + settings.CellSize * .75f;
            for (int i = 0; i < boxes.Length; ++i)
            { var b = new Bounds(boundary[i].A, Vector3.zero); b.Encapsulate(boundary[i].B); b.Expand(tolerance * 2); boxes[i] = new Evidence { Bounds = b, Selected = true }; }
            var index = new ContactIndex(boxes, token); int comparisons = 0;
            float absenceTolerance = Mathf.Max(settings.CellSize * .1f, settings.PlaneDistanceTolerance * .25f);
            var diagnostics = new List<StructureProxyGapDiagnostic>();
            var componentNodes = new List<StructureProxySourceGapRecovery.Node>();
            var componentCandidates = new List<int>();
            var componentDiagnostics = new List<StructureProxyGapDiagnostic>();
            var componentMissingFaces = new List<List<StructureProxyBuilder.Face>>();
            for (int candidate = 0; candidate < patches.Count; ++candidate)
            {
                token.ThrowIfCancellationRequested(); var e = evidence[candidate]; var patch = patches[candidate];
                // Connectivity is subject to the user's configured source-component area floor too.
                if (e.Selected || !StructureProxySourceGapRecovery.EligibleArea(patch.Report.SourceArea, settings.MinimumComponentArea)) continue;
                ++report.TransitionCandidates;
                var sourceIds = new int[patch.Faces.Count]; for (int f = 0; f < sourceIds.Length; ++f) sourceIds[f] = input.SourceTriangleIds[patch.Faces[f].SourceIndex];
                var diagnostic = new StructureProxyGapDiagnostic { PatchId = patch.Report.Id, SourceTriangleIds = sourceIds,
                    Bounds = e.Bounds, SourceArea = patch.Report.SourceArea, SpanU = e.SpanU, SpanV = e.SpanV,
                    FailedPrimaryVisibility = e.Primary && !e.Exterior, Decision = "insufficient missing source support" };
                diagnostics.Add(diagnostic);
                // A detailed face already backed by the existing envelope is not a missing wall.
                double missingArea = 0; var missingFaces = new List<StructureProxyBuilder.Face>();
                foreach (var face in patch.Faces)
                {
                    token.ThrowIfCancellationRequested(); var center = (face.A + face.B + face.C) / 3;
                    if (target.FindNearest(center, absenceTolerance).triangleIndex < 0) { missingArea += face.Area; missingFaces.Add(face); }
                }
                diagnostic.MissingSampleArea = (float)missingArea;
                if (missingArea <= 0 || missingArea < patch.Report.SourceArea * .25) continue;
                var contacts = new Dictionary<int, Vector3>();
                var sourceBoundary = SourceBoundary(patch);
                foreach (var edge in sourceBoundary)
                {
                    var vector = edge.B - edge.A; float length = vector.magnitude;
                    if (length <= settings.CellSize) continue; var direction = vector / length;
                    var query = new Bounds(edge.A, Vector3.zero); query.Encapsulate(edge.B); query.Expand(tolerance * 2);
                    var intervals = new Dictionary<int, List<(float low, float high)>>();
                    foreach (int id in index.QueryBounds(query, token))
                    {
                        if (++comparisons > settings.MaxPlaneComparisons) throw new InvalidOperationException("Emitted-boundary transition contact work limit exceeded.");
                        var other = boundary[id]; if (other.Face == candidate) continue;
                        var a = other.A - edge.A; var b = other.B - edge.A;
                        if (Vector3.Cross(direction, a).magnitude > tolerance || Vector3.Cross(direction, b).magnitude > tolerance) continue;
                        float ta = Vector3.Dot(a, direction), tb = Vector3.Dot(b, direction);
                        float low = Mathf.Max(0, Mathf.Min(ta, tb)), high = Mathf.Min(length, Mathf.Max(ta, tb));
                        if (high <= low) continue;
                        if (!intervals.TryGetValue(other.Face, out var list)) intervals.Add(other.Face, list = new List<(float, float)>());
                        list.Add((low, high));
                    }
                    foreach (var pair in intervals)
                    {
                        pair.Value.Sort((a, b) => a.low.CompareTo(b.low)); float total = 0, first = pair.Value[0].low, last = pair.Value[0].high;
                        foreach (var interval in pair.Value)
                        { if (interval.low > last) { total += last - first; first = interval.low; last = interval.high; } else last = Mathf.Max(last, interval.high); }
                        total += last - first;
                        if (total >= Mathf.Max(settings.CellSize, Mathf.Min(length * .2f, span * .1f)))
                        { contacts[pair.Key] = edge.A + direction * ((first + last) * .5f); ++report.TransitionBoundaryContacts; }
                    }
                }
                var keys = new List<int>(contacts.Keys); keys.Sort();
                diagnostic.ContactPatchIds = new string[keys.Count]; diagnostic.ContactPoints = new Vector3[keys.Count];
                for (int k = 0; k < keys.Count; ++k) { diagnostic.ContactPatchIds[k] = patches[keys[k]].Report.Id; diagnostic.ContactPoints[k] = contacts[keys[k]]; }
                diagnostic.Decision = keys.Count < 2 ? "fewer than two positive-length primary-boundary contacts" : "contacts are coplanar or insufficiently separated";
                var node = new StructureProxySourceGapRecovery.Node { AssemblyId = RecoveryAssemblyId(input, e.Owners) };
                foreach (var edge in sourceBoundary) node.Edges.Add((edge.A, edge.B));
                foreach (var contact in contacts) node.Anchors.Add(contact.Key, contact.Value);
                foreach (int owner in e.Owners) node.Owners.Add(owner);
                componentNodes.Add(node); componentCandidates.Add(candidate); componentDiagnostics.Add(diagnostic); componentMissingFaces.Add(missingFaces);
            }
            // Anchors are exclusively from the initially emitted primary boundary snapshot above.
            // Nodes have independent positive missing/exterior evidence; recovered nodes never become anchors.
            float sourceSeamTolerance = Mathf.Min(1e-4f, settings.PlaneDistanceTolerance);
            Func<int, int, bool> distinctPlanes = (a, b) => {
                var p = patches[a]; var q = patches[b]; float dot = Vector3.Dot(p.Normal, q.Normal);
                return Mathf.Abs(dot) < .99999f || Mathf.Abs(p.Distance - (dot < 0 ? -q.Distance : q.Distance)) > settings.PlaneDistanceTolerance;
            };
            var preliminarySupport = StructureProxySourceGapRecovery.Supported(componentNodes, sourceSeamTolerance,
                absenceTolerance * 2, settings.MaxPlaneComparisons, distinctPlanes, token, out bool preliminaryExhausted, out var preliminaryWork);
            if (preliminaryExhausted) ++report.TransitionComponentWorkExhausted;
            for (int i = 0; i < componentNodes.Count; ++i)
            {
                token.ThrowIfCancellationRequested();
                componentNodes[i].Enabled = preliminarySupport[i];
                if (!preliminarySupport[i] || !settings.Persistent.RequireExteriorEvidence) continue;
                var diagnostic = componentDiagnostics[i];
                foreach (var face in componentMissingFaces[i])
                {
                    token.ThrowIfCancellationRequested(); var center = (face.A + face.B + face.C) / 3;
                    if (ObservedExterior(center, face.Normal, up, sourceBvh, rayDistance, settings.CellSize, token))
                        diagnostic.ObservedMissingSampleArea += face.Area;
                }
                if (diagnostic.ObservedMissingSampleArea >= diagnostic.MissingSampleArea * .5f) continue;
                componentNodes[i].Enabled = false;
                diagnostic.Decision = "less than half of missing connected support has positive exterior observation";
                ++report.RejectedRecoveryVisibility;
            }
            // Failed visibility can split components; never propagate through rejected connectors.
            var componentSupport = StructureProxySourceGapRecovery.Supported(componentNodes, sourceSeamTolerance,
                absenceTolerance * 2, settings.MaxPlaneComparisons, distinctPlanes, token, out bool finalExhausted, out var finalWork);
            report.TransitionComponentWork = new[] { preliminaryWork, finalWork };
            if (finalExhausted) ++report.TransitionComponentWorkExhausted;
            for (int i = 0; i < componentNodes.Count; ++i)
            {
                token.ThrowIfCancellationRequested(); if (!componentSupport[i]) continue;
                int candidate = componentCandidates[i]; var e = evidence[candidate]; var patch = patches[candidate];
                var diagnostic = componentDiagnostics[i];
                // Narrow proven connectors establish connectivity only; original emission thresholds stay unchanged.
                if (patch.Report.SourceArea < minimumArea || diagnostic.MissingSampleArea < minimumArea * .5f ||
                    Mathf.Max(e.SpanU, e.SpanV) < Mathf.Max(settings.CellSize * 2, span * .2f) ||
                    (settings.Persistent.RequireExteriorEvidence && diagnostic.ObservedMissingSampleArea < minimumArea)) continue;
                diagnostic.Decision = "admitted source-supported connected boundary gap";
                e.Selected = true; e.Reason = "source-supported missing component contacting two initial primary boundaries";
                ++report.RecoveredTransitionPatches; report.RecoveredMissingSourceArea += diagnostic.MissingSampleArea;
            }
            report.GapDiagnostics = diagnostics.ToArray();
        }

        static bool ObservedExterior(Vector3 point, Vector3 normal, Vector3 up, TriangleBvh source,
            float distance, float cellSize, CancellationToken token)
        {
            var axis = Mathf.Abs(Vector3.Dot(normal, up)) < .9f ? up : Mathf.Abs(normal.x) < .9f ? Vector3.right : Vector3.forward;
            var u = Vector3.Cross(axis, normal).normalized; var v = Vector3.Cross(normal, u).normalized;
            float offset = Mathf.Max(1e-4f, cellSize * .001f);
            for (int a = -1; a <= 1; ++a) for (int b = -1; b <= 1; ++b)
            {
                token.ThrowIfCancellationRequested(); var direction = (normal + u * (a * 2) + v * (b * 2)).normalized;
                if (source.Raycast(point + direction * offset, direction, distance).triangleIndex < 0) return true;
            }
            return false;
        }

        static List<SupportEdge> SourceBoundary(StructureProxyBuilder.Patch patch)
        {
            var vertices = new Dictionary<Vector3, int>(); var points = new List<Vector3>(); var edges = new Dictionary<(int, int), EdgeUse>();
            foreach (var face in patch.Faces)
            {
                var triangle = new int[3]; var v = new[] { face.A, face.B, face.C };
                for (int k = 0; k < 3; ++k) { if (!vertices.TryGetValue(v[k], out int id)) { id = points.Count; points.Add(v[k]); vertices.Add(v[k], id); } triangle[k] = id; }
                for (int k = 0; k < 3; ++k)
                {
                    int a = triangle[k], b = triangle[(k + 1) % 3]; var key = (Math.Min(a, b), Math.Max(a, b));
                    if (edges.TryGetValue(key, out var edge)) { ++edge.Count; edges[key] = edge; }
                    else edges.Add(key, new EdgeUse { First = a, Second = b, Count = 1 });
                }
            }
            var result = new List<SupportEdge>(); foreach (var edge in edges.Values) if (edge.Count == 1)
                result.Add(new SupportEdge { A = points[edge.First], B = points[edge.Second] });
            return result;
        }

        static void JoinBoundaries(StructureProxyGridMesher.Output output, List<StructureProxyBuilder.Patch> patches,
            Evidence[] evidence, int[] facePatch, TriangleBvh bvh, StructureProxySettings settings,
            StructureProxyPersistentReport report, CancellationToken token)
        {
            var byId = new Dictionary<string, int>(); for (int i = 0; i < patches.Count; ++i) byId[patches[i].Report.Id] = i;
            var edges = new Dictionary<(int, int), int>(); var owner = new int[output.Positions.Count];
            var incident = new List<int>[output.Positions.Count];
            for (int i = 0; i < output.Indices.Count; i += 3)
            {
                int patch = byId[output.PatchIds[i / 3]];
                for (int k = 0; k < 3; ++k)
                {
                    int a = output.Indices[i + k], b = output.Indices[i + (k + 1) % 3]; owner[a] = patch;
                    if (incident[a] == null) incident[a] = new List<int>(); incident[a].Add(i);
                    var key = (Math.Min(a, b), Math.Max(a, b)); edges.TryGetValue(key, out int count); edges[key] = count + 1;
                }
            }
            var boundary = new SortedSet<int>(); foreach (var edge in edges) if (edge.Value == 1) { boundary.Add(edge.Key.Item1); boundary.Add(edge.Key.Item2); }
            int comparisons = 0; float reach = settings.Persistent.MaximumJoinDistance;
            var contacts = new ContactIndex(evidence, token);
            foreach (int vertex in boundary)
            {
                token.ThrowIfCancellationRequested(); var p = output.Positions[vertex]; bool protect = false;
                foreach (var region in settings.Regions) if ((region.ProtectOpenings || region.ProtectBoundary) && region.Bounds.Contains(p)) protect = true;
                if (protect) continue;
                int own = owner[vertex]; var constraints = new List<StructureProxyBuilder.Patch> { patches[own] };
                foreach (int j in contacts.Query(p, reach * reach, token))
                {
                    if (!evidence[j].Selected || j == own) continue;
                    if (++comparisons > settings.MaxPlaneComparisons) throw new InvalidOperationException("Persistent plane-join work limit exceeded.");
                    var candidate = patches[j]; if (evidence[j].Bounds.SqrDistance(p) > reach * reach || Mathf.Abs(Vector3.Dot(candidate.Normal, p) - candidate.Distance) > reach || Mathf.Abs(Vector3.Dot(candidate.Normal, patches[own].Normal)) > .99999f) continue;
                    var query = p + candidate.Normal * (candidate.Distance - Vector3.Dot(candidate.Normal, p));
                    var hit = bvh.FindNearest(query, Mathf.Max(settings.CellSize, settings.PlaneDistanceTolerance));
                    if (hit.triangleIndex >= 0 && facePatch[hit.triangleIndex] == j) constraints.Add(candidate);
                    if (constraints.Count == 6) break;
                }
                if (constraints.Count < 2) continue;
                Vector3 solved = ClosestIntersection(p, constraints); float movement = Vector3.Distance(p, solved), residual = 0;
                foreach (var plane in constraints) residual = Mathf.Max(residual, Mathf.Abs(Vector3.Dot(plane.Normal, solved) - plane.Distance));
                if (!Finite(movement) || movement > reach || residual > settings.Persistent.MaximumJoinResidual) { ++report.RejectedJoinVertices; continue; }
                bool valid = true; output.Positions[vertex] = solved;
                foreach (int face in incident[vertex])
                {
                    var a = output.Positions[output.Indices[face]]; var b = output.Positions[output.Indices[face + 1]]; var c = output.Positions[output.Indices[face + 2]];
                    if (Vector3.Dot(Vector3.Cross(b - a, c - a), patches[own].Normal) <= 1e-10f) { valid = false; break; }
                }
                if (!valid) { output.Positions[vertex] = p; ++report.RejectedJoinVertices; continue; }
                ++report.AcceptedJoinVertices; report.MaximumJoinDisplacement = Mathf.Max(report.MaximumJoinDisplacement, movement); report.MaximumJoinResidual = Mathf.Max(report.MaximumJoinResidual, residual);
            }
        }

        // Anchored regularized normal equations compute the nearest constrained displacement.
        // Rank-deficient line/plane systems retain their unconstrained coordinates. Hard residual
        // and displacement checks above reject ill-conditioned or incompatible intersections.
        static Vector3 ClosestIntersection(Vector3 point, List<StructureProxyBuilder.Patch> planes)
        {
            var m = new double[3, 4];
            foreach (var plane in planes)
            {
                var n = plane.Normal; double rhs = plane.Distance - ((double)n.x * point.x + (double)n.y * point.y + (double)n.z * point.z);
                for (int a = 0; a < 3; ++a) { m[a, 3] += n[a] * rhs; for (int b = 0; b < 3; ++b) m[a, b] += (double)n[a] * n[b]; }
            }
            for (int i = 0; i < 3; ++i) m[i, i] += 1e-10;
            for (int c = 0; c < 3; ++c)
            {
                int pivot = c; for (int r = c + 1; r < 3; ++r) if (Math.Abs(m[r, c]) > Math.Abs(m[pivot, c])) pivot = r;
                for (int k = c; k < 4; ++k) { double swap = m[c, k]; m[c, k] = m[pivot, k]; m[pivot, k] = swap; }
                double divisor = m[c, c]; for (int k = c; k < 4; ++k) m[c, k] /= divisor;
                for (int r = 0; r < 3; ++r) if (r != c) { double factor = m[r, c]; for (int k = c; k < 4; ++k) m[r, k] -= factor * m[c, k]; }
            }
            return point + new Vector3((float)m[0, 3], (float)m[1, 3], (float)m[2, 3]);
        }

        static StructureProxyResult Finish(StructureProxyInput input, StructureProxyGridMesher.Output output,
            List<StructureProxyPatchReport> patches, StructureProxyPersistentReport evidence, List<string> reasons,
            List<int[]> sources, List<int[]> owners, int omitted, StructureProxySettings settings)
        {
            evidence.PatchReasons = reasons.ToArray(); evidence.PatchSourceTriangleIds = sources.ToArray(); evidence.PatchOwnerIds = owners.ToArray();
            evidence.Warnings = new[] { "Exterior visibility is sampled, not a full coverage certificate.", "Exact contour recovery is reported; no hull or source-triangle fallback is used.", "Protection constrains filling and joins; it does not preserve all source geometry. Omitted protected support is reported using conservative patch-bounds overlap, not clipped area.", "No automatic semantic rupture mask or globally watertight guarantee is inferred." };
            if(evidence.PlanarUnionBoundedBoundaryVerticesRemoved>0){
                var warnings=new List<string>(evidence.Warnings){"Experimental bounded boundary cleanup certifies displacement and topology within each plane cap only. Unprotected shared edges may move; cross-patch seams and contacts are not certified."};
                evidence.Warnings=warnings.ToArray();
            }
            if(evidence.PlanarUnionPolicyCertifiedDomains>0){
                var warnings=new List<string>(evidence.Warnings){"Policy-surface bounds compare against the frozen surface after approved hole filling, not the original source surface. Original hole footprints are conservatively protected; source and policy diagnostics are separate."};
                evidence.Warnings=warnings.ToArray();
            }
            int filled = 0; foreach (var patch in patches) filled += patch.FilledHoles;
            return new StructureProxyResult { Positions = output.Positions.ToArray(), Indices = output.Indices.ToArray(), TrianglePatchIds = output.PatchIds.ToArray(),
                Patches = patches.ToArray(), SourceTriangles = input.Indices.Length / 3, OmittedTriangles = omitted, FilledHoles = filled,
                BudgetExceeded = output.Indices.Count / 3 > settings.MaxTriangleCount, PersistentEvidence = evidence };
        }

        static StructureProxySettings CopyPolicy(StructureProxySettings s) => new StructureProxySettings {
            CellSize = s.CellSize, ContourTolerance = s.ContourTolerance, PlaneDistanceTolerance = s.PlaneDistanceTolerance,
            PlaneAngleDegrees = s.PlaneAngleDegrees, MinimumComponentArea = s.MinimumComponentArea, FillSmallHoles = s.FillSmallHoles,
            MaximumHoleArea = s.MaximumHoleArea, MaximumHoleDiameter = s.MaximumHoleDiameter, ExtrusionDepth = s.ExtrusionDepth,
            MaxGridCells = s.MaxGridCells, MaxTotalGridCells = s.MaxTotalGridCells, MaxTriangleCount = s.MaxTriangleCount,
            MaxPlaneComparisons = s.MaxPlaneComparisons, SampleVisibility = s.SampleVisibility, CullOccludedPatches = s.CullOccludedPatches,
            MaximumThicknessProbe = s.MaximumThicknessProbe, Regions = s.Regions };
        static bool IsContourRejection(Exception error) => error.Message.StartsWith("Simplified contours", StringComparison.Ordinal) ||
            error.Message.StartsWith("Contour simplification", StringComparison.Ordinal) || error.Message.StartsWith("Contour orientation", StringComparison.Ordinal) ||
            error.Message.StartsWith("Contour slab", StringComparison.Ordinal) || error.Message.StartsWith("Degenerate or flipped contour", StringComparison.Ordinal) ||
            error.Message.StartsWith("Contour cap area", StringComparison.Ordinal);
        static int[] Sorted(HashSet<int> values) { var result = new int[values.Count]; values.CopyTo(result); Array.Sort(result); return result; }
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        internal static void ValidateInput(StructureProxyInput input, CancellationToken token = default)
        {
            if (input == null || input.Positions == null || input.Indices == null || input.Indices.Length % 3 != 0) throw new ArgumentException("Persistent capture geometry is missing or malformed.");
            int faces = input.Indices.Length / 3;
            if (input.FaceOwners == null || input.FaceOwners.Length != faces || input.FaceMaterials == null || input.FaceMaterials.Length != faces ||
                input.SourceTriangleIds == null || input.SourceTriangleIds.Length != faces || input.Owners == null || input.Nodes == null)
                throw new ArgumentException("Persistent capture provenance is missing or malformed; it cannot be inferred after filtering.");
            if (!Finite(input.Up.x) || !Finite(input.Up.y) || !Finite(input.Up.z) || input.Up.sqrMagnitude < 1e-12f) throw new ArgumentException("Persistent capture Up is invalid.");
            foreach (var p in input.Positions) if (!Finite(p.x) || !Finite(p.y) || !Finite(p.z)) throw new ArgumentException("Nonfinite capture position.");
            foreach (int index in input.Indices) if (index < 0 || index >= input.Positions.Length) throw new ArgumentException("Capture index outside positions.");
            var original = new HashSet<int>();
            for (int f = 0; f < faces; ++f)
            {
                if ((f & 1023) == 0) token.ThrowIfCancellationRequested();
                if (input.FaceOwners[f] < 0 || input.FaceOwners[f] >= input.Owners.Length || input.FaceMaterials[f] < -1 || input.SourceTriangleIds[f] < 0 || !original.Add(input.SourceTriangleIds[f]))
                    throw new ArgumentException("Invalid or duplicate capture provenance identifiers.");
            }
            foreach (var owner in input.Owners)
            {
                if (owner.NodeId < 0 || owner.NodeId >= input.Nodes.Length) throw new ArgumentException("Owner node outside captured hierarchy.");
                var b = owner.LocalBounds; for (int i = 0; i < 3; ++i) if (!Finite(b.center[i]) || !Finite(b.size[i]) || b.size[i] < 0) throw new ArgumentException("Invalid owner-local bounds.");
                for (int i = 0; i < 16; ++i) if (!Finite(owner.LocalToCapture[i])) throw new ArgumentException("Nonfinite owner transform.");
            }
            for (int i = 0; i < input.Nodes.Length; ++i)
            {
                token.ThrowIfCancellationRequested(); int cursor = i, depth = 0;
                while (cursor != -1) { if (cursor < 0 || cursor >= input.Nodes.Length || ++depth > input.Nodes.Length) throw new ArgumentException("Invalid or cyclic captured hierarchy."); cursor = input.Nodes[cursor].ParentId; }
            }
        }
    }
}
