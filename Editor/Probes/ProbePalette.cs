// ProbePalette.cs — the colours of the Light Probes tab that are no state of the
// interface: what a probe is for (its role), as the Scene view draws the probe and
// the tab's result names it, and the marks of the checks after a bake. One place, so the key under a result and the spheres in
// the scene cannot drift apart.
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class ProbePalette
    {
        /// <summary>A probe's colour by its role, in the order of <see cref="ProbeRole"/>.</summary>
        internal static readonly Color[] Roles =
        {
            new Color(.25f, .9f, .35f), new Color(1f, .6f, .1f), new Color(.35f, .75f, 1f), Color.white,
            new Color(1f, .35f, 1f), new Color(.95f, .9f, .3f), new Color(.2f, .95f, .95f),
        };

        internal static Color Role(ProbeRole role) => Roles[(int)role];

        /// <summary>After a bake: a probe the others predict badly, one they predict well, and where a probe is missing.</summary>
        internal static readonly Color Undersampled = new Color(1f, .2f, .2f);
        internal static readonly Color Redundant = new Color(.6f, .6f, .6f, .8f);
        internal static readonly Color Gap = new Color(.2f, 1f, .3f);

        static readonly Color[] Areas = { new Color(.95f, .85f, .25f), new Color(.35f, .75f, 1f), new Color(1f, .35f, .35f) };

        /// <summary>An area of the scene by its kind: a street, rooms, what is left out.</summary>
        internal static Color Area(ProbeAreaKind kind) => Areas[(int)kind];

        /// <summary>A LightProbeGroup of the scene, by its place in the list: neighbours in the list are far apart in hue.</summary>
        internal static Color Group(int index) => Color.HSVToRGB(index * .61803398875f % 1f, .65f, 1f);

        /// <summary>A group that is off.</summary>
        internal static readonly Color GroupOff = Color.gray;

        /// <summary>What stands behind the thing looked at: the other groups while one is marked.</summary>
        internal static Color Dimmed(Color color) => new Color(color.r, color.g, color.b, .25f);

        /// <summary>The ring round a dark baked probe, by how dark it is.</summary>
        internal static Color Dark(BakedProbeCheck.Darkness kind)
        {
            switch (kind)
            {
                case BakedProbeCheck.Darkness.Zero: return Color.magenta;
                case BakedProbeCheck.Darkness.Black: return Color.red;
                default: return new Color(1f, .55f, 0f);
            }
        }
    }
}
