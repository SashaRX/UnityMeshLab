using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // The open ground's density over the placement by the air's structure, and the rules the settings' pictures are drawn by.
    public sealed class ProbeDensityTests
    {
        [Test]
        public void BalancedLeavesTheStructuresOwnSpacingAndTheTabsDefaultsAreIt()
        {
            var own = new ProbeStructurePlacementSettings();
            var balanced = own.Spaced(ProbeDensity.Presets[ProbeDensity.Balanced].Scale);
            foreach (var field in typeof(ProbeStructurePlacementSettings).GetFields(BindingFlags.Public | BindingFlags.Instance))
                Assert.AreEqual(field.GetValue(own), field.GetValue(balanced), field.Name);
            var stateType = typeof(LightProbesTool).GetNestedType("State", BindingFlags.NonPublic);
            object state = System.Activator.CreateInstance(stateType, true);
            float Read(string name) => (float)stateType.GetField(name).GetValue(state);
            Assert.AreEqual(ProbeDensity.Balanced, ProbeDensity.IndexOf(Read("outdoorTarget"), Read("outdoorRoundSpacing"), Read("outdoorSunGapSpacing")));
        }

        [Test]
        public void TheTabHandsItsDensityToTheStructure()
        {
            var stateType = typeof(LightProbesTool).GetNestedType("State", BindingFlags.NonPublic);
            object state = System.Activator.CreateInstance(stateType, true);
            var dense = ProbeDensity.Presets[2];
            stateType.GetField("outdoorTarget").SetValue(state, dense.Target);
            stateType.GetField("outdoorRoundSpacing").SetValue(state, dense.Rounds);
            stateType.GetField("outdoorSunGapSpacing").SetValue(state, dense.Crossings);
            var settings = (ProbeOutdoorSettings)stateType.GetMethod("OutdoorSettings").Invoke(state, null);
            var own = new ProbeStructurePlacementSettings();
            Assert.AreEqual(own.FillSpacing * dense.Scale, settings.Structure.FillSpacing, 1e-4f);
            Assert.AreEqual(own.EdgeSpacing * dense.Scale, settings.Structure.EdgeSpacing, 1e-4f);
            Assert.AreEqual(own.MergeDistance, settings.Structure.MergeDistance, "two probes this close are still one");
        }

        // The density stands above Fine-tuning: another one marks nothing in the fold as changed, and the fold's Defaults leave it.
        // The older way of placing the probes is in the fold with its own numbers, and goes back whole.
        [Test]
        public void TheDensityIsNotAPartOfFineTuning()
        {
            var stateType = typeof(LightProbesTool).GetNestedType("State", BindingFlags.NonPublic);
            object state = System.Activator.CreateInstance(stateType, true);
            void Set(string name, object value) => stateType.GetField(name).SetValue(state, value);
            object Read(string name) => stateType.GetField(name).GetValue(state);
            bool IsDefault() => (bool)stateType.GetMethod("TuningIsDefault").Invoke(state, null);
            var dense = ProbeDensity.Presets[2];
            Set("outdoorTarget", dense.Target);
            Set("outdoorRoundSpacing", dense.Rounds);
            Set("outdoorSunGapSpacing", dense.Crossings);
            Assert.IsTrue(IsDefault());

            Set("outdoorStructure", false);
            Set("outdoorBudget", 500);
            Assert.IsFalse(IsDefault());
            stateType.GetMethod("ResetTuning").Invoke(state, null);
            Assert.IsTrue(IsDefault());
            Assert.AreEqual(true, Read("outdoorStructure"));
            Assert.AreEqual(0, Read("outdoorBudget"));
            Assert.AreEqual(dense.Target, Read("outdoorTarget"), "Dense stays Dense");
            Assert.AreEqual(dense.Rounds, Read("outdoorRoundSpacing"));

            Set("outdoorTarget", 5f);
            stateType.GetMethod("ResetTuning").Invoke(state, null);
            Assert.AreEqual(ProbeDensity.Presets[ProbeDensity.Balanced].Target, Read("outdoorTarget"), "a number of no density was set by hand in the fold");
        }

        [Test]
        public void NumbersSetByHandForTheRoundsMeanBalancedToTheStructure()
        {
            Assert.AreEqual(-1, ProbeDensity.IndexOf(5f, 1f, .5f));
            Assert.AreSame(ProbeDensity.Presets[ProbeDensity.Balanced], ProbeDensity.Of(5f, 1f, .5f));
            for (int i = 0; i < ProbeDensity.Presets.Length; i++)
                Assert.AreEqual(i, ProbeDensity.Nearest(ProbeDensity.Presets[i].Scale));
        }

        // The real placement over a tower's shadow on open ground: each step of the density puts more probes.
        [Test]
        public void ADenserPresetPutsMoreProbes()
        {
            var settings = new ProbeOutdoorSettings { SunDirection = new Vector3(1f, 1f, 0f).normalized, SunAngle = 4f, StructurePlacement = true };
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int ground = scene.Source("", true, "Ground", 48f, .1f);
            scene.Quad(new Vector3(-4f, 0f, -4f), new Vector3(-4f, 0f, 44f), new Vector3(44f, 0f, 44f), new Vector3(44f, 0f, -4f), ground);
            scene.Box(new Vector3(18f, 0f, 18f), new Vector3(22f, 10f, 22f), ground);
            var region = new ProbeBox(new Vector3(0f, -1f, 0f), new Vector3(40f, 10f, 40f));
            var surface = ProbeOutdoorSurface.Build(scene.Build(), region, null, null, settings, CancellationToken.None);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None);
            var air = ProbeAirField.Build(surface, geometry, null, settings, null, CancellationToken.None);
            var counts = ProbeDensity.Presets.Select(preset => ProbeStructurePlacement.Place(air, geometry, settings,
                    new ProbeStructurePlacementSettings().Spaced(preset.Scale), CancellationToken.None)
                .Candidates.Count(candidate => candidate.status == ProbeCandidateStatus.Accepted)).ToArray();
            TestContext.WriteLine("Sparse, Balanced, Dense, Maximum: " + string.Join(", ", counts));
            for (int i = 1; i < counts.Length; i++)
                Assert.Greater(counts[i], counts[i - 1], string.Join(", ", counts));
        }

        [Test]
        public void ThePicturesFillLeavesNoPlaceFurtherThanItsSpacing()
        {
            var size = new Vector2(14f, 7f);
            var standing = new[] { new Vector2(.35f, .35f) };
            var closed = new Rect(4f, 2f, 3f, 2f);
            var fill = ProbePicture.Fill(size, .5f, 3f, standing, closed);
            Assert.IsNotEmpty(fill);
            Assert.IsFalse(fill.Any(at => closed.Contains(at)));
            var all = new List<Vector2>(fill.Concat(standing));
            for (float x = .25f; x < size.x; x += .5f)
                for (float y = .25f; y < size.y; y += .5f)
                    if (!closed.Contains(new Vector2(x, y)))
                        Assert.IsTrue(all.Any(probe => Vector2.Distance(probe, new Vector2(x, y)) <= 3.0001f), $"{x}, {y}");
            Assert.Greater(ProbePicture.Fill(size, .5f, 1f, standing, closed).Count, fill.Count);
            Assert.IsEmpty(ProbePicture.Fill(size, .5f, 0f, standing, closed), "0: no fill");
        }

        [Test]
        public void ARangeSnapsToItsStepInsideItsBounds()
        {
            var range = new UiRange(.025f, .2f, .005f);
            Assert.AreEqual(.05f, range.Snap(.0512f), 1e-6f);
            Assert.AreEqual(.025f, range.Snap(-1f), 1e-6f);
            Assert.AreEqual(.2f, range.Snap(3f), 1e-6f);
        }

        // A kept voxel size of zero or less would draw voxels without end and hold the editor, and no grid can be made of it.
        [TestCase(0f, .025f)]
        [TestCase(-1f, .025f)]
        [TestCase(.0001f, .025f)]
        [TestCase(.05f, .05f)]
        [TestCase(5f, .2f)]
        public void ThePicturesVoxelStaysInsideTheSlidersBounds(float kept, float drawn)
        {
            Assert.AreEqual(drawn, LightProbesTool.VoxelSize(kept), 1e-6f);
            var stateType = typeof(LightProbesTool).GetNestedType("State", BindingFlags.NonPublic);
            object state = System.Activator.CreateInstance(stateType, true);
            stateType.GetField("cellSize").SetValue(state, kept);
            var settings = (ProbeRunSettings)stateType.GetMethod("RunSettings").Invoke(state, null);
            Assert.AreEqual(drawn, settings.Space.CellSize, 1e-6f, "the calculation takes the size the picture shows");
        }

        [Test]
        public void ThePictureStandsBesideItsSettingsOnlyWhereBothFit()
        {
            Assert.IsFalse(UiDiagram.Beside(UiTheme.SettingsWidth));
            Assert.IsTrue(UiDiagram.Beside(UiTheme.SettingsWidth * 2f + 100f));
        }
    }
}
