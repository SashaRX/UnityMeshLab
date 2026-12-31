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
    // A long straight edge of the sun's shadow, where the two placements of the open ground differ most. The structure of the
    // air (the tab's own, ProbeStructurePlacement) puts its probes at the vertices of the air's volumes of one light, and a
    // straight edge has none between its ends. The rounds (the tab's switch of the structure off) put probes along the edge
    // and then add by the error. Both are run over one scene on the settings a fresh Light Probes tab hands the calculation,
    // and both sets are measured the same way: the player's places by the middle of the edge, away from the shadow's corners,
    // each by how far the probes' blend of the sun is off what the body sees there (ProbeOutdoorOptimizer.Place.sunError).
    public sealed class ProbeStraightShadowEdgeTests
    {
        // The sun 45° up in the east.
        private static readonly Vector3 East = new Vector3(1f, 1f, 0f).normalized;
        // The wall: x 26..27, z 6..34, 8 m tall. Its shadow lies west of it, 8 m wide on the ground.
        private static readonly Vector3 WallCentre = new Vector3(26.5f, 4f, 20f);
        private static readonly Vector3 WallSize = new Vector3(1f, 8f, 28f);
        // The middle of the shadow's far edge: 6 m off the shadow's corners at each end, 3 m to each side of the edge.
        private const float EndsOff = 6f;
        private const float Aside = 3f;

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

        // The places by the middle of the edge under one set of probes.
        private sealed class Along
        {
            public int Probes, Near, Places, Sunlit, Shaded, Outside, Bad;
            public float Mean, Worst;

            public string Words(string name) =>
                $"{name}: {Probes} probes, {Near} of them by the middle of the edge; {Places} places there ({Sunlit} in full sun, {Shaded} in full shade), "
                + $"{Bad} over the sun's tolerance ({Outside} of them outside the probes), the sun's error {Mean:0.00} on the average and {Worst:0.00} at most";
        }

        // The structure's set serves the places by the middle of a straight shadow edge no worse than the rounds' set: no more
        // of them are outside the probes or over the sun's tolerance.
        [Test]
        public void TheStructureKeepsTheSunAlongAStraightShadowEdgeNoWorseThanTheRounds()
        {
            var scene = EmptyScene();
            Sun();
            Wall();

            var structure = Run(scene, TabSettings(), true);
            var rounds = Run(scene, TabSettings(("outdoorStructure", false)), false);
            string both = structure.Words("The structure of the air") + "\n" + rounds.Words("The rounds");
            TestContext.WriteLine(both);

            // The scene holds what is compared: places on both sides of the edge, the same ones under both sets.
            Assert.GreaterOrEqual(structure.Places, 12, both);
            Assert.AreEqual(structure.Places, rounds.Places, both);
            Assert.Greater(structure.Sunlit, 0, both);
            Assert.Greater(structure.Shaded, 0, both);
            Assert.AreEqual(structure.Sunlit, rounds.Sunlit, both);
            Assert.AreEqual(structure.Shaded, rounds.Shaded, both);

            Assert.LessOrEqual(structure.Bad, rounds.Bad, "places by the middle of the edge over the sun's tolerance\n" + both);
        }

        // One whole run over the scene as a Calculate from the tab runs it, and its accepted probes against the places by the
        // middle of the shadow's edge: the run's own ground, geometry and settings, measured as the calculation measures a set.
        private static Along Run(UnityEngine.SceneManagement.Scene scene, ProbeOutdoorSettings settings, bool byTheStructure)
        {
            using (var run = ProbeRun.Outdoor(scene, new ProbeSceneRules(), settings, null, Lightmapping.Tetrahedralize))
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (run.Advance())
                {
                    Assert.Less(watch.Elapsed.TotalSeconds, 300.0, "the run did not finish: " + run.Stage);
                    Thread.Sleep(1);
                }

                Assert.IsNull(run.Error, run.Error);
                var result = run.Result;
                Assert.IsNotNull(result);
                Assert.IsNotNull(result.Outdoor);
                string notes = string.Join("\n", result.Layout.Notes);
                var read = result.Outdoor.Settings;
                Assert.AreEqual(byTheStructure, read.StructurePlacement, notes);
                Assert.Less(Vector3.Angle(East, read.SunDirection), .01f, notes);
                Assert.AreEqual(byTheStructure, result.Outdoor.Placed.SunEdges == 0, "probes along the shadow's edge at the start: the rounds' alone\n" + notes);
                Assert.IsNotNull(result.Geometry, notes);

                var probes = result.Accepted.Select(candidate => candidate.position).ToList();
                Assert.GreaterOrEqual(probes.Count, 4, notes);
                var optimizer = new ProbeOutdoorOptimizer(result.Outdoor.Surface, result.Geometry, result.Sources, read, Lightmapping.Tetrahedralize, null,
                    CancellationToken.None);
                optimizer.ReadPlaces();
                optimizer.Measure(probes);

                // The shadow's far edge at a height: the wall's west face less what is left of the wall over that height. Over
                // the wall's top there is no shadow and no edge: a point up there (on the wall's top) is none of the edge's.
                float north = WallCentre.z + WallSize.z * .5f - EndsOff, south = WallCentre.z - WallSize.z * .5f + EndsOff;
                float Edge(float height) => WallCentre.x - WallSize.x * .5f - (WallSize.y - height);
                bool ByTheMiddle(Vector3 point) => point.y < WallSize.y && point.z >= south && point.z <= north && Mathf.Abs(point.x - Edge(point.y)) <= Aside;

                var places = optimizer.Places.Where(place => place.user == null && ByTheMiddle(place.position)).ToList();
                var inside = places.Where(place => place.inside).ToList();
                float tolerance = read.SunTolerance * (1f + 1e-3f);
                return new Along
                {
                    Probes = probes.Count,
                    Near = probes.Count(ByTheMiddle),
                    Places = places.Count,
                    Sunlit = places.Count(place => place.sunLow >= .999f),
                    Shaded = places.Count(place => place.sunHigh <= .001f),
                    Outside = places.Count - inside.Count,
                    Bad = places.Count(place => !place.inside || place.sunError > tolerance),
                    Mean = inside.Count > 0 ? inside.Average(place => place.sunError) : 0f,
                    Worst = inside.Count > 0 ? inside.Max(place => place.sunError) : 0f,
                };
            }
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

        // A ground 37.2 m square to stand on and the long wall across the sun: a wall by the rules (under StaticModules), in no
        // room, baked into the lighting and casting its shadow.
        private void Wall()
        {
            var ground = Track(new GameObject("Ground_Test"));
            ground.transform.position = new Vector3(20f, -.5f, 20f);
            ground.AddComponent<BoxCollider>().size = new Vector3(37.2f, 1f, 37.2f);

            var shell = Track(new GameObject("StaticModules"));
            var walls = new GameObject("Wall_Test");
            walls.transform.SetParent(shell.transform, false);
            walls.transform.position = WallCentre;
            var mesh = Track(new Mesh { name = "Wall_Test" });
            var corners = Enumerable.Range(0, 8).Select(i => Vector3.Scale(WallSize * .5f, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1))).ToList();
            mesh.SetVertices(corners);
            mesh.SetTriangles(new[] { 0, 4, 6, 0, 6, 2, 1, 3, 7, 1, 7, 5, 0, 1, 5, 0, 5, 4, 2, 6, 7, 2, 7, 3, 0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6 }, 0);
            mesh.RecalculateBounds();
            walls.AddComponent<MeshFilter>().sharedMesh = mesh;
            walls.AddComponent<MeshRenderer>().sharedMaterial = Track(new Material(Shader.Find("Hidden/Internal-Colored")) { name = "M_Test", renderQueue = 2000 });
            walls.AddComponent<BoxCollider>().size = WallSize;
            GameObjectUtility.SetStaticEditorFlags(walls, StaticEditorFlags.ContributeGI);
            Physics.SyncTransforms();
        }
    }
}
