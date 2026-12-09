// CollisionPresets.cs — the Collision tab's starting points by kind of object: whether the model moves, the
// method of its row in the plan of parts and that method's settings. Pure data; the tab applies one and marks
// the one its settings match.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class CollisionPresets
    {
        internal sealed class Preset
        {
            internal string name, tooltip;
            /// <summary>A preset of the plan of parts: whether the model moves, and what its row sets. Null for one of the Simplified mode.</summary>
            internal CollisionPlan.Choice row;
            internal CollisionPlan.Target target;
            /// <summary>A preset of the Simplified mode (Surface): that mode's settings.</summary>
            internal CollisionSimplifier.Settings simplified;

            internal bool OfPlan => row != null;
        }

        internal static readonly Preset[] All =
        {
            Plan("Static Prop", "A prop that stands still: furniture, a barrier, a machine, a crate bolted down. A proxy: one mesh collider of the model's own parts, none of them cut. A box or a convex shape where one follows a part, the part's simplified surface where none does, each within 2% of the part's size of it (4 cm on 2 m); pieces under 4% of the size left out.",
                CollisionPlan.Target.Static, new CollisionPlan.Choice
                {
                    method = CollisionPlan.Method.Proxy, tolerance = CollisionProxy.Settings.Default.tolerance, minDetail = CollisionProxy.Settings.Default.minDetail,
                    maxVertices = CollisionProxy.Settings.Default.maxVertices, maxTriangles = 0,
                }),
            Plan("Architecture", "What the player walks on and along: a wall, a floor, stairs, a door frame, a railing. A proxy within 1% of the part's size (2 cm on 2 m) that leaves out only pieces under 1%, so a step, a sill and a handrail stay. About 1.6 times the triangles of Static Prop.",
                CollisionPlan.Target.Static, new CollisionPlan.Choice
                {
                    method = CollisionPlan.Method.Proxy, tolerance = .01f, minDetail = .01f, maxVertices = CollisionProxy.Settings.Default.maxVertices, maxTriangles = 0,
                }),
            Plan("Rubble", "Geometry with no clean parts: rubble, a ruin, a rock, a heap, parts that pass through each other, faces left open. A wrap: a shell around the model on a grid of 64 cells along its longest side, simplified to within 2% of its size. One closed skin with nothing inside; a gap narrower than a cell is closed. Needs the Remesh library.",
                CollisionPlan.Target.Static, new CollisionPlan.Choice
                {
                    method = CollisionPlan.Method.Wrap, tolerance = CollisionWrap.Settings.Default.tolerance, minDetail = CollisionWrap.Settings.Default.minDetail,
                    resolution = CollisionWrap.Settings.Default.resolution,
                }),
            Plan("Dynamic Prop", "A prop that moves and is more than one lump: a chair, a cart, a pallet truck, a ladder. A compound: at most 8 convex shapes of each part's own elements, none of them cut, a box where a box follows one. Physics collides a body that moves with convex shapes only.",
                CollisionPlan.Target.Dynamic, new CollisionPlan.Choice
                {
                    method = CollisionPlan.Method.Compound, tolerance = CollisionCompound.Settings.Default.tolerance, minDetail = CollisionCompound.Settings.Default.minDetail,
                    maxVertices = CollisionCompound.Settings.Default.maxVertices, maxShapes = CollisionCompound.Settings.Default.maxShapes,
                }),
            Plan("Dynamic Simple", "A prop that moves and is one lump, or many of them at once: a crate, a barrel, a can, debris. One convex shape per part: its hull on at most 16 corners, a box where a box stands within 2% of its size. The cheapest collider that still follows the shape; it closes what is hollow or bent.",
                CollisionPlan.Target.Dynamic, new CollisionPlan.Choice
                {
                    method = CollisionPlan.Method.Hull, tolerance = CollisionConvex.Settings.Default.tolerance, maxVertices = CollisionConvex.Settings.Default.maxVertices,
                }),
            new Preset
            {
                name = "Surface",
                tooltip = "Ground, a terrain piece, a building's shell as one surface: one mesh collider that follows the model's surface, about 256 triangles, never more than 1% of the size off (2 cm on 2 m), edges turning by 20° kept. The Simplified mode: no parts, no plan.",
                simplified = DefaultSimplified,
            },
        };

        /// <summary>The tab's default: Static Prop.</summary>
        internal const int DefaultIndex = 0;

        /// <summary>The kinds of object a plan of parts can start from, by name: every preset but the Simplified mode's.</summary>
        internal static IReadOnlyList<string> Kinds
        {
            get
            {
                var names = new List<string>();
                foreach (var preset in All)
                    if (preset.OfPlan) names.Add(preset.name);
                return names;
            }
        }

        /// <summary>The preset of the plan of parts named <paramref name="kind"/> (case ignored), or null.</summary>
        internal static Preset Kind(string kind)
        {
            foreach (var preset in All)
                if (preset.OfPlan && string.Equals(preset.name, (kind ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) return preset;
            return null;
        }

        /// <summary>
        /// The plan a model is made by where nobody sets one by hand (a batch): the plan saved with the model when
        /// it sets anything (<paramref name="fromSaved"/>), else a new plan of the kind of object named. Null when
        /// neither is there: no plan saved and no such kind.
        /// </summary>
        internal static CollisionPlan.Model PlanFor(CollisionPlan.Model saved, string kind, out bool fromSaved)
        {
            fromSaved = saved != null && CollisionPlan.SetsAnything(saved);
            if (fromSaved) return saved;
            var preset = Kind(kind);
            if (preset == null) return null;
            var plan = new CollisionPlan.Model();
            Apply(preset, plan);
            return plan;
        }

        static CollisionSimplifier.Settings DefaultSimplified => new CollisionSimplifier.Settings
        {
            targetTriangles = CollisionSimplifier.DefaultTriangles, maxError = CollisionSimplifier.BudgetMaxError, featureAngle = CollisionSimplifier.DefaultFeatureAngle,
        };

        static Preset Plan(string name, string tooltip, CollisionPlan.Target target, CollisionPlan.Choice row) =>
            new Preset { name = name, tooltip = tooltip, target = target, row = row, simplified = DefaultSimplified };

        /// <summary>
        /// A preset on a plan of parts: the model's row takes what the preset sets and nothing else, the model
        /// its body, the rows below keep what they set. A preset of the Simplified mode (Surface) is not a
        /// plan's and changes nothing.
        /// </summary>
        internal static bool Apply(Preset preset, CollisionPlan.Model plan)
        {
            if (!preset.OfPlan) return false;
            CollisionPlan.Reset(plan, "");
            var row = CollisionPlan.Edit(plan, "");
            var from = preset.row;
            row.method = from.method;
            row.tolerance = from.tolerance;
            row.minDetail = from.minDetail;
            row.maxVertices = from.maxVertices;
            row.maxTriangles = from.maxTriangles;
            row.resolution = from.resolution;
            row.primitive = from.primitive;
            row.lod = from.lod;
            row.elements = from.elements;
            row.maxShapes = from.maxShapes;
            plan.target = preset.target;
            return true;
        }

        /// <summary>
        /// The preset a plan's model row is, or -1: by whether the model moves, the row's method and the settings
        /// that method reads, whatever the rows below set. A setting the method does not read is no difference.
        /// </summary>
        internal static int Matching(CollisionPlan.Model plan)
        {
            var row = CollisionPlan.Resolve(plan, "");
            for (int i = 0; i < All.Length; i++)
            {
                var preset = All[i];
                if (!preset.OfPlan || preset.target != plan.target) continue;
                var alone = new CollisionPlan.Model { target = preset.target };
                Apply(preset, alone);
                if (Same(row, CollisionPlan.Resolve(alone, ""), plan.target)) return i;
            }
            return -1;
        }

        /// <summary>The preset the Simplified mode's settings are (Surface), or -1.</summary>
        internal static int Matching(CollisionSimplifier.Settings simplified)
        {
            for (int i = 0; i < All.Length; i++)
                if (!All[i].OfPlan && SameSimplified(All[i].simplified, simplified)) return i;
            return -1;
        }

        static bool Same(CollisionPlan.Resolved a, CollisionPlan.Resolved b, CollisionPlan.Target target)
        {
            if (a.method != b.method) return false;
            var uses = CollisionPlan.Uses(a.method, target);
            bool Differs(CollisionPlan.Sets setting, bool differs) => (uses & setting) != 0 && differs;
            return !Differs(CollisionPlan.Sets.Tolerance, !Mathf.Approximately(a.tolerance, b.tolerance))
                && !Differs(CollisionPlan.Sets.MinDetail, !Mathf.Approximately(a.minDetail, b.minDetail))
                && !Differs(CollisionPlan.Sets.MaxVertices, a.maxVertices != b.maxVertices)
                && !Differs(CollisionPlan.Sets.MaxTriangles, a.maxTriangles != b.maxTriangles)
                && !Differs(CollisionPlan.Sets.Resolution, a.resolution != b.resolution)
                && !Differs(CollisionPlan.Sets.Primitive, a.primitive != b.primitive)
                && !Differs(CollisionPlan.Sets.Lod, a.lod != b.lod)
                && !Differs(CollisionPlan.Sets.MaxShapes, a.maxShapes != b.maxShapes)
                && !Differs(CollisionPlan.Sets.Elements, a.apart != b.apart);
        }

        static bool SameSimplified(CollisionSimplifier.Settings a, CollisionSimplifier.Settings b) =>
            Mathf.Approximately(a.maxError, b.maxError) && Mathf.Approximately(a.featureAngle, b.featureAngle) &&
            Mathf.Approximately(a.targetRatio, b.targetRatio) && a.targetTriangles == b.targetTriangles;
    }
}
