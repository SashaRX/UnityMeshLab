// The Foliage Normals tab as its user meets it: which materials are taken as leaves, a result kept
// through a change of settings, what is said of a save, and a failure in the names of the fields.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;
using Regex = System.Text.RegularExpressions.Regex;
using Stage = SashaRX.MeshLab.FoliageNormalsPipeline.Stage;

namespace SashaRX.MeshLab.Tests
{
    public class FoliageNormalsTabTests
    {
        // ── Which materials are leaves ──

        [TestCase("M_Oak_Leaves", false, true)]
        [TestCase("OakLeaf_01", false, true)]
        [TestCase("pine_needles", true, true)]
        [TestCase("M_Oak_Bark", false, false)]
        [TestCase("Trunk", true, false)]
        [TestCase("M_Oak_Branch", true, true)]
        [TestCase("M_Oak_Branch", false, false)]
        [TestCase("Bark_and_Leaves", true, true)]
        [TestCase("Bark_and_Leaves", false, false)]
        [TestCase("Material #25", false, false)]
        [TestCase(null, true, true)]
        public void ANameDecidesAndElseTheCutout(string name, bool cutout, bool leaves) =>
            Assert.AreEqual(leaves, FoliageLeafMaterials.Likely(name, cutout));

        [Test]
        public void TheOnlyMaterialOfAPlantIsItsLeaves()
        {
            var material = new Material(Shader.Find("Standard")) { name = "Bush" };
            try
            {
                CollectionAssert.AreEqual(new[] { material }, FoliageLeafMaterials.Guess(new[] { material }));
                Assert.IsEmpty(FoliageLeafMaterials.Guess(new[] { material, material }), "Of several, one that says nothing is not guessed.");
            }
            finally { Object.DestroyImmediate(material); }
        }

        [Test]
        public void TheGuessIsOfferedAgainAfterAWrongTick()
        {
            var materials = Array.ConvertAll(new[] { "Oak_Leaves", "Oak_Bark", "Oak_Twig" }, name => new Material(Shader.Find("Standard")) { name = name });
            Material leaves = materials[0], bark = materials[1];
            try
            {
                var likely = FoliageLeafMaterials.Guess(materials);
                CollectionAssert.AreEqual(new[] { leaves }, likely);
                Assert.IsTrue(FoliageNormalsTool.OffersLikelyLeaves(materials, likely, materials), "all are ticked");
                Assert.IsTrue(FoliageNormalsTool.OffersLikelyLeaves(materials, likely, new[] { bark }), "the wrong one was unticked");
                Assert.IsTrue(FoliageNormalsTool.OffersLikelyLeaves(materials, likely, new Material[0]));
                Assert.IsFalse(FoliageNormalsTool.OffersLikelyLeaves(materials, likely, new[] { leaves }), "the guess is ticked");
                Assert.IsFalse(FoliageNormalsTool.OffersLikelyLeaves(materials, new Material[0], materials), "nothing looks like leaves");
                Assert.IsFalse(FoliageNormalsTool.OffersLikelyLeaves(materials, materials, new[] { bark }), "a guess that takes everything is none");
            }
            finally { foreach (var material in materials) Object.DestroyImmediate(material); }
        }

        [Test]
        public void ADeletedMaterialLeavesTheListsAndTheTicks()
        {
            using var leaf = new FoliageNormalTransferTests.Fixture();
            using var fixture = new FoliageNormalsPreviewTests.ToolFixture();
            var tool = fixture.tool;
            var leaves = new Material(Shader.Find("Standard")) { name = "Oak_Leaves" };
            var bark = new Material(Shader.Find("Standard")) { name = "Oak_Bark" };
            try
            {
                leaf.renderer.sharedMaterials = new[] { bark, leaves };
                tool.settings.selection = FoliageFaceSelection.SelectedMaterials;
                tool.SetRoot(leaf.root);
                CollectionAssert.AreEqual(new[] { leaves }, tool.settings.materials);
                Object.DestroyImmediate(leaves);
                tool.OnRefresh();
                Assert.IsEmpty(tool.settings.materials);
                Assert.AreEqual("Tick at least one leaf material.", tool.NothingTicked);
            }
            finally { if (leaves) Object.DestroyImmediate(leaves); Object.DestroyImmediate(bark); }
        }

