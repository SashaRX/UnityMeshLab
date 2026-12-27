using System.IO;
using System.Linq;
using NUnit.Framework;

namespace SashaRX.MeshLab.Tests
{
    // The marks the editor gives the model postprocessor are files under Library/, so an import worker
    // (Parallel Import) sees them as the editor does.
    public sealed class ImportMarksTests
    {
        readonly string kind = "tests-" + System.Guid.NewGuid().ToString("N");
        readonly ImportMarks marks;

        public ImportMarksTests() => marks = new ImportMarks(kind);

        [TearDown]
        public void Clear() => marks.Clear();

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
    }
}
