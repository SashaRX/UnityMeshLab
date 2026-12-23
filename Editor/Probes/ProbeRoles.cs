// What a probe stands for, as one typed value every stage reads alike.
//
// Until this file a probe's importance was decided in four places that did not know each other: ProbeLayout.Removable (a
// room's purposes), ProbeWeights.OfPurpose (a purpose's weight in a merge), ProbeOutdoorPlacement.Priority / Pinned (an
// open-space probe, by the words of its reason) and the final pass's rank. Here a purpose and a reason's words are read into a
// role, and here is the one table of what follows from one: a stage that weighs, keeps or takes out a probe asks the role.
// Outside this file a reason's words are still read for the colour a probe is shown in (ProbeResultSummary.ClassOf), and by
// ProbeMovingCentres, ProbeOutdoorOptimizer and ProbeRun for a mark they wrote into it themselves.
// Documentation~/LIGHT_PROBES_PLACEMENT_AUDIT.md, §3.1 and §4.1.

using System;

namespace SashaRX.UnityMeshLab
{
    internal enum ProbeRole : byte
    {
        // Put by hand, or the centre of a moving object: the user's or the object's, no stage's to weigh.
        Manual,
        MovingCentre,
        // A way through a wall: a portal's jambs, a window's faces, the doorstep of a room on the open ground.
        Opening,
        // Where walls turn: a room's corner or protrusion, an outer or inner corner of walls on the open ground.
        Corner,
        // A vertex of the outline of the sun's shadow, and a probe on a straight run of it.
        ShadowVertex,
        ShadowRun,
        // The edge of a cover: under it and under the sky.
        CoverEdge,
        // A corner of something standing in the space (a room's furniture: its top and its foot), and the middle of a long edge.
        ObjectCorner,
        ObjectEdge,
        // On a place's own side of a wall it took light through: put by a check, but it holds the wall from then on.
        Support,
        // The pool of light of a baked lamp.
        Lamp,
        // The rim of the ground the player reaches, and the open middle where nothing else stood.
        Rim,
        Fill,
        // Added by a check at a place that failed, with nothing of the scene's shape behind it.
        Repair,
    }

    internal static class ProbeRoles
    {
        /// <summary>A room's probe by its purpose.</summary>
        public static ProbeRole Room(ProbeCandidatePurpose purpose)
        {
            switch (purpose)
            {
                case ProbeCandidatePurpose.Manual:
                    return ProbeRole.Manual;
                case ProbeCandidatePurpose.MovingCentre:
                    return ProbeRole.MovingCentre;
                case ProbeCandidatePurpose.PortalLow:
                case ProbeCandidatePurpose.PortalHigh:
                case ProbeCandidatePurpose.WindowLow:
                case ProbeCandidatePurpose.WindowHigh:
                case ProbeCandidatePurpose.WindowOutsideLow:
                case ProbeCandidatePurpose.WindowOutsideHigh:
                    return ProbeRole.Opening;
                case ProbeCandidatePurpose.CornerLow:
                case ProbeCandidatePurpose.CornerHigh:
                case ProbeCandidatePurpose.Corner:
                case ProbeCandidatePurpose.ProtrusionLow:
                case ProbeCandidatePurpose.ProtrusionHigh:
                    return ProbeRole.Corner;
                case ProbeCandidatePurpose.FurnitureTop:
                case ProbeCandidatePurpose.FurnitureLow:
                    return ProbeRole.ObjectCorner;
                case ProbeCandidatePurpose.FurnitureEdge:
                    return ProbeRole.ObjectEdge;
                case ProbeCandidatePurpose.Isolation:
                    return ProbeRole.Support;
                case ProbeCandidatePurpose.Coverage:
                    return ProbeRole.Repair;
                case ProbeCandidatePurpose.Lamp:
                    return ProbeRole.Lamp;
                case ProbeCandidatePurpose.LightEdgeLow:
                case ProbeCandidatePurpose.LightEdgeHigh:
                    return ProbeRole.ShadowVertex;
                default:
                    return ProbeRole.Fill;
            }
        }

