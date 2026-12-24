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

        // A corner of a box: a convex collider needs a volume.
        Mesh Solid(string name, Vector3 at = default)
        {
            var mesh = new Mesh
            {
                name = name,
                vertices = new[] { at, at + Vector3.right, at + Vector3.up, at + Vector3.forward },
                triangles = new[] { 0, 2, 1, 0, 1, 3, 0, 3, 2, 1, 2, 3 },
            };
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
            var duplicate = issues.Single(i => i.kind == CleanupColliders.Issue.Kind.Duplicate);
            Assert.AreSame(first, duplicate.gameObject, "the one with the collider stays, whichever stands first");
            Assert.AreSame(copy, duplicate.kept);

            CleanupColliders.Fix(new List<CleanupColliders.Issue> { duplicate });
            Assert.IsTrue(first == null);
            Assert.IsNotNull(copy.GetComponent<MeshCollider>());
        }

        [Test]
        public void TheSameMeshAtTwoPlacesIsNoCopyAndEachPlaceGetsItsCollider()
        {
            var root = new GameObject("Gate");
            created.Add(root);
            var mesh = Triangle("Post_COL");
            var left = Collision(root.transform, "Post1_COL", mesh, renderer: true);
            var right = Collision(root.transform, "Post2_COL", mesh, renderer: true);
            right.transform.localPosition = Vector3.right * 2f;
            var issues = new List<CleanupColliders.Issue>();

            CleanupColliders.Scan(root.transform, issues);
            Assert.IsFalse(issues.Any(i => i.kind == CleanupColliders.Issue.Kind.Duplicate), "the right post would have no collision left");
            CleanupColliders.Fix(issues);

            Assert.AreSame(mesh, left.GetComponent<MeshCollider>().sharedMesh);
            Assert.AreSame(mesh, right.GetComponent<MeshCollider>().sharedMesh, "a collider at the other place does not stand in for one here");
            issues.Clear();
            CleanupColliders.Scan(root.transform, issues);
            Assert.IsEmpty(issues);
        }

        [Test]
        public void TheFixOfExtraAttributesKeepsACollisionMeshsQuads()
        {
            var root = new GameObject("Crate");
            created.Add(root);
            var mesh = MeshFacesTests.QuadsAndTriangle();
            created.Add(mesh);
            mesh.name = "Crate_COL";
            mesh.RecalculateNormals();
            var before = mesh.triangles;
            var topologies = Enumerable.Range(0, mesh.subMeshCount).Select(mesh.GetTopology).ToArray();
            Collision(root.transform, "Crate_COL", mesh, renderer: false).AddComponent<MeshCollider>().sharedMesh = mesh;
            var issues = new List<CleanupColliders.Issue>();
            CleanupColliders.Scan(root.transform, issues);

            CleanupColliders.Fix(issues.Where(i => i.kind == CleanupColliders.Issue.Kind.ExtraAttributes).ToList());

            Assert.IsEmpty(mesh.normals);
            CollectionAssert.AreEqual(topologies, Enumerable.Range(0, mesh.subMeshCount).Select(mesh.GetTopology).ToArray());
            CollectionAssert.AreEqual(before, mesh.triangles);
        }

        [Test]
        public void ACopyWithObjectsOfItsOwnIsNotDeleted()
        {
            var root = new GameObject("Crate");
            created.Add(root);
            var mesh = Triangle("Crate_COL");
            Collision(root.transform, "Crate_COL", mesh, renderer: false);
            var copy = Collision(root.transform, "Crate_COL_2", mesh, renderer: false);
            new GameObject("Handle").transform.SetParent(copy.transform, false);
            var issues = new List<CleanupColliders.Issue>();

            CleanupColliders.Scan(root.transform, issues);

            Assert.IsNull(issues.Single(i => i.kind == CleanupColliders.Issue.Kind.Duplicate).repair);
        }

        [Test]
        public void AHullGetsAConvexCollider()
        {
            var root = new GameObject("Crate");
            created.Add(root);
            var hull = Collision(root.transform, "Crate_COL_Hull0", Solid("Crate_COL_Hull0"), renderer: false);
            var whole = Collision(root.transform, "Lid_COL", Solid("Lid_COL", Vector3.right), renderer: false);
            var issues = new List<CleanupColliders.Issue>();
            CleanupColliders.Scan(root.transform, issues);
            StringAssert.Contains("convex", issues.Single(i => i.gameObject == hull).repair);

            CleanupColliders.Fix(issues);

            Assert.IsTrue(hull.GetComponent<MeshCollider>().convex);
            Assert.IsFalse(whole.GetComponent<MeshCollider>().convex, "a collision mesh that is no hull keeps its shape");
        }

        [Test]
        public void MeshesAreDuplicatesOnlyWithTheSameShape()
        {
            var mesh = Solid("A");
            Assert.IsTrue(MeshHygieneUtility.AreMeshesDuplicate(mesh, Solid("B")));
            Assert.IsTrue(MeshHygieneUtility.AreMeshesDuplicate(mesh, Solid("Noise", Vector3.one * 1e-6f)), "the noise of an export");
            Assert.IsFalse(MeshHygieneUtility.AreMeshesDuplicate(mesh, Solid("Beside", Vector3.right * .05f)), "5 cm beside it");

            // The same box around it, the same first and last vertex, another shape between them.
            var inside = Solid("Inside");
            inside.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.one * .5f, Vector3.forward };
            inside.triangles = new[] { 0, 2, 1, 0, 1, 4, 0, 4, 2, 1, 2, 3 };
            var other = Solid("Other");
            other.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.one * .2f, Vector3.forward };
            other.triangles = inside.triangles;
            inside.RecalculateBounds();
            other.RecalculateBounds();
            Assert.IsFalse(MeshHygieneUtility.AreMeshesDuplicate(inside, other));

            var turned = Solid("Turned");
            turned.triangles = new[] { 0, 1, 2, 0, 1, 3, 0, 3, 2, 1, 2, 3 };
            Assert.IsFalse(MeshHygieneUtility.AreMeshesDuplicate(mesh, turned), "another face");
        }

        [Test]
        public void ACollisionMeshTheRootCollidesWithNeedsNoSecondCollider()
        {
            var root = new GameObject("Crate");
            created.Add(root);
            var mesh = Triangle("Crate_COL");
            root.AddComponent<MeshCollider>().sharedMesh = mesh;
            var drawn = Collision(root.transform, "Crate_COL", mesh, renderer: true);
            var hidden = Collision(root.transform, "Crate_COL_Hull1", Solid("Crate_COL_Hull1"), renderer: false);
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
