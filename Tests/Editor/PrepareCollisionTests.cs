// PrepareCollisionTests.cs — the Collision prepare step: a model that has collision is left as it is, one
// with none is made by its saved plan or as the recipe's kind of object; what the step reports of a making
// that wrote, refused or stopped; in the steps of a job it gives the editor its frames; and, on an exported
// FBX, the making itself: the collision written into the file, found again, and taken by the Colliders step.
// Also the LOD group a model is read through: one of all its meshes, its own with what it leaves out, or a refusal.
using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    public class PrepareCollisionTests
    {
        [Test]
        public void DefaultKind_IsTheCollisionTabsDefaultPreset()
        {
            Assert.AreEqual(CollisionStep.DefaultKind, CollisionPresets.All[CollisionPresets.DefaultIndex].name);
            Assert.IsFalse(new PrepareRecipe().collision, "off until a recipe turns it on");
            Assert.AreEqual(CollisionStep.DefaultKind, new PrepareRecipe().collisionKind);
        }

        [Test]
        public void Collision_IsSkippedOnWhatIsNotMadeFromAModel()
        {
            var root = new GameObject("Bench");
            try
            {
                var result = PrepareRunner.Preview(PrepareTarget.ForSceneObject(root), new IPrepareStep[] { new CollisionStep() });
                StringAssert.Contains("not made from a model", result.Steps.Single().Skipped);
            }
            finally { Object.DestroyImmediate(root); }
        }

        // A model's hierarchy as an import leaves it: boxes under a root, some of them the levels of LOD groups.
        static GameObject Node(string name, Transform parent, bool mesh = true)
        {
            var node = mesh ? GameObject.CreatePrimitive(PrimitiveType.Cube) : new GameObject();
            node.name = name;
            if (parent != null) node.transform.SetParent(parent, false);
            return node;
        }

        static LODGroup Group(GameObject on, params GameObject[] levels)
        {
            var group = on.AddComponent<LODGroup>();
            group.SetLODs(levels.Select((level, i) => new LOD(1f / (i + 2), new Renderer[] { level.GetComponent<MeshRenderer>() })).ToArray());
            return group;
        }

        [Test]
        public void AModelWithNoLodGroup_IsReadThroughOneOfAllItsMeshes_ButItsCollision()
        {
            var root = Node("SM_Crate", null, mesh: false);
            try
            {
                var crate = Node("Crate", root.transform);
                var lid = Node("Lid", crate.transform);
                Node("Crate_COL", root.transform);
                var lods = CollisionMeshTool.ModelLods(root, out string refusal);
                Assert.IsNull(refusal);
                Assert.AreSame(root, lods.gameObject);
                CollectionAssert.AreEquivalent(new Renderer[] { crate.GetComponent<MeshRenderer>(), lid.GetComponent<MeshRenderer>() },
                    lods.GetLODs().Single().renderers);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void AMeshItsLodGroupLeavesOut_IsReadWithTheFirstLevel()
        {
            var root = Node("SM_Truck", null, mesh: false);
            try
            {
                var body0 = Node("Body_LOD0", root.transform);
                var body1 = Node("Body_LOD1", root.transform);
                var antenna = Node("Antenna", root.transform);
                var own = Group(root, body0, body1);
                var lods = CollisionMeshTool.ModelLods(root, out string refusal);
                Assert.IsNull(refusal);
                Assert.AreSame(own, lods);
                var levels = lods.GetLODs();
                CollectionAssert.AreEquivalent(new Renderer[] { body0.GetComponent<MeshRenderer>(), antenna.GetComponent<MeshRenderer>() }, levels[0].renderers);
                CollectionAssert.AreEquivalent(new Renderer[] { body1.GetComponent<MeshRenderer>() }, levels[1].renderers, "the other levels are as they were");
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void WhatWouldGiveAColliderOfAPartOfTheModelOnly_IsRefusedWithTheReason()
        {
            var none = Node("SM_Empty", null, mesh: false);
            var two = Node("SM_Kit", null, mesh: false);
            var apart = Node("SM_Gate", null, mesh: false);
            try
            {
                Node("Empty_COL", none.transform);
                Assert.IsNull(CollisionMeshTool.ModelLods(none, out string noMesh));
                StringAssert.Contains("no mesh", noMesh);

                var a = Node("A", two.transform, mesh: false);
                var b = Node("B", two.transform, mesh: false);
                Group(a, Node("A_LOD0", a.transform));
                Group(b, Node("B_LOD0", b.transform));
                Assert.IsNull(CollisionMeshTool.ModelLods(two, out string several), "the first group alone would leave B with no collider");
                StringAssert.Contains("2 LOD groups", several);

                var leaf = Node("Leaf", apart.transform, mesh: false);
                Group(leaf, Node("Leaf_LOD0", leaf.transform));
                Node("Post", apart.transform);
                Assert.IsNull(CollisionMeshTool.ModelLods(apart, out string outside), "a part is named by its path under the group's node");
                StringAssert.Contains("'Post'", outside);
            }
            finally
            {
                Object.DestroyImmediate(none);
                Object.DestroyImmediate(two);
                Object.DestroyImmediate(apart);
            }
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        readonly List<Object> owned = new List<Object>();
        string folder;

        [SetUp]
        public void SetUp()
        {
            folder = "Assets/__MeshLabPrepareCollision_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in owned) if (o) Object.DestroyImmediate(o);
            owned.Clear();
            AssetDatabase.DeleteAsset(folder);
        }

        Mesh Box(string name)
        {
            CollisionTestShapes.GridBox(new Vector3(2, 1, 1), 4, out var positions, out var indices);
            var mesh = new Mesh { name = name };
            mesh.SetVertices(positions);
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateNormals();
            owned.Add(mesh);
            return mesh;
        }

        // SM_Crate.fbx: one box, with or without a collision node made by hand.
        string ExportCrate(bool withCollision)
        {
            var root = new GameObject("SM_Crate"); owned.Add(root);
            var material = new Material(Shader.Find("Standard")) { name = "M_Crate" }; owned.Add(material);
            var crate = new GameObject("Crate"); crate.transform.SetParent(root.transform, false);
            crate.AddComponent<MeshFilter>().sharedMesh = Box("Crate");
            crate.AddComponent<MeshRenderer>().sharedMaterial = material;
            if (withCollision)
            {
                var col = new GameObject("Crate_COL"); col.transform.SetParent(root.transform, false);
                col.AddComponent<MeshFilter>().sharedMesh = Box("Crate_COL");
                col.AddComponent<MeshRenderer>().sharedMaterial = material;
            }
            string fbxPath = $"{folder}/SM_Crate.fbx";
            FbxExport.Write(fbxPath, root);
            AssetDatabase.ImportAsset(fbxPath, ImportAssetOptions.ForceSynchronousImport);
            return fbxPath;
        }

        // SM_Block.fbx: a mesh on the file's only node, which Unity imports as the model's root.
        string ExportBlock()
        {
            var root = new GameObject("SM_Block"); owned.Add(root);
            var material = new Material(Shader.Find("Standard")) { name = "M_Block" }; owned.Add(material);
            root.AddComponent<MeshFilter>().sharedMesh = Box("SM_Block");
            root.AddComponent<MeshRenderer>().sharedMaterial = material;
            string fbxPath = $"{folder}/SM_Block.fbx";
            FbxExport.Write(fbxPath, root);
            AssetDatabase.ImportAsset(fbxPath, ImportAssetOptions.ForceSynchronousImport);
            return fbxPath;
        }

        [Test]
        public void AMeshOnTheModelsRoot_IsAWarningInThePreview_AndNothingIsMade()
        {
            string fbxPath = ExportBlock();
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath).GetComponent<MeshFilter>(), "the mesh is on the root");
            var making = new Making();
            var steps = new IPrepareStep[] { new CollisionStep(make: making.Make, savedPlan: _ => null) };

            var plan = PrepareRunner.Preview(PrepareTarget.ForAsset(fbxPath), steps);
            Assert.IsFalse(plan.Changes, plan.ToString());
            Assert.AreEqual(PrepareLevel.Warning, plan.Steps[0].Report.Level);
            StringAssert.Contains("none can be made: its mesh is on the model's root", plan.Steps[0].Report.Lines.Single().message);

            Assert.IsFalse(PrepareRunner.Apply(PrepareTarget.ForAsset(fbxPath), steps).Changes);
            CollectionAssert.IsEmpty(making.asked, "the run keeps to what the preview said");

            var none = new CollisionPlan.Model();
            CollisionPlan.Edit(none, "").method = CollisionPlan.Method.None;
            Assert.IsNull(ModelCollision.Refusal(fbxPath, none), "no node is written for a part that gets no collider");
            Assert.IsNull(ModelCollision.Refusal(fbxPath, new CollisionPlan.Model(), rootMeshGetsNode: true), "Preserve Hierarchy gives the mesh a node");
        }

        // A making that writes nothing and answers as told, noting what it was asked.
        sealed class Making
        {
            internal readonly List<(string model, CollisionPlan.Model plan, bool sliced)> asked = new List<(string, CollisionPlan.Model, bool)>();
            internal Func<ModelCollision> answer = () => Written();

            internal IEnumerator<float> Make(string model, CollisionPlan.Model plan, bool sliced, Action<ModelCollision> over)
            {
                asked.Add((model, plan, sliced));
                yield return .3f;
                yield return .6f;
                over(answer());
            }

            internal static ModelCollision Written()
            {
                var made = new ModelCollision { written = true, colliders = 1, triangles = 12 };
                made.parts.Add(new CollisionReport.Node { path = "Crate", built = CollisionReport.Built.Shape, shape = "box", sourceTriangles = 192, resultTriangles = 12 });
                return made;
            }
        }

        [Test]
        public void AModelThatHasCollision_IsLeftAsItIs()
        {
            string fbxPath = ExportCrate(true);
            var making = new Making();
            var steps = new IPrepareStep[] { new CollisionStep(make: making.Make) };

            var plan = PrepareRunner.Preview(PrepareTarget.ForAsset(fbxPath), steps);
            var applied = PrepareRunner.Apply(PrepareTarget.ForAsset(fbxPath), steps);

            Assert.IsFalse(plan.Changes, plan.ToString());
            StringAssert.Contains("has collision ('Crate_COL')", plan.Steps[0].Report.Lines.Single().message);
            Assert.IsFalse(applied.Changes, applied.ToString());
            CollectionAssert.IsEmpty(making.asked, "nothing is made of a model that has collision");
        }

        [Test]
        public void AModelWithNone_IsMadeAsTheRecipesKind_OrByThePlanSavedWithIt()
        {
            string fbxPath = ExportCrate(false);
            var target = PrepareTarget.ForAsset(fbxPath);
            var making = new Making();

            var byKind = new IPrepareStep[] { new CollisionStep("Dynamic Simple", making.Make, savedPlan: _ => new CollisionPlan.Model()) };
            var plan = PrepareRunner.Preview(target, byKind);
            Assert.IsTrue(plan.Changes, plan.ToString());
            StringAssert.Contains("as Dynamic Simple, the recipe's kind of object", plan.Steps[0].Report.Lines.Single().message);
            CollectionAssert.IsEmpty(making.asked, "a preview makes nothing");

            var applied = PrepareRunner.Apply(target, byKind);
            Assert.IsTrue(applied.Applied && applied.Changes, applied.ToString());
            Assert.AreEqual(fbxPath, making.asked.Single().model);
            Assert.IsFalse(making.asked[0].sliced, "one call");
            Assert.AreEqual(CollisionPlan.Target.Dynamic, making.asked[0].plan.target);
            Assert.AreEqual(CollisionPlan.Method.Hull, CollisionPlan.Resolve(making.asked[0].plan, "").method);
            var line = applied.Steps[0].Report.Lines.Single();
            Assert.AreEqual(PrepareLevel.Changed, line.level);
            StringAssert.Contains("1 collider mesh, 12 triangles, written into the FBX", line.message);
            StringAssert.Contains("Crate: box", line.details.Single());

            var saved = new CollisionPlan.Model { maxTriangles = 300 };
            CollisionPlan.Edit(saved, "").method = CollisionPlan.Method.Proxy;
            making.asked.Clear();
            var bySaved = new IPrepareStep[] { new CollisionStep("Dynamic Simple", making.Make, savedPlan: _ => saved) };
            StringAssert.Contains("by the plan saved with the model (1 row,", PrepareRunner.Preview(target, bySaved).Steps[0].Report.Lines.Single().message);
            PrepareRunner.Apply(target, bySaved);
            Assert.AreSame(saved, making.asked.Single().plan, "the saved plan wins over the recipe's kind");
        }

        [Test]
        public void AKindThatIsNone_AMakingThatRefuses_APartNotBuilt_AreWarnings()
        {
            string fbxPath = ExportCrate(false);
            var target = PrepareTarget.ForAsset(fbxPath);
            var making = new Making();

            var unknown = PrepareRunner.Preview(target, new IPrepareStep[] { new CollisionStep("Bridge", making.Make, savedPlan: _ => null) });
            Assert.IsFalse(unknown.Changes, unknown.ToString());
            Assert.AreEqual(PrepareLevel.Warning, unknown.Steps[0].Report.Level);
            StringAssert.Contains("'Bridge' is none of Static Prop", unknown.Steps[0].Report.Lines.Single().message);

            making.answer = () => new ModelCollision { refusal = "the plan makes no collider of this model" };
            var refused = PrepareRunner.Apply(target, new IPrepareStep[] { new CollisionStep(make: making.Make, savedPlan: _ => null) });
            Assert.IsFalse(refused.Changes, refused.ToString());
            StringAssert.Contains("no collision was written: the plan makes no collider of this model", refused.Steps[0].Report.Lines.Single().message);

            making.answer = () =>
            {
                var made = Making.Written();
                made.parts.Add(new CollisionReport.Node { path = "Lid", built = CollisionReport.Built.Failed, error = "Mesh has no faces with area" });
                return made;
            };
            var partly = PrepareRunner.Apply(target, new IPrepareStep[] { new CollisionStep(make: making.Make, savedPlan: _ => null) });
            Assert.IsTrue(partly.Changes, partly.ToString());
            var failed = partly.Steps[0].Report.Lines.Single(l => l.level == PrepareLevel.Warning);
            Assert.AreEqual("'Lid'", failed.subject);
            StringAssert.Contains("not built: Mesh has no faces with area", failed.message);
        }

        [Test]
        public void InTheStepsOfAJob_TheMakingGivesTheEditorItsFrames_AndStoppedItSaysSo()
        {
            string fbxPath = ExportCrate(false);
            var making = new Making();
            var step = new CollisionStep(make: making.Make, savedPlan: _ => null);
            var context = new PrepareContext(PrepareTarget.ForAsset(fbxPath), null, false, "closed");

            var report = new PrepareReport(fbxPath);
            int frames = 0;
            using (var run = step.ApplySteps(context, report))
                while (run.MoveNext()) frames++;
            Assert.AreEqual(2, frames, "each step of the making is a frame of the editor's");
            Assert.IsTrue(making.asked.Single().sliced);
            Assert.AreEqual(PrepareLevel.Changed, report.Level, report.ToString());

            var stopped = new PrepareReport(fbxPath);
            using (var run = step.ApplySteps(context, stopped))
                Assert.IsTrue(run.MoveNext());
            Assert.AreEqual(PrepareLevel.Warning, stopped.Level, stopped.ToString());
            StringAssert.Contains("stopped before its end", stopped.Lines.Single().message);
        }

        [Test]
        public void OneCallInTheEditorItself_MakesNothingAndSaysWhereTo()
        {
            Assume.That(Application.isBatchMode, Is.False, "in batch mode one call makes the collision: nothing draws there");
            string fbxPath = ExportCrate(false);

            var result = PrepareRunner.Apply(PrepareTarget.ForAsset(fbxPath), new IPrepareStep[] { new CollisionStep() });

            var line = result.Steps[0].Report.Lines.Single();
            Assert.AreEqual(PrepareLevel.Warning, line.level, result.ToString());
            StringAssert.Contains("Apply from the Prepare tab", line.message);
            Assert.IsFalse(ModelCollision.Has(fbxPath, out _), "the model is as it was");
        }

        [Test]
        public void TheMaking_WritesTheCollisionIntoTheFbx_AndTheCollidersStepTakesIt()
        {
            string fbxPath = ExportCrate(false);
            Assert.IsFalse(ModelCollision.Has(fbxPath, out _));
            var plan = CollisionPresets.PlanFor(null, "Dynamic Simple", out _);

            ModelCollision made = null;
            using (var steps = CollisionMeshTool.MakeForModel(fbxPath, plan, false, result => made = result))
                while (steps.MoveNext()) { }

            Assert.IsNotNull(made);
            Assert.IsNull(made.refusal, made.refusal);
            Assert.IsTrue(made.written);
            Assert.AreEqual(1, made.colliders, "one box, one convex shape");
            Assert.IsTrue(ModelCollision.Has(fbxPath, out string node), "the reimported model holds the collision node");
            Assert.IsTrue(MeshNaming.IsCollision(node), node);
            Assert.AreEqual(1, EditorSceneCount(), "the preview scene the model was made in is closed");

            // The step now leaves the model alone, and the chain after it makes the collider.
            var chain = new IPrepareStep[] { new CollisionStep("Dynamic Simple", CollisionMeshTool.MakeForModel), new ColliderStep(), new PrefabStep() };
            var applied = PrepareRunner.Apply(PrepareTarget.ForAsset(fbxPath), chain);
            Assert.IsTrue(applied.Applied, applied.ToString());
            Assert.AreEqual(PrepareLevel.Unchanged, applied.Steps[0].Report.Level, applied.ToString());
            var variant = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabStep.VariantPath(fbxPath));
            Assert.IsNotNull(variant, "the variant next to the model");
            Assert.IsNotEmpty(variant.GetComponentsInChildren<Collider>(true), "a collider made of the collision the step before wrote");
        }

        [Test]
        public void TheWholeStep_OnAModelWithNoCollision_MakesItAndTheCollider()
        {
            string fbxPath = ExportCrate(false);
            var chain = new IPrepareStep[] { new CollisionStep("Dynamic Simple", CollisionMeshTool.MakeForModel), new ColliderStep(), new PrefabStep() };

            var applied = PrepareRunner.Apply(PrepareTarget.ForAsset(fbxPath), chain);

            Assert.IsTrue(applied.Applied && applied.Changes, applied.ToString());
            Assert.AreEqual(PrepareLevel.Changed, applied.Steps[0].Report.Level, applied.ToString());
            Assert.IsTrue(ModelCollision.Has(fbxPath, out _));
            var variant = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabStep.VariantPath(fbxPath));
            Assert.IsNotEmpty(variant.GetComponentsInChildren<Collider>(true), applied.ToString());
            Assert.IsFalse(PrepareRunner.Preview(PrepareTarget.ForAsset(fbxPath), chain).Changes, "a second run changes nothing");
        }

        static int EditorSceneCount() => UnityEngine.SceneManagement.SceneManager.sceneCount;
#endif
    }
}
