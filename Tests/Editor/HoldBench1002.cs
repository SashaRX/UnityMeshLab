// HoldBench1002.cs: device timing of the Light Probes holds after PR 1002. Not part of the package: dropped into the
// package's Tests/Editor of a stand project and run with
//   Unity -projectPath <stand> -executeMethod SashaRX.UnityMeshLab.Tests.HoldBench1002.Run -holdScene <Assets/...unity> -holdOut <file>
// It reads only: the areas as the tab reads them (a UiJob of the same stage, each main-thread step timed and named by what
// it said it was doing), Unity's tetrahedra over the scene's probes, the colliders' test, the walks of the scene's roots.
// No placement calculation, no bake, nothing saved. The editor exits when it is done.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
{
    public static class HoldBench1002
    {
        const int Rounds = 3;
        static readonly List<string> lines = new List<string>();
        static string outPath;
        static Scene scene;
        static int round;
        static UiJob job;
        static ProbeAreaSet areas;
        static readonly FieldInfo first = typeof(UiJob).GetField("holdFirstDoing", BindingFlags.NonPublic | BindingFlags.Instance);
        static readonly FieldInfo last = typeof(UiJob).GetField("holdDoing", BindingFlags.NonPublic | BindingFlags.Instance);
        static readonly FieldInfo longest = typeof(UiJob).GetField("holdLongestDoing", BindingFlags.NonPublic | BindingFlags.Instance);

        static string Arg(string name, string fallback)
        {
            var args = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(args, name);
            return at >= 0 && at + 1 < args.Length ? args[at + 1] : fallback;
        }

        static double Ms(long from) => (Stopwatch.GetTimestamp() - from) * 1000.0 / Stopwatch.Frequency;

        public static void Run()
        {
            outPath = Path.GetFullPath(Arg("-holdOut", "HoldBench1002.txt"));
            try
            {
                string scenePath = Arg("-holdScene", null);
                if (scenePath == null)
                    scenePath = AssetDatabase.FindAssets("Level_Plan t:Scene").Select(AssetDatabase.GUIDToAssetPath).FirstOrDefault(path => Path.GetFileNameWithoutExtension(path) == "Level_Plan");
                long opening = Stopwatch.GetTimestamp();
                scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
                lines.Add($"scene {scenePath}, opened in {Ms(opening):0} ms, roots {scene.rootCount}, batch {Application.isBatchMode}, package {PackageVersion()}");
                Application.logMessageReceived += Heard;
                areas = ProbeAreaSet.Load(scene.path);
                lines.Add($"areas file {ProbeDraft.PathFor(ProbeAreaSet.Folder, scene.path)}: exists {File.Exists(ProbeDraft.PathFor(ProbeAreaSet.Folder, scene.path))}, areas {areas.areas.Count}");
                Roots();
                round = 0;
                // The rounds start a few editor frames in: the first frames after a scene opens are the editor's own.
                int frames = 0;
                EditorApplication.CallbackFunction wait = null;
                wait = () =>
                {
                    if (++frames < 10) return;
                    EditorApplication.update -= wait;
                    NextRound();
                };
                EditorApplication.update += wait;
            }
            catch (Exception error)
            {
                lines.Add("FAILED " + error);
                Finish(1);
            }
        }

        static string PackageVersion()
        {
            var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(UiJob).Assembly);
            return info == null ? "?" : info.version + " " + (info.git != null ? info.git.hash : info.resolvedPath);
        }

        static void Heard(string condition, string stack, LogType type)
        {
            if (condition.Contains("held the editor") || condition.Contains("[Hold]"))
                lines.Add("  LOG " + condition);
        }

        // The walks a stepped read makes in one call each: the longest over the scene's roots.
        static void Roots()
        {
            double worstRenderers = 0, worstTransforms = 0;
            string rendererRoot = null, transformRoot = null;
            int renderers = 0, transforms = 0, mostRenderers = 0, mostTransforms = 0;
            foreach (var root in scene.GetRootGameObjects())
            {
                long from = Stopwatch.GetTimestamp();
                int count = root.GetComponentsInChildren<Renderer>(true).Length;
                double ms = Ms(from);
                renderers += count;
                if (ms > worstRenderers) { worstRenderers = ms; rendererRoot = root.name; mostRenderers = count; }
                from = Stopwatch.GetTimestamp();
                count = root.GetComponentsInChildren<Transform>(true).Length;
                ms = Ms(from);
                transforms += count;
                if (ms > worstTransforms) { worstTransforms = ms; transformRoot = root.name; mostTransforms = count; }
            }
            lines.Add($"scene: {renderers} renderers, {transforms} transforms");
            lines.Add($"GetComponentsInChildren<Renderer> of one root, the longest: {worstRenderers:0.0} ms ({rendererRoot}, {mostRenderers})");
            lines.Add($"GetComponentsInChildren<Transform> of one root, the longest: {worstTransforms:0.0} ms ({transformRoot}, {mostTransforms})");
        }

        static void NextRound()
        {
            if (round >= Rounds)
            {
                AfterRounds();
                return;
            }
            round++;
            var steps = new List<(double ms, string first, string last, string longest)>();
            ProbeAreaScope read = null;
            long began = Stopwatch.GetTimestamp();
            // A fresh set each round, as a tab opened anew: nothing of the round before is kept by the set.
            var set = round == 1 ? areas : ProbeAreaSet.Load(scene.path);
            // The structure is read with the areas when a Rooms area asks for it: one is added here, in memory only, when
            // the file has none (the tab adds it at a scene's first calculation). Nothing is saved.
            bool has = set.areas.Any(area => area.enabled && area.structure && area.kind == ProbeAreaKind.Rooms);
            if (!has)
                set.areas.Add(new ProbeArea { kind = ProbeAreaKind.Rooms, name = ProbeAreaSet.StructureAreaName, structure = true });
            lines.Add($"round {round} begins: {set.areas.Count} areas ({string.Join(", ", set.areas.Select(area => area.name + ":" + area.kind + (area.enabled ? "" : " off") + (area.structure ? " structure" : "") + (area.HasRule ? " rule" : "") + " " + area.objects.Count + " objects " + area.boxes.Count + " boxes"))}), "
                + (has ? "the file has the structure area" : "the structure area added in memory"));
            job = new UiJob("HoldBench")
                .InSlices("Reading the areas", () => Timed(() => set.Resolving(scene, true, true, scope => read = scope), steps));
            job.Then((outcome, error) =>
            {
                double total = Ms(began);
                lines.Add($"round {round}: {outcome}{(error != null ? " " + error.Message : "")}, {steps.Count} main-thread steps, {steps.Sum(step => step.ms):0} ms in them, "
                    + $"{total:0} ms wall, longest {(steps.Count > 0 ? steps.Max(step => step.ms) : 0):0.0} ms, over 50 ms: {steps.Count(step => step.ms > 50)}, over 20 ms: {steps.Count(step => step.ms > 20)}");
                if (read != null)
                    lines.Add($"  scope: rooms {read.Of(ProbeAreaKind.Rooms).Count}, streets {read.Of(ProbeAreaKind.Street).Count}, volumes {read.Volumes.Count}, missing {read.Missing.Count}");
                for (int i = 0; i < steps.Count; i++)
                {
                    if (steps[i].ms > 20)
                        lines.Add($"  step {i}: {steps[i].ms:0.0} ms; said first \"{steps[i].first}\", last \"{steps[i].last}\", longest ended part \"{steps[i].longest}\"");
                }
                // By what the steps said last: where the stage's main-thread time goes.
                foreach (var group in steps.GroupBy(step => step.last ?? "(nothing said)").OrderByDescending(group => group.Sum(step => step.ms)).Take(12))
                    lines.Add($"  {group.Sum(step => step.ms),7:0.0} ms in {group.Count(),5} steps, longest {group.Max(step => step.ms),6:0.0}: {group.Key}");
                // The next round from the editor's update, the job of this one over (delayCall does not run out of focus).
                EditorApplication.update += Next;
            });
            if (!job.Start())
            {
                lines.Add($"round {round}: the job did not start ({UiJob.BusyReason})");
                Finish(1);
            }
        }

        static void Next()
        {
            EditorApplication.update -= Next;
            NextRound();
        }

        static IEnumerator<float> Timed(Func<IEnumerator<float>> make, List<(double ms, string first, string last, string longest)> steps)
        {
            using (var inner = make())
            {
                while (true)
                {
                    long from = Stopwatch.GetTimestamp();
                    bool more = inner.MoveNext();
                    steps.Add((Ms(from), (string)first.GetValue(job), (string)last.GetValue(job), (string)longest.GetValue(job)));
                    if (!more) yield break;
                    yield return inner.Current;
                }
            }
        }

        static void AfterRounds()
        {
            try
            {
                Tetrahedra();
                Colliders();
                Reveal();
                Finish(0);
            }
            catch (Exception error)
            {
                lines.Add("FAILED " + error);
                Finish(1);
            }
        }

        // Unity's tetrahedra over the probes the draft's measure would take: the scene's draft, else its LightProbeGroups.
        static void Tetrahedra()
        {
            var draft = ProbeDraft.Load(scene.path);
            var positions = draft.probes.Select(probe => probe.position).ToList();
            string source = $"the draft ({ProbeDraft.PathFor(ProbeDraft.Folder, scene.path)})";
            if (positions.Count == 0)
            {
                foreach (var group in UnityEngine.Object.FindObjectsByType<LightProbeGroup>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                    positions.AddRange(group.probePositions.Select(group.transform.TransformPoint));
                source = "the scene's LightProbeGroups";
            }
            if (positions.Count == 0 && LightmapSettings.lightProbes != null)
            {
                positions.AddRange(LightmapSettings.lightProbes.positions);
                source = "the baked probes";
            }
            lines.Add($"probes for the tetrahedra: {positions.Count} from {source}");
            if (positions.Count < 4) return;
            var array = positions.ToArray();
            var times = new List<double>();
            int tetrahedra = 0;
            for (int i = 0; i < 5; i++)
            {
                long from = Stopwatch.GetTimestamp();
                Lightmapping.Tetrahedralize(array, out int[] indices, out Vector3[] _);
                times.Add(Ms(from));
                tetrahedra = indices.Length / 4;
            }
            lines.Add($"Lightmapping.Tetrahedralize, {positions.Count} probes, {tetrahedra} tetrahedra: " + string.Join(", ", times.Select(ms => ms.ToString("0.0"))) + " ms");
            // Half and a quarter of them: how the call grows.
            foreach (int part in new[] { 2, 4 })
            {
                var some = array.Where((_, index) => index % part == 0).ToArray();
                long from = Stopwatch.GetTimestamp();
                Lightmapping.Tetrahedralize(some, out int[] _, out Vector3[] _);
                lines.Add($"Lightmapping.Tetrahedralize, {some.Length} probes: {Ms(from):0.0} ms");
            }
            long hull = Stopwatch.GetTimestamp();
            var preparing = new ProbeQuality.Preparing(positions, new ProbeLayoutSettings(), Lightmapping.Tetrahedralize, () => ProbeRun.ColliderTest(scene), null, null);
            var steps = new List<double>();
            using (var reading = preparing.Steps())
            {
                while (true)
                {
                    long from = Stopwatch.GetTimestamp();
                    bool more = reading.MoveNext();
                    steps.Add(Ms(from));
                    if (!more) break;
                }
            }
            lines.Add($"ProbeQuality.Preparing.Steps: {steps.Count} steps, " + string.Join(", ", steps.Select(ms => ms.ToString("0.0"))) + $" ms; {Ms(hull):0} ms in all");
            long finish = Stopwatch.GetTimestamp();
            preparing.Finish();
            lines.Add($"ProbeQuality.Preparing.Finish (a worker's part in the tab): {Ms(finish):0.0} ms");
        }

        static void Colliders()
        {
            long from = Stopwatch.GetTimestamp();
            var solid = ProbeRun.ColliderTest(scene);
            lines.Add($"ProbeRun.ColliderTest (the physics synced): {Ms(from):0.0} ms");
            var bounds = new Bounds(Vector3.zero, new Vector3(200f, 20f, 200f));
            var random = new System.Random(1);
            from = Stopwatch.GetTimestamp();
            int inside = 0;
            for (int i = 0; i < 256; i++)
            {
                var point = bounds.min + Vector3.Scale(bounds.size, new Vector3((float)random.NextDouble(), (float)random.NextDouble(), (float)random.NextDouble()));
                if (solid(point)) inside++;
            }
            lines.Add($"256 points asked of the colliders: {Ms(from):0.00} ms ({inside} inside)");
        }

        static void Reveal()
        {
            if (Arg("-holdReveal", "1") != "1") return;
            string file = Path.Combine(Path.GetDirectoryName(outPath), "HoldBench1002_reveal.txt");
            var text = Enumerable.Range(0, 40000).Select(i => $"#{i} a line of a report as long as a probe's line is, with its place and its reason, about this long in all").ToList();
            long from = Stopwatch.GetTimestamp();
            WholeFile.WriteAllLines(file, text);
            lines.Add($"WholeFile.WriteAllLines, {text.Count} lines, {new FileInfo(file).Length / 1024} KB: {Ms(from):0.0} ms");
            from = Stopwatch.GetTimestamp();
            EditorUtility.RevealInFinder(file);
            lines.Add($"EditorUtility.RevealInFinder: {Ms(from):0.0} ms");
        }

        static void Finish(int code)
        {
            Application.logMessageReceived -= Heard;
            lines.Add("over-budget stages the jobs named: " + string.Join("; ", UiJob.OverBudget.Select(pair => pair.Key + " " + (pair.Value * 1000).ToString("0") + " ms")));
            File.WriteAllLines(outPath, lines);
            UnityEngine.Debug.Log("[HoldBench1002] written to " + outPath + "\n" + string.Join("\n", lines));
            EditorApplication.Exit(code);
        }
    }
}
