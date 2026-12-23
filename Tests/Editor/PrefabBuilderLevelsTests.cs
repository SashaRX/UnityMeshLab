using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    // LOD Setup's names and LOD levels written at the level Names & LOD levels picks: the
    // instance's overrides, or the prefab the instance comes from, loaded, edited and saved.
    public sealed class PrefabBuilderLevelsTests
    {
        const string Folder = "Assets/__MeshLabPrefabBuilderLevelsTests";
        const string PrefabPath = Folder + "/Crate.prefab";
        GameObject instance;

        [SetUp]
        public void CreatePrefab()
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", Folder.Substring("Assets/".Length));
            var go = new GameObject("Crate", typeof(LODGroup));
            var lod0 = GameObject.CreatePrimitive(PrimitiveType.Cube); lod0.name = "Crate_LOD0"; lod0.transform.SetParent(go.transform, false);
            var lod1 = GameObject.CreatePrimitive(PrimitiveType.Cube); lod1.name = "Crate_LOD1"; lod1.transform.SetParent(go.transform, false);
            Object.DestroyImmediate(lod0.GetComponent<Collider>());
            Object.DestroyImmediate(lod1.GetComponent<Collider>());
            go.GetComponent<LODGroup>().SetLODs(new[]
            {
                new LOD(.5f, new Renderer[] { lod0.GetComponent<Renderer>() }),
                new LOD(.1f, new Renderer[] { lod1.GetComponent<Renderer>() }),
            });
            var prefab = PrefabUtility.SaveAsPrefabAsset(go, PrefabPath);
            Object.DestroyImmediate(go);
            instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        }

        [TearDown]
        public void Cleanup()
        {
            if (instance) Object.DestroyImmediate(instance);
            AssetDatabase.DeleteAsset(Folder);
        }

        static GameObject Saved() => AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);

        bool AtPrefab(EditTargetWrite.Edit edit) => EditTargetWrite.Run(EditTargetChain.Resolve(instance).NearestPrefab, instance, "Test", edit);

        [Test]
        public void RenameAtThePrefabIsSavedThere()
        {
            var lod1 = instance.transform.Find("Crate_LOD1").gameObject;
            var names = new[] { new System.Collections.Generic.KeyValuePair<GameObject, string>(lod1, "Crate_LOD2") };

            Assert.IsTrue(AtPrefab((root, map) => PrefabBuilderTool.RenameMapped(names, map)));
            Assert.IsNotNull(Saved().transform.Find("Crate_LOD2"));
            Assert.IsFalse(PrefabUtility.GetObjectOverrides(instance).Any(o => o.instanceObject == lod1), "The instance takes the name from the prefab.");
        }

        [Test]
        public void AddedLevelIsSavedInThePrefab()
        {
            var shown = instance.GetComponent<LODGroup>();
            Assert.IsTrue(AtPrefab((root, map) => PrefabBuilderTool.AddLevel(map(shown.gameObject).GetComponent<LODGroup>())));
            Assert.AreEqual(3, Saved().GetComponent<LODGroup>().lodCount);
        }

        static float[] Heights(LODGroup lodGroup) => lodGroup.GetLODs().Select(lod => lod.screenRelativeTransitionHeight).ToArray();

        [Test]
        public void AnAddedLevelHasRoomBeforeTheModelIsHidden()
        {
            var lodGroup = instance.GetComponent<LODGroup>();
            var lods = lodGroup.GetLODs();
            lods[1].screenRelativeTransitionHeight = .01f;
            lodGroup.SetLODs(lods);

            Assert.IsTrue(PrefabBuilderTool.AddLevel(lodGroup));

            Assert.That(Heights(lodGroup), Is.EqualTo(new[] { .5f, .25f, .01f }).Within(1e-5f),
                "Put after the last level's 1 %, the new one would show only between 0.5 % and 1 % of the screen.");
            Assert.IsEmpty(lodGroup.GetLODs()[2].renderers);

            lodGroup.SetLODs(new[] { new LOD(.01f, lods[0].renderers) });
            Assert.IsTrue(PrefabBuilderTool.AddLevel(lodGroup));
            Assert.That(Heights(lodGroup), Is.EqualTo(new[] { .5f, .01f }).Within(1e-5f), "A group made of one level gives the second its room too.");
        }

        [Test]
        public void AnAddedLevelNeverHidesTheModelSooner()
        {
            var lodGroup = instance.GetComponent<LODGroup>();
            var lods = lodGroup.GetLODs();
            // Unity's own distances of a new LODGroup: half of the level before the new one is under the 10 % it was hidden at.
            lodGroup.SetLODs(new[] { new LOD(.6f, lods[0].renderers), new LOD(.3f, lods[1].renderers), new LOD(.1f, new Renderer[0]) });
            Assert.IsTrue(PrefabBuilderTool.AddLevel(lodGroup));
            Assert.That(Heights(lodGroup), Is.EqualTo(new[] { .6f, .3f, .15f, .075f }).Within(1e-5f));

            lodGroup.SetLODs(new[] { new LOD(.01f, lods[0].renderers) { fadeTransitionWidth = .4f } });
            Assert.IsTrue(PrefabBuilderTool.AddLevel(lodGroup));
            Assert.AreEqual(.4f, lodGroup.GetLODs()[0].fadeTransitionWidth, 1e-5f, "The level keeps its cross-fade.");
        }

        [Test]
        public void AfterARemovedLevelTheModelIsHiddenWhereItWas()
        {
            var lodGroup = instance.GetComponent<LODGroup>();
            var lods = lodGroup.GetLODs();
            LOD[] Three() => new[] { new LOD(.5f, lods[0].renderers), new LOD(.25f, lods[1].renderers), new LOD(.01f, new Renderer[0]) };

            lodGroup.SetLODs(Three());
            Assert.IsTrue(PrefabBuilderTool.RemoveLevel(lodGroup, 2, 3));
            Assert.That(Heights(lodGroup), Is.EqualTo(new[] { .5f, .01f }).Within(1e-5f), "The kept level's 25 % was only its switch to the level removed.");

            lodGroup.SetLODs(Three());
            Assert.IsTrue(PrefabBuilderTool.RemoveLevel(lodGroup, 1, 3));
            Assert.That(Heights(lodGroup), Is.EqualTo(new[] { .5f, .01f }).Within(1e-5f), "The other levels keep their distances.");
        }

        [Test]
        public void RemoveIsRefusedWhereTheLevelCountDiffers()
        {
            var lodGroup = instance.GetComponent<LODGroup>();
            Assert.IsFalse(PrefabBuilderTool.RemoveLevel(lodGroup, 1, 3), "The tab showed three levels: index 1 names another level here.");
            Assert.AreEqual(2, lodGroup.lodCount);
            Assert.IsTrue(PrefabBuilderTool.RemoveLevel(lodGroup, 1, 2));
            Assert.AreEqual(1, lodGroup.lodCount);
        }

        [Test]
        public void ARemovedLevelsObjectsGoToTheLevelBefore()
        {
            var lodGroup = instance.GetComponent<LODGroup>();
            var lod0 = instance.transform.Find("Crate_LOD0").GetComponent<Renderer>();
            var lod1 = instance.transform.Find("Crate_LOD1").GetComponent<Renderer>();

            Assert.IsTrue(PrefabBuilderTool.RemoveLevel(lodGroup, 1, 2));
            CollectionAssert.AreEquivalent(new[] { lod0, lod1 }, lodGroup.GetLODs()[0].renderers,
                "An object in no level is drawn at every distance over the others.");
        }

        [Test]
        public void ARemovedFirstLevelsObjectsGoToTheNext()
        {
            var lodGroup = instance.GetComponent<LODGroup>();
            var lod0 = instance.transform.Find("Crate_LOD0").GetComponent<Renderer>();
            var lod1 = instance.transform.Find("Crate_LOD1").GetComponent<Renderer>();

            Assert.IsTrue(PrefabBuilderTool.RemoveLevel(lodGroup, 0, 2));
            var lods = lodGroup.GetLODs();
            Assert.AreEqual(1, lods.Length);
            CollectionAssert.AreEquivalent(new[] { lod0, lod1 }, lods[0].renderers);
            Assert.AreEqual(.1f, lods[0].screenRelativeTransitionHeight, 1e-5f, "The level kept has its own distance.");
        }

        [Test]
        public void NormalizeIsRefusedWhereAPlacementCannotGoIntoAMesh()
        {
            var root = instance.transform;
            Assert.IsNull(PrefabBuilderTool.NormalizeBlockedBy(root), "Meshes right under the root take their own placement.");
            root.Find("Crate_LOD1").localPosition = Vector3.right;
            root.localScale = Vector3.one * 2f;
            Assert.IsNull(PrefabBuilderTool.NormalizeBlockedBy(root), "And the root's scale.");

            var group = new GameObject("Lids");
            group.transform.SetParent(root, false);
            var lid = GameObject.CreatePrimitive(PrimitiveType.Cube);
            lid.name = "Lid_LOD0";
            lid.transform.SetParent(group.transform, false);
            StringAssert.Contains("Lids", PrefabBuilderTool.NormalizeBlockedBy(root), "A mesh inside a group would change its size with the root's scale.");
            root.localScale = Vector3.one;
            Assert.IsNull(PrefabBuilderTool.NormalizeBlockedBy(root), "Without a scale on the root the group stays where it is.");

            lid.transform.SetParent(root.Find("Crate_LOD1"), false);
            StringAssert.Contains("Lid_LOD0", PrefabBuilderTool.NormalizeBlockedBy(root), "It would move with the placement taken off its parent.");
        }

        [Test]
        public void NormalizeIsRefusedWhereItWouldMoveACollider()
        {
            var root = instance.transform;
            var lod1 = root.Find("Crate_LOD1");
            var box = lod1.gameObject.AddComponent<BoxCollider>();
            Assert.IsNull(PrefabBuilderTool.NormalizeBlockedBy(root), "Without a placement nothing moves.");
            lod1.localPosition = Vector3.right;
            string blocked = PrefabBuilderTool.NormalizeBlockedBy(root);
            StringAssert.Contains("Crate_LOD1", blocked);
            StringAssert.Contains("Box Collider", blocked);

            Object.DestroyImmediate(box);
            lod1.gameObject.AddComponent<MeshCollider>().sharedMesh = lod1.GetComponent<MeshFilter>().sharedMesh;
            Assert.IsNull(PrefabBuilderTool.NormalizeBlockedBy(root), "A mesh collider takes the placement into its mesh.");

            instance.AddComponent<SphereCollider>();
            Assert.IsNull(PrefabBuilderTool.NormalizeBlockedBy(root), "The root itself does not move.");
            root.localScale = Vector3.one * 2f;
            StringAssert.Contains("Sphere Collider", PrefabBuilderTool.NormalizeBlockedBy(root), "It would lose the root's scale.");
        }

        [Test]
        public void NormalizeIsRefusedWhereItWouldMoveALight()
        {
            var root = instance.transform;
            var lod1 = root.Find("Crate_LOD1");
            var lamp = lod1.gameObject.AddComponent<Light>();
            Assert.IsNull(PrefabBuilderTool.NormalizeBlockedBy(root), "Without a placement nothing moves.");
            lod1.localPosition = Vector3.up * 2f;
            string blocked = PrefabBuilderTool.NormalizeBlockedBy(root);
            StringAssert.Contains("Crate_LOD1", blocked);
            StringAssert.Contains("Light", blocked);

            Object.DestroyImmediate(lamp);
            instance.AddComponent<Light>();
            root.localScale = Vector3.one * 2f;
            Assert.IsNull(PrefabBuilderTool.NormalizeBlockedBy(root), "The root itself does not move.");
        }

        static GameObject Cube(string name, Transform parent)
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = name;
            if (parent != null) cube.transform.SetParent(parent, false);
            return cube;
        }

        static void Normalize(LODGroup lodGroup)
        {
            var ctx = new UvToolContext();
            ctx.Refresh(lodGroup);
            var tool = new PrefabBuilderTool();
            tool.OnActivate(ctx, null);
            try
            {
                typeof(PrefabBuilderTool).GetMethod("NormalizeHierarchy", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(tool, null);
            }
            finally { tool.OnDeactivate(); }
        }

        [Test]
        public void NormalizeLeavesAMeshInNoLevelDrawnAtEveryDistance()
        {
            var root = new GameObject("Bench");
            try
            {
                var frame0 = Cube("Frame_LOD0", root.transform).GetComponent<Renderer>();
                var frame1 = Cube("Frame_LOD1", root.transform).GetComponent<Renderer>();
                var sign = Cube("Sign", root.transform);
                var lodGroup = root.AddComponent<LODGroup>();
                lodGroup.SetLODs(new[] { new LOD(.5f, new[] { frame0 }), new LOD(.1f, new[] { frame1 }) });

                // The second time the frame's levels stand in a group of their own, and only the sign right under the root.
                for (int time = 0; time < 2; time++)
                {
                    Normalize(lodGroup);
                    Assert.AreEqual("Sign", sign.name);
                    var lods = lodGroup.GetLODs();
                    Assert.AreEqual(2, lods.Length);
                    CollectionAssert.AreEqual(new[] { frame0 }, lods[0].renderers, "In LOD0 alone the sign would be gone from LOD1 on.");
                    CollectionAssert.AreEqual(new[] { frame1 }, lods[1].renderers);
                }
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void NormalizeNamesTheLevelsAfterTheRootBesideAMeshInNoLevelFurtherDown()
        {
            var root = new GameObject("Crate");
            try
            {
                var high = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                high.name = "High";
                high.transform.SetParent(root.transform, false);
                var low = Cube("Low", root.transform);
                var handles = new GameObject("Handles");
                handles.transform.SetParent(root.transform, false);
                Cube("Handle_LOD0", handles.transform);
                var lodGroup = root.AddComponent<LODGroup>();
                var levels = new[] { high.GetComponent<Renderer>(), low.GetComponent<Renderer>() };
                lodGroup.SetLODs(new[] { new LOD(.5f, new[] { levels[0] }), new LOD(.1f, new[] { levels[1] }) });

                Normalize(lodGroup);

                Assert.AreEqual("Crate_LOD0", high.name);
                Assert.AreEqual("Crate_LOD1", low.name, "one part of two LODs, not High and Low of one each");
                var lods = lodGroup.GetLODs();
                Assert.AreEqual(2, lods.Length);
                CollectionAssert.AreEqual(new[] { levels[0] }, lods[0].renderers, "in LOD0 alone the handle would be gone at LOD1");
                CollectionAssert.AreEqual(new[] { levels[1] }, lods[1].renderers);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void NormalizeMovesTheRootsMeshToAChildInItsLevel()
        {
            var root = Cube("Crate", null);
            try
            {
                var body1 = Cube("Body_LOD1", root.transform).GetComponent<Renderer>();
                var lodGroup = root.AddComponent<LODGroup>();
                lodGroup.SetLODs(new[] { new LOD(.5f, new[] { root.GetComponent<Renderer>() }), new LOD(.1f, new[] { body1 }) });

                Normalize(lodGroup);

                var lods = lodGroup.GetLODs();
                Assert.AreEqual(2, lods.Length);
                CollectionAssert.AreEqual(new[] { root.transform.Find("Crate_LOD0").GetComponent<Renderer>() }, lods[0].renderers);
                CollectionAssert.AreEqual(new[] { body1 }, lods[1].renderers);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void APlacementGoesIntoCopiesAndUndoTakesThemAway()
        {
            var mesh = new Mesh { name = "Post", vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };
            var left = new GameObject("Post_LOD0", typeof(MeshFilter), typeof(MeshRenderer), typeof(MeshCollider));
            var right = new GameObject("Post_LOD1", typeof(MeshFilter), typeof(MeshRenderer));
            try
            {
                left.GetComponent<MeshFilter>().sharedMesh = mesh;
                left.GetComponent<MeshCollider>().sharedMesh = mesh;
                right.GetComponent<MeshFilter>().sharedMesh = mesh;
                Undo.IncrementCurrentGroup();

                var baked = new PrefabBuilderTool.BakedMeshes();
                var by = Matrix4x4.Translate(Vector3.right * 3f);
                PrefabBuilderTool.BakeMatrixIntoMesh(left.GetComponent<MeshFilter>(), by, baked);
                PrefabBuilderTool.BakeMatrixIntoColliders(left.transform, by, baked);
                PrefabBuilderTool.BakeMatrixIntoMesh(right.GetComponent<MeshFilter>(), by, baked);

                var copy = left.GetComponent<MeshFilter>().sharedMesh;
                Assert.AreNotSame(mesh, copy, "Undo would not bring the vertices of a mesh changed in place back.");
                Assert.AreEqual(Vector3.zero, mesh.vertices[0]);
                Assert.AreEqual(3f, copy.vertices[0].x, 1e-5f);
                Assert.AreSame(copy, left.GetComponent<MeshCollider>().sharedMesh, "The collision goes where the mesh goes.");
                Assert.AreSame(copy, right.GetComponent<MeshFilter>().sharedMesh, "One mesh on two objects takes a placement once.");

                Undo.PerformUndo();
                Assert.AreSame(mesh, left.GetComponent<MeshFilter>().sharedMesh);
                Assert.AreSame(mesh, left.GetComponent<MeshCollider>().sharedMesh);
                Assert.AreSame(mesh, right.GetComponent<MeshFilter>().sharedMesh);
            }
            finally
            {
                Object.DestroyImmediate(left);
                Object.DestroyImmediate(right);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void MovedRendererLeavesWhicheverLevelHeldIt()
        {
            var lodGroup = instance.GetComponent<LODGroup>();
            var lod1 = instance.transform.Find("Crate_LOD1").GetComponent<Renderer>();

            Assert.IsTrue(PrefabBuilderTool.MoveRenderer(lodGroup, lod1, 0));
            var lods = lodGroup.GetLODs();
            Assert.Contains(lod1, lods[0].renderers);
            Assert.IsFalse(lods[1].renderers.Contains(lod1));
            Assert.IsFalse(PrefabBuilderTool.MoveRenderer(lodGroup, lod1, 0), "Already there: nothing changes.");
            Assert.IsFalse(PrefabBuilderTool.MoveRenderer(lodGroup, lod1, 5), "No such level.");
        }

        [Test]
        public void MoveAtThePrefabMapsTheRenderer()
        {
            var shown = instance.GetComponent<LODGroup>();
            var lod1 = instance.transform.Find("Crate_LOD1").GetComponent<Renderer>();

            Assert.IsTrue(AtPrefab((root, map) =>
                PrefabBuilderTool.MoveRenderer(map(shown.gameObject).GetComponent<LODGroup>(), map(lod1.gameObject).GetComponent<Renderer>(), 0)));
            var saved = Saved().GetComponent<LODGroup>().GetLODs();
            Assert.AreEqual(2, saved[0].renderers.Length);
            Assert.AreEqual(0, saved[1].renderers.Length);
        }
    }
}
