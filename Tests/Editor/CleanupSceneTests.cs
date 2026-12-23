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
        public void AnObjectInNoLevelSaysThatFixDeletesItAndStaysWithoutItsTick()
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
            Assert.AreEqual("deletes it", issues[orphan].repair);

            var left = issues[orphan];
            left.leftOut = true;
            issues[orphan] = left;
            CleanupScene.Fix(CleanupFindings.Taken(issues), go => go, group);

            Assert.IsTrue(lod1 != null, "a line without its tick is left alone");
            Assert.AreEqual(2, group.lodCount, "the LODGroup's own line puts the object into the level its name says");
            CollectionAssert.AreEqual(new[] { lod1.GetComponent<Renderer>() }, group.GetLODs()[1].renderers);
        }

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
