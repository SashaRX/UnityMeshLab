// PrepareCollidersTests.cs — the Colliders prepare step on scene objects: a MeshCollider on
// every collision node, the largest on the root when it sits at the root's placement, the
// nodes' renderers removed, the LOD fallback, a root with a MeshCollider left alone, a hull
// (_COL_Hull{N}) made a convex collider or a BoxCollider, a SphereCollider or a CapsuleCollider, and the surface each collider gets
// from its part's name, its materials or the model's name.
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
{
    public class PrepareCollidersTests
    {
        readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var o in owned) if (o) Object.DestroyImmediate(o);
            owned.Clear();
        }

        // Records the surface each collider's object would get.
        sealed class RecordingBinding : ISurfaceBinding
        {
            internal readonly Dictionary<string, string> bound = new Dictionary<string, string>();
            public string Unavailable => null;

            public void Begin() { /* it looks no asset up: nothing to forget */ }

            public void Bind(PrepareContext context, GameObject host, string surface, string origin, string subject, PrepareReport report, bool apply)
            {
                // As a real binding does: a host without its surface is a change, so a run that only binds still applies.
                if (!bound.ContainsKey(host.name)) report.Add(PrepareLevel.Changed, subject, "Surface", surface ?? "none");
                if (apply) bound[host.name] = surface;
            }
        }

        Mesh Box(string name, float size)
        {
            float h = size / 2;
            var mesh = new Mesh
            {
                name = name,
                vertices = new[]
                {
                    new Vector3(-h, -h, -h), new Vector3(h, -h, -h), new Vector3(h, h, -h), new Vector3(-h, h, -h),
                    new Vector3(-h, -h, h), new Vector3(h, -h, h), new Vector3(h, h, h), new Vector3(-h, h, h),
                },
                triangles = new[]
                {
                    0, 2, 1, 0, 3, 2,  4, 5, 6, 4, 6, 7,  0, 1, 5, 0, 5, 4,
                    2, 3, 7, 2, 7, 6,  1, 2, 6, 1, 6, 5,  0, 4, 7, 0, 7, 3,
                },
            };
            owned.Add(mesh);
            return mesh;
        }

        // A box along the axes, its centre off the mesh's origin.
        Mesh Slab(string name, Vector3 center, Vector3 size)
        {
            var mesh = Box(name, 1);
            mesh.vertices = mesh.vertices.Select(v => center + Vector3.Scale(v, size)).ToArray();
            mesh.RecalculateBounds();
            return mesh;
        }

        Mesh Tetrahedron(string name)
        {
            var mesh = new Mesh
            {
                name = name,
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward },
                triangles = new[] { 0, 2, 1, 0, 1, 3, 0, 3, 2, 1, 2, 3 },
            };
            owned.Add(mesh);
            return mesh;
        }

        static void AssertNear(Vector3 expected, Vector3 actual)
            => Assert.Less(Vector3.Distance(expected, actual), 1e-5f, $"expected {expected:F5}, got {actual:F5}");

        // The container a convex decomposition is written as: {key}_COL, its hulls under it.
        static GameObject Hulls(GameObject root, string name)
        {
            var container = new GameObject(name);
            container.transform.SetParent(root.transform, false);
            return container;
        }

        GameObject Root(string name)
        {
            var root = new GameObject(name);
            owned.Add(root);
            return root;
        }

        static GameObject Node(GameObject root, string name, Mesh mesh, Vector3 position = default, Material material = null)
        {
            var node = new GameObject(name);
            node.transform.SetParent(root.transform, false);
            node.transform.localPosition = position;
            node.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = node.AddComponent<MeshRenderer>();
            if (material != null) renderer.sharedMaterial = material;
            return node;
        }

        static PrepareResult Apply(GameObject root, IPrepareStep step)
            => PrepareRunner.Apply(PrepareTarget.ForSceneObject(root), new[] { step });

        [Test]
        public void Apply_GivesEveryCollisionNodeAColliderAndTheLargestGoesOnTheRoot()
        {
            var root = Root("Bench");
            Node(root, "Base_Concrete_LOD0", Box("Base", 2));
            var baseCol = Node(root, "Base_Concrete_COL", Box("Base_Concrete_COL", 2));
            var seatCol = Node(root, "Seat_Wood_COL", Box("Seat_Wood_COL", 1), new Vector3(0, 1.5f, 0));
            var binding = new RecordingBinding();

            var result = Apply(root, new ColliderStep(binding));

            Assert.IsTrue(result.Applied && result.Changes, result.ToString());
            var main = root.GetComponent<MeshCollider>();
            Assert.IsNotNull(main, "the largest collider, its node at the root's placement, goes on the root");
            Assert.AreEqual("Base_Concrete_COL", main.sharedMesh.name);
            Assert.IsFalse(main.convex);
            Assert.AreEqual(ColliderStep.DefaultCooking, main.cookingOptions);
            Assert.IsTrue(baseCol == null, "the node whose collider went to the root is removed");
            Assert.AreEqual("Seat_Wood_COL", seatCol.GetComponent<MeshCollider>().sharedMesh.name, "the others stay on their nodes");
            Assert.IsTrue(seatCol.GetComponent<MeshRenderer>() == null && seatCol.GetComponent<MeshFilter>() == null, "Seat_Wood_COL keeps a renderer");
            Assert.IsNotNull(root.transform.Find("Base_Concrete_LOD0").GetComponent<MeshRenderer>(), "render nodes keep theirs");
            Assert.AreEqual("Concrete", binding.bound["Bench"]);
            Assert.AreEqual("Wood", binding.bound["Seat_Wood_COL"]);
        }

        [Test]
        public void AnyDepth_TakesTheCollisionInsideGroupsToo_ByTheModelsNameAndParts()
        {
            var root = Root("SM_Fence_Wood");
            Node(root, "Block0_COL", Box("Block0_COL", 2));
            Node(root, "Gate_LOD0", Box("Gate", 1), default, RenderMaterial("M_Metal"));
            var group = Hulls(Hulls(root, "Group"), "Inner");
            var rail = Node(Hulls(group, "Rail_COL"), "Rail_COL_Hull0", Tetrahedron("Rail_COL_Hull0"), Vector3.right);
            var gate = Node(group, "Gate_COL", Box("Gate_COL", 1), Vector3.right);
            var binding = new RecordingBinding();

            Apply(root, new ColliderStep(binding));
            Assert.IsNull(rail.GetComponent<Collider>(), "Prepare's own step looks two levels down");
            var result = Apply(root, new ColliderStep(binding) { AnyDepth = true });

            Assert.IsNotNull(rail.GetComponent<MeshCollider>(), result.ToString());
            Assert.IsNotNull(gate.GetComponent<MeshCollider>(), result.ToString());
            Assert.AreEqual(1, root.GetComponents<Collider>().Length, "one main collider, and it is the model's");
            Assert.AreEqual("Wood", binding.bound["Rail_COL_Hull0"], "no part names a surface: the model's name does");
            Assert.AreEqual("Metal", binding.bound["Gate_COL"], "the part's render node stands outside the group");
            Assert.IsFalse(Apply(root, new ColliderStep(binding) { AnyDepth = true }).Changes, "a second run changes nothing");
        }

        [Test]
        public void AnyDepth_LeavesAnObjectWithAColliderOfItsOwnAsItIs()
        {
            var root = Root("Street");
            Node(root, "Kerb_COL", Box("Kerb_COL", 2));
            var lamp = Hulls(Hulls(root, "Props"), "Lamp");
            var mesh = Box("Lamp_COL", 4);
            var node = Node(lamp, "Lamp_COL", mesh);
            lamp.AddComponent<MeshCollider>().sharedMesh = mesh;

            var result = Apply(root, new ColliderStep { AnyDepth = true });

            Assert.AreEqual("Kerb_COL", root.GetComponent<MeshCollider>().sharedMesh.name, result.ToString());
            Assert.AreEqual(2, root.GetComponentsInChildren<Collider>(true).Length, "the lamp collides by its mesh once, not twice");
            Assert.IsTrue(node != null && node.GetComponent<MeshFilter>() != null, "nothing of the lamp was changed");
        }

        [Test]
        public void AnyDepth_GivesADeepMeshItsColliderThoughTheRootHasOneOfItsName()
        {
            var root = Root("Wall");
            Node(root, "Block_COL", Box("Block_COL", 2));
            var deep = Node(Hulls(Hulls(root, "Group"), "Arm"), "Block_COL", Box("Block_COL", 1), Vector3.right);
            Apply(root, new ColliderStep());
            Assert.IsNull(deep.GetComponent<Collider>(), "Prepare's own step does not look there");

            var result = Apply(root, new ColliderStep { AnyDepth = true });

            Assert.IsNotNull(deep.GetComponent<MeshCollider>(), result.ToString());
            Assert.AreEqual(1, root.GetComponents<Collider>().Length);
        }

        [Test]
        public void Apply_MakesAHullAConvexColliderAndABoxHullABoxCollider()
        {
            var root = Root("Wall");
            Node(root, "Wall_LOD0", Box("Wall", 2));
            var hulls = Hulls(root, "Wall_COL");
            var slab = Node(hulls, "Wall_COL_Hull0", Box("Wall_COL_Hull0", 2));
            var wedge = Node(hulls, "Wall_COL_Hull1", Tetrahedron("Wall_COL_Hull1"));
            var sill = Node(hulls, "Wall_COL_Hull2", Slab("Wall_COL_Hull2", new Vector3(0, 1.5f, .25f), new Vector3(2, .1f, .5f)));

            var result = Apply(root, new ColliderStep());

            Assert.IsTrue(result.Applied && result.Changes, result.ToString());
            var main = root.GetComponent<BoxCollider>();
            Assert.IsNotNull(main, "the largest hull is a box at the root's placement: " + result);
            AssertNear(Vector3.zero, main.center);
            AssertNear(Vector3.one * 2, main.size);
            Assert.IsNull(root.GetComponent<MeshCollider>(), "one collider for the hull, not two");
            Assert.IsTrue(slab == null, "the node whose collider went to the root is removed");
            var convex = wedge.GetComponent<MeshCollider>();
            Assert.IsTrue(convex.convex, "a hull collides as a convex shape");
            Assert.AreEqual("Wall_COL_Hull1", convex.sharedMesh.name);
            Assert.AreEqual(ColliderStep.DefaultCooking, convex.cookingOptions);
            Assert.IsNull(wedge.GetComponent<BoxCollider>());
            var box = sill.GetComponent<BoxCollider>();
            Assert.IsNotNull(box, "a hull that is a box along its node's axes: " + result);
            AssertNear(new Vector3(0, 1.5f, .25f), box.center);
            AssertNear(new Vector3(2, .1f, .5f), box.size);
            Assert.IsNull(sill.GetComponent<MeshCollider>());
            Assert.IsTrue(sill.GetComponent<MeshFilter>() == null && wedge.GetComponent<MeshRenderer>() == null, "a collision node is not drawn");

            var again = Apply(root, new ColliderStep());

            Assert.IsFalse(again.Changes, again.ToString());
            Assert.AreEqual(2, root.GetComponentsInChildren<BoxCollider>().Length);
            Assert.AreEqual(1, root.GetComponentsInChildren<MeshCollider>().Length);
            StringAssert.Contains("the root already has a BoxCollider", again.Steps.Single().Report.Lines.First(l => l.check == "Collider").message);
        }

        [Test]
        public void Apply_GivesABoxHullItsSurfaceOnALaterRun()
        {
            var root = Root("Wall");
            var hulls = Hulls(root, "Wall_COL");
            Node(hulls, "Wall_Concrete_COL_Hull0", Box("Wall_Concrete_COL_Hull0", 2));
            var sill = Node(hulls, "Sill_Wood_COL_Hull1", Slab("Sill_Wood_COL_Hull1", Vector3.up, new Vector3(1, .1f, 1)));
            Apply(root, new ColliderStep());
            var binding = new RecordingBinding();

            Apply(root, new ColliderStep(binding));

            Assert.AreEqual("Wood", binding.bound["Sill_Wood_COL_Hull1"], "a hull that collides as a box, its mesh gone, is still a collider of the model's");
            Assert.AreEqual(1, sill.GetComponents<BoxCollider>().Length);
        }

        // A sphere's or a capsule's mesh as the Collision tab makes it: around the shape that holds a box.
        Mesh Round(string name, CollisionConvex.Want want, Vector3 center, Vector3 half)
        {
            var box = Slab(name, center, half * 2);
            var made = CollisionConvex.Build(box.vertices, box.triangles, new CollisionConvex.Settings { want = want, tolerance = .02f, maxVertices = 16 });
            Assert.IsTrue(made.ok, made.error);
            var mesh = new Mesh { name = name, vertices = made.positions, triangles = made.indices };
            owned.Add(mesh);
            return mesh;
        }

        [Test]
        public void Apply_MakesARoundHullASphereOrACapsuleCollider()
        {
            var root = Root("Barrel");
            var hulls = Hulls(root, "Barrel_COL");
            var half = new Vector3(.5f, 1, .5f);
            var body = Node(hulls, "Barrel_COL_Hull0", Round("Barrel_COL_Hull0", CollisionConvex.Want.Capsule, Vector3.up, half));
            var knob = Node(hulls, "Barrel_COL_Hull1", Round("Barrel_COL_Hull1", CollisionConvex.Want.Sphere, new Vector3(0, 2.2f, 0), Vector3.one * .1f));

            var result = Apply(root, new ColliderStep());

            Assert.IsTrue(result.Applied && result.Changes, result.ToString());
            var capsule = root.GetComponent<CapsuleCollider>();
            Assert.IsNotNull(capsule, "the largest hull is a capsule at the root's placement: " + result);
            Assert.AreEqual(1, capsule.direction, "along Y");
            AssertNear(Vector3.up, capsule.center);
            // Around the box: its radius reaches the box's corners seen along the axis.
            Assert.AreEqual(Mathf.Sqrt(.5f), capsule.radius, 1e-3f);
            Assert.Greater(capsule.height, 2f);
            Assert.IsNull(root.GetComponent<MeshCollider>(), "one collider for the hull, not two");
            Assert.IsTrue(body == null, "the node whose collider went to the root is removed");
            var sphere = knob.GetComponent<SphereCollider>();
            Assert.IsNotNull(sphere, "a hull that is a mesh around a sphere: " + result);
            AssertNear(new Vector3(0, 2.2f, 0), sphere.center);
            Assert.AreEqual(.1f * Mathf.Sqrt(3), sphere.radius, 1e-3f);
            Assert.IsNull(knob.GetComponent<MeshCollider>());
            Assert.IsTrue(knob.GetComponent<MeshFilter>() == null, "a collision node is not drawn");

            var again = Apply(root, new ColliderStep());

            Assert.IsFalse(again.Changes, again.ToString());
            StringAssert.Contains("the root already has a CapsuleCollider", again.Steps.Single().Report.Lines.First(l => l.check == "Collider").message);
            Assert.AreEqual(1, knob.GetComponents<SphereCollider>().Length);
        }

        [Test]
        public void Apply_KeepsARoundHullUnderAnUnevenScaleAConvexMesh()
        {
            var root = Root("Barrel");
            root.transform.localScale = new Vector3(1, 2, 1);
            var hulls = Hulls(root, "Barrel_COL");
            var ball = Node(hulls, "Barrel_COL_Hull0", Round("Barrel_COL_Hull0", CollisionConvex.Want.Sphere, Vector3.zero, Vector3.one * .5f));

            var result = Apply(root, new ColliderStep());

            Assert.IsNull(root.GetComponent<SphereCollider>(), "a sphere collider takes the largest axis of an uneven scale, its mesh each: " + result);
            Assert.IsNull(ball != null ? ball.GetComponent<SphereCollider>() : null);
            var convex = root.GetComponent<MeshCollider>();
            Assert.IsNotNull(convex, result.ToString());
            Assert.IsTrue(convex.convex);
            Assert.IsFalse(Apply(root, new ColliderStep()).Changes);
        }

        [Test]
        public void Apply_KeepsABoxHullOffTheRootsPlacementAConvexMesh()
        {
            var root = Root("Wall");
            var hulls = Hulls(root, "Wall_COL");
            var moved = Node(hulls, "Wall_COL_Hull0", Box("Wall_COL_Hull0", 2), new Vector3(1, 0, 0));

            var result = Apply(root, new ColliderStep());

            Assert.IsNull(moved.GetComponent<BoxCollider>(), "its offset may yet be baked into its mesh, which a box would not follow: " + result);
            Assert.IsTrue(moved.GetComponent<MeshCollider>().convex);
            Assert.IsFalse(Apply(root, new ColliderStep()).Changes);
        }

        [Test]
        public void Apply_MakesAHullsEarlierColliderConvex()
        {
            var root = Root("Wall");
            var hulls = Hulls(root, "Wall_COL");
            var hull = Node(hulls, "Wall_COL_Hull0", Tetrahedron("Wall_COL_Hull0"), Vector3.up);
            var earlier = hull.AddComponent<MeshCollider>();
            earlier.sharedMesh = hull.GetComponent<MeshFilter>().sharedMesh;
            earlier.convex = false;

            var result = Apply(root, new ColliderStep());

            Assert.IsTrue(result.Changes, result.ToString());
            Assert.AreSame(earlier, hull.GetComponent<MeshCollider>(), "the collider it has is kept");
            Assert.IsTrue(earlier.convex);
            Assert.AreEqual(1, hull.GetComponents<MeshCollider>().Length);
            Assert.IsFalse(Apply(root, new ColliderStep()).Changes);
        }

        [Test]
        public void Apply_LeavesAHullWithoutVolumeNonConvexAndSaysSo()
        {
            var root = Root("Wall");
            var hulls = Hulls(root, "Wall_COL");
            var sheet = new Mesh
            {
                name = "Wall_COL_Hull0",
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, new Vector3(1, 1, 0) },
                triangles = new[] { 0, 2, 1, 1, 2, 3 },
            };
            owned.Add(sheet);
            var hull = Node(hulls, "Wall_COL_Hull0", sheet, Vector3.up);

            var result = Apply(root, new ColliderStep());

            Assert.IsFalse(hull.GetComponent<MeshCollider>().convex, "no convex collider can be cooked from a sheet");
            var warning = result.Steps.Single().Report.Lines.Single(l => l.check == "Collider" && l.level == PrepareLevel.Warning);
            StringAssert.Contains("has no volume", warning.message);
        }

        [Test]
        public void Apply_LeavesTheMainColliderOnItsNodeWhenItSitsOffTheRootsPlacement()
        {
            var root = Root("Bench");
            var baseCol = Node(root, "Base_Concrete_COL", Box("Base_Concrete_COL", 2), new Vector3(0.392f, 0, 0.002f));
            Node(root, "Seat_Wood_COL", Box("Seat_Wood_COL", 1));

            Apply(root, new ColliderStep());

            Assert.IsNull(root.GetComponent<MeshCollider>(), "on the root its mesh would land elsewhere");
            Assert.AreEqual("Base_Concrete_COL", baseCol.GetComponent<MeshCollider>().sharedMesh.name);
        }

        [Test]
        public void Apply_RemovesTheMainNodesOwnColliderWhenTheRootTakesItsPlace()
        {
            var root = Root("Bench");
            var baseCol = Node(root, "Base_Concrete_COL", Box("Base_Concrete_COL", 2));
            baseCol.AddComponent<MeshCollider>().sharedMesh = baseCol.GetComponent<MeshFilter>().sharedMesh;

            Apply(root, new ColliderStep());

            Assert.AreEqual("Base_Concrete_COL", root.GetComponent<MeshCollider>().sharedMesh.name);
            Assert.IsTrue(baseCol == null, "one collider for the mesh, not two: the node is removed");
        }

        [Test]
        public void Apply_KeepsTheMainNodeThatHoldsMoreThanItsCollision()
        {
            var root = Root("Bench");
            var baseCol = Node(root, "Base_Concrete_COL", Box("Base_Concrete_COL", 2));
            Node(baseCol, "Marker", Box("Marker", .1f));

            var result = Apply(root, new ColliderStep());

            Assert.AreEqual("Base_Concrete_COL", root.GetComponent<MeshCollider>().sharedMesh.name);
            Assert.IsTrue(baseCol != null, "it has a child: " + result);
            Assert.IsNull(baseCol.GetComponent<MeshRenderer>(), "a collision node is not drawn");
        }

        [Test]
        public void Apply_SwitchesOnAnInactiveCollisionNodeThatAlreadyHasItsCollider()
        {
            var root = Root("Bench");
            var seat = Node(root, "Seat_Wood_COL", Box("Seat_Wood_COL", 1), new Vector3(0, 1, 0));
            seat.AddComponent<MeshCollider>().sharedMesh = seat.GetComponent<MeshFilter>().sharedMesh;
            Object.DestroyImmediate(seat.GetComponent<MeshRenderer>());
            Object.DestroyImmediate(seat.GetComponent<MeshFilter>());
            seat.SetActive(false);

            var result = Apply(root, new ColliderStep());

            Assert.IsTrue(seat.activeSelf, result.ToString());
        }

        [Test]
        public void Apply_KeepsTheColliderOfAModelWhoseOnlyMeshIsOnItsRoot()
        {
            var root = Root("Crate");
            root.AddComponent<MeshFilter>().sharedMesh = Box("Crate", 1);
            root.AddComponent<MeshRenderer>();

            Assert.IsTrue(Apply(root, new ColliderStep()).Changes);

            Assert.AreEqual("Crate", root.GetComponent<MeshCollider>().sharedMesh.name);
            Assert.IsNotNull(root.GetComponent<MeshRenderer>(), "a render node keeps its renderer");
            Assert.IsFalse(Apply(root, new ColliderStep()).Changes);
        }

        [Test]
        public void Apply_ASecondTimeChangesNothing()
        {
            foreach (var offset in new[] { Vector3.zero, new Vector3(0.392f, 0, 0.002f) })
            {
                var root = Root("Bench");
                Node(root, "Base_Concrete_COL", Box("Base_Concrete_COL", 2), offset);
                Node(root, "Seat_Wood_COL", Box("Seat_Wood_COL", 1));
                Assert.IsTrue(Apply(root, new ColliderStep()).Changes);

                var again = Apply(root, new ColliderStep());

                Assert.IsFalse(again.Changes, again.ToString());
                Assert.AreEqual(1, root.GetComponentsInChildren<MeshCollider>().Count(c => c.sharedMesh.name == "Base_Concrete_COL"));
            }
        }

        [Test]
        public void Apply_KeepsTheRootsMeshColliderAndGivesTheOtherCollisionNodesTheirs()
        {
            var root = Root("TrashCan");
            var own = Box("Own", 4);
            root.AddComponent<MeshCollider>().sharedMesh = own;
            // Smaller than the root's and at its placement: it still stays on its node.
            var col = Node(root, "Can_Metal_COL", Box("Can_Metal_COL", 1));
            var binding = new RecordingBinding();

            var result = Apply(root, new ColliderStep(binding));

            Assert.IsTrue(result.Applied && result.Changes, result.ToString());
            Assert.AreSame(own, root.GetComponent<MeshCollider>().sharedMesh, "the root's collider stays the main one");
            Assert.AreEqual(1, root.GetComponents<MeshCollider>().Length);
            Assert.AreEqual("Can_Metal_COL", col.GetComponent<MeshCollider>().sharedMesh.name, "a node added since collides on its node");
            Assert.IsNull(col.GetComponent<MeshRenderer>());
            Assert.AreEqual("Metal", binding.bound["Can_Metal_COL"]);
            StringAssert.Contains("stays the main collider", result.Steps.Single().Report.Lines.First(l => l.check == "Collider" && l.level == PrepareLevel.Unchanged).message);
            Assert.IsFalse(Apply(root, new ColliderStep(binding)).Changes, "a second run changes nothing");
        }

        [Test]
        public void Apply_ReplacesARootsMeshColliderWhoseMeshIsGone()
        {
            var root = Root("Cart");
            var old = Box("Cart_COL", 2);
            root.AddComponent<MeshCollider>().sharedMesh = old;
            Object.DestroyImmediate(old);
            Node(root, "Cart_COL_Hull0", Tetrahedron("Cart_COL_Hull0"));
            var wheel = Node(root, "Cart_COL_Hull1", Box("Cart_COL_Hull1", .1f), Vector3.right);

            var preview = PrepareRunner.Preview(PrepareTarget.ForSceneObject(root), new[] { new ColliderStep() });
            var result = Apply(root, new ColliderStep());

            StringAssert.Contains("without a mesh removed", preview.ToString());
            Assert.AreEqual("Cart_COL_Hull0", root.GetComponents<MeshCollider>().Single().sharedMesh.name, "the largest one is the root's, and the empty one is gone: " + result);
            Assert.IsNotNull(wheel.GetComponent<Collider>(), "the others stay on their nodes");
            Assert.IsFalse(Apply(root, new ColliderStep()).Changes, "a second run changes nothing");
        }

        [Test]
        public void Apply_RemovesAnEmptyMeshColliderBesideTheRootsOwnBox()
        {
            var root = Root("Crate");
            root.AddComponent<BoxCollider>();
            root.AddComponent<MeshCollider>();

            var result = Apply(root, new ColliderStep());

            Assert.IsNull(root.GetComponent<MeshCollider>(), result.ToString());
            Assert.IsNotNull(root.GetComponent<BoxCollider>());
            StringAssert.Contains("the root already has a BoxCollider", result.ToString());
        }

        [Test]
        public void Apply_GivesARootThatHasItsMeshColliderItsSurface()
        {
            var concrete = ScriptableObject.CreateInstance<PrepareTestSurfaceData>();
            concrete.name = "Concrete";
            owned.Add(concrete);
            var settings = new SurfaceBindingSettings
            {
                componentType = typeof(PrepareTestSurface).FullName, field = "_material", dataType = nameof(PrepareTestSurfaceData),
            };
            var binding = new ComponentSurfaceBinding(settings, (type, name, near) => name == "Concrete" ? concrete : null);
            var root = Root("Column");
            root.AddComponent<MeshCollider>().sharedMesh = Box("Column_Concrete_COL", 1);
            var col = Node(root, "Column_Concrete_COL", Box("Other", 1));

            var result = Apply(root, new ColliderStep(binding));

            Assert.IsTrue(result.Applied && result.Changes, result.ToString());
            Assert.AreSame(concrete, root.GetComponent<PrepareTestSurface>().Material, "from the name of the root collider's mesh");
            Assert.IsNotNull(col.GetComponent<MeshRenderer>(), "the nodes stay as they are");
            Assert.AreEqual(1, root.GetComponentsInChildren<MeshCollider>().Length);
            Assert.IsFalse(Apply(root, new ColliderStep(binding)).Changes, "a second run changes nothing");
        }

        [Test]
        public void ACollisionNodeTheRootsColliderIsTakenFor_IsNamedInTheReport_UnlessItCollides()
        {
            var root = Root("Column");
            root.AddComponent<MeshCollider>().sharedMesh = Box("Column_COL", 1);
            var col = Node(root, "Column_COL", Box("Column_COL", 2));

            foreach (var result in new[] { PrepareRunner.Preview(PrepareTarget.ForSceneObject(root), new[] { new ColliderStep() }), Apply(root, new ColliderStep()) })
            {
                var line = result.Steps.Single().Report.Lines.Single(l => l.subject == "'Column_COL'");
                Assert.AreEqual(PrepareLevel.Warning, line.level, result.ToString());
                StringAssert.Contains("no collider made", line.message);
            }
            Assert.IsNull(col.GetComponent<Collider>());

            col.AddComponent<BoxCollider>();
            Assert.IsFalse(Apply(root, new ColliderStep()).Steps.Single().Report.Lines.Any(l => l.subject == "'Column_COL'"), "it collides");
            Object.DestroyImmediate(col.GetComponent<BoxCollider>());
            root.GetComponent<MeshCollider>().sharedMesh = col.GetComponent<MeshFilter>().sharedMesh;
            Assert.IsFalse(Apply(root, new ColliderStep()).Steps.Single().Report.Lines.Any(l => l.subject == "'Column_COL'"), "the root collides by its mesh");
        }

        [Test]
        public void Apply_WithoutCollisionNodesCollidesWithTheCoarsestLodAndKeepsItsRenderers()
        {
            var root = Root("Crate");
            var lod0 = Node(root, "Crate_Wood_LOD0", Box("Crate_LOD0", 1));
            var lod1 = Node(root, "Crate_Wood_LOD1", Box("Crate_LOD1", 1));
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[]
            {
                new LOD(0.5f, new Renderer[] { lod0.GetComponent<MeshRenderer>() }),
                new LOD(0.1f, new Renderer[] { lod1.GetComponent<MeshRenderer>() }),
            });

            Apply(root, new ColliderStep());

            Assert.AreEqual("Crate_LOD1", root.GetComponent<MeshCollider>().sharedMesh.name);
            Assert.IsNotNull(lod1.GetComponent<MeshRenderer>());
            Assert.IsNull(lod0.GetComponent<MeshCollider>());
        }

        [Test]
        public void Apply_TakesTheCollisionOutOfTheLodGroup_LeavingNoEmptyEntry()
        {
            var root = Root("Crate");
            var body = Node(root, "Body_LOD0", Box("Body_LOD0", 2)).GetComponent<MeshRenderer>();
            var far = Node(root, "Body_LOD1", Box("Body_LOD1", 2)).GetComponent<MeshRenderer>();
            var main = Node(root, "Body_LOD0_COL", Box("Body_LOD0_COL", 2)).GetComponent<MeshRenderer>();
            var other = Node(root, "Cap_LOD0_COL", Box("Cap_LOD0_COL", 1)).GetComponent<MeshRenderer>();
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(0.5f, new Renderer[] { body, main, other }), new LOD(0.1f, new Renderer[] { far }) });

            Apply(root, new ColliderStep());

            var levels = group.GetLODs();
            CollectionAssert.AreEqual(new Renderer[] { body }, levels[0].renderers, "the main one's node is gone, the other's renderer");
            CollectionAssert.AreEqual(new Renderer[] { far }, levels[1].renderers);
            Assert.AreEqual(0.5f, levels[0].screenRelativeTransitionHeight, 1e-4f);
        }

        [Test]
        public void Preview_ChangesNothing()
        {
            var root = Root("Bench");
            var col = Node(root, "Seat_Wood_COL", Box("Seat_Wood_COL", 1));

            var result = PrepareRunner.Preview(PrepareTarget.ForSceneObject(root), new[] { new ColliderStep() });

            Assert.IsTrue(result.Changes && !result.Applied);
            Assert.IsNull(root.GetComponent<MeshCollider>());
            Assert.IsNotNull(col.GetComponent<MeshRenderer>());
        }

        [Test]
        public void Resolve_ReadsThePartThenItsMaterialsThenTheModel()
        {
            var words = MeshNaming.Vocabulary.Default;
            Assert.AreEqual("Wood", SurfaceBinding.Resolve("University_Bench_Straight _Seat_Wood_COL", new[] { "M_Metal" }, "SM_Glass", words).surface);
            Assert.AreEqual("Wood", SurfaceBinding.Resolve("Seat_COL", new[] { "M_Building_Atlas_01", "M_Wood_Oak" }, "SM_Glass", words).surface);
            Assert.AreEqual("Glass", SurfaceBinding.Resolve("Seat_COL", new[] { "M_Atlas" }, "SM_Glass_Door", words).surface);
            Assert.IsNull(SurfaceBinding.Resolve("Seat_COL", null, "Bench", words).surface);
            Assert.AreEqual("Wood", SurfaceBinding.Resolve("Seat_COL", new[] { "M_Wood", "M_Metal" }, "Bench", words).surface,
                "a node of several materials gets one surface: the first one a material names");
            Assert.AreEqual("Metal", SurfaceBinding.Resolve("Seat_COL", new[] { "M_Metal", "M_Wood" }, "Bench", words).surface);
        }

        [Test]
        public void Volume_IsAClosedMeshsOwnElseItsBounds()
        {
            var box = Box("Box", 2);
            Assert.IsTrue(MeshGeometry.IsClosed(box.vertices, box.triangles));
            Assert.AreEqual(8, ColliderStep.Volume(box.vertices, box.triangles, box.bounds), 1e-4);
            var open = box.triangles.Take(30).ToArray();
            Assert.IsFalse(MeshGeometry.IsClosed(box.vertices, open), "a box without its last side is open");
            Assert.AreEqual(8, ColliderStep.Volume(box.vertices, open, box.bounds), 1e-4, "its bounds' volume");
            var doubled = new[] { 0, 2, 1, 0, 1, 2 };
            Assert.IsTrue(MeshGeometry.IsClosed(box.vertices, doubled), "each edge of a triangle with its back face borders two faces");
            Assert.AreEqual(8, ColliderStep.Volume(box.vertices, doubled, box.bounds), 1e-4, "it encloses nothing: its bounds stand for it");
        }

        [Test]
        public void ComponentBinding_PutsTheSurfaceAssetOnEachColliderAndKeepsOneAlreadySet()
        {
            var wood = ScriptableObject.CreateInstance<PrepareTestSurfaceData>();
            wood.name = "Wood";
            owned.Add(wood);
            var settings = new SurfaceBindingSettings
            {
                componentType = typeof(PrepareTestSurface).FullName, field = "_material", dataType = nameof(PrepareTestSurfaceData),
            };
            var binding = new ComponentSurfaceBinding(settings, (type, name, near) => name == "Wood" ? wood : null);
            Assert.IsNull(binding.Unavailable);
            var root = Root("Bench");
            var seat = Node(root, "Seat_Wood_COL", Box("Seat_Wood_COL", 1), new Vector3(0, 1, 0));
            Node(root, "Base_Concrete_COL", Box("Base_Concrete_COL", 2), new Vector3(0, 0, 1));

            var result = Apply(root, new ColliderStep(binding));

            Assert.AreSame(wood, seat.GetComponent<PrepareTestSurface>().Material);
            var concrete = result.Steps.Single().Report.Lines.Single(l => l.check == ComponentSurfaceBinding.Check && l.subject.Contains("Base"));
            Assert.AreEqual(PrepareLevel.Warning, concrete.level, "no Concrete asset");
            var again = Apply(root, new ColliderStep(binding));
            Assert.IsFalse(again.Changes, again.ToString());
        }

        [Test]
        public void ComponentBinding_ReportsAComponentUnityDoesNotAdd()
        {
            var wood = ScriptableObject.CreateInstance<PrepareTestSurfaceData>();
            wood.name = "Wood";
            owned.Add(wood);
            var settings = new SurfaceBindingSettings
            {
                componentType = typeof(PrepareEditorOnlySurface).FullName, field = "_material", dataType = nameof(PrepareTestSurfaceData),
            };
            var binding = new ComponentSurfaceBinding(settings, (type, name, near) => name == "Wood" ? wood : null);
            var root = Root("Bench");
            var seat = Node(root, "Seat_Wood_COL", Box("Seat_Wood_COL", 1), new Vector3(0, 1, 0));

            // Unity says in the Console why it adds no editor script to an object.
            LogAssert.ignoreFailingMessages = true;
            try
            {
                var result = Apply(root, new ColliderStep(binding));

                Assert.IsNull(seat.GetComponent<PrepareEditorOnlySurface>());
                var line = result.Steps.Single().Report.Lines.Single(l => l.check == ComponentSurfaceBinding.Check);
                Assert.AreEqual(PrepareLevel.Warning, line.level, "no change is reported for it: " + result);
                StringAssert.Contains("Unity did not add PrepareEditorOnlySurface", line.message);
            }
            finally { LogAssert.ignoreFailingMessages = false; }
        }

        [Test]
        public void ComponentBinding_SaysWhyItCannotBind()
        {
            StringAssert.Contains("no surface component", new ComponentSurfaceBinding(new SurfaceBindingSettings()).Unavailable);
            StringAssert.Contains("no component type", new ComponentSurfaceBinding(new SurfaceBindingSettings { componentType = "No.Such.Type" }).Unavailable);
            var wrongField = new SurfaceBindingSettings
            {
                componentType = nameof(PrepareTestSurface), field = "_missing", dataType = nameof(PrepareTestSurfaceData),
            };
            StringAssert.Contains("no serialized field", new ComponentSurfaceBinding(wrongField).Unavailable);
        }

        PrepareTestSurfaceData Surface(string name)
        {
            var asset = ScriptableObject.CreateInstance<PrepareTestSurfaceData>();
            asset.name = name;
            owned.Add(asset);
            return asset;
        }

        Material RenderMaterial(string name)
        {
            var material = new Material(Shader.Find("Standard")) { name = name };
            owned.Add(material);
            return material;
        }

        static SurfaceBindingSettings BindingSettings() => new SurfaceBindingSettings
        {
            componentType = typeof(PrepareTestSurface).FullName,
            field = "_material",
            dataType = typeof(PrepareTestSurfaceData).FullName,
        };

        [TestCase(false)]
        [TestCase(true)]
        public void ComponentBinding_ReadsTheCollisionNodesOwnMaterialBeforeItsRendererGoes(bool onRoot)
        {
            var wood = Surface("Wood");
            var root = Root("Bench");
            var node = Node(root, "Seat_COL", Box("Seat_COL", 1), onRoot ? Vector3.zero : Vector3.up, RenderMaterial("M_Wood_Oak"));
            var host = onRoot ? root : node;
            var binding = new ComponentSurfaceBinding(BindingSettings(), (type, name, near) => name == "Wood" ? wood : null);
            var step = new ColliderStep(binding);

            var preview = PrepareRunner.Preview(PrepareTarget.ForSceneObject(root), new[] { step });

            Assert.IsNull(host.GetComponent<PrepareTestSurface>(), "Preview adds no component");
            Assert.IsNotNull(node.GetComponent<MeshRenderer>());
            var planned = preview.Steps.Single().Report.Lines.Single(l => l.check == ComponentSurfaceBinding.Check);
            Assert.AreEqual(PrepareLevel.Changed, planned.level, preview.ToString());

            var applied = Apply(root, step);

            Assert.AreSame(wood, host.GetComponent<PrepareTestSurface>()?.Material, applied.ToString());
            // On the root, the emptied node is removed whole; off it, the node stays without its renderer.
            if (onRoot) Assert.IsTrue(node == null, "the node the root collides for is removed");
            else Assert.IsNull(node.GetComponent<MeshRenderer>());
            Assert.AreEqual(planned.message, applied.Steps.Single().Report.Lines.Single(l => l.check == ComponentSurfaceBinding.Check).message);
            Assert.IsFalse(Apply(root, step).Changes, "a bound collider is stable on a second Apply");
            Assert.AreEqual(1, host.GetComponents<PrepareTestSurface>().Length);
        }

        [TestCase("Seat_COL", "M_Wood_Oak", "Wood")]
        [TestCase("Seat_COL", "M_Atlas", "Metal")]
        [TestCase("Seat_Glass_COL", "M_Wood_Oak", "Glass")]
        public void ComponentBinding_ReadsTheNameThenTheNodesOwnMaterialsThenItsRenderParts(string part, string ownMaterial, string expected)
        {
            var asset = Surface(expected);
            var root = Root("Bench");
            var node = Node(root, part, Box(part, 1), Vector3.up, RenderMaterial(ownMaterial));
            Node(root, MeshNaming.GroupKey(part) + "_LOD0", Box("Render", 1), Vector3.up, RenderMaterial("M_Metal"));
            var binding = new ComponentSurfaceBinding(BindingSettings(), (type, name, near) => name == expected ? asset : null);

            var result = Apply(root, new ColliderStep(binding));

            Assert.AreSame(asset, node.GetComponent<PrepareTestSurface>()?.Material, result.ToString());
        }

        [Test]
        public void ComponentBinding_KeepsADifferentSurfaceAlreadySetWithoutLookingAnAssetUp()
        {
            var original = Surface("CustomSurface");
            var root = Root("Bench");
            var node = Node(root, "Seat_Wood_COL", Box("Seat_Wood_COL", 1), Vector3.up);
            var component = node.AddComponent<PrepareTestSurface>();
            using (var serialized = new SerializedObject(component))
            {
                serialized.FindProperty("_material").objectReferenceValue = original;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            int lookups = 0;
            var binding = new ComponentSurfaceBinding(BindingSettings(), (type, name, near) => { lookups++; return null; });

            Apply(root, new ColliderStep(binding));
            var again = Apply(root, new ColliderStep(binding));

            Assert.AreSame(original, component.Material);
            Assert.AreEqual(0, lookups, "a surface set by hand stays even when the one its name says has no asset");
            Assert.AreEqual(1, node.GetComponents<PrepareTestSurface>().Length);
            Assert.IsFalse(again.Changes, again.ToString());
        }

        [Test]
        public void ComponentBinding_WithoutTheAssetAddsNoComponentAndBindsOnceItExists()
        {
            var root = Root("Bench");
            var node = Node(root, "Seat_Wood_COL", Box("Seat_Wood_COL", 1), Vector3.up);
            PrepareTestSurfaceData available = null;
            var binding = new ComponentSurfaceBinding(BindingSettings(), (type, name, near) => available);

            var first = Apply(root, new ColliderStep(binding));

            Assert.IsNull(node.GetComponent<PrepareTestSurface>());
            Assert.IsNotNull(node.GetComponent<MeshCollider>());
            Assert.IsTrue(first.Steps.Single().Report.Lines.Any(l => l.check == ComponentSurfaceBinding.Check && l.level == PrepareLevel.Warning));
            available = Surface("Wood");
            Apply(root, new ColliderStep(binding));

            Assert.AreSame(available, node.GetComponent<PrepareTestSurface>()?.Material);
            Assert.AreEqual(1, node.GetComponents<MeshCollider>().Length);
            Assert.IsFalse(Apply(root, new ColliderStep(binding)).Changes);
        }

        [Test]
        public void ComponentBinding_LooksEachSurfaceUpOnceAPassHoweverManyHullsNameIt()
        {
            var wood = Surface("Wood");
            var root = Root("Fence");
            for (int i = 0; i < 4; i++) Node(root, $"Board{i}_Wood_COL", Box($"Board{i}", 1 + i), new Vector3(i * 5, 1, 0));
            Node(root, "Foot_Concrete_COL", Box("Foot", 1), new Vector3(-5, 1, 0));
            Node(root, "Post_Concrete_COL", Box("Post", 1), new Vector3(-9, 1, 0));
            var asked = new List<string>();
            var binding = new ComponentSurfaceBinding(BindingSettings(), (type, name, near) => { asked.Add(name); return name == "Wood" ? wood : null; });
            var step = new ColliderStep(binding);

            var preview = PrepareRunner.Preview(PrepareTarget.ForSceneObject(root), new[] { step });

            CollectionAssert.AreEquivalent(new[] { "Wood", "Concrete" }, asked, "one the project has none of is not looked for again either");
            var lines = preview.Steps.Single().Report.Lines.Where(l => l.check == ComponentSurfaceBinding.Check).ToList();
            Assert.AreEqual(4, lines.Count(l => l.level == PrepareLevel.Changed), preview.ToString());
            Assert.AreEqual(2, lines.Count(l => l.level == PrepareLevel.Warning), preview.ToString());

            PrepareRunner.Preview(PrepareTarget.ForSceneObject(root), new[] { step });
            Assert.AreEqual(4, asked.Count, "the next pass looks again: the asset may have been made meanwhile");
        }

        [Test]
        public void ComponentBinding_ReadsEachPartsOwnRenderMaterialsInTheHierarchysOrder()
        {
            var assets = new[] { Surface("Wood"), Surface("Metal") };
            var root = Root("Bench");
            Node(root, "Seat_LOD0", Box("Seat", 1), Vector3.up, RenderMaterial("M_Atlas"));
            Node(root, "SEAT_LOD1", Box("Seat1", 1), Vector3.up, RenderMaterial("M_Wood_Oak"));
            Node(root, "Seat_LOD2", Box("Seat2", 1), Vector3.up, RenderMaterial("M_Metal"));
            Node(root, "Leg_LOD0", Box("Leg", 1), Vector3.up, RenderMaterial("M_Metal"));
            var seat = Node(root, "Seat_COL", Box("Seat_COL", 1), Vector3.up);
            var leg = Node(root, "Leg_COL", Box("Leg_COL", 1), Vector3.up);
            var arm = Node(root, "Arm_COL", Box("Arm_COL", 1), Vector3.up);
            var binding = new ComponentSurfaceBinding(BindingSettings(), (type, name, near) => assets.FirstOrDefault(a => a.name == name));

            var result = Apply(root, new ColliderStep(binding));

            Assert.AreEqual("Wood", seat.GetComponent<PrepareTestSurface>()?.Material.name, result.ToString());
            Assert.AreEqual("Metal", leg.GetComponent<PrepareTestSurface>()?.Material.name, result.ToString());
            Assert.IsNull(arm.GetComponent<PrepareTestSurface>(), "no render node is of that part: " + result);
        }

        [Test]
        public void ComponentBinding_FindsAPrivateFieldAndMissesAnUnknownOne_EachTimeItIsAsked()
        {
            var unknown = BindingSettings();
            unknown.field = "_colour";
            for (int i = 0; i < 2; i++)
            {
                Assert.IsNull(new ComponentSurfaceBinding(BindingSettings()).Unavailable);
                StringAssert.Contains("no serialized field", new ComponentSurfaceBinding(unknown).Unavailable);
            }
        }

        [Test]
        public void FindType_GivesTheSameAnswerAskedAgain_AndKeepsTheBaseTypeApart()
        {
            foreach (string name in new[] { typeof(PrepareTestSurface).FullName, " " + nameof(PrepareTestSurface) + " " })
                for (int i = 0; i < 2; i++)
                {
                    Assert.AreEqual(typeof(PrepareTestSurface), ComponentSurfaceBinding.FindType(name, typeof(Component)));
                    Assert.IsNull(ComponentSurfaceBinding.FindType(name, typeof(ScriptableObject)), "a component is no asset type");
                }
        }

        [Test]
        public void ComponentBinding_RefusesAnAssetTypeTheFieldDoesNotTake()
        {
            var settings = BindingSettings();
            settings.dataType = typeof(Material).FullName;

            StringAssert.Contains("does not take", new ComponentSurfaceBinding(settings).Unavailable);
        }
    }
}
