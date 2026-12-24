using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class CleanupSceneTests
    {
        readonly List<Object> created = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in created) if (o != null) Object.DestroyImmediate(o);
            created.Clear();
        }

        GameObject Child(Transform root, string name)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(root, false);
            return go;
        }

        [Test]
        public void ScanFindsALodTheGroupDoesNotUseAndBadNames()
        {
            var root = new GameObject("Crate_LOD0");
            created.Add(root);
            var lod0 = Child(root.transform, "Crate_LOD0");
            var lod1 = Child(root.transform, "Crate_LOD1");
            var dotted = Child(root.transform, "Lid.001");
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(0.5f, new[] { lod0.GetComponent<Renderer>() }) });
            var issues = new List<CleanupScene.Issue>();

            CleanupScene.Scan(root.transform, group, issues);

            Assert.IsTrue(issues.Any(i => i.kind == CleanupScene.Issue.Kind.OrphanedLod && i.gameObject == lod1));
            Assert.IsTrue(issues.Any(i => i.kind == CleanupScene.Issue.Kind.LodGroupMismatch && i.gameObject == root));
            Assert.IsTrue(issues.Any(i => i.kind == CleanupScene.Issue.Kind.InvalidRootName && i.gameObject == root));
            Assert.IsTrue(issues.Any(i => i.kind == CleanupScene.Issue.Kind.InvalidChars && i.gameObject == dotted));
        }

        [Test]
        public void AMissingLodSaysThatFixPutsItIntoItsLevelAndStaysWithoutItsTick()
        {
            var root = new GameObject("Crate");
            created.Add(root);
            var lod0 = Child(root.transform, "Crate_LOD0");
            var lod1 = Child(root.transform, "Crate_LOD1");
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(0.5f, new[] { lod0.GetComponent<Renderer>() }) });
            var issues = new List<CleanupScene.Issue>();
            CleanupScene.Scan(root.transform, group, issues);
            int orphan = issues.FindIndex(i => i.kind == CleanupScene.Issue.Kind.OrphanedLod);
            Assert.IsTrue(issues[orphan].LeftOut, "deleting it waits for a tick");
            Assert.AreEqual("Crate_LOD1: in no level of the LODGroup, so it is drawn at every distance. " +
                "Fix puts it into its level with the LODGroup's own line, and deletes it only with a tick here.", CleanupFindings.Line(issues[orphan]));
            CleanupScene.Fix(CleanupFindings.Taken(issues), go => go, group);

            Assert.IsTrue(lod1 != null, "a line without its tick is left alone");
            Assert.AreEqual(2, group.lodCount, "the LODGroup's own line puts the object into the level its name says");
            CollectionAssert.AreEqual(new[] { lod1.GetComponent<Renderer>() }, group.GetLODs()[1].renderers);
        }

        [Test]
        public void ALodTheGroupHasNoMeshForGoesIntoItsLevelAndACopyOfAShownOneIsDeleted()
        {
            var root = new GameObject("Crate");
            created.Add(root);
            var lod0 = Child(root.transform, "Crate_LOD0").GetComponent<Renderer>();
            var lod1 = Child(root.transform, "Crate_LOD1").GetComponent<Renderer>();
            var added = Child(root.transform, "Crate_LOD2").GetComponent<Renderer>();
            added.enabled = false;
            var copy = Child(root.transform, "Crate_LOD1");
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(0.5f, new[] { lod0 }), new LOD(0.1f, new[] { lod1 }) });
            var issues = new List<CleanupScene.Issue>();
            CleanupScene.Scan(root.transform, group, issues);
            int extra = issues.FindIndex(i => i.gameObject == copy);
            Assert.AreEqual("deletes it only with a tick here", issues[extra].repair);
            Assert.IsTrue(issues[extra].LeftOut, "nothing is deleted without the user's tick");
            var ticked = issues[extra];
            ticked.LeftOut = false;
            issues[extra] = ticked;

            CleanupScene.Fix(CleanupFindings.Taken(issues), go => go, group);

            Assert.IsTrue(added != null, "the new level had no tick and is not deleted");
            Assert.IsTrue(copy == null, "the group shows a Crate_LOD1 already");
            Assert.AreEqual(3, group.lodCount);
            CollectionAssert.AreEqual(new[] { added }, group.GetLODs()[2].renderers);
            Assert.IsTrue(added.enabled, "switched off the model would be gone at LOD2");
        }

        [Test]
        public void APartLeftOutForItsFewerLodsIsNoMismatch()
        {
            var root = new GameObject("Bench");
            created.Add(root);
            var lods = new LOD[3];
            for (int i = 0; i < lods.Length; i++)
                lods[i] = new LOD(0.5f / (i + 1), new[] { Child(root.transform, "Frame_LOD" + i).GetComponent<Renderer>() });
            Child(root.transform, "Slat_LOD0");
            Child(root.transform, "Slat_LOD1").GetComponent<Renderer>().enabled = false;
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(lods);
            var issues = new List<CleanupScene.Issue>();

            CleanupScene.Scan(root.transform, group, issues);

            Assert.AreEqual(2, issues.Count, "the two slats alone, each in no level");
            Assert.IsTrue(issues.All(i => i.kind == CleanupScene.Issue.Kind.OrphanedLod && i.repair == null));
            Assert.IsTrue(CleanupScene.LodsMatchNames(group));
        }

        [Test]
        public void TheLevelsAreFilledAsTheLineSaysAlsoWhenTheSameFixNamesLod0()
        {
            var root = new GameObject("Bench");
            created.Add(root);
            var body = Child(root.transform, "Body");
            var frame = Enumerable.Range(0, 3).Select(i => Child(root.transform, "Frame_LOD" + i).GetComponent<Renderer>()).ToArray();
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[]
            {
                new LOD(0.5f, new[] { body.GetComponent<Renderer>() }), new LOD(0.3f, new Renderer[0]), new LOD(0.1f, new Renderer[0]),
            });
            var issues = new List<CleanupScene.Issue>();
            CleanupScene.Scan(root.transform, group, issues);
            StringAssert.Contains("3 levels by the names", issues.Single(i => i.kind == CleanupScene.Issue.Kind.LodGroupMismatch).description);

            CleanupScene.Fix(CleanupFindings.Taken(issues), go => go, group);

            Assert.AreEqual("Body_LOD0", body.name);
            var lods = group.GetLODs();
            CollectionAssert.AreEquivalent(new[] { body.GetComponent<Renderer>(), frame[0] }, lods[0].renderers);
            CollectionAssert.AreEqual(new[] { frame[1] }, lods[1].renderers);
            CollectionAssert.AreEqual(new[] { frame[2] }, lods[2].renderers);
        }

        [Test]
        public void APartBesideAnotherModelsPartOfItsNameIsNotDeleted()
        {
            var root = new GameObject("Set");
            created.Add(root);
            var placed = new GameObject("Lamp", typeof(LODGroup));
            placed.transform.SetParent(root.transform, false);
            var shown = Child(placed.transform, "Body_LOD0");
            Child(root.transform, "Body_LOD0");
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(0.5f, new[] { shown.GetComponent<Renderer>() }) });
            var issues = new List<CleanupScene.Issue>();

            CleanupScene.Scan(root.transform, group, issues);

            Assert.IsNull(issues.Single(i => i.kind == CleanupScene.Issue.Kind.OrphanedLod).repair, "the lamp's Body is another part");
        }

        [Test]
        public void TheRootsOwnMeshAsLod0IsNoFaultAndStaysThere()
        {
            var root = GameObject.CreatePrimitive(PrimitiveType.Cube);
            created.Add(root);
            root.name = "Crate";
            var lod1 = Child(root.transform, "Crate_LOD1");
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(0.5f, new[] { root.GetComponent<Renderer>() }), new LOD(0.1f, new[] { lod1.GetComponent<Renderer>() }) });
            var issues = new List<CleanupScene.Issue>();
            CleanupScene.Scan(root.transform, group, issues);
            Assert.IsEmpty(issues);

            // A level more by the names: the fix adds it and leaves LOD0 what it shows.
            var lod2 = Child(root.transform, "Crate_LOD2");
            CleanupScene.Scan(root.transform, group, issues);
            CleanupScene.Fix(issues.Where(i => i.kind == CleanupScene.Issue.Kind.LodGroupMismatch).ToList(), go => go, group);

            Assert.AreEqual("Crate", root.name);
            Assert.AreEqual(3, group.lodCount);
            CollectionAssert.AreEqual(new[] { root.GetComponent<Renderer>() }, group.GetLODs()[0].renderers);
            CollectionAssert.AreEqual(new[] { lod2.GetComponent<Renderer>() }, group.GetLODs()[2].renderers);
        }

        [Test]
        public void ALod0WithoutItsEndingIsNoReasonToFillTheLevelsAgain()
        {
            var root = new GameObject("Crate");
            created.Add(root);
            var lod0 = Child(root.transform, "Crate");
            var lod1 = Child(root.transform, "Crate_LOD1");
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(0.5f, new[] { lod0.GetComponent<Renderer>() }), new LOD(0.1f, new[] { lod1.GetComponent<Renderer>() }) });
            var issues = new List<CleanupScene.Issue>();

            CleanupScene.Scan(root.transform, group, issues);

            Assert.AreEqual(CleanupScene.Issue.Kind.MissingLod0Suffix, issues.Single().kind);
            CleanupScene.Fix(issues, go => go, group);
            Assert.AreEqual("Crate_LOD0", lod0.name);
            CollectionAssert.AreEqual(new[] { lod0.GetComponent<Renderer>() }, group.GetLODs()[0].renderers);
        }

        [Test]
        public void ANumberNoObjectHasIsNoFaultClosedUpOrAsAnEmptyLevel()
        {
            var root = new GameObject("Crate");
            created.Add(root);
            var lod0 = new[] { Child(root.transform, "Crate_LOD0").GetComponent<Renderer>() };
            var lod2 = new[] { Child(root.transform, "Crate_LOD2").GetComponent<Renderer>() };
            var group = root.AddComponent<LODGroup>();
            var issues = new List<CleanupScene.Issue>();

            group.SetLODs(new[] { new LOD(0.5f, lod0), new LOD(0.1f, lod2) });
            CleanupScene.Scan(root.transform, group, issues);
            group.SetLODs(new[] { new LOD(0.5f, lod0), new LOD(0.3f, new Renderer[0]), new LOD(0.1f, lod2) });
            CleanupScene.Scan(root.transform, group, issues);

            Assert.IsEmpty(issues);
        }

        [Test]
        public void APartTheGroupShowsNothingOfIsNotDeleted()
        {
            var root = new GameObject("Bench");
            created.Add(root);
            var frame = Child(root.transform, "Frame_LOD0");
            var slat = Child(root.transform, "Slat_LOD0");
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(0.5f, new[] { frame.GetComponent<Renderer>() }) });
            var issues = new List<CleanupScene.Issue>();

            CleanupScene.Scan(root.transform, group, issues);

            var orphan = issues.Single(i => i.kind == CleanupScene.Issue.Kind.OrphanedLod);
            Assert.AreSame(slat, orphan.gameObject);
            Assert.IsNull(orphan.repair, "it may be all there is of the slat");
        }

        [TestCase("Crate_LOD1.001", "Crate_001_LOD1")]
        [TestCase("Crate-LOD2", "Crate_LOD2")]
        [TestCase("Lid.001", "Lid_001")]
        public void ACleanedNameStillSaysItsLevel(string name, string expected)
            => Assert.AreEqual(expected, MeshHygieneUtility.SanitizeNodeName(name));

        [TestCase("Crate (1)", "Crate")]
        [TestCase("Crate (12)", "Crate")]
        [TestCase("Crate (red)", "Crate (red)")]
        [TestCase("Crate ()", "Crate ()")]
        [TestCase("Crate(1)", "Crate(1)")]
        [TestCase("Crate", "Crate")]
        public void OnlyTheNumberUnityGivesACopyIsNoPartOfTheName(string name, string expected)
            => Assert.AreEqual(expected, CleanupScene.WithoutCopyNumber(name));

        [Test]
        public void ASecondCopyInTheSceneHasNoBadName()
        {
            var root = new GameObject("Crate (1)");
            created.Add(root);
            var dotted = Child(root.transform, "Lid.001");
            var issues = new List<CleanupScene.Issue>();

            CleanupScene.Scan(root.transform, null, issues);

            Assert.AreEqual(1, issues.Count);
            Assert.AreSame(dotted, issues[0].gameObject);
            Assert.AreEqual("renames it to Lid_001", issues[0].repair);
        }

        [Test]
        public void ScanWithoutLodGroupChecksOnlyNamesAndCollider()
        {
            var root = new GameObject("Crate_LOD0");
            created.Add(root);
            Child(root.transform, "Crate_LOD1");
            var issues = new List<CleanupScene.Issue>();

            CleanupScene.Scan(root.transform, null, issues);

            Assert.IsEmpty(issues);
        }

        [Test]
        public void FixStripsTheRootSuffix()
        {
            var root = new GameObject("Crate_LOD0");
            created.Add(root);
            var lod0 = Child(root.transform, "Crate_LOD0");
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(0.5f, new[] { lod0.GetComponent<Renderer>() }) });
            var issues = new List<CleanupScene.Issue>();
            CleanupScene.Scan(root.transform, group, issues);

            bool changed = CleanupScene.Fix(issues, go => go, group);

            Assert.IsTrue(changed);
            Assert.AreEqual("Crate", root.name);
        }
    }
}
