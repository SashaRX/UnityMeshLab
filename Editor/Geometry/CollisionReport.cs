// CollisionReport.cs — what a generation made of each source node, as the Collision tab words it:
// what was built, its triangles, how well it fits, a proxy's parts, the ones left out and the tolerance
// raised for Max Triangles, one shape's kind and how far it stands from the model, a wrap's cells, a part
// left with its hand-made mesh or with no collider, why Auto chose its method, the part groups joined for
// Max Hulls, the opening left closed, or why nothing was built. Pure data; the tab draws the lines and copies the text.

using System.Collections.Generic;
using System.Text;
using static System.FormattableString;

namespace SashaRX.UnityMeshLab
{
    internal static class CollisionReport
    {
        internal enum Built
        {
            Simplified, Hulls, Failed, Proxy, Shape,
            /// <summary>A shell wrapped around the part.</summary>
            Wrap,
            /// <summary>One of the part's LOD meshes as it is.</summary>
            Lod,
            /// <summary>Nothing made: the collision mesh made by hand stays.</summary>
            Kept,
            /// <summary>Nothing made: the part has no collider.</summary>
            None,
            /// <summary>Nothing made of the mesh as one: each of its elements is a part of its own.</summary>
            Apart,
            /// <summary>A few convex shapes of the part's own elements.</summary>
            Compound,
        }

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
            /// <summary>Proxy: the parts kept as simplified surfaces (boxes and hulls beside them), the small parts and the ones inside another left out.</summary>
            internal int surfaces, leftOutParts, hiddenParts;
            /// <summary>
            /// Proxy, model units: how far a part may stand from the model, how far it does where the tolerance was
            /// raised to fit Max Triangles (the tolerance when it was not), and the size under which a part is left out.
            /// </summary>
            internal float tolerance, raisedTo, ignoredUnder;
            /// <summary>Proxy: Max Triangles (0: none), and whether the collider is still over it.</summary>
            internal int triangleLimit;
            /// <summary>The model's triangle limit, when the part's proxy was loosened for it; else 0.</summary>
            internal int modelLimit;
            internal bool overLimit;
            /// <summary>One shape: what it is (hull, box, capsule, sphere) and the corners of its mesh.</summary>
            internal string shape;
            internal int corners;
            /// <summary>One shape, model units: how far it stands from the model at most, and the model's size (its bounds diagonal).</summary>
            internal float air, size;
            /// <summary>A part of the plan: why Auto chose its method (null where the row named it), and the meshes joined into it.</summary>
            internal string why;
            internal int members;
            /// <summary>Wrap: closed pieces of the shell, and a cell's side in model units. LOD: the level taken.</summary>
            internal int pieces, lod;
            internal float cell;
            /// <summary>Compound: Max Shapes, and how far a shape may stand from the part after the joins it asked for, model units (the tolerance when it asked for none).</summary>
            internal int shapeLimit;
            internal float joinedAt;
            /// <summary>A mesh's elements made as parts of their own, beside what was made of the rest of it.</summary>
            internal int apart;
            /// <summary>A convex shape kept in one mesh with the other colliders of its source mesh, which are not all convex.</summary>
            internal bool inOneMesh;
            internal CollisionFit.Fit fit = CollisionFit.None;

            internal string Name => string.IsNullOrEmpty(path) ? mesh : path;
        }

        /// <summary>Not built, or built with an opening closed that should stay open.</summary>
        internal static bool Failed(Node node) => node.built == Built.Failed;

        /// <summary>Nothing was to be made: the hand-made mesh stays, or the part has no collider.</summary>
        internal static bool Empty(Node node) => node.built == Built.Kept || node.built == Built.None || node.built == Built.Apart;
        internal static bool HasWarning(Node node) =>
            node.built != Built.Failed && (node.closedOpening > 0 || Raised(node) || node.built == Built.Proxy && node.overLimit);

        /// <summary>A proxy's tolerance was raised to fit Max Triangles.</summary>
        internal static bool Raised(Node node) =>
            node.built == Built.Proxy && node.tolerance > 0 && node.raisedTo > node.tolerance * 1.001f;

        /// <summary>A compound's elements were joined beyond the tolerance to fit Max Shapes.</summary>
        internal static bool Joined(Node node) =>
            node.built == Built.Compound && node.tolerance > 0 && node.joinedAt > node.tolerance * 1.001f;

