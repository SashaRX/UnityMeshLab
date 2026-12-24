using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    // The passes of a change over the files that use a model, against one Rewrite or Drop of a text at a time, and those
    // made ahead of the write. The files stand in a folder of Assets/ that Unity ignores (its name ends in ~).
    public sealed class FileIdPassesTests
    {
        const string Model = "0123456789abcdef0123456789abcdef", Table = "11111111111111111111111111111111",
            Room = "22222222222222222222222222222222", Level = "33333333333333333333333333333333";
        const long Mask = 0x7FFFFFFFFFFFFFFF;
        // The model's objects: one that moves, one that stays, one that leaves.
        const long Leg = 5512345678901234567, LegNow = -8679921383154817045, Top = 4412345678901234567, Lamp = 3312345678901234567;

        string folder;
        bool madeAssets;

        [SetUp]
        public void SetUp()
        {
            madeAssets = !Directory.Exists("Assets");
            folder = "Assets/MeshLabPasses_" + Guid.NewGuid().ToString("N") + "~";
            Directory.CreateDirectory(folder);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(madeAssets ? "Assets" : folder, true);
        }

        void Save(string name, string guid, string text)
        {
            string file = folder + "/" + name;
            File.WriteAllText(file, text);
            File.WriteAllText(file + ".meta", "fileFormatVersion: 2\nguid: " + guid + "\n");
        }

        static string Instance(long id, string of, params long[] objects)
        {
            string text = $"--- !u!1001 &{id}\nPrefabInstance:\n  m_Modification:\n    m_TransformParent: {{fileID: 0}}\n    m_Modifications:\n";
            foreach (long o in objects)
                text += $"    - target: {{fileID: {o}, guid: {of},\n        type: 3}}\n      propertyPath: m_IsActive\n      value: 0\n      objectReference: {{fileID: 0}}\n";
            text += $"  m_SourcePrefab: {{fileID: 100100000, guid: {of}, type: 3}}\n";
            foreach (long o in objects)
                text += $"--- !u!4 &{(id ^ o) & Mask} stripped\nTransform:\n  m_CorrespondingSourceObject: {{fileID: {o}, guid: {of},\n    type: 3}}\n"
                    + $"  m_PrefabInstance: {{fileID: {id}}}\n";
            return text;
        }

        static string Script(long id, params string[] references)
            => $"--- !u!114 &{id}\nMonoBehaviour:\n  m_Text: 'a {{fileID: {Leg}, guid: {Model}, type: 3}}'\n  m_Links:\n"
                + string.Concat(references.Select(r => $"  - {{fileID: {r}}}\n"));

        const string Start = "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n";

        // A prefab of the model, a prefab of that one, and a level holding all three.
        void SaveProject()
        {
            Save("Table.prefab", Table, Start + Instance(700, Model, Leg, Top, Lamp) + Script(10, $"{(700 ^ Leg) & Mask}", $"{(700 ^ Lamp) & Mask}"));
            long legInTable = (700 ^ Leg) & Mask, lampInTable = (700 ^ Lamp) & Mask;
            Save("Room.prefab", Room, Start + Instance(900, Table, legInTable, lampInTable) + Instance(901, Table, legInTable) + Script(11, $"{(901 ^ legInTable) & Mask}"));
            long legInRoom = (900 ^ legInTable) & Mask;
            Save("Level.unity", Level, Start + Instance(1200, Room, legInRoom) + Instance(1201, Table, legInTable, lampInTable) + Instance(1202, Model, Leg, Top)
                + Script(12, $"{(1200 ^ legInRoom) & Mask}", $"{(1201 ^ lampInTable) & Mask}", $"{Leg}, guid: {Model}, type: 3"));
            Save("Other.unity", "44444444444444444444444444444444", Start + Script(13, $"{Leg}, guid: 55555555555555555555555555555555, type: 3"));
        }

        static FileIdRebind.ProjectFiles Files() => FileIdRebind.ProjectFiles.Read(Model, null, CancellationToken.None);

        static readonly Dictionary<long, long> Moved = new Dictionary<long, long> { [Leg] = LegNow };

        static readonly Func<string, HashSet<long>> Nothing = g => new HashSet<long>();

        static Dictionary<string, string> Changed(FileIdRebind.Passes passes) => passes.Changed.ToDictionary(c => c.file, c => c.text);

        // One text after another, one asset at a time, as the change was made before a file's lines were kept.
        static Dictionary<string, string> OneByOne(FileIdRebind.ProjectFiles files, ICollection<long> dropped, IReadOnlyDictionary<long, long> moved)
        {
            var texts = files.Users.ToDictionary(f => f, f => files.Text(f));
            void Through(string guid, ICollection<long> gone, IReadOnlyDictionary<long, long> map)
            {
                foreach (string file in files.Users)
                {
                    if (!texts[file].Contains(guid)) continue;
                    HashSet<long> left = null;
                    Dictionary<long, long> inner = null;
                    texts[file] = gone != null ? FileIdRebind.Drop(texts[file], guid, gone, new FileIdRebind.Dropped(), out left)
                        : FileIdRebind.Rewrite(texts[file], guid, map, out inner);
                    if (file.EndsWith(".prefab") && ((left?.Count ?? 0) > 0 || (inner?.Count ?? 0) > 0)) Through(files.GuidOf(file), left, inner);
                }
            }
            if (dropped != null) Through(Model, dropped, null);
            Through(Model, null, moved);
            return texts.Where(t => t.Value != files.Text(t.Key)).ToDictionary(t => t.Key, t => t.Value);
        }

        [Test]
        public void TheFilesComeOutAsOneTextAtATimeWritesThem([Values] bool dropping)
        {
            SaveProject();
            var files = Files();
            var dropped = dropping ? new FileIdRebind.Removal(new[] { Lamp }) : null;
            var passes = new FileIdRebind.Passes(files, Nothing, null, CancellationToken.None);
            passes.Make(Model, dropped, Moved);
            var made = Changed(passes);
            CollectionAssert.AreEquivalent(new[] { "Level.unity", "Room.prefab", "Table.prefab" }, made.Keys.Select(Path.GetFileName));
            CollectionAssert.AreEquivalent(OneByOne(files, dropped?.ids, Moved), made);
            string level = made[folder + "/Level.unity"];
            StringAssert.Contains($"a {{fileID: {Leg}, guid: {Model}, type: 3}}", level, "text in a string stays");
            Assert.AreEqual(dropping, passes.lost.Values.Any(l => l.Any));
            if (dropping) StringAssert.DoesNotContain($"{(1201 ^ (700 ^ Lamp)) & Mask}", level, "what left the prefab leaves the level built on it");
        }

        [Test]
        public void TheWriteTakesThePassesMadeAheadButThoseOfAFileSavedSince([Values] bool dropping)
        {
            SaveProject();
            var files = Files();
            var dropped = dropping ? new FileIdRebind.Removal(new[] { Lamp }) : null;
            var ahead = new FileIdRebind.Passes(files, Nothing, null, CancellationToken.None);
            ahead.Make(Model, dropped, Moved);
            var same = new FileIdRebind.Passes(files, Nothing, ahead, CancellationToken.None);
            same.Make(Model, dropped, new Dictionary<long, long>(Moved));
            Assert.AreEqual(0, same.Worked, "nothing changed since: nothing is worked out twice");
            CollectionAssert.AreEquivalent(Changed(ahead), Changed(same));

            // The prefab the others are built on is saved again with one more instance of the model in it.
            string table = File.ReadAllText(folder + "/Table.prefab") + Instance(701, Model, Leg);
            Save("Table.prefab", Table, table);
            files.Refresh();
            var late = new FileIdRebind.Passes(files, Nothing, ahead, CancellationToken.None);
            late.Make(Model, dropped, Moved);
            var fresh = new FileIdRebind.Passes(files, Nothing, null, CancellationToken.None);
            fresh.Make(Model, dropped, Moved);
            CollectionAssert.AreEquivalent(Changed(fresh), Changed(late), "the write is that of the files as they are now");
            StringAssert.Contains($"&{(701 ^ LegNow) & Mask}", Changed(late)[folder + "/Table.prefab"]);
            Assert.Less(late.Worked, fresh.Worked, "the passes that stand are taken");
        }

        [Test]
        public void ThePassesMadeOnAWorkerAreOfTheFilesAsTheyAreThen()
        {
            SaveProject();
            var files = Files();
            Save("Table.prefab", Table, File.ReadAllText(folder + "/Table.prefab") + Instance(701, Model, Leg));
            using (var steps = FileIdRebind.ApplyAhead(files, Model, Moved, null, .5f))
                while (steps.MoveNext()) Assert.AreEqual(.5f, steps.Current);
            Assert.IsNotNull(files.ahead);
            var write = new FileIdRebind.Passes(files, Nothing, files.ahead, CancellationToken.None);
            write.Make(Model, null, Moved);
            Assert.AreEqual(0, write.Worked, "the write works nothing out itself");
            var fresh = new FileIdRebind.Passes(Files(), Nothing, null, CancellationToken.None);
            fresh.Make(Model, null, Moved);
            CollectionAssert.AreEquivalent(Changed(fresh), Changed(write));
        }

        [Test]
        public void AFileThatCannotBeReadAheadLeavesThePassesToTheWrite()
        {
            SaveProject();
            var files = Files();
            string table = folder + "/Table.prefab";
            Save("Table.prefab", Table, File.ReadAllText(table) + Instance(701, Model, Leg));
            using (new FileStream(table, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            using (var steps = FileIdRebind.ApplyAhead(files, Model, Moved, null, .5f))
                while (steps.MoveNext()) Assert.AreEqual(.5f, steps.Current);
            Assert.IsNull(files.ahead, "another program holds the file: nothing is made ahead, and nothing fails");
        }

        [Test]
        public void AnObjectNamedThroughPrefabsInPrefabsIsFoundInEveryFileThatNamesIt()
        {
            SaveProject();
            var files = Files();
            long legInTable = (700 ^ Leg) & Mask;
            CollectionAssert.AreEqual(new[] { (900L, Table), (901L, Table) }, files.Instances(folder + "/Room.prefab"));
            FileIdRebind.Rewrite(files.Text(folder + "/Room.prefab"), Table, new Dictionary<long, long> { [legInTable] = 5 }, out var inner);
            CollectionAssert.AreEquivalent(inner.Keys, files.Instances(folder + "/Room.prefab").Select(i => (i.id ^ legInTable) & Mask), "the rebind names it by the same IDs");
            using (FileIdRebind.Use(files))
            {
                CollectionAssert.AreEqual(new[] { "Level.unity", "Room.prefab", "Table.prefab" }, FileIdRebind.References(Model, new[] { Lamp }).Select(Path.GetFileName));
                CollectionAssert.AreEqual(new[] { "Level.unity", "Table.prefab" }, FileIdRebind.References(Model, new[] { Top }).Select(Path.GetFileName));
                CollectionAssert.AreEqual(new[] { "Level.unity" }, FileIdRebind.References(Room, new[] { (900 ^ legInTable) & Mask }).Select(Path.GetFileName));
            }
        }

        [Test]
        public void SetsOfObjectsLookedForTogetherAreEachAnsweredAsIfAskedAlone()
        {
            SaveProject();
            long legInTable = (700 ^ Leg) & Mask, lampInTable = (700 ^ Lamp) & Mask;
            // A set for a node and one for what is under it share objects; one is empty, one names nothing.
            var ofModel = new List<long[]> { new[] { Leg }, new[] { Top }, new[] { Leg, Lamp, Top }, new long[0], new[] { Lamp }, new[] { 77L }, new[] { Top, Leg } };
            var ofTable = new List<long[]> { new[] { legInTable, lampInTable }, new[] { lampInTable }, new[] { 10L } };
            using (FileIdRebind.Use(Files()))
                foreach (var (guid, sets) in new[] { (Model, ofModel), (Table, ofTable) })
                {
                    var together = FileIdRebind.References(guid, sets);
                    Assert.AreEqual(sets.Count, together.Length);
                    for (int i = 0; i < sets.Count; i++) CollectionAssert.AreEqual(FileIdRebind.References(guid, sets[i]), together[i], $"set {i} of {guid}");
                }
            Assert.AreEqual(0, FileIdRebind.References(Model, new List<long[]>()).Length);
        }

        [Test]
        public void TheProjectIsListedOnceInAStepUntilSomethingIsSavedInIt()
        {
            SaveProject();
            var files = Files();
            int Listed(Action step)
            {
                int before = FileIdRebind.ReferenceIndex.Listings;
                using (FileIdRebind.Use(files)) step();
                return FileIdRebind.ReferenceIndex.Listings - before;
            }
            void Check()
            {
                using (FileIdRebind.Use(files)) files.Refresh();
            }
            Assert.AreEqual(1, Listed(() => { files.Refresh(); Check(); Check(); }), "nothing saved in between");
            Assert.AreEqual(1, Listed(Check), "a step later the project may have changed");
            Assert.AreEqual(2, Listed(() =>
            {
                Check();
                Save("Late.unity", "66666666666666666666666666666666", Start + Script(14, $"{Leg}, guid: {Model}, type: 3"));
                FileIdRebind.ReferenceIndex.Saved();
                Check();
                CollectionAssert.Contains(files.Users, folder + "/Late.unity", "a file saved in the step is seen");
                Check();
            }));
            Assert.AreEqual(2, Listed(() =>
            {
                Check();
                CollectionAssert.Contains(FileIdRebind.Apply(Model, Moved, new List<string>(), null, null), folder + "/Late.unity");
                Check();
            }), "what the rebind wrote is looked at again, the listing before it taken");
        }

        // A prefab's LODGroup (500) that shows the model's Top near and its Lamp, the next LOD, far.
        static string Levels(params (string height, long shown)[] levels)
            => "--- !u!205 &500\nLODGroup:\n  m_LODs:\n" + string.Concat(levels.Select(l =>
                $"  - screenRelativeHeight: {l.height}\n    fadeTransitionWidth: 0\n    renderers:\n    - renderer: {{fileID: {(700 ^ l.shown) & Mask}}}\n")) + "  m_Enabled: 1\n";

        [Test]
        public void ALevelThatAFileSetsByItsNumberSinceTheWorkerLookedStays()
        {
            string prefab = Start + Instance(700, Model, Top, Lamp);
            Save("Table.prefab", Table, prefab + Levels(("0.5", Top), ("0.01", Lamp)));
            string level = Start + Instance(1201, Table);
            Save("Level.unity", Level, level);
            var files = Files();
            var dropped = new FileIdRebind.Removal(new[] { Lamp }, new Dictionary<long, long[]> { [Lamp] = new[] { Top } });
            var ahead = new FileIdRebind.Passes(files, Nothing, null, CancellationToken.None);
            ahead.Make(Model, dropped, Moved);
            StringAssert.EndsWith(Levels(("0.01", Top)), Changed(ahead)[folder + "/Table.prefab"], "the far level showed the Lamp alone: the Top is drawn as far");
            Assert.AreEqual(1, ahead.lost[folder + "/Table.prefab"].levels);
            var same = new FileIdRebind.Passes(files, Nothing, ahead, CancellationToken.None);
            same.Make(Model, dropped, Moved);
            Assert.AreEqual(0, same.Worked, "nothing changed since: nothing is worked out twice");

            Save("Level.unity", Level, level.Replace("    m_Modifications:\n", $"    m_Modifications:\n    - target: {{fileID: 500, guid: {Table}, type: 3}}\n"
                + "      propertyPath: m_LODs.Array.data[1].screenRelativeHeight\n      value: 0.02\n      objectReference: {fileID: 0}\n"));
            files.Refresh();
            var now = new FileIdRebind.Passes(files, Nothing, ahead, CancellationToken.None);
            now.Make(Model, dropped, Moved);
            StringAssert.EndsWith(Levels(("0.5", Top), ("0.01", Top)), Changed(now)[folder + "/Table.prefab"], "the scene's distance names the second level");
        }

        [Test]
        public void ADropToldOtherwiseOfAnAssetThanAheadIsMadeAgain()
        {
            // The level's instance of Table hangs on the lamp of its instance of the model: it leaves with it, and so does
            // every object Table holds.
            long lampHere = (1202 ^ Lamp) & Mask;
            string hanging = Instance(1201, Table).Replace("m_TransformParent: {fileID: 0}", $"m_TransformParent: {{fileID: {lampHere}}}");
            Save("Level.unity", Level, Start + Instance(1202, Model, Top) + hanging + Script(12, $"{1201 ^ 40}", $"{1201 ^ 41}"));
            var files = Files();
            var dropped = new FileIdRebind.Removal(new[] { Lamp });
            var ahead = new FileIdRebind.Passes(files, g => new HashSet<long> { 40 }, null, CancellationToken.None);
            ahead.Make(Model, dropped, null);
            StringAssert.Contains($"  - {{fileID: 0}}\n  - {{fileID: {1201 ^ 41}}}\n", Changed(ahead)[folder + "/Level.unity"]);
            var now = new FileIdRebind.Passes(files, g => new HashSet<long> { 40, 41 }, ahead, CancellationToken.None);
            now.Make(Model, dropped, null);
            StringAssert.Contains("  - {fileID: 0}\n  - {fileID: 0}\n", Changed(now)[folder + "/Level.unity"], "Table took one more object meanwhile");
        }
    }
}