        [Test]
        public void ANewPlantHasItsLikelyLeavesTickedAndNoneTickedIsSaid()
        {
            using var leaf = new FoliageNormalTransferTests.Fixture();
            using var fixture = new FoliageNormalsPreviewTests.ToolFixture();
            var tool = fixture.tool;
            var leaves = new Material(Shader.Find("Standard")) { name = "Oak_Leaves" };
            var bark = new Material(Shader.Find("Standard")) { name = "Oak_Bark" };
            try
            {
                leaf.renderer.sharedMaterials = new[] { bark, leaves };
                foreach (var before in new[] { FoliageFaceSelection.AllTriangleSubmeshes, FoliageFaceSelection.SelectedMaterials })
                {
                    tool.settings.selection = before;
                    tool.SetRoot(leaf.root);
                    Assert.AreEqual(FoliageFaceSelection.SelectedMaterials, tool.settings.selection, $"whatever the plant before it had: {before}");
                    CollectionAssert.AreEqual(new[] { leaves }, tool.settings.materials);
                    Assert.IsNull(tool.NothingTicked);
                }
                tool.settings.materials = new Material[0];
                Assert.AreEqual("Tick at least one leaf material.", tool.NothingTicked);
                tool.settings.selection = FoliageFaceSelection.SelectedSubmeshIndices;
                tool.settings.submeshes = new[] { 7 };
                Assert.AreEqual("Tick at least one leaf submesh.", tool.NothingTicked, "A submesh this plant does not have is no choice.");
                tool.settings.submeshes = new[] { 1 };
                Assert.IsNull(tool.NothingTicked);
                tool.settings.filterRenderers = true;
                Assert.AreEqual("Tick at least one object under Read the Leaves.", tool.NothingTicked);
            }
            finally { Object.DestroyImmediate(leaves); Object.DestroyImmediate(bark); }
        }

        [Test]
        public void APlantWithNothingToTellItsLeavesByIsTakenWholeAndSubmeshesStayTheUsers()
        {
            using var leaf = new FoliageNormalTransferTests.Fixture();
            using var fixture = new FoliageNormalsPreviewTests.ToolFixture();
            var tool = fixture.tool;
            var first = new Material(Shader.Find("Standard")) { name = "Oak_A" };
            var second = new Material(Shader.Find("Standard")) { name = "Oak_B" };
            try
            {
                leaf.renderer.sharedMaterials = new[] { first, second };
                tool.settings.selection = FoliageFaceSelection.SelectedMaterials;
                tool.SetRoot(leaf.root);
                Assert.AreEqual(FoliageFaceSelection.AllTriangleSubmeshes, tool.settings.selection);
                Assert.IsNull(tool.NothingTicked);
                tool.settings.selection = FoliageFaceSelection.SelectedSubmeshIndices;
                tool.SetRoot(leaf.root);
                Assert.AreEqual(FoliageFaceSelection.SelectedSubmeshIndices, tool.settings.selection);
            }
            finally { Object.DestroyImmediate(first); Object.DestroyImmediate(second); }
        }

        // ── A result and the settings ──