        /// <summary>The node's one line: its name, what was built and its triangles.</summary>
        internal static string Headline(Node node)
        {
            if (node.built == Built.Failed) return $"{node.Name}: not built";
            if (node.built == Built.Kept) return $"{node.Name}: the hand-made collision mesh is kept";
            if (node.built == Built.None) return $"{node.Name}: no collider";
            if (node.built == Built.Apart) return $"{node.Name}: its {node.apart} elements are parts of their own";
            string what = node.built == Built.Simplified ? "simplified mesh" : node.built == Built.Proxy ? Proxy(node)
                : node.built == Built.Shape ? Shape(node) : node.built == Built.Wrap ? Wrap(node)
                : node.built == Built.Compound ? Compound(node)
                : node.built == Built.Lod ? $"LOD{node.lod} as it is" : Hulls(node);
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
            if (!string.IsNullOrEmpty(node.why)) lines.Add("Auto: " + node.why);
            if (node.members > 1) lines.Add($"{node.members} meshes joined into it");
            if (node.apart > 0 && node.built != Built.Apart)
                lines.Add($"{node.apart} of its elements are parts of their own: this is what the rest of it came to");
            if (Empty(node)) return lines;
            if (node.inOneMesh) lines.Add("Kept in one mesh with the other colliders of its source mesh, which are not all convex");
            if (node.fit.Measured)
                lines.Add(Invariant($"Fit: at most {node.fit.max:0.####} units ({node.fit.MaxOfDiagonal:0.##%} of the size), {node.fit.mean:0.####} on average") +
                          (node.built == Built.Simplified ? Invariant($"; asked for {node.requestedError:0.####}")
                              : node.built == Built.Proxy || node.built == Built.Wrap || node.built == Built.Compound ? Invariant($"; tolerance {node.tolerance:0.####}") : ""));
            if (node.built == Built.Wrap)
                lines.Add(Invariant($"Cells of {node.cell:0.####} units: a gap narrower than a cell is closed, a part thinner than one is thickened or lost") +
                          (node.leftOutParts > 0 ? $"; {Pieces(node.leftOutParts)} smaller than the detail left out" : ""));
            if (node.built == Built.Proxy)
            {
                if (Raised(node))
                    lines.Add((node.modelLimit > 0
                                  ? Invariant($"Tolerance raised to fit the model's limit of {node.modelLimit:N0} triangles")
                                  : Invariant($"Tolerance raised to fit Max Triangles of {node.triangleLimit:N0}")) +
                              Invariant($": a part stands up to {node.raisedTo:0.####} units from the model, {node.raisedTo / node.tolerance:0.#}× the tolerance"));
                if (node.overLimit)
                    lines.Add(Invariant($"Still over Max Triangles of {node.triangleLimit:N0}: the model needs more, and a tolerance raised further would no longer follow it"));
                if (node.leftOutParts > 0)
                    lines.Add(Invariant($"{Parts(node.leftOutParts)} smaller than {node.ignoredUnder:0.####} units left out"));
                if (node.hiddenParts > 0)
                    lines.Add($"{Parts(node.hiddenParts)} inside another part's shape left out");
            }
            if (node.built == Built.Compound)
            {
                if (Joined(node))
                    lines.Add(Invariant($"Elements joined to fit Max Shapes of {node.shapeLimit}: a shape stands up to {node.joinedAt:0.####} units from the part, {node.joinedAt / node.tolerance:0.#}× the tolerance"));
                if (node.leftOutParts > 0)
                    lines.Add(Invariant($"{Elements(node.leftOutParts)} smaller than {node.ignoredUnder:0.####} units left out"));
                if (node.hiddenParts > 0)
                    lines.Add($"{Elements(node.hiddenParts)} inside another's shape left to it");
                lines.Add("Each shape is the hull of whole elements: what is hollow or bent in one element is closed");
            }
            if (node.built == Built.Shape)
                lines.Add(Invariant($"Stands up to {node.air:0.####} units from the model") +
                          (node.size > 0 ? Invariant($" ({node.air / node.size:0.##%} of its size)") : "") +
                          ": one convex shape closes what is hollow or bent in it");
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

        static string Elements(int count) => count == 1 ? "1 element" : $"{count} elements";

        static string Pieces(int count) => count == 1 ? "1 piece" : $"{count} pieces";

        static string Hulls(Node node)
        {
            string hulls = node.hulls == 1 ? "1 hull" : $"{node.hulls} hulls";
            var shapes = new List<string>();
            if (node.boxes > 0) shapes.Add(node.boxes == 1 ? "1 box" : $"{node.boxes} boxes");
            if (node.profiles > 0) shapes.Add(node.profiles == 1 ? "1 profile" : $"{node.profiles} profiles");
            return shapes.Count == 0 ? hulls : $"{hulls} ({string.Join(", ", shapes)})";
        }

        /// <summary>One shape in words: a hull with its corners, or the primitive.</summary>
        internal static string Shape(Node node) => node.shape == "hull" ? $"hull of {node.corners} corners" : node.shape;

        static string Wrap(Node node) => node.pieces == 1 ? "wrap of 1 piece" : $"wrap of {node.pieces} pieces";

        /// <summary>A method of the plan as the tab names it.</summary>
        internal static string Method(CollisionPlan.Method method)
        {
            switch (method)
            {
                case CollisionPlan.Method.Inherit: return "As Above";
                case CollisionPlan.Method.Lod: return "LOD";
                case CollisionPlan.Method.Keep: return "Keep Hand-made";
                default: return method.ToString();
            }
        }

        static string Compound(Node node)
        {
            int shapes = node.boxes + node.hulls;
            var kinds = new List<string>();
            if (node.boxes > 0) kinds.Add(node.boxes == 1 ? "1 box" : $"{node.boxes} boxes");
            if (node.hulls > 0) kinds.Add(node.hulls == 1 ? "1 hull" : $"{node.hulls} hulls");
            return (shapes == 1 ? "compound of 1 convex shape" : $"compound of {shapes} convex shapes") + $" ({string.Join(", ", kinds)})";
        }

        static string Proxy(Node node)
        {
            int parts = node.boxes + node.hulls + node.surfaces;
            var kinds = new List<string>();
            if (node.boxes > 0) kinds.Add(node.boxes == 1 ? "1 box" : $"{node.boxes} boxes");
            if (node.hulls > 0) kinds.Add(node.hulls == 1 ? "1 hull" : $"{node.hulls} hulls");
            if (node.surfaces > 0) kinds.Add(node.surfaces == 1 ? "1 surface" : $"{node.surfaces} surfaces");
            return (parts == 1 ? "proxy of 1 part" : $"proxy of {parts} parts") + $" ({string.Join(", ", kinds)})";
        }

        /// <summary>
        /// A collision mesh made by hand a part of which was given a method: the save takes it out of the file when
        /// a collider was made for every part it is of, and else it stays, with the reason.
        /// </summary>
        internal sealed class HandMade
        {
            internal string name;
            internal bool stays;
            // Why it stays: the part it is also the collision of and what that part came to ("keeps it", "has no
            // collider", "was not built"), or what stands under it that is not its to take: a node that is no
            // collision node, or (holdsCollision) the collision of another name.
            internal string part, why, holds;
            internal bool holdsCollision;
        }

        /// <summary>What the save does with a collision mesh made by hand, as one line.</summary>
        internal static string Line(HandMade made)
        {
            if (!made.stays)
                return $"'{made.name}', made by hand, leaves the FBX with the save: the collision made here takes its place. " +
                       "A collider that uses its mesh is left without one until it is made again (Prepare)";
            if (made.holds != null)
                return $"'{made.name}', made by hand, stays in the FBX beside the collision made here: it holds '{made.holds}', " +
                       (made.holdsCollision ? "which is the collision of another part" : "which is no collision node");
            return $"'{made.name}', made by hand, stays in the FBX beside the collision made here: it is also the collision of {made.part}, which {made.why}";
        }

        /// <summary>The whole report as text, a node a block, then a line for each collision mesh made by hand.</summary>
        /// <summary>Whether the model's triangle limit has something to say: a part was loosened for it, or it is not met.</summary>
        internal static bool Says(CollisionBudget.Result budget) => budget != null && budget.limit > 0 && (budget.loosened > 0 || budget.Over);

        /// <summary>What the model's triangle limit came to, as one line.</summary>
        internal static string Line(CollisionBudget.Result budget)
        {
            if (budget.Over)
                return Invariant($"The model's collider is {budget.after:N0} triangles, over its limit of {budget.limit:N0}: ") +
                       (budget.loosened > 0 ? $"{Parts(budget.loosened)} made as loose as a proxy goes" : "no part made here can give triangles") +
                       ". A hull, a compound, a wrap and a LOD count as they are: raise the limit, or name a lighter method for a part";
            if (budget.loosened > 0)
                return Invariant($"The model's collider is {budget.after:N0} triangles, within its limit of {budget.limit:N0}: {Parts(budget.loosened)} made looser to fit, {budget.before:N0} before");
            return Invariant($"The model's collider is {budget.after:N0} triangles, within its limit of {budget.limit:N0}");
        }

        internal static string Text(IReadOnlyList<Node> nodes, IReadOnlyList<HandMade> handMade = null, CollisionBudget.Result budget = null)
        {
            var text = new StringBuilder();
            int failed = 0, triangles = 0;
            foreach (var node in nodes)
            {
                if (node.built == Built.Failed) failed++;
                else if (!Empty(node)) triangles += node.resultTriangles;
            }
            text.Append(Invariant($"Collision: {nodes.Count} source node(s), {triangles:N0} tris"));
            if (failed > 0) text.Append($", {failed} not built");
            text.AppendLine();
            foreach (var node in nodes)
            {
                text.AppendLine(Headline(node));
                foreach (var line in Remarks(node)) text.Append("  ").AppendLine(line);
            }
            if (budget != null && budget.limit > 0) text.AppendLine(Line(budget));
            if (handMade != null)
                foreach (var made in handMade) text.AppendLine(Line(made));
            return text.ToString();
        }
    }
}
