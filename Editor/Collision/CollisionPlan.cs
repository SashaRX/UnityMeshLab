using System;
using System.Collections.Generic;
using UnityEngine;
using static System.FormattableString;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// A model's collision as a plan over its parts: the rows of its hierarchy (the model, its
    /// groups, its meshes, each named by its node path), what each row asks for, and what that
    /// comes to. A row sets only what it wants different: the rest it takes from the row above,
    /// and the model's row from the defaults. Auto decides a part's method from what the part
    /// is; a part set to Join gives its geometry to the nearest row above that is not joined,
    /// so several parts make one collider. Below a mesh's row stand its elements, the pieces of
    /// its surface that touch nowhere (<see cref="CollisionElements"/>): an element goes with
    /// its mesh unless its own row names a method, or the mesh's row takes its elements apart,
    /// when it is a part of its own. Pure data, kept in the sidecar by node path; the
    /// generators themselves are <see cref="CollisionProxy"/>, <see cref="CollisionWrap"/>,
    /// <see cref="CollisionConvex"/> and <see cref="CollisionCompound"/>.
    /// </summary>
    internal static class CollisionPlan
    {
        /// <summary>How a part's collider is made. Stored: never renumbered.</summary>
        internal enum Method
        {
            /// <summary>As the row above.</summary>
            Inherit = 0,
            /// <summary>By the rule (<see cref="Decide"/>).</summary>
            Auto = 1,
            /// <summary>One mesh of the part's own elements, none cut.</summary>
            Proxy = 2,
            /// <summary>A voxel shell around the part, simplified.</summary>
            Wrap = 3,
            /// <summary>One convex hull, a box where a box follows the part.</summary>
            Hull = 4,
            /// <summary>A box, a capsule or a sphere.</summary>
            Primitive = 5,
            /// <summary>One of the part's LOD meshes as it is.</summary>
            Lod = 6,
            /// <summary>The collision mesh that is in the model stays.</summary>
            Keep = 7,
            /// <summary>No collider.</summary>
            None = 8,
            /// <summary>Its geometry goes into the collider of the nearest row above that is not joined.</summary>
            Join = 9,
            /// <summary>A few convex shapes of the part's own elements, none cut, joined down to a limit.</summary>
            Compound = 10,
        }

        /// <summary>Whether the model stands still (a mesh collider that is not convex may be used) or moves (convex shapes only).</summary>
        internal enum Target { Static = 0, Dynamic = 1 }

        /// <summary>
        /// What one row sets. A number below zero, and <see cref="Method.Inherit"/>, is not set:
        /// the row above decides. The path is the node's as
        /// <c>CollisionHierarchyAnalyzer.RelativePath</c> writes it (<see cref="Row"/>), and empty
        /// for the model itself.
        /// </summary>
        [Serializable]
        internal sealed class Choice
        {
            public string path = "";
            public Method method = Method.Inherit;
            /// <summary>How far the collider may stand from the part, as a fraction of the part's size.</summary>
            public float tolerance = -1;
            /// <summary>Under this fraction of the model's size a part gets no collider (Auto), and of the part's an element is left out.</summary>
            public float minDetail = -1;
            /// <summary>Most corners of a hull.</summary>
            public int maxVertices = -1;
            /// <summary>Proxy: most triangles of the part's collider; 0 is no limit.</summary>
            public int maxTriangles = -1;
            /// <summary>Wrap: cells of the grid along the part's longest side.</summary>
            public int resolution = -1;
            /// <summary>Primitive: which (<see cref="CollisionConvex.Want"/>: Primitive for the closest, Box, Capsule, Sphere).</summary>
            public int primitive = -1;
            /// <summary>Lod: which level.</summary>
            public int lod = -1;
            /// <summary>
            /// A mesh's elements: 1 together in the mesh's one part, 2 apart, each a part of its
            /// own made by the row's method. 0 is not set (a plan saved before the setting was
            /// there reads as that).
            /// </summary>
            public int elements;
            /// <summary>Compound: most shapes of the part; 0 is not set (a plan saved before the setting was there reads as that).</summary>
            public int maxShapes;

            internal bool SetsNothing => method == Method.Inherit && tolerance < 0 && minDetail < 0 && maxVertices < 0 && maxTriangles < 0 && resolution < 0 && primitive < 0 && lod < 0 && elements <= 0 && maxShapes <= 0;
        }

        /// <summary>The plan as it is stored: the model's target and the rows that set something.</summary>
        [Serializable]
        internal sealed class Model
        {
            public Target target = Target.Static;
            /// <summary>
            /// Triangles of the model's collider at most, over all the parts made, 0 for no limit: over it the
            /// parts made as a proxy are loosened (<see cref="CollisionBudget"/>).
            /// </summary>
            public int maxTriangles;
            public List<Choice> rows = new List<Choice>();
            /// <summary>The model is made as One Surface instead of by its parts; the rows wait for when it is not.</summary>
            public OneSurface surface = new OneSurface();
        }

        /// <summary>
        /// Each mesh as one simplified surface (the tab's Ground / Shell): whether the model is made so, and by what
        /// (<see cref="CollisionSimplifier.Settings"/>). Off, it holds nothing.
        /// </summary>
        [Serializable]
        internal sealed class OneSurface
        {
            public bool on;
            public int triangles;
            public float maxError, featureAngle;
            public CollisionMeshBuilder.OpenMeshes openMeshes;

            internal static OneSurface Of(CollisionSimplifier.Settings settings) => new OneSurface
            {
                on = true, triangles = settings.targetTriangles, maxError = settings.maxError, featureAngle = settings.featureAngle, openMeshes = settings.openMeshes,
            };

            /// <summary>The same, but for what a slider that shows percent does to a value on its way there and back.</summary>
            internal bool Is(OneSurface other) => on == other.on && triangles == other.triangles && openMeshes == other.openMeshes
                && Mathf.Approximately(maxError, other.maxError) && Mathf.Approximately(featureAngle, other.featureAngle);
        }

        /// <summary>Whether the plan makes the model as One Surface.</summary>
        internal static bool IsSurface(Model plan) => plan?.surface != null && plan.surface.on;

        /// <summary>
        /// Whether a plan says anything of its own: a row, a triangle limit, a body that moves, One Surface. One that does not
        /// is what a model with no plan has (as a sidecar with no plan saved reads).
        /// </summary>
        internal static bool SetsAnything(Model plan) =>
            plan != null && ((plan.rows != null && plan.rows.Count > 0) || plan.maxTriangles > 0 || plan.target != Target.Static || IsSurface(plan));

        /// <summary>Which settings a row sets itself.</summary>
        [Flags]
        internal enum Sets { None = 0, Method = 1, Tolerance = 2, MinDetail = 4, MaxVertices = 8, Resolution = 16, Primitive = 32, Lod = 64, MaxTriangles = 128, Elements = 256, MaxShapes = 512 }

        /// <summary>A row's settings with everything it takes from above filled in.</summary>
        internal struct Resolved
        {
            /// <summary>Never <see cref="Method.Inherit"/>.</summary>
            internal Method method;
            internal float tolerance, minDetail;
            internal int maxVertices, maxTriangles, resolution, lod, maxShapes;
            internal CollisionConvex.Want primitive;
            /// <summary>A mesh's elements are parts of their own, each made by the row's method.</summary>
            internal bool apart;
            /// <summary>What the row itself sets; the rest came from above.</summary>
            internal Sets own;
        }

        /// <summary>What a model's row comes to when nothing is set: Auto, at the generators' own defaults.</summary>
        internal static Resolved Defaults => new Resolved
        {
            method = Method.Auto,
            tolerance = CollisionProxy.Settings.Default.tolerance,
            minDetail = CollisionProxy.Settings.Default.minDetail,
            maxVertices = CollisionProxy.Settings.Default.maxVertices,
            maxTriangles = CollisionProxy.Settings.Default.maxTriangles,
            resolution = CollisionWrap.Settings.Default.resolution,
            primitive = CollisionConvex.Want.Primitive,
            lod = 1,
            maxShapes = CollisionCompound.Settings.Default.maxShapes,
        };

        // ── Rows ──

        /// <summary>A node's row: its path below the model's root as <c>CollisionHierarchyAnalyzer.RelativePath</c> writes it, the root itself ("." there) as the model's row.</summary>
        internal static string Row(string relativePath) => string.IsNullOrEmpty(relativePath) || relativePath == "." ? "" : relativePath;

        /// <summary>The row's own choice, or null when it sets nothing.</summary>
        internal static Choice Find(Model plan, string path)
        {
            path = path ?? "";
            foreach (var row in plan.rows)
                if (row.path == path) return row;
            return null;
        }

        /// <summary>The row's choice to change, added when the row had none. Call <see cref="Tidy"/> after the change.</summary>
        internal static Choice Edit(Model plan, string path)
        {
            var row = Find(plan, path);
            if (row != null) return row;
            row = new Choice { path = path ?? "" };
            plan.rows.Add(row);
            return row;
        }

        /// <summary>Everything the row set is dropped: it is as the row above again.</summary>
        internal static void Reset(Model plan, string path)
        {
            path = path ?? "";
            plan.rows.RemoveAll(row => row.path == path);
        }

        /// <summary>Rows that set nothing are dropped, so the plan holds only what was chosen.</summary>
        internal static void Tidy(Model plan) => plan.rows.RemoveAll(row => row.SetsNothing);

        /// <summary>
        /// The rows a row takes its settings from, the model first and the row itself last:
        /// "A/B[0]/C[1]" is under "", "A" and "A/B[0]", and an element under its mesh's row.
        /// </summary>
        internal static List<string> Lineage(string path)
        {
            var lineage = new List<string> { "" };
            if (string.IsNullOrEmpty(path)) return lineage;
            int mark = path.IndexOf(ElementMark);
            string node = mark < 0 ? path : path.Substring(0, mark);
            for (int at = node.IndexOf('/'); at >= 0; at = node.IndexOf('/', at + 1)) lineage.Add(node.Substring(0, at));
            if (node.Length > 0) lineage.Add(node);
            if (mark >= 0) lineage.Add(path);
            return lineage;
        }

        /// <summary>The row above (an element's is its mesh's), or null for the model's own.</summary>
        internal static string Above(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            int mark = path.IndexOf(ElementMark);
            if (mark >= 0) return path.Substring(0, mark);
            int at = path.LastIndexOf('/');
            return at < 0 ? "" : path.Substring(0, at);
        }

        // ── Elements ──

        // A node's name is escaped in its path (CollisionHierarchyAnalyzer.PathPart), so the mark stands in no node's path.
        const char ElementMark = '#';

        /// <summary>The row of a mesh's element: its number among the mesh's elements (<see cref="CollisionElements"/>) under the mesh's row.</summary>
        internal static string Element(string meshRow, int index) => (meshRow ?? "") + ElementMark + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>Whether the row is an element's, with its mesh's row and its number.</summary>
        internal static bool IsElement(string path, out string meshRow, out int index)
        {
            meshRow = path;
            index = -1;
            int mark = string.IsNullOrEmpty(path) ? -1 : path.IndexOf(ElementMark);
            if (mark < 0) return false;
            meshRow = path.Substring(0, mark);
            return int.TryParse(path.Substring(mark + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out index);
        }

        /// <summary>The numbers of the mesh's elements the plan has a row for, in order.</summary>
        internal static List<int> ElementRows(Model plan, string meshRow)
        {
            var numbers = new List<int>();
            foreach (var row in plan.rows)
                if (IsElement(row.path, out string mesh, out int index) && mesh == (meshRow ?? "")) numbers.Add(index);
            numbers.Sort();
            return numbers;
        }

        /// <summary>
        /// Which of a mesh's elements are parts of their own: one whose row names a method (Join:
        /// with its mesh after all), and every other where the mesh's row takes its elements
        /// apart. The rest go into the mesh's own part.
        /// </summary>
        internal static bool[] Apart(Model plan, string meshRow, int count)
        {
            var mesh = Resolve(plan, meshRow);
            bool all = mesh.apart && mesh.method != Method.Join;
            var apart = new bool[count];
            for (int e = 0; e < count; e++) apart[e] = IsApart(plan, meshRow, e, all);
            return apart;
        }

        /// <summary>Whether one element of a mesh is a part of its own (<see cref="Apart"/>).</summary>
        internal static bool IsApart(Model plan, string meshRow, int element)
        {
            var mesh = Resolve(plan, meshRow);
            return IsApart(plan, meshRow, element, mesh.apart && mesh.method != Method.Join);
        }

        static bool IsApart(Model plan, string meshRow, int element, bool all)
        {
            var own = Find(plan, Element(meshRow, element));
            return own != null && own.method != Method.Inherit ? own.method != Method.Join : all;
        }

        /// <summary>Whether any element of the mesh may be a part of its own: the mesh's elements are to be found before it is built.</summary>
        internal static bool LooksAtElements(Model plan, string meshRow)
        {
            var mesh = Resolve(plan, meshRow);
            if (mesh.apart && mesh.method != Method.Join) return true;
            foreach (var row in plan.rows)
                if (row.method != Method.Inherit && row.method != Method.Join && IsElement(row.path, out string of, out _) && of == (meshRow ?? "")) return true;
            return false;
        }

        /// <summary>The row's settings: the defaults, then what each row from the model down to it sets.</summary>
        internal static Resolved Resolve(Model plan, string path)
        {
            var resolved = Defaults;
            var lineage = Lineage(path);
            for (int i = 0; i < lineage.Count; i++)
            {
                var row = Find(plan, lineage[i]);
                resolved.own = Sets.None;
                if (row == null) continue;
                if (row.method != Method.Inherit) { resolved.method = row.method; resolved.own |= Sets.Method; }
                if (row.tolerance >= 0) { resolved.tolerance = row.tolerance; resolved.own |= Sets.Tolerance; }
                if (row.minDetail >= 0) { resolved.minDetail = row.minDetail; resolved.own |= Sets.MinDetail; }
                if (row.maxVertices >= 0) { resolved.maxVertices = row.maxVertices; resolved.own |= Sets.MaxVertices; }
                if (row.maxTriangles >= 0) { resolved.maxTriangles = row.maxTriangles; resolved.own |= Sets.MaxTriangles; }
                if (row.resolution >= 0) { resolved.resolution = row.resolution; resolved.own |= Sets.Resolution; }
                if (row.primitive >= 0) { resolved.primitive = (CollisionConvex.Want)row.primitive; resolved.own |= Sets.Primitive; }
                if (row.lod >= 0) { resolved.lod = row.lod; resolved.own |= Sets.Lod; }
                if (row.elements > 0) { resolved.apart = row.elements > 1; resolved.own |= Sets.Elements; }
                if (row.maxShapes > 0) { resolved.maxShapes = row.maxShapes; resolved.own |= Sets.MaxShapes; }
            }
            return resolved;
        }

        // ── What a part comes to ──

        /// <summary>What is known of a part before its collider is made.</summary>
        internal struct Facts
        {
            /// <summary>The model has a collision mesh for this part that was made by hand: Auto keeps it.</summary>
            internal bool handMade;
            /// <summary>The model has one Mesh Lab made for it: made again, unless the row names Keep.</summary>
            internal bool own;
            /// <summary>The part's size (its bounds diagonal) as a fraction of the model's.</summary>
            internal float sizeShare;
            /// <summary>How far the part's convex hull stands from it at most, as a fraction of the part's size; below zero when not measured.</summary>
            internal float hullAir;
            /// <summary>How many LOD levels the part has a mesh on.</summary>
            internal int lods;
            /// <summary>The part is one element of a mesh: it has no LOD and no hand-made mesh of its own.</summary>
            internal bool element;
        }

        /// <summary>The method a part is made by, why (where the rule chose it), or why it cannot be.</summary>
        internal struct Decision
        {
            /// <summary>Never Inherit or Auto.</summary>
            internal Method method;
            /// <summary>For a method the rule chose: the reason in words; null where the row named the method.</summary>
            internal string why;
            /// <summary>Why the method cannot be used on this part, or null.</summary>
            internal string blocked;
        }

        /// <summary>A mesh collider that is not convex: what a body that moves cannot collide with.</summary>
        internal static bool IsMesh(Method method) => method == Method.Proxy || method == Method.Wrap || method == Method.Lod;

        /// <summary>
        /// What the row's method comes to on this part. Auto: a part with a collision mesh made by
        /// hand keeps it; one smaller than the detail gets none; one its hull follows within the
        /// tolerance is that hull; of the rest, what stands still is a proxy of its own elements
        /// and what moves a few convex shapes of them. A method named on the row stays, with what
        /// stands against it.
        /// </summary>
        internal static Decision Decide(Resolved row, Target target, Facts facts)
        {
            if (row.method == Method.Auto)
            {
                if (facts.handMade) return new Decision { method = Method.Keep, why = "the model already has a collision mesh for it" };
                if (facts.sizeShare < row.minDetail)
                    return new Decision { method = Method.None, why = Invariant($"smaller than {row.minDetail:0.#%} of the model") };
                if (facts.hullAir >= 0 && facts.hullAir <= row.tolerance)
                    return new Decision { method = Method.Hull, why = "a convex shape follows it" };
                return target == Target.Dynamic
                    ? new Decision { method = Method.Compound, why = "the model moves: convex shapes of its own pieces" }
                    : new Decision { method = Method.Proxy, why = "the model stands still: its own pieces" };
            }
            var decision = new Decision { method = row.method };
            if (facts.element && (row.method == Method.Lod || row.method == Method.Keep))
                decision.blocked = row.method == Method.Lod ? "A piece has no LOD of its own: set LOD on its mesh's row"
                    : "A piece has no collision mesh of its own in the model: set Keep Existing on its mesh's row";
            else if (target == Target.Dynamic && IsMesh(row.method))
                // A piece is one lump: it is offered no Compound, which would make one shape of it as Hull does.
                decision.blocked = $"A mesh collider that is not convex does not collide on a body that moves: choose {(facts.element ? "Hull" : "Compound, Hull")} or Primitive, or set The Object to Stands Still";
            else if (row.method == Method.Lod && row.lod >= facts.lods)
                decision.blocked = facts.lods <= 1 ? "The part has no other LOD level" : $"The part has no LOD{row.lod}: its last is LOD{facts.lods - 1}";
            else if (row.method == Method.Keep && !facts.handMade && !facts.own)
                decision.blocked = "The model has no collision mesh for this part to keep";
            return decision;
        }

        // ── The generators' settings ──

        /// <summary>
        /// Which settings a method reads: the ones the tab shows on a row made by it. Auto reads
        /// what its last choice does: a proxy's on a model that stands still, a compound's on one that moves.
        /// </summary>
        internal static Sets Uses(Method method, Target target = Target.Static)
        {
            switch (method)
            {
                case Method.Auto: return Uses(target == Target.Dynamic ? Method.Compound : Method.Proxy);
                case Method.Proxy: return Sets.Tolerance | Sets.MinDetail | Sets.MaxVertices | Sets.MaxTriangles | Sets.Elements;
                case Method.Wrap: return Sets.Resolution | Sets.Tolerance | Sets.MinDetail | Sets.Elements;
                case Method.Compound: return Sets.Tolerance | Sets.MinDetail | Sets.MaxVertices | Sets.MaxShapes | Sets.Elements;
                case Method.Hull: return Sets.Tolerance | Sets.MaxVertices | Sets.Elements;
                case Method.Primitive: return Sets.Primitive | Sets.Elements;
                case Method.Lod: return Sets.Lod;
                default: return Sets.None;
            }
        }

        internal static CollisionProxy.Settings Proxy(Resolved row) => new CollisionProxy.Settings
            { tolerance = row.tolerance, maxTriangles = row.maxTriangles, minDetail = row.minDetail, maxVertices = row.maxVertices };

        internal static CollisionCompound.Settings Compound(Resolved row) => new CollisionCompound.Settings
            { tolerance = row.tolerance, maxShapes = row.maxShapes, minDetail = row.minDetail, maxVertices = row.maxVertices };

        internal static CollisionWrap.Settings Wrap(Resolved row) => new CollisionWrap.Settings
            { resolution = row.resolution, tolerance = row.tolerance, minDetail = row.minDetail };

        /// <summary>One convex shape: the hull, or for <see cref="Method.Primitive"/> the primitive the row names (the closest where it names none).</summary>
        internal static CollisionConvex.Settings Shape(Resolved row, Method method) => new CollisionConvex.Settings
        {
            want = method != Method.Primitive ? CollisionConvex.Want.Hull
                : row.primitive == CollisionConvex.Want.Hull ? CollisionConvex.Want.Primitive : row.primitive,
            tolerance = row.tolerance,
            maxVertices = row.maxVertices,
        };

        // ── Parts ──

        /// <summary>A collider to make: the row it is made on and the meshes that go into it.</summary>
        internal sealed class Part
        {
            /// <summary>The row whose settings make it; empty for the model's own.</summary>
            internal string host;
            /// <summary>The mesh rows whose geometry it takes: the host itself where it has a mesh, and the rows joined into it.</summary>
            internal List<string> members = new List<string>();
        }

        /// <summary>
        /// The colliders the plan makes of the model's meshes: a mesh row is a part of its own,
        /// unless it is set to Join, when its geometry goes to the nearest row above that is not
        /// (a group, another mesh, or the model). Parts come in the order of their first mesh.
        /// </summary>
        internal static List<Part> Parts(Model plan, IReadOnlyList<string> meshRows)
        {
            var parts = new List<Part>();
            var byHost = new Dictionary<string, Part>();
            foreach (string path in meshRows)
            {
                string host = Host(plan, path);
                if (!byHost.TryGetValue(host, out var part))
                {
                    byHost[host] = part = new Part { host = host };
                    parts.Add(part);
                }
                part.members.Add(path);
            }
            return parts;
        }

        /// <summary>The row a mesh row's geometry goes to: itself, or the nearest row above that is not set to Join (the model's at the last, whatever it is set to).</summary>
        internal static string Host(Model plan, string path)
        {
            path = path ?? "";
            while (path.Length > 0 && Resolve(plan, path).method == Method.Join) path = Above(path);
            return path;
        }

        /// <summary>
        /// The method of a part's host: a host that is itself set to Join (only the model's row
        /// can be) decides by the rule.
        /// </summary>
        internal static Resolved HostSettings(Model plan, string host)
        {
            var resolved = Resolve(plan, host);
            if (resolved.method == Method.Join) resolved.method = Method.Auto;
            return resolved;
        }
    }
}