        [UnityTest]
        public IEnumerator AChangedSettingKeepsTheResultMarkedAndOutOfTheScene()
        {
            using var leaf = new FoliageNormalTransferTests.Fixture();
            using var fixture = new FoliageNormalsPreviewTests.ToolFixture();
            var tool = fixture.tool;
            tool.SetRoot(leaf.root);
            Assert.IsNull(tool.Unsaved);
            var task = tool.Run(Stage.Transfer);
            yield return FoliageNormalsToolTests.Await(task);
            Assert.IsTrue(tool.CanApplyPreview, tool.pipeline.Status);
            Assert.AreEqual("the new leaf normals", tool.Unsaved);
            Assert.IsFalse(string.Join("\n", tool.Numbers()).ToLowerInvariant().Contains("proxy"), "The numbers speak of the shape.");

            float blend = tool.settings.transferBlend;
            tool.settings.transferBlend = .25f;
            tool.SettingsChanged();
            Assert.AreEqual(Stage.Transfer, tool.StaleStage);
            Assert.IsTrue(tool.pipeline.Has(Stage.Transfer), "The result stays to look at.");
            Assert.IsFalse(tool.CanApplyPreview);
            Assert.IsFalse(tool.CanExportFbx);
            Assert.AreEqual(UiState.Ok, tool.StageRow(Stage.Envelope, null).State);
            Assert.AreEqual(UiState.Stale, tool.StageRow(Stage.Transfer, null).State);
            Assert.AreEqual("the new leaf normals", tool.Unsaved);
            LogAssert.Expect(LogType.Error, new Regex("Settings changed: press Make Leaf Normals first"));
            tool.ApplyToScene();
            Assert.AreSame(leaf.mesh, leaf.root.GetComponent<MeshFilter>().sharedMesh);

            tool.settings.transferBlend = blend;
            tool.SettingsChanged();
            Assert.IsNull(tool.StaleStage);
            Assert.IsTrue(tool.CanApplyPreview, "The value set back makes the result current again.");

            tool.settings.proxySegments = 32;
            tool.SettingsChanged();
            Assert.AreEqual(UiState.Stale, tool.StageRow(Stage.Envelope, null).State);
            Assert.AreEqual(UiState.Stale, tool.StageRow(Stage.Transfer, null).State, "What was made from a stale stage is stale.");
            task = tool.Run(Stage.Transfer);
            yield return FoliageNormalsToolTests.Await(task);
            Assert.IsTrue(tool.CanApplyPreview, tool.pipeline.Status);
        }

        [UnityTest]
        public IEnumerator AStageSaysWhatItHoldsAndWarnsOfLeavesOutOfReach()
        {
            using var leaf = new FoliageNormalTransferTests.Fixture();
            using var fixture = new FoliageNormalsPreviewTests.ToolFixture();
            var tool = fixture.tool;
            tool.SetRoot(leaf.root);
            var task = tool.Run(Stage.Transfer);
            yield return FoliageNormalsToolTests.Await(task);
            Assert.IsTrue(tool.CanApplyPreview, tool.pipeline.Status);
            Assert.AreEqual("1 mesh", tool.StageRow(Stage.Capture, null).Summary);
            Assert.AreEqual($"{UiNumber.Count(tool.pipeline.Envelope.TriangleCount)} triangles", tool.StageRow(Stage.Envelope, null).Summary);
            var normals = tool.StageRow(Stage.Transfer, null);
            Assert.AreEqual($"{UiNumber.Count(tool.pipeline.TransferDiagnostics.transferred)} vertices", normals.Summary);
            Assert.AreEqual(UiState.Ok, normals.State);
            // The bar under the canvas is short: its name and the time, the counts are in the rows.
            Assert.That(tool.StatusBarText(), Does.Match(@"^Foliage Normals · \d+\.\d s$"));
            tool.pipeline.TransferDiagnostics.misses = 3;
            normals = tool.StageRow(Stage.Transfer, null);
            Assert.That(normals.Summary, Does.EndWith(", 3 too far"));
            Assert.AreEqual(UiState.Warning, normals.State);
        }

        // ── Its place in the window and in the scene ──

        [UnityTest]
        public IEnumerator TheUnsavedWorkIsOnThePlantThatWasReadWhateverTheWindowShows()
        {
            using var leaf = new FoliageNormalTransferTests.Fixture();
            using var fixture = new FoliageNormalsPreviewTests.ToolFixture();
            var tool = fixture.tool;
            // A parent with no LODGroup and no mesh of its own: no model of the window's.
            var oak = new GameObject("Oak");
            try
            {
                leaf.root.transform.SetParent(oak.transform);
                tool.SetRoot(oak);
                var task = tool.Run(Stage.Transfer);
                Assert.AreSame(oak, ((IUvToolWorkRoot)tool).WorkRoot, "from the start of the run, before the leaves are read");
                yield return FoliageNormalsToolTests.Await(task);
                Assert.AreEqual("the new leaf normals", tool.Unsaved, tool.pipeline.Status);
                Assert.AreSame(oak, ((IUvToolWorkRoot)tool).WorkRoot);
            }
            finally
            {
                leaf.root.transform.SetParent(null);
                Object.DestroyImmediate(oak);
            }
        }

