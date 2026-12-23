using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using Issue = SashaRX.UnityMeshLab.TransferValidator.TriIssue;
using Place = SashaRX.UnityMeshLab.UvTransferWorkflow.Uv2Place;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// What the UV2 Transfer tab says of its result: where the lightmap UV is, what a save writes, whether it is good for a
    /// bake, why a LOD got none; and the settings it keeps with the model or for the person.
    /// </summary>
    public class UvTransferSaveAndQualityTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        readonly List<UnityEngine.Object> owned = new List<UnityEngine.Object>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var item in owned) if (item) UnityEngine.Object.DestroyImmediate(item);
            owned.Clear();
        }

        Mesh NewMesh(string name)
        {
            var mesh = new Mesh { name = name };
            owned.Add(mesh);
            return mesh;
        }

        static UvTransferWorkflow Workflow(UvToolContext context)
        {
            var workflow = new LightmapTransferTool();
            typeof(UvTransferWorkflow).GetField("ctx", Private).SetValue(workflow, context);
            return workflow;
        }

        static (UiState state, string words, string tooltip) RunResult(UvTransferWorkflow workflow) =>
            ((UiState, string, string))typeof(UvTransferWorkflow).GetMethod("RunResult", Private).Invoke(workflow, null);

        static UiStage Stage(UvTransferWorkflow workflow, int n) =>
            (UiStage)typeof(UvTransferWorkflow).GetMethod("Stage", Private).Invoke(workflow, new object[] { n });

        static void ProblemOf(UvTransferWorkflow workflow, MeshEntry entry, string why) =>
            typeof(UvTransferWorkflow).GetMethod("ProblemOf", Private).Invoke(workflow, new object[] { entry, why });

        // ── Where the UV2 is ──

        [Test]
        public void TheFirstLineSaysWhereTheLightmapUvIs()
        {
            const string file = "Crate_uv2data.asset";
            Assert.AreEqual((UiState.NotRun, "Lightmap UV (UV2): none"), UvTransferWorkflow.PlaceWords(false, Place.None, null));
            Assert.AreEqual((UiState.Ok, "Lightmap UV (UV2): from the FBX"), UvTransferWorkflow.PlaceWords(false, Place.Fbx, null));
            Assert.AreEqual((UiState.Ok, "Lightmap UV (UV2): made here, saved in " + file), UvTransferWorkflow.PlaceWords(false, Place.Sidecar, file));
            Assert.AreEqual(UiState.Warning, UvTransferWorkflow.PlaceWords(false, Place.SidecarNotUsed, file).state, "a saved UV2 no import reads");
            Assert.AreEqual(UiState.Warning, UvTransferWorkflow.PlaceWords(false, Place.OnModelOnly, null).state, "a UV2 the next import takes away");
            foreach (Place place in Enum.GetValues(typeof(Place)))
                Assert.AreEqual((UiState.Warning, "Lightmap UV (UV2): made here, not saved"), UvTransferWorkflow.PlaceWords(true, place, file),
                    "what is not saved comes before what is");
        }

        [Test]
        public void ASaveSaysWhichFileItWritesAndWhatItWrote()
        {
            StringAssert.Contains("Crate.fbx", UvTransferWorkflow.SaveWords(false, "Crate.fbx"));
            StringAssert.Contains("The FBX is not changed", UvTransferWorkflow.SaveWords(true, "Crate_uv2data.asset"));
            StringAssert.Contains("no FBX", UvTransferWorkflow.SaveWords(false, null));

            var at = new DateTime(2026, 1, 2, 14, 32, 0);
            Assert.AreEqual("UV2 written into Crate.fbx, 14:32.", UvTransferWorkflow.SavedWords(false, false, "Crate.fbx", at));
            Assert.AreEqual("UV2 saved in Crate_uv2data.asset, 14:32.", UvTransferWorkflow.SavedWords(true, true, "Crate_uv2data.asset", at));
            StringAssert.Contains("No file holds it", UvTransferWorkflow.SavedWords(true, false, "Crate.fbx", at), "one import is no save");
        }

        [Test]
        public void ANewUv2IsUnsavedWorkAndTheTabNamesIt()
        {
            var context = new UvToolContext();
            var workflow = Workflow(context);
            var unsaved = (IUvToolUnsaved)workflow;
            Assert.IsNull(unsaved.Unsaved);
            context.HasRepack = true;
            Assert.AreEqual("the new lightmap UVs", unsaved.Unsaved);
            context.HasRepack = false;
            context.HasTransfer = true;
            Assert.AreEqual("the new lightmap UVs", unsaved.Unsaved);
            StringAssert.Contains("new lightmap UVs", ((IUvToolSave)workflow).SaveNote);
        }

        // ── What a run came to ──

        [Test]
        public void ALodWithoutAUv2IsAWarningThatNamesItAndWhy()
        {
            var context = new UvToolContext();
            var source = new MeshEntry { lodIndex = 0, meshGroupKey = "Crate", originalMesh = NewMesh("Crate_LOD0"), repackedMesh = NewMesh("Packed") };
            var near = new MeshEntry { lodIndex = 1, meshGroupKey = "Crate", originalMesh = NewMesh("Crate_LOD1"), transferredMesh = NewMesh("Transferred") };
            var far = new MeshEntry { lodIndex = 2, meshGroupKey = "Lid", originalMesh = NewMesh("Lid_LOD2") };
            context.MeshEntries.AddRange(new[] { source, near, far });
            context.HasRepack = context.HasTransfer = true;
            var workflow = Workflow(context);
            ProblemOf(workflow, far, "no texture UV (UV0)");

            Assert.AreEqual(UiState.Warning, Stage(workflow, 5).State, "a LOD left out never passes as done");
            var (state, words, _) = RunResult(workflow);
            Assert.AreEqual(UiState.Warning, state);
            Assert.AreEqual("1 of 2 meshes has no new UV2: Lid (no texture UV (UV0))", words);

            // Not ticked, it is no part of the run and none of its faults.
            far.include = false;
            Assert.AreEqual(UiState.Ok, Stage(workflow, 5).State);
        }

        [Test]
        public void AResultDroppedBeforeItsSaveIsSaidNotPassedOver()
        {
            var context = new UvToolContext { HasRepack = true };
            var workflow = Workflow(context);
            var drawn = typeof(UvTransferWorkflow).GetField("heldWhenDrawn", Private);
            var readAgain = typeof(UvTransferWorkflow).GetMethod("NoteDropped", Private);
            drawn.SetValue(workflow, true);
            readAgain.Invoke(workflow, null);
            Assert.AreNotEqual(UiState.NotRun, RunResult(workflow).state, "still held: nothing was dropped");

            // An Undo: the working meshes are gone when the model is read again.
            drawn.SetValue(workflow, true);
            context.HasRepack = false;
            readAgain.Invoke(workflow, null);
            Assert.AreEqual(UiState.Warning, RunResult(workflow).state);
            StringAssert.Contains("dropped before it was saved", RunResult(workflow).words);

            typeof(UvTransferWorkflow).GetMethod("ForgetRunProblems", Private).Invoke(workflow, null);
            Assert.AreEqual(UiState.NotRun, RunResult(workflow).state, "said until the next run");
        }

        [Test]
        public void AStageThatFailedSaysTheErrorsOwnWords()
        {
            var workflow = Workflow(new UvToolContext());
            var run = (Task)typeof(UvTransferWorkflow).GetMethod("RunStageRecorded", Private)
                .Invoke(workflow, new object[] { 4, (Func<Task>)(() => Task.FromException(new InvalidOperationException("The layout is larger than 4096 px."))) });
            Assert.IsTrue(run.IsFaulted);
            var (state, words, _) = RunResult(workflow);
            Assert.AreEqual(UiState.Error, state);
            StringAssert.EndsWith("The layout is larger than 4096 px.", words);

            typeof(UvTransferWorkflow).GetMethod("RunStageRecorded", Private)
                .Invoke(workflow, new object[] { 4, (Func<Task>)(() => Task.FromCanceled(new System.Threading.CancellationToken(true))) });
            Assert.AreEqual(UiState.NotRun, Stage(workflow, 4).State, "a Cancel is a choice, no failure");
        }

        // ── Whether it is good for a bake ──

        static MeshEntry Checked(TransferValidator.ValidationReport report, int vertices = 100, int placed = 100) => new MeshEntry
        {
            shellTransferResult = new GroupedShellTransfer.TransferResult { verticesTotal = vertices, verticesTransferred = placed },
            validationReport = report,
        };

        [Test]
        public void TheVerdictIsGoodOrNamesWhatIsWrongTheWorstFirst()
        {
            Assert.IsNull(UvTransferQuality.Verdict(new MeshEntry[] { new MeshEntry(), null }, false), "nothing checked: no verdict");

            var good = UvTransferQuality.Verdict(new[] { Checked(new TransferValidator.ValidationReport { totalTriangles = 50, invertedCount = 20 }) }, false);
            Assert.AreEqual(UiState.Ok, good?.state, "a mirrored half does the bake no harm");

            var bad = UvTransferQuality.Verdict(new[]
            {
                Checked(new TransferValidator.ValidationReport { totalTriangles = 50, stretchedCount = 3, zeroAreaCount = 1 }, 100, 98),
            }, false);
            Assert.AreEqual(UiState.Warning, bad?.state);
            StringAssert.Contains("2 % of the vertices not placed, 1 face collapsed (dark spots), 3 faces stretched", bad?.words);
        }

        [Test]
        public void OverlapsAreNoFaultWhereTheLodsReadLod0sLightmap()
        {
            var entries = new[] { Checked(new TransferValidator.ValidationReport { totalTriangles = 50, overlapTriangleCount = 4 }) };
            entries[0].transferredMesh = NewMesh("Transferred");
            Assert.AreEqual(UiState.Warning, UvTransferQuality.Verdict(entries, false)?.state);
            Assert.AreEqual("4 faces to look at", UvTransferQuality.Short(entries, false));
            Assert.AreEqual(UiState.Ok, UvTransferQuality.Verdict(entries, true)?.state);
            Assert.AreEqual("good", UvTransferQuality.Short(entries, true));
        }

        [Test]
        public void AClosedLodSaysWhatItHolds()
        {
            var with = Checked(null, 100, 98);
            with.transferredMesh = NewMesh("Transferred");
            Assert.AreEqual("no new UV2", UvTransferQuality.Short(new[] { new MeshEntry() }, false));
            Assert.AreEqual("1 of 2 meshes", UvTransferQuality.Short(new[] { with, new MeshEntry() }, false));
            Assert.AreEqual("98 % placed", UvTransferQuality.Short(new[] { with }, false));
            Assert.AreEqual("not checked", UvTransferQuality.Short(new[] { new MeshEntry { repackedMesh = NewMesh("Packed") } }, false));
        }

        [Test]
        public void AShareNeverHidesAFewInARoundNumber()
        {
            Assert.AreEqual("0 %", UvTransferQuality.Share(0, 0));
            Assert.AreEqual("0 %", UvTransferQuality.Share(0, 500));
            Assert.AreEqual("under 1 %", UvTransferQuality.Share(1, 5000));
            Assert.AreEqual("over 99 %", UvTransferQuality.Share(4999, 5000));
            Assert.AreEqual("50 %", UvTransferQuality.Share(1, 2));
            Assert.AreEqual("100 %", UvTransferQuality.Share(7, 7));
        }

        [Test]
        public void EveryProblemHasAWordAndSaysWhatItDoesToTheBake()
        {
            var names = new HashSet<string>();
            foreach (Issue issue in UvTransferQuality.Issues)
            {
                Assert.IsTrue(names.Add(UvTransferQuality.Name(issue)), issue + ": two problems under one name");
                Assert.IsNotEmpty(UvTransferQuality.Help(issue), issue.ToString());
            }
            foreach (Issue issue in Enum.GetValues(typeof(Issue)))
                if (issue != Issue.None) CollectionAssert.Contains(UvTransferQuality.Issues, issue);
        }

        // ── The settings ──

        [Test]
        public void SettingsComeBackAsTheyWereSaved()
        {
            var changed = UvTransferPipelineSettings.Defaults();
            changed.density = 20f; changed.oversample = 1; changed.islandPadding = 5; changed.rotate = false; changed.weld = false; changed.sewCut = true;
            Assert.AreEqual(changed.Json(), UvTransferPipelineSettings.Read(changed.Json()).Json());

            var context = new UvToolContext();
            changed.ApplyTo(context);
            Assert.AreEqual(20f, context.LightmapDensity);
            var read = UvTransferPipelineSettings.Of(context);
            read.weld = false;   // a stage's switch, which the workflow keeps
            Assert.AreEqual(changed.Json(), read.Json(), "every setting of the context goes both ways");
        }

        [Test]
        public void ANewContextStartsFromTheDefaults()
        {
            Assert.AreEqual(UvTransferPipelineSettings.Defaults().Json(), UvTransferPipelineSettings.Of(new UvToolContext()).Json(),
                "untouched, Fine-tuning must not say (changed)");
        }

        [Test]
        public void SettingsOfAnOlderFileOrADamagedOneAreSafe()
        {
            Assert.IsNull(UvTransferPipelineSettings.Read(null));
            Assert.IsNull(UvTransferPipelineSettings.Read(""));
            Assert.AreEqual(UvTransferPipelineSettings.Defaults().Json(), UvTransferPipelineSettings.Read("{}").Json(), "a field the file lacks has its default");
            var read = UvTransferPipelineSettings.Read(
                "{\"density\":-4,\"oversample\":7000,\"atlasResolution\":2000000,\"islandPadding\":-3,\"resolutionMode\":9,\"symmetryThreshold\":9,\"coverage\":40}");
            Assert.AreEqual(16, read.oversample);
            Assert.AreEqual(16384, read.atlasResolution);
            Assert.AreEqual(0, read.islandPadding);
            Assert.AreEqual((int)ResolutionMode.AutoFromTexelDensity, read.resolutionMode);
            Assert.AreEqual(0, read.symmetryThreshold);
            Assert.That(read.density, Is.InRange(.5f, 100f));
            Assert.That(read.coverage, Is.InRange(.3f, .95f));
        }

        [Test]
        public void WhatStandsOutsideFineTuningDoesNotCountAsAChangeOfIt()
        {
            var now = UvTransferPipelineSettings.Defaults();
            now.density = 35f; now.atlasPerMesh = !now.atlasPerMesh; now.cutJunctions = true;
            Assert.AreEqual(now.Json(), UvTransferPipelineSettings.Defaults().WithShownFrom(now).Json());
            Assert.AreEqual(1, now.Experimental);
            now.oversample = 1;
            Assert.AreNotEqual(now.Json(), UvTransferPipelineSettings.Defaults().WithShownFrom(now).Json());
        }

        [Test]
        public void TheTabSaysWhereItsSettingsAreKept()
        {
            StringAssert.Contains("this model's", UvTransferWorkflow.SettingsPlaceWords(true, "Crate_uv2data.asset"));
            StringAssert.Contains("at the next save, in Crate_uv2data.asset", UvTransferWorkflow.SettingsPlaceWords(false, "Crate_uv2data.asset"));
            StringAssert.Contains("on this computer", UvTransferWorkflow.SettingsPlaceWords(false, null));
        }
    }
}
