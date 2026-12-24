// PivotMoveTests.cs — the Pivot tab's calculation without a scene: the points of the bounds a pivot
// snaps to, the nearest point on screen, a mesh's shift for a pivot and where an instance moves so
// its meshes stay put, the offset taken back into FBX space, and the trial import's check.
using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class PivotMoveTests
    {
        static readonly Bounds Box = new Bounds(new Vector3(1, 2, 3), new Vector3(2, 4, 6));

        [Test]
        public void BoxPoints_OfABoxAlongTheAxes_AreItsCornersEdgeMiddlesFaceCentresAndCentre()
        {
            var points = PivotMove.BoxPoints(PivotMove.AlongAxes(Box));
            Assert.AreEqual(27, points.Length);
            Assert.AreEqual(Box.min, points[0], "x, y, z at their minimum");
            Assert.AreEqual(Box.max, points[26], "x, y, z at their maximum");
            Assert.AreEqual(Box.center, points[13], "the centre");
            Assert.AreEqual(new Vector3(1, 0, 3), points[1 + 0 + 9], "the bottom face's centre");
            CollectionAssert.AllItemsAreUnique(points);
        }

        [Test]
        public void TheBoxAndThePointsOfANodeAreThoseOfItsMeshesWhereTheyStandEachPointOnce()
        {
            var quad = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 1, 0), new Vector3(0, 0, 0) };
            var apart = new[] { new Vector3(0, 0, 0), new Vector3(0, 0, 2) };
            var meshes = new List<(Vector3[], Matrix4x4)>
            {
                (quad, Matrix4x4.Translate(new Vector3(5, 0, 0))),
                // Its first point falls on the quad's second.
                (apart, Matrix4x4.Translate(new Vector3(6, 0, 0))),
            };
            CollectionAssert.AreEqual(new[] { new Vector3(5, 0, 0), new Vector3(6, 0, 0), new Vector3(6, 1, 0), new Vector3(6, 0, 2) },
                PivotMove.DistinctPoints(meshes, CancellationToken.None));
            var around = PivotMove.Around(meshes);
            Assert.AreEqual(new Vector3(5, 0, 0), around.min, "the origin is no point of it");
            Assert.AreEqual(new Vector3(6, 1, 2), around.max);
            Assert.AreEqual(new Bounds(), PivotMove.Around(new List<(Vector3[], Matrix4x4)>()), "no mesh, no box");
            using var stopped = new CancellationTokenSource();
            stopped.Cancel();
            Assert.Throws<System.OperationCanceledException>(() => PivotMove.DistinctPoints(meshes, stopped.Token));
        }

        [TestCase(0f, 0)]
        [TestCase(1f, 1)]
        [TestCase(2f, 2)]
        [TestCase(.5f, -1)]
        public void AtAlong_TellsWhichPointOfAnAxisAValueStandsAt(float x, int expected)
            => Assert.AreEqual(expected, PivotMove.AtAlong(Box, 0, x));

        [Test]
        public void BottomSide_IsTheOneThatFacesTheFloorWhereTheObjectStands()
        {
            var box = PivotMove.AlongAxes(Box);
            // As it stands: the lowest y.
            int side = PivotMove.BottomSide(box, Matrix4x4.TRS(new Vector3(5, 1, 0), Quaternion.Euler(0, 30, 0), Vector3.one), Matrix4x4.identity);
            Assert.AreEqual(new Vector3(1, 0, 3), PivotMove.SideCentre(box, side));
            // A file that stands z up is turned -90 degrees about x and scaled 100: its floor is the lowest z.
            var zUp = Matrix4x4.TRS(Vector3.zero, Quaternion.Euler(-90, 0, 0), Vector3.one * 100);
            Assert.AreEqual(new Vector3(1, 2, 0), PivotMove.SideCentre(box, PivotMove.BottomSide(box, zUp, zUp)));
            // Leaning in the scene: as the model stands in its own file.
            var leaning = Matrix4x4.Rotate(Quaternion.Euler(0, 0, 50)) * zUp;
            Assert.AreEqual(new Vector3(1, 2, 0), PivotMove.SideCentre(box, PivotMove.BottomSide(box, leaning, zUp)));
            // Lying on its side in the scene: the side it lies on.
            var lying = Matrix4x4.Rotate(Quaternion.Euler(0, 0, 90));
            Assert.AreEqual(new Vector3(0, 2, 3), PivotMove.SideCentre(box, PivotMove.BottomSide(box, lying, Matrix4x4.identity)));
        }

        [Test]
        public void SideFacing_GoesByTheSidesNormalOnAFlattenedNode()
        {
            // Turned 40 degrees about z, then flattened ten times along the world's y: the side below y now faces the floor.
            var placed = Matrix4x4.Scale(new Vector3(1, .1f, 1)) * Matrix4x4.Rotate(Quaternion.Euler(0, 0, 40));
            int side = PivotMove.SideFacing(PivotMove.AlongAxes(Box), placed, Vector3.down, out float facing);
            Assert.AreEqual(2, side, "the minimum of y");
            Assert.Greater(facing, .985f);
        }

        [Test]
        public void Metres_AreTheScenesAlongTheNodesAxes()
        {
            var placed = Matrix4x4.TRS(new Vector3(3, 0, 0), Quaternion.Euler(-90, 20, 0), new Vector3(100, 100, 50));
            var perUnit = PivotMove.MetresPerUnit(placed);
            Assert.That(Vector3.Distance(new Vector3(100, 100, 50), perUnit), Is.LessThan(1e-3f));
            var pivot = new Vector3(.01f, -.02f, .04f);
            var metres = PivotMove.ToMetres(pivot, perUnit);
            Assert.That(Vector3.Distance(new Vector3(1, -2, 2), metres), Is.LessThan(1e-4f));
            Assert.That(Vector3.Distance(pivot, PivotMove.FromMetres(metres, perUnit)), Is.LessThan(1e-6f));
            Assert.AreEqual(1f, PivotMove.MetresPerUnit(Matrix4x4.Scale(new Vector3(0, 1, 1))).x, "a scale of zero takes the value as it is");
        }

        [Test]
        public void MovesAlong_NamesThePartsAndTheEmptyNodes()
        {
            Assert.IsNull(PivotMove.MovesAlong(0, 0));
            StringAssert.StartsWith("The pivots of its 4 parts and 2 empty nodes move by the same distance.", PivotMove.MovesAlong(4, 2));
            StringAssert.StartsWith("The pivots of its 3 parts move by the same distance.", PivotMove.MovesAlong(3, 0));
            StringAssert.StartsWith("The pivot of its 1 part moves by the same distance.", PivotMove.MovesAlong(1, 0));
            string empty = PivotMove.MovesAlong(0, 1);
            StringAssert.StartsWith("Its 1 empty node moves by the same distance.", empty);
            StringAssert.DoesNotContain("door", empty, "there is no part that could turn");
            Assert.IsNull(PivotMove.MovesAlong(0, 0, true));
            StringAssert.StartsWith("Its parts and empty nodes keep their pivots", PivotMove.MovesAlong(3, 1, true));
            StringAssert.StartsWith("Its parts keep their pivots", PivotMove.MovesAlong(3, 0, true));
            StringAssert.StartsWith("Its empty nodes keep their pivots", PivotMove.MovesAlong(0, 2, true));
        }

        [Test]
        public void ASizeIsWrittenTheSameInEveryLocale()
        {
            var culture = System.Threading.Thread.CurrentThread.CurrentCulture;
            try
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("ru-RU");
                Assert.AreEqual("0.849 × 1 × 0.849 m", PivotMove.Metres(new Vector3(.849f, 1f, .849f)));
                Assert.AreEqual("(0, 0.5, -0.25)", PivotMove.Format(new Vector3(0f, .5f, -.25f)));
            }
            finally { System.Threading.Thread.CurrentThread.CurrentCulture = culture; }
        }

        [Test]
        public void ClosedScenes_AreTheSceneFilesNotOpenEachOnceByName()
        {
            var files = new[] { "Assets/B/Yard.unity", "Assets/Door.prefab", "Assets/A/Attic.unity", "Assets/B/Yard.unity", "Assets/Hall.unity" };
            CollectionAssert.AreEqual(new[] { "Assets/A/Attic.unity", "Assets/B/Yard.unity" },
                PivotClosedScenes.Closed(files, new[] { "Assets/Hall.unity" }));
            Assert.AreEqual("Attic, Yard and 1 more", PivotClosedScenes.Names(new[] { "Assets/A/Attic.unity", "Assets/B/Yard.unity", "Assets/Z.unity" }, 2));
        }

        [Test]
        public void WhatTheSidecarKeeps_IsSaidWithTheWayOut()
        {
            Assert.IsNull(SidecarStore.KeptFor(null));
            var data = ScriptableObject.CreateInstance<Uv2DataAsset>();
            try
            {
                Assert.IsNull(SidecarStore.KeptFor(data), "a sidecar that holds only settings is in nobody's way");
                data.entries.Add(new MeshUv2Entry { meshName = "Door" });
                data.entries.Add(new MeshUv2Entry { meshName = "Frame" });
                string all = SidecarStore.KeptFor(data, null, true);
                StringAssert.Contains("UV2 of 2 meshes", all);
                Assert.Less(all.IndexOf("Overwrite FBX"), all.IndexOf("Remove Saved UV2"), "the file takes the UV2 before it is removed here");
                string unused = SidecarStore.KeptFor(data, null, false);
                StringAssert.Contains("Sidecar UV2 Mode is off", unused, "why it can go");
                StringAssert.Contains("Remove Saved UV2 in the bar over the canvas", unused);
                StringAssert.Contains("turn the mode on", unused);
                Assert.Less(unused.IndexOf("turn the mode on"), unused.IndexOf("Overwrite FBX"), "a save takes no UV2 the import did not put on the model");
                StringAssert.Contains("UV2 of 'Door'", SidecarStore.KeptFor(data, new[] { "Door" }));
                Assert.IsNull(SidecarStore.KeptFor(data, new[] { "Handle" }), "nothing is kept for that mesh");

                data.collisionEntries.Add(new CollisionMeshEntry { sourceMeshName = "Door" });
                StringAssert.Contains("Remove from FBX", SidecarStore.KeptFor(data, new[] { "Door" }));
                foreach (bool replayed in new[] { true, false })
                    StringAssert.Contains("Remove Saved UV2", SidecarStore.KeptFor(data, new[] { "Door" }, replayed), "both kept: both ways out");
                data.entries.Clear();
                string collision = SidecarStore.KeptFor(data);
                StringAssert.Contains("collision of 'Door'", collision);
                StringAssert.DoesNotContain("UV2", collision);
                StringAssert.DoesNotContain("Overwrite FBX", collision, "the button takes out what is kept only here too: no save has to come before it");
            }
            finally { Object.DestroyImmediate(data); }
        }

        [Test]
        public void MeshOffset_IsTheRootMoveInTheNodesSpace()
        {
            // A node turned 90° about Y and scaled 2 under the root, 5 m along X.
            var rootFromNode = Matrix4x4.TRS(new Vector3(5, 0, 0), Quaternion.Euler(0, 90, 0), Vector3.one * 2);
            var pivot = new Vector3(1, 2, 3);
            var offset = PivotMove.MeshOffset(rootFromNode, pivot);
            var moved = rootFromNode.MultiplyVector(offset);
            Assert.That(Vector3.Distance(-pivot, moved), Is.LessThan(1e-5f), "the mesh moves by -pivot in the root's space");
        }

        [Test]
        public void MovedPosition_KeepsTheMeshesWhereTheyWere()
        {
            var position = new Vector3(10, 0, -4);
            var rotation = Quaternion.Euler(0, 45, 0);
            var scale = new Vector3(2, 1, .5f);
            var pivot = new Vector3(1, 2, 3);
            var point = new Vector3(.3f, .7f, -1.1f);
            var before = Matrix4x4.TRS(position, rotation, scale).MultiplyPoint3x4(point);
            var after = Matrix4x4.TRS(PivotMove.MovedPosition(position, rotation, scale, pivot), rotation, scale).MultiplyPoint3x4(point - pivot);
            Assert.That(Vector3.Distance(before, after), Is.LessThan(1e-4f));
        }

        [Test]
        public void IsNoMove_IsRelativeToTheModelsSize()
        {
            Assert.IsTrue(PivotMove.IsNoMove(Vector3.zero, Box));
            Assert.IsTrue(PivotMove.IsNoMove(Vector3.one * 1e-8f, Box));
            Assert.IsFalse(PivotMove.IsNoMove(Vector3.up * .001f, Box));
        }

        [Test]
        public void OffsetToFbx_KeepsTheOffsetsLengthThroughTheMap()
        {
            // Unity = (z, y, x) · 0.01 + T: a mirror and centimetres.
            var fbx = new double[] { 0, 0, 0, 100, 0, 0, 100, 100, 0, 0, 100, 0, 0, 0, 50, 100, 0, 50, 100, 100, 50, 33, 71, 12 };
            var unity = new float[fbx.Length];
            for (int i = 0; i < fbx.Length / 3; i++)
            {
                unity[i * 3] = (float)(fbx[i * 3 + 2] * .01 + 2);
                unity[i * 3 + 1] = (float)(fbx[i * 3 + 1] * .01 - 1);
                unity[i * 3 + 2] = (float)(fbx[i * 3] * .01 + 3);
            }
            var fit = FbxSpaceFit.Fit(fbx, unity, 0, out string error);
            Assert.IsNotNull(fit, error);
            fit.OffsetToFbx(.5, -.25, 1, out double x, out double y, out double z);
            Assert.AreEqual(100, x, 1e-3, "Unity z is FBX x, in centimetres");
            Assert.AreEqual(-25, y, 1e-3);
            Assert.AreEqual(50, z, 1e-3);
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        [Test]
        public void Difference_PassesAnExactMoveAndNamesAVertexOffIt()
        {
            var expected = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0) };
            Assert.IsNull(PivotMove.Difference((Vector3[])expected.Clone(), expected, false));
            var off = (Vector3[])expected.Clone();
            off[2] += new Vector3(0, 0, .01f);
            StringAssert.Contains("from where the move puts it", PivotMove.Difference(off, expected, false));
            Assert.IsNull(PivotMove.Difference(off, expected, true), "a compressed import is held to its quantization");
            StringAssert.Contains("vertices instead of", PivotMove.Difference(new Vector3[0], expected, false));
            var split = new[] { expected[2], expected[0], expected[1], expected[1] };
            Assert.IsNull(PivotMove.Difference(split, expected, false), "a layout split otherwise (generated lightmap UVs) is compared as points");
            StringAssert.Contains("from where the move puts it", PivotMove.Difference(new[] { expected[0], expected[1] }, expected, false), "a point missing from the import");
        }

        // A model: Root / Part (a mesh, turned and scaled) / { Part_COL (a mesh, untouched), Handle (a mesh, turned), Part_Collider (scaled) }.
        static GameObject PartModel(out Transform part, out Transform collision, out Transform handle, out Transform scaled)
        {
            var root = new GameObject("Root");
            part = Node("Part", root.transform, new Vector3(2, 0, 1), Quaternion.Euler(0, 30, 0), new Vector3(2, 1, 1));
            collision = Node("Part_COL", part, new Vector3(0, .5f, 0), Quaternion.identity, Vector3.one);
            handle = Node("Handle", part, new Vector3(.4f, .2f, 0), Quaternion.Euler(90, 0, 0), Vector3.one);
            scaled = Node("Part_Collider", part, Vector3.zero, Quaternion.identity, Vector3.one * 1.5f);
            return root;
        }

        static Transform Node(string name, Transform parent, Vector3 position, Quaternion rotation, Vector3 scale)
        {
            var t = new GameObject(name).transform;
            t.SetParent(parent, false);
            t.localPosition = position;
            t.localRotation = rotation;
            t.localScale = scale;
            var mesh = new Mesh { name = name + "Mesh", vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };
            t.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            return t;
        }

        static void DestroyModel(GameObject root)
        {
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true)) Object.DestroyImmediate(filter.sharedMesh);
            Object.DestroyImmediate(root);
        }

        static PivotTarget TargetOf(GameObject root)
        {
            var target = new PivotTarget { model = root };
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                target.meshes.Add((filter.name, filter.sharedMesh, root.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix));
                target.meshNodes.Add(filter.transform);
            }
            return target;
        }

        [Test]
        public void Carried_IsTheCollisionChildrenThatStandWithThePart()
        {
            var root = PartModel(out var part, out var collision, out _, out _);
            try
            {
                CollectionAssert.AreEqual(new[] { collision }, PivotMove.Carried(part), "a turned node or one not named as collision stays; a scaled _Collider too");
            }
            finally { DestroyModel(root); }
        }

        [Test]
        public void PlanPart_MovesTheNodeAndKeepsEverythingElseWhereItWas()
        {
            var root = PartModel(out var part, out var collision, out var handle, out var scaled);
            using var plan = new FbxStructurePlan();
            try
            {
                var pivot = new Vector3(.5f, -.25f, .1f);
                var points = new System.Collections.Generic.Dictionary<Transform, Vector3>();
                foreach (var node in new[] { part, collision, handle, scaled })
                    points[node] = node.TransformPoint(new Vector3(.3f, .7f, -.2f));
                Assert.IsNull(PivotMove.PlanPart(TargetOf(root), part, pivot, plan));

                Assert.AreEqual(1, plan.nodeMoves.Count);
                var move = plan.nodeMoves[0];
                Assert.AreEqual("Part[0]", move.path);
                Assert.AreEqual("PartMesh", move.referenceMesh, "the part's own mesh relates the spaces");
                CollectionAssert.AreEqual(new[] { "Part[0]/Part_COL[0]" }, move.carried);
                CollectionAssert.AreEquivalent(new[] { "Part[0]/Handle[0]", "Part[0]/Part_Collider[0]" }, move.kept.ConvertAll(k => k.path));
                CollectionAssert.AreEquivalent(new[] { "PartMesh", "Part_COLMesh" }, plan.pointShifts.ConvertAll(s => s.name), "the part's points and its carried child's move; the others' do not");
                foreach (var shift in plan.pointShifts)
                    Assert.That(Vector3.Distance(-pivot, shift.offset), Is.LessThan(1e-6f));

                // Put the model where the plan says it imports: every point of every mesh stays where it was.
                part.localPosition = move.expected;
                foreach (var (path, expected) in move.kept) CollisionHierarchyAnalyzer.Find(root.transform, path).localPosition = expected;
                foreach (var node in new[] { part, collision })
                    Assert.That(Vector3.Distance(points[node], node.TransformPoint(new Vector3(.3f, .7f, -.2f) - pivot)), Is.LessThan(1e-4f), node.name + " (points shifted)");
                foreach (var node in new[] { handle, scaled })
                    Assert.That(Vector3.Distance(points[node], node.TransformPoint(new Vector3(.3f, .7f, -.2f))), Is.LessThan(1e-4f), node.name + " (kept in place)");
                Assert.IsNull(PivotMove.NodePlacement(root, plan.nodeMoves), "the moved model passes the trial import's check");
                handle.localPosition += Vector3.up * .01f;
                StringAssert.Contains("'Handle' imports", PivotMove.NodePlacement(root, plan.nodeMoves));
            }
            finally { DestroyModel(root); }
        }

        [Test]
        public void PlanPart_OfTheRootKeepsEveryNodeWithItsPivotWhereItWas()
        {
            var root = PartModel(out var part, out var collision, out var handle, out var scaled);
            var hull = Node("Root_COL", root.transform, new Vector3(0, 1, 0), Quaternion.identity, Vector3.one);
            using var plan = new FbxStructurePlan();
            try
            {
                var pivot = new Vector3(.5f, -.25f, .1f);
                var stay = new[] { part, collision, handle, scaled };
                var placed = System.Array.ConvertAll(stay, node => node.localToWorldMatrix);
                Vector3 inHull = new Vector3(.3f, .7f, -.2f), hullPoint = hull.TransformPoint(inHull);
                Assert.IsNull(PivotMove.PlanPart(TargetOf(root), root.transform, pivot, plan));

                var move = plan.nodeMoves[0];
                Assert.IsTrue(move.ofRoot);
                CollectionAssert.AreEqual(new[] { "Part[0]" }, move.kept.ConvertAll(k => k.path), "what hangs under a part follows it");
                CollectionAssert.AreEqual(new[] { "Root_COL[0]" }, move.carried);
                CollectionAssert.AreEqual(new[] { "Root_COLMesh" }, plan.pointShifts.ConvertAll(s => s.name), "no part's points move");

                // As the instances have it afterwards: the root at the pivot, the nodes where the file puts them.
                foreach (var (path, expected) in move.kept) CollisionHierarchyAnalyzer.Find(root.transform, path).localPosition = expected;
                Assert.IsNull(PivotMove.NodePlacement(root, plan.nodeMoves));
                root.transform.position = pivot;
                for (int n = 0; n < stay.Length; n++)
                {
                    Assert.That(Vector3.Distance(placed[n].GetColumn(3), stay[n].position), Is.LessThan(1e-4f), stay[n].name + "'s pivot");
                    Assert.That(Vector3.Distance(placed[n].MultiplyPoint3x4(inHull), stay[n].TransformPoint(inHull)), Is.LessThan(1e-4f), stay[n].name + "'s mesh");
                }
                Assert.That(Vector3.Distance(hullPoint, hull.TransformPoint(inHull - pivot)), Is.LessThan(1e-4f), "the root's collision stays with its points shifted");
            }
            finally { DestroyModel(root); }
        }

        [Test]
        public void TheModelsPivotMovesTheNodesPointsUnlessItsPartsKeepTheirs()
        {
            var root = PartModel(out var part, out _, out _, out _);
            try
            {
                Assert.IsNull(PivotWriting.Moving(root, null, false), "the points move, the parts' pivots along");
                Assert.AreSame(root.transform, PivotWriting.Moving(root, null, true));
                Assert.AreSame(part, PivotWriting.Moving(root, part, true), "a part's own pivot is moved as ever");
                Assert.IsNull(PivotWriting.Moving(part.GetChild(0).gameObject, null, true), "no parts to keep");
            }
            finally { DestroyModel(root); }
        }

        [Test]
        public void Solve3_InvertsAMapAndRefusesOneWithoutInverse()
        {
            var m = new double[] { 2, 0, 0, 0, 0, -3, 0, 1, 0 };
            var x = FbxStructureWrite.Solve3(m, new double[] { 4, 6, 5 });
            Assert.AreEqual(2, x[0], 1e-12);
            Assert.AreEqual(5, x[1], 1e-12);
            Assert.AreEqual(-2, x[2], 1e-12);
            Assert.IsNull(FbxStructureWrite.Solve3(new double[] { 1, 2, 3, 2, 4, 6, 0, 0, 1 }, new double[] { 1, 1, 1 }));
        }
