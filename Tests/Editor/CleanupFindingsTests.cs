using System.Collections.Generic;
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
        static object Call(object target, string method) => target.GetType().GetMethod(method, Private).Invoke(target, null);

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
        public void CheckModelRunsEveryCheckAndSaysWhatItCameTo()
        {
            var context = new UvToolContext { StandaloneMesh = true };
            context.MeshEntries.Add(Entry("Plain", lightmapUv: false));
            var tool = new CleanupTool();
            tool.OnActivate(context, null);
            Assert.IsFalse((bool)Property(tool, "EveryCheckRan"));

            var steps = (System.Collections.IEnumerator)typeof(CleanupTool).GetMethod("CheckObjectSteps", Private).Invoke(tool, null);
            while (steps.MoveNext()) { }
            Assert.IsFalse((bool)Property(tool, "EveryCheckRan"), "the meshes are not read yet");
            Call(tool, "ScanMesh");
            Assert.IsTrue((bool)Property(tool, "EveryCheckRan"));

            tool.OnRefresh();
            Assert.IsFalse((bool)Property(tool, "EveryCheckRan"), "another model has no verdict of the last one");
            tool.OnDeactivate();

            Assert.AreEqual("Nothing wrong found.", CleanupTool.ModelWords(0, 0));
            StringAssert.Contains("2 errors, 1 observation", CleanupTool.ModelWords(2, 1));
            StringAssert.StartsWith("No errors, 3 observations", CleanupTool.ModelWords(0, 3));
        }

        static object Property(object target, string name) => target.GetType().GetProperty(name, Private).GetValue(target);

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
            Assert.IsFalse(withUvs.Any(i => i.kind == MeshHygieneUtility.ImportSettingsIssue.Kind.NotReadable), "Read/Write is no matter for the user");
        }
    }
}