        [UnityTest]
        public IEnumerator AFailureOfThePlantLeftBehindIsSaidByItsName()
        {
            using var first = new FoliageNormalTransferTests.Fixture();
            using var second = new FoliageNormalTransferTests.Fixture();
            using var fixture = new FoliageNormalsPreviewTests.ToolFixture();
            var tool = fixture.tool;
            first.root.name = "Oak";
            Selection.activeGameObject = first.root;
            tool.OnActivate(null, null);
            tool.settings.proxyRadiusScale = 3; // the shape well away from every leaf
            tool.settings.maxTransferDistance = 1e-6f;
            LogAssert.Expect(LogType.Error, new Regex("No normals transferred"));
            var task = tool.Run(Stage.Transfer);
            Selection.activeGameObject = second.root;
            tool.FollowSelection();
            Assert.AreSame(first.root, tool.root, "the run goes on for its plant");
            yield return FoliageNormalsToolTests.Await(task);
            for (int i = 0; i < 10 && tool.root != second.root; i++) yield return null;
            Assert.AreSame(second.root, tool.root);
            Assert.IsNull(tool.pipeline.Failure);
            Assert.That(tool.Outcome, Does.StartWith("'Oak': No leaf is near enough"));
            tool.SetRoot(first.root);
            Assert.IsNull(tool.Outcome, "said once, beside the plant that took the tab");
        }

        [UnityTest]
        public IEnumerator ARunAfterApplyToSceneReadsTheModelsOwnNormals()
        {
            using var leaf = new FoliageNormalTransferTests.Fixture();
            using var fixture = new FoliageNormalsPreviewTests.ToolFixture();
            var tool = fixture.tool;
            var filter = leaf.root.GetComponent<MeshFilter>();
            var own = leaf.mesh.normals;
            var applied = new List<Mesh>();
            try
            {
                tool.SetRoot(leaf.root);
                var task = tool.Run(Stage.Transfer);
                yield return FoliageNormalsToolTests.Await(task);
                tool.ApplyToScene();
                Undo.FlushUndoRecordObjects();
                applied.Add(filter.sharedMesh);
                Assert.IsFalse(leaf.mesh == filter.sharedMesh, tool.pipeline.Status);
                Assert.IsTrue(FoliageAppliedMeshes.ModelOf(filter.sharedMesh) == leaf.mesh);
                Assert.IsTrue(FoliageAppliedMeshes.ModelOf(leaf.mesh) == leaf.mesh);

                // The second part turns out to be wood: it has the leaf normals on the copy in the scene.
                tool.settings.selection = FoliageFaceSelection.SelectedSubmeshIndices;
                tool.settings.submeshes = new[] { 0 };
                tool.SettingsChanged();
                Assert.AreEqual(Stage.Capture, tool.StaleStage);
                task = tool.Run(Stage.Transfer);
                yield return FoliageNormalsToolTests.Await(task);
                Assert.IsTrue(tool.CanApplyPreview, tool.pipeline.Status);
                var target = tool.pipeline.Targets.Single();
                Assert.IsTrue(target.source == leaf.mesh, "The model's mesh, which a save writes into.");
                CollectionAssert.AreEqual(own, target.localNormals);

                tool.ApplyToScene();
                Undo.FlushUndoRecordObjects();
                applied.Add(filter.sharedMesh);
                var normals = filter.sharedMesh.normals;
                foreach (int vertex in filter.sharedMesh.GetIndices(1)) Assert.AreEqual(own[vertex], normals[vertex], "The wood has its own normals back.");
                Undo.PerformUndo();
                Assert.IsTrue(filter.sharedMesh == applied[0]);
                Assert.IsTrue(tool.pipeline.CanApply, "The copy before stands for the same mesh: the result still fits the plant.");

                applied[0].colors = new Color[applied[0].vertexCount];
                Assert.IsTrue(FoliageAppliedMeshes.ModelOf(applied[0]) == applied[0], "A copy edited since is a mesh of its own.");
                Assert.IsFalse(tool.pipeline.CanApply);
                Assert.That(FoliageFbxExport.Problem(applied[0], false), Does.Contain("put the model's own mesh back"));
            }
            finally
            {
                filter.sharedMesh = leaf.mesh;
                Undo.ClearAll();
                foreach (var mesh in applied) if (mesh) Object.DestroyImmediate(mesh);
            }
        }

