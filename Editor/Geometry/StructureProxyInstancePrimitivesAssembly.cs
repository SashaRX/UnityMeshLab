using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class StructureProxyInstancePrimitiveAssemblyResult
    {
        internal StructureProxyResult Result;
        internal int AddedOwners, RejectedRepresentedOwners, RejectedOverlapOwners, RejectedInteriorOwners,
            RejectedRoleOwners, RejectedProtectedOwners, RejectedMissingProvenance;
        internal readonly List<string> Decisions = new List<string>();
    }

    /// <summary>Conservative omitted-owner or proven disjoint partial-domain supplementation. Returns a new result when supplemented;
    /// the primary result is never edited or partially deleted. The detached source and bake donors remain untouched.</summary>
    internal static class StructureProxyInstancePrimitiveAssembly
    {
        internal const int Revision = 12;
        internal static StructureProxyInstancePrimitiveAssemblyResult Supplement(StructureProxyInput input,
            StructureProxyResult primary, StructureProxyInstancePrimitiveResult candidates,
            StructureProxySettings settings, CancellationToken token = default)
            => SupplementCore(input, primary, candidates, settings, token, false);

        // Diagnostic enumeration only: retain the complete proved profile even when its admission
        // exceeds the limit. Settings, final BudgetExceeded and the publication gate are unchanged.
        // Production reconstruction must continue to call Supplement, never this entry point.
        internal static StructureProxyInstancePrimitiveAssemblyResult SupplementDiagnosticDeferredBudget(StructureProxyInput input,
            StructureProxyResult primary, StructureProxyInstancePrimitiveResult candidates,
            StructureProxySettings settings, CancellationToken token = default)
            => SupplementCore(input, primary, candidates, settings, token, true);

        static StructureProxyInstancePrimitiveAssemblyResult SupplementCore(StructureProxyInput input,
            StructureProxyResult primary, StructureProxyInstancePrimitiveResult candidates,
            StructureProxySettings settings, CancellationToken token, bool deferProfileBudgetAdmission)
        {
            if (input == null || primary == null || candidates == null || settings == null)
                throw new ArgumentNullException(nameof(input));
            token.ThrowIfCancellationRequested();
            var report = new StructureProxyInstancePrimitiveAssemblyResult { Result = primary };
            if (candidates.Candidates.Count == 0) return report;
            var evidence = primary.PersistentEvidence;
            if (evidence?.PatchOwnerIds == null || primary.Patches == null ||
                evidence.PatchOwnerIds.Length != primary.Patches.Length || evidence.PatchSourceTriangleIds == null ||
                evidence.PatchSourceTriangleIds.Length != primary.Patches.Length || evidence.PatchReasons == null ||
                evidence.PatchReasons.Length != primary.Patches.Length)
            {
                report.RejectedMissingProvenance = candidates.Candidates.Count;
                report.Decisions.Add("No primitive supplementation: primary owner attribution is unavailable.");
                return report;
            }
            var represented = new HashSet<int>();
            for (int i = 0; i < primary.Patches.Length; i++)
                if (primary.Patches[i].OutputTriangles > 0 && evidence.PatchOwnerIds[i] != null)
                    foreach (int owner in evidence.PatchOwnerIds[i]) represented.Add(owner);
            int omittedTriangles = primary.OmittedTriangles;
            var positions = new List<Vector3>(primary.Positions);
            var indices = new List<int>(primary.Indices);
            var patchIds = new List<string>(primary.TrianglePatchIds);
            var patches = new List<StructureProxyPatchReport>(primary.Patches);
            var owners = new List<int[]>(evidence.PatchOwnerIds);
            var sources = new List<int[]>(evidence.PatchSourceTriangleIds);
            var reasons = new List<string>(evidence.PatchReasons);
            var bounds = BoundsOf(input.Positions);
            float rayLength = Mathf.Max(bounds.size.magnitude * 2, .001f);
            float epsilon = Mathf.Max(bounds.size.magnitude * .00001f, .000001f);
            var sourceBvh = new TriangleBvh(input.Positions, input.Indices);
            // Panels see the final structural/profile proxy, regardless of owner or input order.
            var orderedCandidates = new List<StructureProxyInstancePrimitiveCandidate>();
            foreach (var c in candidates.Candidates) if (!StructureProxyThinPanel.IsCandidate(c)) orderedCandidates.Add(c);
            foreach (var c in candidates.Candidates) if (StructureProxyThinPanel.IsCandidate(c)) orderedCandidates.Add(c);
            foreach (var originalCandidate in orderedCandidates)
            {
                token.ThrowIfCancellationRequested();
                var candidate = originalCandidate;
                if (StructureProxyThinPanel.IsCandidate(candidate) && !StructureProxyThinPanel.Validate(candidate, input, settings, token)) {
                    report.RejectedMissingProvenance++;
                    report.Decisions.Add("Owner " + candidate.OwnerId + ": rejected: invalid source-backed panel geometry, provenance or disabled opt-in");
                    continue;
                }
                if (represented.Contains(candidate.OwnerId) && candidate.MeasuredParts != null) {
                    candidate = DisjointParts(input, primary, candidate, settings, positions, indices, sourceBvh, rayLength, epsilon, token, report.Decisions, deferProfileBudgetAdmission);
                    if (candidate == null) {
                        report.RejectedRepresentedOwners++;
                        report.Decisions.Add("Owner " + originalCandidate.OwnerId + ": no independently validated unrepresented structural parts");
                        continue;
                    }
                }
                string reason = null;
                bool partial = represented.Contains(candidate.OwnerId) && UnrepresentedParts(input, primary, candidate);
                if (represented.Contains(candidate.OwnerId) && !partial)
                { report.RejectedRepresentedOwners++; reason = "already represented, including mixed-owner primary patches"; }
                else if (candidate.StructuralRole != "SubstantialVerticalSupport" && candidate.StructuralRole != "HorizontalSlab" &&
                    candidate.StructuralRole != "MeasuredStructuralAssembly" && !candidate.IsSourceBackedPanel)
                { report.RejectedRoleOwners++; reason = "not a substantial support or slab"; }
                else if (Protected(candidate, settings.Regions))
                { report.RejectedProtectedOwners++; reason = "protected/excluded region intersects owner"; }
                else if (candidate.IsSourceBackedPanel ? OverlapsAnyFacing(candidate, positions, indices, epsilon, token) :
                    Overlaps(candidate, positions, indices, epsilon, token))
                { report.RejectedOverlapOwners++; reason = candidate.IsSourceBackedPanel
                    ? "coplanar retained-surface overlap" : "same-facing coplanar primary overlap"; }
                else if (!Exterior(candidate, input, sourceBvh, rayLength, token))
                { report.RejectedInteriorOwners++; reason = "no positive per-instance exterior evidence"; }
                else if (candidate.IsSourceBackedPanel && StructureProxyThinPanel.CoveredByRetainedSurface(candidate, positions, indices,
                    StructureProxyThinPanel.BackingAllowance(settings), token))
                { report.RejectedRepresentedOwners++; reason = "panel already covered within enabled surface error by one same-facing retained triangle or convex adjacent pair"; }
                else if (candidate.IsSourceBackedPanel && !StructureProxyThinPanel.ProxyVisible(candidate, positions, indices, epsilon, token))
                { report.RejectedInteriorOwners++; reason = "retained proxy occludes measured panel footprint"; }
                if (reason != null) { report.Decisions.Add("Owner " + candidate.OwnerId + ": rejected: " + reason); continue; }
                string id = "instance-primitive-owner-" + candidate.OwnerId;
                int offset = positions.Count;
                positions.AddRange(candidate.Positions);
                foreach (int index in candidate.Indices) indices.Add(index + offset);
                for (int f = 0; f < candidate.Indices.Length; f += 3)
                {
                    string faceId = id + ":face:" + f / 3;
                    patchIds.Add(faceId);
                    var a = candidate.Positions[candidate.Indices[f]];
                    var b = candidate.Positions[candidate.Indices[f + 1]];
                    var c = candidate.Positions[candidate.Indices[f + 2]];
                    var cross = Vector3.Cross(b - a, c - a); var normal = cross.normalized;
                    var faceInputs = candidate.TriangleInputTriangleIndices != null ? candidate.TriangleInputTriangleIndices[f / 3] : candidate.InputTriangleIndices;
                    var faceSources = new int[faceInputs.Length];
                    for (int i = 0; i < faceInputs.Length; i++) faceSources[i] = input.SourceTriangleIds != null ? input.SourceTriangleIds[faceInputs[i]] : faceInputs[i];
                    patches.Add(new StructureProxyPatchReport { Id = faceId, GeometryKind = candidate.Kind + ":" + candidate.StructuralRole,
                        Normal = normal, PlaneDistance = Vector3.Dot(normal, a), SourceArea = cross.magnitude * .5f,
                        SourceTriangles = faceInputs.Length, OutputTriangles = 1 });
                    owners.Add(new[] { candidate.OwnerId }); sources.Add(faceSources);
                    reasons.Add(candidate.IsSourceBackedPanel
                        ? "Measured planar quad with exact captured footprint, one-to-one source-face provenance, both-face exterior evidence and no retained-proxy projected occlusion."
                        : partial
                        ? "Validated measured structural parts with disjoint source-face attribution; positive per-instance exterior evidence; no same-facing primary overlap."
                        : "Validated measured primitive for wholly omitted owner; positive per-instance exterior evidence; no same-facing primary overlap.");
                }
                represented.Add(candidate.OwnerId); report.AddedOwners++;
                report.Decisions.Add("Owner " + candidate.OwnerId + ": supplemented " + candidate.StructuralRole +
                    (candidate.HasMeasuredProfile ? " (coherent measured profile with atomic support-cap replacement)" :
                        partial ? " (disjoint source parts)" : ""));
                omittedTriangles = Mathf.Max(0, omittedTriangles - candidate.InputTriangleIndices.Length);
            }
            token.ThrowIfCancellationRequested();
            if (report.AddedOwners == 0) return report;
            var assembledEvidence = CopyEvidence(evidence);
            assembledEvidence.PatchOwnerIds = owners.ToArray(); assembledEvidence.PatchSourceTriangleIds = sources.ToArray();
            assembledEvidence.PatchReasons = reasons.ToArray();
            var warnings = new List<string>(evidence.Warnings ?? Array.Empty<string>());
            warnings.AddRange(report.Decisions); assembledEvidence.Warnings = warnings.ToArray();
            report.Result = new StructureProxyResult { Positions = positions.ToArray(), Indices = indices.ToArray(),
                TrianglePatchIds = patchIds.ToArray(), Patches = patches.ToArray(), SourceTriangles = primary.SourceTriangles,
                OmittedTriangles = omittedTriangles, FilledHoles = primary.FilledHoles,
                BudgetExceeded = indices.Count / 3 > settings.MaxTriangleCount, PersistentEvidence = assembledEvidence };
            return report;
        }

        static StructureProxyInstancePrimitiveCandidate DisjointParts(StructureProxyInput input, StructureProxyResult primary,
            StructureProxyInstancePrimitiveCandidate owner, StructureProxySettings settings, List<Vector3> existingPositions,
            List<int> existingIndices, TriangleBvh source, float rayLength, float epsilon, CancellationToken token, List<string> decisions, bool deferProfileBudgetAdmission)
        {
            var coherent = CoherentProfile(input, primary, owner, settings, existingPositions, existingIndices,
                source, rayLength, epsilon, token, deferProfileBudgetAdmission, out string profileReason);
            if (coherent != null) return coherent;
            decisions.Add("Owner " + owner.OwnerId + ": coherent measured profile rejected: " + profileReason + "; trying disjoint source parts.");
            var positions = new List<Vector3>(); var normals = new List<Vector3>(); var indices = new List<int>();
            var faces = new SortedSet<int>(); var triangleFaces = new List<int[]>();
            float captureBound = owner.SampledCaptureSurfaceErrorUpperBound;
            var representedSources = new HashSet<int>();
            for (int i = 0; i < primary.Patches.Length; i++)
                if (primary.Patches[i].OutputTriangles > 0 && primary.PersistentEvidence.PatchSourceTriangleIds[i] != null)
                    foreach (int id in primary.PersistentEvidence.PatchSourceTriangleIds[i]) representedSources.Add(id);
            var occupiedPositions = new List<Vector3>(existingPositions); var occupiedIndices = new List<int>(existingIndices);
            foreach (var part in owner.MeasuredParts)
            {
                token.ThrowIfCancellationRequested();
                var choices = new List<StructureProxyInstancePrimitiveCandidate>();
                if (UnrepresentedParts(input, primary, part)) choices.Add(part);
                else choices.AddRange(OpenSurfaceCandidates(input, part, representedSources, settings, source, epsilon, token));
                foreach (var choice in choices)
                {
                    if (!UnrepresentedParts(input, primary, choice) || Protected(choice, settings.Regions) ||
                        (choice.HasContinuousSurfaceErrorBound
                            ? OverlapsAnyFacing(choice, occupiedPositions, occupiedIndices, epsilon, token)
                            : Overlaps(choice, occupiedPositions, occupiedIndices, epsilon, token)) || !Exterior(choice, input, source, rayLength, token)) continue;
                    int offset = positions.Count; positions.AddRange(choice.Positions); normals.AddRange(choice.Normals);
                    foreach (int index in choice.Indices) indices.Add(index + offset);
                    for (int f = 0; f < choice.Indices.Length; f += 3)
                        triangleFaces.Add(choice.TriangleInputTriangleIndices == null
                            ? choice.InputTriangleIndices : choice.TriangleInputTriangleIndices[f / 3]);
                    int occupiedOffset = occupiedPositions.Count; occupiedPositions.AddRange(choice.Positions);
                    foreach (int index in choice.Indices) occupiedIndices.Add(index + occupiedOffset);
                    foreach (int face in choice.InputTriangleIndices) { faces.Add(face); representedSources.Add(input.SourceTriangleIds[face]); }
                    captureBound = Mathf.Max(captureBound, choice.HasContinuousSurfaceErrorBound
                        ? choice.ContinuousSurfaceErrorUpperBound : choice.SampledCaptureSurfaceErrorUpperBound);
                }
            }
            if (indices.Count == 0) return null;
            var attributed = new int[faces.Count]; faces.CopyTo(attributed);
            var sourceIds = new int[attributed.Length]; for (int i = 0; i < attributed.Length; i++) sourceIds[i] = input.SourceTriangleIds[attributed[i]];
            return new StructureProxyInstancePrimitiveCandidate { OwnerId = owner.OwnerId, Kind = owner.Kind,
                StructuralRole = owner.StructuralRole, TemplateIdentity = owner.TemplateIdentity,
                Positions = positions.ToArray(), Normals = normals.ToArray(), Indices = indices.ToArray(),
                InputTriangleIndices = attributed, SourceTriangleIds = sourceIds, TriangleInputTriangleIndices = triangleFaces.ToArray(),
                RelativeSurfaceError = owner.RelativeSurfaceError, RelativeAreaError = owner.RelativeAreaError,
                SampledCaptureSurfaceErrorUpperBound = captureBound };
        }

        // Build the replacement privately. No accepted support loses a cap unless the
        // entire source-derived profile and every replacement support pass together.
        static StructureProxyInstancePrimitiveCandidate CoherentProfile(StructureProxyInput input, StructureProxyResult primary,
            StructureProxyInstancePrimitiveCandidate owner, StructureProxySettings settings, List<Vector3> existingPositions,
            List<int> existingIndices, TriangleBvh source, float rayLength, float epsilon, CancellationToken token, bool deferProfileBudgetAdmission, out string reason)
        {
            reason = "no measured slab";
            bool hasSlab = false;
            foreach (var part in owner.MeasuredParts) hasSlab |= part.IsMeasuredSlab;
            if (!hasSlab) return null;
            var supports = new List<StructureProxyInstancePrimitiveCandidate>();
            var occupiedPositions = new List<Vector3>(existingPositions); var occupiedIndices = new List<int>(existingIndices);
            foreach (var part in owner.MeasuredParts) {
                token.ThrowIfCancellationRequested();
                if (part.IsMeasuredSlab || !UnrepresentedParts(input, primary, part) || Protected(part, settings.Regions) ||
                    Overlaps(part, occupiedPositions, occupiedIndices, epsilon, token) || !Exterior(part, input, source, rayLength, token)) continue;
                supports.Add(part);
                int offset = occupiedPositions.Count; occupiedPositions.AddRange(part.Positions);
                foreach (int index in part.Indices) occupiedIndices.Add(offset + index);
            }
            reason = "no independently validated exterior supports";
            if (supports.Count == 0) return null;
            if (!StructureProxyMeasuredProfile.TryBuild(input, primary, owner, supports,
                settings, token, out var proposal, out string buildReason)) {
                reason = "construction/proof: " + buildReason; return null;
            }
            reason = "incomplete or invalid certified profile proposal";
            if (proposal?.Evidence == null || !ValidProfileChoice(proposal.Profile) || proposal.Supports == null || proposal.Supports.Length != supports.Count ||
                !proposal.Profile.HasContinuousSurfaceErrorBound || proposal.Profile.TriangleInputTriangleIndices == null ||
                proposal.Domains == null || proposal.Domains.Length == 0) return null;
            if (!FiniteBound(proposal.Evidence.ContinuousErrorUpperBound) || !FiniteBound(proposal.Evidence.MaximumSeamGap) ||
                !FiniteBound(proposal.Evidence.LocalErrorLimit) || proposal.Evidence.LocalErrorLimit <= 0 ||
                !FiniteBound(proposal.Evidence.CaptureErrorLimit) || proposal.Evidence.CaptureErrorLimit <= 0 ||
                proposal.Evidence.ContinuousErrorUpperBound > proposal.Evidence.CaptureErrorLimit ||
                proposal.Profile.ContinuousSurfaceErrorUpperBound > proposal.Evidence.ContinuousErrorUpperBound ||
                proposal.OriginalSupportPartIndices == null || proposal.OriginalSupportPartIndices.Length != supports.Count) return null;
            reason = "measured slab and proposal error limits differ";
            foreach (var part in owner.MeasuredParts)
                if (part.IsMeasuredSlab && part.MeasuredLocalErrorLimit != proposal.Evidence.LocalErrorLimit) return null;
            reason = "invalid original-support mapping";
            var supportMapping = new HashSet<int>();
            foreach (int index in proposal.OriginalSupportPartIndices)
                if (index < 0 || index >= supports.Count || !supportMapping.Add(index)) return null;
            reason = "invalid certified support geometry or provenance";
            foreach (var support in proposal.Supports) if (!ValidProfileChoice(support)) return null;
            reason = "invalid certified domain geometry, provenance or surface-error bound";
            foreach (var domain in proposal.Domains)
                if (!ValidProfileChoice(domain) || domain.ContinuousSurfaceErrorUpperBound > proposal.Evidence.CaptureErrorLimit) return null;
            if (!StructureProxyMeasuredProfile.ValidateAdditionalGeometry(proposal, existingPositions, existingIndices, token, out string contactReason)) {
                reason = "retained-geometry contact proof: " + contactReason; return null;
            }
            var choices = new List<StructureProxyInstancePrimitiveCandidate>(proposal.Supports) { proposal.Profile };
            var positions = new List<Vector3>(); var normals = new List<Vector3>(); var indices = new List<int>();
            var attributed = new SortedSet<int>(); var triangleFaces = new List<int[]>();
            float captureBound = owner.SampledCaptureSurfaceErrorUpperBound;
            occupiedPositions = new List<Vector3>(existingPositions); occupiedIndices = new List<int>(existingIndices);
            foreach (var choice in choices) {
                token.ThrowIfCancellationRequested();
                if (ReferenceEquals(choice, proposal.Profile))
                    foreach (var domain in proposal.Domains) {
                        reason = "profile domain " + domain.Kind + ": invalid geometry or continuous bound";
                        if (!ValidProfileChoice(domain) || !domain.HasContinuousSurfaceErrorBound) return null;
                        reason = "profile domain " + domain.Kind + ": source domain is represented or invalid";
                        if (!UnrepresentedSourceDomain(input, primary, domain)) return null;
                        reason = "profile domain " + domain.Kind + ": protected region conflict";
                        if (Protected(domain, settings.Regions)) return null;
                        reason = "profile domain " + domain.Kind + ": coplanar retained-surface overlap";
                        if (OverlapsAnyFacing(domain, occupiedPositions, occupiedIndices, epsilon, token)) return null;
                        reason = "profile domain " + domain.Kind + ": no positive per-instance exterior evidence";
                        if (!Exterior(domain, input, source, rayLength, token)) return null;
                    }
                reason = "profile/support choice " + choice.Kind + ": invalid geometry or provenance";
                if (!ValidProfileChoice(choice)) return null;
                reason = "profile/support choice " + choice.Kind + ": source domain is represented or invalid";
                if (!UnrepresentedSourceDomain(input, primary, choice)) return null;
                reason = "profile/support choice " + choice.Kind + ": protected region conflict";
                if (Protected(choice, settings.Regions)) return null;
                reason = "profile/support choice " + choice.Kind + ": coplanar retained-surface overlap";
                if (ReferenceEquals(choice, proposal.Profile)
                    ? OverlapsAnyFacing(choice, occupiedPositions, occupiedIndices, epsilon, token)
                    : Overlaps(choice, occupiedPositions, occupiedIndices, epsilon, token)) return null;
                reason = "profile/support choice " + choice.Kind + ": no positive per-instance exterior evidence";
                if (!Exterior(choice, input, source, rayLength, token)) return null;
                int offset = positions.Count; positions.AddRange(choice.Positions); normals.AddRange(choice.Normals);
                foreach (int index in choice.Indices) indices.Add(offset + index);
                for (int f = 0; f < choice.Indices.Length; f += 3)
                    triangleFaces.Add(choice.TriangleInputTriangleIndices == null
                        ? choice.InputTriangleIndices : choice.TriangleInputTriangleIndices[f / 3]);
                foreach (int face in choice.InputTriangleIndices) attributed.Add(face);
                captureBound = Mathf.Max(captureBound, choice.HasContinuousSurfaceErrorBound
                    ? choice.ContinuousSurfaceErrorUpperBound : choice.SampledCaptureSurfaceErrorUpperBound);
                offset = occupiedPositions.Count; occupiedPositions.AddRange(choice.Positions);
                foreach (int index in choice.Indices) occupiedIndices.Add(offset + index);
            }
            reason = "combined triangle budget exceeded";
            if (!deferProfileBudgetAdmission && (long)existingIndices.Count + indices.Count > (long)settings.MaxTriangleCount * 3) return null;
            reason = null;
            var faces = new int[attributed.Count]; attributed.CopyTo(faces);
            var sourceIds = new int[faces.Length]; for (int i = 0; i < faces.Length; i++) sourceIds[i] = input.SourceTriangleIds[faces[i]];
            return new StructureProxyInstancePrimitiveCandidate { OwnerId = owner.OwnerId, Kind = owner.Kind,
                StructuralRole = owner.StructuralRole, TemplateIdentity = owner.TemplateIdentity,
                Positions = positions.ToArray(), Normals = normals.ToArray(), Indices = indices.ToArray(),
                InputTriangleIndices = faces, SourceTriangleIds = sourceIds, TriangleInputTriangleIndices = triangleFaces.ToArray(),
                HasMeasuredProfile = true,
                RelativeSurfaceError = owner.RelativeSurfaceError, RelativeAreaError = owner.RelativeAreaError,
                SampledCaptureSurfaceErrorUpperBound = captureBound };
        }

        static bool FiniteBound(float value) => value >= 0 && !float.IsNaN(value) && !float.IsInfinity(value);

        static bool ValidProfileChoice(StructureProxyInstancePrimitiveCandidate choice)
        {
            if (choice == null || choice.Positions == null || choice.Normals == null || choice.Indices == null ||
                choice.Positions.Length != choice.Normals.Length || choice.Indices.Length == 0 || choice.Indices.Length % 3 != 0 ||
                choice.InputTriangleIndices == null || choice.InputTriangleIndices.Length == 0 ||
                !FiniteBound(choice.SampledCaptureSurfaceErrorUpperBound) ||
                choice.HasContinuousSurfaceErrorBound && !FiniteBound(choice.ContinuousSurfaceErrorUpperBound)) return false;
            foreach (int index in choice.Indices) if (index < 0 || index >= choice.Positions.Length) return false;
            for (int i = 0; i < choice.Positions.Length; i++) {
                var p = choice.Positions[i]; var n = choice.Normals[i];
                if (!FiniteBound(Mathf.Abs(p.x)) || !FiniteBound(Mathf.Abs(p.y)) || !FiniteBound(Mathf.Abs(p.z)) ||
                    !FiniteBound(Mathf.Abs(n.x)) || !FiniteBound(Mathf.Abs(n.y)) || !FiniteBound(Mathf.Abs(n.z))) return false;
            }
            for (int i = 0; i < choice.Indices.Length; i += 3) {
                var a = choice.Positions[choice.Indices[i]];
                float areaSquared = Vector3.Cross(choice.Positions[choice.Indices[i + 1]] - a,
                    choice.Positions[choice.Indices[i + 2]] - a).sqrMagnitude;
                if (!FiniteBound(areaSquared) || areaSquared <= 0) return false;
            }
            if (choice.TriangleInputTriangleIndices == null) return true;
            if (choice.TriangleInputTriangleIndices.Length != choice.Indices.Length / 3) return false;
            var declared = new HashSet<int>(choice.InputTriangleIndices);
            foreach (var domain in choice.TriangleInputTriangleIndices) {
                if (domain == null || domain.Length == 0) return false;
                foreach (int face in domain) if (!declared.Contains(face)) return false;
            }
            return true;
        }

        static List<StructureProxyInstancePrimitiveCandidate> OpenSurfaceCandidates(StructureProxyInput input,
            StructureProxyInstancePrimitiveCandidate part, HashSet<int> representedSources, StructureProxySettings settings,
            TriangleBvh source, float epsilon, CancellationToken token)
        {
            var result = new List<StructureProxyInstancePrimitiveCandidate>();
            if (part.Kind != "MeasuredStructuralParts" || part.MeasuredLocalErrorLimit <= 0 ||
                part.InputTriangleIndices == null || part.InputTriangleIndices.Length == 0 || part.SourceTriangleIds == null ||
                part.SourceTriangleIds.Length != part.InputTriangleIndices.Length || input.SourceTriangleIds == null) return result;
            var transform = part.MeasuredLocalToCapture; var inverse = transform.inverse;
            if (Mathf.Abs(transform.determinant) < 1e-12f) return result;
            var points = new Vector3[part.InputTriangleIndices.Length * 3]; var representedFaces = new HashSet<int>();
            for (int i = 0; i < part.InputTriangleIndices.Length; i++)
            {
                int face = part.InputTriangleIndices[i];
                if (face < 0 || face >= input.FaceOwners.Length || input.FaceOwners[face] != part.OwnerId ||
                    face >= input.SourceTriangleIds.Length || part.SourceTriangleIds[i] != input.SourceTriangleIds[face]) return result;
                if (representedSources.Contains(input.SourceTriangleIds[face])) representedFaces.Add(face);
                for (int c = 0; c < 3; c++) points[i * 3 + c] = inverse.MultiplyPoint3x4(input.Positions[input.Indices[face * 3 + c]]);
            }
            var box = new RemeshNative.IndexedMesh { positions = new Vector3[part.Positions.Length], indices = part.Indices };
            for (int i = 0; i < box.positions.Length; i++) box.positions[i] = inverse.MultiplyPoint3x4(part.Positions[i]);
            foreach (var domain in StructureProxyInstancePrimitivesParts.SurfaceDomains(points, part.InputTriangleIndices,
                box, representedFaces, part.MeasuredLocalErrorLimit, settings, token))
            {
                var positions = new Vector3[domain.Mesh.positions.Length];
                for (int i = 0; i < positions.Length; i++) positions[i] = transform.MultiplyPoint3x4(domain.Mesh.positions[i]);
                // Correspondence displacement is parallel to this local face normal. Its
                // transformed length is an exact directional scale, not an underestimated
                // average scale for a mirrored/nonuniform instance.
                float continuousBound = domain.ContinuousErrorBound * transform.MultiplyVector(domain.Normal).magnitude;
                float sampled = 0;
                for (int f = 0; f < domain.Mesh.indices.Length; f += 3)
                {
                    token.ThrowIfCancellationRequested();
                    var a = positions[domain.Mesh.indices[f]]; var b = positions[domain.Mesh.indices[f + 1]]; var c = positions[domain.Mesh.indices[f + 2]];
                    for (int y = 0; y <= 12; y++) for (int x = 0; x <= 12 - y; x++)
                        sampled = Mathf.Max(sampled, Mathf.Sqrt(source.FindNearest(a + (b - a) * (x / 12f) + (c - a) * (y / 12f)).distSq));
                }
                if (sampled > continuousBound + epsilon * 2) continue;
                var normals = new Vector3[positions.Length];
                for (int f = 0; f < domain.Mesh.indices.Length; f += 3)
                {
                    int a = domain.Mesh.indices[f], b = domain.Mesh.indices[f + 1], c = domain.Mesh.indices[f + 2];
                    var normal = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]).normalized;
                    normals[a] = normals[b] = normals[c] = normal;
                }
                var sourceIds = new int[domain.SourceFaces.Length];
                for (int i = 0; i < sourceIds.Length; i++) sourceIds[i] = input.SourceTriangleIds[domain.SourceFaces[i]];
                result.Add(new StructureProxyInstancePrimitiveCandidate { OwnerId = part.OwnerId, Kind = part.Kind,
                    StructuralRole = part.StructuralRole, TemplateIdentity = part.TemplateIdentity,
                    Positions = positions, Indices = domain.Mesh.indices, Normals = normals,
                    InputTriangleIndices = domain.SourceFaces, SourceTriangleIds = sourceIds,
                    SampledCaptureSurfaceErrorUpperBound = sampled, ContinuousSurfaceErrorUpperBound = continuousBound,
                    HasContinuousSurfaceErrorBound = true });
            }
            return result;
        }

        // A partly represented owner is not permission to append its full fallback mesh.
        // Only a strict measured-parts subset with complete, nonoverlapping provenance can
        // proceed to the independent geometric overlap, protection and exterior checks.
        static bool UnrepresentedParts(StructureProxyInput input, StructureProxyResult primary,
            StructureProxyInstancePrimitiveCandidate candidate)
            => candidate.Kind == "MeasuredStructuralParts" && UnrepresentedSourceDomain(input, primary, candidate);

        // Reconstructed profile domains have physical names rather than the legacy
        // box-part Kind. The proved coherent branch still requires the same complete,
        // strict, nonoverlapping source subset; it does not reuse legacy classification.
        static bool UnrepresentedSourceDomain(StructureProxyInput input, StructureProxyResult primary,
            StructureProxyInstancePrimitiveCandidate candidate)
        {
            if (candidate.SourceTriangleIds == null ||
                candidate.InputTriangleIndices == null || candidate.SourceTriangleIds.Length == 0 ||
                candidate.SourceTriangleIds.Length != candidate.InputTriangleIndices.Length || input.SourceTriangleIds == null) return false;
            int ownerFaces = 0; foreach (int owner in input.FaceOwners) if (owner == candidate.OwnerId) ownerFaces++;
            if (candidate.InputTriangleIndices.Length >= ownerFaces) return false;
            var subset = new HashSet<int>();
            for (int i = 0; i < candidate.InputTriangleIndices.Length; i++) {
                int face = candidate.InputTriangleIndices[i];
                if (face < 0 || face >= input.FaceOwners.Length || face >= input.SourceTriangleIds.Length ||
                    input.FaceOwners[face] != candidate.OwnerId || input.SourceTriangleIds[face] != candidate.SourceTriangleIds[i] ||
                    !subset.Add(candidate.SourceTriangleIds[i])) return false;
            }
            var evidence = primary.PersistentEvidence; bool hasPrimaryContribution = false;
            for (int i = 0; i < primary.Patches.Length; i++) {
                if (primary.Patches[i].OutputTriangles <= 0 || evidence.PatchOwnerIds[i] == null ||
                    Array.IndexOf(evidence.PatchOwnerIds[i], candidate.OwnerId) < 0) continue;
                hasPrimaryContribution = true;
                var sources = evidence.PatchSourceTriangleIds[i];
                if (sources == null || sources.Length == 0) return false;
                foreach (int source in sources) if (subset.Contains(source)) return false;
            }
            return hasPrimaryContribution;
        }

        static StructureProxyPersistentReport CopyEvidence(StructureProxyPersistentReport source) => new StructureProxyPersistentReport {
            PlaneGroups = source.PlaneGroups,
            CoarseShellEvidence = source.CoarseShellEvidence,
            PrimaryPatches = source.PrimaryPatches,
            RecoveredTransitionPatches = source.RecoveredTransitionPatches,
            SlabPatches = source.SlabPatches,
            TransitionCandidates = source.TransitionCandidates,
            TransitionBoundaryContacts = source.TransitionBoundaryContacts,
            TransitionComponentWorkExhausted = source.TransitionComponentWorkExhausted,
            TransitionComponentWork = source.TransitionComponentWork,
            RejectedRecoveryVisibility = source.RejectedRecoveryVisibility,
            RecoveredMissingSourceArea = source.RecoveredMissingSourceArea,
            GapDiagnostics = source.GapDiagnostics,
            ConnectedDomains = source.ConnectedDomains,
            ExactBoundaryDomains = source.ExactBoundaryDomains,
            ExactBoundaryInputTriangles = source.ExactBoundaryInputTriangles,
            ExactBoundaryOutputTriangles = source.ExactBoundaryOutputTriangles,
            BoundedBoundaryDomains = source.BoundedBoundaryDomains,
            BoundedBoundaryInputTriangles = source.BoundedBoundaryInputTriangles,
            BoundedBoundaryOutputTriangles = source.BoundedBoundaryOutputTriangles,
            MaximumBoundaryErrorBound = source.MaximumBoundaryErrorBound,
            MaximumBoundarySampleError = source.MaximumBoundarySampleError,
            FastCandidateCompetitionAttempts = source.FastCandidateCompetitionAttempts,
            FastCandidateCompetitionSelections = source.FastCandidateCompetitionSelections,
            FastCandidateCompetitionSavedTriangles = source.FastCandidateCompetitionSavedTriangles,
            FastCandidateCompetitionWork = source.FastCandidateCompetitionWork,
            RasterInteriorRetopologyAttempts = source.RasterInteriorRetopologyAttempts,
            RasterInteriorRetopologyRemovedVertices = source.RasterInteriorRetopologyRemovedVertices,
            RasterInteriorRetopologySavedTriangles = source.RasterInteriorRetopologySavedTriangles,
            RasterInteriorRetopologyWork = source.RasterInteriorRetopologyWork,
            PlanarUnionDomains = source.PlanarUnionDomains,
            PlanarUnionInputTriangles = source.PlanarUnionInputTriangles,
            PlanarUnionOutputTriangles = source.PlanarUnionOutputTriangles,
            PlanarUnionFilledHoles = source.PlanarUnionFilledHoles,
            PlanarUnionRemovedComponents = source.PlanarUnionRemovedComponents,
            MaximumPlanarUnionSupportedErrorBound = source.MaximumPlanarUnionSupportedErrorBound,
            MaximumPlanarUnionSampleError = source.MaximumPlanarUnionSampleError,
            PlanarUnionBoundedBoundaryVerticesRemoved = source.PlanarUnionBoundedBoundaryVerticesRemoved,
            MaximumPlanarUnionBoundaryDisplacement = source.MaximumPlanarUnionBoundaryDisplacement,
            PlanarUnionBoundaryProjectedAreaChange = source.PlanarUnionBoundaryProjectedAreaChange,
            BoundedBoundaryTopologyScope = source.BoundedBoundaryTopologyScope,
            PlanarUnionPolicyCertifiedDomains = source.PlanarUnionPolicyCertifiedDomains,
            MaximumPlanarUnionPolicySurfaceErrorBound = source.MaximumPlanarUnionPolicySurfaceErrorBound,
            MaximumPlanarUnionPolicySampleError = source.MaximumPlanarUnionPolicySampleError,
            PlanarUnionPolicyReferenceScope = source.PlanarUnionPolicyReferenceScope,
            ProtectedPatches = source.ProtectedPatches,
            RetainedProtectedSourceArea = source.RetainedProtectedSourceArea,
            OmittedProtectedPatches = source.OmittedProtectedPatches,
            OmittedProtectedSourceTriangles = source.OmittedProtectedSourceTriangles,
            OmittedProtectedSourceArea = source.OmittedProtectedSourceArea,
            ExteriorSamples = source.ExteriorSamples,
            ExteriorClearSamples = source.ExteriorClearSamples,
            RejectedInteriorPatches = source.RejectedInteriorPatches,
            ExactContourRecoveries = source.ExactContourRecoveries,
            AcceptedJoinVertices = source.AcceptedJoinVertices,
            RejectedJoinVertices = source.RejectedJoinVertices,
            MaximumJoinDisplacement = source.MaximumJoinDisplacement,
            MaximumJoinResidual = source.MaximumJoinResidual,
            PatchReasons = source.PatchReasons,
            PatchSourceTriangleIds = source.PatchSourceTriangleIds,
            PatchOwnerIds = source.PatchOwnerIds,
            Warnings = source.Warnings,
        };

        static bool Protected(StructureProxyInstancePrimitiveCandidate candidate, StructureProxyRegion[] regions)
        {
            if (regions == null) return false;
            var bounds = BoundsOf(candidate.Positions);
            foreach (var region in regions)
                if ((region.ProtectOpenings || region.ProtectBoundary || region.ExcludeGeometry) && region.Bounds.Intersects(bounds)) return true;
            return false;
        }

        static bool Exterior(StructureProxyInstancePrimitiveCandidate candidate, StructureProxyInput input,
            TriangleBvh source, float rayLength, CancellationToken token)
        {
            if (candidate.InputTriangleIndices == null || candidate.InputTriangleIndices.Length == 0) return false;
            var attributed = new HashSet<int>(candidate.InputTriangleIndices);
            int clear = 0, count = candidate.Indices.Length / 3;
            bool perDomain = candidate.HasContinuousSurfaceErrorBound && candidate.TriangleInputTriangleIndices != null;
            if (perDomain && candidate.TriangleInputTriangleIndices.Length != count) return false;
            for (int f = 0; f < candidate.Indices.Length; f += 3)
            {
                token.ThrowIfCancellationRequested();
                int a = candidate.Indices[f], b = candidate.Indices[f + 1], c = candidate.Indices[f + 2];
                var center = (candidate.Positions[a] + candidate.Positions[b] + candidate.Positions[c]) / 3;
                var normal = Vector3.Cross(candidate.Positions[b] - candidate.Positions[a], candidate.Positions[c] - candidate.Positions[a]).normalized;
                var hit = source.Raycast(center + normal * rayLength, -normal, rayLength * 1.01f);
                var domain = perDomain ? candidate.TriangleInputTriangleIndices[f / 3] : null;
                if (hit.triangleIndex >= 0 && hit.triangleIndex < input.FaceOwners.Length && input.FaceOwners[hit.triangleIndex] == candidate.OwnerId && attributed.Contains(hit.triangleIndex) &&
                    (!perDomain || domain != null && Array.IndexOf(domain, hit.triangleIndex) >= 0))
                    clear++;
            }
            return clear >= 2 && clear >= count * .1f;
        }

        static bool Overlaps(StructureProxyInstancePrimitiveCandidate candidate, List<Vector3> positions,
            List<int> indices, float epsilon, CancellationToken token)
            => OverlapsFacing(candidate, positions, indices, epsilon, false, token);

        static bool OverlapsAnyFacing(StructureProxyInstancePrimitiveCandidate candidate, List<Vector3> positions,
            List<int> indices, float epsilon, CancellationToken token)
            => OverlapsFacing(candidate, positions, indices, epsilon, true, token);

        static bool OverlapsFacing(StructureProxyInstancePrimitiveCandidate candidate, List<Vector3> positions,
            List<int> indices, float epsilon, bool includeOpposing, CancellationToken token)
        {
            for (int f = 0; f < candidate.Indices.Length; f += 3)
            {
                token.ThrowIfCancellationRequested();
                var a = candidate.Positions[candidate.Indices[f]]; var b = candidate.Positions[candidate.Indices[f + 1]];
                var c = candidate.Positions[candidate.Indices[f + 2]];
                var normal = Vector3.Cross(b - a, c - a).normalized;
                var u = (b - a).normalized; var v = Vector3.Cross(normal, u);
                var tri = new[] { Vector2.zero, Project(b - a, u, v), Project(c - a, u, v) };
                for (int g = 0; g < indices.Count; g += 3)
                {
                    var x = positions[indices[g]]; var y = positions[indices[g + 1]]; var z = positions[indices[g + 2]];
                    float facing = Vector3.Dot(normal, Vector3.Cross(y - x, z - x).normalized);
                    if ((includeOpposing ? Mathf.Abs(facing) : facing) < .999f) continue;
                    if (Mathf.Abs(Vector3.Dot(normal, x - a)) > epsilon || Mathf.Abs(Vector3.Dot(normal, y - a)) > epsilon ||
                        Mathf.Abs(Vector3.Dot(normal, z - a)) > epsilon) continue;
                    var other = new[] { Project(x - a, u, v), Project(y - a, u, v), Project(z - a, u, v) };
                    if (!Separated(tri, other, epsilon) && !Separated(other, tri, epsilon)) return true;
                }
            }
            return false;
        }

        static bool Separated(Vector2[] a, Vector2[] b, float epsilon)
        {
            for (int i = 0; i < 3; i++)
            {
                var edge = a[(i + 1) % 3] - a[i]; var normal = new Vector2(-edge.y, edge.x).normalized;
                float amin = float.MaxValue, amax = float.MinValue, bmin = float.MaxValue, bmax = float.MinValue;
                for (int j = 0; j < 3; j++)
                {
                    float ap = Vector2.Dot(a[j], normal), bp = Vector2.Dot(b[j], normal);
                    amin = Mathf.Min(amin, ap); amax = Mathf.Max(amax, ap); bmin = Mathf.Min(bmin, bp); bmax = Mathf.Max(bmax, bp);
                }
                if (Mathf.Min(amax, bmax) - Mathf.Max(amin, bmin) <= epsilon) return true;
            }
            return false;
        }
        static Vector2 Project(Vector3 point, Vector3 u, Vector3 v) => new Vector2(Vector3.Dot(point, u), Vector3.Dot(point, v));
        static Bounds BoundsOf(Vector3[] points)
        {
            var bounds = new Bounds(points[0], Vector3.zero);
            foreach (var point in points) bounds.Encapsulate(point);
            return bounds;
        }
    }
}
