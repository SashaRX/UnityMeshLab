// UvTransferQuality.cs — the check of a lightmap UV in an artist's words: what each problem is called, what it does to
// the bake, and whether the whole result is good. The Check & Save page's report and the legend under the canvas
// take their words from here, so one problem has one name.
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static class UvTransferQuality
    {
        internal const string Placed = "Placed", NotPlaced = "Not placed", Good = "No problem",
            Collapsed = "Collapsed", Outside = "Outside the square", Overlapping = "Overlapping", Stretched = "Stretched",
            Density = "Other density", Mirrored = "Mirrored";

        internal const string PlacedHelp = "The part of the LOD's vertices that lie on the lightmap UV of the source LOD.";
        internal const string NotPlacedHelp =
            "Vertices no place was found for in the source LOD's lightmap UV. Their faces take the light of another place or none.";
        internal const string GoodHelp = "Faces with no problem: they take light as they should.";

        /// <summary>What a problem does to the bake.</summary>
        internal static string Help(TransferValidator.TriIssue issue) => issue switch
        {
            TransferValidator.TriIssue.ZeroArea => "The face has no size in the lightmap UV: it reads one pixel, and shows as a dark or flat spot.",
            TransferValidator.TriIssue.OutOfBounds => "The face lies outside the lightmap's square: the light there is cut off or taken from another place.",
            TransferValidator.TriIssue.Overlap => "Two islands lie on the same place: each shows the other's light and shadows.",
            TransferValidator.TriIssue.Stretched => "The face is far larger or smaller in the lightmap than its neighbours: its shadows look blurred or blocky.",
            TransferValidator.TriIssue.TexelDensity => "The face has far more or fewer lightmap pixels for its size than the rest of the mesh.",
            TransferValidator.TriIssue.Inverted => "Turned over against the texture UV, as the half of a mirrored texture is. It does no harm to the bake.",
            _ => null,
        };

        internal static string Name(TransferValidator.TriIssue issue) => issue switch
        {
            TransferValidator.TriIssue.ZeroArea => Collapsed,
            TransferValidator.TriIssue.OutOfBounds => Outside,
            TransferValidator.TriIssue.Overlap => Overlapping,
            TransferValidator.TriIssue.Stretched => Stretched,
            TransferValidator.TriIssue.TexelDensity => Density,
            TransferValidator.TriIssue.Inverted => Mirrored,
            _ => Good,
        };

        /// <summary>The problems in the order they hurt the bake; mirrored faces, which do not, last.</summary>
        internal static readonly TransferValidator.TriIssue[] Issues =
        {
            TransferValidator.TriIssue.ZeroArea, TransferValidator.TriIssue.OutOfBounds, TransferValidator.TriIssue.Overlap,
            TransferValidator.TriIssue.Stretched, TransferValidator.TriIssue.TexelDensity, TransferValidator.TriIssue.Inverted,
        };

        internal static int Count(TransferValidator.ValidationReport report, TransferValidator.TriIssue issue) => issue switch
        {
            TransferValidator.TriIssue.ZeroArea => report.zeroAreaCount,
            TransferValidator.TriIssue.OutOfBounds => report.oobCount,
            TransferValidator.TriIssue.Overlap => report.overlapTriangleCount,
            TransferValidator.TriIssue.Stretched => report.stretchedCount,
            TransferValidator.TriIssue.TexelDensity => report.texelDensityBadCount,
            TransferValidator.TriIssue.Inverted => report.invertedCount,
            _ => 0,
        };

        /// <summary>
        /// The problems <paramref name="reports"/> found together, the worst for the bake first, each with its number of
        /// faces, and how many faces were checked. A face with two problems counts for each.
        /// </summary>
        internal static (int faces, List<(TransferValidator.TriIssue issue, int count)> found) Found(IEnumerable<TransferValidator.ValidationReport> reports)
        {
            int faces = 0;
            var counts = new int[Issues.Length];
            foreach (var report in reports)
            {
                if (report == null) continue;
                faces += report.totalTriangles;
                for (int i = 0; i < Issues.Length; i++) counts[i] += Count(report, Issues[i]);
            }
            var found = new List<(TransferValidator.TriIssue, int)>();
            for (int i = 0; i < Issues.Length; i++)
                if (counts[i] > 0) found.Add((Issues[i], counts[i]));
            return (faces, found);
        }

        /// <summary>
        /// The result in one line, from the transfers' own checks: good for baking, or what is wrong, the worst first.
        /// <paramref name="sharesLod0Lightmap"/>: faces laid over others on purpose, to read LOD0's light, are no problem.
        /// Null when nothing was checked.
        /// </summary>
        internal static (UiState state, string words)? Verdict(IReadOnlyCollection<MeshEntry> entries, bool sharesLod0Lightmap)
        {
            var (vertices, placed) = Vertices(entries);
            var (faces, found) = Found(entries.Select(entry => entry?.validationReport));
            if (vertices == 0 && faces == 0) return null;
            var wrong = new List<string>();
            if (placed < vertices) wrong.Add(Share(vertices - placed, vertices) + " of the vertices not placed");
            foreach (var (issue, count) in found)
                if (Hurts(issue, sharesLod0Lightmap)) wrong.Add(Faces(count) + " " + Verb(issue));
            if (OverlapsUnknown(entries, sharesLod0Lightmap)) wrong.Add("not every overlap looked for (too many faces lie on one another)");
            if (wrong.Count == 0) return (UiState.Ok, "Good for baking: every island is placed, none is collapsed, outside or overlapping.");
            return (UiState.Warning, "Look before you bake: " + string.Join(", ", wrong) + ".");
        }

        /// <summary>One LOD's result in a few words, for its closed row.</summary>
        internal static string Short(IReadOnlyCollection<MeshEntry> entries, bool sharesLod0Lightmap)
        {
            int done = entries.Count(entry => entry != null && (entry.transferredMesh != null || entry.repackedMesh != null));
            if (done == 0) return "no new UV2";
            if (done < entries.Count) return done + " of " + entries.Count + " meshes";
            var (vertices, placed) = Vertices(entries);
            var (faces, found) = Found(entries.Select(entry => entry?.validationReport));
            if (vertices == 0 && faces == 0) return "not checked";
            int wrong = found.Where(problem => Hurts(problem.issue, sharesLod0Lightmap)).Sum(problem => problem.count);
            if (wrong > 0) return Faces(wrong) + " to look at";
            if (OverlapsUnknown(entries, sharesLod0Lightmap)) return "not fully checked";
            return placed < vertices ? Share(placed, vertices) + " placed" : "good";
        }

        // Mirrored faces do no harm; under LOD0's lightmap a face lies over others on purpose, to read their light.
        static bool Hurts(TransferValidator.TriIssue issue, bool sharesLod0Lightmap) =>
            issue != TransferValidator.TriIssue.Inverted && !(sharesLod0Lightmap && issue == TransferValidator.TriIssue.Overlap);

        // A check that gave up on a heap of faces found the overlaps it names and cannot say that there are no others.
        static bool OverlapsUnknown(IEnumerable<MeshEntry> entries, bool sharesLod0Lightmap) =>
            !sharesLod0Lightmap && entries.Any(entry => entry?.validationReport?.overlapScanUnfinished == true);

        static (int total, int placed) Vertices(IEnumerable<MeshEntry> entries)
        {
            int total = 0, placed = 0;
            foreach (var result in entries.Select(entry => entry?.shellTransferResult).Where(result => result != null))
            {
                total += result.verticesTotal;
                placed += result.verticesTransferred;
            }
            return (total, placed);
        }

        static string Verb(TransferValidator.TriIssue issue) => issue switch
        {
            TransferValidator.TriIssue.ZeroArea => "collapsed (dark spots)",
            TransferValidator.TriIssue.OutOfBounds => "outside the square",
            TransferValidator.TriIssue.Overlap => "overlapping (light of another place)",
            TransferValidator.TriIssue.Stretched => "stretched",
            _ => "of another density",
        };

        static string Faces(int count) => count.ToString("N0", CultureInfo.InvariantCulture) + (count == 1 ? " face" : " faces");

        /// <summary>A share in percent that never rounds a few down to none or nearly all up to all.</summary>
        internal static string Share(int count, int total)
        {
            if (total <= 0 || count <= 0) return "0 %";
            float percent = count * 100f / total;
            if (percent < 1f) return "under 1 %";
            if (count < total && percent > 99f) return "over 99 %";
            return Mathf.RoundToInt(percent).ToString(CultureInfo.InvariantCulture) + " %";
        }
    }
}
