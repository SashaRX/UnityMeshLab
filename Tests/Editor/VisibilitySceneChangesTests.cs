using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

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
            };
            return (crate, renderer, read);
        }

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
