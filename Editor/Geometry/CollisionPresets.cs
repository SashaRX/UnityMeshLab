// CollisionPresets.cs — the Collision tab's starting points by kind of object: the mode and its settings.
// Pure data; the tab applies one and marks the one its settings match.

using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class CollisionPresets
    {
        internal sealed class Preset
        {
            internal string name, tooltip;
            internal bool convex;
            internal CollisionSimplifier.Settings simplified;
            internal CollisionMeshBuilder.ConvexDecompSettings hulls;
        }

        internal static readonly Preset[] All =
        {
            Simplified("Precise", "Static object, close fit: one mesh collider of about 1024 triangles, never more than 0.5% of the size off, edges turning by 15° kept.", 1024, .005f, 15f),
            Simplified("Standard", "Static object: walls, barriers, props. One mesh collider of about 256 triangles, never more than 1% of the size off (2 cm on 2 m), edges turning by 20° kept.",
                CollisionSimplifier.DefaultTriangles, CollisionSimplifier.BudgetMaxError, CollisionSimplifier.DefaultFeatureAngle),
            Simplified("Rough", "Static object far from the player or under other colliders: one mesh collider of about 64 triangles, never more than 3% of the size off, edges turning by 30° kept.", 64, .03f, 30f),
            Convex("Dynamic", "Moving object: up to 8 convex hulls, a box or an extruded profile where one fits.", 8),
            Convex("Dynamic Light", "Moving object, cheap: up to 4 convex hulls, a box or an extruded profile where one fits.", 4),
        };

        /// <summary>The tab's default: Standard.</summary>
        internal const int DefaultIndex = 1;

        static Preset Simplified(string name, string tooltip, int triangles, float maxError, float featureAngle) => new Preset
        {
            name = name, tooltip = tooltip,
            simplified = new CollisionSimplifier.Settings { targetTriangles = triangles, maxError = maxError, featureAngle = featureAngle },
            hulls = CollisionMeshBuilder.ConvexDecompSettings.Structural,
        };

        static Preset Convex(string name, string tooltip, int maxHulls)
        {
            var hulls = CollisionMeshBuilder.ConvexDecompSettings.Structural;
            hulls.maxHulls = maxHulls;
            return new Preset { name = name, tooltip = tooltip, convex = true, hulls = hulls,
                simplified = new CollisionSimplifier.Settings { maxError = CollisionSimplifier.DefaultMaxError, featureAngle = CollisionSimplifier.DefaultFeatureAngle } };
        }

        /// <summary>
        /// The preset these settings are, or -1. A convex preset leaves the largest closed gap and
        /// element preparation (a project's modules may turn it off) as they are.
        /// </summary>
        internal static int Matching(bool convex, CollisionSimplifier.Settings simplified, CollisionMeshBuilder.ConvexDecompSettings hulls)
        {
            for (int i = 0; i < All.Length; i++)
            {
                var preset = All[i];
                if (preset.convex != convex) continue;
                if (convex ? SameHulls(preset.hulls, hulls) : SameSimplified(preset.simplified, simplified)) return i;
            }
            return -1;
        }

        static bool SameSimplified(CollisionSimplifier.Settings a, CollisionSimplifier.Settings b) =>
            Mathf.Approximately(a.maxError, b.maxError) && Mathf.Approximately(a.featureAngle, b.featureAngle) &&
            Mathf.Approximately(a.targetRatio, b.targetRatio) && a.targetTriangles == b.targetTriangles;

        static bool SameHulls(CollisionMeshBuilder.ConvexDecompSettings preset, CollisionMeshBuilder.ConvexDecompSettings current)
        {
            preset.maxClosedGap = current.maxClosedGap;
            preset.prepareElements = current.prepareElements;
            return preset.Equals(current);
        }
    }
}