        [UnityTest]
        public IEnumerator ASavePromisedNowhereIsSaidBeforeTheRunAndTheSceneIsTheLastPlace()
        {
            using var leaf = new FoliageNormalTransferTests.Fixture();
            using var fixture = new FoliageNormalsPreviewTests.ToolFixture();
            var tool = fixture.tool;
            Assert.AreEqual("Select a plant first.", tool.SaveBlockedBy);
            // The line stands over both buttons, and only one of them writes the file the scenes use.
            StringAssert.StartsWith("Overwrite FBX writes", tool.SaveNote);
            StringAssert.Contains("Export New FBX writes a new file", tool.SaveNote);
            tool.SetRoot(leaf.root);
            // The fixture's mesh is in no file: with the exporter there that is known at once.
            string before = FoliageFbxExport.Available ? "is a copy in this scene" : "No result yet: press Make Leaf Normals.";
            Assert.That(tool.SaveBlockedBy, Does.Contain(before));
            Assert.That(FoliageFbxExport.Problem(leaf.mesh, false), Does.Contain("is a copy in this scene"));
            var task = tool.Run(Stage.Transfer);
            yield return FoliageNormalsToolTests.Await(task);
            Assert.IsFalse(tool.CanExportFbx);
            Assert.AreEqual("the new leaf normals", tool.Unsaved);
            tool.ApplyToScene();
            var applied = leaf.root.GetComponent<MeshFilter>().sharedMesh;
            try
            {
                Assert.AreNotSame(leaf.mesh, applied);
                Assert.IsNull(tool.Unsaved, "No file can take the result: on the scene object it is kept.");
            }
            finally
            {
                leaf.root.GetComponent<MeshFilter>().sharedMesh = leaf.mesh;
                UnityEditor.Undo.ClearAll();
                Object.DestroyImmediate(applied);
            }
        }

        [Test]
        public void TheStagesGoBackToTheirDefaultsWithoutThePlantsChoices()
        {
            using var fixture = new FoliageNormalsPreviewTests.ToolFixture();
            var tool = fixture.tool;
            tool.ResetStages();
            tool.settings.voxelResolution = 96;
            tool.settings.normalSource = FoliageNormalSource.VoxelEnvelope;
            tool.settings.maximumProxyTriangles = 1234; // fitted by a run: no choice of the user's
            tool.SettingsChanged();
            Assert.IsTrue(tool.StagesAreDefault);
            tool.settings.sampleRadiusVariation = .9f;
            tool.SettingsChanged();
            Assert.IsFalse(tool.StagesAreDefault);
            tool.ResetStages();
            tool.SettingsChanged();
            Assert.IsTrue(tool.StagesAreDefault);
            Assert.AreEqual(96, tool.settings.voxelResolution);
            Assert.AreEqual(2000, tool.settings.maximumPrimitiveCount);
        }

        // ── A failure in the user's words ──

        static readonly (Action<FoliageNormalsSettings> set, string label)[] OutOfRange =
        {
            (s => s.maxTransferDistance = -1, "Farthest distance"),
            (s => s.transferBlend = 2, "Blend"),
            (s => { s.relaxTransferredNormals = true; s.normalRelaxStrength = 2; }, "Soften strength"),
            (s => { s.normalSource = FoliageNormalSource.Sphere; s.proxyRadiusScale = 0; }, "Size, times"),
            (s => { s.normalSource = FoliageNormalSource.Sphere; s.autoFitProxy = false; s.proxyRadius = 0; }, "Radius"),
            (s => { s.sampleByCount = false; s.sampleSpacing = 0; }, "Spacing"),
            (s => s.radiusMultiplier = 0, "Sphere size"),
            (s => s.sampleRadiusVariation = 2, "Size variation"),
            (s => { s.sampleByCount = false; s.dedupSpacingFraction = 0; }, "Merge closer than"),
            (s => s.smoothingStrength = 2, "Strength"),
            (s => s.lambda = 2, "Shrink step"),
            (s => s.mu = 2, "Grow step"),
            (s => s.remeshEdgeLength = -1, "Triangle size"),
            (s => s.remeshRelaxation = 2, "Slide"),
        };

