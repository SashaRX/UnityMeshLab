using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab.Tests
{
    // Opt-in, real Level_Plan evidence. The runner supplies an isolated physical copy; no result is applied, no
    // LightProbeGroup is edited, and no scene is saved. Both feature modes run the same StartCalculation entry point.
    // No [NonParallelizable]: Unity's test framework ships NUnit 3.5, which has no such attribute; EditMode runs one test at a time.
    public sealed class ProbeStructureLevelPlanTests
    {
        const string Prefix = "MESHLAB_STRUCTURE_";
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        [Test]
        [Category("LevelPlanStructureCapture")]
        // Unity fails a test after 180 s by default, less than opening and calculating Level_Plan takes. The run is bounded by
        // the runner's -TimeoutSeconds (TIMEOUT below), at most 14400 s.
        [Timeout(14400000)]
        public void NineDetectedRoomsCompleteTheCalculationWithoutChangingTheScene()
        {
            if (Environment.GetEnvironmentVariable(Prefix + "LEVEL_PLAN") != "1")
                Assert.Ignore("Opt-in real Level_Plan capture: use Tools~/run-pr976-structure-ab.ps1.");
            Assert.AreEqual("6000.2.6f2", Application.unityVersion);
            Assert.IsTrue(Application.isBatchMode, "Use the isolated-project runner.");
            string marker = Path.Combine(Application.dataPath, "../ProjectSettings/PR976-Isolated-Input.txt");
            Assert.IsTrue(File.Exists(marker), "The project has no isolation marker.");
            Assert.AreEqual(Required("ISOLATION_TOKEN"), File.ReadAllText(marker).Trim());
            Assert.IsNull(UiJob.BusyReason, "Another job already owns the editor progress strip.");

            string scenePath = Required("SCENE").Replace('\\', '/');
            Assert.IsTrue(scenePath.StartsWith("Assets/", StringComparison.Ordinal)
                && scenePath.EndsWith(".unity", StringComparison.Ordinal) && !scenePath.Split('/').Contains(".."));
            Assert.IsTrue(File.Exists(scenePath), "The isolated copy has no requested scene.");
            string mode = Required("MODE");
            Assert.IsTrue(mode == "before" || mode == "after", "MODE is before or after.");
            bool includeNamed = Environment.GetEnvironmentVariable(Prefix + "INCLUDE_NAMED") == "1";
            string output = Path.GetFullPath(Required("OUTPUT"));
            int timeout = int.Parse(Required("TIMEOUT"), System.Globalization.CultureInfo.InvariantCulture);
            Assert.Greater(timeout, 0);
            // PR976 reported nine rooms; the count depends on the scene and the project rules, so the runner names it.
            int expectedRooms = int.Parse(Required("EXPECTED_ROOMS"), System.Globalization.CultureInfo.InvariantCulture);
            Assert.Greater(expectedRooms, 0);
            Directory.CreateDirectory(output);

            var originalActive = SceneManager.GetActiveScene();
            string preferenceKey = MeshLabWindowPreferences.Key("LightProbes");
            string preferences = EditorPrefs.HasKey(preferenceKey) ? EditorPrefs.GetString(preferenceKey) : null;
            // Areas an older version kept under Library/ go into the project first: they are among the bytes put back at the end.
            ProbeAreaSet.Load(scenePath);
            string areaPath = ProbeDraft.PathFor(ProbeAreaSet.Folder, scenePath);
            byte[] areaBytes = File.Exists(areaPath) ? File.ReadAllBytes(areaPath) : null;
            string sceneHash = HashFile(scenePath);
            Scene scene = default;
            LightProbesTool tool = null;
            try
            {
                Assert.IsFalse(SceneManager.GetSceneByPath(scenePath).isLoaded, "The real scene must not already be open.");
                scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
                if (SceneManager.GetActiveScene() != scene) Assert.IsTrue(SceneManager.SetActiveScene(scene));
                Assert.IsFalse(scene.isDirty, "Loading dirtied Level_Plan; inspect editor callbacks first.");
                Physics.SyncTransforms();
                string groupsBefore = ProbeGroups(scene);
                string dependenciesBefore = Dependencies(scenePath);
                var rules = ProbeSceneRules.Project;
                var reading = ProbeSceneStructureReader.Read(scene, rules);
                var structureSettings = ProbeSceneStructureReader.SettingsFor(rules);
                var report = ProbeSceneStructure.Analyse(reading.Nodes, structureSettings,
                    ProbeSceneStructureReader.PlayerSpace(scene, rules, structureSettings));
                var found = report.Rooms.Where(room => room.reason != ProbeStructureReason.Named)
                    .Select(room => reading.Objects[room.node]).ToArray();
                var expectedStaticModules = report.ShellNodes.Select(node => reading.Objects[node])
                    .Where(shell => shell != null && shell.name == "StaticModules").Distinct().ToArray();
                Assert.IsTrue(found.All(room => room != null), "A discovered room vanished during the read.");
                var discoverySet = new ProbeAreaSet();
                discoverySet.TakeStructureByDefault();
                var discoveryScope = discoverySet.Resolve(scene);
                var expectedKeys = ProbeZoneKeys.Of(ProbeZoneKeys.ZoneObjects(scene, rules.WithAreas(discoveryScope)));
                var discovered = found.Select(room => new RoomIdentity
                {
                    path = ProbeSceneCapture.PathOf(room), key = expectedKeys[room],
                    objectId = GlobalObjectId.GetGlobalObjectIdSlow(room).ToString(), kind = "structure",
                }).OrderBy(room => room.path, StringComparer.Ordinal).ToArray();
                // Save the actual inventory even when the expected room count fails.
                File.WriteAllText(Path.Combine(output, "discovered-rooms.json"),
                    JsonUtility.ToJson(new Inventory { rooms = discovered }, true), new UTF8Encoding(false));
                Assert.AreEqual(expectedRooms, discovered.Length, "This snapshot has another number of rooms; inspect discovered-rooms.json, then pass -ExpectedRooms.");
                Assert.AreEqual(expectedRooms, discovered.Select(room => room.objectId).Distinct().Count(), "Distinct scene objects are required.");
                Assert.IsNotEmpty(expectedStaticModules, "This snapshot contains no inferred StaticModules shell; its shell scenario was not exercised.");
                foreach (string known in new[] { "Garage_A1_1", "GarageBlock_C", "FairStall", "Cafe", "Entrance" })
                    Assert.IsTrue(found.Any(room => room.name == known), "The PR's known anchor room is absent: " + known);

                // The original feature OFF/ON capture leaves named rooms unticked. Revision A/B opts them in so stairs
                // in a named room participate too; the calculation still starts from fresh, identical tab settings.
                // Independent geometry-based room finding is off; otherwise it can mask a broken structure-area default.
                // Both modes keep these identical inputs and both complete Calculate's real open-space phase.
                var namedKeys = ProbeZoneKeys.Of(ProbeZoneKeys.ZoneObjects(scene, rules));
                var namedRooms = ProbeSceneCapture.ZoneBoxes(scene, rules, withinVolume: false).Select(box => box.zone).Distinct().ToArray();
                var alreadyNamed = namedRooms.Select(room => includeNamed ? expectedKeys[room] : namedKeys[room]).Distinct().ToList();
                var capturedObjects = includeNamed ? found.Concat(namedRooms).Distinct().ToArray() : found;
                var identities = includeNamed ? capturedObjects.Select(room => new RoomIdentity
                {
                    path = ProbeSceneCapture.PathOf(room), key = expectedKeys[room],
                    objectId = GlobalObjectId.GetGlobalObjectIdSlow(room).ToString(), kind = found.Contains(room) ? "structure" : "named",
                }).OrderBy(room => room.path, StringComparer.Ordinal).ToArray() : discovered;
                File.WriteAllText(Path.Combine(output, "selected-rooms.json"),
                    JsonUtility.ToJson(new Inventory { rooms = identities }, true), new UTF8Encoding(false));
                EditorPrefs.DeleteKey(preferenceKey);
                var fresh = new ProbeAreaSet { scenePath = scenePath, structureByDefault = mode == "before" };
                fresh.Save();
                BuildNavMeshInSteps(false);
                tool = new LightProbesTool();
                tool.OnActivate(null, null);
                var state = Get<object>(tool, "state");
                SetState(state, "roomsFromGeometry", false);
                SetState(state, "seenZones", alreadyNamed);
                SetState(state, "zones", includeNamed ? new List<string>(alreadyNamed) : new List<string>());
                string stateBefore = JsonUtility.ToJson(state);
                var watch = System.Diagnostics.Stopwatch.StartNew();
                Invoke(tool, "StartCalculation");
                var readJob = UiJob.Current;
                Assert.IsNotNull(readJob, "Calculate must schedule its area/room read.");
                while (readJob.IsRunning)
                {
                    readJob.Advance();
                    Assert.Less(watch.Elapsed.TotalSeconds, timeout, "The areas/rooms read timed out.");
                    if (readJob.IsRunning) Thread.Yield();
                }
                var running = Get<ProbeRun>(tool, "run");
                Assert.IsNotNull(running, Get<string>(tool, "status"));
                var scope = tool.AreaScope();
                while (Get<ProbeRun>(tool, "run") != null)
                {
                    Invoke(tool, "Tick");
                    Assert.Less(watch.Elapsed.TotalSeconds, timeout, "Calculate timed out at " + running.Stage);
                    if (Get<ProbeRun>(tool, "run") != null) Thread.Yield();
                }
                Assert.IsNull(running.Error, running.Error);
                Assert.IsFalse(running.Cancelled);
                var result = Get<ProbeRunResult>(tool, "result");
                Assert.IsNotNull(result, Get<string>(tool, "status"));
                Assert.IsFalse(result.Interrupted, "A partial calculation is not accepted as an A/B result.");
                // The structure's rooms are ticked by the run that decides them, at its end.
                string[] selected = Get<List<string>>(state, "zones", BindingFlags.Instance | BindingFlags.Public).ToArray();
                var resolvedRules = rules.WithAreas(scope).ForScene(scene);
                var captured = Capture(result, capturedObjects, identities, expectedStaticModules, resolvedRules, scope, selected, mode);
                captured.includeNamedRooms = includeNamed;
                if (includeNamed) captured.comparison = "Revision capture with structure and named rooms selected; geometry-room discovery disabled";
                captured.revision = Required("REVISION");
                captured.unityVersion = Application.unityVersion;
                captured.scenePath = scenePath;
                captured.utc = DateTime.UtcNow.ToString("O");
                captured.sceneSha256 = sceneHash;
                captured.dependencySha256 = dependenciesBefore;
                captured.rulesJson = JsonUtility.ToJson(rules);
                captured.stateBeforeJson = stateBefore;
                captured.stateAfterJson = JsonUtility.ToJson(state);
                captured.areasJson = JsonUtility.ToJson(tool.Areas());
                captured.sceneUnchanged = !scene.isDirty && sceneHash == HashFile(scenePath) && groupsBefore == ProbeGroups(scene);
                captured.dependenciesUnchanged = dependenciesBefore == Dependencies(scenePath);
                File.WriteAllText(Path.Combine(output, "metrics.json"), JsonUtility.ToJson(captured, true), new UTF8Encoding(false));
                File.WriteAllLines(Path.Combine(output, "probe-report.txt"), ProbeRunReport.Lines(result, Get<ProbeRunSettings>(tool, "runSettings"), scene),
                    new UTF8Encoding(false));
                string lockfile = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Packages", "packages-lock.json");
                Assert.IsTrue(File.Exists(lockfile), "The Unity project's Packages/packages-lock.json is missing: " + lockfile);
                File.Copy(lockfile, Path.Combine(output, "resolved-packages-lock.json"), false);
                TestContext.WriteLine(mode + ": " + captured.calculatedStructureRooms + "/" + expectedRooms + " rooms calculated, "
                    + captured.rooms.Sum(room => room.acceptedOwn) + " interior probes, "
                    + captured.rooms.Count(room => room.coverageMeasured) + "/" + identities.Length + " rooms with measured player coverage. Evidence: " + output);
                Assert.IsTrue(captured.sceneUnchanged, "Level_Plan or its LightProbeGroups changed.");
                Assert.IsTrue(captured.dependenciesUnchanged, "Scene dependency bytes changed.");
                if (mode == "before")
                {
                    Assert.Zero(captured.calculatedStructureRooms, "The feature-off control calculated a structure room as a named room.");
                    Assert.IsEmpty(scope.StructureRooms);
                }
                else
                {
                    CollectionAssert.AreEquivalent(found, scope.StructureRooms, "The live Calculate scope must contain every discovered object.");
                    // Every discovered room goes into the first calculation, which decides it by its own space analysis: ticked where
                    // the player stands in it, else left to the open space with no probe of its own and named in the notes. Requested
                    // named rooms are ticked from the start.
                    var structure = captured.rooms.Where(room => room.kind == "structure").ToList();
                    var named = captured.rooms.Where(room => room.kind == "named").ToList();
                    Assert.AreEqual(expectedRooms, captured.calculatedStructureRooms);
                    // A pinned baseline from before the decision (the stair A/B runner) ticks every room: only its count is checked.
                    if (!captured.decisionsKnown)
                        TestContext.WriteLine("This revision does not decide the structure's rooms by where the player stands: the decision checks are skipped.");
                    else
                    {
                        Assert.IsTrue(structure.All(room => room.decided), "A discovered room was not decided by the first calculation; see metrics.json.");
                        CollectionAssert.AreEquivalent(named.Concat(structure.Where(room => room.standing)).Select(room => room.key), selected,
                            "Calculate must tick exactly the requested named rooms and the discovered rooms the player stands in.");
                        Assert.IsFalse(ProbeAreaSet.Load(scenePath).structureTickPending, "The first calculation decided every room.");
                        var notes = string.Join("\n", captured.notes);
                        foreach (var room in structure)
                        {
                            if (room.standing)
                                Assert.IsTrue(room.acceptedOwn > 0 || notes.Contains(room.key + ": "), room.key + " is ticked with no own probe and no note saying why.");
                            else
                            {
                                Assert.Zero(room.acceptedOwn, room.key + " is left to the open space yet keeps probes of its own.");
                                StringAssert.Contains(room.key, notes.Split('\n').Single(line => line.StartsWith("Read from the scene's structure, the player stands nowhere", StringComparison.Ordinal)));
                            }
                        }
                        // Reported, not asserted: how the probes of the ticked structure rooms cover their player places (not what this
                        // check decides).
                        foreach (var room in structure.Where(room => room.standing && (room.playerSamples == 0 || room.outside > 0 || room.acceptedInsideBounds == 0)))
                            TestContext.WriteLine($"{room.key}: {room.acceptedOwn} own probes, {room.acceptedInsideBounds} in its bounds, {room.playerSamples} player samples, {room.outside} outside the hull.");
                    }
                    Assert.IsTrue(named.All(room => room.acceptedOwn > 0), "A selected named room has no own accepted interior probes; see metrics.json.");
                    Assert.IsTrue(named.All(room => room.acceptedInsideBounds > 0), "A selected named room has no own probe inside its bounds.");
                    Assert.IsTrue(named.All(room => room.playerSamples > 0), "A selected named room has no measured player samples; see metrics.json.");
                    Assert.Zero(named.Sum(room => room.outside), "Some named room player samples remain outside the probe hull; see per-room metrics.");
                    Assert.IsTrue(structure.All(room => room.opaqueShellSources > 0), "A discovered room has no opaque architecture in capture.");
                    Assert.AreEqual(named.Count, captured.calculatedNamedRooms, "A requested named room did not participate in the calculation.");
                    Assert.IsTrue(expectedStaticModules.All(scope.ShellObjects.Contains),
                        "An inferred StaticModules object was lost between structure discovery and the actual calculation scope.");
                    Assert.IsTrue(captured.staticModuleShellDetails.All(shell => shell.opaqueSources > 0
                        && shell.architectureSources == shell.opaqueSources), "An inferred StaticModules shell still contains opaque furniture sources.");
                }
            }
            finally
            {
                // Try every restoration even when an earlier shutdown step throws or cancellation exceeds its timeout.
                Cleanup(
                    () => BuildNavMeshInSteps(true),
                    () => tool?.OnDeactivate(),
                    () => tool?.OnWindowClosing(),
                    () =>
                    {
                        var job = UiJob.Current;
                        if (job != null && job.IsRunning) { job.Cancel(); CollisionGenerateJobTests.Pump(job); }
                    },
                    () =>
                    {
                        if (preferences == null) EditorPrefs.DeleteKey(preferenceKey);
                        else EditorPrefs.SetString(preferenceKey, preferences);
                    },
                    () =>
                    {
                        if (areaBytes != null) File.WriteAllBytes(areaPath, areaBytes);
                        else if (File.Exists(areaPath)) File.Delete(areaPath);
                    },
                    () => { if (scene.IsValid() && scene.isLoaded) EditorSceneManager.CloseScene(scene, true); },
                    () =>
                    {
                        if (originalActive.IsValid() && originalActive.isLoaded && SceneManager.GetActiveScene() != originalActive)
                            SceneManager.SetActiveScene(originalActive);
                    },
                    () => Assert.AreEqual(sceneHash, HashFile(scenePath), "The capture changed the scene file."));
            }
        }

        // The run is advanced in a loop here, with no editor frame between the steps for Unity to end a build of its own in. By
        // name: a pinned baseline of the A/B runner has no such switch.
        static void BuildNavMeshInSteps(bool inSteps) =>
            typeof(ProbeRun).GetProperty("NavMeshInSteps", BindingFlags.Static | BindingFlags.NonPublic)?.SetValue(null, inSteps);

        static CaptureResult Capture(ProbeRunResult result, Transform[] found, RoomIdentity[] identities, Transform[] expectedStaticModules,
            ProbeSceneRules rules, ProbeAreaScope scope, string[] selected, string mode)
        {
            var roomResult = result.RoomsHalf ?? (result.Outdoor == null ? result : null);
            var accepted = roomResult?.Accepted.ToList() ?? new List<ProbeCandidate>();
            var allAccepted = result.Accepted.ToList();
            // Read by name: the stair A/B runner copies this capture into a pinned baseline whose ProbeRunResult has no Standing.
            var standing = StandingOf(result.RoomsHalf ?? result);
            var points = roomResult?.Layout.Points ?? new List<ProbeUsePoint>();
            var byId = found.ToDictionary(room => GlobalObjectId.GetGlobalObjectIdSlow(room).ToString(), StringComparer.Ordinal);
            var boxes = ProbeSceneCapture.ZoneBoxes(SceneManager.GetActiveScene(), rules, withinVolume: false)
                .ToDictionary(box => box.zone, box => box.bounds);
            var rows = new List<RoomMetric>();
            foreach (var identity in identities)
            {
                var room = byId[identity.objectId];
                // The structure report supplies a box even in feature-off mode, when this room is absent from ZoneBoxes.
                var renderers = room.GetComponentsInChildren<MeshRenderer>(false).Where(renderer => renderer.enabled).ToArray();
                Assert.IsNotEmpty(renderers, identity.path);
                Bounds bounds = renderers[0].bounds;
                foreach (var renderer in renderers.Skip(1)) bounds.Encapsulate(renderer.bounds);
                if (boxes.TryGetValue(room, out var resolvedBox)) bounds = resolvedBox;
                var geometry = ProbeSceneCapture.Capture(SceneManager.GetActiveScene(), bounds, rules);
                var renderIds = new HashSet<int>(renderers.Select(renderer => renderer.SessionId()));
                var sources = geometry.Sources.Where(source => renderIds.Contains(source.rendererId)).ToList();
                var player = points.Where(point => point.zone == identity.key && string.IsNullOrEmpty(point.name)).ToArray();
                var own = accepted.Where(probe => probe.zone == identity.key).ToList();
                rows.Add(new RoomMetric
                {
                    path = identity.path, key = identity.key, objectId = identity.objectId, kind = identity.kind,
                    selected = selected.Contains(identity.key),
                    decided = standing != null && standing.ContainsKey(identity.key),
                    standing = standing != null && standing.TryGetValue(identity.key, out bool stands) && stands,
                    calculated = roomResult != null && roomResult.Zones != null && roomResult.Zones.Contains(identity.key),
                    acceptedOwn = own.Count, acceptedInsideBounds = own.Count(probe => bounds.Contains(probe.position)),
                    allAcceptedInsideBounds = allAccepted.Count(probe => bounds.Contains(probe.position)),
                    coverageMeasured = player.Length > 0, playerSamples = player.Length,
                    outside = player.Length == 0 ? -1 : player.Count(point => !point.inside),
                    coveredShare = player.Length == 0 ? -1f : player.Count(point => point.inside) / (float)player.Length,
                    maxLeak = player.Length == 0 ? -1f : player.Max(point => point.leak),
                    playerPositions = player.Select(point => point.position).ToArray(),
                    playerLeaks = player.Select(point => point.leak).ToArray(),
                    playerInside = player.Select(point => point.inside).ToArray(),
                    opaqueShellSources = sources.Count(source => source.kind == ProbeGeometryClass.Architecture && !source.transparent),
                    furnitureSources = sources.Count(source => source.kind == ProbeGeometryClass.Furniture),
                    shellPaths = scope.ShellObjects.Where(shell => shell != null && (shell == room || shell.IsChildOf(room)))
                        .Select(ProbeSceneCapture.PathOf).OrderBy(path => path, StringComparer.Ordinal).ToArray(),
                    probes = own.Select(probe => probe.position).ToArray(),
                });
            }
            return new CaptureResult
            {
                mode = mode, decisionsKnown = standing != null, comparison = "Same code: structure default disabled versus fresh default; geometry-room discovery disabled",
                calculatedStructureRooms = rows.Count(room => room.kind == "structure" && room.calculated),
                tickedStructureRooms = rows.Count(room => room.kind == "structure" && room.selected),
                calculatedNamedRooms = rows.Count(room => room.kind == "named" && room.calculated), totalAccepted = result.Accepted.Count(),
                seconds = result.Seconds, rooms = rows.ToArray(), selected = selected,
                staticModuleShells = scope.ShellObjects.Where(shell => shell != null && shell.name == "StaticModules")
                    .Select(ProbeSceneCapture.PathOf).OrderBy(path => path, StringComparer.Ordinal).ToArray(),
                staticModuleShellDetails = expectedStaticModules.Select(shell => CaptureShell(shell, rules, scope)).ToArray(),
                notes = result.Layout.Notes.ToArray(),
            };
        }

        // ProbeRunResult.Standing where the revision under test has it; null in a revision before the rooms were decided by it.
        static Dictionary<string, bool> StandingOf(ProbeRunResult result) =>
            typeof(ProbeRunResult).GetField("Standing", BindingFlags.Public | BindingFlags.Instance)?.GetValue(result) as Dictionary<string, bool>;

        static ShellMetric CaptureShell(Transform shell, ProbeSceneRules rules, ProbeAreaScope scope)
        {
            var renderers = shell.GetComponentsInChildren<MeshRenderer>(false).Where(renderer => renderer.enabled).ToArray();
            Assert.IsNotEmpty(renderers, "An inferred shell has no active renderer: " + ProbeSceneCapture.PathOf(shell));
            Bounds bounds = renderers[0].bounds;
            foreach (var renderer in renderers.Skip(1)) bounds.Encapsulate(renderer.bounds);
            var ids = new HashSet<int>(renderers.Select(renderer => renderer.SessionId()));
            var opaque = ProbeSceneCapture.Capture(SceneManager.GetActiveScene(), bounds, rules).Sources
                .Where(source => ids.Contains(source.rendererId) && !source.transparent).ToArray();
            return new ShellMetric
            {
                path = ProbeSceneCapture.PathOf(shell), objectId = GlobalObjectId.GetGlobalObjectIdSlow(shell).ToString(),
                inActualScope = scope.ShellObjects.Contains(shell), renderers = renderers.Length, opaqueSources = opaque.Length,
                architectureSources = opaque.Count(source => source.architecture && source.kind == ProbeGeometryClass.Architecture),
            };
        }

        static string Required(string name)
        {
            string value = Environment.GetEnvironmentVariable(Prefix + name);
            Assert.IsFalse(string.IsNullOrWhiteSpace(value), "Missing " + Prefix + name + "; use the isolated runner.");
            return value;
        }

        static T Get<T>(object owner, string name, BindingFlags flags = Private) => (T)owner.GetType().GetField(name, flags).GetValue(owner);
        static void SetState(object state, string name, object value) => state.GetType().GetField(name).SetValue(state, value);
        static void Invoke(object owner, string name) => owner.GetType().GetMethod(name, Private).Invoke(owner, null);

        static void Cleanup(params Action[] steps)
        {
            var errors = new List<Exception>();
            foreach (var step in steps)
            {
                try { step(); }
                catch (Exception error) { errors.Add(error); }
            }
            if (errors.Count > 0) throw new AggregateException("Level_Plan capture cleanup failed.", errors);
        }

        static string HashFile(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        static string Dependencies(string scenePath)
        {
            var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (string path in AssetDatabase.GetDependencies(scenePath, true))
            {
                if (path.StartsWith("Packages/com.sasharx.unitymeshlab/", StringComparison.Ordinal)) continue;
                string physical = AssetFilePath.Physical(path);
                if (File.Exists(physical)) files[path] = physical;
                if (File.Exists(physical + ".meta")) files[path + ".meta"] = physical + ".meta";
            }
            foreach (string path in Directory.GetFiles("ProjectSettings", "*", SearchOption.AllDirectories))
                files[path.Replace('\\', '/')] = path;
            string inventory = string.Join("\n", files.Select(file => file.Key + " " + HashFile(file.Value)));
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(inventory))).Replace("-", "").ToLowerInvariant();
        }

        static string ProbeGroups(Scene scene) => string.Join("\n", scene.GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<LightProbeGroup>(true)).OrderBy(group => group.SessionId())
            .Select(group => group.SessionId() + " " + EditorJsonUtility.ToJson(group)));

        [Serializable] sealed class RoomIdentity { public string path, key, objectId, kind; }
        [Serializable] sealed class Inventory { public RoomIdentity[] rooms; }
        [Serializable] sealed class ShellMetric
        {
            public string path, objectId;
            public bool inActualScope;
            public int renderers, opaqueSources, architectureSources;
        }
        [Serializable] sealed class RoomMetric
        {
            public string path, key, objectId, kind;
            public bool selected, calculated, coverageMeasured, decided, standing;
            public int acceptedOwn, acceptedInsideBounds, allAcceptedInsideBounds, playerSamples, outside, opaqueShellSources, furnitureSources;
            public float maxLeak, coveredShare;
            public string[] shellPaths;
            public Vector3[] probes, playerPositions;
            public float[] playerLeaks;
            public bool[] playerInside;
        }
        [Serializable] sealed class CaptureResult
        {
            public string mode, comparison, revision, unityVersion, scenePath, utc, sceneSha256, dependencySha256;
            public string rulesJson, stateBeforeJson, stateAfterJson, areasJson;
            public bool sceneUnchanged, dependenciesUnchanged, includeNamedRooms, decisionsKnown;
            public int calculatedStructureRooms, tickedStructureRooms, calculatedNamedRooms, totalAccepted;
            public double seconds;
            public RoomMetric[] rooms;
            public ShellMetric[] staticModuleShellDetails;
            public string[] selected, staticModuleShells, notes;
        }
    }
}
