using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // VisibilityWalls: the colliders that stop the player as triangles in a tree, tested on any thread with no physics ray.
    public sealed class VisibilityWallsTests
    {
        static VisibilityWalls Walls(System.Func<Collider, bool> blocks, params Collider[] colliders)
        {
            var capture = new VisibilityWalls.Capture(blocks);
            foreach (var collider in colliders) capture.Add(collider);
            return VisibilityWalls.Build(capture);
        }

        [Test]
        public void ABoxWallIsCrossedThroughItAndNotBesideIt()
        {
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            try
            {
                wall.transform.position = new Vector3(0, 1, 0);
                wall.transform.localScale = new Vector3(.2f, 2, 4);
                var walls = Walls(_ => true, wall.GetComponent<Collider>());
                Assert.AreEqual(1, walls.Colliders);
                Assert.IsTrue(walls.Crossed(new Vector3(-1, .5f, 0), new Vector3(1, .5f, 0)), "through the wall");
                Assert.IsTrue(walls.Crossed(new Vector3(1, .5f, 0), new Vector3(-1, .5f, 0)), "through it the other way");
                Assert.IsFalse(walls.Crossed(new Vector3(-1, .5f, 3), new Vector3(1, .5f, 3)), "beside it");
                Assert.IsFalse(walls.Crossed(new Vector3(-1, 2.5f, 0), new Vector3(1, 2.5f, 0)), "over it");
            }
            finally { Object.DestroyImmediate(wall); }
        }

        [Test]
        public void DisposeFreesTheWallsSceneAtOnce()
        {
            if (!TriangleRays.NativeAvailable) Assert.Ignore("meshlab-rays is not loaded here: the walls are a managed tree.");
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            try
            {
                int before = NativeRays.LiveScenes;
                var walls = Walls(_ => true, wall.GetComponent<Collider>());
                Assert.AreEqual(before + 1, NativeRays.LiveScenes, "the walls hold one Embree scene");
                walls.Dispose();
                Assert.AreEqual(before, NativeRays.LiveScenes, "freed by Dispose, not left to the finalizer");
                walls.Dispose();
                Assert.AreEqual(before, NativeRays.LiveScenes, "a second Dispose frees nothing more");
            }
            finally { Object.DestroyImmediate(wall); }
        }

        [Test]
        public void AColliderTheTestLeavesOutIsNoWall()
        {
            var door = GameObject.CreatePrimitive(PrimitiveType.Cube);
            try
            {
                door.transform.localScale = new Vector3(.2f, 2, 1);
                var walls = Walls(_ => false, door.GetComponent<Collider>());
                Assert.AreEqual(0, walls.Colliders);
                Assert.AreEqual(0, walls.Triangles);
                Assert.IsFalse(walls.Crossed(new Vector3(-1, .5f, 0), new Vector3(1, .5f, 0)));
            }
            finally { Object.DestroyImmediate(door); }
        }

        [Test]
        public void AMeshWallIsPlacedWhereItsObjectStands()
        {
            var wall = GameObject.CreatePrimitive(PrimitiveType.Quad);
            try
            {
                Object.DestroyImmediate(wall.GetComponent<Collider>());
                var mesh = wall.AddComponent<MeshCollider>();
                // The quad faces along z; turned to stand across x, moved 5 m along x.
                wall.transform.position = new Vector3(5, 1, 0);
                wall.transform.rotation = Quaternion.Euler(0, 90, 0);
                wall.transform.localScale = new Vector3(4, 2, 1);
                var walls = Walls(_ => true, mesh);
                Assert.IsTrue(walls.Crossed(new Vector3(4, 1, 0), new Vector3(6, 1, 0)), "through it");
                Assert.IsTrue(walls.Crossed(new Vector3(6, 1, 0), new Vector3(4, 1, 0)), "from its back too");
                Assert.IsFalse(walls.Crossed(new Vector3(-1, 1, 0), new Vector3(1, 1, 0)), "where it stood before it was moved");
            }
            finally { Object.DestroyImmediate(wall); }
        }
    }
}
