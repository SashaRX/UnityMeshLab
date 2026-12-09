// CollisionReport.cs — what a generation made of each source node, as the Collision tab words it:
// what was built, its triangles, how well it fits, the shapes joined for Max Shapes and the small parts
// left out, the part groups joined for Max Hulls, the opening left closed, or why nothing was built. Pure data; the tab draws the lines and copies the text.

using System.Collections.Generic;
using System.Text;
using static System.FormattableString;

namespace SashaRX.UnityMeshLab
{
    internal static class CollisionReport
    {
        internal enum Built { Simplified, Hulls, Failed, Shapes }

        internal sealed class Node
        {
            internal string path, mesh;
            internal Built built;
            internal string error;
            internal int sourceTriangles, resultTriangles;
            internal int hulls, boxes, profiles;
            internal int partGroups, mergedGroups;
            /// <summary>Model units; 0: no opening wider than the limit was closed.</summary>
            internal float closedOpening;
            internal bool closedAtHullLimit;
            /// <summary>Convex: parts decomposed by each engine; parts CoACD could not take (not closed).</summary>
            internal int coacdParts, vhacdParts, notClosedParts;
            /// <summary>Convex: parts CoACD split into more hulls than Max Hulls allows (pieces apart from each other it cannot join).</summary>
            internal int overBudgetParts;
            /// <summary>Pieces that were not closed, closed by caps on their holes or by a remesh.</summary>
            internal int cappedParts, remeshedParts;
            /// <summary>Open pieces kept as they are: sheets without thickness, and pieces no repair closed (with why).</summary>
            internal int sheetParts, openParts;
            internal string openReason;
            /// <summary>Simplified: how far a remesh may have moved the surface the fit is measured against, model units.</summary>
            internal float remeshMoved;
            internal bool coacdUnavailable;
            /// <summary>Simplified: the error asked for, model units.</summary>
            internal float requestedError;
            /// <summary>Shapes: how many, as one mesh or a hull each, and the small parts that got none.</summary>
            internal int shapes, leftOutParts;
            internal bool shapesAsHulls;
            /// <summary>
            /// Shapes, model units: how far a shape may stand from the model, how far the shapes joined to fit
            /// Max Shapes stand (the tolerance when none had to), and the size under which a part got no shape.
            /// </summary>
            internal float shapeTolerance, joinedAt, ignoredUnder;
            internal CollisionFit.Fit fit = CollisionFit.None;

            internal string Name => string.IsNullOrEmpty(path) ? mesh : path;
        }

        /// <summary>Not built, or built with an opening closed that should stay open.</summary>
        internal static bool Failed(Node node) => node.built == Built.Failed;
        internal static bool HasWarning(Node node) => node.built != Built.Failed && (node.closedOpening > 0 || JoinedBeyond(node));

        /// <summary>Shapes were joined farther from the model than the tolerance, to fit Max Shapes.</summary>
        internal static bool JoinedBeyond(Node node) =>
            node.built == Built.Shapes && node.shapeTolerance > 0 && node.joinedAt > node.shapeTolerance * 1.001f;

        /// <summary>The node's one line: its name, what was built and its triangles.</summary>
        internal static string Headline(Node node)
        {
            if (node.built == Built.Failed) return $"{node.Name}: not built";
            string what = node.built == Built.Simplified ? "simplified mesh" : node.built == Built.Shapes ? Shapes(node) : Hulls(node);
            return Invariant($"{node.Name}: {what}, {node.sourceTriangles:N0} → {node.resultTriangles:N0} tris");
        }

        /// <summary>The lines under the headline: the fit, the groups joined, the opening closed, the failure.</summary>
        internal static List<string> Remarks(Node node)
        {
            var lines = new List<string>();
            if (node.built == Built.Failed)
            {
                lines.Add(node.error ?? "No result");
                return lines;
            }
            if (node.fit.Measured)
                lines.Add(Invariant($"Fit: at most {node.fit.max:0.####} units ({node.fit.MaxOfDiagonal:0.##%} of the size), {node.fit.mean:0.####} on average") +
                          (node.built == Built.Simplified ? Invariant($"; asked for {node.requestedError:0.####}") : ""));
            if (node.built == Built.Shapes)
            {
                if (JoinedBeyond(node))
                    lines.Add(Invariant($"Joined to fit Max Shapes: a shape stands up to {node.joinedAt:0.####} units from the model, {node.joinedAt / node.shapeTolerance:0.#}× the tolerance of {node.shapeTolerance:0.####}"));
                else
                    lines.Add(Invariant($"Every shape within the tolerance of {node.shapeTolerance:0.####} units"));
                if (node.leftOutParts > 0)
                    lines.Add(Invariant($"{Parts(node.leftOutParts)} smaller than {node.ignoredUnder:0.####} units left without a shape"));
            }
            if (node.mergedGroups > 0)
                lines.Add($"{node.partGroups} part groups; {node.mergedGroups} joined to their nearest to fit Max Hulls");
            string repaired = Repaired(node);
            if (repaired != null) lines.Add(repaired);
            string engines = Engines(node);
            if (engines != null) lines.Add(engines);
            if (node.closedOpening > 0)
                lines.Add(Invariant($"An opening of {node.closedOpening:0.###} units is closed: {CollisionOpeningGuard.ClosedCause(node.closedAtHullLimit)}"));
            return lines;
        }

