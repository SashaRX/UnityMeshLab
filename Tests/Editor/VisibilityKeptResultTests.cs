using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// The Visibility tab's last result kept on disk: one file per set of open scenes, read back whole for those scenes and
    /// no others.
    /// </summary>
    public sealed class VisibilityKeptResultTests
    {
        const string Level = "Assets/Levels/Level_A.unity", Props = "Assets/Levels/Level_A_Props.unity";
        string folder;

        [SetUp]
        public void SetUp() => folder = Path.Combine(Path.GetTempPath(), "MeshLabVisibilityResult_" + Guid.NewGuid().ToString("N"));

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        static VisibilityKeptResult.Kept Result(string scenes)
        {
            var kept = new VisibilityKeptResult.Kept
            {
                when = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc).ToString("o"), scenes = scenes, places = 40,
                settings = new VisibilitySettings { maxDistance = 120f },
            };
            kept.notes.Add("3 door(s) taken as open");
            kept.warnings.Add("1 object(s) left out");
            kept.rows.Add(new VisibilityKeptResult.Row
            {
                id = "GlobalObjectId_V1-2-abc-1-0", name = "Crate", path = "Props/Crate", renderers = new List<string> { "r0", "r1" }, judged = 1,
                state = (int)VisibilityState.Hidden, samples = 32, triangles = 40, tooFar = true, isStatic = true, nearestSeen = -1f,
                centre = new Vector3(1f, 2f, 3f), size = Vector3.one,
            });
            return kept;
        }

        [Test]
        public void AResultIsReadBackAsItWasKept()
        {
            VisibilityKeptResult.Write(folder, Result(Level));

            Assert.IsTrue(VisibilityKeptResult.Exists(folder, Level));
            var back = VisibilityKeptResult.Read(folder, Level);
            Assert.IsNotNull(back);
            Assert.AreEqual(new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc), back.Time.ToUniversalTime());
            Assert.AreEqual(120f, back.settings.maxDistance);
            CollectionAssert.AreEqual(new[] { "3 door(s) taken as open" }, back.notes);
            CollectionAssert.AreEqual(new[] { "1 object(s) left out" }, back.warnings);
            var row = back.rows[0];
            Assert.AreEqual("Crate", row.name);
            CollectionAssert.AreEqual(new[] { "r0", "r1" }, row.renderers);
            Assert.IsTrue(row.tooFar && row.isStatic && !row.underGround);
            Assert.AreEqual(new Vector3(1f, 2f, 3f), row.centre);
        }

        [Test]
        public void ScenesOpenTogetherAreASetWhateverTheirOrder()
        {
            string together = VisibilityKeptResult.Scenes(new List<string> { Props, Level });
            Assert.AreEqual(together, VisibilityKeptResult.Scenes(new List<string> { Level, Props }));
            Assert.IsNull(VisibilityKeptResult.Scenes(new List<string>()));

            VisibilityKeptResult.Write(folder, Result(together));
            Assert.IsNotNull(VisibilityKeptResult.Read(folder, together));
            Assert.IsNull(VisibilityKeptResult.Read(folder, Level), "One scene of the two open alone is another level.");
            Assert.IsFalse(VisibilityKeptResult.Exists(folder, Level));
            Assert.IsFalse(VisibilityKeptResult.Exists(folder, null), "A scene never saved keeps none.");
        }

        [Test]
        public void ADamagedFileGivesNoResultAndIsSetAside()
        {
            Directory.CreateDirectory(folder);
            string path = VisibilityKeptResult.PathFor(folder, Level);
            File.WriteAllText(path, "{\"scenes\": \"" + Level + "\", \"rows\": [{\"name\": \"no id\"}]}");
            Assert.IsNull(VisibilityKeptResult.Read(folder, Level));
            Assert.IsFalse(File.Exists(path));
            Assert.AreEqual(1, Directory.GetFiles(folder).Length, "The damaged file is kept beside.");
        }

        [Test]
        public void AnObjectNoLongerInTheScenesIsLeftOutOfTheResult() =>
            Assert.IsEmpty(VisibilityKeptResult.Results(Result(Level)));
    }
}
