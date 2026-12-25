using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using Issue = SashaRX.MeshLab.TransferValidator.TriIssue;
using Place = SashaRX.MeshLab.UvTransferWorkflow.Uv2Place;

namespace SashaRX.MeshLab.Tests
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
            Assert.AreEqual((UiState.NotRun, "Lightmap UV (UV2, UV1 in the canvas): none"), UvTransferWorkflow.PlaceWords(false, Place.None, null));
            Assert.AreEqual((UiState.Ok, "Lightmap UV (UV2, UV1 in the canvas): from the FBX"), UvTransferWorkflow.PlaceWords(false, Place.Fbx, null));
            Assert.AreEqual((UiState.Ok, "Lightmap UV (UV2, UV1 in the canvas): made here, saved in " + file), UvTransferWorkflow.PlaceWords(false, Place.Sidecar, file));
            Assert.AreEqual(UiState.Warning, UvTransferWorkflow.PlaceWords(false, Place.SidecarNotUsed, file).state, "a saved UV2 no import reads");
            Assert.AreEqual(UiState.Warning, UvTransferWorkflow.PlaceWords(false, Place.OnModelOnly, null).state, "a UV2 the next import takes away");
            foreach (Place place in Enum.GetValues(typeof(Place)))
                Assert.AreEqual((UiState.Warning, "Lightmap UV (UV2, UV1 in the canvas): made here, not saved"), UvTransferWorkflow.PlaceWords(true, place, file),
                    "what is not saved comes before what is");
        }

        [Test]
        public void ASaveSaysWhichFileItWritesAndWhatItWrote()
        {
            StringAssert.Contains("Crate.fbx", UvTransferWorkflow.SaveWords(false, "Crate.fbx"));
            StringAssert.Contains("The FBX is not changed", UvTransferWorkflow.SaveWords(true, "Crate_uv2data.asset"));
            StringAssert.Contains("no FBX", UvTransferWorkflow.SaveWords(false, null));
            foreach (bool sidecar in new[] { false, true })
                StringAssert.StartsWith("Goes into Crate", UvTransferWorkflow.SaveWords(sidecar, sidecar ? "Crate_uv2data.asset" : "Crate.fbx"),
                    "it stands there before the save too: never a report that the file was written");

            var at = new DateTime(2026, 1, 2, 14, 32, 0);
            Assert.AreEqual("UV2 written into Crate.fbx, 14:32.", UvTransferWorkflow.SavedWords(false, false, "Crate.fbx", at));
            Assert.AreEqual("UV2 saved in Crate_uv2data.asset, 14:32.", UvTransferWorkflow.SavedWords(true, true, "Crate_uv2data.asset", at));
            StringAssert.Contains("No file holds it", UvTransferWorkflow.SavedWords(true, false, "Crate.fbx", at), "one import is no save");
        }

        [Test]
        public void ASaveSaysWhatIsLeftToDoAndWhatStaysChangedInTheImport()
        {
            StringAssert.StartsWith("Bake the light again", UvTransferWorkflow.AfterSaveWords(false));
            StringAssert.Contains("stay off in the model's import settings", UvTransferWorkflow.AfterSaveWords(false));
            StringAssert.Contains("Remove Saved UV2 puts them back", UvTransferWorkflow.AfterSaveWords(true), "a UV2 on trial need not stay");
        }

        // ── Which meshes a save takes ──

        [Test]
        public void ASaveTakesEveryMeshWithANewUv2TickedOrNot()
        {
            var ticked = new MeshEntry { originalMesh = NewMesh("Crate_LOD0"), repackedMesh = NewMesh("Packed") };
            var unticked = new MeshEntry { originalMesh = NewMesh("Lid_LOD0"), repackedMesh = NewMesh("Packed lid"), include = false };
            var untouched = new MeshEntry { originalMesh = NewMesh("Hinge_LOD0"), include = false };
            var groups = FbxExport.GroupByFbx(new[] { ticked, unticked, untouched }, e => e.repackedMesh ?? e.originalMesh, "Assets/Crate.fbx");

            Assert.AreEqual(1, groups.Count);
            CollectionAssert.AreEqual(new[] { ticked, unticked }, groups["Assets/Crate.fbx"].ConvertAll(p => p.entry),
                "a save ends by releasing every working mesh: a new UV2 left out of it would be lost");

            var copies = MeshAssetOperations.SavedCopies(groups["Assets/Crate.fbx"]);
            Assert.IsTrue(copies.TrueForAll(copy => copy.include), "the writers skip an entry that is not ticked");
            Assert.AreSame(unticked.repackedMesh, copies[1].originalMesh);
            Assert.IsFalse(unticked.include, "the tick itself stays as the user left it");
        }

        // One of the renderers that show the FBX mesh "Window": Unity imports that mesh once for each of them.
        MeshEntry Window(bool ticked, string made)
        {
            var mesh = NewMesh("Window");
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
            mesh.triangles = new[] { 0, 2, 1 };
            return new MeshEntry { fbxMesh = mesh, originalMesh = mesh, include = ticked, repackedMesh = made == null ? null : NewMesh(made) };
        }

        static List<MeshEntry> Saved(params MeshEntry[] entries) =>
            FbxExport.GroupByFbx(entries, e => e.repackedMesh ?? e.originalMesh, "Assets/Crate.fbx")["Assets/Crate.fbx"].ConvertAll(p => p.entry);

        [Test]
        public void AnUntickedCopyGivesWayToTheNewUv2OfATickedOne()
        {
            var newer = Window(true, "Made now");
            var older = Window(false, "Made before");
            CollectionAssert.AreEqual(new[] { newer }, Saved(newer, older), "the file keeps one mesh for both");
            CollectionAssert.AreEqual(new[] { newer }, Saved(older, newer), "in either order");

            var tried = Window(false, null);
            tried.writtenChannels = FbxExportIntent.UV1;
            CollectionAssert.AreEqual(new[] { newer }, Saved(newer, tried), "a UV2 tried on the model was made before too");

            older.writtenChannels = FbxExportIntent.VertexColors;
            CollectionAssert.AreEqual(new[] { newer, older }, Saved(newer, older), "an edit of its own is not left out unsaid");
            older.writtenChannels = FbxExportIntent.None;
            older.fbxMesh.vertices = new[] { Vector3.zero, 2f * Vector3.right, Vector3.up };
            CollectionAssert.AreEqual(new[] { newer, older }, Saved(newer, older), "another mesh under the same name is no copy");
            newer.repackedMesh = null;
            CollectionAssert.AreEqual(new[] { newer, older }, Saved(newer, older), "nothing newer to give way to");
        }

        // The ticks may change between a run and the save: which UV2 is newer is the run's to say, not the tick's.
        [Test]
        public void TheUv2MadeLastIsSavedWhicheverCopyIsTicked()
        {
            var last = Window(true, "Made last");
            var before = Window(true, "Made before");
            before.uv2Run = 1;
            last.uv2Run = 2;
            var group = FbxExport.GroupByFbx(new[] { last, before }, e => e.repackedMesh ?? e.originalMesh, "Assets/Crate.fbx")["Assets/Crate.fbx"];
            Assert.AreSame(last.repackedMesh, group.Find(p => p.entry == last).resultMesh);
            Assert.AreSame(before.fbxMesh, group.Find(p => p.entry == before).resultMesh, "its tick put back, its object is saved and its older UV2 is not");
            CollectionAssert.AreEquivalent(new[] { before }, MeshInstances.WithoutPlaceInSidecar(new[] { last, before }));

            last.include = false;
            CollectionAssert.Contains(Saved(last, before), last, "the only copy of the UV2 made last");
            CollectionAssert.AreEquivalent(new[] { before }, MeshInstances.WithoutPlaceInSidecar(new[] { last, before }));
            before.include = false;
            CollectionAssert.AreEqual(new[] { last }, Saved(last, before), "with neither ticked too");

            last.include = before.include = true;
            before.uv2Run = 2;
            CollectionAssert.IsEmpty(MeshInstances.WithOlderUv2(new[] { last, before }), "one run made both: a save compares them");
        }

        [Test]
        public void ASidecarKeepsTheNewUv2OfAMeshNotTheOneItsCopyHas()
        {
            var made = Window(true, "Made now");
            var ticked = Window(true, null);
            var other = Window(true, null);
            other.fbxMesh.name = "Door";
            CollectionAssert.AreEquivalent(new[] { ticked }, MeshInstances.WithoutPlaceInSidecar(new[] { made, ticked, other }));
            made.repackedMesh = null;
            CollectionAssert.IsEmpty(MeshInstances.WithoutPlaceInSidecar(new[] { made, ticked, other }));
        }

        [Test]
        public void ATransferredMeshOrAWrittenChannelIsTakenToo()
        {
            Assert.IsTrue(new MeshEntry().TakenBySave, "ticked");
            Assert.IsFalse(new MeshEntry { include = false }.TakenBySave);
            Assert.IsTrue(new MeshEntry { include = false, transferredMesh = NewMesh("Transferred") }.TakenBySave);
            Assert.IsTrue(new MeshEntry { include = false, writtenChannels = FbxExportIntent.UV1 }.TakenBySave, "a UV2 tried on the model");
        }

        [Test]
        public void WhatWasTriedBeforeStaysBesideWhatIsTriedNow()
        {
            var before = new[] { new MeshUv2Entry { meshName = "Crate_LOD0" }, new MeshUv2Entry { meshName = "Lid_LOD0" } };
            var made = new List<MeshUv2Entry> { new MeshUv2Entry { meshName = "Lid_LOD0" } };
            var all = MeshAssetOperations.WithMadeBefore(made, before);
            Assert.AreEqual(2, all.Count);
            Assert.AreSame(made[0], all[0], "the new one of a mesh takes the place of the old");
            Assert.AreSame(before[0], all[1]);
            Assert.AreEqual(1, made.Count, "the list handed in is left as it is");
            CollectionAssert.AreEqual(before, MeshAssetOperations.WithMadeBefore(null, before));
        }

        [Test]
        public void AMeshNoFbxCanTakeIsNamedWithWhereItsTickStands()
        {
            string one = UvTransferWorkflow.UnstoredWords(new[] { "'Crate'" }, true, true);
            StringAssert.Contains("'Crate' does not come from a model file", one);
            StringAssert.Contains("Untick it in the list at the right", one);
            string more = UvTransferWorkflow.UnstoredWords(new[] { "'Crate'", "'Lid'" }, true, false);
            StringAssert.Contains("'Crate', 'Lid' do not come", more);
            StringAssert.Contains("Untick them in Fine-tuning", more, "a model of one mesh has no list of meshes");
            StringAssert.DoesNotContain("Untick", UvTransferWorkflow.UnstoredWords(new[] { "'Crate'" }, false, true), "nothing else to save");
        }

        [Test]
        public void ARunRefusedForItsReimportSaysWhatToTickAndWhere()
        {
            string meshes = UvTransferWorkflow.ReimportRefusedWords(true);
            StringAssert.Contains("the UV2 of the other meshes too. Tick every mesh with all its LODs in the list at the right", meshes);
            StringAssert.EndsWith("then redo single meshes.", meshes);
            string one = UvTransferWorkflow.ReimportRefusedWords(false);
            StringAssert.Contains("the UV2 of the LODs without a tick too. Tick every LOD in Fine-tuning", one);
            StringAssert.DoesNotContain("mesh", one.Substring(one.IndexOf("and that drops", StringComparison.Ordinal)), "a model of one mesh has no other");
        }

        [Test]
        public void RemovingTheSavedUv2AsksForAllItTakes()
        {
            string plain = SavedUv2Removal.Question("Crate", 1, null, null, null);
            StringAssert.Contains("'Crate'?", plain);
            StringAssert.DoesNotContain("Not saved yet", plain);
            StringAssert.DoesNotContain("mport settings", plain);
            StringAssert.Contains("Saved collision and settings stay", plain);

            string all = SavedUv2Removal.Question("Crate", 3, "the new lightmap UVs (UV2 Transfer)", "Weld Vertices", null);
            StringAssert.Contains("and 2 more FBX files", all);
            StringAssert.Contains("lost with them: the new lightmap UVs (UV2 Transfer).", all);
            StringAssert.Contains("turned on again: Weld Vertices.", all);
            StringAssert.Contains("stay off: Generate Lightmap UVs.", SavedUv2Removal.Question("Crate", 1, null, null, "Generate Lightmap UVs"));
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

        // The save is a job: by the time it writes, the user may have gone to another tab, and it is that one the hub tells.
        [Test]
        public void ASaveThatEndsBehindAnotherTabIsSaidToBeSaved()
        {
            var context = new UvToolContext { HasRepack = true };
            var entry = new MeshEntry { originalMesh = NewMesh("Crate_LOD0"), repackedMesh = NewMesh("Packed"), include = false };
            context.MeshEntries.Add(entry);
            var workflow = Workflow(context);
            typeof(UvTransferWorkflow).GetField("heldWhenDrawn", Private).SetValue(workflow, true);
            context.Assets.ToolExportPathChooser = (path, intent, overwrite) => path;
            // The model read again after the write, as this tab hears of it from behind.
            context.Assets.BeforeWrite = () =>
            {
                context.HasRepack = false;
                entry.repackedMesh = null;
                typeof(UvTransferWorkflow).GetMethod("NoteDropped", Private).Invoke(workflow, null);
            };
            typeof(UvTransferWorkflow).GetMethod("ApplyNow", Private).Invoke(workflow, new object[] { "Save UV2" });
            StringAssert.StartsWith("UV2 ", RunResult(workflow).words);
        }

        [Test]
        public void ARunThatDropsTheUv2MadeBeforeSaysSo()
        {
            var context = new UvToolContext();
            foreach (string name in new[] { "Crate", "Lid" })
            {
                var go = new GameObject(name);
                owned.Add(go);
                context.MeshEntries.Add(new MeshEntry { renderer = go.AddComponent<MeshRenderer>(), originalMesh = NewMesh(name), repackedMesh = NewMesh("Packed") });
            }
            context.HasRepack = true;
            var workflow = Workflow(context);
            void Run(Action drop)
            {
                typeof(UvTransferWorkflow).GetMethod("NoteHeldBeforeRun", Private).Invoke(workflow, null);
                typeof(UvTransferWorkflow).GetMethod("ForgetRunProblems", Private).Invoke(workflow, null);
                drop();
                typeof(UvTransferWorkflow).GetField("fullPipelineCancelled", Private).SetValue(workflow, true);
                typeof(UvTransferWorkflow).GetMethod("NoteLostInRun", Private).Invoke(workflow, null);
            }

            Run(() => context.MeshEntries[0].repackedMesh = null);
            Assert.AreEqual((UiState.Warning, "Cancelled. The new UV2 made before for 1 mesh, not saved, is gone."),
                (RunResult(workflow).state, RunResult(workflow).words), "the other mesh still holds its own");

            Run(() => { context.MeshEntries[1].repackedMesh = null; context.HasRepack = false; });
            Assert.AreEqual(UiState.Warning, RunResult(workflow).state);
            StringAssert.EndsWith("The new UV2 made before, not saved, is gone too.", RunResult(workflow).words);

            Run(() => { });
            StringAssert.DoesNotContain("is gone", RunResult(workflow).words, "nothing was held before this one");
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

        [Test]
        public void AStageThatFailedIsNoFaultOfTheRunAfterIt()
        {
            var context = new UvToolContext();
            context.MeshEntries.Add(new MeshEntry { originalMesh = NewMesh("Crate"), transferredMesh = NewMesh("Reversed") });
            var workflow = Workflow(context);
            typeof(UvTransferWorkflow).GetMethod("RunStageRecorded", Private)
                .Invoke(workflow, new object[] { 4, (Func<Task>)(() => Task.FromException(new InvalidOperationException("The layout is larger than 4096 px."))) });
            Assert.AreEqual(UiState.Error, RunResult(workflow).state);

            // As Run Reverse UV begins, and what it leaves.
            typeof(UvTransferWorkflow).GetMethod("ForgetRunProblems", Private).Invoke(workflow, null);
            context.HasRepack = context.HasTransfer = true;
            typeof(UvTransferWorkflow).GetField("reverseSummary", Private).SetValue(workflow, "Atlas 512²");

            Assert.AreEqual(UiState.Ok, RunResult(workflow).state);
            StringAssert.StartsWith("New UV2 made by Reverse UV", RunResult(workflow).words);
            Assert.AreNotEqual(UiState.Error, Stage(workflow, 4).State);
        }

        [Test]
        public void ARunThatFailedSaysThatTheUv2MadeBeforeItIsStillThere()
        {
            var context = new UvToolContext { HasRepack = true };
            foreach (string name in new[] { "Crate", "Lid" })
            {
                var go = new GameObject(name);
                owned.Add(go);
                context.MeshEntries.Add(new MeshEntry { renderer = go.AddComponent<MeshRenderer>(), originalMesh = NewMesh(name), repackedMesh = NewMesh("Packed") });
            }
            var workflow = Workflow(context);
            void Fail(Action during)
            {
                typeof(UvTransferWorkflow).GetMethod("NoteHeldBeforeRun", Private).Invoke(workflow, null);
                typeof(UvTransferWorkflow).GetMethod("ForgetRunProblems", Private).Invoke(workflow, null);
                during();
                typeof(UvTransferWorkflow).GetMethod("RunStopped", Private).Invoke(workflow, new object[] { new InvalidOperationException("No layout") });
                typeof(UvTransferWorkflow).GetMethod("NoteLostInRun", Private).Invoke(workflow, null);
            }

            Fail(() => { });
            Assert.AreEqual((UiState.Error, "No layout. The new UV2 made before is still there and can be saved."),
                (RunResult(workflow).state, RunResult(workflow).words));

            // The run made one of them anew before it failed at another mesh.
            Fail(() => context.MeshEntries[0].uv2Run = 1);
            Assert.AreEqual("No layout. The new UV2 of the other meshes is still there.", RunResult(workflow).words);

            context.MeshEntries[0].uv2Run = 0;
            Fail(() => context.MeshEntries[0].repackedMesh = null);
            Assert.AreEqual("No layout. The new UV2 made before for 1 mesh, not saved, is gone. The new UV2 of the other meshes is still there.",
                RunResult(workflow).words);

            // The run dropped the old one of the last mesh and made it anew before it failed.
            Fail(() => context.MeshEntries[1].uv2Run = 1);
            Assert.AreEqual("No layout", RunResult(workflow).words, "nothing of a run before is held");
        }

        // ── Whether it is good for a bake ──

        [Test]
        public void AModelOfOneLevelHasNoOtherLodsToCheck()
        {
            var context = new UvToolContext();
            context.MeshEntries.Add(new MeshEntry { lodIndex = 0, originalMesh = NewMesh("Crate_LOD0") });
            var workflow = Workflow(context);
            bool None() => (bool)typeof(UvTransferWorkflow).GetProperty("NoOtherLods", Private).GetValue(workflow);
            Assert.IsTrue(None(), "a LODGroup of one level: nothing will ever be laid on another");

            context.MeshEntries.Add(new MeshEntry { lodIndex = 1, originalMesh = NewMesh("Crate_LOD1"), include = false });
            Assert.IsFalse(None(), "a level without a tick is there all the same");
        }

        [Test]
        public void AResultWithoutOtherLodsIsNotSentBackToSetupForAMeshThatGotNone()
        {
            var context = new UvToolContext();
            context.MeshEntries.Add(new MeshEntry { lodIndex = 0, originalMesh = NewMesh("Crate"), repackedMesh = NewMesh("Crate_repack") });
            context.MeshEntries.Add(new MeshEntry { lodIndex = 0, originalMesh = NewMesh("Lid without a texture UV") });
            var workflow = Workflow(context);
            bool Missing() => (bool)typeof(UvTransferWorkflow).GetProperty("SourceMissing", Private).GetValue(workflow);
            Assert.IsTrue(Missing(), "no result: the page says where one is made");

            context.HasRepack = true;
            Assert.IsFalse(Missing(), "a result to save is not called missing");

            context.MeshEntries.Add(new MeshEntry { lodIndex = 1, originalMesh = NewMesh("Crate_LOD1") });
            Assert.IsTrue(Missing(), "another LOD takes the layout of every mesh of the source LOD");
        }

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
        public void AnUnfinishedOverlapCheckIsNotCalledGood()
        {
            var entries = new[] { Checked(new TransferValidator.ValidationReport { totalTriangles = 50, overlapScanUnfinished = true }) };
            entries[0].transferredMesh = NewMesh("Transferred");
            var verdict = UvTransferQuality.Verdict(entries, false);
            Assert.AreEqual(UiState.Warning, verdict?.state);
            StringAssert.Contains("not every overlap looked for", verdict?.words);
            Assert.AreEqual("not fully checked", UvTransferQuality.Short(entries, false));
            Assert.AreEqual(UiState.Ok, UvTransferQuality.Verdict(entries, true)?.state, "faces on one another are no fault there");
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

        // Reverse UV's stand in the workflow, as the stages' switches do.
        [Test]
        public void TheTabTakesAndGivesEverySettingReverseUvIncluded()
        {
            var changed = UvTransferPipelineSettings.Defaults();
            changed.oversample = 1; changed.splitTargets = true; changed.transfer = false;
            changed.reversePrepare = false; changed.reverseOverlap = true; changed.reverseFill = true; changed.reverseReach = .2f;
            var tab = new LightmapTransferTool();
            tab.OnActivate(new UvToolContext(), new UvCanvasView());
            try
            {
                tab.UseSettings(UvTransferPipelineSettings.Read(changed.Json()));
                Assert.AreEqual(changed.Json(), tab.CurrentSettings().Json());
            }
            finally { tab.OnDeactivate(); }
        }

        [TestCase("-1")] [TestCase("0")]
        public void ASearchDistanceNoRunWouldTakeIsReadAsTheDefault(string saved)
            => Assert.AreEqual(.05f, UvTransferPipelineSettings.Read("{\"reverseReach\":" + saved + "}").reverseReach);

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

        // Align to 4×4 blocks is gone from the tab, where it aligned islands to no block of the lightmap: a model saved
        // with it on must not go on paying for it with no way to switch it off.
        [Test]
        public void TheBlockAlignmentOfAnOlderFileIsReadAndNotUsed()
        {
            var context = new UvToolContext();
            UvTransferPipelineSettings.Read("{\"density\":20,\"blockAlign\":true}").ApplyTo(context);
            Assert.AreEqual(20f, context.LightmapDensity);
            Assert.IsFalse(context.XatlasBlockAlign);
        }

        [Test]
        public void WhatStandsOutsideFineTuningDoesNotCountAsAChangeOfIt()
        {
            var now = UvTransferPipelineSettings.Defaults();
            now.density = 35f; now.atlasPerMesh = !now.atlasPerMesh; now.cutJunctions = true;
            now.reversePrepare = false; now.reverseOverlap = true; now.reverseFill = true; now.reverseReach = .2f;
            Assert.AreEqual(now.Json(), UvTransferPipelineSettings.Defaults().WithShownFrom(now).Json());
            Assert.AreEqual(1, now.Experimental);
            now.oversample = 1;
            Assert.AreNotEqual(now.Json(), UvTransferPipelineSettings.Defaults().WithShownFrom(now).Json());
        }

        // A sweep of the Diagnostics tab runs in the window's context with settings of its own, also behind this tab.
        [Test]
        public void TheTabNeitherTakesNorGivesSettingsWhileASweepHasThem()
        {
            var crate = new GameObject("Crate");
            try
            {
                var context = new UvToolContext();
                var tab = new LightmapTransferTool();
                tab.OnActivate(context, new UvCanvasView());
                context.LightmapDensity = 35f;
                tab.OnDeactivate();

                context.SettingsLent = true;
                context.LightmapDensity = 3f;
                context.LodGroup = crate.AddComponent<LODGroup>();
                tab.OnActivate(context, new UvCanvasView());
                Assert.AreEqual(3f, context.LightmapDensity, "the sweep's stay");
                tab.OnDeactivate();

                context.SettingsLent = false;
                tab.OnActivate(context, new UvCanvasView());
                Assert.AreEqual(35f, context.LightmapDensity, "the person's come back with the next model, not the sweep's");
                tab.OnDeactivate();
            }
            finally { UnityEngine.Object.DestroyImmediate(crate); }
        }

        [Test]
        public void TheTabSaysWhereItsSettingsAreKept()
        {
            StringAssert.Contains("this model's", UvTransferWorkflow.SettingsPlaceWords(true, "Crate_uv2data.asset"));
            StringAssert.Contains("at the next save, in Crate_uv2data.asset", UvTransferWorkflow.SettingsPlaceWords(false, "Crate_uv2data.asset"));
            StringAssert.Contains("on this computer", UvTransferWorkflow.SettingsPlaceWords(false, null));
        }

        [Test]
        public void AButtonThatWaitsForTheRunNamesItAndSaysWhereToCancelIt()
        {
            Assert.AreEqual("Wait for \"Reverse UV\" to finish, or cancel it at the bottom of the window.", UvTransferWorkflow.WaitForRun("Reverse UV", true));
            Assert.AreEqual("Wait for \"Reverse UV\" to finish.", UvTransferWorkflow.WaitForRun("Reverse UV", false), "No Cancel is promised while there is none");
            Assert.AreEqual("Wait for the run to finish.", UvTransferWorkflow.WaitForRun(null, false));
        }
    }
}
