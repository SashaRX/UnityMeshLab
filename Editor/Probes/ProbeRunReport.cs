using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    // A finished run as a text file: what was asked, what the scene gave, every place that is not enclosed with what stands
    // around it, the wall openings the player cannot pass, the places the layout left with a problem and every candidate with
    // its check. For reading a run without the editor, and for sending it. The lines are pure but for the renderers around an
    // unenclosed place, which are read from the scene on the main thread (ReadNear) when one is given.
    internal static class ProbeRunReport
    {
        // How far around an unenclosed place and a wall opening things are listed, metres, and how many of them.
        public const float LeakReach = .3f, OpeningReach = .2f;
        public const int LeaksListed = 30, CollidersListed = 6;

        // Reports are editor data, not assets: under Library/, one file per scene path, the last one saved (scenes not yet saved
        // share one file; the first line of a report names its scene).
        public static string Folder => Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/MeshLab/ProbeReports"));

        public static string PathFor(string folder, string scenePath) => Path.ChangeExtension(ProbeDraft.PathFor(folder, scenePath), ".txt");

        public static string Write(ProbeRunResult result, IEnumerable<string> lines) => Write(Folder, string.IsNullOrEmpty(result.ScenePath) ? "unsaved scene" : result.ScenePath, lines);

        // The file a result's report is written to (the project's folder is asked on the main thread): what a job reads
        // before its worker writes the lines there.
        public static string PathOf(ProbeRunResult result) => PathFor(Folder, string.IsNullOrEmpty(result.ScenePath) ? "unsaved scene" : result.ScenePath);

        internal static string Write(string folder, string scenePath, IEnumerable<string> lines)
        {
            string path = PathFor(folder, scenePath);
            WholeFile.WriteAllLines(path, lines);
            return path;
        }

        // `settings` is what the run was asked for (null: not known); `scene` the run's scene when it is still open, for the
        // renderers around an unenclosed place (default: left out); `stale` when the scene was changed since the run.
        // In one call on the main thread: a tab's job reads the scene in steps (ReadNear) and makes the lines on a worker.
        public static List<string> Lines(ProbeRunResult result, ProbeRunSettings settings, Scene scene = default, bool stale = false)
        {
            Near near = null;
            ProbeSceneStructureReader.RunToEnd(ReadNear(result, scene, read => near = read));
            return LinesWith(result, settings, near, stale);
        }

        // The lines with the scene's part read before (ReadNear; null: left out). No Unity object in it: safe on a worker,
        // whose sign of life `alive` is (asked at each place whose colliders are looked for through the run's triangles).
        public static List<string> LinesWith(ProbeRunResult result, ProbeRunSettings settings, Near near, bool stale = false, Action alive = null)
        {
            var lines = Lines(result, settings, near, stale, true, alive);
            // The whole set by the common measure, under the first line (the time and the scene): the numbers a run is compared
            // with another by come before the thousands of lines of its probes.
            if (result.Quality != null)
                lines.InsertRange(1, QualityLines(result.Quality, result.QualityCheck?.Sources));
            return lines;
        }

        // How many objects with a problem the whole set's measure lists.
        public const int QualityListed = 30;
        public const string QualityTitle = "── the whole set, by the common measure ──";

        // The whole set by the common measure (ProbeQuality): its counts, the player's problem places room by room (most
        // first) and the objects with a problem, each with the surface before the heaviest probe it sees through a wall.
        internal static List<string> QualityLines(ProbeQualityReport quality, IReadOnlyList<ProbeGeometrySource> sources)
        {
            var lines = new List<string>
            {
                QualityTitle,
                $"probes: {quality.Probes}; in colliders {quality.ProbesInColliders}{ProbeResultSummary.MovingObjects(quality)}; pairs closer than {ProbeQualityReport.PairDistance:0.#} m: {quality.ClosePairs}{ProbeResultSummary.OpeningPairs(quality)}",
                $"places of the player: {quality.Players}; outside the probes {quality.PlayersOutside}{Share(quality.PlayersOutside, quality.Players)}, "
                    + $"light from behind a wall {quality.PlayersLeaking}{Share(quality.PlayersLeaking, quality.Players)}",
                $"objects lit by the probes: {quality.Objects}; outside the probes {quality.ObjectsOutside}{Share(quality.ObjectsOutside, quality.Objects)}, "
                    + $"light from behind a wall {quality.ObjectsLeaking}{Share(quality.ObjectsLeaking, quality.Objects)}",
            };
            var rooms = quality.Problems.Where(problem => !problem.receiver.IsObject)
                .GroupBy(problem => string.IsNullOrEmpty(problem.receiver.zone) ? ProbeResultSummary.NoZone : problem.receiver.zone)
                .OrderByDescending(room => room.Count()).ThenBy(room => room.Key, StringComparer.Ordinal);
            foreach (var room in rooms)
                lines.Add($"places of the player, {room.Key}: outside the probes {room.Count(problem => !problem.inside)}, "
                    + $"light from behind a wall {room.Count(problem => problem.inside)}");
            var objects = quality.Problems.Where(problem => problem.receiver.IsObject).OrderByDescending(problem => problem.inside ? problem.leak : float.MaxValue).ToList();
            foreach (var problem in objects.Take(QualityListed))
            {
                string past = sources != null && problem.wall >= 0 && problem.wall < sources.Count ? $", most of it past {sources[problem.wall].path}" : "";
                lines.Add($"object {problem.receiver.name} at {problem.receiver.position:F2}: "
                    + (problem.inside ? $"light from behind a wall {problem.leak:0.00}{past}" : "outside the probes"));
            }
            if (objects.Count > QualityListed)
                lines.Add($"and {objects.Count - QualityListed} more objects with a problem");
            lines.Add("");
            return lines;
        }

        static string Share(int part, int whole) => whole > 0 ? $" ({100f * part / whole:0.0} %)" : "";

        // `header`: the time, the scene and the stale note; the open space after the rooms goes without them, under the rooms'.
        private static List<string> Lines(ProbeRunResult result, ProbeRunSettings settings, Near near, bool stale, bool header, Action alive)
        {
            // Rooms and the open space after them: the two halves one after the other, each as it came out.
            if (result.RoomsHalf != null && result.OpenSpace != null)
            {
                var both = LinesWith(result.RoomsHalf, settings, near, stale, alive);
                if (result.Quality != null)
                    both.Insert(1, "the rooms, as measured with their own probes alone: the open space's probes may close in a problem place named here");
                both.Add("");
                both.Add("── the open space, calculated after the rooms ──");
                both.AddRange(Lines(result.OpenSpace, null, near, stale, false, alive));
                both.Add("");
                both.Add($"time of both: {result.Seconds:0.0} s");
                return both;
            }
            var lines = new List<string>();
            if (header)
                lines.Add($"{DateTime.Now:O} {(string.IsNullOrEmpty(result.ScenePath) ? "(unsaved scene)" : result.ScenePath)}");
            lines.Add(result.Outdoor != null ? "open space (no lattice; coverage and light from behind a wall are not checked)"
                : $"rooms: {(result.Zones != null ? string.Join(", ", result.Zones) : "")}");
            if (stale && header)
                lines.Add("the scene was changed during or after this run: the report is of the geometry as it was");
            if (result.Interrupted)
                lines.Add("the run was stopped part-way: what was put together so far");
            if (settings != null)
                lines.Add($"asked for: player radius {settings.Space.PoseRadius} m, height {settings.Space.PoseHeight} m; cell {settings.Space.CellSize} m; margin {settings.Margin} m; "
                    + $"small objects up to {settings.ProxyMaxSize} m as boxes; min spacing {settings.MinSpacing} m; redundancy {settings.RedundancyError}; "
                    + (settings.FillSpacing > 0f ? $"volume fill every {settings.FillSpacing} m; " : "no volume fill; ")
                    + (settings.LightSources ? "probes at baked lamps; " : "no probes at lamps; ")
                    + (settings.GlassIsolates ? "glass separates light" : "glass is clear: it does not separate light"));
            lines.Add($"time: {result.Seconds:0.0} s");
            lines.AddRange(ProbeDebugView.Stats(result));

            // Rooms calculated one at a time leave the last room's space behind: nothing of it describes the run.
            var space = result.Rooms == null ? result.Analysis : null;
            if (space != null)
            {
                var grid = space.Grid;
                lines.Add($"grid origin {grid.Origin} in its axes, turned {grid.Rotation.eulerAngles.y:0.00}° about the vertical");
                if (result.Sources != null)
                {
                    var kinds = result.Sources.GroupBy(source => source.kind).OrderBy(sources => sources.Key);
                    lines.Add($"geometry: {result.Sources.Count} sources ({string.Join(", ", kinds.Select(sources => sources.Key + " " + sources.Count()))})");
                }
                var colliders = result.Colliders;
                if (colliders != null)
                    lines.Add($"colliders that stop the player: {colliders.Meshes} mesh, {colliders.Boxes} box, {colliders.Spheres} sphere, {colliders.Capsules} capsule, "
                        + $"{colliders.Skipped} skipped, {colliders.Triangles.Length} triangles");
                if (space.TruncatedCells > 0)
                    lines.Add($"free space cut at the edge of the region: {space.TruncatedCells} cells");
                foreach (var leak in space.Leaks.Take(LeaksListed))
                {
                    alive?.Invoke();
                    lines.Add($"not enclosed: {leak.zone}, {leak.cells} cells, centre {leak.bounds.center:F2}, size {leak.bounds.size:F2}; " + (leak.opening
                        ? $"an opening to the outside ({(leak.window ? "window" : "door")}), room {ZoneName(space, leak.roomZone)}, floor at {leak.floor:0.00}"
                        : "a hole"));
                    // The renderers are the scene's of this moment, told from the run's by path alone: after a change, said so.
                    if (near != null)
                        lines.AddRange(near.Of(leak).Select(line => (stale ? "  near, as the scene is now: " : "  near: ") + line));
                    lines.AddRange(CollidersNear(colliders, leak.bounds, LeakReach, int.MaxValue).Select(name => "  near: collider " + name));
                }
                if (space.Leaks.Count > LeaksListed)
                    lines.Add($"and {space.Leaks.Count - LeaksListed} more places not enclosed");
                lines.AddRange(space.Glazed.Select(window => $"glazed {(window.window ? "window" : "door")} {window.width:0.00}×{window.top - window.bottom:0.00} m at {window.center:F2}, "
                    + $"room {ZoneName(space, window.roomZone)}"));
                lines.AddRange(BlockedOpenings(space, colliders, alive).Select(line => "opening closed to the player: " + line));
                lines.AddRange(space.Exits.Select(exit => $"opening from {ZoneName(space, exit.zoneA)} into floor filed under no room at {exit.bounds.center:F2}, "
                    + $"size {exit.bounds.size:F2}: probes on the room's side only; give the part behind it a zone to calculate it"));
            }

            if (result.Outdoor != null)
            {
                var region = result.Outdoor.Scope.Region;
                lines.Add($"region {region.min:F2} .. {region.max:F2}");
                if (result.Sources != null)
                    lines.Add($"geometry: {result.Sources.Count} sources");
                var colliders = result.Colliders;
                if (colliders != null)
                    lines.Add($"colliders that stop the player: {colliders.Meshes} mesh, {colliders.Boxes} box, {colliders.Spheres} sphere, {colliders.Capsules} capsule, "
                        + $"{colliders.Skipped} skipped, {colliders.Triangles.Length} triangles");
            }

            var layout = result.Layout;
            if (layout != null)
            {
                if (layout.DoorLeaves.Count > 0)
                    lines.Add("door leaves taken as walls: " + string.Join(", ", layout.DoorLeaves));
                lines.AddRange(layout.Notes.Distinct().Select(note => "layout note: " + note));
                float threshold = new ProbeLayoutSettings().LeakThreshold;
                foreach (var point in layout.Points.Where(point => !point.inside || point.leak > threshold))
                    lines.Add($"problem place {point.position:F2}, room {point.zone ?? ProbeResultSummary.NoZone}: " + (point.inside
                        ? $"light from behind a wall {point.leak:0.00}" + (point.worst >= 0 && point.worst < result.Candidates.Count ? $", most of it from #{point.worst}" : "")
                        : "outside the probes"));
            }

            var reference = result.Reference;
            if (reference != null && reference.InScope > 0)
            {
                lines.Add($"hand-placed probes in these rooms: {reference.InScope}; a calculated probe within {ProbeReferenceMatch.Near} m of {reference.WithinNear}, "
                    + $"within {ProbeReferenceMatch.Far} m of {reference.WithinFar}");
                lines.AddRange(reference.Unmatched.Select(point => $"hand-placed probe without a match {point:F2}: {Nearest(result.Candidates, point)}"));
            }

            for (int i = 0; i < result.Candidates.Count; i++)
            {
                var candidate = result.Candidates[i];
                lines.Add($"#{i} {candidate.purpose} {candidate.status} {candidate.zone ?? ProbeResultSummary.NoZone} at {candidate.position:F2}, found at {candidate.found:F2}, "
                    + $"clearance {candidate.clearance:0.000}, pair {candidate.pair} | {candidate.reason} | {candidate.check}");
            }
            return lines;
        }

        // Openings in the walls between two rooms that the player has no way through, each with the colliders standing in it:
        // none means the opening is closed by what is seen there, by a step too high or by its height.
        public static List<string> BlockedOpenings(ProbeSpaceAnalysis space, ProbeColliderCapture.Result colliders, Action alive = null)
        {
            var lines = new List<string>();
            foreach (var visual in space.ShellPortals)
            {
                if (space.Portals.Any(portal => portal.MatchesOpening(visual, space.Grid.CellSize)))
                    continue;
                alive?.Invoke();
                var blockers = CollidersNear(colliders, visual.bounds, OpeningReach, CollidersListed);
                lines.Add($"{ZoneName(space, visual.zoneA)} ↔ {ZoneName(space, visual.zoneB)} at {visual.bounds.center:F2}, colliders in it: "
                    + (blockers.Count > 0 ? string.Join("; ", blockers) : "none (closed by what is seen there, a step too high, or its height)"));
            }
            return lines;
        }

        // The names of the colliders with a triangle in the box grown by `reach` in all (half of it on each side, as Bounds.Expand
        // grows the renderers' box), each once.
        public static List<string> CollidersNear(ProbeColliderCapture.Result colliders, Bounds bounds, float reach, int most)
        {
            if (colliders?.Triangles == null)
                return new List<string>();
            var area = new ProbeBox(bounds.min, bounds.max);
            return colliders.Triangles.Where(triangle => area.Intersects(triangle.Bounds, reach * .5f))
                .Select(triangle => triangle.source >= 0 && triangle.source < colliders.Names.Count ? colliders.Names[triangle.source] : "?")
                .Distinct().Take(most).ToList();
        }

        // What fills, or should fill, the unenclosed places a report lists: every renderer of the scene around each, whatever
        // its state, with its materials and whether the run took it. The one part of a report that asks the scene.
        internal sealed class Near
        {
            private readonly Dictionary<ProbeSpaceLeak, List<string>> _lines = new Dictionary<ProbeSpaceLeak, List<string>>();

            public IReadOnlyList<string> Of(ProbeSpaceLeak leak) => _lines.TryGetValue(leak, out var lines) ? lines : (IReadOnlyList<string>)Array.Empty<string>();

            internal List<string> For(ProbeSpaceLeak leak)
            {
                if (!_lines.TryGetValue(leak, out var lines))
                    _lines[leak] = lines = new List<string>();
                return lines;
            }
        }

        // The scene's renderers a step of ReadNear looks at.
        private const int NearStep = 256;

        // The renderers around a result's listed unenclosed places, read in the short steps of a job's sliced stage: the
        // scene's roots one after another, a few hundred renderers a step, each held against every place (one walk of the
        // scene, whatever the count of places). Main thread; a renderer destroyed between two steps is passed over. take gets
        // what was read at the end: null for a scene that is not open, which leaves the part out of the report.
        public static IEnumerator<float> ReadNear(ProbeRunResult result, Scene scene, Action<Near> take)
        {
            if (!scene.IsValid() || !scene.isLoaded)
            {
                take(null);
                yield break;
            }
            var near = new Near();
            var places = new List<(ProbeSpaceLeak leak, Bounds area, HashSet<string> taken)>();
            ListLeaks(result, places);
            if (places.Count > 0)
            {
                var roots = scene.GetRootGameObjects();
                for (int index = 0; index < roots.Length; index++)
                {
                    if (roots[index] == null)
                        continue;
                    UiJob.Doing("listing the renderers of a root");
                    var renderers = roots[index].GetComponentsInChildren<Renderer>(true);
                    yield return index / (float)roots.Length;
                    for (int i = 0; i < renderers.Length; i++)
                    {
                        if (renderers[i] != null)
                            AddNear(renderers[i], places, near);
                        if (i % NearStep == NearStep - 1)
                            yield return (index + i / (float)renderers.Length) / roots.Length;
                    }
                }
            }
            take(near);
        }

        // The unenclosed places a report lists (the first LeaksListed of each space), each with the box things are looked for in
        // and the paths its run read: of the two halves of a run of rooms and the open space, or of the one result.
        private static void ListLeaks(ProbeRunResult result, List<(ProbeSpaceLeak leak, Bounds area, HashSet<string> taken)> places)
        {
            if (result.RoomsHalf != null && result.OpenSpace != null)
            {
                ListLeaks(result.RoomsHalf, places);
                ListLeaks(result.OpenSpace, places);
                return;
            }
            // Rooms calculated one at a time leave the last room's space behind: the report lists none of its places.
            var space = result.Rooms == null ? result.Analysis : null;
            if (space == null || space.Leaks.Count == 0)
                return;
            var taken = new HashSet<string>(result.Sources != null ? result.Sources.Select(source => source.path) : Enumerable.Empty<string>(), StringComparer.Ordinal);
            foreach (var leak in space.Leaks.Take(LeaksListed))
            {
                var area = leak.bounds;
                area.Expand(LeakReach);
                places.Add((leak, area, taken));
            }
        }

        private static void AddNear(Renderer renderer, List<(ProbeSpaceLeak leak, Bounds area, HashSet<string> taken)> places, Near near)
        {
            var bounds = renderer.bounds;
            string path = null, materials = null;
            foreach (var (leak, area, taken) in places)
            {
                if (!area.Intersects(bounds))
                    continue;
                path = path ?? ProbeSceneCapture.PathOf(renderer.transform);
                materials = materials ?? string.Join(", ", renderer.sharedMaterials.Select(material => material == null ? "no material"
                    : $"{material.name} ({(material.shader != null ? material.shader.name : "no shader")}, queue {material.renderQueue})"));
                near.For(leak).Add($"{renderer.GetType().Name} {path}: {(renderer.gameObject.activeInHierarchy ? "active" : "inactive")}, {(renderer.enabled ? "enabled" : "disabled")}, "
                    + $"{(taken.Contains(path) ? "its path read by the run" : "its path not read by the run")}, size {bounds.size:F2} [{materials}]");
            }
        }

        static string ZoneName(ProbeSpaceAnalysis space, int zone) => zone >= 0 && zone < space.Zones.Count ? space.Zones[zone].name : ProbeResultSummary.NoZone;

        static string Nearest(List<ProbeCandidate> candidates, Vector3 point)
        {
            if (candidates.Count == 0)
                return "no candidates";
            int nearest = Enumerable.Range(0, candidates.Count).OrderBy(i => (candidates[i].position - point).sqrMagnitude).First();
            var candidate = candidates[nearest];
            return $"nearest candidate #{nearest} {candidate.purpose} {candidate.status}, {(candidate.position - point).magnitude:0.00} m away | {candidate.check}";
        }
    }
}