        [Test]
        public void AFieldOutOfRangeIsNamedAsOnTheScreen()
        {
            foreach (var (set, label) in OutOfRange)
            {
                var settings = new FoliageNormalsSettings();
                set(settings);
                var error = Assert.Throws<ArgumentException>(() => settings.Validate(), label);
                Assert.That(FoliageNormalsWords.Failure(error.Message), Does.StartWith(label + " must be between "));
            }
            var steps = new FoliageNormalsSettings { lambda = .5f, mu = -.1f };
            var reversed = Assert.Throws<ArgumentException>(() => steps.Validate());
            Assert.That(FoliageNormalsWords.Failure(reversed.Message), Does.StartWith("Grow step must be at least as large as Shrink step"));
        }

        [TestCase("Source changed during capture. Recapture.", "press Make Leaf Normals again")]
        [TestCase("Source mesh, materials or transforms changed. Recapture.", "Press Make Leaf Normals again")]
        [TestCase("No selected static foliage triangles. Check renderer/material/submesh filters.", "Leaves are")]
        [TestCase("Primitive geometry budget exceeded (2,000 spheres, 1 vertices, 1 triangles, 1.0 MiB). Increase spacing or reduce subdivision.", "Sphere count")]
        [TestCase("Primitive budget cannot cover every island's minimum samples: 9 islands × 1 require 9; budget is 3. Use primitive count mode or increase the budget.", "Set by count")]
        [TestCase("Proxy component lost more than half its volume. Reduce smoothing strength/iterations.", "Softness")]
        [TestCase("Proxy remesh triangle budget exceeded (4; working adjacency is approximately 1 KiB/triangle). Increase target edge length or reduce voxel resolution.", "Triangle size")]
        [TestCase("Proxy remeshing produced invalid normals.", "Even Out the Shape")]
        [TestCase("No normals transferred. Increase maximum transfer distance.", "Farthest distance")]
        [TestCase("Ambiguous foliage LOD siblings for Oak_LOD1. Use distinct mesh family names.", "The LODs of 'Oak_LOD1'")]
        [TestCase("Cannot match selected submeshes from Oak_LOD0 to Oak_LOD1: selected and excluded faces need distinct material references.", "ticked in 'Oak_LOD0' cannot be found in 'Oak_LOD1'")]
        public void AFailureNamesTheControlThatHelps(string thrown, string words)
        {
            string said = FoliageNormalsWords.Failure(thrown);
            Assert.That(said, Does.Contain(words).IgnoreCase);
            foreach (string inside in new[] { "proxy", "primitive", "island", "renderer", "recapture" })
                Assert.That(said.ToLowerInvariant(), Does.Not.Contain(inside));
        }

        [Test]
        public void AnUnknownFailureIsShownAsItIs()
        {
            Assert.AreEqual("The disk is full.", FoliageNormalsWords.Failure("The disk is full."));
            Assert.IsNull(FoliageNormalsWords.Failure(null));
            Assert.AreEqual("3 LODs", FoliageNormalsWords.Levels(3, 6));
            Assert.AreEqual("1 mesh", FoliageNormalsWords.Levels(0, 1));
        }

        [Test]
        public void ANumberIsWrittenAsInTheFieldsWhateverTheSystemsLanguage()
        {
            var before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                Assert.AreEqual("1,500 meshes", FoliageNormalsWords.Levels(0, 1500));
                var error = Assert.Throws<ArgumentException>(() => new FoliageNormalsSettings { sampleRadiusVariation = 2 }.Validate());
                Assert.AreEqual("Size variation must be between 0 and 0.95.", FoliageNormalsWords.Failure(error.Message));
            }
            finally { CultureInfo.CurrentCulture = before; }
        }

