using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    // What a line of the Cleanup tab says, what its tick does, and what the tab holds of the model shown before.
    public sealed class CleanupFindingsTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        readonly List<Object> created = new List<Object>();
        string folder;

        static object Get(object target, string field) => target.GetType().GetField(field, Private).GetValue(target);
        static object Call(object target, string method, params object[] args) => target.GetType().GetMethod(method, Private).Invoke(target, args);

        [TearDown]
        public void TearDown()
        {
            foreach (var o in created) if (o != null) Object.DestroyImmediate(o);
            created.Clear();
            if (folder != null) AssetDatabase.DeleteAsset(folder);
            folder = null;
        }

        static CleanupScene.Issue Finding(GameObject go, string description, string repair)
            => new CleanupScene.Issue { kind = CleanupScene.Issue.Kind.InvalidChars, gameObject = go, description = description, repair = repair };

        GameObject New(string name)
        {
            var go = new GameObject(name);
            created.Add(go);
            return go;
        }

        MeshEntry Entry(string name, bool lightmapUv)
        {
            var mesh = new Mesh { name = name, vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };
            created.Add(mesh);
            mesh.uv = new[] { Vector2.zero, Vector2.right, Vector2.up };
            if (lightmapUv) mesh.uv2 = new[] { Vector2.zero, Vector2.right, Vector2.up };
            var go = New(name);
            var filter = go.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            return new MeshEntry { renderer = go.AddComponent<MeshRenderer>(), meshFilter = filter, originalMesh = mesh, fbxMesh = mesh };
        }

        [Test]
        public void ALineSaysWhatFixDoesAndOneWithoutARepairPromisesNone()
        {
            var go = New("Lid");

            Assert.AreEqual("Lid: a copy. Fix deletes it.", CleanupFindings.Line(Finding(go, "Lid: a copy", "deletes it")));
            Assert.AreEqual("Lid: slot 0 has no material.", CleanupFindings.Line(Finding(go, "Lid: slot 0 has no material", null)));
        }

        [Test]
        public void FixTakesOnlyTheTickedLinesWithARepair()
        {
            var ticked = Finding(New("A"), "A", "deletes it");
            var unticked = Finding(New("B"), "B", "deletes it");
            unticked.LeftOut = true;
            var noRepair = Finding(New("C"), "C", null);

            CollectionAssert.AreEqual(new[] { "A" }, CleanupFindings.Taken(new List<CleanupScene.Issue> { ticked, unticked, noRepair }).Select(f => f.description));
            Assert.IsFalse(CleanupFindings.AnyTaken(new List<CleanupScene.Issue> { unticked, noRepair }), "Fix is not offered when no ticked line has a repair");
            Assert.IsFalse(CleanupFindings.AnyTaken<CleanupScene.Issue>(null));
        }

        [Test]
        public void ACheckAfterAFixKeepsWhatWasLeftOutAndCountsWhatStayed()
        {
            var renamed = New("Old");
            var other = New("Other");
            var leftOut = Finding(renamed, "Old: the name", "renames it");
            leftOut.LeftOut = true;
            var before = new List<CleanupScene.Issue> { leftOut, Finding(other, "Other", "renames it") };
            renamed.name = "New";
            var after = new List<CleanupScene.Issue> { Finding(renamed, "New: the name", "renames it"), Finding(other, "Other", "renames it") };

            CleanupFindings.KeepLeftOut(before, after);

            Assert.IsTrue(after[0].LeftOut, "the line of the same object, whatever its name is now");
            Assert.IsFalse(after[1].LeftOut);
            Assert.AreEqual(1, CleanupFindings.Stayed(CleanupFindings.Taken(before), after));
            Assert.AreEqual(0, CleanupFindings.Stayed(CleanupFindings.Taken(before), new List<CleanupScene.Issue>()));
        }

        [Test]
        public void ATickSetOnADeletionStaysAndALineWithoutARepairGivesNone()
        {
            var ticked = New("Copy");
            var bare = New("Slat");
            var before = new List<CleanupScene.Issue> { Finding(ticked, "Copy", "deletes it"), Finding(bare, "Slat", null) };
            // The check gives a deletion no tick of its own.
            var deletion = Finding(ticked, "Copy", "deletes it");
            var newDeletion = Finding(bare, "Slat", "deletes it");
            deletion.LeftOut = newDeletion.LeftOut = true;
            var after = new List<CleanupScene.Issue> { deletion, newDeletion };

            CleanupFindings.KeepLeftOut(before, after);

            Assert.IsFalse(after[0].LeftOut, "the user ticked it");
            Assert.IsTrue(after[1].LeftOut, "it had no tick to set before");
        }

        [Test]
        public void AFixThatMendedEverythingSaysNothing()
        {
            Assert.IsNull(CleanupTool.StayedWords(0));
            Assert.IsNull(CleanupTool.StayedOnInstanceWords(0, "Crate.prefab"));
            StringAssert.StartsWith("1 line stays", CleanupTool.StayedWords(1));
            StringAssert.Contains("Crate.prefab", CleanupTool.StayedOnInstanceWords(2, "Crate.prefab"));
            StringAssert.Contains("Choose Instance", CleanupTool.StayedOnInstanceWords(2, "Crate.prefab"));
        }

        [Test]
        public void AChannelRemovedFromSeveralMeshesIsNamedOnce()
        {
            Assert.AreEqual("UV1 from 2 meshes, normals from 1 mesh", CleanupTool.InMeshes(new[] { "UV1", "normals", "UV1" }, "from"));
            Assert.IsNull(CleanupTool.InMeshes(new string[0], "from"));
        }

        [Test]
        public void OnlyAChangedCopyOfAFilesMeshIsNotSaved()
        {
            var clean = Entry("Clean", false);
            var changed = Entry("Changed", false);
            changed.sceneEditMesh = Object.Instantiate(changed.fbxMesh);
            created.Add(changed.sceneEditMesh);

            Assert.AreEqual(0, CleanupTool.UnsavedMeshes(null));
            Assert.AreEqual(0, CleanupTool.UnsavedMeshes(new List<MeshEntry> { clean, null }));
            Assert.AreEqual(1, CleanupTool.UnsavedMeshes(new List<MeshEntry> { clean, changed }));
        }

        // A save writes the new UV2 with the mesh it was made on: a fix made meanwhile would not be in the file.
        [Test]
        public void MeshesWaitForNewUv2ToBeSaved()
        {
            var clean = Entry("Clean", lightmapUv: false);
            var packed = Entry("Packed", lightmapUv: false);
            packed.repackedMesh = clean.originalMesh;
            var transferred = Entry("Transferred", lightmapUv: false);
            transferred.transferredMesh = clean.originalMesh;

            Assert.IsNull(CleanupTool.NewUv2Held(null));
            Assert.IsNull(CleanupTool.NewUv2Held(new List<MeshEntry> { clean, null }));
            string held = CleanupTool.NewUv2Held(new List<MeshEntry> { clean, packed });
            StringAssert.StartsWith("The model has new UV2 that is not saved", held);
            Assert.AreEqual(held, CleanupTool.NewUv2Held(new List<MeshEntry> { transferred }));

            var tool = new CleanupTool();
            typeof(CleanupTool).GetField("newUv2Held", Private).SetValue(tool, held);
            var row = new UiCheck { Fixable = true, Found = 1, Run = UiCheckRun.NotChecked };
            Assert.IsNull(Call(tool, "MeshFixKeptBy", row), "a check changes nothing");
            row.Run = UiCheckRun.Checked;
            Assert.AreEqual(held, Call(tool, "MeshFixKeptBy", row));
        }

        [TestCase(CleanupMaterials.Issue.Kind.DuplicateSlot, "joins the two slots", false, true)]
        [TestCase(CleanupMaterials.Issue.Kind.DuplicateSlot, null, false, false)]
        [TestCase(CleanupMaterials.Issue.Kind.DuplicateSlot, "joins the two slots", true, false)]
        [TestCase(CleanupMaterials.Issue.Kind.ExtraSlot, "removes the slot", false, false)]
        public void OnlyJoinedSlotsChangeAMesh(object kind, string repair, bool leftOut, bool joins)
            => Assert.AreEqual(joins, CleanupTool.JoinsSlots(new List<CleanupMaterials.Issue>
            {
                new CleanupMaterials.Issue { kind = (CleanupMaterials.Issue.Kind)kind, repair = repair, LeftOut = leftOut },
            }));

        [Test]
        public void TheWantedChannelsAreThoseOfTheModelShown()
        {
            var context = new UvToolContext { StandaloneMesh = true };
            context.MeshEntries.Add(Entry("Plain", lightmapUv: false));
            var tool = new CleanupTool();
            tool.OnActivate(context, null);
            Call(tool, "ScanMesh");
            var wanted = (bool[])Get(tool, "ensureUv");
            Assert.IsTrue(wanted[0]);
            Assert.IsFalse(wanted[1]);

            context.MeshEntries.Clear();
            context.MeshEntries.Add(Entry("Lightmapped", lightmapUv: true));
            tool.OnRefresh();
            Call(tool, "ScanMesh");

            Assert.IsTrue(wanted[1], "the next model's lightmap UVs are not offered for removal because the last one had none");
            tool.OnDeactivate();
        }

        [Test]
        public void CheckModelRunsEveryCheckAndOpensWhereItFoundSomething()
        {
            const string meshFold = "Cleanup.MeshData", importFold = "Cleanup.ImportSettings";
            bool meshWasOpen = UiFolds.Get(meshFold, false), importWasOpen = UiFolds.Get(importFold, false);
            var tool = OnTriangle(out _);
            try
            {
                UiFolds.Set(meshFold, false);
                UiFolds.Set(importFold, false);
                Assert.IsFalse(EveryCheckRan(tool));

                Call(tool, "StartCheckModel");
                RunJob(tool);

                Assert.IsTrue(EveryCheckRan(tool));
                var (state, words) = tool.Verdict();
                Assert.AreNotEqual(UiState.Ok, state, "a lone triangle has open edges: " + words);
                Assert.IsTrue(UiFolds.Get(meshFold, false), "the fold with a finding opens");
                Assert.IsFalse(UiFolds.Get(importFold, true), "the fold without one stays as it was");
            }
            finally
            {
                UiFolds.Set(meshFold, meshWasOpen);
                UiFolds.Set(importFold, importWasOpen);
                tool.OnDeactivate();
            }
        }

        [Test]
        public void ARunOfCheckModelCutShortHasNoVerdictOfTheRunBefore()
        {
            var tool = OnTriangle(out _);
            CheckAll(tool);
            Assert.IsTrue(EveryCheckRan(tool));

            var steps = (System.Collections.IEnumerator)Call(tool, "CheckObjectSteps");
            steps.MoveNext();

            Assert.IsFalse(EveryCheckRan(tool));
            tool.OnDeactivate();
        }

        [Test]
        public void AModelChangedWhileAnotherTabWasShownHasNoVerdict()
        {
            var tool = OnTriangle(out var context);
            CheckAll(tool);

            tool.OnDeactivate();
            tool.OnActivate(context, null);
            Assert.IsTrue(EveryCheckRan(tool), "nothing changed: the results are kept");

            tool.OnDeactivate();
            context.ClearAllCaches();
            tool.OnActivate(context, null);
            Assert.IsFalse(EveryCheckRan(tool));
            tool.OnDeactivate();
        }

        [Test]
        public void AFixThatChangesTheLevelsLeavesTheMeshesToBeCheckedAgain()
        {
            var root = New("Crate");
            var group = root.AddComponent<LODGroup>();
            var full = Entry("Crate_LOD0", false);
            var outside = Entry("Crate_LOD1", false);
            foreach (var entry in new[] { full, outside }) entry.renderer.transform.SetParent(root.transform, false);
            group.SetLODs(new[] { new LOD(.5f, new[] { full.renderer }) });
            var context = new UvToolContext();
            context.Refresh(group);
            var tool = new CleanupTool();
            tool.OnActivate(context, null);
            CheckAll(tool);
            Assert.IsTrue(((List<CleanupScene.Issue>)Get(tool, "sceneIssues")).Any(i => i.repair != null && !i.LeftOut), "the object outside the levels is found");

            Call(tool, "FixScene");

            Assert.IsFalse(EveryCheckRan(tool), "a mesh that is in the levels now was never read");
            tool.OnDeactivate();
        }

        [Test]
        public void TheVerdictPromisesNoCheckThatDidNotTakePlace()
        {
            Assert.AreEqual((UiState.Ok, "Nothing wrong found."), CleanupTool.Verdict(0, 0, false, 0));
            var (state, words) = CleanupTool.Verdict(2, 1, false, 0);
            Assert.AreEqual(UiState.Error, state);
            StringAssert.StartsWith("2 errors, 1 observation.", words);
            (state, words) = CleanupTool.Verdict(0, 3, false, 0);
            Assert.AreEqual(UiState.Warning, state);
            StringAssert.StartsWith("No errors, 3 observations", words);

            (state, words) = CleanupTool.Verdict(0, 0, true, 0);
            Assert.AreEqual(UiState.Skipped, state, "only skinned meshes, or empty levels");
            StringAssert.Contains("had no mesh to read", words);
            (state, words) = CleanupTool.Verdict(0, 0, false, 1);
            Assert.AreEqual(UiState.Warning, state);
            StringAssert.Contains("1 mesh could not be read", words);
        }

        // The canvas and the settings write 1,200 whatever the system's language: the tab beside them does too.
        [Test]
        public void NumbersAreWrittenAlikeOnEveryComputer()
        {
            var culture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("ru-RU");
                StringAssert.Contains("1,200 meshes could not be read", CleanupTool.Verdict(0, 0, false, 1200).words);
                StringAssert.Contains("and 1,190 more", CleanupTool.ImportQuestion(Enumerable.Range(0, 1200).Select(i => $"Assets/Part{i}.fbx").ToArray()));
            }
            finally { CultureInfo.CurrentCulture = culture; }
        }

        [Test]
        public void TheSaveNoteSaysThatOnlyTheFbxKeepsAFixedMesh()
        {
            StringAssert.StartsWith("Saves what is on this model's meshes into its FBX. Only this keeps a mesh fixed here", ((IUvToolSave)new CleanupTool()).SaveNote);
        }

        CleanupTool OnTriangle(out UvToolContext context)
        {
            context = new UvToolContext { StandaloneMesh = true };
            context.MeshEntries.Add(Entry("Plain", lightmapUv: false));
            var tool = new CleanupTool();
            tool.OnActivate(context, null);
            return tool;
        }

        static bool EveryCheckRan(CleanupTool tool) => (bool)typeof(CleanupTool).GetProperty("EveryCheckRan", Private).GetValue(tool);

        static void CheckAll(CleanupTool tool)
        {
            var steps = (System.Collections.IEnumerator)Call(tool, "CheckObjectSteps");
            while (steps.MoveNext()) { /* each step does its own check */ }
            Call(tool, "ScanMesh");
        }

        static void RunJob(CleanupTool tool) => RunToEnd((UiJob)Get(tool, "meshJob"));

        static void RunToEnd(UiJob job)
        {
            Assert.IsNotNull(job, UiJob.BusyReason);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (job.IsRunning && clock.ElapsedMilliseconds < 60000) { job.Advance(); System.Threading.Thread.Yield(); }
            Assert.IsFalse(job.IsRunning);
        }

        [Test]
        public void AnotherModelDropsTheImportSettingsFound()
        {
            var tool = new CleanupTool();
            var field = typeof(CleanupTool).GetField("importIssues", Private);
            field.SetValue(tool, new List<MeshHygieneUtility.ImportSettingsIssue> { new MeshHygieneUtility.ImportSettingsIssue { assetPath = "Assets/Other.fbx" } });

            tool.OnRefresh();

            Assert.IsNull(field.GetValue(tool), "a Fix would change the file of the model shown before");
        }

        [Test]
        public void ImportDefaultsThatHarmNothingLeaveTheRowOk()
        {
            var harmless = new MeshHygieneUtility.ImportSettingsIssue { assetPath = "Assets/Crate.fbx", description = "Weld Vertices is on. No fault now." };
            var row = CleanupTool.ImportRow(new List<MeshHygieneUtility.ImportSettingsIssue> { harmless });
            Assert.AreEqual(UiState.Ok, UiCheckRow.State(row));
            Assert.AreEqual(UiCheckRow.OkWords, UiCheckRow.StatusText(row));
            Assert.IsFalse(UiCheckRow.OffersFix(row));
            StringAssert.Contains("Weld Vertices", row.StatusTooltip, "what was read is still there to look up");

            var harmful = harmless;
            harmful.isHardIssue = true;
            row = CleanupTool.ImportRow(new List<MeshHygieneUtility.ImportSettingsIssue> { harmless, harmful });
            Assert.AreEqual(1, row.Found);
            Assert.IsTrue(UiCheckRow.OffersFix(row));
        }

        [Test]
        public void TheFixOfImportSettingsAsksWithTheFilesItChanges()
        {
            string question = CleanupTool.ImportQuestion(new[] { "Assets/Props/Crate.fbx", "Assets/Props/Barrel.fbx" });
            StringAssert.Contains("Crate.fbx\nBarrel.fbx", question);
            StringAssert.Contains("Undo does not bring the settings back", question);
            question = CleanupTool.ImportQuestion(Enumerable.Range(0, 12).Select(i => $"Assets/Part{i}.fbx").ToArray());
            StringAssert.Contains("Part9.fbx\nand 2 more", question);
            StringAssert.DoesNotContain("Part10.fbx", question);
        }

        [Test]
        public void UnitysImportDefaultsAreAnErrorOnlyWithLightmapUvsToLose()
        {
            folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", "__MeshLabCleanupFindings_" + System.Guid.NewGuid().ToString("N")));
            string path = folder + "/Triangle.obj";
            File.WriteAllText(path, "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            importer.weldVertices = true;
            importer.isReadable = false;

            var plain = new List<MeshHygieneUtility.ImportSettingsIssue>();
            MeshHygieneUtility.ScanImportSettings(path, plain, hasLightmapUvs: false);
            var withUvs = new List<MeshHygieneUtility.ImportSettingsIssue>();
            MeshHygieneUtility.ScanImportSettings(path, withUvs, hasLightmapUvs: true);

            Assert.IsTrue(plain.Any(i => i.kind == MeshHygieneUtility.ImportSettingsIssue.Kind.WeldVertices));
            Assert.IsFalse(plain.Any(i => i.isHardIssue), "nothing is broken on a model without lightmap UVs");
            Assert.IsTrue(withUvs.All(i => i.isHardIssue));
            StringAssert.Contains("Weld Vertices is on", withUvs.First(i => i.kind == MeshHygieneUtility.ImportSettingsIssue.Kind.WeldVertices).description,
                "the setting has the Inspector's name");

            importer.isReadable = true;
            var readable = new List<MeshHygieneUtility.ImportSettingsIssue>();
            MeshHygieneUtility.ScanImportSettings(path, readable, hasLightmapUvs: true);
            CollectionAssert.AreEqual(readable.Select(i => i.kind), withUvs.Select(i => i.kind), "Read/Write is no matter for the user");
        }

        // The lines of Mesh Attributes are made when the meshes are read, not as they are drawn.
        [Test]
        public void TheLinesOfTheChannelsFollowTheMeshes()
        {
            var tool = OnTriangle(out var context);
            context.MeshEntries.Add(Entry("Mapped", lightmapUv: true));
            List<string> Lines(string list) => ((List<(GUIContent name, GUIContent words)>)Get(Get(tool, list), "lines")).Select(l => l.name.text + ": " + l.words.text).ToList();

            Call(tool, "ScanMesh");
            CollectionAssert.AreEqual(new[] { "Plain: UV0", "Mapped: UV0, UV1" }, Lines("channelLines"));
            Assert.IsTrue((bool)Get(tool, "changesStale"));
            Call(tool, "ListAttributeChanges");
            CollectionAssert.AreEqual(new[] { "Plain: +UV1" }, Lines("changeLines"));
            Assert.AreEqual("UV1 to 1 mesh", Get(tool, "allAdds"));
            Assert.IsNull(Get(tool, "allRemoves"));
            Assert.IsFalse((bool)Get(tool, "changesStale"));

            var steps = (IEnumerator<float>)Call(tool, "FixApplyAttributes");
            while (steps.MoveNext()) { /* a mesh a step */ }
            CollectionAssert.AreEqual(new[] { "Plain: UV0, UV1", "Mapped: UV0, UV1" }, Lines("channelLines"));
            Assert.IsTrue((bool)Get(tool, "changesStale"));
            Call(tool, "ListAttributeChanges");
            Assert.IsEmpty(Lines("changeLines"));
            Assert.IsNull(Get(tool, "allAdds"));
        }

        [Test]
        public void ALongListWithTicksShowsItsFirstLinesUntilAskedForAll()
        {
            var tool = new CleanupTool();
            int Shown(string list, int count) => (int)typeof(CleanupTool).GetMethod("LinesShown", Private).Invoke(tool, new object[] { list, count });
            Assert.AreEqual(7, Shown("a", 7), "one model's list is whole");
            Assert.AreEqual(20, Shown("a", 3000));

            ((HashSet<string>)Get(tool, "wholeLists")).Add("a");

            Assert.AreEqual(3000, Shown("a", 3000));
            Assert.AreEqual(20, Shown("b", 3000), "each list for itself");
        }

        // Every file of the model in one job: stopped before its import it leaves the files alone, and run it imports them all.
        [Test]
        public void TheFilesAreImportedAgainByOneJob()
        {
            folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", "__MeshLabCleanupImport_" + System.Guid.NewGuid().ToString("N")));
            var paths = new[] { folder + "/One.obj", folder + "/Two.obj" };
            foreach (string path in paths)
            {
                File.WriteAllText(path, "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                importer.weldVertices = true;
                importer.meshCompression = ModelImporterMeshCompression.Low;
                importer.SaveAndReimport();
            }
            bool StillOn(string path)
            {
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                Assert.AreEqual(importer.weldVertices, importer.meshCompression == ModelImporterMeshCompression.Low);
                return importer.weldVertices;
            }
            string Meta(string path) => File.ReadAllText(path + ".meta");
            var before = paths.Select(Meta).ToArray();
            var tool = new CleanupTool();
            tool.OnActivate(new UvToolContext(), null);
            var fix = typeof(CleanupTool).GetMethod("ReimportWithFixedSettings", Private);

            fix.Invoke(tool, new object[] { paths });
            Assert.IsNotNull(UiJob.Current, "The click returns before the files are imported.");
            UiJob.Current.Cancel();
            RunToEnd(UiJob.Current);
            Assert.IsTrue(paths.All(StillOn));
            CollectionAssert.AreEqual(before, paths.Select(Meta).ToArray());

            fix.Invoke(tool, new object[] { paths });
            RunToEnd(UiJob.Current);
            Assert.IsFalse(paths.Any(StillOn));
            foreach (string path in paths) StringAssert.Contains("weldVertices: 0", Meta(path));
            tool.OnDeactivate();
        }
    }
}
