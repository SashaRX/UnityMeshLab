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
