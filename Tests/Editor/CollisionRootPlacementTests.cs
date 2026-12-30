// CollisionRootPlacementTests.cs — collision put at the model root's placement through the
// sidecar: the import step on a built hierarchy (a single node and a hull container keep
// their surface, a node sharing its mesh is left as it is), the choice of nodes, and the
// consumers both versions keep in place (CollisionConsumers: refusals, shear, the moves).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    public class CollisionRootPlacementTests
    {
        readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in owned) if (o) Object.DestroyImmediate(o);
            owned.Clear();
        }

        Mesh Box(string name)
        {
            var mesh = new Mesh { name = name };
            mesh.vertices = Enumerable.Range(0, 8).Select(i => new Vector3(i & 1, (i >> 1) & 1, (i >> 2) & 1) * .5f).ToArray();
            mesh.triangles = new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 };
            mesh.RecalculateNormals();
            owned.Add(mesh);
            return mesh;
        }

        static Transform Node(Transform parent, string name, Mesh mesh, Vector3 position, Quaternion rotation)
        {
            var node = new GameObject(name).transform;
            node.SetParent(parent, false);
            node.localPosition = position;
            node.localRotation = rotation;
            if (mesh != null) node.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            return node;
        }

        static Vector3[] World(Transform node)
            => node.GetComponent<MeshFilter>().sharedMesh.vertices.Select(v => node.localToWorldMatrix.MultiplyPoint3x4(v)).ToArray();

        [Test]
        public void IsTrs_RejectsAShearedMatrix()
        {
            var offset = Matrix4x4.TRS(new Vector3(.4f, 0, 0), Quaternion.Euler(0, 0, 45), new Vector3(2, 1, 1));
            Assert.IsTrue(CollisionConsumers.IsTrs(offset));
            Assert.IsTrue(CollisionConsumers.IsTrs(offset * offset.inverse), "an object that follows the node is set to identity");
            Assert.IsFalse(CollisionConsumers.IsTrs(offset.inverse), "an override at identity against a rotated, unevenly scaled node would need shear");
        }

        [Test]
        public void ApplyOnImport_PutsListedCollisionAtTheRootAndKeepsItsSurface()
        {
            var root = new GameObject("Bench"); owned.Add(root);
            root.transform.position = new Vector3(5, 0, 0);
            var seat = Node(root.transform, "Seat", Box("Seat"), Vector3.zero, Quaternion.identity);
            var col = Node(root.transform, "Seat_COL", Box("Seat_COL"), new Vector3(.392f, 0, .002f), Quaternion.Euler(0, 30, 0));
            var hulls = Node(root.transform, "Base_COL", null, new Vector3(0, .25f, 0), Quaternion.identity);
            var hull0 = Node(hulls, "Base_COL_Hull0", Box("Base_COL_Hull0"), Vector3.zero, Quaternion.identity);
            var hull1 = Node(hulls, "Base_COL_Hull1", Box("Base_COL_Hull1"), new Vector3(.5f, 0, 0), Quaternion.Euler(0, 0, 90));
            var shared = Node(root.transform, "Back_COL", seat.GetComponent<MeshFilter>().sharedMesh, new Vector3(0, 1, 0), Quaternion.identity);
            var before = new[] { col, hull0, hull1 }.ToDictionary(t => t, World);

            LogAssert.Expect(LogType.Warning, new Regex("'Back_COL' shares its mesh 'Seat' with another node"));
            LogAssert.Expect(LogType.Warning, new Regex("'Missing_COL' is not in the model"));
            CollisionRootPlacement.ApplyOnImport(root, new List<string> { "Seat_COL[0]", "Base_COL[0]", "Back_COL[0]", "Missing_COL[0]" }, "Bench.fbx");

            foreach (var node in new[] { col, hulls, hull0, hull1 })
                Assert.IsNull(LodHierarchy.OffsetFromRoot(root.transform, node), $"'{node.name}' sits at the root's placement");
            foreach (var pair in before)
            {
                var after = World(pair.Key);
                for (int i = 0; i < after.Length; i++)
                    Assert.Less(Vector3.Distance(pair.Value[i], after[i]), 1e-4f, $"'{pair.Key.name}' keeps its surface");
            }
            Assert.AreEqual(new Vector3(0, 1, 0), shared.localPosition, "a node sharing its mesh is left as it is");
        }

        [Test]
        public void ApplyOnImport_LeavesANodeTheClipsAnimateOrWhoseMeshASkinnedRendererShows()
        {
            var root = new GameObject("Bench"); owned.Add(root);
            var animated = Node(root.transform, "Seat_COL", Box("Seat_COL"), new Vector3(.4f, 0, 0), Quaternion.identity);
            var skinnedMesh = Box("Back_COL");
            var shown = Node(root.transform, "Back_COL", skinnedMesh, new Vector3(0, 1, 0), Quaternion.identity);
            Node(root.transform, "Back", null, Vector3.zero, Quaternion.identity).gameObject.AddComponent<SkinnedMeshRenderer>().sharedMesh = skinnedMesh;

            LogAssert.Expect(LogType.Warning, new Regex("'Seat_COL' has transform curves"));
            LogAssert.Expect(LogType.Warning, new Regex("'Back_COL' shares its mesh 'Back_COL' with another node"));
            CollisionRootPlacement.ApplyOnImport(root, new List<string> { "Seat_COL[0]", "Back_COL[0]" }, "Bench.fbx", new HashSet<string> { "Seat_COL" });

            Assert.AreEqual(new Vector3(.4f, 0, 0), animated.localPosition, "a node the clips animate is left as it is");
            Assert.AreEqual(new Vector3(0, 1, 0), shown.localPosition, "a mesh a skinned renderer shows too is left as it is");
        }

        [Test]
        public void Candidates_TakeOffsetCollisionChildrenOfTheRootThatCanMove()
        {
            var root = new GameObject("Bench"); owned.Add(root);
            var offset = new Vector3(.4f, 0, 0);
            Node(root.transform, "Seat_COL", Box("Seat_COL"), offset, Quaternion.identity);
            Node(root.transform, "Back_COL", Box("Back_COL"), Vector3.zero, Quaternion.identity);
            Node(root.transform, "Chair_COLOR", Box("Chair_COLOR"), offset, Quaternion.identity);
            var arm = Node(root.transform, "Arm_COL", Box("Arm_COL"), offset, Quaternion.identity);
            Node(arm, "Arm", Box("Arm"), Vector3.zero, Quaternion.identity);
            Node(root.transform, "Leg_COL", Box("Leg_COL"), offset, Quaternion.identity);

            var result = CollisionRootPlacement.Candidates(root, new HashSet<string> { "Leg_COL" }, out var skipped);

            CollectionAssert.AreEqual(new[] { "Seat_COL" }, result.Select(t => t.name).ToArray(), "at the root already, or no collision name: nothing to place");
            Assert.AreEqual(2, skipped.Count);
            StringAssert.Contains("'Arm_COL' holds 'Arm', which is no collision node", skipped[0]);
            StringAssert.Contains("'Leg_COL' has transform curves", skipped[1]);
        }

        [Test]
        public void Consumers_RefuseAnObjectWithChildrenAndAColliderAwayFromItsNode()
        {
            var mesh = Box("Seat_COL");
            var copy = Node(null, "Seat_COL", mesh, Vector3.zero, Quaternion.identity); owned.Add(copy.gameObject);
            Node(copy, "Added", null, Vector3.zero, Quaternion.identity);
            var holder = new GameObject("Holder"); owned.Add(holder);
            holder.AddComponent<MeshCollider>().sharedMesh = mesh;

            var consumers = CollisionConsumers.Scan("Assets/None.fbx", null, new Dictionary<Mesh, string> { { mesh, "Seat_COL[0]" } });

            Assert.AreEqual(2, consumers.Refusals.Count);
            StringAssert.Contains("'Seat_COL' has child objects of its own, which would move with 'Seat_COL'", consumers.Refusals[0]);
            StringAssert.Contains("'Holder' has a MeshCollider using 'Seat_COL' away from its node", consumers.Refusals[1]);
        }

        [Test]
        public void Consumers_KeepAnUnpackedCopyWhereItWas()
        {
            var mesh = Box("Seat_COL");
            var copy = Node(null, "Bench copy", null, new Vector3(3, 0, -2), Quaternion.Euler(0, 90, 0)); owned.Add(copy.gameObject);
            var node = Node(copy, "Seat_COL", mesh, new Vector3(.4f, 0, 0), Quaternion.Euler(0, 30, 0));
            var offset = CollisionConsumers.Local(node);
            var before = new Dictionary<string, Matrix4x4> { { "Seat_COL[0]", offset } };
            var after = new Dictionary<string, Matrix4x4> { { "Seat_COL[0]", Matrix4x4.identity } };
            var world = World(node);

            var consumers = CollisionConsumers.Scan("Assets/None.fbx", null, new Dictionary<Mesh, string> { { mesh, "Seat_COL[0]" } });
            CollectionAssert.IsEmpty(consumers.Refusals);
            CollectionAssert.IsEmpty(consumers.Problems(before, after));
            MeshTransform.BakeMatrix(mesh, offset);   // the change: the mesh takes its node's offset
            Assert.AreEqual((1, 0), consumers.Apply(before, after));

            Assert.IsNull(LodHierarchy.OffsetFromRoot(copy, node), "the copy's node takes the root's placement");
            var moved = World(node);
            for (int i = 0; i < world.Length; i++) Assert.Less(Vector3.Distance(world[i], moved[i]), 1e-4f, "its collision stays where it was");
        }

        [Test]
        public void Consumers_LeaveAnObjectTheUserMovedMeanwhileWhereItStands()
        {
            var mesh = Box("Seat_COL");
            var node = Node(null, "Seat_COL", mesh, new Vector3(.4f, 0, 0), Quaternion.identity); owned.Add(node.gameObject);
            var before = new Dictionary<string, Matrix4x4> { { "Seat_COL[0]", CollisionConsumers.Local(node) } };
            var after = new Dictionary<string, Matrix4x4> { { "Seat_COL[0]", Matrix4x4.identity } };
            var consumers = CollisionConsumers.Scan("Assets/None.fbx", null, new Dictionary<Mesh, string> { { mesh, "Seat_COL[0]" } });
            consumers.ApplyToScenes(before, after);
            node.localPosition = new Vector3(0, 7, 0);
            LogAssert.Expect(LogType.Warning, new Regex("'Seat_COL' was moved meanwhile"));
            consumers.SetScenesBack();
            Assert.AreEqual(new Vector3(0, 7, 0), node.localPosition);
        }

        [Test]
        public void ChangeWatch_CountsAPrefabImportedWhileTheFileIsWritten()
        {
            using var watch = new ChangeWatch();
            watch.Start();
            watch.WritingFile = true;
            ChangeWatch.AfterImports(new[] { "Assets/Crate.fbx", "Packages/Kit/Lamp.prefab" }, Array.Empty<string>());
            Assert.IsFalse(watch.Changed, "neither may hold a copy the write has to keep in place");
            ChangeWatch.AfterImports(new[] { "Assets/Crate.prefab" }, Array.Empty<string>());
            Assert.IsTrue(watch.Changed);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ChangeWatch_PrefabChangesStillReachTheWriteWhenAnImportListenerFails(bool removed)
        {
            using var watch = new ChangeWatch();
            watch.Start();
            watch.WritingFile = true;
            var failure = new InvalidOperationException("preview import failed");
            void Fail(List<string> paths) => throw failure;
            ChangeWatch.Imported += Fail;
            try
            {
                var present = new[] { removed ? "Assets/Crate.fbx" : "Assets/Crate.prefab" };
                var gone = removed ? new[] { "Assets/Crate.prefab" } : Array.Empty<string>();
                Assert.AreSame(failure, Assert.Throws<InvalidOperationException>(() => ChangeWatch.AfterImports(present, gone)));
                Assert.IsTrue(watch.Changed, "the write must hear the prefab change even when a preview listener fails");
            }
            finally { ChangeWatch.Imported -= Fail; }
        }

        [Test]
        public void Consumers_SetAMovedSceneObjectBackAtTheTransformItHad()
        {
            var mesh = Box("Seat_COL");
            var copy = Node(null, "Bench copy", null, new Vector3(3, 0, -2), Quaternion.Euler(0, 90, 0)); owned.Add(copy.gameObject);
            var node = Node(copy, "Seat_COL", mesh, new Vector3(.4f, 0, 0), Quaternion.Euler(0, 30, 0));
            var (position, rotation, scale) = (node.localPosition, node.localRotation, node.localScale);
            var before = new Dictionary<string, Matrix4x4> { { "Seat_COL[0]", CollisionConsumers.Local(node) } };
            var after = new Dictionary<string, Matrix4x4> { { "Seat_COL[0]", Matrix4x4.identity } };
            var consumers = CollisionConsumers.Scan("Assets/None.fbx", null, new Dictionary<Mesh, string> { { mesh, "Seat_COL[0]" } });

            consumers.ApplyToScenes(before, after);
            Assert.AreEqual(1, consumers.Moved);
            Assert.AreNotEqual(position, node.localPosition);
            consumers.SetScenesBack();

            Assert.AreEqual((position, rotation, scale), (node.localPosition, node.localRotation, node.localScale), "exactly as it stood: the mesh did not move after all");
            Assert.AreEqual(0, consumers.Moved);
        }

        // A project of two models: A_Red is a variant of Crate and stands in A_Yard, Lamp's material names its prefab
        // (a cycle), and Fence uses neither.
        static readonly Dictionary<string, string[]> Project = new Dictionary<string, string[]>
        {
            { "Assets/A_Red.prefab", new[] { "Assets/Crate.prefab", "Assets/Red.mat" } },
            { "Assets/Crate.prefab", new[] { "Assets/Crate.fbx", "Assets/Crate.prefab" } },
            { "Assets/A_Yard.prefab", new[] { "Assets/A_Red.prefab", "Assets/Lamp.prefab" } },
            { "Assets/Lamp.prefab", new[] { "Assets/Lamp.fbx" } },
            { "Assets/Lamp.fbx", new[] { "Assets/Lamp.mat" } },
            { "Assets/Lamp.mat", new[] { "Assets/Lamp.prefab" } },
            { "Assets/Fence.prefab", new[] { "Assets/Fence.fbx" } },
        };

        [Test]
        public void ProjectPrefabs_ReadsEachAssetOnceForEveryModelAndPutsABaseBeforeWhatIsBuiltOnIt()
        {
            var read = new List<string>();
            var project = new CollisionConsumers.ProjectPrefabs(() => Project.Keys.Where(k => k.EndsWith(".prefab", StringComparison.Ordinal)),
                at => { read.Add(at); return Project.TryGetValue(at, out var uses) ? uses : Array.Empty<string>(); });
            void Read()
            {
                float last = 0f;
                using var steps = project.Reading();
                while (steps.MoveNext())
                {
                    Assert.GreaterOrEqual(steps.Current, last, "the share done never goes back");
                    last = steps.Current;
                }
            }

            Read();
            CollectionAssert.AreEqual(new[] { "Assets/Crate.prefab", "Assets/A_Red.prefab", "Assets/A_Yard.prefab" }, project.UsersOf("Assets/Crate.fbx"));
            Read();
            CollectionAssert.AreEqual(new[] { "Assets/Lamp.prefab", "Assets/A_Yard.prefab" }, project.UsersOf("Assets/Lamp.fbx"), "a cycle through the model's own material");
            CollectionAssert.IsEmpty(project.UsersOf("Assets/Bench.fbx"));
            CollectionAssert.AllItemsAreUnique(read, "one read of an asset, however many models are asked for");
            int once = read.Count;
            project.Changed(new[] { "Assets/A_Red.prefab" }, new[] { "Assets/A_Yard.prefab" });
            Read();
            CollectionAssert.AreEqual(new[] { "Assets/A_Red.prefab" }, read.Skip(once), "only what changed is read again");
            CollectionAssert.AreEqual(new[] { "Assets/Crate.prefab", "Assets/A_Red.prefab" }, project.UsersOf("Assets/Crate.fbx"));
            CollectionAssert.AreEqual(new[] { "Assets/Lamp.prefab" }, project.UsersOf("Assets/Lamp.fbx"), "a prefab deleted uses nothing");
        }

        [Test]
        public void ClearUv2Entries_TakesTheUv2AndKeepsEverythingElse()
        {
            WithSidecar((fbx, sidecar) =>
            {
                SidecarStore.SetCollisionAtRoot(fbx, new[] { "Seat_COL[0]" });
                Assert.IsNull(SidecarStore.LoadSettings(sidecar), "a sidecar no settings were saved in has none");
                SidecarStore.SaveSettings(sidecar, settings => { });
                Assert.IsNotNull(SidecarStore.LoadSettings(sidecar), "saved settings, the defaults included");
                var data = SidecarStore.Load(fbx);
                data.collisionEntries.Add(new CollisionMeshEntry { meshGroupKey = "Seat" });
                data.collisionPlan = new CollisionPlan.Model { maxTriangles = 200 };
                SidecarStore.Save(data);
                Assert.AreEqual(0, SidecarStore.ClearUv2Entries(new[] { fbx }), "no UV2 to take");
                SidecarStore.SaveEntries(fbx, new[] { new MeshUv2Entry { meshName = "Seat" } });

                Assert.AreEqual(1, SidecarStore.ClearUv2Entries(new[] { fbx }));

                var kept = SidecarStore.Load(fbx);
                Assert.IsNotNull(kept, "the sidecar stays for what it still holds");
                Assert.AreEqual(0, kept.entries.Count, "its UV2 is gone");
                Assert.AreEqual(1, kept.collisionEntries.Count, "the saved collision stays");
                Assert.AreEqual(200, kept.collisionPlan.maxTriangles, "and the plan it was made by");
                CollectionAssert.AreEqual(new[] { "Seat_COL[0]" }, SidecarStore.CollisionAtRoot(fbx), "and the nodes placed at the root");
                Assert.IsNotNull(SidecarStore.LoadSettings(sidecar), "and the settings");
                kept.toolSettings = new ToolSettings { atlasResolution = 2048 };   // as saved before ToolSettings.saved
                SidecarStore.Save(kept);
                Assert.AreEqual(2048, SidecarStore.LoadSettings(sidecar)?.atlasResolution, "older settings count when they differ from the defaults");
            });
        }

        [Test]
        public void ClearUv2Entries_KeepsASidecarThatHoldsOnlyAPlan_AndDeletesAnEmptyOne()
        {
            WithSidecar((fbx, sidecar) =>
            {
                SidecarStore.SaveEntries(fbx, new[] { new MeshUv2Entry { meshName = "Seat" } });
                var data = SidecarStore.Load(fbx);
                data.collisionPlan = new CollisionPlan.Model { maxTriangles = 200 };
                SidecarStore.Save(data);
                SidecarStore.ClearUv2Entries(new[] { fbx });
                Assert.AreEqual(200, SidecarStore.Load(fbx)?.collisionPlan.maxTriangles, "a plan with no collision made yet is work of the user's too");

                SidecarStore.Load(fbx).collisionPlan = new CollisionPlan.Model();
                SidecarStore.SaveEntries(fbx, new[] { new MeshUv2Entry { meshName = "Seat" } });
                SidecarStore.ClearUv2Entries(new[] { fbx });
                Assert.IsFalse(SidecarStore.Exists(fbx), "nothing left to keep");
            });
        }

        [Test]
        public void ClearCollisionEntries_TakesTheCollisionAndKeepsThePlanAndTheUv2()
        {
            WithSidecar((fbx, sidecar) =>
            {
                Assert.AreEqual(0, SidecarStore.ClearCollisionEntries(new[] { fbx }), "no sidecar at all");
                SidecarStore.SaveEntries(fbx, new[] { new MeshUv2Entry { meshName = "Seat" } });
                var data = SidecarStore.Load(fbx);
                data.collisionEntries.Add(new CollisionMeshEntry { sourceMeshName = "Seat" });
                data.collisionPlan = new CollisionPlan.Model { maxTriangles = 200 };
                SidecarStore.Save(data);
                Assert.AreEqual(1, SidecarStore.CollisionCount(fbx));

                Assert.AreEqual(1, SidecarStore.ClearCollisionEntries(new[] { fbx }));

                var kept = SidecarStore.Load(fbx);
                Assert.AreEqual(0, SidecarStore.CollisionCount(fbx), "the collision is gone");
                Assert.AreEqual(1, kept.entries.Count, "the saved UV2 stays");
                Assert.AreEqual(200, kept.collisionPlan.maxTriangles, "and how the collision was made");
                Assert.AreEqual(0, SidecarStore.ClearCollisionEntries(new[] { fbx }), "nothing left to take");

                kept.entries.Clear();
                kept.collisionPlan = new CollisionPlan.Model();
                kept.collisionEntries.Add(new CollisionMeshEntry { sourceMeshName = "Seat" });
                SidecarStore.Save(kept);
                SidecarStore.ClearCollisionEntries(new[] { fbx });
                Assert.IsFalse(SidecarStore.Exists(fbx), "a sidecar with nothing left goes");
            });
        }

        static void WithSidecar(Action<string, string> test)
        {
            if (!AssetDatabase.IsValidFolder("Assets/UnityMeshLab")) AssetDatabase.CreateFolder("Assets", "UnityMeshLab");
            string fbx = "Assets/UnityMeshLab/Placement-" + Guid.NewGuid().ToString("N") + ".fbx";
            string sidecar = SidecarStore.PathFor(fbx);
            try { test(fbx, sidecar); }
            finally { AssetDatabase.DeleteAsset(sidecar); }
        }

        [Test]
        public void NodeName_ReadsTheNameBackFromAPath()
        {
            var root = new GameObject("Bench"); owned.Add(root);
            var node = Node(root.transform, "Seat COL/1", null, Vector3.zero, Quaternion.identity);
            Assert.AreEqual("Seat COL/1", CollisionHierarchyAnalyzer.NodeName(CollisionHierarchyAnalyzer.RelativePath(root.transform, node)));
        }
    }
}