        /// <summary>
        /// An open-space probe by the words of its reason (ProbeOutdoorPlacement's and ProbeShadowEdges' prefixes and marks):
        /// the only place those words decide anything. A support first: the mark is added to whatever the check gave as its cause.
        /// </summary>
        public static ProbeRole Outdoor(string reason)
        {
            if (reason == null)
                return ProbeRole.Fill;
            if (reason.Contains(ProbeOutdoorPlacement.SupportMark))
                return ProbeRole.Support;
            if (Starts(reason, ProbeOutdoorPlacement.OuterCornerPrefix) || Starts(reason, ProbeOutdoorPlacement.InnerCornerPrefix))
                return ProbeRole.Corner;
            if (Starts(reason, ProbeObjectCorners.Prefix))
                return ProbeRole.ObjectCorner;
            if (Starts(reason, ProbeOutdoorPlacement.EntranceReason))
                return ProbeRole.Opening;
            if (Starts(reason, ProbeOutdoorPlacement.SunEdgePrefix + ProbeShadowEdges.CornerMark))
                return ProbeRole.ShadowVertex;
            if (Starts(reason, ProbeOutdoorPlacement.SunEdgePrefix))
                return ProbeRole.ShadowRun;
            if (Starts(reason, ProbeOutdoorPlacement.CoverEdgePrefix))
                return ProbeRole.CoverEdge;
            if (Starts(reason, ProbeOutdoorPlacement.FillPrefix))
                return ProbeRole.Fill;
            return Starts(reason, ProbeOutdoorPlacement.RimReason) ? ProbeRole.Rim : ProbeRole.Repair;
        }

        public static ProbeRole Outdoor(ProbeCandidate probe) => Outdoor(probe.reason);

        private static bool Starts(string reason, string prefix) => reason.StartsWith(prefix, StringComparison.Ordinal);

        /// <summary>
        /// A role's weight in a merge of two rooms' probes or of the final pass (ProbeWeights), the factor of what its place
        /// adds: an opening, a hand-placed probe and a moving object's stay whatever stands beside them.
        /// </summary>
        public static float Weight(ProbeRole role)
        {
            switch (role)
            {
                case ProbeRole.Manual:
                case ProbeRole.MovingCentre:
                case ProbeRole.Opening:
                    return ProbeWeights.Fixed;
                case ProbeRole.Corner:
                    return 3f;
                case ProbeRole.ObjectCorner:
                    return 2f;
                case ProbeRole.ObjectEdge:
                    return 1.5f;
                default:
                    return 1f;
            }
        }

        // An open-space probe's priority by its role: where the shape of the light turns, where the light changes, where a
        // place of the player's failed, where nothing else stood.
        public const float TurnPriority = 4f, ChangePriority = 2.5f, RepairPriority = 1.5f, FillPriority = 1f;

        /// <summary>
        /// A role's priority on the open ground: the factor of its weight in a merge there and what the clean-up may take.
        /// The open ground's own column for now: its numbers differ from Weight's (a corner 4 and 3, a support 4 and 1), and
        /// they become one when both halves place by the same sites (the audit, §5).
        /// </summary>
        public static float OutdoorPriority(ProbeRole role)
        {
            if (Turn(role))
                return TurnPriority;
            switch (role)
            {
                // An object's corner with the light's changes: the light turns round a van as it changes at a shadow's edge,
                // but a van's corner gives way to a wall's.
                case ProbeRole.ShadowRun:
                case ProbeRole.CoverEdge:
                case ProbeRole.ObjectCorner:
                    return ChangePriority;
                case ProbeRole.Fill:
                case ProbeRole.Rim:
                    return FillPriority;
                default:
                    return RepairPriority;
            }
        }

        /// <summary>Stands where the shape of the light turns: the budget does not take it out unchecked.</summary>
        public static bool Turn(ProbeRole role) =>
            role == ProbeRole.Corner || role == ProbeRole.Opening || role == ProbeRole.Support || role == ProbeRole.ShadowVertex;

        /// <summary>At the edge of the sun's shadow: a vertex of its outline or a straight run.</summary>
        public static bool ShadowEdge(ProbeRole role) => role == ProbeRole.ShadowVertex || role == ProbeRole.ShadowRun;

        /// <summary>A room's probe its merge and its thinning may take: the middle of an edge, or one a check added for coverage.</summary>
        public static bool Removable(ProbeRole role) => role == ProbeRole.ObjectEdge || role == ProbeRole.Repair;
    }
}
