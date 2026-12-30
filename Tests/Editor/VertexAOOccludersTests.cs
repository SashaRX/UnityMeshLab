using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public class VertexAOOccludersTests
    {
        readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in owned)
                if (o != null) Object.DestroyImmediate(o);
            owned.Clear();
        }

        GameObject Node(string name, Transform parent, float x)
        {
            var node = new GameObject(name);
            owned.Add(node);
            node.transform.SetParent(parent, false);
            node.transform.localPosition = new Vector3(x, 0f, 0f);
            return node;
        }

        Mesh Triangle(string name)
        {
            var mesh = new Mesh { name = name, vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };
            mesh.RecalculateBounds();
            owned.Add(mesh);
            return mesh;
        }

        GameObject Shown(Mesh mesh, Transform parent, float x)
        {
            var node = Node(mesh.name, parent, x);
            node.AddComponent<MeshFilter>().sharedMesh = mesh;
            node.AddComponent<MeshRenderer>();
            return node;
        }

        static readonly HashSet<int> Nobody = new HashSet<int>();

        static List<Mesh> Renderers(VertexAOOccluderPool pool, VertexAOOccluderReach reach, HashSet<int> left)
        {
            var taken = new List<Mesh>();
            pool.TakeRenderers(reach, left, (mesh, matrix) => taken.Add(mesh));
            return taken;
        }

        static VertexAOOccluderReach At(float x, float radius) =>
            VertexAOOccluderReach.Around(new Bounds(new Vector3(x, 0f, 0f), Vector3.one), radius);

        // A level has tens of thousands of objects and a bake of it dozens of parts: the objects are gone through once.
        [Test]
        public void EveryPartTakesItsOwnFromOneReadingOfTheRoot()
        {
            var root = Node("Level", null, 0f);
            var mesh = Triangle("Crate");
            var crates = Enumerable.Range(0, 200).Select(i => Shown(mesh, root.transform, i * 10f)).ToList();
            int asked = 0;
            var pool = new VertexAOOccluderPool(root, false, filter => { asked++; return filter.sharedMesh; });
            int steps = 0;
            var reading = pool.Reading();
            while (reading.MoveNext()) steps++;
            Assert.Greater(steps, 3, "The root is read in steps the editor can draw between");

            Assert.AreEqual(3, Renderers(pool, At(500f, 11f), Nobody).Count);
            Assert.AreEqual(2, Renderers(pool, At(500f, 11f), new HashSet<int> { crates[50].GetComponent<Renderer>().SessionId() }).Count);
            Assert.AreEqual(2, Renderers(pool, At(0f, 11f), Nobody).Count);
            Assert.AreEqual(200, asked, "No object is asked again for the next part");
        }

        [Test]
        public void AColliderMeshDarkensInPlaceOfTheMeshItIsNamedAfter()
        {
            var root = Node("Room", null, 0f);
            Mesh crate = Triangle("Crate"), barrel = Triangle("Barrel"), crateCollider = Triangle("Crate_COL"), barrelCollider = Triangle("Barrel_COL");
            Shown(crate, root.transform, 0f);
            Shown(barrel, root.transform, 1f);
            Shown(Triangle("Hidden"), root.transform, 2f).GetComponent<MeshRenderer>().enabled = false;
            var solid = Node("Solid", root.transform, 0f);
            solid.AddComponent<MeshCollider>().sharedMesh = crateCollider;
            solid.AddComponent<MeshFilter>().sharedMesh = crateCollider;
            var off = Node("Off", root.transform, 1f);
            off.AddComponent<MeshCollider>().sharedMesh = barrelCollider;
            off.SetActive(false);

            VertexAOOccluderPool Read(bool collision)
            {
                var pool = new VertexAOOccluderPool(root, collision, filter => filter.sharedMesh);
                var reading = pool.Reading();
                while (reading.MoveNext()) Assert.IsTrue(reading.Current);
                return pool;
            }
            CollectionAssert.AreEqual(new[] { crate, barrel }, Renderers(Read(false), At(0f, 10f), Nobody));

            var withColliders = Read(true);
            Assert.IsEmpty(Renderers(withColliders, At(0f, 10f), Nobody), "Both have a collider mesh, one of them turned off");
            var taken = new List<Mesh>();
            var temporaries = new List<Mesh>();
            Assert.AreEqual(1, withColliders.TakeCollision(At(0f, 10f), temporaries, (mesh, matrix) => taken.Add(mesh)));
            CollectionAssert.AreEqual(new[] { crateCollider }, taken, "Once for the object, though its filter shows it too");
            Assert.IsEmpty(temporaries);
        }

        [Test]
        public void AReachTakesWhatIsWithinItsRadiusOnly()
        {
            var reach = VertexAOOccluderReach.Around(new Bounds(Vector3.zero, Vector3.one * 2f), 3f);
            Assert.IsTrue(reach.Reaches(new Bounds(new Vector3(3.5f, 0, 0), Vector3.one), new Vector3(3.5f, 0, 0)));
            Assert.IsFalse(reach.Reaches(new Bounds(new Vector3(10f, 0, 0), Vector3.one), new Vector3(10f, 0, 0)));
            Assert.AreEqual(2f, reach.Distance(new Bounds(new Vector3(3.5f, 0, 0), Vector3.one)), 1e-4f);
        }

        [Test]
        public void SelfOnlyReachesAsFarAsTheRaysGo()
        {
            var settings = new VertexAOSettings { occluderMode = VertexAOOccluderMode.SelfOnly, maxRadius = 4f };
            Assert.AreEqual(4f * 1.01f + 0.01f, VertexAOOccluders.ReachOf(new Bounds(Vector3.zero, Vector3.one), settings), 1e-5f);
        }
    }
}
