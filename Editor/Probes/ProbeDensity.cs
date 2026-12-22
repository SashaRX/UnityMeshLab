// ProbeDensity.cs — the open ground's density as the Light Probes tab offers it, from fewer probes to sharper small shadows.
// A preset sets both ways of placing the probes: how far apart they stand by the air's structure
// (ProbeStructurePlacementSettings.Spaced), and for the check's rounds the places allowed to fail and how close new pairs and
// crossings may stand. Pure data.
using System;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class ProbeDensity
    {
        // The rounds: the share of places allowed to fail in percent, metres between new pairs, metres between crossings.
        public readonly float Target, Rounds, Crossings;
        // The structure: every spacing between probes times this.
        public readonly float Scale;

        private ProbeDensity(float target, float rounds, float crossings, float scale)
        {
            Target = target;
            Rounds = rounds;
            Crossings = crossings;
            Scale = scale;
        }

        // Sparse, Balanced (the defaults), Dense, Maximum.
        public static readonly ProbeDensity[] Presets =
        {
            new ProbeDensity(15f, 2f, 1.5f, 1.5f), new ProbeDensity(8f, 1.5f, .75f, 1f),
            new ProbeDensity(4f, 1f, .5f, .7f), new ProbeDensity(2f, .75f, .5f, .5f),
        };
        public const int Balanced = 1;

        // The preset the rounds' three numbers are; -1: none, set by hand.
        public static int IndexOf(float target, float rounds, float crossings) => Array.FindIndex(Presets, preset =>
            Mathf.Approximately(preset.Target, target) && Mathf.Approximately(preset.Rounds, rounds) && Mathf.Approximately(preset.Crossings, crossings));

        // The preset of these numbers; numbers set by hand for the rounds mean nothing to the structure, which takes Balanced.
        public static ProbeDensity Of(float target, float rounds, float crossings)
        {
            int index = IndexOf(target, rounds, crossings);
            return Presets[index < 0 ? Balanced : index];
        }

        // The preset whose scale stands closest to this one.
        public static int Nearest(float scale)
        {
            int nearest = 0;
            for (int i = 1; i < Presets.Length; i++)
                if (Mathf.Abs(Presets[i].Scale - scale) < Mathf.Abs(Presets[nearest].Scale - scale))
                    nearest = i;
            return nearest;
        }
    }
}
