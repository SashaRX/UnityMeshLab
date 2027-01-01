using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    // The open space on the settings a fresh Light Probes tab hands the calculation (LightProbesTool.State.OutdoorSettings),
    // not on the calculation's own (new ProbeOutdoorSettings()), which the other open-space tests start from. The tab turns on
    // what the calculation has off: the placement from the structure of the air, the corners of objects, and for the placement
    // by the rounds (the tab's switch of the structure off) the probes along the sun's shadow, the ring under a cover, the
    // corners of walls aslant, the supports' spacing and the repairs' threshold. Each has its own test on the calculation's
    // settings; here they run together, as a Calculate from the tab runs them.
    public sealed class ProbeOutdoorTabSettingsTests
    {
        private static readonly ProbeBox Region = new ProbeBox(new Vector3(0f, -1f, 0f), new Vector3(40f, 10f, 40f));
        private static readonly ProbeBox StreetRegion = new ProbeBox(new Vector3(0f, -1f, 0f), new Vector3(40f, 12f, 40f));
        // The sun 45° up in the east.
        private static readonly Vector3 East = new Vector3(1f, 1f, 0f).normalized;

        private readonly List<Object> _created = new List<Object>();
        private bool _sceneMade;

        [SetUp]
        public void SetUp()
        {
            // The runs are advanced in a loop here, with no editor frame between the steps for Unity to end a build of its own in.
            ProbeRun.NavMeshInSteps = false;
        }

        [TearDown]
        public void TearDown()
        {
            ProbeRun.NavMeshInSteps = true;
            foreach (var created in _created.Where(created => created != null))
                Object.DestroyImmediate(created);
            _created.Clear();
            // The scene a test made is left empty for the tests after it.
            if (_sceneMade)
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            _sceneMade = false;
        }

        private T Track<T>(T created) where T : Object
        {
            _created.Add(created);
            return created;
        }

        // What a fresh tab sends the open space's calculation, with the named fields of its state set first. The state is the
        // tab's private class, so it is reached by its name: a rename fails here by that name.
        private static ProbeOutdoorSettings TabSettings(params (string field, object value)[] changed)
        {
            var type = typeof(LightProbesTool).GetNestedType("State", BindingFlags.NonPublic);
            Assert.IsNotNull(type, "LightProbesTool.State: the tab's state has another name now");
            object state = System.Activator.CreateInstance(type, true);
            foreach (var (field, value) in changed)
            {
                var info = type.GetField(field, BindingFlags.Instance | BindingFlags.Public);
                Assert.IsNotNull(info, "LightProbesTool.State." + field);
                info.SetValue(state, value);
            }
            var method = type.GetMethod("OutdoorSettings", BindingFlags.Instance | BindingFlags.Public);
            Assert.IsNotNull(method, "LightProbesTool.State.OutdoorSettings()");
            return (ProbeOutdoorSettings)method.Invoke(state, null);
        }

        // The tab's settings with its placement by the rounds: its switch of the structure off, the named fields set too.
        private static ProbeOutdoorSettings RoundsSettings(params (string field, object value)[] changed) =>
            TabSettings(new[] { ("outdoorStructure", (object)false) }.Concat(changed).ToArray());

        // Equal values; a settings object of its own (the structure's) by its public fields.
        private static bool Same(object a, object b)
        {
            if (a is float x && b is float y)
                return Mathf.Approximately(x, y);
            if (a is string[] words && b is string[] others)
                return words.SequenceEqual(others);
            if (a != null && b != null && a.GetType() == b.GetType() && a.GetType().IsClass && !(a is string) && !(a is System.Array))
                return a.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public).All(field => Same(field.GetValue(a), field.GetValue(b)));
            return Equals(a, b);
        }

        private static ProbeTestGeometry Ground(out int source)
        {
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            source = scene.Source("", true, "Ground", 48f, .1f);
            // Wider than the region, so no column stands on the ground's own edge.
            scene.Quad(new Vector3(-4f, 0f, -4f), new Vector3(-4f, 0f, 44f), new Vector3(44f, 0f, 44f), new Vector3(44f, 0f, -4f), source);
            return scene;
        }

        private static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        private static bool Stands(ProbeCandidate probe) => probe.status == ProbeCandidateStatus.Accepted;

        private static bool AlongTheShadow(ProbeCandidate probe) => ProbeOutdoorOptimizer.AtShadowEdge(new[] { probe });

        private static string Of(ProbeOutdoorPlacement.Counts placed) =>
            $"at corners {placed.AtCorners}, by ways in {placed.Entrances}, under covers {placed.CoverEdges}, along the sun's shadow {placed.SunEdges}, "
            + $"on the rim {placed.Rims}, on the open ground {placed.Fill}";

        // The start of the open space's probes as ProbeRun.OutdoorSteps makes it: the cover, the sun's shadow and the kinds of
        // places marked, then the sparse start of the choice by the error (EdgeSpacing 0), the corners' faces walls only and the
        // shadow of what the baked sun's shadow holds. settings: with the sun's direction, as ProbeRun.Sun sets it.
        private static (ProbeOutdoorSurface surface, ProbeGeometryIndex geometry, List<ProbeCandidate> candidates, ProbeOutdoorPlacement.Counts placed) Begin(
            ProbeTestGeometry scene, ProbeBox region, ProbeOutdoorSettings settings)
        {
            var geometry = scene.Build();
            var surface = ProbeOutdoorSurface.Build(geometry, region, null, null, settings, CancellationToken.None);
            surface.MarkCover(geometry, settings, CancellationToken.None);
            surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None);
            surface.Classify(geometry, scene.Sources, settings, CancellationToken.None);
            var start = settings.Copy();
            start.EdgeSpacing = 0f;
            var layout = new ProbeLayoutSettings { GlassIsolates = settings.GlassIsolates };
            var sources = scene.Sources;
            var candidates = ProbeOutdoorPlacement.Place(surface, geometry, start, CancellationToken.None, out var placed,
                source => source >= 0 && source < sources.Count && ProbeLayout.Separates(sources[source], layout),
                ProbeLayout.ShadowCasters(sources), sources);
            return (surface, geometry, candidates, placed);
        }

        // The start, then the choice by the error over it. forTheLight, pinned: the probes that stood at the start for a change
        // of the light, and of them those at a corner, as their reasons said before the choice added its notes.
        private static (ProbeOutdoorOptimizer optimizer, List<ProbeCandidate> candidates, List<ProbeCandidate> forTheLight, List<ProbeCandidate> pinned,
            ProbeOutdoorPlacement.Counts placed) Run(ProbeTestGeometry scene, ProbeBox region, ProbeOutdoorSettings settings)
        {
            var (surface, geometry, candidates, placed) = Begin(scene, region, settings);
            var forTheLight = candidates.Where(probe => Stands(probe) && ProbeOutdoorPlacement.ForTheLightsChange(probe)).ToList();
            var pinned = forTheLight.Where(ProbeOutdoorPlacement.Pinned).ToList();
            var optimizer = new ProbeOutdoorOptimizer(surface, geometry, scene.Sources, settings, Lightmapping.Tetrahedralize, null, CancellationToken.None);
            foreach (string _ in optimizer.Run(candidates))
            {
                // Each step is a stage's name: the run is the steps taken to the end.
            }
            return (optimizer, candidates, forTheLight, pinned, placed);
        }

        // Pairs of standing probes nearer than a distance.
        private static int Closer(List<ProbeCandidate> candidates, float distance)
        {
            var kept = candidates.Where(Stands).Select(candidate => candidate.position).ToList();
            int pairs = 0;
            for (int i = 0; i < kept.Count; i++)
                for (int j = i + 1; j < kept.Count; j++)
                    if ((kept[i] - kept[j]).sqrMagnitude < distance * distance)
                        pairs++;
            return pairs;
        }

        // What the clean-up may not do to the probes put for the light's change, whatever the settings: none of them is taken
        // out as needed by no place, and a corner (of walls, of the sun's shadow) never moves off its corner.
        private static void AssertKeptByPriority(List<ProbeCandidate> forTheLight, List<ProbeCandidate> pinned)
        {
            Assert.IsNotEmpty(forTheLight, "the start has probes put for the light's change");
            foreach (var probe in forTheLight)
                StringAssert.DoesNotContain("taken out", probe.reason, probe.position.ToString("F1"));
            foreach (var probe in pinned)
                StringAssert.DoesNotContain("now between them", probe.reason, probe.position.ToString("F1"));
        }

        // The tab's defaults differ from the calculation's own in eight settings and no more: a default changed on one side
        // alone, or a setting the tab starts to send, shows here. Seven of them change where probes go; the Bakery switch does
        // nothing in a scene with no Bakery lights. The air's layers for the debug view follow the package's debug switch and
        // are left out of the count.
        [Test]
        public void AFreshTabChangesEightSettingsOfTheCalculation()
        {
            var own = new ProbeOutdoorSettings();
            var tab = TabSettings();
            var changed = typeof(ProbeOutdoorSettings).GetFields(BindingFlags.Instance | BindingFlags.Public)
                .Where(field => field.Name != nameof(ProbeOutdoorSettings.AirLayers) && !Same(field.GetValue(own), field.GetValue(tab)))
                .Select(field => field.Name).OrderBy(name => name, System.StringComparer.Ordinal).ToList();

            CollectionAssert.AreEqual(new[]
            {
                nameof(ProbeOutdoorSettings.BakeryLightSources), nameof(ProbeOutdoorSettings.CoverEdgeSpacing), nameof(ProbeOutdoorSettings.ObjectCorners),
                nameof(ProbeOutdoorSettings.OutlineCorners), nameof(ProbeOutdoorSettings.RepairFrom), nameof(ProbeOutdoorSettings.ShadowEdgeSpacing),
                nameof(ProbeOutdoorSettings.StructurePlacement), nameof(ProbeOutdoorSettings.SupportSpacing),
            }, changed, "the settings a fresh tab sets apart from the calculation's own: " + string.Join(", ", changed));
            Assert.IsTrue(tab.StructurePlacement, "the open ground from the structure of the air");
            Assert.IsFalse(own.StructurePlacement);
            Assert.IsTrue(tab.ObjectCorners, "the corners of what stands on the open ground");
            Assert.AreEqual(DebugUi.Enabled, tab.AirLayers);
            Assert.IsNotNull(tab.Structure);
            Assert.IsTrue(Same(own.Structure, tab.Structure), "the structure's own settings are the calculation's");
            Assert.IsTrue(tab.BakeryLightSources);
            Assert.IsFalse(own.BakeryLightSources);
            Assert.AreEqual(3f, tab.CoverEdgeSpacing, 1e-4f, "the ring under a cover");
            Assert.IsTrue(tab.OutlineCorners, "the corners of walls aslant to the axes");
            Assert.AreEqual(2f, tab.RepairFrom, 1e-4f, "a place failing by less than twice its tolerance is left to the blend");
            Assert.AreEqual(6f, tab.ShadowEdgeSpacing, 1e-4f, "the probes along the sun's shadow");
            Assert.AreEqual(own.RoundSpacing, tab.SupportSpacing, 1e-4f, "the supports keep the rounds' spacing");
            // The rest is the calculation's own, among it what the tab shows as its fields.
            Assert.AreEqual(own.EdgeSpacing, tab.EdgeSpacing, 1e-4f);
            Assert.AreEqual(own.MaxSpacing, tab.MaxSpacing, 1e-4f);
            Assert.AreEqual(own.TargetBadShare, tab.TargetBadShare, 1e-5f);
            Assert.AreEqual(0, tab.MaxProbes);
            Assert.AreEqual(own.MaxRounds, tab.MaxRounds);
            Assert.AreEqual(own.Corners, tab.Corners);
        }

        // What the tab's fields can hold is brought within what the calculation takes, and the switch of the light's changes
        // turns off EdgeSpacing alone: the probes along the sun's shadow and under the covers keep their own fields.
        [Test]
        public void TheTabsFieldsReachTheCalculationWithinItsLimits()
        {
            var low = TabSettings(("outdoorSpacing", .5f), ("outdoorTarget", -5f), ("outdoorBudget", -3), ("outdoorMaxRounds", 0), ("outdoorRepairFrom", .2f),
                ("outdoorSunTolerance", 0f), ("outdoorSkyTolerance", -1f), ("outdoorRoundSpacing", -2f), ("outdoorSunGapPasses", -1), ("outdoorSunGapSpacing", -1f),
                ("outdoorShadowEdge", -1f), ("outdoorCoverEdge", -1f), ("outdoorPruneWorsen", -1f), ("outdoorMerge", -1f));
            Assert.AreEqual(2f, low.MaxSpacing);
            Assert.AreEqual(0f, low.TargetBadShare);
            Assert.AreEqual(0, low.MaxProbes);
            Assert.AreEqual(1, low.MaxRounds);
            Assert.AreEqual(1f, low.RepairFrom, "1: every failing place is repaired");
            Assert.AreEqual(.01f, low.SunTolerance);
            Assert.AreEqual(.01f, low.SkyTolerance);
            Assert.AreEqual(0f, low.RoundSpacing);
            Assert.AreEqual(0f, low.SupportSpacing);
            Assert.AreEqual(0, low.SunGapRounds);
            Assert.AreEqual(0f, low.SunGapSpacing);
            Assert.AreEqual(0f, low.ShadowEdgeSpacing);
            Assert.AreEqual(0f, low.CoverEdgeSpacing);
            Assert.AreEqual(0f, low.PruneWorsen);
            Assert.AreEqual(0f, low.MergeDistance);

            Assert.AreEqual(1f, TabSettings(("outdoorTarget", 250f)).TargetBadShare);
            var set = TabSettings(("outdoorSpacing", 20f), ("outdoorTarget", 25f), ("outdoorBudget", 400), ("outdoorRoundSpacing", 2.5f), ("outdoorShadowEdge", 4f),
                ("outdoorCoverEdge", 2f), ("outdoorRepairFrom", 3f), ("outdoorPrune", false), ("glassIsolates", false), ("bakeryLights", false));
            Assert.AreEqual(20f, set.MaxSpacing);
            Assert.AreEqual(.25f, set.TargetBadShare, 1e-5f);
            Assert.AreEqual(400, set.MaxProbes);
            Assert.AreEqual(2.5f, set.RoundSpacing);
            Assert.AreEqual(2.5f, set.SupportSpacing, "the supports follow the rounds' spacing");
            Assert.AreEqual(4f, set.ShadowEdgeSpacing);
            Assert.AreEqual(2f, set.CoverEdgeSpacing);
            Assert.AreEqual(3f, set.RepairFrom);
            Assert.IsFalse(set.Prune);
            Assert.IsFalse(set.GlassIsolates);
            Assert.IsFalse(set.BakeryLightSources);

            var plain = TabSettings(("outdoorRefine", false));
            Assert.AreEqual(0f, plain.EdgeSpacing, "the light's other changes are left alone");
            Assert.AreEqual(6f, plain.ShadowEdgeSpacing, 1e-4f, "the sun's shadow keeps its probes");
            Assert.AreEqual(3f, plain.CoverEdgeSpacing, 1e-4f, "and a cover its ring");
            Assert.IsTrue(plain.OutlineCorners);
            Assert.IsTrue(plain.ObjectCorners);
            Assert.IsTrue(plain.StructurePlacement, "the switch of the light's changes leaves the structure on");

            var rounds = RoundsSettings();
            Assert.IsFalse(rounds.StructurePlacement, "the tab's switch of the structure: the placement by the rounds");
            Assert.AreEqual(6f, rounds.ShadowEdgeSpacing, 1e-4f);
            Assert.IsTrue(rounds.ObjectCorners);
        }

        // A tower's shadow on open ground, the sun 45° up in the east. On the tab's rounds the start has probes on both sides
        // of the shadow's edge at both heights, each in the light its side names, with the shadow's corners pinned. On the
        // calculation's own the same start has none: the tab is what turns them on.
        [Test]
        public void TheSunsShadowHasItsProbesAtTheStartOnTheTabsSettingsAndNoneOnTheCalculationsOwn()
        {
            var scene = Ground(out int ground);
            scene.Box(new Vector3(18f, 0f, 18f), new Vector3(22f, 10f, 22f), ground);
            var settings = RoundsSettings();
            settings.SunDirection = East;
            var (_, geometry, candidates, placed) = Begin(scene, Region, settings);

            var edge = candidates.Where(probe => Stands(probe) && AlongTheShadow(probe)).ToList();
            Assert.Greater(placed.SunEdges, 0, Of(placed));
            Assert.AreEqual(placed.SunEdges, edge.Count, Of(placed));
            foreach (var purpose in new[] { ProbeCandidatePurpose.OutdoorLow, ProbeCandidatePurpose.OutdoorHigh })
            {
                Assert.IsTrue(edge.Any(probe => probe.purpose == purpose && probe.reason.Contains("in the sun")), purpose + " in the sun");
                Assert.IsTrue(edge.Any(probe => probe.purpose == purpose && probe.reason.Contains("in the shadow")), purpose + " in the shadow");
            }
            var corners = edge.Where(probe => probe.reason.Contains(ProbeShadowEdges.CornerMark)).ToList();
            Assert.IsNotEmpty(corners, "the corners of the shadow's end");
            Assert.IsTrue(corners.All(ProbeOutdoorPlacement.Pinned));
            Assert.IsTrue(edge.All(ProbeOutdoorPlacement.ForTheLightsChange));
            foreach (var probe in edge)
                Assert.AreEqual(probe.reason.Contains("in the shadow"), geometry.Ray(probe.position, East, 300f, out _), probe.reason + " at " + probe.position);

            var own = new ProbeOutdoorSettings { SunDirection = East };
            var (_, _, ownCandidates, ownPlaced) = Begin(scene, Region, own);
            Assert.AreEqual(0, ownPlaced.SunEdges + ownPlaced.CoverEdges + ownPlaced.Entrances, Of(ownPlaced));
            Assert.IsFalse(ownCandidates.Any(AlongTheShadow));
        }

        // A gazebo's roof 3 m up over x, z 12.2..16.8 and no sun. On the tab's rounds its covered side has its ring of pairs
        // at the start; on the calculation's own the start has no probe put for the cover.
        [Test]
        public void ASmallCoverHasItsRingAtTheStartOnTheTabsSettings()
        {
            var scene = Ground(out int ground);
            scene.Box(new Vector3(12.2f, 3f, 12.2f), new Vector3(16.8f, 3.2f, 16.8f), ground);
            var settings = RoundsSettings();
            var (_, _, candidates, placed) = Begin(scene, Region, settings);

            var edge = candidates.Where(probe => Stands(probe) && probe.reason.StartsWith(ProbeOutdoorPlacement.CoverEdgePrefix, System.StringComparison.Ordinal)).ToList();
            Assert.Greater(placed.CoverEdges, 0, Of(placed));
            Assert.AreEqual(placed.CoverEdges, edge.Count, Of(placed));
            Assert.AreEqual(0, placed.Entrances + placed.SunEdges, Of(placed));
            Assert.IsTrue(edge.All(probe => probe.reason.Contains("under it")), "the covered side alone");
            Assert.IsTrue(edge.All(probe => probe.position.y < 3f && Mathf.Max(Mathf.Abs(probe.position.x - 14.5f), Mathf.Abs(probe.position.z - 14.5f)) < 2.3f + .1f),
                string.Join("; ", edge.Select(probe => probe.position.ToString("F1"))));
            Assert.IsTrue(edge.All(ProbeOutdoorPlacement.ForTheLightsChange));
            var low = edge.Where(probe => probe.purpose == ProbeCandidatePurpose.OutdoorLow).ToList();
            // A ring round a 4.6 m square, 3 m apart: its sides, not one pair in the middle and not one a column.
            Assert.That(low.Count, Is.InRange(3, 8), Of(placed));
            for (int i = 0; i < low.Count; i++)
                for (int j = i + 1; j < low.Count; j++)
                    Assert.GreaterOrEqual(Flat(low[i].position, low[j].position), settings.CoverEdgeSpacing - 1e-3f);
            Assert.IsTrue(edge.Any(probe => probe.purpose == ProbeCandidatePurpose.OutdoorHigh), "and under the roof");

            var (_, _, _, ownPlaced) = Begin(scene, Region, new ProbeOutdoorSettings());
            Assert.AreEqual(0, ownPlaced.CoverEdges, Of(ownPlaced));
        }

        // A building turned 30 degrees to the world's axes: on the tab's rounds each of its four corners has a pinned probe
        // at the start, though the columns show no corner of it.
        [Test]
        public void ABuildingAslantHasProbesAtItsCornersOnTheTabsSettings()
        {
            var scene = Ground(out int ground);
            var turn = Quaternion.Euler(0f, 30f, 0f);
            var centre = new Vector3(20f, 0f, 20f);
            Vector3 Corner(int k) => centre + turn * new Vector3(k == 0 || k == 3 ? -4f : 4f, 0f, k < 2 ? -4f : 4f);
            for (int k = 0; k < 4; k++)
            {
                Vector3 a = Corner(k), b = Corner((k + 1) % 4);
                scene.Quad(a, a + Vector3.up * 4f, b + Vector3.up * 4f, b, ground);
            }
            // Solid: slabs a metre apart leave no place to stand inside, and its top is out of a climb's reach.
            for (float up = 1f; up <= 4f; up += 1f)
                scene.Quad(Corner(0) + Vector3.up * up, Corner(1) + Vector3.up * up, Corner(2) + Vector3.up * up, Corner(3) + Vector3.up * up, ground);
            var (_, _, candidates, placed) = Begin(scene, Region, RoundsSettings());

            var corners = candidates.Where(probe => Stands(probe) && probe.reason.StartsWith(ProbeOutdoorPlacement.OuterCornerPrefix, System.StringComparison.Ordinal)).ToList();
            string found = Of(placed) + "; outer corners' probes at: " + string.Join("; ", corners.Select(probe => probe.position.ToString("F1")));
            Assert.Greater(placed.AtCorners, 0, found);
            for (int k = 0; k < 4; k++)
                Assert.IsTrue(corners.Any(probe => Flat(probe.position, Corner(k)) < 3f), "the corner at " + Corner(k).ToString("F1") + ": " + found);
            Assert.IsTrue(corners.All(ProbeOutdoorPlacement.Pinned));
        }

        // The tower's shadow through the whole choice by the error on the tab's rounds as they are (30 rounds, the repairs
        // from twice the tolerance, the supports' spacing, the merge): no place of the check ends outside the probes, no two
        // probes stand on one place, and the probes along the shadow outlive the clean-up by their priority.
        [Test]
        public void TheProbesAlongTheShadowOutliveTheChoiceByTheErrorOnTheTabsSettings()
        {
            var scene = Ground(out int ground);
            scene.Box(new Vector3(18f, 0f, 18f), new Vector3(22f, 10f, 22f), ground);
            var settings = RoundsSettings();
            settings.SunDirection = East;
            var (optimizer, candidates, forTheLight, pinned, placed) = Run(scene, Region, settings);

            var edge = forTheLight.Where(AlongTheShadow).ToList();
            Assert.Greater(edge.Count, 0, Of(placed));
            Assert.GreaterOrEqual(optimizer.Curve.Count, 1);
            var last = optimizer.Curve[optimizer.Curve.Count - 1];
            string ended = $"{last.Probes} probes, {last.Bad} of {last.Places} places fail, {last.Outside} outside, {last.Leaking} with light from behind a wall; "
                + $"{optimizer.PlacesLeftToTheBlend} left to the blend, {optimizer.Merged} merged, {optimizer.Removed} taken out; start: " + Of(placed);
            Assert.AreEqual(0, last.Outside, ended);
            Assert.AreEqual(0, Closer(candidates, settings.DuplicateDistance - 1e-3f), "two probes on one place; " + ended);
            AssertKeptByPriority(forTheLight, pinned);
            Assert.GreaterOrEqual(edge.Count(Stands) * 2, edge.Count, "most of the probes along the shadow stay; " + ended);
        }

        // A street between two buildings (ProbeCornerTests.Street: an L-shaped block, a hall with a door, a deck over the
        // street) with the sun, calculated whole by the rounds on the tab's settings and on the calculation's own. The tab's start has what
        // the other lacks (probes along the sun's shadow, under the deck); its result leaves no place of the check and no point
        // of the walks outside the probes, puts no two probes on one place and keeps the probes put for the light's change.
        // Both results are written to the log side by side.
        [Test]
        public void TheStreetIsCalculatedWholeOnTheTabsSettings()
        {
            var scene = ProbeCornerTests.Street(out _, out _, out _);
            var tab = RoundsSettings();
            tab.SunDirection = ProbeCornerTests.Sun;
            var own = new ProbeOutdoorSettings { SunDirection = ProbeCornerTests.Sun };
            var walks = ProbeCornerTests.Walks(tab).Concat(ProbeCornerTests.HeldOut()).SelectMany(walk => walk.Value).ToList();

            var lines = new List<string>();
            var outside = new Dictionary<string, int>();
            var ends = new Dictionary<string, ProbeOutdoorOptimizer.Quality>();
            List<ProbeCandidate> tabCandidates = null, tabForTheLight = null, tabPinned = null;
            ProbeOutdoorPlacement.Counts tabPlaced = default, ownPlaced = default;
            int ownLeftToTheBlend = 0;
            foreach (var (name, settings) in new[] { ("the tab's settings", tab), ("the calculation's own", own) })
            {
                var (optimizer, candidates, forTheLight, pinned, placed) = Run(scene, StreetRegion, settings);
                var probes = candidates.Where(Stands).Select(candidate => candidate.position).ToList();
                var walked = optimizer.MeasureRoute(walks, probes);
                var last = optimizer.Curve[optimizer.Curve.Count - 1];
                ends[name] = last;
                outside[name] = walked.Count(place => !place.inside);
                lines.Add($"{name}: {probes.Count} probes; start: {Of(placed)}");
                lines.Add($"  places of the check: {last.Bad} of {last.Places} fail, {last.Outside} outside, {last.Leaking} with light from behind a wall, "
                    + $"sun off by {last.SunMean:0.000} and sky by {last.SkyMean:0.000} on average");
                lines.Add($"  the walks' {walked.Count} points: {walked.Count(place => place.Fails)} fail, {outside[name]} outside, "
                    + $"{walked.Count(place => place.inside && place.leak > settings.LeakTolerance * (1f + 1e-3f))} with light from behind a wall");
                lines.Add($"  {optimizer.PlacesLeftToTheBlend} times a failing place was left to the blend, {optimizer.SupportsLeftToANeighbour} to a support that stands, "
                    + $"{optimizer.Merged} merged, {optimizer.Removed} taken out, pairs nearer than 1 m: {Closer(candidates, 1f)}");
                if (settings == tab)
                {
                    tabCandidates = candidates;
                    tabForTheLight = forTheLight;
                    tabPinned = pinned;
                    tabPlaced = placed;
                }
                else
                {
                    ownPlaced = placed;
                    ownLeftToTheBlend = optimizer.PlacesLeftToTheBlend;
                }
            }
            string report = string.Join("\n", lines);
            TestContext.WriteLine(report);

            Assert.Greater(tabPlaced.SunEdges, 0, report);
            Assert.Greater(tabPlaced.CoverEdges, 0, report);
            Assert.Greater(tabPlaced.AtCorners, 0, report);
            Assert.AreEqual(0, ownPlaced.SunEdges + ownPlaced.CoverEdges, report);
            Assert.AreEqual(0, ownLeftToTheBlend, "the calculation's own repairs every failing place; " + report);
            Assert.AreEqual(0, ends["the tab's settings"].Outside, report);
            Assert.AreEqual(0, outside["the tab's settings"], report);
            Assert.AreEqual(0, Closer(tabCandidates, tab.DuplicateDistance - 1e-3f), "two probes on one place; " + report);
            AssertKeptByPriority(tabForTheLight, tabPinned);
        }

        // The tab's switch of the light's changes off still has the sun read: the probes along its shadow have their own field,
        // and the structure reads the air's light. With the rounds, and that field at 0 too, the sun is not looked at.
        [Test]
        public void TheSunIsReadForTheShadowsProbesWithTheLightsOtherChangesOff()
        {
            var scene = EmptyScene();
            var light = Sun();

            var fresh = TabSettings();
            StringAssert.StartsWith("The sun's shadow from Sun_Test", ProbeRun.Sun(scene, fresh));
            Assert.Less(Vector3.Angle(-light.transform.forward, fresh.SunDirection), .01f);

            var plain = TabSettings(("outdoorRefine", false));
            StringAssert.StartsWith("The sun's shadow from Sun_Test", ProbeRun.Sun(scene, plain));
            Assert.Less(Vector3.Angle(-light.transform.forward, plain.SunDirection), .01f, "the shadow's edge is asked for: the sun's direction");

            var structure = TabSettings(("outdoorRefine", false), ("outdoorShadowEdge", 0f));
            StringAssert.StartsWith("The sun's shadow from Sun_Test", ProbeRun.Sun(scene, structure));
            Assert.Less(Vector3.Angle(-light.transform.forward, structure.SunDirection), .01f, "the structure reads the sun's shadow in the air");

            var off = RoundsSettings(("outdoorRefine", false), ("outdoorShadowEdge", 0f));
            StringAssert.Contains("not looked at", ProbeRun.Sun(scene, off));
            Assert.AreEqual(Vector3.zero, off.SunDirection);
        }

        // A run over a scene as Calculate starts it from a fresh tab, with no room selected: a ground, a tower that is a wall for
        // the light and is baked into it, and a baked sun. The open ground is placed from the structure of its air: the run
        // reads the sun and the air, puts probes at the corners of the tower's shadow, low and high, and none in the tower;
        // the rounds' start is not made.
        [Test]
        public void ARunOverASceneOnTheTabsSettingsPlacesFromTheStructureOfTheAir()
        {
            var scene = EmptyScene();
            Sun();
            var tower = Tower();
            using (var run = ProbeRun.Outdoor(scene, new ProbeSceneRules(), TabSettings(), null, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                var result = run.Result;
                Assert.IsNotNull(result);
                Assert.IsNotNull(result.Outdoor);
                var accepted = result.Accepted.ToList();
                string notes = $"{accepted.Count} probes, {result.Layout.Outside} places outside\n" + string.Join("\n", result.Layout.Notes);
                TestContext.WriteLine(notes);
                Assert.IsTrue(result.Outdoor.Settings.StructurePlacement, notes);
                Assert.IsTrue(result.Layout.Notes.Any(note => note.Contains("Probes at the vertices of the air's volumes")), notes);
                Assert.IsTrue(result.Layout.Notes.Any(note => note.StartsWith("The sun's shadow from Sun_Test", System.StringComparison.Ordinal)), notes);
                Assert.Less(Vector3.Angle(East, result.Outdoor.Settings.SunDirection), .01f, notes);
                Assert.IsNotNull(result.Outdoor.Air, "the air is read for the structure");
                Assert.IsFalse(result.Outdoor.Surface.Spans.Any(place => place.shaded || place.shadedLow), "the places' own marks of the shadow are the rounds' to read");
                var placed = result.Outdoor.Placed;
                Assert.AreEqual(0, placed.SunEdges + placed.CoverEdges + placed.AtCorners + placed.Rims + placed.Fill, "no start by the rounds; " + Of(placed));
                var vertices = accepted.Where(candidate => ProbeRoles.Outdoor(candidate) == ProbeRole.ShadowVertex).ToList();
                Assert.IsTrue(vertices.Any(candidate => candidate.purpose == ProbeCandidatePurpose.OutdoorLow)
                    && vertices.Any(candidate => candidate.purpose == ProbeCandidatePurpose.OutdoorHigh), "the shadow's corners, low and high; " + notes);
                var inside = tower;
                inside.Expand(-.02f);
                var inTheTower = accepted.Where(candidate => inside.Contains(candidate.position)).ToList();
                Assert.IsEmpty(inTheTower, string.Join("; ", inTheTower.Select(candidate => candidate.position.ToString("F1") + " " + candidate.reason)));
                Assert.IsNotNull(result.Quality);
            }
        }

        // The same scene with the tab's switch of the structure off: the run reads the sun, starts with probes along the tower's
        // shadow and leaves some standing, leaves no place outside the probes and no probe in the tower. On the calculation's
        // own the same scene starts with none along the shadow.
        [Test]
        public void ARunOverASceneOnTheTabsRoundsStartsWithProbesAlongTheSunsShadow()
        {
            var scene = EmptyScene();
            Sun();
            var tower = Tower();
            using (var run = ProbeRun.Outdoor(scene, new ProbeSceneRules(), RoundsSettings(), null, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                var result = run.Result;
                Assert.IsNotNull(result);
                Assert.IsNotNull(result.Outdoor);
                string notes = Of(result.Outdoor.Placed) + "\n" + string.Join("\n", result.Layout.Notes);
                Assert.IsTrue(result.Layout.Notes.Any(note => note.StartsWith("The sun's shadow from Sun_Test", System.StringComparison.Ordinal)), notes);
                Assert.Less(Vector3.Angle(East, result.Outdoor.Settings.SunDirection), .01f, notes);
                Assert.Greater(result.Outdoor.Placed.SunEdges, 0, notes);
                Assert.IsTrue(result.Outdoor.Surface.Spans.Any(place => place.shaded), "the tower's shadow is marked on the places");
                var accepted = result.Accepted.ToList();
                Assert.IsTrue(accepted.Any(AlongTheShadow), "probes along the shadow stand in the result; " + notes);
                var inside = tower;
                inside.Expand(-.02f);
                var inTheTower = accepted.Where(candidate => inside.Contains(candidate.position)).ToList();
                Assert.IsEmpty(inTheTower, string.Join("; ", inTheTower.Select(candidate => candidate.position.ToString("F1") + " " + candidate.reason)));
                Assert.AreEqual(0, result.Layout.Outside, notes);
                Assert.IsNotNull(result.Quality);
            }
            using (var run = ProbeRun.Outdoor(scene, new ProbeSceneRules(), new ProbeOutdoorSettings(), null, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                Assert.IsNotNull(run.Result);
                Assert.IsNotNull(run.Result.Outdoor);
                Assert.AreEqual(0, run.Result.Outdoor.Placed.SunEdges, Of(run.Result.Outdoor.Placed));
            }
        }

        private UnityEngine.SceneManagement.Scene EmptyScene()
        {
            // Like the repository's scene tests: the EditMode runner may own an untitled scene, and the temporary one takes its place.
            _sceneMade = true;
            return EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        // A baked sun with hard shadows, 45° up in the east, the scene's own.
        private Light Sun()
        {
            var light = Track(new GameObject("Sun_Test")).AddComponent<Light>();
            light.type = LightType.Directional;
            light.shadows = LightShadows.Hard;
            light.lightmapBakeType = LightmapBakeType.Baked;
            light.transform.rotation = Quaternion.LookRotation(-East);
            RenderSettings.sun = light;
            return light;
        }

        // A ground 37.2 m square to stand on and a tower 10 m tall over x, z 18..22: a wall by the rules (under StaticModules),
        // in no room, baked into the lighting and casting its shadow.
        private Bounds Tower()
        {
            var ground = Track(new GameObject("Ground_Test"));
            ground.transform.position = new Vector3(20f, -.5f, 20f);
            ground.AddComponent<BoxCollider>().size = new Vector3(37.2f, 1f, 37.2f);

            var shell = Track(new GameObject("StaticModules"));
            var walls = new GameObject("Tower_Test");
            walls.transform.SetParent(shell.transform, false);
            walls.transform.position = new Vector3(20f, 5f, 20f);
            var size = new Vector3(4f, 10f, 4f);
            var mesh = Track(new Mesh { name = "Tower_Test" });
            var corners = Enumerable.Range(0, 8).Select(i => Vector3.Scale(size * .5f, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1))).ToList();
            mesh.SetVertices(corners);
            mesh.SetTriangles(new[] { 0, 4, 6, 0, 6, 2, 1, 3, 7, 1, 7, 5, 0, 1, 5, 0, 5, 4, 2, 6, 7, 2, 7, 3, 0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6 }, 0);
            mesh.RecalculateBounds();
            walls.AddComponent<MeshFilter>().sharedMesh = mesh;
            walls.AddComponent<MeshRenderer>().sharedMaterial = Track(new Material(Shader.Find("Hidden/Internal-Colored")) { name = "M_Test", renderQueue = 2000 });
            walls.AddComponent<BoxCollider>().size = size;
            GameObjectUtility.SetStaticEditorFlags(walls, StaticEditorFlags.ContributeGI);
            Physics.SyncTransforms();
            return new Bounds(walls.transform.position, size);
        }

        private static void Pump(ProbeRun run)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (run.Advance())
            {
                Assert.Less(watch.Elapsed.TotalSeconds, 300.0, "the run did not finish: " + run.Stage);
                Thread.Sleep(1);
            }
        }
    }
}
