// ProbePalette.cs — the colours of the Light Probes tab that are no state of the
// interface: what a probe is for (its role), as the Scene view draws the probe and
// the tab's result names it. One place, so the key under a result and the spheres in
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
    }
}