        [Test]
        public void AStoppedSaveSaysWhatItLeftInTheFiles()
        {
            string whole = FoliageNormalsWords.OverwriteStopped("Oak.fbx", new string[0]);
            StringAssert.StartsWith("Oak.fbx could not be written or imported", whole);
            StringAssert.Contains("every file is as it was before", whole);
            Assert.AreEqual(whole, FoliageNormalsWords.Failure(whole), "said as it is");
            StringAssert.Contains("could not be taken back from Ash.fbx, Elm.fbx. They hold the new normals", FoliageNormalsWords.OverwriteStopped("Oak.fbx", new[] { "Ash.fbx", "Elm.fbx" }));
            StringAssert.Contains("cancelled: every file is as it was before", FoliageNormalsWords.SaveCancelled(new string[0], new string[0]));
            StringAssert.Contains("cancelled, but the save could not be taken back from Ash.fbx. It holds", FoliageNormalsWords.SaveCancelled(new[] { "Ash.fbx" }, new string[0]));
            StringAssert.Contains("cancelled, but Ash_FoliageNormals.fbx could not be deleted", FoliageNormalsWords.SaveCancelled(new string[0], new[] { "Ash_FoliageNormals.fbx" }));
            string dropped = FoliageNormalsWords.ResultDropped(whole);
            StringAssert.StartsWith(whole, dropped);
            StringAssert.Contains("press Make Leaf Normals again before the next save", dropped);
            Assert.AreEqual(dropped, FoliageNormalsWords.Failure(dropped), "said as it is");
        }

        [UnityTest]
        public IEnumerator AShapeLeftAsSmoothedIsAWarningInItsRow()
        {
            using var leaf = new FoliageNormalTransferTests.Fixture();
            using var fixture = new FoliageNormalsPreviewTests.ToolFixture();
            var tool = fixture.tool;
            tool.SetRoot(leaf.root);
            var task = tool.Run(Stage.Transfer);
            yield return FoliageNormalsToolTests.Await(task);
            Assert.AreEqual(UiState.Ok, tool.StageRow(Stage.Remesh, null).State);
            typeof(FoliageNormalsPipeline).GetProperty(nameof(FoliageNormalsPipeline.RemeshRefused), BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(tool.pipeline, "Proxy remesh deviates too far from the smoothed surface.");
            var row = tool.StageRow(Stage.Remesh, null);
            Assert.AreEqual(UiState.Warning, row.State);
            Assert.AreEqual("left as smoothed", row.Summary);
        }

        [UnityTest]
        public IEnumerator AFailedRunMarksItsStageAndACancelIsNoFailure()
        {
            using var leaf = new FoliageNormalTransferTests.Fixture();
            using var fixture = new FoliageNormalsPreviewTests.ToolFixture();
            var tool = fixture.tool;
            tool.SetRoot(leaf.root);
            tool.settings.proxyRadiusScale = 3; // the shape well away from every leaf
            tool.settings.maxTransferDistance = 1e-6f;
            LogAssert.Expect(LogType.Error, new Regex("No normals transferred"));
            var task = tool.Run(Stage.Transfer);
            yield return FoliageNormalsToolTests.Await(task);
            Assert.AreEqual(Stage.Transfer, tool.pipeline.FailedStage);
            Assert.AreEqual(UiState.Error, tool.StageRow(Stage.Transfer, null).State);
            Assert.AreEqual(UiState.Ok, tool.StageRow(Stage.Envelope, null).State);
            Assert.IsNull(tool.Unsaved, "The shape a failed run left holds nothing back.");

            tool.settings.maxTransferDistance = 0;
            tool.settings.proxySegments = 32;
            task = tool.Run(Stage.Transfer);
            tool.pipeline.Cancel();
            yield return FoliageNormalsToolTests.Await(task);
            Assert.IsNull(tool.pipeline.Failure);
            Assert.IsNull(tool.pipeline.FailedStage);
            Assert.IsTrue(tool.pipeline.WasCancelled);
            Assert.IsNull(tool.Unsaved);
        }
    }
}