#endif

        [Test]
        public void MeshStamp_ChangesWhenAPointMovesWithoutTheMeshMarkedDirty()
        {
            var mesh = new Mesh();
            try
            {
                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
                mesh.triangles = new[] { 0, 1, 2 };
                int before = PivotMove.Stamp(mesh);
                Assert.That(PivotMove.Stamp(mesh), Is.EqualTo(before));
                mesh.vertices = new[] { Vector3.zero, Vector3.right, new Vector3(0f, -2f, 0f) };
                Assert.That(PivotMove.Stamp(mesh), Is.Not.EqualTo(before));
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void ReadSignature_StandsWhileTheInstanceOrAnotherObjectMovesAndChangesWithItsNodes()
        {
            var instance = new GameObject("PivotSignatureInstance");
            var child = new GameObject("Child");
            var other = new GameObject("PivotSignatureOther");
            var model = new GameObject("PivotSignatureModel");
            try
            {
                child.transform.SetParent(instance.transform, false);
                const string path = "Assets/__PivotSignatureMissing.fbx";
                long read = PivotTool.ReadSignature(instance.transform, model, path);

                instance.transform.position = new Vector3(5, 0, 2);
                instance.transform.rotation = Quaternion.Euler(0, 30, 0);
                other.transform.position = Vector3.one;
                Assert.AreEqual(read, PivotTool.ReadSignature(instance.transform, model, path),
                    "the instance's read is in its own space: moving it or another object reads nothing again");

                child.transform.localPosition = new Vector3(0, 1, 0);
                long moved = PivotTool.ReadSignature(instance.transform, model, path);
                Assert.AreNotEqual(read, moved, "a node moved inside the instance");

                child.transform.localRotation = Quaternion.Euler(0, 0, 45);
                long turned = PivotTool.ReadSignature(instance.transform, model, path);
                Assert.AreNotEqual(moved, turned, "a node turned inside the instance");
                child.transform.localPosition = new Vector3(0, 2, 0);
                Assert.AreNotEqual(turned, PivotTool.ReadSignature(instance.transform, model, path),
                    "a node moved alone, its rotation and scale as they were");
                moved = PivotTool.ReadSignature(instance.transform, model, path);
                child.transform.localPosition = new Vector3(0, -2, 0);
                Assert.AreNotEqual(moved, PivotTool.ReadSignature(instance.transform, model, path), "a node mirrored across its parent");
                moved = PivotTool.ReadSignature(instance.transform, model, path);

                child.name = "Renamed";
                Assert.AreNotEqual(moved, PivotTool.ReadSignature(instance.transform, model, path), "a node renamed");
            }
            finally
            {
                Object.DestroyImmediate(instance);
                Object.DestroyImmediate(other);
                Object.DestroyImmediate(model);
            }
        }
    }
}
