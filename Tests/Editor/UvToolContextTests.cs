using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    // What the window's context takes from a model with a LODGroup when it is read, and what it keeps from the one before.
    public class UvToolContextTests
    {
        readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var item in owned) if (item) Object.DestroyImmediate(item);
            owned.Clear();
        }

        Mesh Triangle(bool lightmapUv)
        {
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, uv = new Vector2[3], triangles = new[] { 0, 2, 1 } };
            if (lightmapUv) mesh.uv2 = new Vector2[3];
            owned.Add(mesh);
            return mesh;
        }

        LODGroup Model(string name, int levels, bool lightmapUv = false)
        {
            var root = new GameObject(name);
            owned.Add(root);
            var lods = new LOD[levels];
            for (int level = 0; level < levels; level++)
            {
                var part = new GameObject(name + "_LOD" + level);
                part.transform.SetParent(root.transform);
                part.AddComponent<MeshFilter>().sharedMesh = Triangle(lightmapUv);
                lods[level] = new LOD(1f / (level + 2), new Renderer[] { part.AddComponent<MeshRenderer>() });
            }
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(lods);
            return group;
        }

        [Test]
        public void TheSourceLevelChosenOnOneModelIsNotTakenToTheNext()
        {
            var ctx = new UvToolContext();
            var chair = Model("Chair", 3);
            ctx.Refresh(chair);
            ctx.SourceLodIndex = 1;

            var root = chair.gameObject;
            ctx.Refresh(LodGroupUtility.Rebuild(root, chair.GetLODs()));
            Assert.AreEqual(1, ctx.SourceLodIndex, "The component made anew stands on the same object");
            ctx.Refresh(null);
            ctx.Refresh(root.GetComponent<LODGroup>());
            Assert.AreEqual(1, ctx.SourceLodIndex, "Nothing shown meanwhile is no other model");

            ctx.Refresh(Model("Table", 3));
            Assert.AreEqual(0, ctx.SourceLodIndex);
        }

        [Test]
        public void TheSourceLevelIsOneTheModelHas()
        {
            var ctx = new UvToolContext();
            var chair = Model("Chair", 3);
            ctx.Refresh(chair);
            ctx.SourceLodIndex = 2;
            chair.SetLODs(chair.GetLODs().Take(2).ToArray());
            ctx.Refresh(chair);
            Assert.AreEqual(1, ctx.SourceLodIndex);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AnEntrySaysWhetherItsMeshHasALightmapUv(bool lightmapUv)
        {
            var ctx = new UvToolContext();
            ctx.Refresh(Model("Chair", 1, lightmapUv));
            Assert.AreEqual(lightmapUv, ctx.MeshEntries.Single().hasExistingUv2);
            ctx.RefreshStandalone((MeshRenderer)ctx.MeshEntries.Single().renderer);
            Assert.AreEqual(lightmapUv, ctx.MeshEntries.Single().hasExistingUv2);
        }
    }
}
