using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal enum ProbeDraftIssueKind
    {
        Duplicate,
        InsideModel,
        TooClose,
        Unreachable,
    }

    internal struct ProbeDraftIssue
    {
        public ProbeDraftIssueKind kind;
        public string text;
    }

    // What is wrong with a probe of an edited draft, probe by probe: the calculation's own checks of a candidate, applied to a
    // set the user changed by hand. Pure data in and out; the space and the geometry are a finished run's.
    internal static class ProbeDraftChecks
    {
        public static readonly string[] KindNames = { "duplicates", "inside a model", "too close to a surface", "where the player cannot be" };

        public static readonly string[] KindAdvice =
        {
            "A probe on top of another gives nothing; delete one of the two.",
            "A probe inside a model bakes black and darkens what is near it; move it out.",
            "A probe touching a surface takes its light from one side of it only; move it off the surface.",
            "No object is lit from there; the probe only costs memory, and may pull light from behind a wall.",
        };

        // The index of a probe to its first problem. Without a run (space and geometry null) only duplicates are found; a probe
        // outside the analysed region is checked for duplicates alone.
        // purposes, when given, side by side with the positions: the outer face of a window stands in air the player never is in.
        public static Dictionary<int, ProbeDraftIssue> Issues(IReadOnlyList<Vector3> positions, ProbeSpaceAnalysis space, ProbeGeometryIndex geometry,
            IReadOnlyList<ProbeCandidatePurpose> purposes = null)
        {
            var issues = new Dictionary<int, ProbeDraftIssue>();
            foreach (var (_, b, distance) in ProbeAssembly.Duplicates(positions))
            {
                if (!issues.ContainsKey(b))
                    issues.Add(b, Issue(ProbeDraftIssueKind.Duplicate, $"a duplicate, {UiNumber.Of(distance * 100f, "0.#")} cm from another probe"));
            }
            if (space == null || geometry == null)
                return issues;
            var grid = space.Grid;
            float clearance = new ProbeCandidateSettings().MinClearance;
            for (int i = 0; i < positions.Count; i++)
            {
                var position = positions[i];
                // A moving object's centre stands inside the object on purpose.
                if (issues.ContainsKey(i) || !grid.TryCell(position, out _) || purposes != null && purposes[i] == ProbeCandidatePurpose.MovingCentre)
                    continue;
                if (ProbeCandidateGenerator.InsideSolid(geometry, position, grid.Rotation))
                    issues.Add(i, Issue(ProbeDraftIssueKind.InsideModel, "inside a model"));
                else if (geometry.Nearest(position, clearance, out var hit))
                    issues.Add(i, Issue(ProbeDraftIssueKind.TooClose, $"too close to a surface ({UiNumber.Of(hit.distance * 100f, "0.#")} cm)"));
                // The calculation's own rule: the cell or a face neighbour seen from the point, so a probe on the volume's edge is in.
                else if ((purposes == null || !ProbeCandidateGenerator.IsOutside(purposes[i])) && !ProbeCandidateGenerator.ReachableNear(space, geometry, position, out _))
                    issues.Add(i, Issue(ProbeDraftIssueKind.Unreachable, "outside the volume the player can be in"));
            }
            return issues;
        }

        // The draft as the set ProbeLayout.Measure takes: its probes as accepted candidates, with the neighbouring rooms' probes
        // the calculation kept as context.
        public static List<ProbeCandidate> AsCandidates(IEnumerable<ProbeDraftEntry> probes, IEnumerable<ProbeCandidate> calculated)
        {
            var set = probes.Select(probe => new ProbeCandidate
            {
                position = probe.position,
                found = probe.position,
                purpose = probe.purpose,
                status = ProbeCandidateStatus.Accepted,
                zone = probe.zone,
                reason = probe.reason,
            }).ToList();
            if (calculated != null)
                set.AddRange(calculated.Where(candidate => candidate.status == ProbeCandidateStatus.Context));
            return set;
        }

        static ProbeDraftIssue Issue(ProbeDraftIssueKind kind, string text) => new ProbeDraftIssue { kind = kind, text = text };
    }
}
