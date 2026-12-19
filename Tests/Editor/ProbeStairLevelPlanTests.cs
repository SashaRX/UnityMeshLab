using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
{
    // Opt-in evidence capture, unchanged between the parent of PR 974 and its final head. This test does not apply a
    // result, touch a LightProbeGroup, bake lighting or save a scene. The PowerShell runner opens only generated projects.
    public sealed class ProbeStairLevelPlanTests
    {
        private const string Prefix = "MESHLAB_STAIR_";
        private const string RequiredUnity = "6000.2.6f2";

        [Test]
        [Category("LevelPlanStairCapture")]
        public void CaptureAreaWithoutChangingTheScene()
        {
            if (Environment.GetEnvironmentVariable(Prefix + "LEVEL_PLAN") != "1")
                Assert.Ignore("Opt-in Level_Plan capture: run Tools~/run-pr974-stair-ab.ps1.");
            Assert.AreEqual(RequiredUnity, Application.unityVersion, "This comparison is pinned to Unity " + RequiredUnity);
            Assert.IsTrue(Application.isBatchMode, "Run this capture through the isolated-project runner.");
            string token = Required("ISOLATION_TOKEN");
            string marker = Path.GetFullPath(Path.Combine(Application.dataPath, "../ProjectSettings/PR974-Isolated-Input.txt"));
            Assert.IsTrue(File.Exists(marker), "The project has no isolation marker.");
            Assert.AreEqual(token, File.ReadAllText(marker).Trim(), "The project is not this run's isolated copy.");

            string scenePath = Required("SCENE").Replace('\\', '/');
            Assert.IsTrue(scenePath.StartsWith("Assets/", StringComparison.Ordinal) && scenePath.EndsWith(".unity", StringComparison.Ordinal), "Use an Assets/.../*.unity path.");
            Assert.IsFalse(scenePath.Split('/').Contains(".."), "Scene path must stay inside Assets.");
            Assert.IsTrue(File.Exists(scenePath), "The isolated copy does not contain " + scenePath);
            string zone = Required("ZONE");
            string output = Path.GetFullPath(Required("OUTPUT"));
            string revision = Required("REVISION");
            var settingsInput = new CaptureSettings();
            JsonUtility.FromJsonOverwrite(File.ReadAllText(Required("SETTINGS")), settingsInput);
            settingsInput.Validate();
            var settings = settingsInput.ToRunSettings();
            string before = HashFile(scenePath);
            Scene scene = default;
            var originalActive = SceneManager.GetActiveScene();
            try
            {
                // Opening additively keeps Test Runner's scene and never discards an existing editor scene.
                Assert.IsFalse(SceneManager.GetSceneByPath(scenePath).isLoaded, "The capture scene must not already be loaded.");
                scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
                Assert.IsTrue(SceneManager.SetActiveScene(scene), "Could not activate Level_Plan; RenderSettings must come from this scene.");
                Assert.IsFalse(scene.isDirty, "The scene was dirtied while loading; inspect its editor callbacks before comparing.");
                string groupsBefore = ProbeGroups(scene);
                string dependenciesBefore = Dependencies(scenePath);
                var areaSet = ProbeAreaSet.Load(Required("AREAS"), scenePath);
                var rules = ProbeSceneRules.Project.WithAreas(areaSet.Resolve(scene));
                // The exact unique key is required; duplicate short names are never silently resolved to the first room.
                var zones = ProbeSceneCapture.Zones(scene, rules);
                Assert.IsTrue(zones.ContainsKey(zone), "Exact zone key not found: " + zone + ". Available matching keys: "
                    + string.Join(", ", zones.Keys.Where(name => name.Contains("Stair"))));
                var watch = System.Diagnostics.Stopwatch.StartNew();
                using (var run = new ProbeRun(scene, rules, settings, new[] { zone }, Lightmapping.Tetrahedralize))
                {
                    while (run.Advance())
                    {
                        Assert.Less(watch.Elapsed.TotalSeconds, settingsInput.timeoutSeconds, "Calculation timed out at " + run.Stage);
                        Thread.Sleep(1);
                    }
                    Assert.IsNull(run.Error, run.Error);
                    Assert.IsFalse(run.Cancelled, "The capture was cancelled.");
                    Assert.IsNotNull(run.Result);
                    Assert.IsFalse(run.Result.Interrupted, "A partial run cannot be used for A/B.");
                    Assert.IsNotEmpty(run.Result.Accepted, "No accepted probes: this is not a useful staircase capture.");
                    Assert.IsNotEmpty(run.Result.Layout.Points, "No player use points: coverage cannot be compared.");
                    var captured = Capture(run.Result, settingsInput, rules, areaSet, scenePath, zone, revision, dependenciesBefore);
                    captured.sceneUnchanged = !scene.isDirty && before == HashFile(scenePath) && groupsBefore == ProbeGroups(scene);
                    captured.dependenciesUnchanged = dependenciesBefore == Dependencies(scenePath);
                    Directory.CreateDirectory(output);
                    File.WriteAllText(Path.Combine(output, "metrics.json"), JsonUtility.ToJson(captured, true), new UTF8Encoding(false));
                    File.WriteAllLines(Path.Combine(output, "probe-report.txt"), ProbeRunReport.Lines(run.Result, settings, scene), new UTF8Encoding(false));
                    File.Copy("Packages/packages-lock.json", Path.Combine(output, "resolved-packages-lock.json"), false);
                    TestContext.WriteLine("Level_Plan " + zone + ": accepted=" + captured.accepted + ", isolation=" + captured.isolation
                        + ", use points=" + captured.playerPoints + ", outside=" + captured.outside + ", max leak=" + captured.maxLeak
                        + ", p95 leak=" + captured.p95Leak + "; evidence " + output);
                    Assert.IsTrue(captured.sceneUnchanged, "The scene or its LightProbeGroups changed during calculation.");
                    Assert.IsTrue(captured.dependenciesUnchanged, "Scene dependency bytes changed during calculation.");
                    Assert.IsTrue(captured.points.All(point => !float.IsNaN(point.leak) && !float.IsInfinity(point.leak)), "Non-finite leak metric.");
                }
            }
            finally
            {
                // Close without saving even when a calculation/assertion fails.
                if (scene.IsValid() && scene.isLoaded)
                    EditorSceneManager.CloseScene(scene, true);
                if (originalActive.IsValid() && originalActive.isLoaded)
                    SceneManager.SetActiveScene(originalActive);
                Assert.AreEqual(before, HashFile(scenePath), "Capture changed the scene file.");
            }
        }

        private static CaptureResult Capture(ProbeRunResult result, CaptureSettings settings, ProbeSceneRules rules, ProbeAreaSet areas,
            string scene, string zone, string revision, string dependencies)
        {
            var accepted = result.Accepted.ToList();
            var points = result.Layout.Points.Where(point => string.IsNullOrEmpty(point.name)).ToList();
            Assert.IsNotEmpty(points, "No player use points in the selected staircase.");
            float[] leaks = points.Where(point => point.inside).Select(point => point.leak).OrderBy(value => value).ToArray();
            var rotation = result.Analysis != null ? result.Analysis.Grid.Rotation : Quaternion.identity;
            int inside = result.Geometry == null ? -1 : accepted.Count(probe => probe.purpose != ProbeCandidatePurpose.MovingCentre
                && ProbeCandidateGenerator.InsideSolid(result.Geometry, probe.position, rotation));
            return new CaptureResult
            {
                revision = revision, unityVersion = Application.unityVersion, scenePath = scene, zone = zone,
                utc = DateTime.UtcNow.ToString("O"), sceneSha256 = HashFile(scene), dependencySha256 = dependencies,
                settings = settings, rulesJson = JsonUtility.ToJson(rules), areasJson = JsonUtility.ToJson(areas),
                accepted = accepted.Count, isolation = accepted.Count(probe => probe.purpose == ProbeCandidatePurpose.Isolation),
                structure = accepted.Count(probe => probe.reason != null && probe.reason.StartsWith(ProbeRoomStructure.Prefix, StringComparison.Ordinal)),
                addedIsolation = result.Layout.AddedIsolation, addedCoverage = result.Layout.AddedCoverage,
                rejected = result.Candidates.Count(probe => probe.status == ProbeCandidateStatus.Rejected),
                playerPoints = points.Count, outside = points.Count(point => !point.inside),
                abovePointOne = leaks.Count(value => value > .1f), abovePointFive = leaks.Count(value => value > .5f),
                maxLeak = leaks.Length == 0 ? 0f : leaks[leaks.Length - 1],
                meanLeak = leaks.Length == 0 ? 0f : leaks.Average(),
                p95Leak = leaks.Length == 0 ? 0f : leaks[Math.Max(0, (int)Math.Ceiling(leaks.Length * .95) - 1)],
                insideGeometry = inside, seconds = result.Seconds,
                gridCell = result.Analysis != null ? result.Analysis.Grid.CellSize : -1f,
                gridRotation = rotation.eulerAngles,
                purposes = accepted.GroupBy(probe => probe.purpose).OrderBy(group => group.Key).Select(group => new PurposeCount
                { purpose = group.Key.ToString(), count = group.Count() }).ToArray(),
                probes = accepted.Select(probe => new CapturedProbe
                { position = probe.position, zone = probe.zone, purpose = probe.purpose.ToString(), reason = probe.reason, check = probe.check }).ToArray(),
                points = points.Select(point => new CapturedPoint { position = point.position, zone = point.zone, inside = point.inside, leak = point.leak }).ToArray(),
                notes = result.Layout.Notes.ToArray(),
            };
        }

        private static string Required(string name)
        {
            string value = Environment.GetEnvironmentVariable(Prefix + name);
            Assert.IsFalse(string.IsNullOrWhiteSpace(value), "Missing " + Prefix + name + "; use the isolated runner.");
            return value;
        }

        private static string HashFile(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        private static string Dependencies(string scenePath)
        {
            var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (string path in AssetDatabase.GetDependencies(scenePath, true))
            {
                // Resolve package assets too. Only UnityMeshLab's own code differs deliberately in A/B.
                if (path.StartsWith("Packages/com.sasharx.unitymeshlab/", StringComparison.Ordinal))
                    continue;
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

        private static string ProbeGroups(Scene scene) => string.Join("\n", scene.GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<LightProbeGroup>(true))
            .OrderBy(group => group.GetInstanceID())
            .Select(group => group.GetInstanceID() + " " + EditorJsonUtility.ToJson(group)));

        [Serializable]
        private sealed class CaptureSettings
        {
            // Explicit fresh diagnostic settings, not claimed to reproduce the unavailable 18 December report's settings.
            public float cellSize = .05f, poseRadius = .2f, poseHeight = .5f, stepHeight = .3f, seedHeight = 1f, sealGap = .3f;
            public long maxCells = 40000000;
            public int leakSamples = 64;
            public float margin = 1.5f, proxyMaxSize = .5f, minSpacing = .35f, redundancyError = .2f, fillSpacing = 3f;
            public bool glassIsolates = true, lightSources = true, bakeryLightSources = true;
            public int timeoutSeconds = 3600;

            public void Validate()
            {
                Assert.Greater(cellSize, 0f); Assert.Greater(poseRadius, 0f); Assert.GreaterOrEqual(poseHeight, 2f * poseRadius);
                Assert.Greater(maxCells, 0L); Assert.Greater(timeoutSeconds, 0);
                Assert.GreaterOrEqual(margin, 0f); Assert.GreaterOrEqual(stepHeight, 0f);
            }

            public ProbeRunSettings ToRunSettings() => new ProbeRunSettings
            {
                Space = new ProbeSpaceSettings { CellSize = cellSize, PoseRadius = poseRadius, PoseHeight = poseHeight, StepHeight = stepHeight,
                    SeedHeight = seedHeight, SealGap = sealGap, MaxCells = maxCells, LeakSamples = leakSamples },
                Margin = margin, ProxyMaxSize = proxyMaxSize, MinSpacing = minSpacing, RedundancyError = redundancyError,
                GlassIsolates = glassIsolates, FillSpacing = fillSpacing, LightSources = lightSources, BakeryLightSources = bakeryLightSources,
                StructurePlacement = true,
            };
        }

        [Serializable] private sealed class PurposeCount { public string purpose; public int count; }
        [Serializable] private sealed class CapturedProbe { public Vector3 position; public string zone, purpose, reason, check; }
        [Serializable] private sealed class CapturedPoint { public Vector3 position; public string zone; public bool inside; public float leak; }
        [Serializable]
        private sealed class CaptureResult
        {
            public string revision, unityVersion, scenePath, zone, utc, sceneSha256, dependencySha256, rulesJson, areasJson;
            public CaptureSettings settings;
            public bool structurePlacement = true;
            public bool sceneUnchanged, dependenciesUnchanged;
            public int accepted, isolation, structure, addedIsolation, addedCoverage, rejected, playerPoints, outside, abovePointOne, abovePointFive, insideGeometry;
            public float maxLeak, meanLeak, p95Leak, gridCell;
            public double seconds;
            public Vector3 gridRotation;
            public PurposeCount[] purposes;
            public CapturedProbe[] probes;
            public CapturedPoint[] points;
            public string[] notes;
        }
    }
}
