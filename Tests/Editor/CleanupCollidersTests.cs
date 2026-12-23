using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class CleanupCollidersTests
    {
        readonly List<Object> created = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in created) if (o != null) Object.DestroyImmediate(o);
            created.Clear();
        }

        Mesh Triangle(string name)
        {
            var mesh = new Mesh { name = name, vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };
            created.Add(mesh);
            return mesh;
        }

        GameObject Collision(Transform root, string name, Mesh mesh, bool renderer)
        {
            var go = new GameObject(name);
            go.transform.SetParent(root, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            if (renderer) go.AddComponent<MeshRenderer>();
            return go;
        }

        [Test]
        public void ScanFindsDrawnCollisionAndCopies()
        {
            var root = new GameObject("Crate");
            created.Add(root);
            var mesh = Triangle("Crate_COL");
            var first = Collision(root.transform, "Crate_COL", mesh, renderer: true);
            var copy = Collision(root.transform, "Crate_COL_Hull1", mesh, renderer: false);
            copy.AddComponent<MeshCollider>().sharedMesh = mesh;
            var issues = new List<CleanupColliders.Issue>();

            CleanupColliders.Scan(root.transform, issues);

            Assert.IsTrue(issues.Any(i => i.kind == CleanupColliders.Issue.Kind.RendererActive && i.gameObject == first));
            Assert.IsTrue(issues.Any(i => i.kind == CleanupColliders.Issue.Kind.Duplicate && i.gameObject == copy));
        }

        [Test]
        public void ACollisionMeshTheRootCollidesWithNeedsNoSecondCollider()
        {
            var root = new GameObject("Crate");
            created.Add(root);
            var mesh = Triangle("Crate_COL");
            root.AddComponent<MeshCollider>().sharedMesh = mesh;
            var drawn = Collision(root.transform, "Crate_COL", mesh, renderer: true);
            var hidden = Collision(root.transform, "Crate_COL_Hull1", Triangle("Crate_COL_Hull1"), renderer: false);
            var issues = new List<CleanupColliders.Issue>();

            CleanupColliders.Scan(root.transform, issues);
            StringAssert.DoesNotContain("adds a MeshCollider", issues.First(i => i.gameObject == drawn && i.kind == CleanupColliders.Issue.Kind.RendererActive).repair);
            CleanupColliders.Fix(issues.Where(i => i.kind == CleanupColliders.Issue.Kind.RendererActive).ToList());

            Assert.IsNull(drawn.GetComponent<MeshCollider>(), "the root collides with this mesh already");
            Assert.IsFalse(drawn.GetComponent<MeshRenderer>().enabled);
            Assert.IsNotNull(hidden.GetComponent<MeshCollider>(), "no collider of the model used this one");
            issues.Clear();
            CleanupColliders.Scan(root.transform, issues);
            Assert.IsFalse(issues.Any(i => i.kind == CleanupColliders.Issue.Kind.RendererActive), "the check after the fix finds nothing more");
        }

        [Test]
        public void FixGivesDrawnCollisionAColliderAndHidesIt()
        {
            var root = new GameObject("Crate");
            created.Add(root);
            var mesh = Triangle("Crate_COL");
            var drawn = Collision(root.transform, "Crate_COL", mesh, renderer: true);
            var issues = new List<CleanupColliders.Issue>();
            CleanupColliders.Scan(root.transform, issues);

            CleanupColliders.Fix(issues.Where(i => i.kind == CleanupColliders.Issue.Kind.RendererActive).ToList());

            var collider = drawn.GetComponent<MeshCollider>();
            Assert.IsNotNull(collider);
            Assert.AreSame(mesh, collider.sharedMesh);
            Assert.IsFalse(drawn.GetComponent<MeshRenderer>().enabled);
        }
    }
}
