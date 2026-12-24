using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // The marks the editor gives the model postprocessor are files under Library/, so an import worker
    // (Parallel Import) sees them as the editor does.
    public sealed class ImportMarksTests
    {
        readonly string kind = "tests-" + System.Guid.NewGuid().ToString("N");
        readonly ImportMarks marks;
        readonly ImportMarks.Entries entries = new ImportMarks.Entries("tests-entries-" + System.Guid.NewGuid().ToString("N"));

        public ImportMarksTests() => marks = new ImportMarks(kind);

        [TearDown]
        public void Clear()
        {
            marks.Clear();
            entries.Clear();
        }

        [Test]
        public void AMarkIsAFileUntilItIsTaken()
        {
            const string path = "Assets/Models/Crate.fbx", other = "Assets/Models/crate.fbx";
            Assert.IsTrue(marks.Add(path));
            Assert.IsFalse(marks.Add(path), "Marked already.");
            Assert.IsTrue(marks.Contains(path));
            Assert.IsFalse(marks.Contains(other), "Paths are told apart as the editor's sets told them.");
            Assert.AreEqual(new[] { path }, Directory.GetFiles(Path.Combine(ImportMarks.Root, kind)).Select(File.ReadAllText).ToArray(),
                "The mark is one file of its kind, holding the path.");
            CollectionAssert.AreEquivalent(new[] { path }, marks.ToList());
            Assert.IsTrue(marks.Remove(path));
            Assert.IsFalse(marks.Remove(path));
            Assert.IsFalse(marks.Contains(path));
            CollectionAssert.IsEmpty(marks.ToList());
        }

        [Test]
        public void EntriesHandedOverComeBackWhole()
        {
            const string path = "Assets/Models/Crate.fbx";
            var entry = new MeshUv2Entry
            {
                meshName = "Crate",
                uv2 = new[] { new Vector2(.1f, .2f), new Vector2(.3f, .4f) },
                vertPositions = new[] { Vector3.one, Vector3.up },
                vertexRemap = new[] { 1, 0 },
                targetUvChannel = 2,
            };
            entries.Set(path, new List<MeshUv2Entry> { entry });
            Assert.IsTrue(entries.ContainsKey(path));
            Assert.IsTrue(entries.TryGetValue(path, out var back));
            var single = back.Single();
            Assert.AreEqual("Crate", single.meshName);
            CollectionAssert.AreEqual(entry.uv2, single.uv2);
            CollectionAssert.AreEqual(entry.vertPositions, single.vertPositions);
            CollectionAssert.AreEqual(entry.vertexRemap, single.vertexRemap);
            Assert.AreEqual(2, single.targetUvChannel);
            Assert.IsFalse(single.HasAuxiliaryUv, "None was handed over; an empty array, as it comes back, is none.");
            Assert.AreEqual(-1, single.auxiliaryTargetUvChannel);
            entries.Set(path, null);
            Assert.IsFalse(entries.TryGetValue(path, out _), "None handed over takes them back.");
        }
    }
}
