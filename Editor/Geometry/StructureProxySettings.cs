using System;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal enum StructureProxyAlgorithm { PlanarReconstruction = 0, PersistentEnvelope = 1, HierarchicalElements = 2 }

    [Serializable]
    internal sealed class StructureProxyPersistentSettings
    {
        public bool FlattenFacadeOpenings = true;
        public float DominantSpanFraction = .05f;
        public float MinimumAreaFraction = .0005f;
        public bool RequireExteriorEvidence = true;
        public int ExteriorSamplesPerPatch = 12;
        public bool PreserveSlabOwners = true;
        public float MaximumSlabThicknessRatio = .2f;
        public bool RecoverSourceTransitions;
        public bool EnableSharedPlaneJoins = true;
        public float MaximumJoinDistance = .35f;
        public float MaximumJoinResidual = .005f;
        public bool ExactContourRecovery = true;
        public bool SupplementInstancePrimitives;
        // Experimental, default-off contour displacement with a continuous surface certificate.
        internal const float DefaultMaximumBoundedBoundarySurfaceError = .055f;
        public bool EnableBoundedBoundaryCleanup;
        public float MaximumBoundedBoundarySurfaceError = DefaultMaximumBoundedBoundarySurfaceError;
        // Explicit geometry-unit error budget for independently certified replacement planes.
        // The opt-in never derives permission from contour, plane-grouping or join tolerances.
        internal const float DefaultMaximumCoarseShellSurfaceError = .055f;
        public bool EnableCoarseShell;
        public float MaximumCoarseShellSurfaceError = DefaultMaximumCoarseShellSurfaceError;
    }
    /// <summary>Explicit reconstruction policy in the supplied, already-transformed coordinate frame.
    /// Distances are geometry units. Raster resolution is not an automatic screen-space guarantee.</summary>
    // Element-wise proxy (StructureProxyHierarchy); sizes are bounds diagonals in capture units.
    [Serializable]
    internal sealed class StructureProxyHierarchySettings
    {
        public float DropSize = .25f;          // smaller elements vanish
        public float ElementBoxSize = 1.5f;    // a unique compact element below this becomes a box
        public float InstanceBoxSize = 4f;     // a repeated compact element below this becomes a box
        public float MinimumBoxFill = .3f;     // source area / box area; sparser elements are not boxed
        public float SparseDropSize = 2f;      // a sparse element (rail, grille) below this vanishes
        public float ContactDistance = .1f;    // a box side this close to structure is omitted
        public float MinimumProtrusion;        // a box standing less than this off its support vanishes

        internal void Validate()
        {
            foreach (float v in new[] { DropSize, ElementBoxSize, InstanceBoxSize, MinimumBoxFill, SparseDropSize, ContactDistance, MinimumProtrusion })
                if (float.IsNaN(v) || float.IsInfinity(v) || v < 0) throw new ArgumentException("Invalid hierarchical proxy settings.");
        }
    }

    [Serializable]
    internal sealed class StructureProxySettings
    {
        public StructureProxyAlgorithm Algorithm;
        public StructureProxyPersistentSettings Persistent = new StructureProxyPersistentSettings();
        public StructureProxyHierarchySettings Hierarchy = new StructureProxyHierarchySettings();
        public float CellSize = .1f;
        // Maximum contour displacement in the supplied coordinate frame; zero keeps raster edges exact.
        public float ContourTolerance;
        public float PlaneDistanceTolerance = .02f;
        public float PlaneAngleDegrees = 3f;
        public float MinimumComponentArea;
        public bool FillSmallHoles;
        public float MaximumHoleArea;
        public float MaximumHoleDiameter;
        // A caller-specified slab depth, never inferred from sparse thickness probes.
        public float ExtrusionDepth;
        public int MaxGridCells = 2000000;
        public int MaxTotalGridCells = 8000000;
        public int MaxTriangleCount = 5000;
        public int MaxPlaneComparisons = 20000000;
        public bool SampleVisibility = true;
        public bool CullOccludedPatches;
        public float MaximumThicknessProbe = 2f;
        // Screen-scale occupancy filter, applied per plane before component and hole policy:
        // closing fills gaps narrower than MaximumGapWidth (window grids, cracks), opening then
        // removes features narrower than MinimumFeatureWidth (reveals, pilaster sides, curbs).
        // Zero keeps the raster unchanged.
        public float MaximumGapWidth;
        public float MinimumFeatureWidth;
        public StructureProxyRegion[] Regions = Array.Empty<StructureProxyRegion>();

        internal StructureProxySettings Clone() => (StructureProxySettings)MemberwiseClone();
    }

    [Serializable]
    internal struct StructureProxyRegion
    {
        public Bounds Bounds;
        public bool ProtectOpenings;
        // Preserve contour/joins, while allowing explicitly bounded enclosed aperture filling.
        public bool ProtectBoundary;
        // Only triangles wholly contained by the region are excluded.
        public bool ExcludeGeometry;
    }

    internal sealed class StructureProxyPatchReport
    {
        public string Id;
        public Vector3 Normal;
        public float PlaneDistance;
        public float SourceArea;
        public int SourceTriangles;
        public int OutputTriangles;
        public int OccupiedCells;
        public int FilledHoles;
        public int RemovedComponents;
        public int OriginalBoundaryVertices;
        public int SimplifiedBoundaryVertices;
        public int VisibilitySamples;
        public int ExteriorSamples;
        public int ThicknessSamples;
        public float EstimatedThickness;
        public bool CulledByVisibilitySamples;
        public string GeometryKind;
        public int BoundedBoundaryVerticesRemoved;
        public float BoundaryDisplacementBound;
        public double BoundaryProjectedAreaChange;
        public int PolicySurfaceCertifiedDomains;
        public float MaximumPolicySurfaceErrorBound,MaximumPolicySampleError;
        public string PolicyReferenceScope,SourceDiagnosticScope;
        public float[] RemainingEnclosedHoleAreas = Array.Empty<float>();
    }

    internal sealed class StructureProxyResult
    {
        public Vector3[] Positions;
        public int[] Indices;
        // Each triangle refers to the corresponding report's deterministic geometric Id.
        public string[] TrianglePatchIds;
        public StructureProxyPatchReport[] Patches;
        public int SourceTriangles;
        public int OmittedTriangles;
        public int FilledHoles;
        public bool BudgetExceeded;
        public StructureProxyPersistentReport PersistentEvidence;
        public int TriangleCount => Indices.Length / 3;
    }

    internal sealed class StructureProxyPersistentReport
    {
        public int PlaneGroups, PrimaryPatches, RecoveredTransitionPatches, SlabPatches;
        // Null when the opt-in is disabled; prior stage diagnostics retain their original meaning.
        public StructureProxyCoarseShellAssemblyReport CoarseShellEvidence;
        public int TransitionCandidates, TransitionBoundaryContacts;
        public int TransitionComponentWorkExhausted;
        public StructureProxyGapWorkDiagnostic[] TransitionComponentWork = Array.Empty<StructureProxyGapWorkDiagnostic>();
        public int RejectedRecoveryVisibility;
        public float RecoveredMissingSourceArea;
        public StructureProxyGapDiagnostic[] GapDiagnostics = Array.Empty<StructureProxyGapDiagnostic>();
        public int ConnectedDomains;
        public int ExactBoundaryDomains, ExactBoundaryInputTriangles, ExactBoundaryOutputTriangles;
        public int BoundedBoundaryDomains, BoundedBoundaryInputTriangles, BoundedBoundaryOutputTriangles;
        public float MaximumBoundaryErrorBound, MaximumBoundarySampleError;
        // Reserved experimental diagnostics. Fast proposals are not used in production:
        // per-cap bounds do not certify assembly seams or coherent-profile interfaces.
        public int FastCandidateCompetitionAttempts, FastCandidateCompetitionSelections, FastCandidateCompetitionSavedTriangles;
        public long FastCandidateCompetitionWork;
        // Index-only exact-world raster retopology on the final reconstruction pass.
        public int RasterInteriorRetopologyAttempts, RasterInteriorRetopologyRemovedVertices, RasterInteriorRetopologySavedTriangles;
        public long RasterInteriorRetopologyWork;
        public int PlanarUnionDomains, PlanarUnionInputTriangles, PlanarUnionOutputTriangles;
        public int PlanarUnionFilledHoles, PlanarUnionRemovedComponents;
        public float MaximumPlanarUnionSupportedErrorBound, MaximumPlanarUnionSampleError;
        public int PlanarUnionBoundedBoundaryVerticesRemoved;
        public float MaximumPlanarUnionBoundaryDisplacement;
        public double PlanarUnionBoundaryProjectedAreaChange;
        public string BoundedBoundaryTopologyScope;
        public int PlanarUnionPolicyCertifiedDomains;
        public float MaximumPlanarUnionPolicySurfaceErrorBound,MaximumPlanarUnionPolicySampleError;
        public string PlanarUnionPolicyReferenceScope;
        public int ProtectedPatches;
        public float RetainedProtectedSourceArea;
        public int OmittedProtectedPatches, OmittedProtectedSourceTriangles;
        public float OmittedProtectedSourceArea;
        public int ExteriorSamples, ExteriorClearSamples, RejectedInteriorPatches, ExactContourRecoveries;
        public int AcceptedJoinVertices, RejectedJoinVertices;
        public float MaximumJoinDisplacement, MaximumJoinResidual;
        public string[] PatchReasons;
        public int[][] PatchSourceTriangleIds;
        public int[][] PatchOwnerIds;
        public string[] Warnings;
    }

    [Serializable]
    internal sealed class StructureProxyGapDiagnostic
    {
        public string PatchId, Decision;
        public int[] SourceTriangleIds;
        public Bounds Bounds;
        public float SourceArea, SpanU, SpanV, MissingSampleArea, ObservedMissingSampleArea;
        public bool FailedPrimaryVisibility;
        public string[] ContactPatchIds = Array.Empty<string>();
        public Vector3[] ContactPoints = Array.Empty<Vector3>();
    }
    [Serializable]
    public sealed class StructureProxyGapWorkDiagnostic
    {
        public int NodeCount, AnchorSeeds, VisitedNodes, NodePairs, LazyExactExpansions;
        public long TreeVisits, EdgeTreeVisits, EdgeTests, AnchorPairs, ExactEdgeVisits, ExactEdgeMatches, CoreVisits, CoreAnchorPairs;
        public string ExhaustionPhase = "none";
    }
}
