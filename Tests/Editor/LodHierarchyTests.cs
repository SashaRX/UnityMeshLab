// LodHierarchyTests.cs — a LODGroup read from and written to a scratch hierarchy.
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class LodHierarchyTests
    {
        readonly List<Object> scratch = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in scratch) if (o != null) Object.DestroyImmediate(o);
            scratch.Clear();
        }

        Mesh Tris(int count)
        {
            var m = new Mesh();
            var v = new Vector3[count * 3];
            var t = new int[count * 3];
            for (int i = 0; i < count; i++)
            {
                v[i * 3] = new Vector3(i * 2, 0, 0);
                v[i * 3 + 1] = new Vector3(i * 2 + 1, 0, 0);
                v[i * 3 + 2] = new Vector3(i * 2, 1, 0);
            }
            for (int i = 0; i < t.Length; i++) t[i] = i;
            m.vertices = v; m.triangles = t;
            scratch.Add(m);
            return m;
        }

        // A tetrahedron: a convex collider needs a mesh with volume.
        Mesh Solid()
        {
            var m = new Mesh
            {
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward },
                triangles = new[] { 0, 2, 1, 0, 1, 3, 0, 3, 2, 1, 2, 3 },
            };
            scratch.Add(m);
            return m;
        }

        GameObject Node(string name, Transform parent, Mesh mesh = null)
        {
            var go = new GameObject(name);
            scratch.Add(go);
            if (parent != null) go.transform.SetParent(parent, false);
            if (mesh != null) { go.AddComponent<MeshFilter>().sharedMesh = mesh; go.AddComponent<MeshRenderer>(); }
            return go;
        }

        [Test]
        public void CollectByNameReadsDirectChildrenOrTheWholeSubtreeAndSkipsCollision()
        {
            var root = Node("Chair", null);
            Node("Chair_LOD0", root.transform, Tris(4));
            Node("Chair_LOD2", root.transform, Tris(1));
            Node("Chair_COL", root.transform, Tris(1));
            var container = Node("Parts", root.transform);
            Node("Leg_LOD1", container.transform, Tris(2));
            Node("Decor", root.transform, Tris(1));

            var direct = LodHierarchy.CollectByName(root.transform, recursive: false);
            CollectionAssert.AreEqual(new[] { 0, 2 }, direct.Keys);

            var deep = LodHierarchy.CollectByName(root.transform, recursive: true);
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, deep.Keys);
            Assert.AreEqual("Leg_LOD1", deep[1][0].name);
        }

        [Test]
        public void AModelWithNewLevelsIsHiddenOnlyWhenItIsTiny()
        {
            for (int count = 1; count <= MeshHygieneUtility.MaxLodLevels; count++)
            {
                Assert.LessOrEqual(LodHierarchy.Transition(count - 1, count), .01f, $"the last of {count} levels hides the model");
                for (int i = 1; i < count; i++)
                    Assert.Less(LodHierarchy.Transition(i, count), LodHierarchy.Transition(i - 1, count), $"level {i} of {count}");
            }
            Assert.AreEqual(.125f, LodHierarchy.Transition(2, 4), 1e-6f, "the switches between levels are each half of the one before");
            Assert.AreEqual(.01f, LodHierarchy.Transition(3, 4), 1e-6f);
        }

        [Test]
        public void LodsFromNamesCloseGapsAndHalveTheDistances()
        {
            var root = Node("Chair", null);
            var a = Node("Chair_LOD0", root.transform, Tris(4)).GetComponent<Renderer>();
            var c = Node("Chair_LOD2", root.transform, Tris(1)).GetComponent<Renderer>();
            var byIndex = LodHierarchy.CollectByName(root.transform, false);

            var lods = LodHierarchy.LodsFromNames(byIndex);
            Assert.AreEqual(2, lods.Length, "no empty level for the missing LOD1: the model would not be drawn in it");
            Assert.AreSame(a, lods[0].renderers[0]);
            Assert.AreSame(c, lods[1].renderers[0]);
            Assert.AreEqual(new[] { .5f, .01f }, new[] { lods[0].screenRelativeTransitionHeight, lods[1].screenRelativeTransitionHeight });
            Assert.AreEqual(.01f, LodHierarchy.Transition(0, 1), 1e-6f, "a single level is hidden only when it is tiny");
            Assert.AreEqual(0, LodHierarchy.LodsFromNames(new SortedDictionary<int, List<Renderer>>()).Length);
        }

        [Test]
        public void RebuildFromNamesWritesTheGroupAndLeavesItWhenNothingIsNamed()
        {
            var root = Node("Chair", null);
            var lg = root.AddComponent<LODGroup>();
            Node("Chair_LOD0", root.transform, Tris(4));
            Node("Chair_LOD1", root.transform, Tris(2));

            Assert.AreEqual(2, LodHierarchy.RebuildFromNames(lg, false));
            Assert.AreEqual(2, lg.GetLODs().Length);
            Assert.AreEqual("Chair_LOD1", lg.GetLODs()[1].renderers[0].name);

            var bare = Node("Table", null);
            var bareGroup = bare.AddComponent<LODGroup>();
            var initialLods = bareGroup.GetLODs();
            Node("Top", bare.transform, Tris(1));
            Assert.AreEqual(0, LodHierarchy.RebuildFromNames(bareGroup, false));
            var unchangedLods = bareGroup.GetLODs();
            Assert.AreEqual(initialLods.Length, unchangedLods.Length, "the engine's initial slots are untouched");
            for (int i = 0; i < initialLods.Length; i++)
            {
                Assert.AreEqual(initialLods[i].screenRelativeTransitionHeight, unchangedLods[i].screenRelativeTransitionHeight);
                Assert.AreEqual(initialLods[i].fadeTransitionWidth, unchangedLods[i].fadeTransitionWidth);
                CollectionAssert.AreEqual(initialLods[i].renderers, unchangedLods[i].renderers);
            }
        }

        [Test]
        public void RebuildFromNamesKeepsTheDistancesWhileTheLevelCountIsTheSame()
        {
            var root = Node("Shelf", null);
            var lg = root.AddComponent<LODGroup>();
            var lod0 = Node("Shelf_LOD0", root.transform, Tris(4));
            var lod1 = Node("Shelf_LOD1", root.transform, Tris(2));
            lg.SetLODs(new[] { new LOD(.7f, new[] { lod1.GetComponent<Renderer>() }), new LOD(.03f, new[] { lod0.GetComponent<Renderer>() }) });

            LodHierarchy.RebuildFromNames(lg, true, keepDistances: true);
            var lods = lg.GetLODs();
            Assert.AreEqual("Shelf_LOD0", lods[0].renderers[0].name, "The levels follow the names");
            Assert.AreEqual(.7f, lods[0].screenRelativeTransitionHeight, 1e-5f, "The distances stay the user's");
            Assert.AreEqual(.03f, lods[1].screenRelativeTransitionHeight, 1e-5f);

            Node("Shelf_LOD2", root.transform, Tris(1));
            LodHierarchy.RebuildFromNames(lg, true, keepDistances: true);
            Assert.AreEqual(new[] { .5f, .25f, .01f }, System.Array.ConvertAll(lg.GetLODs(), lod => lod.screenRelativeTransitionHeight),
                "Another count: laid out anew, each half of the one before and the last where the model is tiny");
        }

        [Test]
        public void TheLevelsByNameKeepWhatTheGroupShowsWithoutANumber()
        {
            var root = Node("Crate", null, Tris(4));
            var body = root.GetComponent<Renderer>();
            var lid = Node("Lid", root.transform, Tris(2)).GetComponent<Renderer>();
            var crate1 = Node("Crate_LOD1", root.transform, Tris(2)).GetComponent<Renderer>();
            var lg = root.AddComponent<LODGroup>();
            lg.SetLODs(new[] { new LOD(.5f, new[] { body, lid }), new LOD(.1f, new[] { crate1 }) });

            var levels = LodHierarchy.LevelsByName(lg, recursive: false);
            CollectionAssert.AreEqual(new[] { 0, 1 }, levels.Keys);
            CollectionAssert.AreEquivalent(new[] { body, lid }, levels[0], "the root's own mesh and a part without an ending are LOD0");
            CollectionAssert.AreEquivalent(new[] { crate1 }, levels[1]);

            var crate2 = Node("Crate_LOD2", root.transform, Tris(1)).GetComponent<Renderer>();
            Assert.AreEqual(3, LodHierarchy.RebuildFromNames(lg, false, keepDistances: true));
            CollectionAssert.AreEquivalent(new[] { body, lid }, lg.GetLODs()[0].renderers, "a rebuild leaves LOD0 what it shows");
            CollectionAssert.AreEquivalent(new[] { crate2 }, lg.GetLODs()[2].renderers);
        }

        [Test]
        public void TheLevelsByNameKeepALastLodCarriedOn()
        {
            var root = Node("Bench", null);
            var frame = new[]
            {
                Node("Frame_LOD0", root.transform, Tris(4)).GetComponent<Renderer>(),
                Node("Frame_LOD1", root.transform, Tris(2)).GetComponent<Renderer>(),
                Node("Frame_LOD2", root.transform, Tris(1)).GetComponent<Renderer>(),
            };
            var slat0 = Node("Slat_LOD0", root.transform, Tris(2)).GetComponent<Renderer>();
            var slat1 = Node("Slat_LOD1", root.transform, Tris(1)).GetComponent<Renderer>();
            var lg = root.AddComponent<LODGroup>();
            lg.SetLODs(new[]
            {
                new LOD(.5f, new[] { frame[0], slat0 }), new LOD(.25f, new[] { frame[1], slat1 }), new LOD(.1f, new[] { frame[2], slat1 }),
            });

            var levels = LodHierarchy.LevelsByName(lg, recursive: false);
            CollectionAssert.AreEquivalent(new[] { frame[2], slat1 }, levels[2], "the slat has no LOD2: its LOD1 stands in for it");

            lg.SetLODs(new[]
            {
                new LOD(.5f, new[] { frame[0], slat0 }), new LOD(.25f, new[] { frame[1], slat0 }), new LOD(.1f, new[] { frame[2], slat1 }),
            });
            levels = LodHierarchy.LevelsByName(lg, recursive: false);
            CollectionAssert.AreEquivalent(new[] { frame[1], slat1 }, levels[1], "a LOD0 in the place of a LOD1 there is, is no such stand-in");
        }

        [Test]
        public void APartLeftOutForItsFewerLodsStaysOutOfARebuild()
        {
            var (root, frame, slat0, _) = Bench();
            var lg = LodHierarchy.CreateByName(root, false, out _, out _, out _);

            foreach (bool recursive in new[] { false, true })
            {
                Assert.AreEqual(3, LodHierarchy.RebuildFromNames(lg, recursive, keepDistances: true));
                var lods = lg.GetLODs();
                for (int i = 0; i < 3; i++)
                    CollectionAssert.AreEqual(new[] { frame[i] }, lods[i].renderers, "in LOD0 alone the slats would be gone from LOD1 on");
                Assert.IsTrue(slat0[0].enabled && slat0[1].enabled);
            }
        }

        [Test]
        public void ANewPartWithALodForEveryLevelGoesInSwitchedOn()
        {
            var root = Node("Crate", null);
            var body0 = Node("Body_LOD0", root.transform, Tris(4)).GetComponent<Renderer>();
            var body1 = Node("Body_LOD1", root.transform, Tris(2)).GetComponent<Renderer>();
            var lid0 = Node("Lid_LOD0", root.transform, Tris(2)).GetComponent<Renderer>();
            var lid1Node = Node("Lid_LOD1", root.transform, Tris(1));
            var lid1 = lid1Node.GetComponent<Renderer>();
            lid1.enabled = false;
            lid1Node.SetActive(false);
            var lg = root.AddComponent<LODGroup>();
            lg.SetLODs(new[] { new LOD(.5f, new[] { body0 }), new LOD(.1f, new[] { body1 }) });

            Assert.AreEqual(2, LodHierarchy.RebuildFromNames(lg, false, keepDistances: true));
            CollectionAssert.AreEquivalent(new[] { body0, lid0 }, lg.GetLODs()[0].renderers);
            CollectionAssert.AreEquivalent(new[] { body1, lid1 }, lg.GetLODs()[1].renderers);
            Assert.IsTrue(lid1.enabled && lid1Node.activeSelf, "switched off it would leave the lid out of LOD1");
        }

        [Test]
        public void ARebuildLeavesTheMeshesOfALodGroupFurtherDownToIt()
        {
            var root = Node("Cabinet", null);
            var body0 = Node("Body_LOD0", root.transform, Tris(4)).GetComponent<Renderer>();
            var body1 = Node("Body_LOD1", root.transform, Tris(2)).GetComponent<Renderer>();
            var door = Node("Door", root.transform);
            var door0 = Node("Door_LOD0", door.transform, Tris(4)).GetComponent<Renderer>();
            var door1 = Node("Door_LOD1", door.transform, Tris(2)).GetComponent<Renderer>();
            door.AddComponent<LODGroup>().SetLODs(new[] { new LOD(.5f, new[] { door0 }), new LOD(.2f, new[] { door1 }) });
            var lg = root.AddComponent<LODGroup>();
            lg.SetLODs(new[] { new LOD(.5f, new[] { body0 }), new LOD(.1f, new[] { body1 }) });

            Assert.AreEqual(2, LodHierarchy.RebuildFromNames(lg, recursive: true));
            CollectionAssert.AreEqual(new[] { body0 }, lg.GetLODs()[0].renderers, "the door switches by its own LODGroup alone");
            CollectionAssert.AreEqual(new[] { body1 }, lg.GetLODs()[1].renderers);
        }

        // Runs a test with a folder of its own under Assets; the scene objects go before the prefabs they come from.
        void InFolder(System.Action<string> test)
        {
            string folder = AssetDatabase.GUIDToAssetPath(
                AssetDatabase.CreateFolder("Assets", "__MeshLabLodHierarchyTests_" + System.Guid.NewGuid().ToString("N")));
            try { test(folder); }
            finally
            {
                foreach (var o in scratch) if (o is GameObject go && go != null) Object.DestroyImmediate(go);
                scratch.RemoveAll(o => o is GameObject);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        // The object saved as a prefab, and an instance of it under the parent.
        GameObject Placed(GameObject model, string folder, Transform parent)
        {
            var prefab = PrefabUtility.SaveAsPrefabAsset(model, $"{folder}/{model.name}.prefab");
            var placed = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
            scratch.Add(placed);
            return placed;
        }

        [Test]
        public void ARebuildKeepsTheCarriedLodOfAPartBesideAnotherOfItsName() => InFolder(folder =>
        {
            var root = Node("Set", null);
            var bodies = new List<Renderer[]>();
            foreach (int lods in new[] { 2, 3 })
            {
                var part = Node("Part" + lods, null);
                for (int i = 0; i < lods; i++) Node("Body_LOD" + i, part.transform, Tris(4 - i));
                bodies.Add(Placed(part, folder, root.transform).GetComponentsInChildren<Renderer>());
            }
            var lg = LodHierarchy.CreateByName(root, true, out int levels, out _, out _);
            Assert.AreEqual(3, levels);
            var last = new[] { bodies[0][1], bodies[1][2] };
            CollectionAssert.AreEquivalent(last, lg.GetLODs()[2].renderers);

            LodHierarchy.RebuildFromNames(lg, recursive: true, keepDistances: true);
            CollectionAssert.AreEquivalent(last, lg.GetLODs()[2].renderers, "the other part's Body_LOD2 is none of this one's");
        });

        [Test]
        public void CreateByNameJoinsTheLodsPlacedAsModelsOfTheirOwn() => InFolder(folder =>
        {
            var root = Node("Crate", null);
            var crate = new Renderer[2];
            for (int i = 0; i < crate.Length; i++)
                crate[i] = Placed(Node("Crate_LOD" + i, null, Tris(2 - i)), folder, root.transform).GetComponent<Renderer>();

            var lods = LodHierarchy.CreateByName(root, false, out int levels, out _, out _, out int shortChains, out _).GetLODs();

            Assert.AreEqual(2, levels, "one part with two LODs: apart, LOD0 would be left out and drawn over LOD1");
            Assert.AreEqual(0, shortChains);
            CollectionAssert.AreEqual(new[] { crate[0] }, lods[0].renderers);
            CollectionAssert.AreEqual(new[] { crate[1] }, lods[1].renderers);
        });

        [Test]
        public void APartOfALaterLevelAloneGoesInAsThatLevel()
        {
            var root = Node("House", null);
            var body0 = Node("Body_LOD0", root.transform, Tris(4)).GetComponent<Renderer>();
            var body1 = Node("Body_LOD1", root.transform, Tris(2)).GetComponent<Renderer>();
            var far = Node("House_Far_LOD2", root.transform, Tris(1)).GetComponent<Renderer>();
            var lg = root.AddComponent<LODGroup>();
            lg.SetLODs(new[] { new LOD(.5f, new[] { body0 }), new LOD(.1f, new[] { body1 }) });

            Assert.AreEqual(3, LodHierarchy.RebuildFromNames(lg, false, keepDistances: true), "it misses no level from its first one on");
            CollectionAssert.AreEqual(new[] { far }, lg.GetLODs()[2].renderers);
        }

        [Test]
        public void ARebuildLeavesACopyAndAVariantSwitchedOff()
        {
            var root = Node("Crate", null);
            var body0 = Node("Body_LOD0", root.transform, Tris(4)).GetComponent<Renderer>();
            var body1 = Node("Body_LOD1", root.transform, Tris(2)).GetComponent<Renderer>();
            var backup = Node("Backup", root.transform);
            Node("Body_LOD0", backup.transform, Tris(4));
            backup.SetActive(false);
            var damaged = new Renderer[3];
            for (int i = 0; i < damaged.Length; i++)
            {
                damaged[i] = Node("Damaged_LOD" + i, root.transform, Tris(3 - i)).GetComponent<Renderer>();
                damaged[i].enabled = false;
            }
            var lg = root.AddComponent<LODGroup>();
            lg.SetLODs(new[] { new LOD(.5f, new[] { body0 }), new LOD(.1f, new[] { body1 }) });

            Assert.AreEqual(2, LodHierarchy.RebuildFromNames(lg, recursive: true, keepDistances: true));

            Assert.IsFalse(backup.activeSelf, "the body is drawn at LOD0 already");
            foreach (var r in damaged)
            {
                Assert.IsFalse(r.enabled, "a variant all switched off is no part of what is shown");
                foreach (var lod in lg.GetLODs()) CollectionAssert.DoesNotContain(lod.renderers, r);
            }
        }

        [Test]
        public void AddLodGroupLeavesACopyOfADrawnLodSwitchedOff()
        {
            var root = Node("Crate", null);
            var crate0 = Node("Crate_LOD0", root.transform, Tris(4)).GetComponent<Renderer>();
            var crate1 = Node("Crate_LOD1", root.transform, Tris(2)).GetComponent<Renderer>();
            crate1.enabled = false;
            var backup = Node("Backup", root.transform);
            Node("Crate_LOD0", backup.transform, Tris(4));
            backup.SetActive(false);

            var lods = AddLodGroupOptions.AddTo(root, out string words).GetLODs();

            Assert.AreEqual(2, lods.Length);
            CollectionAssert.AreEqual(new[] { crate0 }, lods[0].renderers, "both would be drawn over each other");
            CollectionAssert.AreEqual(new[] { crate1 }, lods[1].renderers);
            Assert.IsFalse(backup.activeSelf);
            StringAssert.Contains("1 LOD object switched on", words);
        }

        [Test]
        public void AddLodGroupTakesTheLodsOfTheMeshesThatAreSwitchedOff()
        {
            var root = Node("Crate", null);
            var crate0 = Node("Crate_LOD0", root.transform, Tris(4)).GetComponent<Renderer>();
            var crate1 = Node("Crate_LOD1", root.transform, Tris(2)).GetComponent<Renderer>();
            crate1.enabled = false;
            var crate2Node = Node("Crate_LOD2", root.transform, Tris(1));
            crate2Node.SetActive(false);
            var old = Node("Old_LOD1", root.transform, Tris(1));
            old.SetActive(false);

            var lg = AddLodGroupOptions.AddTo(root, out string words);

            Assert.AreEqual(3, lg.lodCount, "left out, Cleanup would offer to delete them");
            CollectionAssert.AreEqual(new[] { crate0 }, lg.GetLODs()[0].renderers);
            CollectionAssert.AreEqual(new[] { crate1 }, lg.GetLODs()[1].renderers);
            CollectionAssert.AreEqual(new[] { crate2Node.GetComponent<Renderer>() }, lg.GetLODs()[2].renderers);
            Assert.IsTrue(crate1.enabled && crate2Node.activeSelf);
            Assert.IsFalse(old.activeSelf, "a part nothing is shown of stays as it is");
            StringAssert.Contains("2 LOD objects switched on", words);
        }

        [Test]
        public void CreateByNameOfTheMeshesCountedLeavesEverythingElse()
        {
            var root = Node("Cabinet", null);
            var body0 = Node("Body_LOD0", root.transform, Tris(4)).GetComponent<Renderer>();
            var body1 = Node("Body_LOD1", root.transform, Tris(2)).GetComponent<Renderer>();
            var door = Node("Door", root.transform);
            var door0 = Node("Door_LOD0", door.transform, Tris(4)).GetComponent<Renderer>();
            var doorGroup = door.AddComponent<LODGroup>();
            doorGroup.SetLODs(new[] { new LOD(.5f, new[] { door0 }) });
            Node("Cabinet_COL", root.transform, Tris(1));

            var lg = LodHierarchy.CreateByName(root, UvToolContext.StandaloneRenderers(root), false, out int levels, out _, out _, out _, out _);

            Assert.AreEqual(2, levels);
            CollectionAssert.AreEqual(new[] { body0 }, lg.GetLODs()[0].renderers, "no collision mesh, no level of the door's own group");
            CollectionAssert.AreEqual(new[] { body1 }, lg.GetLODs()[1].renderers);
            Assert.IsTrue(doorGroup, "a LODGroup further down stays");
            CollectionAssert.AreEqual(new[] { door0 }, doorGroup.GetLODs()[0].renderers);

            var plain = Node("Table", null);
            Node("Top", plain.transform, Tris(2));
            var one = LodHierarchy.CreateByName(plain, UvToolContext.StandaloneRenderers(plain), false, out levels, out _, out _, out _, out _);
            Assert.AreEqual(1, levels);
            Assert.AreEqual(.01f, one.GetLODs()[0].screenRelativeTransitionHeight, 1e-6f, "one level is hidden only when it is tiny on the screen");
        }

        [Test]
        public void CreateByNameGathersEveryRendererByItsLodSuffix()
        {
            var root = Node("Cabinet", null);
            var body0 = Node("Body_LOD0", root.transform, Tris(4)).GetComponent<Renderer>();
            var body1 = Node("Body_LOD1", root.transform, Tris(2)).GetComponent<Renderer>();
            var door = Node("Door", root.transform);
            door.AddComponent<LODGroup>();
            var door0 = Node("Door_LOD0", door.transform, Tris(4)).GetComponent<Renderer>();
            var door1Node = Node("Door_LOD1", door.transform, Tris(2));
            var door1 = door1Node.GetComponent<Renderer>();
            door1.enabled = false;
            door1Node.SetActive(false);
            var handle = Node("Handle", door.transform, Tris(1)).GetComponent<Renderer>();
            var shelf0 = Node("Shelf", root.transform, Tris(2)).GetComponent<Renderer>();
            var shelf1 = Node("Shelf_LOD1", root.transform, Tris(1)).GetComponent<Renderer>();
            var drawer = Node("Drawer", root.transform);
            var drawerNear = Node("DrawerNear", drawer.transform, Tris(2)).GetComponent<Renderer>();
            var drawerFar = Node("DrawerFar", drawer.transform, Tris(1)).GetComponent<Renderer>();
            drawer.AddComponent<LODGroup>().SetLODs(new[] { new LOD(.5f, new[] { drawerNear }), new LOD(.2f, new[] { drawerFar }) });
            var collision = Node("Cabinet_COL", root.transform, Tris(1)).GetComponent<Renderer>();

            var lg = LodHierarchy.CreateByName(root, false, out int levels, out int removed, out int withoutLods);
            Assert.AreSame(root.GetComponent<LODGroup>(), lg);
            Assert.AreEqual(2, levels);
            Assert.AreEqual(2, removed);
            Assert.AreEqual(1, withoutLods);
            Assert.IsTrue(door.GetComponent<LODGroup>() == null, "the nested group is replaced");
            var lods = lg.GetLODs();
            CollectionAssert.AreEquivalent(new[] { body0, door0, shelf0, drawerNear }, lods[0].renderers,
                "a chain's unsuffixed LOD0 and a replaced group's level keep their place");
            CollectionAssert.AreEquivalent(new[] { body1, door1, shelf1, drawerFar }, lods[1].renderers);
            foreach (var lod in lods) CollectionAssert.DoesNotContain(lod.renderers, handle, "a mesh without LODs stays out");
            CollectionAssert.DoesNotContain(lods[0].renderers, collision);
            Assert.AreEqual(new[] { .5f, .01f }, new[] { lods[0].screenRelativeTransitionHeight, lods[1].screenRelativeTransitionHeight });
            Assert.IsTrue(door1.enabled && door1Node.activeSelf, "a renderer that goes in is drawn");
            Assert.AreEqual(LODFadeMode.CrossFade, lg.fadeMode);

            var table = Node("Table", null);
            Node("Top", table.transform, Tris(2));
            Node("Leg", table.transform, Tris(1));
            var single = LodHierarchy.CreateByName(table, false, out levels, out removed, out withoutLods);
            Assert.AreEqual(1, levels);
            Assert.AreEqual(0, withoutLods, "with one level every mesh goes in");
            Assert.AreEqual(2, single.GetLODs()[0].renderers.Length);
            Assert.AreEqual(.01f, single.GetLODs()[0].screenRelativeTransitionHeight, "a single level never culls");

            Assert.IsNull(LodHierarchy.CreateByName(Node("Empty", null), false, out _, out _, out _));
        }

        [Test]
        public void CreateByNamePutsAMeshWithoutLodsInEveryLevelWhenAsked()
        {
            var root = Node("Cabinet", null);
            var body0 = Node("Body_LOD0", root.transform, Tris(4)).GetComponent<Renderer>();
            var body1 = Node("Body_LOD1", root.transform, Tris(2)).GetComponent<Renderer>();
            var body2 = Node("Body_LOD2", root.transform, Tris(1)).GetComponent<Renderer>();
            var handle = Node("Handle", root.transform, Tris(1)).GetComponent<Renderer>();

            var lg = LodHierarchy.CreateByName(root, true, out int levels, out _, out int withoutLods);
            Assert.AreEqual(3, levels);
            Assert.AreEqual(1, withoutLods);
            var lods = lg.GetLODs();
            CollectionAssert.AreEquivalent(new[] { body0, handle }, lods[0].renderers);
            CollectionAssert.AreEquivalent(new[] { body1, handle }, lods[1].renderers);
            CollectionAssert.AreEquivalent(new[] { body2, handle }, lods[2].renderers, "a mesh without LODs is in every level");
        }

        // Park_Bench_A as Sasha has it: a frame of three levels, two slats of two.
        (GameObject root, Renderer[] frame, Renderer[] slat0, Renderer[] slat1) Bench()
        {
            var root = Node("Park_Bench_A", null);
            var frame = new[]
            {
                Node("SM_PB_Frame_LOD0", root.transform, Tris(4)).GetComponent<Renderer>(),
                Node("SM_PB_Frame_LOD1", root.transform, Tris(2)).GetComponent<Renderer>(),
                Node("SM_PB_Frame_LOD2", root.transform, Tris(1)).GetComponent<Renderer>(),
            };
            var slat0 = new Renderer[2];
            var slat1 = new Renderer[2];
            for (int i = 0; i < 2; i++)
            {
                slat0[i] = Node("SM_PB_Slat_LOD0", root.transform, Tris(2)).GetComponent<Renderer>();
                slat1[i] = Node("SM_PB_Slat_LOD1", root.transform, Tris(1)).GetComponent<Renderer>();
            }
            return (root, frame, slat0, slat1);
        }

        [Test]
        public void CreateByNameCarriesTheLastLodOfAShortChainIntoTheLevelsItMissesWhenAsked()
        {
            var (root, frame, slat0, slat1) = Bench();
            var lg = LodHierarchy.CreateByName(root, true, out int levels, out _, out int withoutLods, out int shortChains, out int off);
            Assert.AreEqual(3, levels);
            Assert.AreEqual(0, withoutLods);
            Assert.AreEqual(1, shortChains, "both slats are one chain, Slat");
            Assert.AreEqual(0, off);
            var lods = lg.GetLODs();
            CollectionAssert.AreEquivalent(new[] { frame[0], slat0[0], slat0[1] }, lods[0].renderers);
            CollectionAssert.AreEquivalent(new[] { frame[1], slat1[0], slat1[1] }, lods[1].renderers);
            CollectionAssert.AreEquivalent(new[] { frame[2], slat1[0], slat1[1] }, lods[2].renderers,
                "the slats' LOD1 stays drawn at LOD2: the bench keeps its seat");
        }

        [Test]
        public void CreateByNameLeavesAShortChainOutOfTheGroupOtherwise()
        {
            var (root, frame, slat0, slat1) = Bench();
            slat0[0].enabled = false;
            slat0[1].gameObject.SetActive(false);
            Undo.IncrementCurrentGroup();
            var lg = LodHierarchy.CreateByName(root, false, out int levels, out _, out int withoutLods, out int shortChains, out int off);
            Assert.AreEqual(3, levels, "the frame keeps its three levels");
            Assert.AreEqual(0, withoutLods);
            Assert.AreEqual(1, shortChains);
            Assert.AreEqual(2, off);
            var lods = lg.GetLODs();
            CollectionAssert.AreEquivalent(new[] { frame[0] }, lods[0].renderers);
            CollectionAssert.AreEquivalent(new[] { frame[1] }, lods[1].renderers);
            CollectionAssert.AreEquivalent(new[] { frame[2] }, lods[2].renderers);
            foreach (var r in slat0)
                Assert.IsTrue(r.enabled && r.gameObject.activeSelf, "a short chain's first level is drawn at every distance");
            foreach (var r in slat1) Assert.IsFalse(r.enabled, "its other levels are turned off: never drawn twice");

            Undo.PerformUndo();
            foreach (var r in slat1) Assert.IsTrue(r.enabled, "one Undo brings them back");
        }

        [Test]
        public void CreateByNameFillsAGapInAChainFromTheLevelAboveIt()
        {
            var root = Node("Crate", null);
            var frame = new[]
            {
                Node("Frame_LOD0", root.transform, Tris(4)).GetComponent<Renderer>(),
                Node("Frame_LOD1", root.transform, Tris(2)).GetComponent<Renderer>(),
                Node("Frame_LOD2", root.transform, Tris(1)).GetComponent<Renderer>(),
            };
            var lid0 = Node("Lid_LOD0", root.transform, Tris(2)).GetComponent<Renderer>();
            var lid2 = Node("Lid_LOD2", root.transform, Tris(1)).GetComponent<Renderer>();

            var lods = LodHierarchy.CreateByName(root, true, out _, out _, out _, out int shortChains, out _).GetLODs();
            Assert.AreEqual(1, shortChains);
            CollectionAssert.AreEquivalent(new[] { frame[1], lid0 }, lods[1].renderers, "the lid's LOD0 stands in for its missing LOD1");
            CollectionAssert.AreEquivalent(new[] { frame[2], lid2 }, lods[2].renderers);
        }

        [Test]
        public void CreateByNameKeepsEveryChainAsNamedWhenNoneIsWhole()
        {
            var root = Node("Shed", null);
            var a = new[] { Node("A_LOD0", root.transform, Tris(2)).GetComponent<Renderer>(), Node("A_LOD1", root.transform, Tris(1)).GetComponent<Renderer>() };
            var b = new[] { Node("B_LOD0", root.transform, Tris(2)).GetComponent<Renderer>(), Node("B_LOD2", root.transform, Tris(1)).GetComponent<Renderer>() };

            var lods = LodHierarchy.CreateByName(root, false, out int levels, out _, out _, out _, out int off).GetLODs();
            Assert.AreEqual(3, levels, "nothing left out: there would be no group");
            Assert.AreEqual(0, off);
            CollectionAssert.AreEquivalent(new[] { a[0], b[0] }, lods[0].renderers);
            CollectionAssert.AreEquivalent(new[] { a[1] }, lods[1].renderers);
            CollectionAssert.AreEquivalent(new[] { b[1] }, lods[2].renderers);
        }

        [Test]
        public void CreateByNameTakesAReplacedGroupAsOneChain()
        {
            var root = Node("Desk", null);
            var top0 = Node("Top_LOD0", root.transform, Tris(2)).GetComponent<Renderer>();
            var top1 = Node("Top_LOD1", root.transform, Tris(1)).GetComponent<Renderer>();
            var drawer = Node("Drawer", root.transform);
            var near = Node("Near", drawer.transform, Tris(2)).GetComponent<Renderer>();
            var far = Node("Far", drawer.transform, Tris(1)).GetComponent<Renderer>();
            drawer.AddComponent<LODGroup>().SetLODs(new[] { new LOD(.5f, new[] { near }), new LOD(.2f, new[] { far }) });

            var lg = LodHierarchy.CreateByName(root, false, out int levels, out _, out _, out int shortChains, out int off);
            Assert.AreEqual(2, levels);
            Assert.AreEqual(0, shortChains, "Near and Far are the drawer group's two levels, one whole chain");
            Assert.AreEqual(0, off);
            var lods = lg.GetLODs();
            CollectionAssert.AreEquivalent(new[] { top0, near }, lods[0].renderers);
            CollectionAssert.AreEquivalent(new[] { top1, far }, lods[1].renderers);
        }

        [Test]
        public void CreateByNameKeepsAReplacedGroupOfMixedNamesAsOneChain()
        {
            var root = Node("Cabinet", null);
            var body = new[]
            {
                Node("Body_LOD0", root.transform, Tris(4)).GetComponent<Renderer>(),
                Node("Body_LOD1", root.transform, Tris(2)).GetComponent<Renderer>(),
            };
            var door = Node("Door", root.transform);
            var door0 = Node("Door_LOD0", door.transform, Tris(2)).GetComponent<Renderer>();
            var doorFar = Node("DoorFar", door.transform, Tris(1)).GetComponent<Renderer>();
            door.AddComponent<LODGroup>().SetLODs(new[] { new LOD(.5f, new[] { door0 }), new LOD(.2f, new[] { doorFar }) });

            foreach (bool everyLevel in new[] { false, true })
            {
                var lods = LodHierarchy.CreateByName(root, everyLevel, out _, out _, out _, out int shortChains, out int off).GetLODs();
                Assert.AreEqual(0, shortChains, "Door_LOD0 and DoorFar are the door group's two levels");
                Assert.AreEqual(0, off);
                CollectionAssert.AreEquivalent(new[] { body[0], door0 }, lods[0].renderers);
                CollectionAssert.AreEquivalent(new[] { body[1], doorFar }, lods[1].renderers);
                door.AddComponent<LODGroup>().SetLODs(new[] { new LOD(.5f, new[] { door0 }), new LOD(.2f, new[] { doorFar }) });
            }
        }

        [Test]
        public void CreateByNameKeepsChainsOfTheSameNameInTwoReplacedGroupsApart()
        {
            var root = Node("Yard", null);
            for (int i = 0; i < 4; i++) Node("Frame_LOD" + i, root.transform, Tris(1));
            var a = Node("A", root.transform);
            var a0 = Node("Body_LOD0", a.transform, Tris(2)).GetComponent<Renderer>();
            var a1 = Node("Body_LOD1", a.transform, Tris(1)).GetComponent<Renderer>();
            a.AddComponent<LODGroup>().SetLODs(new[] { new LOD(.5f, new[] { a0 }), new LOD(.2f, new[] { a1 }) });
            var b = Node("B", root.transform);
            var b1 = Node("Body_LOD1", b.transform, Tris(2)).GetComponent<Renderer>();
            var b2 = Node("Body_LOD2", b.transform, Tris(1)).GetComponent<Renderer>();
            b.AddComponent<LODGroup>().SetLODs(new[] { new LOD(.5f, new[] { b1 }), new LOD(.2f, new[] { b2 }) });

            LodHierarchy.CreateByName(root, false, out _, out _, out _, out int shortChains, out int off);
            Assert.AreEqual(2, shortChains, "A's Body and B's Body are two chains");
            Assert.AreEqual(2, off);
            Assert.IsTrue(a0.enabled && !a1.enabled, "A keeps its LOD0");
            Assert.IsTrue(b1.enabled && !b2.enabled, "B keeps its own first level, LOD1");
        }

        [Test]
        public void CreateByNameJoinsAChainAcrossLevelContainers()
        {
            var root = Node("Bench", null);
            var near = Node("LOD0", root.transform);
            var far = Node("LOD1", root.transform);
            var frame0 = Node("Frame_LOD0", near.transform, Tris(2)).GetComponent<Renderer>();
            var frame1 = Node("Frame_LOD1", far.transform, Tris(1)).GetComponent<Renderer>();

            var lods = LodHierarchy.CreateByName(root, false, out int levels, out _, out _, out int shortChains, out _).GetLODs();
            Assert.AreEqual(2, levels);
            Assert.AreEqual(0, shortChains, "Frame under LOD0 and under LOD1 is one chain");
            CollectionAssert.AreEqual(new[] { frame0 }, lods[0].renderers);
            CollectionAssert.AreEqual(new[] { frame1 }, lods[1].renderers);
        }

        [Test]
        public void CreateByNameKeepsAMixedGroupsOwnLevelsOverItsNames()
        {
            var root = Node("Hut", null);
            var body0 = Node("Body_LOD0", root.transform, Tris(2)).GetComponent<Renderer>();
            var body1 = Node("Body_LOD1", root.transform, Tris(1)).GetComponent<Renderer>();
            var door = Node("Door", root.transform);
            var near = Node("Door_LOD2", door.transform, Tris(2)).GetComponent<Renderer>();
            var far = Node("DoorFar", door.transform, Tris(1)).GetComponent<Renderer>();
            door.AddComponent<LODGroup>().SetLODs(new[] { new LOD(.5f, new[] { near }), new LOD(.2f, new[] { far }) });

            var lods = LodHierarchy.CreateByName(root, false, out int levels, out _, out _).GetLODs();
            Assert.AreEqual(2, levels, "the door group's levels, not Door_LOD2's name");
            CollectionAssert.AreEquivalent(new[] { body0, near }, lods[0].renderers);
            CollectionAssert.AreEquivalent(new[] { body1, far }, lods[1].renderers);
        }

        [Test]
        public void CreateByNameTakesARenderersOwnGroupAsItsOwner()
        {
            var root = Node("Gate", null);
            var frame = new Renderer[3];
            for (int i = 0; i < 3; i++) frame[i] = Node("Frame_LOD" + i, root.transform, Tris(1)).GetComponent<Renderer>();
            var body0Node = Node("Body_LOD0", root.transform, Tris(2));
            var body0 = body0Node.GetComponent<Renderer>();
            var body1 = Node("Body_LOD1", body0Node.transform, Tris(1)).GetComponent<Renderer>();
            body0Node.AddComponent<LODGroup>().SetLODs(new[] { new LOD(.5f, new[] { body0 }), new LOD(.2f, new[] { body1 }) });

            LodHierarchy.CreateByName(root, false, out _, out _, out _, out int shortChains, out int off);
            Assert.AreEqual(1, shortChains, "Body_LOD0 and its child Body_LOD1 are one chain");
            Assert.AreEqual(1, off);
            Assert.IsTrue(body0.enabled && !body1.enabled);
        }

        [Test]
        public void CreateByNameKeepsTheOwnerOfTheSelectedRootsRendererInsideTheSelection()
        {
            var yard = Node("Yard", null);
            var root = Node("Body", yard.transform, Tris(2));
            var body0 = root.GetComponent<Renderer>();
            yard.AddComponent<LODGroup>().SetLODs(new[] { new LOD(.5f, new[] { body0 }) });
            var body1 = Node("Body_LOD1", root.transform, Tris(1)).GetComponent<Renderer>();
            for (int i = 0; i < 3; i++) Node("Frame_LOD" + i, root.transform, Tris(1));

            LodHierarchy.CreateByName(root, false, out _, out _, out _, out int shortChains, out int off);
            Assert.AreEqual(1, shortChains, "Body and its child Body_LOD1 are one chain, not the parent group's");
            Assert.AreEqual(1, off);
            Assert.IsTrue(body0.enabled && !body1.enabled);
        }

        [Test]
        public void CreateByNameMatchesAnUnsuffixedLod0WhateverItsCase()
        {
            var root = Node("Bin", null);
            var body0 = Node("body", root.transform, Tris(2)).GetComponent<Renderer>();
            var body1 = Node("Body_LOD1", root.transform, Tris(1)).GetComponent<Renderer>();

            var lods = LodHierarchy.CreateByName(root, false, out int levels, out _, out int withoutLods).GetLODs();
            Assert.AreEqual(2, levels);
            Assert.AreEqual(0, withoutLods, "body is Body_LOD1's LOD0");
            CollectionAssert.AreEqual(new[] { body0 }, lods[0].renderers);
            CollectionAssert.AreEqual(new[] { body1 }, lods[1].renderers);
        }

        [Test]
        public void CreateByNameClosesGapsEveryChainShares()
        {
            var root = Node("Lamp", null);
            var shade0 = Node("Shade_LOD0", root.transform, Tris(2)).GetComponent<Renderer>();
            var shade3 = Node("Shade_LOD3", root.transform, Tris(1)).GetComponent<Renderer>();
            var post0 = Node("Post_LOD0", root.transform, Tris(2)).GetComponent<Renderer>();
            var post3 = Node("Post_LOD3", root.transform, Tris(1)).GetComponent<Renderer>();

            var lg = LodHierarchy.CreateByName(root, false, out int levels, out _, out _, out int shortChains, out _);
            Assert.AreEqual(2, levels, "LOD0 and LOD3: gaps close up");
            Assert.AreEqual(0, shortChains, "no chain misses a level the group has");
            var lods = lg.GetLODs();
            CollectionAssert.AreEquivalent(new[] { shade0, post0 }, lods[0].renderers);
            CollectionAssert.AreEquivalent(new[] { shade3, post3 }, lods[1].renderers);
        }

        [Test]
        public void CreateByNamePutsAMeshWithoutLodsInTheOneLevelThereIs()
        {
            var root = Node("Crate", null);
            var body2 = Node("Body_LOD2", root.transform, Tris(1)).GetComponent<Renderer>();
            var handle = Node("Handle", root.transform, Tris(1)).GetComponent<Renderer>();

            var lg = LodHierarchy.CreateByName(root, false, out int levels, out _, out int withoutLods);
            Assert.AreEqual(1, levels, "a mesh without LODs joins the one level, it makes no level of its own");
            Assert.AreEqual(0, withoutLods);
            var lods = lg.GetLODs();
            CollectionAssert.AreEquivalent(new[] { body2, handle }, lods[0].renderers);
            Assert.AreEqual(0.01f, lods[0].screenRelativeTransitionHeight, 1e-6f, "a single level never culls");
        }

        [Test]
        public void CreateByNameWrapsARootHoldingPrefabInstancesWithGroupsOfTheirOwn()
        {
            // A folder of this run's own: the cleanup deletes nothing that was there before.
            string folder = AssetDatabase.GUIDToAssetPath(
                AssetDatabase.CreateFolder("Assets", "__MeshLabLodHierarchyTests_" + System.Guid.NewGuid().ToString("N")));
            try
            {
                var bike = Node("Bike", null);
                var bike0 = Node("Bike_LOD0", bike.transform, Tris(2)).GetComponent<Renderer>();
                bike.AddComponent<LODGroup>().SetLODs(new[] { new LOD(.5f, new[] { bike0 }) });
                var prefab = PrefabUtility.SaveAsPrefabAsset(bike, folder + "/Bike.prefab");
                var root = Node("Set", null);
                for (int i = 0; i < 2; i++)
                    scratch.Add(PrefabUtility.InstantiatePrefab(prefab, root.transform));
                Node("Ground_LOD0", root.transform, Tris(1));
                Node("Ground_LOD1", root.transform, Tris(1));

                var lg = LodHierarchy.CreateByName(root, false, out int levels, out int removed, out _);
                Assert.IsNotNull(lg, "a root holding nested prefabs with LODGroups is gathered, not refused");
                Assert.AreEqual(2, levels);
                Assert.AreEqual(2, removed, "the instances' own groups are replaced");
                Assert.AreEqual(1, root.GetComponentsInChildren<LODGroup>(true).Length);
            }
            finally
            {
                foreach (var o in scratch) if (o is GameObject go && go != null) Object.DestroyImmediate(go);
                scratch.RemoveAll(o => o is GameObject);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void CreateFromRenderersAndSiblings()
        {
            var root = Node("Chair", null);
            Node("A", root.transform, Tris(1));
            Node("B", root.transform, Tris(1));
            var lg = LodHierarchy.CreateFromRenderers(root, 0.5f, requireRenderers: true, out int count);
            Assert.AreEqual(2, count);
            Assert.AreEqual(2, lg.GetLODs()[0].renderers.Length);
            Assert.AreEqual(.5f, lg.GetLODs()[0].screenRelativeTransitionHeight);

            var empty = Node("Empty", null);
            Assert.IsNull(LodHierarchy.CreateFromRenderers(empty, 0.5f, requireRenderers: true, out _));
            Assert.IsNotNull(LodHierarchy.CreateFromRenderers(empty, 0.5f, requireRenderers: false, out _), "an empty group when none is required");
            Assert.AreSame(lg, LodHierarchy.CreateFromRenderers(root, 0.25f, requireRenderers: true, out _), "a root that already has a group keeps it");
            Assert.AreEqual(.25f, lg.GetLODs()[0].screenRelativeTransitionHeight, "and the group is rewritten");

            var parent = Node("Desk", null);
            var s0 = Node("Desk_LOD0", parent.transform, Tris(3));
            var s2 = Node("Desk_LOD2", parent.transform, Tris(1));
            var fromSiblings = LodHierarchy.CreateFromSiblings(new List<(GameObject, int)> { (s0, 0), (s2, 2) });
            Assert.AreSame(parent, fromSiblings.gameObject);
            Assert.AreEqual(2, fromSiblings.GetLODs().Length, "gaps close up");
            Assert.AreEqual(.01f, fromSiblings.GetLODs()[1].screenRelativeTransitionHeight, "the last level ends where the model is tiny");
        }

        [Test]
        public void CreateFromSiblingsSwitchesOnTheLodsThatAreOff()
        {
            var parent = Node("Desk", null);
            var near = Node("Desk_LOD0", parent.transform, Tris(3));
            var far = Node("Desk_LOD1", parent.transform);
            var farTop = Node("Top", far.transform, Tris(2)).GetComponent<Renderer>();
            var farLeg = Node("Leg", far.transform, Tris(1)).GetComponent<Renderer>();
            farLeg.enabled = false;
            var hull = Node("Desk_COL", far.transform, Tris(1));
            hull.SetActive(false);
            var drawnHull = Node("Desk_COL_Hull0", far.transform, Tris(1)).GetComponent<Renderer>();
            far.SetActive(false);

            var lods = LodHierarchy.CreateFromSiblings(LodGroupUtility.FindLodSiblings(parent)).GetLODs();

            CollectionAssert.AreEqual(new[] { near.GetComponent<Renderer>() }, lods[0].renderers);
            CollectionAssert.AreEquivalent(new[] { farTop, farLeg }, lods[1].renderers, "no empty level, and no collision mesh in it");
            Assert.IsTrue(far.activeSelf && farLeg.enabled, "what goes in is drawn");
            Assert.IsFalse(hull.activeSelf, "a collision mesh stays as it is");
            Assert.IsFalse(drawnHull.enabled && drawnHull.gameObject.activeInHierarchy, "nor is one drawn that only its level kept hidden");
        }

        // The same by names: a level that was off is switched on, the collision mesh filed under it is not drawn with it.
        [Test]
        public void CreateByNameKeepsACollisionMeshHiddenUnderALevelItSwitchesOn()
        {
            var root = Node("Cabinet", null);
            var body0 = Node("Body_LOD0", root.transform, Tris(4)).GetComponent<Renderer>();
            var body1Node = Node("Body_LOD1", root.transform, Tris(2));
            var body1 = body1Node.GetComponent<Renderer>();
            var hull = Node("Body_COL_Hull0", body1Node.transform, Tris(1)).GetComponent<Renderer>();
            var shown = Node("Cabinet_COL", root.transform, Tris(1)).GetComponent<Renderer>();
            body1Node.SetActive(false);

            var lods = LodHierarchy.CreateByName(root, false, out int levels, out _, out _).GetLODs();

            Assert.AreEqual(2, levels);
            CollectionAssert.AreEqual(new[] { body0 }, lods[0].renderers);
            CollectionAssert.AreEqual(new[] { body1 }, lods[1].renderers, "no collision mesh in a level");
            Assert.IsTrue(body1Node.activeSelf && body1.enabled, "what goes in is drawn");
            Assert.IsFalse(hull.enabled && hull.gameObject.activeInHierarchy, "a collision mesh that only its level kept hidden is not drawn now");
            Assert.IsTrue(shown.enabled && shown.gameObject.activeInHierarchy, "one that was drawn stays as it is");
        }

        [Test]
        public void ARebuildKeepsACollisionMeshHiddenUnderALevelItSwitchesOn()
        {
            var root = Node("Crate", null);
            var body0 = Node("Body_LOD0", root.transform, Tris(4)).GetComponent<Renderer>();
            var body1 = Node("Body_LOD1", root.transform, Tris(2)).GetComponent<Renderer>();
            Node("Lid_LOD0", root.transform, Tris(2));
            var lid1Node = Node("Lid_LOD1", root.transform, Tris(1));
            var lid1 = lid1Node.GetComponent<Renderer>();
            var hull = Node("Lid_COL", lid1Node.transform, Tris(1)).GetComponent<Renderer>();
            lid1.enabled = false;
            lid1Node.SetActive(false);
            var lg = root.AddComponent<LODGroup>();
            lg.SetLODs(new[] { new LOD(.5f, new[] { body0 }), new LOD(.1f, new[] { body1 }) });

            Assert.AreEqual(2, LodHierarchy.RebuildFromNames(lg, false, keepDistances: true));

            Assert.IsTrue(lid1.enabled && lid1Node.activeSelf, "the lid's level is switched on");
            CollectionAssert.DoesNotContain(lg.GetLODs()[1].renderers, hull);
            Assert.IsFalse(hull.enabled && hull.gameObject.activeInHierarchy, "its collision mesh was not drawn, and is not now");
        }

        [Test]
        public void CompactDropsNullRenderersAndOptionallyEmptySlots()
        {
            var root = Node("Chair", null);
            var lg = root.AddComponent<LODGroup>();
            var r = Node("Chair_LOD0", root.transform, Tris(1)).GetComponent<Renderer>();
            lg.SetLODs(new[] { new LOD(.5f, new[] { r, null }), new LOD(.25f, new Renderer[0]) });

            Assert.IsTrue(LodHierarchy.Compact(lg, removeEmptySlots: false));
            Assert.AreEqual(2, lg.GetLODs().Length);
            Assert.AreEqual(1, lg.GetLODs()[0].renderers.Length);
            Assert.IsFalse(LodHierarchy.Compact(lg, removeEmptySlots: false), "nothing left to do");
            Assert.IsTrue(LodHierarchy.Compact(lg, removeEmptySlots: true));
            Assert.AreEqual(1, lg.GetLODs().Length);
        }

        [Test]
        public void MoveRootMeshToChildMovesTheRootsMeshAlone()
        {
            var root = Node("Chair.01", null, Tris(5));
            root.GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            var lg = root.AddComponent<LODGroup>();
            Node("Low", root.transform, Tris(1));
            Node("Mid", root.transform, Tris(3));
            Node("Chair_COL", root.transform, Tris(1));
            Assert.IsFalse(LodHierarchy.RootRendererIsLod0(root, lg.GetLODs()));

            var lod0 = LodHierarchy.MoveRootMeshToChild(root);

            Assert.IsNull(root.GetComponent<MeshFilter>(), "the root is a pivot now");
            Assert.AreEqual("Chair_01_LOD0", lod0.name, "LOD0 under the sanitized base name");
            Assert.AreSame(root.transform, lod0.transform.parent);
            Assert.AreEqual(5 * 3, lod0.GetComponent<MeshFilter>().sharedMesh.triangles.Length);
            Assert.AreEqual(UnityEngine.Rendering.ShadowCastingMode.Off, lod0.GetComponent<MeshRenderer>().shadowCastingMode);
            CollectionAssert.AreEqual(new[] { "Low", "Mid", "Chair_COL", "Chair_01_LOD0" }, root.transform.Cast<Transform>().Select(t => t.name),
                "a part must not become a level for its triangle count");
            Assert.IsNull(LodHierarchy.MoveRootMeshToChild(root), "nothing left to move");
        }

        [Test]
        public void PartsOfOneLevelStayPartsWhenTheRootsMeshMoves()
        {
            var root = Node("Bench", null, Tris(6));
            var frame0 = Node("Frame_LOD0", root.transform, Tris(4)).GetComponent<Renderer>();
            var slat0 = Node("Slat_LOD0", root.transform, Tris(3)).GetComponent<Renderer>();
            var frame1 = Node("Frame_LOD1", root.transform, Tris(2)).GetComponent<Renderer>();
            var slat1 = Node("Slat_LOD1", root.transform, Tris(1)).GetComponent<Renderer>();
            var lg = root.AddComponent<LODGroup>();
            lg.SetLODs(new[] { new LOD(.5f, new[] { frame0, slat0 }), new LOD(.1f, new[] { frame1, slat1 }) });

            var moved = LodHierarchy.MoveRootMeshToChild(root).GetComponent<Renderer>();
            LodHierarchy.RebuildFromNames(lg, recursive: false, keepDistances: true);

            Assert.AreEqual("Slat_LOD0", slat0.name);
            Assert.AreEqual(2, lg.lodCount);
            CollectionAssert.AreEquivalent(new[] { frame0, slat0, moved }, lg.GetLODs()[0].renderers);
            CollectionAssert.AreEquivalent(new[] { frame1, slat1 }, lg.GetLODs()[1].renderers);
        }

        [Test]
        public void TheRootsMeshIsTheLod0ThatOtherNamesLack()
        {
            var root = Node("Chair (1)", null, Tris(5));
            var mesh1 = Node("ChairMesh_LOD1", root.transform, Tris(3)).GetComponent<Renderer>();
            var mesh2 = Node("ChairMesh_LOD2", root.transform, Tris(1)).GetComponent<Renderer>();
            var lg = root.AddComponent<LODGroup>();
            lg.SetLODs(new[] { new LOD(.5f, new[] { mesh1 }), new LOD(.1f, new[] { mesh2 }) });

            var moved = LodHierarchy.MoveRootMeshToChild(root);
            LodHierarchy.RebuildFromNames(lg, recursive: false, keepDistances: true);

            Assert.AreEqual("Chair_LOD0", moved.name, "without the number Unity gives a copy");
            Assert.AreEqual(3, lg.lodCount);
            CollectionAssert.AreEqual(new[] { moved.GetComponent<Renderer>() }, lg.GetLODs()[0].renderers);
            CollectionAssert.AreEqual(new[] { mesh1 }, lg.GetLODs()[1].renderers);
            CollectionAssert.AreEqual(new[] { mesh2 }, lg.GetLODs()[2].renderers);
        }

        [Test]
        public void APartWithoutANumberIsShownAtTheLod0MadeForTheRootsMesh()
        {
            var root = Node("Chair", null, Tris(5));
            var mesh1 = Node("ChairMesh_LOD1", root.transform, Tris(3)).GetComponent<Renderer>();
            var mesh2 = Node("ChairMesh_LOD2", root.transform, Tris(1)).GetComponent<Renderer>();
            var handle = Node("Handle", root.transform, Tris(1)).GetComponent<Renderer>();
            var lg = root.AddComponent<LODGroup>();
            lg.SetLODs(new[] { new LOD(.5f, new[] { mesh1, handle }), new LOD(.1f, new[] { mesh2, handle }) });

            var moved = LodHierarchy.MoveRootMeshToChild(root).GetComponent<Renderer>();
            LodHierarchy.RebuildFromNames(lg, recursive: false, keepDistances: true);

            Assert.AreEqual(3, lg.lodCount);
            CollectionAssert.AreEquivalent(new[] { moved, handle }, lg.GetLODs()[0].renderers, "gone near by, it would be missing where it was seen before");
            CollectionAssert.AreEquivalent(new[] { mesh1, handle }, lg.GetLODs()[1].renderers, "the root's mesh is shown at LOD0 alone");
            CollectionAssert.AreEquivalent(new[] { mesh2, handle }, lg.GetLODs()[2].renderers);
        }

        [Test]
        public void TheRootsMeshTakesNoNameAnotherLod0Has()
        {
            var root = Node("Chair", null, Tris(5));
            Node("Chair_LOD0", root.transform, Tris(4));
            Node("chair_2", root.transform, Tris(4));
            Assert.AreEqual("Chair_3_LOD0", LodHierarchy.MoveRootMeshToChild(root).name);
        }

        [Test]
        public void ARootMeshMovedToAChildIsInTheGroupThatShowsOnlyMeshesFurtherDown()
        {
            var root = Node("Chair", null, Tris(5));
            var seat = Node("Seat", root.transform);
            var seat0 = Node("Seat_LOD0", seat.transform, Tris(2)).GetComponent<Renderer>();
            var seat1 = Node("Seat_LOD1", seat.transform, Tris(1)).GetComponent<Renderer>();
            var lg = root.AddComponent<LODGroup>();
            lg.SetLODs(new[] { new LOD(.5f, new[] { seat0 }), new LOD(.1f, new[] { seat1 }) });

            LodHierarchy.MoveRootMeshToChild(root);
            LodHierarchy.RebuildFromNames(lg, recursive: false, keepDistances: true);

            var moved = root.transform.Find("Chair_LOD0").GetComponent<Renderer>();
            CollectionAssert.AreEquivalent(new[] { seat0, moved }, lg.GetLODs()[0].renderers);
            CollectionAssert.AreEqual(new[] { seat1 }, lg.GetLODs()[1].renderers);
        }

        [Test]
        public void RootRendererIsLod0WhenTheGroupSaysSo()
        {
            var root = Node("Chair", null, Tris(1));
            var lg = root.AddComponent<LODGroup>();
            lg.SetLODs(new[] { new LOD(.5f, new[] { root.GetComponent<Renderer>() }) });
            Assert.IsTrue(LodHierarchy.RootRendererIsLod0(root, lg.GetLODs()));
            Assert.IsFalse(LodHierarchy.RootRendererIsLod0(root, new LOD[0]));
        }

        [Test]
        public void ColliderComesFromTheFirstCollisionChildAndCanBeAssigned()
        {
            var root = Node("Chair", null);
            var col = Node("Chair_COL", root.transform, Tris(2));
            Assert.IsNotNull(LodHierarchy.AddColliderFromCollisionMesh(root));
            Assert.AreSame(col.GetComponent<MeshFilter>().sharedMesh, root.GetComponent<MeshCollider>().sharedMesh);
            Assert.IsFalse(col.GetComponent<MeshRenderer>().enabled, "the collision node no longer renders");
            Assert.IsNull(LodHierarchy.AddColliderFromCollisionMesh(root), "a root with a collider is left alone");

            var other = Tris(1);
            Assert.AreSame(other, LodHierarchy.AssignCollider(root, other).sharedMesh);
            Assert.IsNull(LodHierarchy.AddColliderFromCollisionMesh(Node("Bare", null)));
        }

        [Test]
        public void EveryHullOfAContainerGetsAConvexCollider()
        {
            var root = Node("Wall", null);
            var container = Node("Wall_COL", root.transform);
            var first = Node("Wall_COL_Hull0", container.transform, Solid());
            var second = Node("Wall_COL_Hull1", container.transform, Solid());
            var other = Node("Door_COL", root.transform, Tris(1));

            var collider = LodHierarchy.AddColliderFromCollisionMesh(root);

            Assert.AreSame(root, collider.gameObject, "the first hull, at the root's placement, collides on the root");
            Assert.AreSame(first.GetComponent<MeshFilter>().sharedMesh, collider.sharedMesh);
            Assert.IsTrue(collider.convex, "a hull collides as a convex shape");
            var next = second.GetComponent<MeshCollider>();
            Assert.IsNotNull(next, "one hull alone leaves the rest of the model open");
            Assert.IsTrue(next.convex);
            Assert.IsFalse(second.GetComponent<MeshRenderer>().enabled);
            Assert.IsNull(other.GetComponent<MeshCollider>(), "another part's collision mesh is left as before");
            Assert.IsNull(LodHierarchy.AddColliderFromCollisionMesh(root), "a second call adds nothing");
        }

        [Test]
        public void ACollisionMeshThatIsNoHullStaysNonConvex()
        {
            var root = Node("Chair", null);
            Node("Chair_COL", root.transform, Solid());
            Assert.IsFalse(LodHierarchy.AddColliderFromCollisionMesh(root).convex);
        }

        [Test]
        public void AHullAssignedToTheRootMakesItsColliderConvex()
        {
            var root = Node("Wall", null);
            var hull = Node("Wall_COL_Hull0", root.transform, Solid());
            var whole = Node("Wall_COL", root.transform, Solid());
            Assert.IsFalse(LodHierarchy.AssignCollider(root, whole.GetComponent<MeshFilter>().sharedMesh, whole.transform).convex);
            Assert.IsTrue(LodHierarchy.AssignCollider(root, hull.GetComponent<MeshFilter>().sharedMesh, hull.transform).convex);
        }

        [Test]
        public void ABoxColliderCountsAsTheModelsCollider()
        {
            var root = Node("Wall", null);
            var hull = Node("Wall_COL_Hull0", Node("Wall_COL", root.transform).transform);
            Assert.IsFalse(LodHierarchy.HasCollisionCollider(root));
            var box = hull.AddComponent<BoxCollider>();
            Assert.IsTrue(LodHierarchy.HasCollisionCollider(root), "a hull that is a box collides as a BoxCollider");
            box.isTrigger = true;
            Assert.IsFalse(LodHierarchy.HasCollisionCollider(root), "a trigger stops nothing");
            box.isTrigger = false;
            box.enabled = false;
            Assert.IsFalse(LodHierarchy.HasCollisionCollider(root));

            var solid = Node("Crate", null);
            Node("Crate_COL", solid.transform, Tris(1));
            solid.AddComponent<BoxCollider>();
            Assert.IsTrue(LodHierarchy.HasCollisionCollider(solid), "on the root too");
            Assert.IsNull(LodHierarchy.AddColliderFromCollisionMesh(solid), "it is not doubled with a MeshCollider");
        }

        [Test]
        public void ASphereOrACapsuleColliderCountsAsTheModelsCollider()
        {
            var root = Node("Ball", null);
            var hull = Node("Ball_COL_Hull0", Node("Ball_COL", root.transform).transform);
            Assert.IsFalse(LodHierarchy.HasCollisionCollider(root));
            var sphere = hull.AddComponent<SphereCollider>();
            Assert.IsTrue(LodHierarchy.HasCollisionCollider(root), "a round hull collides as a SphereCollider");
            sphere.isTrigger = true;
            Assert.IsFalse(LodHierarchy.HasCollisionCollider(root), "a trigger stops nothing");
            sphere.isTrigger = false;
            sphere.enabled = false;
            Assert.IsFalse(LodHierarchy.HasCollisionCollider(root));
            var capsule = hull.AddComponent<CapsuleCollider>();
            Assert.IsTrue(LodHierarchy.HasCollisionCollider(root), "a pill collides as a CapsuleCollider");
            capsule.enabled = false;
            Assert.IsFalse(LodHierarchy.HasCollisionCollider(root));

            var pill = Node("Barrel", null);
            Node("Barrel_COL", pill.transform, Tris(1));
            pill.AddComponent<CapsuleCollider>();
            Assert.IsTrue(LodHierarchy.HasCollisionCollider(pill), "on the root too");
            Assert.IsNull(LodHierarchy.AddColliderFromCollisionMesh(pill), "it is not doubled with a MeshCollider");
        }

        [Test]
        public void AnOffsetCollisionNodeKeepsItsCollider()
        {
            var root = Node("Bench", null);
            root.transform.position = new Vector3(5, 0, 0);
            var col = Node("Base_Concrete_COL", root.transform, Tris(2));
            col.transform.localPosition = new Vector3(.392f, 0, .002f);
            StringAssert.Contains($"position ({.392f:F3}, {0f:F3}, {.002f:F3})", LodHierarchy.OffsetFromRoot(root.transform, col.transform));

            var collider = LodHierarchy.AddColliderFromCollisionMesh(root);
            Assert.AreSame(col, collider.gameObject, "the collider stays where the mesh lies");
            Assert.IsNull(root.GetComponent<MeshCollider>());
            Assert.IsTrue(LodHierarchy.HasCollisionCollider(root));
            Assert.IsNull(LodHierarchy.AddColliderFromCollisionMesh(root), "a collision node with a collider counts");

            Assert.IsNull(LodHierarchy.AssignCollider(root, Tris(1), col.transform), "on the root the mesh would land elsewhere");
            Assert.IsNull(root.GetComponent<MeshCollider>());
        }

        [Test]
        public void AnInactiveOffsetCollisionNodeIsActivatedForItsCollider()
        {
            var root = Node("Bench", null);
            var col = Node("Seat_COL", root.transform, Tris(2));
            col.transform.localPosition = Vector3.right;
            var oldCollider = col.AddComponent<MeshCollider>();
            col.SetActive(false);
            Assert.IsFalse(LodHierarchy.HasCollisionCollider(root), "an inactive collider does not collide");
            Assert.AreSame(oldCollider, LodHierarchy.AddColliderFromCollisionMesh(root), "its own collider is reused");
            Assert.IsTrue(col.activeSelf); Assert.IsTrue(LodHierarchy.HasCollisionCollider(root));
        }

        [Test]
        public void AColliderWithoutAMeshDoesNotCount()
        {
            var root = Node("Bench", null);
            var col = Node("Seat_COL", root.transform, Tris(2));
            col.transform.localPosition = Vector3.right;
            var empty = col.AddComponent<MeshCollider>();
            empty.sharedMesh = null;
            Assert.IsFalse(LodHierarchy.HasCollisionCollider(root), "an empty collider does not collide");
            Assert.AreSame(empty, LodHierarchy.AddColliderFromCollisionMesh(root), "the empty collider takes the collision mesh");
            Assert.AreSame(col.GetComponent<MeshFilter>().sharedMesh, empty.sharedMesh);

            var other = Node("Chair", null);
            Node("Chair_COL", other.transform, Tris(1));
            other.AddComponent<MeshCollider>().sharedMesh = null;
            Assert.IsFalse(LodHierarchy.HasCollisionCollider(other));
            Assert.AreSame(other.GetComponent<MeshCollider>(), LodHierarchy.AddColliderFromCollisionMesh(other), "the root's empty collider is filled, not doubled");
            Assert.AreEqual(1, other.GetComponents<MeshCollider>().Length);
        }

        [Test]
        public void AnOffsetCollisionNodeUnderAnInactiveGroupIsSkipped()
        {
            var root = Node("Bench", null);
            var group = Node("Group", root.transform);
            var nested = Node("Back_COL", group.transform, Tris(1));
            nested.transform.localPosition = Vector3.up;
            group.SetActive(false);
            Assert.IsNull(LodHierarchy.AddColliderFromCollisionMesh(root));
            Assert.IsNull(nested.GetComponent<MeshCollider>());
            Assert.IsFalse(group.activeSelf, "an inactive group is not switched on");
        }

        [Test]
        public void TheOffsetIsMeasuredInWorldMetresUnderAScaledRoot()
        {
            var root = Node("Bench", null);
            root.transform.localScale = Vector3.one * 100f;
            var col = Node("Bench_COL", root.transform, Tris(1));
            col.transform.localPosition = new Vector3(5e-5f, 0, 0);
            Assert.IsNotNull(LodHierarchy.OffsetFromRoot(root.transform, col.transform), "5 mm in the world");
        }

        [Test]
        public void ACollisionNodeAtTheRootsPlacementGivesTheRootItsCollider()
        {
            var root = Node("Bench", null);
            root.transform.SetPositionAndRotation(new Vector3(5, 1, 0), Quaternion.Euler(0, 30, 0));
            var col = Node("Bench_COL", root.transform, Tris(2));
            col.transform.localPosition = new Vector3(0, 0, 5e-5f);
            Assert.IsNull(LodHierarchy.OffsetFromRoot(root.transform, col.transform), "within the tolerance");
            Assert.AreSame(root, LodHierarchy.AddColliderFromCollisionMesh(root).gameObject);
            Assert.AreSame(root.GetComponent<MeshCollider>(), LodHierarchy.AssignCollider(root, Tris(1), col.transform));
        }
    }
}
