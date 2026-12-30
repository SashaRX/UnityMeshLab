// VertexSceneLightingTests.cs — the scene's light read for a Lighting fill: what of the scene takes part in it, the
// shadows of the model's own LODs and of what stands around it, and the read in the steps of the preview's ticks.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    public sealed class VertexSceneLightingTests
    {
        const float Eps = 1e-4f;
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

        readonly List<Object> owned = new List<Object>();

        [SetUp]
        public void SetUp()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = Color.black;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in owned) if (o != null) Object.DestroyImmediate(o);
            owned.Clear();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        // A square of the ground, looking up, from (x, z) - 1/2 to (x, z) + 1/2; its four corners are drawn in to be inside
        // whatever stands over the square.
        Mesh Square(MeshTopology topology = MeshTopology.Triangles)
        {
            const float Half = .4f;
            var mesh = new Mesh
            {
                vertices = new[] { new Vector3(-Half, 0, -Half), new Vector3(-Half, 0, Half), new Vector3(Half, 0, Half), new Vector3(Half, 0, -Half) },
            };
            mesh.SetIndices(topology == MeshTopology.Quads ? new[] { 0, 1, 2, 3 } : new[] { 0, 1, 2, 0, 2, 3 }, topology, 0);
            mesh.RecalculateNormals();
            owned.Add(mesh);
            return mesh;
        }

        MeshRenderer Show(string name, Mesh mesh, Vector3 at, Transform parent = null, float size = 1f)
        {
            var go = new GameObject(name);
            owned.Add(go);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = at;
            go.transform.localScale = Vector3.one * size;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            return go.AddComponent<MeshRenderer>();
        }

        // The sun, straight down, with hard shadows.
        void Sun()
        {
            var go = new GameObject("Sun");
            owned.Add(go);
            go.transform.rotation = Quaternion.LookRotation(Vector3.down, Vector3.forward);
            var light = go.AddComponent<Light>();
            light.type = LightType.Directional;
            light.color = Color.white;
            light.intensity = 1f;
            light.shadows = LightShadows.Hard;
        }

        static VertexPaintModel Model(Transform root, params Renderer[] renderers)
            => new VertexPaintModel(renderers.Select((r, i) => VertexPaintMesh.Read(r.GetComponent<MeshFilter>().sharedMesh,
                root.worldToLocalMatrix * r.transform.localToWorldMatrix, 0, i)).ToList());

        static VertexSceneLighting Capture(Transform root, VertexPaintModel model, params Renderer[] renderers)
            => VertexSceneLighting.Capture(root, root.localToWorldMatrix, renderers, model, VertexLightParts.Direct | VertexLightParts.Ambient);

        static void AssertLit(float expected, Color[] light, string message)
        {
            foreach (var c in light) Assert.AreEqual(expected, c.g, Eps, message);
        }

        // Three squares of a model under the sun: one free, one under a neighbour's roof, one under a roof of the model.
        [Test]
        public void AMeshIsShadedByWhatStandsAroundAndByTheModelsOwnRenderers()
        {
            Sun();
            var square = Square();
            var root = new GameObject("Model").transform;
            owned.Add(root.gameObject);
            var free = Show("Free", square, Vector3.zero, root);
            var underNeighbour = Show("UnderNeighbour", square, new Vector3(2, 0, 0), root);
            var underOwn = Show("UnderOwn", square, new Vector3(4, 0, 0), root);
            Show("Roof", square, new Vector3(4, 1, 0), root, 2f);
            Show("Neighbour", square, new Vector3(2, 1, 0), null, 2f);
            Show("Neighbour_COL", square, new Vector3(0, 1, 0), null, 2f);
            Show("NoShadow", square, new Vector3(0, 2, 0), null, 2f).shadowCastingMode = ShadowCastingMode.Off;

            var model = Model(root, free, underNeighbour, underOwn);
            var light = Capture(root, model, free, underNeighbour, underOwn);
            AssertLit(1f, light.Light(model.meshes[0], VertexLightParts.Direct), "Neither a collision mesh nor one that casts no shadow shades");
            AssertLit(0f, light.Light(model.meshes[1], VertexLightParts.Direct), "A neighbour");
            AssertLit(0f, light.Light(model.meshes[2], VertexLightParts.Direct), "The model's own roof, no painted mesh itself");
            StringAssert.Contains("1 scene shadow caster(s) within reach, 2 triangles", light.Summary);
        }

        // LOD1 lies over LOD0 in the scene: each is shaded by its own LOD and by what shows with every LOD.
        [Test]
        public void ALodIsNotShadedByAnotherLod()
        {
            Sun();
            var square = Square();
            var root = new GameObject("Model").transform;
            owned.Add(root.gameObject);
            var lod0 = Show("Part_LOD0", square, Vector3.zero, root);
            var lod1 = Show("Part_LOD1", square, new Vector3(0, .5f, 0), root, 2f);
            var lod1Low = Show("Low_LOD1", square, Vector3.zero, root);
            var always = Show("Sign", square, new Vector3(3, 0, 0), root);
            var lod0Roof = Show("Roof_LOD0", square, new Vector3(3, 1, 0), root, 2f);
            root.gameObject.AddComponent<LODGroup>().SetLODs(new[]
            {
                new LOD(.5f, new Renderer[] { lod0, lod0Roof }), new LOD(.1f, new Renderer[] { lod1, lod1Low }),
            });

            var model = Model(root, lod0, lod1, lod1Low, always);
            var light = Capture(root, model, lod0, lod1, lod1Low, always);
            AssertLit(1f, light.Light(model.meshes[0], VertexLightParts.Direct), "LOD0 lies under LOD1 and is not shown with it");
            AssertLit(1f, light.Light(model.meshes[1], VertexLightParts.Direct), "The top of LOD1");
            AssertLit(0f, light.Light(model.meshes[2], VertexLightParts.Direct), "LOD1 under LOD1");
            AssertLit(0f, light.Light(model.meshes[3], VertexLightParts.Direct), "In no LODGroup: lit as LOD0 is shown");
        }

        // Through the model's own casters a light's culling mask leaves out, onto the one behind them: on the plugin's rays and
        // on the managed tree.
        [TestCase(true)] [TestCase(false)]
        public void ALightPassesThroughTheModelsCastersItsMaskLeavesOut(bool native)
        {
            const int Glass = 3;
            bool wasNative = TriangleRays.UseNative;
            TriangleRays.UseNative = native;
            try
            {
                Sun();
                Object.FindObjectsByType<Light>(FindObjectsSortMode.None).Single().cullingMask = ~(1 << Glass);
                var square = Square();
                var root = new GameObject("Model").transform;
                owned.Add(root.gameObject);
                var underGlass = Show("UnderGlass", square, Vector3.zero, root);
                var underBoth = Show("UnderBoth", square, new Vector3(3, 0, 0), root);
                Show("Glass", square, new Vector3(0, 1, 0), root, 2f).gameObject.layer = Glass;
                Show("Glass", square, new Vector3(3, 1, 0), root, 2f).gameObject.layer = Glass;
                Show("Roof", square, new Vector3(3, 2, 0), root, 2f);

                var model = Model(root, underGlass, underBoth);
                var light = Capture(root, model, underGlass, underBoth);
                AssertLit(1f, light.Light(model.meshes[0], VertexLightParts.Direct), "Under the glass alone");
                AssertLit(0f, light.Light(model.meshes[1], VertexLightParts.Direct), "Under the roof over the glass");
            }
            finally { TriangleRays.UseNative = wasNative; }
        }

        // Every variant of an export reads copies of the meshes: the scene and what was worked out for them stay.
        [Test]
        public void AnotherReadingOfTheModelKeepsTheLightOfTheMeshesThatStandAsTheyStood()
        {
            Sun();
            var square = Square();
            var root = new GameObject("Model").transform;
            owned.Add(root.gameObject);
            var free = Show("Free", square, Vector3.zero, root);
            var moved = Show("Moved", square, new Vector3(4, 0, 0), root);
            Show("Roof", square, new Vector3(2, 1, 0), root, 2f);
            var first = Model(root, free, moved);
            var light = Capture(root, first, free, moved);
            var before = first.meshes.Select(mesh => light.Light(mesh, VertexLightParts.Direct)).ToList();

            // The sun is out by the second variant; its reading of the second mesh stands under the roof.
            foreach (var sun in Object.FindObjectsByType<Light>(FindObjectsSortMode.None)) sun.enabled = false;
            moved.transform.localPosition = new Vector3(2, 0, 0);
            var second = Model(root, free, moved);
            var next = light.For(second);
            Assert.AreSame(before[0], next.Light(second.meshes[0], VertexLightParts.Direct), "The mesh that stands where it stood");
            AssertLit(1f, before[1], "Beside the roof");
            AssertLit(0f, next.Light(second.meshes[1], VertexLightParts.Direct), "Under the roof, lit by the scene of the first");
            Assert.IsNull(light.For(Model(root, free)), "A model of other meshes");
        }

        // What the rays test is the geometry a capture of the same renderers takes: placed, mirrored and with quads.
        [Test]
        public void TheCastersJoinedAreTheGeometryOfACapture()
        {
            var square = Square();
            var renderers = new List<Renderer>
            {
                Show("A", square, new Vector3(1, 2, 3)), Show("Mirrored", square, new Vector3(-1, 0, 0)),
                Show("Quads", Square(MeshTopology.Quads), new Vector3(0, 5, 0)),
            };
            renderers[1].transform.localScale = new Vector3(-2, 1, 3);
            renderers[2].gameObject.layer = 5;
            var toSpace = Matrix4x4.TRS(new Vector3(.5f, 0, 0), Quaternion.Euler(0, 30, 0), Vector3.one);

            var shown = new Dictionary<Mesh, RemeshShadowCaster>();
            var casters = renderers.Select(r => RemeshShadowCaster.Read(r, toSpace, shown)).ToList();
            Assert.AreEqual(2, shown.Count, "A mesh two renderers show is read once");
            var joined = RemeshShadowCaster.Join(casters);

            var captured = RemeshSource.Capture(toSpace, renderers, required: true, geometryOnly: true);
            CollectionAssert.AreEqual(captured.positions, joined.positions);
            CollectionAssert.AreEqual(captured.indices, joined.indices);
            CollectionAssert.AreEqual(captured.vertexRenderer, joined.vertexRenderer);
            CollectionAssert.AreEqual(captured.rendererLayer, joined.rendererLayer);
        }

        [Test]
        public void ALineCastsNoShadow()
        {
            var lines = new Mesh { vertices = new[] { Vector3.zero, Vector3.right } };
            lines.SetIndices(new[] { 0, 1 }, MeshTopology.Lines, 0);
            owned.Add(lines);
            Assert.IsNull(RemeshShadowCaster.Read(Show("Line", lines, Vector3.zero), Matrix4x4.identity, new Dictionary<Mesh, RemeshShadowCaster>()));
        }

        // ── The colour layers' ticks ──

        static void Set(object target, string name, object value) => target.GetType().GetField(name, Private).SetValue(target, value);
        static T Get<T>(object target, string name) => (T)target.GetType().GetField(name, Private).GetValue(target);
        static object Call(object target, string name) => target.GetType().GetMethod(name, Private).Invoke(target, null);

        // The tab with one square lit by the sun under a stack that is the light.
        VertexColorBakingTool LitByTheScene()
        {
            var renderer = Show("Painted", Square(), Vector3.zero);
            var mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
            var context = new UvToolContext();
            context.MeshEntries.Add(new MeshEntry
            {
                originalMesh = mesh, fbxMesh = mesh, meshFilter = renderer.GetComponent<MeshFilter>(), renderer = renderer, include = true,
            });
            var tool = new VertexColorBakingTool();
            Set(tool, "ctx", context);
            Set(tool, "bakeKind", VertexColorBakingTool.BakeKind.Layers);
            Set(tool, "layerStack", new VertexColorStack
            {
                baseColor = Color.black, matchLods = false,
                layers = new List<VertexColorLayer> { new VertexColorLayer { source = VertexColorSourceKind.Lighting, lightParts = VertexLightParts.Direct } },
            });
            tool.CheckLayerTargetsNow();
            return tool;
        }

        [Test]
        public void TheLightIsReadInStepsAndOnceForAModel()
        {
            Sun();
            var tool = LitByTheScene();
            try
            {
                using (var run = (IEnumerator<bool>)Call(tool, "LayerRunSteps"))
                {
                    int steps = 0;
                    while (run.MoveNext())
                    {
                        steps += Get<object>(tool, "layerLight") != null ? 1 : 0;
                        Assert.IsTrue(Get<bool>(tool, "layerDirty"), "The colours there are of the stack before: Apply and a save wait");
                    }
                    Assert.Greater(steps, 2, "The light is not read in the step that starts the run");
                }
                var model = Get<VertexPaintModel>(tool, "layerModel");
                var light = model.lighting;
                Assert.IsNotNull(light);
                AssertLit(1f, light.Light(model.meshes[0], VertexLightParts.Direct), "The sun");

                Get<System.Threading.Tasks.Task<Color[][]>>(tool, "layerTask").Wait();
                using (var again = (IEnumerator<bool>)Call(tool, "LayerRunSteps"))
                    Assert.IsFalse(again.MoveNext(), "An edit of the stack reads nothing again");
                Assert.AreSame(light, model.lighting);
                Assert.IsFalse(((VertexSceneLighting)light).HasLightmaps, "No layer fills with them");

                Get<System.Threading.Tasks.Task<Color[][]>>(tool, "layerTask").Wait();
                Get<VertexColorStack>(tool, "layerStack").layers[0].lightParts |= VertexLightParts.Lightmap;
                using (var more = (IEnumerator<bool>)Call(tool, "LayerRunSteps"))
                    while (more.MoveNext()) { /* to its end */ }
                Assert.AreSame(light, model.lighting, "The lightmaps are added to the light as it was read");
                Assert.IsTrue(((VertexSceneLighting)light).HasLightmaps);
            }
            finally { Call(tool, "ForgetLayers"); }
        }

        [Test]
        public void ReadLightsAgainDropsTheReadInFlight()
        {
            Sun();
            var tool = LitByTheScene();
            try
            {
                using (var run = (IEnumerator<bool>)Call(tool, "LayerRunSteps"))
                {
                    while (Get<object>(tool, "layerLight") == null) Assert.IsTrue(run.MoveNext());
                    var sun = Object.FindObjectsByType<Light>(FindObjectsSortMode.None).Single();
                    sun.intensity = 0f;
                    Call(tool, "ReadLightsAgain");
                    while (run.MoveNext()) { /* to its end */ }
                }
                var model = Get<VertexPaintModel>(tool, "layerModel");
                AssertLit(0f, model.lighting.Light(model.meshes[0], VertexLightParts.Direct), "The sun as it is after the button");
            }
            finally { Call(tool, "ForgetLayers"); }
        }
    }
}
