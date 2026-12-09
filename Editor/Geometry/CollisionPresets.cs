// CollisionPresets.cs — the Collision tab's starting points by kind of object: the method and its settings.
// Pure data; the tab applies one and marks the one its settings match.

using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class CollisionPresets
    {
        /// <summary>How a collider is made: a proxy of the model's own parts, one simplified surface, a convex decomposition.</summary>
        internal enum Method { Proxy, Simplified, Convex }

        internal sealed class Preset
        {
            internal string name, tooltip;
            internal Method method;
            internal CollisionProxy.Settings proxy;
            internal CollisionSimplifier.Settings simplified;
        }

        internal static readonly Preset[] All =
        {
            Proxy("Static", "Static object: props, furniture, barriers, machines. One mesh collider of the model's own parts, none of them cut: a box or a convex shape where one follows a part, the part's simplified surface where none does, each within 2% of the model's size of it (4 cm on 2 m); parts under 4% of the size left out.",
                CollisionProxy.Settings.Default),
            Proxy("Static Fine", "Static object the player touches closely: the same collider within 1% of the model's size (2 cm on 2 m), parts under 2% of the size left out. About one and a half times the triangles of Static.",
                new CollisionProxy.Settings { tolerance = .01f, maxTriangles = 0, minDetail = .02f, maxVertices = 16 }),
            Proxy("Static Rough", "Static object far from the player, or a small one: the same collider within 4% of the model's size, parts under 6% of the size left out. A little over half the triangles of Static.",
                new CollisionProxy.Settings { tolerance = .04f, maxTriangles = 0, minDetail = .06f, maxVertices = 12 }),
            new Preset
            {
                name = "Surface", method = Method.Simplified,
                tooltip = "Walls, floors, stairs, ground, a building's shell: one mesh collider that follows the model's surface, about 256 triangles, never more than 1% of the size off (2 cm on 2 m), edges turning by 20° kept.",
                proxy = CollisionProxy.Settings.Default,
                simplified = DefaultSimplified,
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
            simplified = DefaultSimplified,
        };

        /// <summary>
        /// The preset these settings are, or -1: one of the method chosen, with that method's settings.
        /// No preset is a convex decomposition: that method's settings are its own.
        /// </summary>
        internal static int Matching(Method method, CollisionProxy.Settings proxy, CollisionSimplifier.Settings simplified)
        {
            for (int i = 0; i < All.Length; i++)
            {
                var preset = All[i];
                if (preset.method != method) continue;
                bool same = method == Method.Proxy ? SameProxy(preset.proxy, proxy)
                    : method == Method.Simplified && SameSimplified(preset.simplified, simplified);
                if (same) return i;
            }
            return -1;
        }

        static bool SameProxy(CollisionProxy.Settings a, CollisionProxy.Settings b) =>
            Mathf.Approximately(a.tolerance, b.tolerance) && a.maxTriangles == b.maxTriangles &&
            Mathf.Approximately(a.minDetail, b.minDetail) && a.maxVertices == b.maxVertices;

        static bool SameSimplified(CollisionSimplifier.Settings a, CollisionSimplifier.Settings b) =>
            Mathf.Approximately(a.maxError, b.maxError) && Mathf.Approximately(a.featureAngle, b.featureAngle) &&
            Mathf.Approximately(a.targetRatio, b.targetRatio) && a.targetTriangles == b.targetTriangles;
    }
}
