using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    // Cleanup and UV2 Transfer word how many meshes a model without a LODGroup takes: counted in steps, the count is the one
    // UvToolContext.StandaloneRenderers gives in one call.
    public sealed class StandaloneRendererCountTests
    {
        readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in owned) if (o != null) Object.DestroyImmediate(o);
            owned.Clear();
        }

        GameObject Part(string name, Transform parent, bool mesh = true)
        {
            var go = new GameObject(name);
            owned.Add(go);
            if (parent != null) go.transform.SetParent(parent, false);
            if (!mesh) return go;
            var source = Object.Instantiate(Resources.GetBuiltinResource<Mesh>("Cube.fbx"));
            owned.Add(source);
            go.AddComponent<MeshFilter>().sharedMesh = source;
            go.AddComponent<MeshRenderer>();
            return go;
        }

        [Test]
        public void TheCountInStepsIsTheRenderersAModelWithoutALodGroupTakes()
        {
            var root = Part("Root", null, false);
            for (int i = 0; i < 40; i++) Part("Mesh" + i, root.transform);
            Part("Wall_COL", root.transform);
            var off = Part("Off", root.transform);
            off.SetActive(false);
            var lods = Part("WithLods", root.transform, false);
            lods.AddComponent<LODGroup>();
            Part("InLodGroup", lods.transform);

            bool told = false;
            Assert.AreEqual(-1, StandaloneRendererCount.Of(root, () => told = true), "Not counted in the frame that asks");
            StandaloneRendererCount.RunToEnd();
            Assert.IsTrue(told);
            Assert.AreEqual(UvToolContext.StandaloneRenderers(root).Count, StandaloneRendererCount.Of(root, null));
            Assert.AreEqual(40, StandaloneRendererCount.Of(root, null));
            Assert.AreEqual(0, StandaloneRendererCount.Of(null, null));
            Assert.AreEqual(0, StandaloneRendererCount.SkinnedOf(root));
        }

        GameObject Skinned(string name, Transform parent)
        {
            var go = Part(name, parent);
            var mesh = go.GetComponent<MeshFilter>().sharedMesh;
            Object.DestroyImmediate(go.GetComponent<MeshRenderer>());
            Object.DestroyImmediate(go.GetComponent<MeshFilter>());
            go.AddComponent<SkinnedMeshRenderer>().sharedMesh = mesh;
            return go;
        }

        [Test]
        public void ACharactersSkinnedMeshesAreCountedApart()
        {
            var root = Part("Soldier", null, false);
            Skinned("Body", root.transform);
            Skinned("Head", root.transform);
            Skinned("Hidden", root.transform).GetComponent<SkinnedMeshRenderer>().enabled = false;
            var lods = Part("WithLods", root.transform, false);
            lods.AddComponent<LODGroup>();
            Skinned("InLodGroup", lods.transform);

            Assert.AreEqual(0, StandaloneRendererCount.SkinnedOf(root), "Not counted yet");
            StandaloneRendererCount.Of(root, null);
            StandaloneRendererCount.RunToEnd();
            Assert.AreEqual(0, StandaloneRendererCount.Of(root, null), "No mesh a model without a LODGroup takes");
            Assert.AreEqual(2, StandaloneRendererCount.SkinnedOf(root));
        }
    }
}
