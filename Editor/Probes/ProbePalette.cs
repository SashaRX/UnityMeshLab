// ProbePalette.cs — the colours of the Light Probes tab that are no state of the
// interface: what a probe is for (its class), as the Scene view draws the probe and
// the tab's result names it, and the marks of the checks after a bake. One place, so the key under a result and the spheres in
// the scene cannot drift apart.
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class ProbePalette
    {
        /// <summary>A probe's colour by its class, in the order of <see cref="ProbeClass"/>.</summary>
        internal static readonly Color[] Classes =
        {
            new Color(1f, .6f, .1f), new Color(.35f, .75f, 1f), Color.white, new Color(.25f, .9f, .35f),
            new Color(1f, .35f, 1f), new Color(.2f, .95f, .95f),
        };

        internal static Color Class(ProbeClass probeClass) => Classes[(int)probeClass];

        /// <summary>After a bake: a probe the others predict badly, one they predict well, and where a probe is missing.</summary>
        internal static readonly Color Undersampled = new Color(1f, .2f, .2f);
        internal static readonly Color Redundant = new Color(.6f, .6f, .6f, .8f);
        internal static readonly Color Gap = new Color(.2f, 1f, .3f);

        /// <summary>After a bake: a probe that holds nothing the others do not give, one that holds much, and what is between.</summary>
        internal static readonly Color ValueLow = new Color(.35f, .45f, .7f, .8f);
        internal static readonly Color ValueHigh = new Color(1f, .85f, .2f);

        internal static Color Value(float value) => Color.Lerp(ValueLow, ValueHigh, Mathf.Clamp01(value));

        /// <summary>The lines Unity blends light along, between the probes.</summary>
        internal static readonly Color Links = new Color(1f, .92f, .4f, .35f);

        /// <summary>A place the player can be at that is outside the probes, and one that gets light from behind a wall.</summary>
        internal static readonly Color Outside = new Color(1f, .5f, 0f);
        internal static readonly Color BehindWall = Color.red;

        /// <summary>The air's light, in the order of <see cref="ProbeAirLight"/>: in the sun, in its shadow, under cover, in a room.</summary>
        internal static readonly Color[] AirLights =
        {
            new Color(1f, .85f, .2f), new Color(.25f, .45f, 1f), new Color(.7f, .4f, .9f), new Color(.3f, .85f, .45f),
        };

        internal static Color Air(ProbeAirLight light) => AirLights[(int)light];

        /// <summary>A cell of a layer of the air: its light's colour, or with volumes told apart a shade of it by the volume.</summary>
        internal static Color AirCell(ProbeAirLight light, int volume, bool byVolume)
        {
            var color = Air(light);
            if (byVolume)
            {
                // A shade per volume that stays the light's colour: neighbours of one light are told apart, the light is still read.
                float turn = (uint)(volume * 2654435761u) / 4294967296f;
                color = Color.Lerp(color, Color.HSVToRGB(turn, .8f, 1f), .45f);
            }
            color.a = .55f;
            return color;
        }

        /// <summary>A probe placed by hand, as the result is compared with them.</summary>
        internal static readonly Color Reference = new Color(1f, 1f, 1f, .8f);

        /// <summary>What only helps to read the rest: the box of the voxel grid, the line from where a moved candidate was found.</summary>
        internal static readonly Color Faint = new Color(1f, 1f, 1f, .5f);

        /// <summary>The run's candidates as its author looks at them: one a check turned down, a neighbour room's, the two of a pair.</summary>
        internal static readonly Color Rejected = new Color(1f, .2f, .2f, .7f);
        internal static readonly Color Context = new Color(.6f, .6f, .6f, .8f);
        internal static readonly Color Pair = new Color(.3f, 1f, .3f, .6f);

        /// <summary>
        /// The point inspector: an edge of the tetrahedron and one that crosses geometry, the line to a probe that
        /// lights the point and to one behind a wall.
        /// </summary>
        internal static readonly Color Edge = new Color(.8f, .8f, .8f, .6f);
        internal static readonly Color EdgeCrossing = new Color(1f, .3f, 1f, .9f);
        internal static readonly Color Lighting = new Color(.3f, 1f, .4f);
        internal static readonly Color Blocked = new Color(1f, .25f, .2f);

        /// <summary>
        /// What is singled out in the Scene view: the chosen probe, a pinned one, the inspected point, a hand-placed
        /// probe the result has no match for.
        /// </summary>
        internal static readonly Color Marked = Color.white;

        /// <summary>The ring round a draft probe with a problem, and the dark centre under a dark probe's colour.</summary>
        internal static readonly Color Issue = Color.red;
        internal static readonly Color DarkCore = Color.black;

        /// <summary>The run as its author looks at it: a place not enclosed, an opening between rooms, a candidate two rooms claim.</summary>
        internal static readonly Color Unenclosed = Color.red;
        internal static readonly Color Opening = Color.yellow;
        internal static readonly Color Ambiguous = Color.magenta;

        /// <summary>A colour of the voxel layer as its key shows it: without the layer's transparency.</summary>
        internal static Color Solid(Color32 color) => new Color32(color.r, color.g, color.b, 255);

        static readonly Color[] Areas = { new Color(.95f, .85f, .25f), new Color(.35f, .75f, 1f), new Color(1f, .35f, .35f), new Color(.75f, .55f, 1f) };

        /// <summary>An area of the scene by its kind: a street, rooms, what is left out, the calculation's volume.</summary>
        internal static Color Area(ProbeAreaKind kind) => Areas[(int)kind];

        /// <summary>A room found in the geometry: hues from yellow to cyan only, apart from the red and blue the A* graph's
        /// gizmos and the problem marks draw in, so a room's outline is never read as one of them.</summary>
        internal static Color FoundRoom(int index) => Color.HSVToRGB(.12f + index * .61803398875f % 1f * .36f, .75f, 1f);

        /// <summary>The floor of a found room under its outline, in the outline's colour: faint, stronger for the picked room.</summary>
        internal static Color FoundRoomFloor(Color outline, bool picked) => new Color(outline.r, outline.g, outline.b, picked ? .3f : .12f * outline.a);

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