        /// <summary>Which engine decomposed the parts, and why V-HACD took some when CoACD was asked.</summary>
        internal static string Engines(Node node)
        {
            if (node.coacdUnavailable) return "CoACD is not in this build of the native plugin: V-HACD decomposed every part";
            if (node.coacdParts == 0 && node.notClosedParts == 0 && node.overBudgetParts == 0) return null;
            string line = $"CoACD: {Parts(node.coacdParts)}";
            if (node.notClosedParts > 0) line += $"; V-HACD: {Parts(node.notClosedParts)} not closed (open edges or holes)";
            if (node.overBudgetParts > 0) line += $"; V-HACD: {Parts(node.overBudgetParts)} of pieces apart, more than Max Hulls";
            return line;
        }

        /// <summary>The branch the pieces that were not closed took before the simplification or the decomposition.</summary>
        internal static string Repaired(Node node)
        {
            var said = new List<string>();
            if (node.cappedParts > 0) said.Add($"holes closed by flat caps in {Pieces(node.cappedParts)}");
            if (node.remeshedParts > 0)
                said.Add($"{Pieces(node.remeshedParts)} remeshed into a closed solid" +
                         (node.remeshMoved > 0 ? Invariant($" (moved up to {node.remeshMoved:0.####} units, on top of the fit)") : ""));
            if (node.sheetParts > 0) said.Add($"{Pieces(node.sheetParts)} without thickness kept as {(node.sheetParts == 1 ? "a sheet" : "sheets")}");
            if (node.openParts > 0)
                said.Add($"{Pieces(node.openParts)} left open" + (string.IsNullOrEmpty(node.openReason) ? "" : $" ({node.openReason})"));
            if (said.Count == 0) return null;
            string line = string.Join("; ", said);
            return char.ToUpperInvariant(line[0]) + line.Substring(1);
        }

        static string Parts(int count) => count == 1 ? "1 part" : $"{count} parts";

        static string Pieces(int count) => count == 1 ? "1 piece" : $"{count} pieces";

        static string Hulls(Node node)
        {
            string hulls = node.hulls == 1 ? "1 hull" : $"{node.hulls} hulls";
            var shapes = new List<string>();
            if (node.boxes > 0) shapes.Add(node.boxes == 1 ? "1 box" : $"{node.boxes} boxes");
            if (node.profiles > 0) shapes.Add(node.profiles == 1 ? "1 profile" : $"{node.profiles} profiles");
            return shapes.Count == 0 ? hulls : $"{hulls} ({string.Join(", ", shapes)})";
        }

        static string Shapes(Node node)
        {
            string boxes = node.boxes == 0 ? "" : node.boxes == node.shapes ? (node.shapes == 1 ? " (a box)" : " (boxes)")
                : node.boxes == 1 ? " (1 box)" : $" ({node.boxes} boxes)";
            if (node.shapesAsHulls) return (node.shapes == 1 ? "1 convex hull" : $"{node.shapes} convex hulls") + boxes;
            return (node.shapes == 1 ? "one mesh of 1 shape" : $"one mesh of {node.shapes} shapes") + boxes;
        }

        /// <summary>The whole report as text, a node a block.</summary>
        internal static string Text(IReadOnlyList<Node> nodes)
        {
            var text = new StringBuilder();
            int failed = 0, triangles = 0;
            foreach (var node in nodes)
            {
                if (node.built == Built.Failed) failed++;
                else triangles += node.resultTriangles;
            }
            text.Append(Invariant($"Collision: {nodes.Count} source node(s), {triangles:N0} tris"));
            if (failed > 0) text.Append($", {failed} not built");
            text.AppendLine();
            foreach (var node in nodes)
            {
                text.AppendLine(Headline(node));
                foreach (var line in Remarks(node)) text.Append("  ").AppendLine(line);
            }
            return text.ToString();
        }
    }
}
