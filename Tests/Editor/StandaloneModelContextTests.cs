using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// A model without a LODGroup in Mesh Lab: one renderer, or every renderer under a root,
    /// all at LOD0, for UV2 Transfer's new UV2 without LODs.
    /// </summary>
    public class StandaloneModelContextTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        readonly List<Object> owned = new List<Object>();
        UvToolHub hub;
        GameObject previousSelection;
        bool hadHubPreferences;
        string previousHubPreferences;

        [SetUp]
        public void Remember()
        {
            previousSelection = UnityEditor.Selection.activeGameObject;
            string key = MeshLabWindowPreferences.Key("Hub");
            hadHubPreferences = UnityEditor.EditorPrefs.HasKey(key);
            previousHubPreferences = UnityEditor.EditorPrefs.GetString(key);
        }

        [TearDown]
        public void Cleanup()
        {
            if (hub != null) Object.DestroyImmediate(hub);
            hub = null;
            UnityEditor.Selection.activeGameObject = previousSelection;
            foreach (var item in owned) if (item) Object.DestroyImmediate(item);
            owned.Clear();
            string key = MeshLabWindowPreferences.Key("Hub");
            if (hadHubPreferences) UnityEditor.EditorPrefs.SetString(key, previousHubPreferences);
            else UnityEditor.EditorPrefs.DeleteKey(key);
        }

        GameObject Node(string name, Transform parent = null, bool mesh = true)
        {
            var go = new GameObject(name);
            if (parent) go.transform.SetParent(parent, false);
            else owned.Add(go);
            if (!mesh) return go;
            var quad = new Mesh
            {
                name = name,
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, new Vector3(1, 1, 0) },
                uv = new[] { Vector2.zero, Vector2.right, Vector2.up, Vector2.one },
                triangles = new[] { 0, 2, 1, 1, 2, 3 },
            };
            owned.Add(quad);
            go.AddComponent<MeshFilter>().sharedMesh = quad;
            go.AddComponent<MeshRenderer>();
            return go;
        }

        static MeshRenderer RendererOf(GameObject go) => go.GetComponent<MeshRenderer>();

        [Test]
        public void ModelWithoutLodGroupTakesItsVisibleMeshesOutsideLodGroupsAndCollision()
        {
            var root = Node("Doors", mesh: false);
            var leaf = Node("Door_Leaf", root.transform);
            var frame = Node("Door_Frame", root.transform);
            var col = Node("Door_COL", root.transform);
            Node("Hull1", col.transform);
            Node("Hidden", root.transform).SetActive(false);
            RendererOf(Node("Disabled", root.transform)).enabled = false;
            var lods = Node("Handle", root.transform, mesh: false);
            var handle = Node("Handle_LOD0", lods.transform);
            lods.AddComponent<LODGroup>().SetLODs(new[] { new LOD(.5f, new Renderer[] { RendererOf(handle) }) });
            var empty = Node("Empty", root.transform, mesh: false);
            empty.AddComponent<MeshFilter>(); empty.AddComponent<MeshRenderer>();

            CollectionAssert.AreEquivalent(new[] { RendererOf(leaf), RendererOf(frame) },
                UvToolContext.StandaloneRenderers(root));
        }

        [Test]
        public void HierarchyRefreshShowsEveryMeshAsLod0AndRefreshesFromItsRoot()
        {
            var root = Node("Doors", mesh: false);
            var leaf = Node("Door_Leaf", root.transform);
            var frame = Node("Door_Frame", root.transform);
            root.transform.position = new Vector3(10, 0, 0);
            frame.transform.localPosition = new Vector3(2, 0, 0);
            var ctx = new UvToolContext();
            ctx.RefreshStandaloneHierarchy(root);

            Assert.IsTrue(ctx.StandaloneMesh);
            Assert.IsNull(ctx.LodGroup);
            Assert.AreSame(root, ctx.StandaloneRoot);
            Assert.AreEqual(1, ctx.LodCount);
            Assert.AreEqual(2, ctx.MeshEntries.Count);
            Assert.That(ctx.MeshEntries.Select(e => e.lodIndex), Is.All.EqualTo(0));
            Assert.IsTrue(ctx.ShowsStandalone(RendererOf(leaf)));
            Assert.IsTrue(ctx.ShowsStandalone(RendererOf(frame)));
            Assert.AreEqual(2, ctx.BuildGroupKeys(0).Count, "Each mesh is a group of its own.");
            Assert.AreEqual(new Vector3(2, 0, 0), (Vector3)ctx.PreviewMatrix(frame.transform).GetColumn(3),
                "The meshes are shown where they stand in the root, not on top of each other.");

            // After an Undo or a write the root is read again: a mesh added under it joins.
            var added = Node("Door_Glass", root.transform);
            Assert.IsTrue(ctx.RefreshStandalone());
            Assert.AreEqual(3, ctx.MeshEntries.Count);
            Assert.IsTrue(ctx.ShowsStandalone(RendererOf(added)));

            ctx.Refresh(null);
            Assert.IsFalse(ctx.StandaloneMesh);
            Assert.IsNull(ctx.StandaloneRoot);
            Assert.IsFalse(ctx.ShowsStandalone(RendererOf(leaf)));
        }

        [Test]
        public void SingleRendererRefreshHasNoRootAndRefreshesItself()
        {
            var single = Node("Crate");
            var ctx = new UvToolContext();
            ctx.RefreshStandalone(RendererOf(single));
            Assert.IsTrue(ctx.StandaloneMesh);
            Assert.IsTrue(ctx.StandaloneTakesUv2);
            Assert.IsNull(ctx.StandaloneRoot);
            Assert.AreEqual(1, ctx.MeshEntries.Count);

            Assert.IsTrue(ctx.RefreshStandalone());
            Assert.AreSame(RendererOf(single), ctx.MeshEntries.Single().renderer);

            Object.DestroyImmediate(single);
            Assert.IsFalse(ctx.RefreshStandalone(), "Nothing left to show.");
        }

        [Test]
        public void ACollisionMeshOrARendererTurnedOffAloneIsShownButTakesNoUv2()
        {
            var col = Node("Door_COL");
            var hull = Node("Hull1", col.transform);
            var off = Node("Crate");
            RendererOf(off).enabled = false;
            var ctx = new UvToolContext();
            foreach (var go in new[] { col, hull, off })
            {
                ctx.RefreshStandalone(RendererOf(go));
                Assert.IsTrue(ctx.StandaloneMesh, go.name + " is still shown.");
                Assert.IsFalse(ctx.StandaloneTakesUv2, go.name + " takes no new UV2.");
            }
        }

        [Test]
        public void AModelIsReadAgainOnlyWhenTheMeshesUnderItsRootChanged()
        {
            var root = Node("Doors", mesh: false);
            Node("Door_Leaf", root.transform);
            var ctx = new UvToolContext();
            ctx.RefreshStandaloneHierarchy(root);
            Assert.IsTrue(ctx.StandaloneTakesUv2);
            Assert.IsFalse(ctx.RefreshStandaloneIfChanged(), "Nothing changed.");

            var added = Node("Door_Frame", root.transform);
            Assert.IsTrue(ctx.RefreshStandaloneIfChanged());
            Assert.AreEqual(2, ctx.MeshEntries.Count);
            Assert.IsTrue(ctx.ShowsStandalone(RendererOf(added)));

            RendererOf(added).enabled = false;
            Assert.IsTrue(ctx.RefreshStandaloneIfChanged());
            Assert.AreEqual(1, ctx.MeshEntries.Count);
        }

        [Test]
        public void EmptyRootLeavesNoStandaloneModel()
        {
            var root = Node("Empty", mesh: false);
            var ctx = new UvToolContext { SourceFbxPath = "Assets/Earlier.fbx" };
            ctx.RefreshStandaloneHierarchy(root);
            Assert.IsFalse(ctx.StandaloneMesh);
            Assert.IsNull(ctx.StandaloneRoot);
            Assert.IsEmpty(ctx.MeshEntries);
            Assert.IsNull(ctx.SourceFbxPath, "The model shown before leaves no path behind.");

            ctx.SourceFbxPath = "Assets/Earlier.fbx";
            ctx.Refresh(null);
            Assert.IsNull(ctx.SourceFbxPath);
        }

        [Test]
        public void SelectingAMeshOrTheRootOfTheShownModelKeepsIt()
        {
            var root = Node("Doors", mesh: false);
            var leaf = Node("Door_Leaf", root.transform);
            Node("Door_Frame", root.transform);
            var other = Node("Crate");

            hub = ScriptableObject.CreateInstance<UvToolHub>();
            hub.GetType().GetMethod("SelectToolById", Private).Invoke(hub, new object[] { "uv2_transfer" });
            var ctx = (UvToolContext)typeof(UvToolHub).GetField("ctx", Private).GetValue(hub);
            ctx.RefreshStandaloneHierarchy(root);
            var entries = ctx.MeshEntries.ToList();

            Select(leaf);
            Assert.AreSame(root, ctx.StandaloneRoot, "A mesh of the model keeps the model, as a LOD keeps its LODGroup.");
            CollectionAssert.AreEqual(entries, ctx.MeshEntries);

            Select(root);
            Assert.AreSame(root, ctx.StandaloneRoot);
            CollectionAssert.AreEqual(entries, ctx.MeshEntries);

            Select(other);
            Assert.IsNull(ctx.StandaloneRoot);
            Assert.AreSame(RendererOf(other), ctx.MeshEntries.Single().renderer);
        }

        void Select(GameObject go)
        {
            UnityEditor.Selection.activeGameObject = go;
            typeof(UvToolHub).GetMethod("OnSelectionChange", Private).Invoke(hub, null);
        }
    }
}
