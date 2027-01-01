using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab.Tests
{
    // Real Physics queries and the production geometry index; every object lives in a temporary, unsaved scene.
    // No [NonParallelizable]: Unity's test framework ships NUnit 3.5, which has no such attribute (the
    // assembly would not compile in the editor), and runs EditMode tests one after another anyway.
    public sealed class ProbeRefinePathTests
    {
        private static readonly Vector3 From = new Vector3(20f, 30f, 40f);
        private readonly List<Mesh> meshes = new List<Mesh>();
        private Scene scene;
        private bool backfaces, triggers;

        [SetUp]
        public void SetUp()
        {
            // Like the repository's scene tests, the EditMode runner may own an untitled scene, and Unity opens no
            // second scene beside an unsaved untitled one: the temporary scene takes its place.
            scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            backfaces = Physics.queriesHitBackfaces;
            triggers = Physics.queriesHitTriggers;
            Physics.queriesHitBackfaces = false;
        }

        [TearDown]
        public void TearDown()
        {
            Physics.queriesHitBackfaces = backfaces;
            Physics.queriesHitTriggers = triggers;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            foreach (var mesh in meshes)
                UnityEngine.Object.DestroyImmediate(mesh);
            meshes.Clear();
        }

        private BoxCollider Box(float left, float right)
        {
            var go = new GameObject("Refinement path box");
            SceneManager.MoveGameObjectToScene(go, scene);
            go.transform.position = From + Vector3.right * ((left + right) * .5f);
            var box = go.AddComponent<BoxCollider>();
            box.size = new Vector3(right - left, 2f, 2f);
            return box;
        }

        private MeshCollider MeshCollider(ProbeTestGeometry geometry)
        {
            var go = new GameObject("Refinement path mesh");
            SceneManager.MoveGameObjectToScene(go, scene);
            var mesh = new Mesh { name = "Temporary refinement path mesh" };
            meshes.Add(mesh);
            mesh.vertices = geometry.Triangles.SelectMany(face => new[] { face.a, face.b, face.c }).ToArray();
            mesh.triangles = Enumerable.Range(0, mesh.vertexCount).ToArray();
            mesh.RecalculateBounds();
            var collider = go.AddComponent<MeshCollider>();
            collider.sharedMesh = mesh;
            return collider;
        }

        private static ProbeTestGeometry GeometryBox(float halfSize)
        {
            var geometry = new ProbeTestGeometry(Matrix4x4.Translate(From));
            int source = geometry.Source("Test", false, "Initial solid", 1f, 1f);
            geometry.Box(Vector3.one * -halfSize, Vector3.one * halfSize, source);
            return geometry;
        }

        // A dark probe where the paths start, a lit one two metres along x.
        private static ProbeBakedPrediction.Measurement Baked()
        {
            var measurement = new ProbeBakedPrediction.Measurement
            {
                neighbours = new[] { new List<int> { 1 }, new List<int> { 0 } },
            };
            measurement.probes.Add(new ProbeBakedPrediction.Probe { index = 0, position = From });
            measurement.probes.Add(new ProbeBakedPrediction.Probe { index = 1, position = From + Vector3.right * 2f });
            return measurement;
        }

        private static Dictionary<int, BakedProbeCheck.Darkness> FirstIsBlack() =>
            new Dictionary<int, BakedProbeCheck.Darkness> { [0] = BakedProbeCheck.Darkness.Black };

        private System.Func<Vector3, bool> Solid(ProbeGeometryIndex geometry)
        {
            var inCollider = ProbeRun.ColliderTest(scene);
            return point => inCollider(point) || geometry != null && !geometry.IsFree(point, ProbeRun.ClearanceRadius);
        }

        private ProbeBakedRefine.DarkStep Plan(ProbeGeometryIndex geometry = null)
        {
            var path = new ProbeRefinePath(scene, geometry);
            return ProbeBakedRefine.PlanDark(Baked(), FirstIsBlack(), null, Solid(geometry), path.Blocked, exitBlocked: path.ExitBlocked).Single();
        }

        // The same as the tab's job plans it: what the way out asks of a mesh or a surface is read between two steps.
        private ProbeBakedRefine.DarkStep PlanInSteps(ProbeGeometryIndex geometry, out int reads)
        {
            var measurement = Baked();
            var draft = ProbeDraft.Create("Assets/ProbeRefinePathTests.unity");
            try
            {
                foreach (var probe in measurement.probes)
                    draft.probes.Add(new ProbeDraftEntry { position = probe.position, generatedAt = probe.position, origin = ProbeDraftOrigin.Generated });
                var path = new ProbeRefinePath(scene, geometry);
                ProbeBakedRefine.Plan plan = null;
                reads = 0;
                using (var planning = ProbeBakedRefine.MakeSteps(measurement, FirstIsBlack(), draft, new[] { 0, 1 }, null, null, Solid(geometry), path.Blocked,
                           null, null, made => plan = made, path.ExitBlockedOnceRead, () => path.Waits))
                    while (planning.MoveNext())
                    {
                        if (!path.Waits)
                            continue;
                        Assert.Less(reads++, 8, "what was read is asked for again");
                        using (var reading = path.ReadWanted())
                            while (reading.MoveNext())
                                Assert.IsTrue(path.Waits, "until it is read");
                        Assert.IsFalse(path.Waits);
                    }
                return plan.dark.Single();
            }
            finally { UnityEngine.Object.DestroyImmediate(draft); }
        }

        // Only what takes long is put off; the plan is the one made with every answer at once.
        [TestCase(false, false, true)]
        [TestCase(true, false, false)]
        [TestCase(false, true, true)]
        [TestCase(true, true, false)]
        public void APlanMadeInStepsIsThePlanMadeAtOnce(bool secondSolid, bool rendered, bool leaves)
        {
            var geometry = GeometryBox(.04f);
            if (secondSolid)
                geometry.Box(new Vector3(.12f, -1f, -1f), new Vector3(.14f, 1f, 1f), 0);
            MeshCollider(geometry);

            var atOnce = Plan(rendered ? geometry.Build() : null);
            // An index of its own: the first one knows by now that its surface is closed.
            var inSteps = PlanInSteps(rendered ? geometry.Build() : null, out int reads);
            Assert.AreEqual(leaves ? ProbeBakedRefine.DarkAct.Moved : ProbeBakedRefine.DarkAct.TakenOut, atOnce.act);
            Assert.AreEqual(atOnce.act, inSteps.act);
            Assert.AreEqual(atOnce.to, inSteps.to);
            Assert.Greater(reads, 0, "the mesh was read between two steps");
        }

        [TestCase(.06f, .25f)]
        [TestCase(.3f, .5f)]
        [TestCase(.8f, 1f)]
        public void AProbeCanLeaveItsStartingBox(float halfSize, float expectedMove)
        {
            Box(-halfSize, halfSize);
            var step = Plan();
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, step.act);
            Assert.That(Vector3.Distance(step.to, From + Vector3.right * expectedMove), Is.LessThan(1e-4f));
            Assert.IsFalse(ProbeRun.ColliderTest(scene)(step.to), "the destination keeps the original clearance");
        }

        [TestCase(.02f)]
        [TestCase(.3f)]
        public void AProbeInsideABoxCannotCrossAnotherWallBeforeItsFirstFreeSample(float thickness)
        {
            Box(-.04f, .04f);
            Box(.12f, .12f + thickness);
            var path = new ProbeRefinePath(scene, null);
            float destination = thickness < .1f ? .25f : .5f;
            Assert.IsFalse(ProbeRun.ColliderTest(scene)(From + Vector3.right * destination), "the sampled destination is free");
            Assert.IsTrue(path.ExitBlocked(From, From + Vector3.right * destination));
            Assert.AreEqual(ProbeBakedRefine.DarkAct.TakenOut, Plan().act,
                "with no safe direction, the original rule takes the embedded dark probe out instead of moving it through the wall");
        }

        [Test]
        public void ClearanceContactDoesNotPermitCrossingANearbyCollider()
        {
            Box(.04f, .06f);
            var path = new ProbeRefinePath(scene, null);
            Assert.IsTrue(ProbeRun.ColliderTest(scene)(From), "the origin fails the 5 cm clearance but is outside the collider");
            Assert.IsTrue(path.ExitBlocked(From, From + Vector3.right * .25f));
            Assert.AreNotEqual(ProbeBakedRefine.DarkAct.Moved, Plan().act);
        }

        [Test]
        public void AProbeOnAConvexSurfaceMayLeaveButMayNotEnterTheWall()
        {
            Box(0f, .1f);
            var path = new ProbeRefinePath(scene, null);
            Assert.IsTrue(path.ExitBlocked(From, From + Vector3.right * .25f));
            Assert.IsFalse(path.ExitBlocked(From, From - Vector3.right * .25f));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AThinSingleSidedMeshWallBlocksBothDirections(bool reverse)
        {
            var geometry = new ProbeTestGeometry(Matrix4x4.Translate(From));
            int source = geometry.Source("Test", true, "Thin wall", 2f, 0f);
            var a = new Vector3(.13f, -1f, -1f);
            var b = new Vector3(.13f, 1f, -1f);
            var c = new Vector3(.13f, 1f, 1f);
            var d = new Vector3(.13f, -1f, 1f);
            if (reverse) geometry.Quad(d, c, b, a, source);
            else geometry.Quad(a, b, c, d, source);
            MeshCollider(geometry);
            var path = new ProbeRefinePath(scene, null);
            Assert.IsTrue(path.Blocked(From, From + Vector3.right * .25f));
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Left, Plan().act, "a probe in free space is kept on its side of the wall");
        }

        [Test]
        public void AProbeCanLeaveTheInitialNonConvexMesh()
        {
            var geometry = GeometryBox(.1f);
            MeshCollider(geometry);
            var path = new ProbeRefinePath(scene, null);
            Assert.IsFalse(path.ExitBlocked(From, From + Vector3.right * .25f));
            var step = Plan(geometry.Build());
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, step.act);
            Assert.That(Vector3.Distance(step.to, From + Vector3.right * .25f), Is.LessThan(1e-4f));
        }

        [Test]
        public void AProbeCanLeaveAMirroredInitialMeshCollider()
        {
            var collider = MeshCollider(GeometryBox(.1f));
            collider.transform.localScale = new Vector3(-1f, 1f, 1f);
            collider.transform.position = Vector3.right * (2f * From.x);
            var path = new ProbeRefinePath(scene, null);
            Assert.IsFalse(path.ExitBlocked(From, From + Vector3.right * .25f));
        }

        [Test]
        public void ASecondSolidInTheSameMeshColliderIsNotIgnored()
        {
            var geometry = GeometryBox(.04f);
            geometry.Box(new Vector3(.12f, -1f, -1f), new Vector3(.14f, 1f, 1f), 0);
            var collider = MeshCollider(geometry);
            var path = new ProbeRefinePath(scene, null);
            Assert.IsFalse(collider.convex);
            Assert.IsTrue(path.ExitBlocked(From, From + Vector3.right * .25f), "leaving the first solid does not exempt the entire collider");
            Assert.AreEqual(ProbeBakedRefine.DarkAct.TakenOut, Plan(geometry.Build()).act);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RenderedGeometryAllowsAnExitButBlocksTheNextWall(bool sameSource)
        {
            var geometry = GeometryBox(.04f);
            Assert.IsFalse(ProbeRefinePath.GeometryExitBlocked(geometry.Build(), From, From + Vector3.right * .25f));
            int source = sameSource ? 0 : geometry.Source("Test", true, "Separate wall", 2f, .02f);
            geometry.Box(new Vector3(.12f, -1f, -1f), new Vector3(.14f, 1f, 1f), source);
            var index = geometry.Build();
            Assert.IsTrue(ProbeRefinePath.GeometryExitBlocked(index, From, From + Vector3.right * .25f));
            Assert.AreEqual(ProbeBakedRefine.DarkAct.TakenOut, Plan(index).act, "rendered geometry also guards models without colliders");
        }

        [Test]
        public void ClearanceContactWithRenderedGeometryDoesNotPermitEnteringIt()
        {
            var geometry = new ProbeTestGeometry(Matrix4x4.Translate(From));
            int source = geometry.Source("Test", true, "Close wall", 2f, .02f);
            geometry.Box(new Vector3(.04f, -1f, -1f), new Vector3(.06f, 1f, 1f), source);
            var index = geometry.Build();
            Assert.IsFalse(index.IsFree(From, ProbeRun.ClearanceRadius));
            Assert.IsTrue(index.IsFree(From, 0f), "the origin is outside the geometry despite failing clearance");
            Assert.IsTrue(ProbeRefinePath.GeometryExitBlocked(index, From, From + Vector3.right * .25f));
        }

        [Test]
        public void AProbeOnARenderedSurfaceMayLeaveButMayNotEnterTheWall()
        {
            var geometry = new ProbeTestGeometry(Matrix4x4.Translate(From));
            int source = geometry.Source("Test", true, "Wall boundary", 2f, .1f);
            geometry.Box(new Vector3(0f, -1f, -1f), new Vector3(.1f, 1f, 1f), source);
            var index = geometry.Build();
            Assert.IsTrue(ProbeRefinePath.GeometryExitBlocked(index, From, From + Vector3.right * .25f));
            Assert.IsFalse(ProbeRefinePath.GeometryExitBlocked(index, From, From - Vector3.right * .25f));
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void ASingleRenderedWallIsNotMistakenForTheStartingSolid(bool reverse, bool initialCollider)
        {
            if (initialCollider)
                Box(-.04f, .04f);
            var geometry = new ProbeTestGeometry(Matrix4x4.Translate(From));
            int source = geometry.Source("Test", true, "Open rendered wall", 2f, 0f);
            var a = new Vector3(.13f, -1f, -1f);
            var b = new Vector3(.13f, 1f, -1f);
            var c = new Vector3(.13f, 1f, 1f);
            var d = new Vector3(.13f, -1f, 1f);
            if (reverse) geometry.Quad(d, c, b, a, source);
            else geometry.Quad(a, b, c, d, source);
            var index = geometry.Build();
            Assert.IsTrue(ProbeRefinePath.GeometryExitBlocked(index, From, From + Vector3.right * .25f));
            Assert.AreNotEqual(ProbeBakedRefine.DarkAct.Moved, Plan(index).act);
        }

        [Test]
        public void TwoOpenRenderedFacesDoNotEstablishAContainingSolid()
        {
            var geometry = new ProbeTestGeometry(Matrix4x4.Translate(From));
            int source = geometry.Source("Test", true, "Open slab", 2f, .26f);
            geometry.Quad(new Vector3(.13f, -1f, -1f), new Vector3(.13f, 1f, -1f), new Vector3(.13f, 1f, 1f), new Vector3(.13f, -1f, 1f), source);
            geometry.Quad(new Vector3(-.13f, -1f, 1f), new Vector3(-.13f, 1f, 1f), new Vector3(-.13f, 1f, -1f), new Vector3(-.13f, -1f, -1f), source);
            Assert.IsTrue(ProbeRefinePath.GeometryExitBlocked(geometry.Build(), From, From + Vector3.right * .25f));
        }

        [Test]
        public void AFullRaycastBufferDoesNotHideASeparateWall()
        {
            for (int i = 0; i < 20; i++)
            {
                float halfSize = .01f + i * .001f;
                Box(-halfSize, halfSize);
            }
            // This face is visible only to the reverse ray. The forward ray also starts inside all twenty boxes.
            var geometry = new ProbeTestGeometry(Matrix4x4.Translate(From));
            int source = geometry.Source("Test", true, "Reverse-facing wall", 2f, 0f);
            geometry.Quad(new Vector3(.13f, -1f, -1f), new Vector3(.13f, 1f, -1f), new Vector3(.13f, 1f, 1f), new Vector3(.13f, -1f, 1f), source);
            var wall = MeshCollider(geometry);
            var path = new ProbeRefinePath(scene, null);
            var all = new RaycastHit[32];
            Assert.Greater(scene.GetPhysicsScene().Raycast(From + Vector3.right * .25f, Vector3.left, all, .25f), 16,
                "the fixture must overflow the helper's initial buffer");
            Assert.IsTrue(path.ExitBlocked(From, From + Vector3.right * .25f));
            UnityEngine.Object.DestroyImmediate(wall.gameObject);
            Physics.SyncTransforms();
            Assert.IsFalse(path.ExitBlocked(From, From + Vector3.right * .25f), "all remaining colliders contain the origin and can be exited");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ThePathUsesTheClearanceQueriesTriggerPolicy(bool hitTriggers)
        {
            Physics.queriesHitTriggers = hitTriggers;
            Box(-.04f, .04f);
            Box(.12f, .14f).isTrigger = true;
            var path = new ProbeRefinePath(scene, null);
            Assert.AreEqual(hitTriggers, path.ExitBlocked(From, From + Vector3.right * .25f));
        }
    }
}
