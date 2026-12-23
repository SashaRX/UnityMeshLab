using System.Collections.Generic;
using NUnit.Framework;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
{
    // Which edits put a visibility result out of date: those of what a run reads, named in words, and none of the rest.
    public sealed class VisibilitySceneChangesTests
    {
        readonly List<Object> made = new List<Object>();

        [TearDown]
        public void DestroyWhatWasMade()
        {
            foreach (var o in made)
                if (o != null) Object.DestroyImmediate(o);
            made.Clear();
        }

        T Own<T>(T o) where T : Object
        {
            made.Add(o);
            return o;
        }

        // A crate as a run read it: shown, with its hash of what bears on the view.
        (GameObject crate, MeshRenderer renderer, VisibilitySceneChanges.Read read) Crate()
        {
            var crate = Own(new GameObject("Crate_03", typeof(MeshFilter), typeof(MeshRenderer)));
            var mesh = Own(new Mesh());
            mesh.vertices = new[] { Vector3.zero, Vector3.up, Vector3.right };
            mesh.triangles = new[] { 0, 1, 2 };
            crate.GetComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = crate.GetComponent<MeshRenderer>();
            var read = new VisibilitySceneChanges.Read
            {
                renderers = new Dictionary<int, int> { [renderer.GetInstanceID()] = VisibilityScene.ViewSignature(renderer).GetHashCode() },
                materials = new Dictionary<int, string>(), settings = new VisibilitySettings(), toggled = new Dictionary<int, string>(),
                objects = Found(new VisibilitySettings(), crate),
            };
            return (crate, renderer, read);
        }

        // The objects as a run with these settings finds them.
        static VisibilityReadObjects Found(VisibilitySettings settings, params GameObject[] objects)
        {
            var found = new VisibilityReadObjects(settings);
            var doors = new VisibilityDoors(settings);
            foreach (var go in objects) found.Note(go, doors);
            return found;
        }

        // What a run read that found these objects, none with a mesh it shows.
        static VisibilitySceneChanges.Read ReadOf(VisibilitySettings settings, params GameObject[] objects) => new VisibilitySceneChanges.Read
        {
            renderers = new Dictionary<int, int>(), materials = new Dictionary<int, string>(), settings = settings,
            toggled = new Dictionary<int, string>(), objects = Found(settings, objects),
        };

        [Test]
        public void ALightAnEmptyObjectAndAnotherNameAreNoChange()
        {
            var (crate, _, read) = Crate();
            var lamp = Own(new GameObject("Lamp", typeof(Light)));
            Assert.IsNull(VisibilitySceneChanges.Changed(lamp.GetComponent<Light>(), read));
            Assert.IsNull(VisibilitySceneChanges.Changed(lamp.transform, read), "A light moved");
            Assert.IsNull(VisibilitySceneChanges.Changed(lamp, read));
            crate.name = "Crate_04";
            Assert.IsNull(VisibilitySceneChanges.Changed(crate, read), "Shown as before: only its name can have changed.");
        }

        [Test]
        public void WhatARunReadsIsNamedWhenItChanges()
        {
            var (crate, renderer, read) = Crate();
            Assert.AreEqual("'Crate_03' moved", VisibilitySceneChanges.Changed(crate.transform, read));
            StringAssert.Contains("mesh", VisibilitySceneChanges.Changed(crate.GetComponent<MeshFilter>(), read));

            crate.SetActive(false);
            StringAssert.Contains("'Crate_03'", VisibilitySceneChanges.Changed(crate, read));
            crate.SetActive(true);

            renderer.enabled = false;
            StringAssert.Contains("'Crate_03'", VisibilitySceneChanges.Changed(renderer, read));
            renderer.enabled = true;
            renderer.sharedMaterial = Own(new Material(Shader.Find("Hidden/Internal-Colored")));
            StringAssert.Contains("'Crate_03'", VisibilitySceneChanges.Changed(renderer, read));

            var wall = Own(new GameObject("Wall", typeof(BoxCollider)));
            StringAssert.Contains("'Wall'", VisibilitySceneChanges.Changed(wall.GetComponent<BoxCollider>(), read));
        }

        [Test]
        public void AShadowModeIsNoChangeAndTheTabsOwnSwitchIsNone()
        {
            var (_, renderer, read) = Crate();
            renderer.shadowCastingMode = ShadowCastingMode.TwoSided;
            Assert.IsNull(VisibilitySceneChanges.Changed(renderer, read));

            read.toggled[renderer.GetInstanceID()] = VisibilityScene.ViewSignature(renderer);
            renderer.enabled = false;
            Assert.IsNull(VisibilitySceneChanges.Changed(renderer, read));
            renderer.enabled = true;
            renderer.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            Assert.IsNull(VisibilitySceneChanges.Changed(renderer, read), "Its shadow kept, as the tab does it");
        }

        // Light probes the tab writes to a group mark the group's scene as changed: a run reads no probes. Beside another tool's
        // group the mark may be a wall's.
        [Test]
        public void ASceneMarkedByAWrittenProbeGroupIsNoChange()
        {
            var (crate, _, read) = Crate();
            var group = Own(new GameObject("Probes", typeof(LightProbeGroup))).GetComponent<LightProbeGroup>();
            StringAssert.Contains("changed as a whole", FirstOf(crate.scene, null, read), "Marked with nothing told of what changed");
            StringAssert.Contains("changed as a whole", FirstOf(crate.scene, group, read), "Another tool's group");
            ProbeSceneChanges.Remember(group);
            Assert.IsNull(FirstOf(crate.scene, group, read));
        }

        // The scene marked as changed, with the change of a component beside it when one is given, as the editor publishes them.
        static string FirstOf(Scene scene, Component changed, VisibilitySceneChanges.Read read)
        {
            var builder = new ObjectChangeEventStream.Builder(Allocator.Temp);
            try
            {
                var mark = new ChangeSceneEventArgs(scene);
                builder.PushChangeSceneEvent(ref mark);
                if (changed != null)
                {
                    var properties = new ChangeGameObjectOrComponentPropertiesEventArgs(changed.GetInstanceID(), scene);
                    builder.PushChangeGameObjectOrComponentPropertiesEvent(ref properties);
                }
                var stream = builder.ToStream(Allocator.Temp);
                try { return VisibilitySceneChanges.First(ref stream, read); }
                finally { stream.Dispose(); }
            }
            finally { builder.Dispose(); }
        }

        [Test]
        public void WhatWasReadNotKnownEveryRendererCounts()
        {
            var (crate, renderer, _) = Crate();
            var unknown = default(VisibilitySceneChanges.Read);
            Assert.IsNotNull(VisibilitySceneChanges.Changed(renderer, unknown));
            Assert.IsNotNull(VisibilitySceneChanges.Changed(crate, unknown));
            var lamp = Own(new GameObject("Lamp", typeof(Light)));
            Assert.IsNull(VisibilitySceneChanges.Changed(lamp.GetComponent<Light>(), unknown));
        }

        [Test]
        public void AnInvisibleWallTurnedOffOrPutOnAnotherLayerCounts()
        {
            // The usual way to make one: a cube with its Mesh Renderer off and its collider on.
            var wall = Own(GameObject.CreatePrimitive(PrimitiveType.Cube));
            wall.name = "Invisible wall";
            wall.GetComponent<MeshRenderer>().enabled = false;
            var walls = Own(new GameObject("Walls"));
            wall.transform.SetParent(walls.transform);
            var read = ReadOf(new VisibilitySettings(), walls, wall);

            wall.name = "Invisible wall 2";
            Assert.IsNull(VisibilitySceneChanges.Changed(wall, read), "Another name alone.");
            wall.layer = 4;
            StringAssert.Contains("layer", VisibilitySceneChanges.Changed(wall, read));
            wall.layer = 0;
            Assert.IsNull(VisibilitySceneChanges.Changed(wall, read));

            wall.SetActive(false);
            StringAssert.Contains("turned off", VisibilitySceneChanges.Changed(wall, read));
            wall.SetActive(true);
            walls.SetActive(false);
            StringAssert.Contains("'Walls' was turned off", VisibilitySceneChanges.Changed(walls, read), "With what is under it.");
        }

        [Test]
        public void AnObjectWithNothingARunReadsMayBeTurnedOffAndPutOnAnotherLayer()
        {
            var lamp = Own(new GameObject("Lamp", typeof(Light)));
            var read = ReadOf(new VisibilitySettings(), lamp);
            lamp.layer = 4;
            Assert.IsNull(VisibilitySceneChanges.Changed(lamp, read));
            lamp.SetActive(false);
            Assert.IsNull(VisibilitySceneChanges.Changed(lamp, read));
            Assert.IsNull(VisibilitySceneChanges.Deleted(lamp.GetInstanceID(), read));
        }

        [Test]
        public void AnObjectThatWasOffCountsOnceItIsTurnedOnWithSomethingToSee()
        {
            var (crate, _, _) = Crate();
            crate.SetActive(false);
            var read = ReadOf(new VisibilitySettings(), crate);
            crate.name = "Crate_04";
            Assert.IsNull(VisibilitySceneChanges.Changed(crate, read), "Off then and now.");
            Assert.IsNull(VisibilitySceneChanges.Deleted(crate.GetInstanceID(), read), "A run found nothing of it.");
            crate.SetActive(true);
            StringAssert.Contains("turned on", VisibilitySceneChanges.Changed(crate, read));
        }

        [Test]
        public void AColliderTakenAwayCountsThoughNothingOfItIsLeft()
        {
            var wall = Own(new GameObject("Invisible wall", typeof(BoxCollider)));
            var lamp = Own(new GameObject("Lamp", typeof(Light)));
            var read = ReadOf(new VisibilitySettings(), wall, lamp);

            wall.AddComponent<AudioSource>();
            Assert.IsNull(VisibilitySceneChanges.StructureChanged(wall.GetInstanceID(), read), "A component no run reads.");
            Object.DestroyImmediate(wall.GetComponent<BoxCollider>());
            StringAssert.Contains("'Invisible wall'", VisibilitySceneChanges.StructureChanged(wall.GetInstanceID(), read));

            Object.DestroyImmediate(lamp.GetComponent<Light>());
            Assert.IsNull(VisibilitySceneChanges.StructureChanged(lamp.GetInstanceID(), read), "It held only a light.");
            Assert.IsNotNull(VisibilitySceneChanges.StructureChanged(lamp.GetInstanceID(), default), "What was read is not known: it may have been a wall.");
        }

        [Test]
        public void ANameThatMakesADoorOrTakesOneAwayCounts()
        {
            var (panel, _, read) = Crate();
            panel.name = "Door_3";
            StringAssert.Contains("open door now", VisibilitySceneChanges.Changed(panel, read));
            panel.name = "Panel_3";
            Assert.IsNull(VisibilitySceneChanges.Changed(panel, read));

            // By the object it stands under, too.
            var frame = Own(new GameObject("Frame"));
            panel.transform.SetParent(frame.transform);
            read.objects = Found(read.settings, frame, panel);
            frame.name = "Doors";
            StringAssert.Contains("'Doors' counts as an open door now", VisibilitySceneChanges.Changed(frame, read));
            read.objects = Found(read.settings, frame, panel);
            Assert.IsNull(VisibilitySceneChanges.Changed(frame, read));
            frame.name = "Frame";
            StringAssert.Contains("no longer", VisibilitySceneChanges.Changed(frame, read));

            // A run that takes no door as open reads no names.
            read.settings = new VisibilitySettings { doorsOpen = false };
            read.objects = Found(read.settings, frame, panel);
            panel.name = "Door_3";
            Assert.IsNull(VisibilitySceneChanges.Changed(panel, read));
        }

        [Test]
        public void AStaticFlagCountsOnlyWhenOnlyStaticObjectsAreJudged()
        {
            var (crate, _, read) = Crate();
            crate.isStatic = true;
            Assert.IsNull(VisibilitySceneChanges.Changed(crate, read));
            crate.isStatic = false;
            read.settings = new VisibilitySettings { staticOnly = true };
            read.objects = Found(read.settings, crate);
            Assert.IsNull(VisibilitySceneChanges.Changed(crate, read));
            crate.isStatic = true;
            StringAssert.Contains("static", VisibilitySceneChanges.Changed(crate, read));
        }

        [Test]
        public void ADeletedObjectCountsByWhatItHeldThenAndMayHaveGotSince()
        {
            var wall = Own(new GameObject("Wall", typeof(BoxCollider)));
            var walls = Own(new GameObject("Walls"));
            wall.transform.SetParent(walls.transform);
            var empty = Own(new GameObject("Empty"));
            var read = ReadOf(new VisibilitySettings(), walls, wall, empty);

            Assert.IsNotNull(VisibilitySceneChanges.Deleted(wall.GetInstanceID(), read));
            Assert.IsNotNull(VisibilitySceneChanges.Deleted(walls.GetInstanceID(), read), "With what was under it.");
            Assert.IsNull(VisibilitySceneChanges.Deleted(empty.GetInstanceID(), read));
            read.changedSince = true;
            Assert.IsNotNull(VisibilitySceneChanges.Deleted(empty.GetInstanceID(), read), "The scenes changed since, and something may stand under it now.");
            Assert.IsNotNull(VisibilitySceneChanges.Deleted(empty.GetInstanceID(), default), "What was read is not known.");
        }

        [Test]
        public void AnImportCountsWhenItMayBringOtherGeometry()
        {
            string[] none = new string[0];
            System.Type Kind(string path) => path.Contains("Terrain") ? typeof(TerrainData) : path.Contains("Mesh") ? typeof(Mesh) : typeof(ScriptableObject);
            string Imported(params string[] paths) => VisibilitySceneChanges.Imported(paths, none, Kind);

            string wall = Imported("Assets/Textures/Wall.png", "Assets/Scripts/A.cs", "Assets/Models/Wall.fbx");
            StringAssert.StartsWith("'Wall.fbx' was imported", wall);
            StringAssert.StartsWith("A file changed since this result: 'Wall.fbx' was imported (whether this level uses it was not checked)",
                VisibilityTool.ChangeWords(wall), "Not said of the scene: whether it uses the file is not known");
            Assert.AreEqual("The scene changed since this result: the mesh 'Wall' changed.", VisibilityTool.ChangeWords("the mesh 'Wall' changed"));
            Assert.IsNotNull(Imported("Assets/Props/Crate.prefab"));
            Assert.IsNotNull(Imported("Assets/Terrain_1.asset"));
            Assert.IsNotNull(Imported("Assets/Mesh_1.asset"));
            Assert.IsNull(Imported("Assets/Textures/Wall.png", "Assets/Scripts/A.cs", "Assets/Settings.asset", "Assets/Levels/A.unity", "Assets/Wall.mat"));

            StringAssert.StartsWith("'Wall.fbx' was deleted", VisibilitySceneChanges.Imported(none, new[] { "Assets/Models/Wall.fbx" }, Kind));
            Assert.IsNull(VisibilitySceneChanges.Imported(none, new[] { "Assets/Levels/A/LightingData.asset", "Assets/Textures/Wall.png" }, Kind));
        }

        [Test]
        public void AMaterialCountsWhenItBlocksTheViewOtherwise()
        {
            var material = Own(new Material(Shader.Find("Hidden/Internal-Colored")) { name = "Bricks", renderQueue = (int)RenderQueue.Geometry });
            var read = new VisibilitySceneChanges.Read
            {
                materials = new Dictionary<int, string> { [material.GetInstanceID()] = VisibilityScene.SurfaceSignature(material) },
            };
            material.SetColor("_Color", Color.red);
            Assert.IsNull(VisibilitySceneChanges.AssetChanged(material, read), "Another colour hides as much as before.");
            Assert.IsNull(VisibilitySceneChanges.AssetChanged(Own(new Material(material)), read), "One the run did not read.");

            material.renderQueue = (int)RenderQueue.Transparent;
            StringAssert.Contains("'Bricks'", VisibilitySceneChanges.AssetChanged(material, read));
        }
    }

    // Which of a renderer's faces are seen, as its material says.
    public sealed class VisibilityBothSidesTests
    {
        [Test]
        public void ACullModeOfTheMaterialSaysWhetherItsBackIsSeen()
        {
            // Unity's own shader with a cull property (_Cull: 0 off, 1 front, 2 back).
            var material = new Material(Shader.Find("Hidden/Internal-Colored"));
            try
            {
                Assume.That(material.HasProperty("_Cull"), "Unity's shader has its cull mode as a property");
                material.SetFloat("_Cull", (float)CullMode.Back);
                Assert.IsFalse(VisibilityScene.BothSides(material));
                material.SetFloat("_Cull", (float)CullMode.Off);
                Assert.IsTrue(VisibilityScene.BothSides(material));
            }
            finally
            {
                Object.DestroyImmediate(material);
            }
            Assert.IsFalse(VisibilityScene.BothSides(null));
        }
    }

    // How the tab takes a renderer out of the picture and puts it back.
    public sealed class VisibilityRendererSwitchTests
    {
        MeshRenderer renderer;

        [SetUp]
        public void Create() => renderer = new GameObject("Switch fixture").AddComponent<MeshRenderer>();

        [TearDown]
        public void Destroy() => Object.DestroyImmediate(renderer.gameObject);

        [Test]
        public void OffIsOffAndOnAgainAsItWas()
        {
            renderer.shadowCastingMode = ShadowCastingMode.TwoSided;
            VisibilityRendererSwitch.Hide(renderer, false);
            Assert.IsFalse(renderer.enabled);
            Assert.IsFalse(VisibilityRendererSwitch.Shows(renderer));
            VisibilityRendererSwitch.Show(renderer, ShadowCastingMode.ShadowsOnly);
            Assert.IsTrue(VisibilityRendererSwitch.Shows(renderer));
            Assert.AreEqual(ShadowCastingMode.TwoSided, renderer.shadowCastingMode, "Turned off whole, its shadow mode was never touched.");
        }

        [Test]
        public void ItsShadowKeptItIsNotShownButGoesOnCasting()
        {
            VisibilityRendererSwitch.Hide(renderer, true);
            Assert.IsTrue(renderer.enabled);
            Assert.AreEqual(ShadowCastingMode.ShadowsOnly, renderer.shadowCastingMode);
            Assert.IsFalse(VisibilityRendererSwitch.Shows(renderer));
            VisibilityRendererSwitch.Show(renderer, ShadowCastingMode.ShadowsOnly);
            Assert.AreEqual(ShadowCastingMode.On, renderer.shadowCastingMode, "Its former mode is not known: the usual one.");
        }

        [Test]
        public void OneWithoutAShadowIsTurnedOffWhole()
        {
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            VisibilityRendererSwitch.Hide(renderer, true);
            Assert.IsFalse(renderer.enabled);
        }
    }
}
