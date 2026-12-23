using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class CleanupMaterialsTests
    {
        readonly List<Object> created = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in created) if (o != null) Object.DestroyImmediate(o);
            created.Clear();
        }

        Material NewMaterial(string name)
        {
            var m = new Material(Shader.Find("Hidden/Internal-Colored")) { name = name };
            created.Add(m);
            return m;
        }

        MeshEntry Entry(string name, int lod, string key, int submeshes, Material[] materials)
        {
            var mesh = new Mesh { name = name };
            created.Add(mesh);
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.one };
            mesh.subMeshCount = submeshes;
            for (int s = 0; s < submeshes; s++) mesh.SetTriangles(new[] { 0, 1, 2 + (s % 2) }, s);
            var go = new GameObject(name);
            created.Add(go);
            var filter = go.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = materials;
            return new MeshEntry { renderer = renderer, meshFilter = filter, originalMesh = mesh, lodIndex = lod, meshGroupKey = key };
        }

        [Test]
        public void ScanFindsEmptyExtraDuplicateAndLodMismatch()
        {
            var a = NewMaterial("A");
            var b = NewMaterial("B");
            var lod0 = Entry("Box_LOD0", 0, "Box", 2, new[] { a, b });
            var lod1 = Entry("Box_LOD1", 1, "Box", 2, new[] { null, a, a });
            var issues = new List<CleanupMaterials.Issue>();

            CleanupMaterials.Scan(new[] { lod0, lod1 }, issues);

            var kinds = issues.Where(i => i.renderer == lod1.renderer).Select(i => i.kind).ToList();
            CollectionAssert.Contains(kinds, CleanupMaterials.Issue.Kind.NullSlot);
            CollectionAssert.Contains(kinds, CleanupMaterials.Issue.Kind.MismatchedMaterial);
            CollectionAssert.Contains(kinds, CleanupMaterials.Issue.Kind.ExtraSlot);
            Assert.IsFalse(issues.Any(i => i.renderer == lod0.renderer), "LOD0 with its own materials is clean");
            var empty = issues.First(i => i.kind == CleanupMaterials.Issue.Kind.NullSlot);
            Assert.AreSame(a, empty.suggested, "an empty slot takes LOD0's material of that slot");
        }

        [Test]
        public void AnEmptySlotWithNothingToPutThereOffersNoFix()
        {
            var a = NewMaterial("A");
            var lod0 = Entry("Box_LOD0", 0, "Box", 2, new[] { a, null });
            var lod1 = Entry("Box_LOD1", 1, "Box", 2, new Material[] { null, a });
            var issues = new List<CleanupMaterials.Issue>();

            CleanupMaterials.Scan(new[] { lod0, lod1 }, issues);

            var empty = issues.Single(i => i.renderer == lod0.renderer);
            Assert.AreEqual(CleanupMaterials.Issue.Kind.NullSlot, empty.kind);
            Assert.IsNull(empty.repair, "LOD0 has no other material to take");
            StringAssert.Contains("Inspector", empty.description);
            var filled = issues.Single(i => i.renderer == lod1.renderer);
            Assert.AreEqual(CleanupMaterials.Issue.Kind.NullSlot, filled.kind,
                "an empty slot is one finding, and a slot LOD0 leaves empty is LOD0's alone");
            Assert.AreEqual("puts LOD0's \"A\" there", filled.repair);
        }

        [Test]
        public void OnlyTheTickedSlotsAreJoined()
        {
            var a = NewMaterial("A");
            var b = NewMaterial("B");
            var entry = Entry("Box_LOD0", 0, "Box", 4, new[] { a, a, b, b });
            var issues = new List<CleanupMaterials.Issue>();
            CleanupMaterials.Scan(new[] { entry }, issues);
            Assert.AreEqual(2, issues.Count);
            Assert.IsTrue(issues.All(i => i.kind == CleanupMaterials.Issue.Kind.DuplicateSlot && i.repair != null));
            var left = issues[1];
            left.LeftOut = true;
            issues[1] = left;

            CleanupMaterials.Fix(CleanupFindings.Taken(issues));
            created.Add(entry.meshFilter.sharedMesh);

            CollectionAssert.AreEqual(new[] { a, b, b }, entry.renderer.sharedMaterials);
            Assert.AreEqual(3, entry.meshFilter.sharedMesh.subMeshCount);
            Assert.AreEqual(6, entry.meshFilter.sharedMesh.GetIndexCount(0));

            var after = new List<CleanupMaterials.Issue>();
            CleanupMaterials.Scan(new[] { entry }, after);
            CleanupFindings.KeepLeftOut(issues, after);
            Assert.IsTrue(after.Single().LeftOut, "its slots have other numbers now, and it is still the line without a tick");
        }

        [Test]
        public void EmptySlotsAreNoPairToJoin()
        {
            var a = NewMaterial("A");
            var entry = Entry("Box_LOD0", 0, "Box", 4, new[] { a, null, null, a });
            var issues = new List<CleanupMaterials.Issue>();
            CleanupMaterials.Scan(new[] { entry }, issues);

            CleanupMaterials.Fix(issues.Where(i => i.kind == CleanupMaterials.Issue.Kind.DuplicateSlot).ToList());
            created.Add(entry.meshFilter.sharedMesh);

            var slots = entry.renderer.sharedMaterials;
            Assert.AreEqual(3, slots.Length);
            Assert.AreSame(a, slots[0]);
            Assert.IsTrue(slots[1] == null && slots[2] == null, "two slots with nothing in them share nothing");
        }

        [Test]
        public void FixFillsEmptySlotsAndTrimsExtraSlots()
        {
            var a = NewMaterial("A");
            var b = NewMaterial("B");
            var lod0 = Entry("Box_LOD0", 0, "Box", 2, new[] { a, b });
            var lod1 = Entry("Box_LOD1", 1, "Box", 2, new[] { null, b, a });
            var issues = new List<CleanupMaterials.Issue>();
            CleanupMaterials.Scan(new[] { lod0, lod1 }, issues);

            CleanupMaterials.Fix(issues);

            CollectionAssert.AreEqual(new[] { a, b }, lod1.renderer.sharedMaterials);
        }
    }
}
