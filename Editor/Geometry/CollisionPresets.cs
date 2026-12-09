// CollisionPresets.cs — the Collision tab's starting points by kind of object: the method and its settings.
// Pure data; the tab applies one and marks the one its settings match.

using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class CollisionPresets
    {
        /// <summary>How a collider is made: boxes and convex shapes per element, one simplified surface, a convex decomposition.</summary>
        internal enum Method { Shapes, Simplified, Convex }

        internal sealed class Preset
        {
            internal string name, tooltip;
            internal Method method;
            internal CollisionShapes.Settings shapes;
            /// <summary>Shapes: a convex hull each (a moving object) or all in one mesh (a static one).</summary>
            internal bool shapesAsHulls;
            internal CollisionSimplifier.Settings simplified;
        }

        internal static readonly Preset[] All =
        {
            Shapes("Static", "Static object: props, furniture, barriers, machines. One mesh collider made of boxes and convex shapes, a shape per part of the model, each within 1.5% of the model's size of it (3 cm on 2 m); at most 32 shapes, parts under 4% of the size left out.",
                CollisionShapes.Settings.Default, false),
            Shapes("Static Rough", "Static object far from the player, or a small one: one mesh collider of at most 12 boxes and convex shapes, each within 3% of the model's size of it, parts under 6% of the size left out.",
                new CollisionShapes.Settings { tolerance = .03f, maxShapes = 12, minDetail = .06f, maxVertices = 12 }, false),
            Shapes("Dynamic", "Moving object: at most 8 convex colliders, boxes where a box follows the part, each within 2% of the model's size of it where 8 are enough; parts under 5% of the size left out.",
                new CollisionShapes.Settings { tolerance = .02f, maxShapes = 8, minDetail = .05f, maxVertices = 16 }, true),
            Shapes("Dynamic Light", "Moving object, cheap: at most 4 convex colliders, boxes where a box follows the part; parts under 8% of the size left out.",
                new CollisionShapes.Settings { tolerance = .03f, maxShapes = 4, minDetail = .08f, maxVertices = 12 }, true),
            new Preset
            {
                name = "Surface", method = Method.Simplified,
                tooltip = "Walls, floors, stairs, ground, a building's shell: one mesh collider that follows the model's surface, about 256 triangles, never more than 1% of the size off (2 cm on 2 m), edges turning by 20° kept.",
                shapes = CollisionShapes.Settings.Default,
                simplified = DefaultSimplified,
            },
        };

        /// <summary>The tab's default: Static.</summary>
        internal const int DefaultIndex = 0;

        static CollisionSimplifier.Settings DefaultSimplified => new CollisionSimplifier.Settings
        {
            targetTriangles = CollisionSimplifier.DefaultTriangles, maxError = CollisionSimplifier.BudgetMaxError, featureAngle = CollisionSimplifier.DefaultFeatureAngle,
        };

        static Preset Shapes(string name, string tooltip, CollisionShapes.Settings shapes, bool asHulls) => new Preset
        {
            name = name, tooltip = tooltip, method = Method.Shapes, shapes = shapes, shapesAsHulls = asHulls,
            simplified = DefaultSimplified,
        };

        /// <summary>
        /// The preset these settings are, or -1: one of the method chosen, with that method's settings.
        /// No preset is a convex decomposition: that method's settings are its own.
        /// </summary>
        internal static int Matching(Method method, CollisionShapes.Settings shapes, bool shapesAsHulls, CollisionSimplifier.Settings simplified)
        {
            for (int i = 0; i < All.Length; i++)
            {
                var preset = All[i];
                if (preset.method != method) continue;
                bool same = method == Method.Shapes ? preset.shapesAsHulls == shapesAsHulls && SameShapes(preset.shapes, shapes)
                    : method == Method.Simplified && SameSimplified(preset.simplified, simplified);
                if (same) return i;
            }
            return -1;
        }

        static bool SameShapes(CollisionShapes.Settings a, CollisionShapes.Settings b) =>
            Mathf.Approximately(a.tolerance, b.tolerance) && a.maxShapes == b.maxShapes &&
            Mathf.Approximately(a.minDetail, b.minDetail) && a.maxVertices == b.maxVertices;

        static bool SameSimplified(CollisionSimplifier.Settings a, CollisionSimplifier.Settings b) =>
            Mathf.Approximately(a.maxError, b.maxError) && Mathf.Approximately(a.featureAngle, b.featureAngle) &&
            Mathf.Approximately(a.targetRatio, b.targetRatio) && a.targetTriangles == b.targetTriangles;
    }
}
