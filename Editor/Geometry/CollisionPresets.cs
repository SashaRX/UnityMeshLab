// CollisionPresets.cs — the Collision tab's starting points by kind of object: the method and its settings.
// Pure data; the tab applies one and marks the one its settings match.

using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class CollisionPresets
    {
        /// <summary>How a collider is made: a proxy of the model's own parts, one simplified surface, a convex decomposition, one convex shape.</summary>
        internal enum Method { Proxy, Simplified, Convex, Shape }

        internal sealed class Preset
        {
            internal string name, tooltip;
            internal Method method;
            internal CollisionProxy.Settings proxy;
            internal CollisionSimplifier.Settings simplified;
            internal CollisionConvex.Settings shape;
        }

        internal static readonly Preset[] All =
        {
            Proxy("Static", "Static object: props, furniture, barriers, machines. One mesh collider of the model's own parts, none of them cut: a box or a convex shape where one follows a part, the part's simplified surface where none does, each within 2% of the model's size of it (4 cm on 2 m); parts under 4% of the size left out.",
                CollisionProxy.Settings.Default),
            Proxy("Static Fine", "Static object the player touches closely: the same collider within 1% of the model's size (2 cm on 2 m), parts under 2% of the size left out. About one and a half times the triangles of Static.",
                new CollisionProxy.Settings { tolerance = .01f, maxTriangles = 0, minDetail = .02f, maxVertices = 16 }),
            Proxy("Static Rough", "Static object far from the player, or a small one: the same collider within 4% of the model's size, parts under 6% of the size left out. A little over half the triangles of Static.",
                new CollisionProxy.Settings { tolerance = .04f, maxTriangles = 0, minDetail = .06f, maxVertices = 12 }),
            Shape("Dynamic", "Object that moves: a crate, a chair, a barrel, debris. One convex collider per mesh, nothing cut: the mesh's hull on at most 16 corners, a box where a box stands within 2% of its size. It closes what is hollow or bent in the mesh, as one shape must.",
                CollisionConvex.Settings.Default),
            Shape("Dynamic Primitive", "Object that moves, at the least cost: the closest of a box, a capsule and a sphere around each mesh (a box unless a round shape is clearly closer). Rougher than Dynamic.",
                new CollisionConvex.Settings { want = CollisionConvex.Want.Primitive, tolerance = .02f, maxVertices = 16 }),
            new Preset
            {
                name = "Surface", method = Method.Simplified,
                tooltip = "Walls, floors, stairs, ground, a building's shell: one mesh collider that follows the model's surface, about 256 triangles, never more than 1% of the size off (2 cm on 2 m), edges turning by 20° kept.",
                proxy = CollisionProxy.Settings.Default,
                simplified = DefaultSimplified,
                shape = CollisionConvex.Settings.Default,
            },
        };

        /// <summary>The tab's default: Static.</summary>
        internal const int DefaultIndex = 0;

        static CollisionSimplifier.Settings DefaultSimplified => new CollisionSimplifier.Settings
        {
            targetTriangles = CollisionSimplifier.DefaultTriangles, maxError = CollisionSimplifier.BudgetMaxError, featureAngle = CollisionSimplifier.DefaultFeatureAngle,
        };

        static Preset Proxy(string name, string tooltip, CollisionProxy.Settings proxy) => new Preset
        {
            name = name, tooltip = tooltip, method = Method.Proxy, proxy = proxy,
            simplified = DefaultSimplified, shape = CollisionConvex.Settings.Default,
        };

        static Preset Shape(string name, string tooltip, CollisionConvex.Settings shape) => new Preset
        {
            name = name, tooltip = tooltip, method = Method.Shape, proxy = CollisionProxy.Settings.Default,
            simplified = DefaultSimplified, shape = shape,
        };

        /// <summary>
        /// The preset these settings are, or -1: one of the method chosen, with that method's settings.
        /// No preset is a convex decomposition: that method's settings are its own.
        /// </summary>
        internal static int Matching(Method method, CollisionProxy.Settings proxy, CollisionSimplifier.Settings simplified,
            CollisionConvex.Settings shape)
        {
            for (int i = 0; i < All.Length; i++)
            {
                var preset = All[i];
                if (preset.method != method) continue;
                bool same = method == Method.Proxy ? SameProxy(preset.proxy, proxy)
                    : method == Method.Shape ? SameShape(preset.shape, shape)
                    : method == Method.Simplified && SameSimplified(preset.simplified, simplified);
                if (same) return i;
            }
            return -1;
        }

        /// <summary>
        /// A preset on a plan of parts: the model's row takes the preset's method and settings (a proxy on a model
        /// that stands still, one shape on a model that moves), the rows below keep what they set. A preset of
        /// another method (Surface) is not a plan's and changes nothing.
        /// </summary>
        internal static bool Apply(Preset preset, CollisionPlan.Model plan)
        {
            if (preset.method != Method.Proxy && preset.method != Method.Shape) return false;
            CollisionPlan.Reset(plan, "");
            var row = CollisionPlan.Edit(plan, "");
            if (preset.method == Method.Proxy)
            {
                plan.target = CollisionPlan.Target.Static;
                row.method = CollisionPlan.Method.Proxy;
                row.tolerance = preset.proxy.tolerance;
                row.minDetail = preset.proxy.minDetail;
                row.maxVertices = preset.proxy.maxVertices;
                row.maxTriangles = preset.proxy.maxTriangles;
                return true;
            }
            plan.target = CollisionPlan.Target.Dynamic;
            row.method = preset.shape.want == CollisionConvex.Want.Hull ? CollisionPlan.Method.Hull : CollisionPlan.Method.Primitive;
            if (row.method == CollisionPlan.Method.Primitive) row.primitive = (int)preset.shape.want;
            row.tolerance = preset.shape.tolerance;
            row.maxVertices = preset.shape.maxVertices;
            return true;
        }

        /// <summary>The preset a plan's model row is, or -1: by its method and that method's settings, whatever the rows below set.</summary>
        internal static int Matching(CollisionPlan.Model plan)
        {
            var row = CollisionPlan.Resolve(plan, "");
            if (row.method == CollisionPlan.Method.Proxy && plan.target == CollisionPlan.Target.Static)
                return Matching(Method.Proxy, CollisionPlan.Proxy(row), default, default);
            if ((row.method == CollisionPlan.Method.Hull || row.method == CollisionPlan.Method.Primitive) && plan.target == CollisionPlan.Target.Dynamic)
                return Matching(Method.Shape, default, default, CollisionPlan.Shape(row, row.method));
            return -1;
        }

        static bool SameProxy(CollisionProxy.Settings a, CollisionProxy.Settings b) =>
            Mathf.Approximately(a.tolerance, b.tolerance) && a.maxTriangles == b.maxTriangles &&
            Mathf.Approximately(a.minDetail, b.minDetail) && a.maxVertices == b.maxVertices;

        static bool SameShape(CollisionConvex.Settings a, CollisionConvex.Settings b) =>
            a.want == b.want && Mathf.Approximately(a.tolerance, b.tolerance) && a.maxVertices == b.maxVertices;

        static bool SameSimplified(CollisionSimplifier.Settings a, CollisionSimplifier.Settings b) =>
            Mathf.Approximately(a.maxError, b.maxError) && Mathf.Approximately(a.featureAngle, b.featureAngle) &&
            Mathf.Approximately(a.targetRatio, b.targetRatio) && a.targetTriangles == b.targetTriangles;
    }
}
