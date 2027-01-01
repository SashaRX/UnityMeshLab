using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine.Profiling;

namespace SashaRX.MeshLab
{
    // Where the time of a calculation goes, summed per phase over a run: Unity's tetrahedralization, the lookup of the
    // tetrahedra, the predictor of thinning and optimisation, the use points' check and the edges through walls. A phase that
    // calls another includes it (the check fills the lookup's cells). Reset when a run starts, read into its notes when it ends.
    internal static class ProbeTimings
    {
        public const string Tetrahedralize = "Lightmapping.Tetrahedralize";
        public const string HullBuild = "tetrahedra mapped to probes";
        public const string HullCells = "lookup cells filled";
        public const string Predictor = "predictor (thinning, optimisation)";
        public const string Evaluate = "use points: coverage and leaks";
        public const string Diagnose = "edges through walls";
        public const string Space = "rooms' space and triangles";
        // The open space's measurement of the whole set, made once per round, merge, clean-up pass and support tried.
        public const string OutdoorTetrahedra = "open space: tetrahedra of the whole set";
        public const string OutdoorLookup = "open space: tetrahedra filed by cells";
        public const string OutdoorPlaces = "open space: places measured";

        private static readonly object Lock = new object();
        private static readonly Dictionary<string, (long ticks, int calls)> Totals = new Dictionary<string, (long, int)>();

        public static void Reset()
        {
            lock (Lock)
                Totals.Clear();
        }

        public static Scope Measure(string phase) => new Scope(phase, Stopwatch.GetTimestamp());

        public static void Add(string phase, long ticks)
        {
            lock (Lock)
            {
                Totals.TryGetValue(phase, out var total);
                Totals[phase] = (total.ticks + ticks, total.calls + 1);
            }
        }

        public static IReadOnlyList<(string phase, double seconds, int calls)> Read()
        {
            lock (Lock)
                return Totals.Select(entry => (entry.Key, entry.Value.ticks / (double)Stopwatch.Frequency, entry.Value.calls))
                    .OrderByDescending(entry => entry.Item2).ToList();
        }

        // One line for the notes: the phases, longest first, and the memory the editor reached.
        public static string Note()
        {
            var phases = Read();
            if (phases.Count == 0)
                return null;
            // The Mono heap grows to the most the run needed and is seldom given back: the peak of the managed memory.
            return "Time by phase (a phase includes those it calls): " + string.Join(", ", phases.Select(entry => $"{entry.phase} {UiNumber.Of(entry.seconds, "0.0")} s ({entry.calls})"))
                + $"; managed memory now {GC.GetTotalMemory(false) / (1 << 20)} MB, Mono heap {Profiler.GetMonoHeapSizeLong() / (1 << 20)} MB.";
        }

        public readonly struct Scope : IDisposable
        {
            private readonly string _phase;
            private readonly long _start;

            public Scope(string phase, long start)
            {
                _phase = phase;
                _start = start;
            }

            public void Dispose() => Add(_phase, Stopwatch.GetTimestamp() - _start);
        }
    }
}
