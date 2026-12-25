// PrepareFixTests.cs — the Fix prepare step: which lightmap UVs count as outside [0,1], which
// faces it removes from a collision mesh (the ones Validate and Cleanup call degenerate), why a
// target is skipped, and the runner's order on a scene object: a step that changes the model's
// file applies first, the check that waited checks again, and an error then stops the rest; in the
// steps of a job (ApplySteps) the same, a step with its change in steps giving the editor its frames.
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public class PrepareFixTests
    {
        readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var o in owned) if (o) Object.DestroyImmediate(o);
            owned.Clear();
            if (folder != null) AssetDatabase.DeleteAsset(folder);
            folder = null;
        }

        string folder;

        // A prefab asset with nothing in it but its root.
        PrepareTarget Prefab(string name)
        {
            folder = "Assets/__MeshLabPrepareTests_" + System.Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            string path = $"{folder}/{name}.prefab";
            PrefabUtility.SaveAsPrefabAsset(Root(name), path);
            return PrepareTarget.ForAsset(path);
        }

        GameObject Root(string name)
        {
            var root = new GameObject(name);
            owned.Add(root);
            return root;
        }

        // Stands for a model with an error a fix cures (or does not).
        sealed class Model { internal bool broken = true; internal bool curable = true; internal readonly List<string> applied = new List<string>(); }

        sealed class FileFix : IImporterStep
        {
            readonly Model model;
            internal FileFix(Model model) { this.model = model; }
            public string Name => FixStep.StepName;
            public string Purpose => "";
            public string SkipReason(PrepareContext context) => null;
            public void Plan(PrepareContext context, PrepareReport report)
            {
                if (model.broken) report.Add(PrepareLevel.Changed, "'Seat'", ModelRequirements.LightmapUvCheck, "clamped");
            }
            public void Apply(PrepareContext context, PrepareReport report)
            {
                if (!model.broken) return;
                model.applied.Add(Name);
                if (model.curable) model.broken = false;
                report.Add(PrepareLevel.Changed, "'Seat'", ModelRequirements.LightmapUvCheck, "clamped");
            }
        }

        // The same fix with its change in three steps, the model fixed in the last.
        sealed class SlicedFix : ISlicedImporterStep
        {
            readonly Model model;
            internal bool calledAtOnce;
            internal SlicedFix(Model model) { this.model = model; }
            public string Name => FixStep.StepName;
            public string Purpose => "";
            public string SkipReason(PrepareContext context) => null;
            public void Plan(PrepareContext context, PrepareReport report) => report.Add(PrepareLevel.Changed, "'Seat'", ModelRequirements.LightmapUvCheck, "clamped");
            public void Apply(PrepareContext context, PrepareReport report)
            {
                calledAtOnce = true;
                using var steps = ApplySteps(context, report);
                while (steps.MoveNext()) { }
            }
            public IEnumerator<float> ApplySteps(PrepareContext context, PrepareReport report)
            {
                bool over = false;
                try
                {
                    yield return .3f;
                    yield return .6f;
                    model.applied.Add(Name);
                    model.broken = false;
                    report.Add(PrepareLevel.Changed, "'Seat'", ModelRequirements.LightmapUvCheck, "clamped");
                    over = true;
                }
                finally
                {
                    if (!over) report.Add(PrepareLevel.Warning, "'Seat'", "Fix", "stopped before its end");
                }
            }
        }

        sealed class Check : ICheckStep
        {
            readonly Model model;
            readonly string check, subject;
            internal Check(Model model, string check = ModelRequirements.LightmapUvCheck, string subject = "'Bench/Seat'")
            {
                this.model = model; this.check = check; this.subject = subject;
            }
            public string Name => ValidateStep.StepName;
            public string Purpose => "";
            public string SkipReason(PrepareContext context) => null;
            public void Plan(PrepareContext context, PrepareReport report) => Apply(context, report);
            public void Apply(PrepareContext context, PrepareReport report)
            {
                if (model.broken) report.Add(PrepareLevel.Error, subject, check, "outside");
            }
        }

        sealed class Change : IPrepareStep
        {
            readonly Model model;
            internal Change(Model model) { this.model = model; }
            public string Name => ColliderStep.StepName;
            public string Purpose => "";
            public string SkipReason(PrepareContext context) => null;
            public void Plan(PrepareContext context, PrepareReport report) => report.Add(PrepareLevel.Changed, "'Seat'", "Collider", "added");
            public void Apply(PrepareContext context, PrepareReport report)
            {
                model.applied.Add(Name);
                context.AddComponent<BoxCollider>(context.Root);
                report.Add(PrepareLevel.Changed, "'Seat'", "Collider", "added");
            }
        }

        [Test]
        public void Outside_CountsTheLightmapUvsPastRoundingAndTheFarthest()
        {
            var (outside, overshoot) = FixStep.Outside(new[]
            {
                new Vector2(-.008f, .5f), new Vector2(.5f, 1.00005f), new Vector2(1f, 0f), new Vector2(.2f, 1.003f),
            });
            Assert.AreEqual(2, outside, "rounding past the edge is not outside");
            Assert.AreEqual(.008f, overshoot, 1e-6f);
            Assert.AreEqual((0, 0f), FixStep.Outside(new[] { Vector2.zero, Vector2.one }));
        }

        // Two faces of a quad and a third whose corners lie on one line, metres long: no area
        // for its size, though not small.
        Mesh QuadWithAFlatFace()
        {
            var mesh = new Mesh
            {
                vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1), Vector3.up, new Vector3(2.5f, 0), new Vector3(6.5f, 0) },
                triangles = new[] { 0, 1, 2, 1, 4, 5, 0, 2, 3 },
            };
            owned.Add(mesh);
            return mesh;
        }

        [Test]
        public void Cleanup_KeepsAQuadSubmeshQuadsWhenItRemovesItsDegenerateFaces()
        {
            // Three quads: a square; one whose first three corners lie on a line (flat on its
            // first half, a triangle in shape); one with every corner on a line.
            var mesh = new Mesh
            {
                vertices = new[]
                {
                    Vector3.zero, Vector3.right, new Vector3(1, 1), Vector3.up,
                    new Vector3(2, 0), new Vector3(3, 0), new Vector3(4, 0), new Vector3(3, 1),
                    new Vector3(5, 0), new Vector3(6, 0), new Vector3(7, 0), new Vector3(8, 0),
                },
            };
            owned.Add(mesh);
            mesh.SetIndices(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 }, MeshTopology.Quads, 0);
            Assert.AreEqual(3, MeshHygieneUtility.CountDegenerateTriangles(mesh), "one half of the second quad, both of the third");

            Assert.AreEqual(3, MeshHygieneUtility.RemoveDegenerateFaces(mesh, out int stuck));

            Assert.AreEqual(0, stuck);
            Assert.AreEqual(MeshTopology.Quads, mesh.GetTopology(0));
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 5, 6, 7, 4 }, mesh.GetIndices(0), "the second quad split along its other diagonal, the third gone");
            Assert.AreEqual(0, MeshHygieneUtility.CountDegenerateTriangles(mesh));
            Assert.AreEqual(0, MeshValidation.DegenerateFaces(mesh.vertices, MeshValidation.Triangles(mesh)).faces);
        }

        [Test]
        public void Cleanup_CountsAndRemovesTheFacesValidateCallsDegenerate()
        {
            var mesh = QuadWithAFlatFace();

            Assert.AreEqual(1, MeshHygieneUtility.CountDegenerateTriangles(mesh), "a long face on one line has no area for its size");
            Assert.AreEqual(1, MeshHygieneUtility.RemoveDegenerateTriangles(mesh));

            CollectionAssert.AreEqual(new[] { 0, 1, 2, 0, 2, 3 }, mesh.triangles);
            Assert.AreEqual(0, MeshHygieneUtility.CountDegenerateTriangles(mesh));
            Assert.AreEqual(0, MeshValidation.DegenerateFaces(mesh.vertices, mesh.triangles).faces);
        }

        [Test]
        public void Help_ExplainsEveryMeshFindingAndItsGeometryIsDrawn()
        {
            foreach (string check in new[] { ModelRequirements.LightmapUvCheck, "Degenerate faces", "Tiny faces", "Short edges", "Flipped normals", "Non-manifold edges" })
            {
                Assert.IsTrue(PrepareHelp.TryGet(check, out var hint), check);
                Assert.IsNotEmpty(hint.Why, check);
                Assert.IsTrue(FindingGeometry.Draws(check), check);
            }
            Assert.IsTrue(PrepareHelp.TryGet("Units", out _));
            Assert.IsFalse(FindingGeometry.Draws("Units"), "nothing to look at: the file's units");
            Assert.IsFalse(PrepareHelp.TryGet("Collider", out _), "a step's own lines need no help");
            Assert.AreEqual("Seat_LOD0", PrepareHelp.SubjectPath("'Seat_LOD0' (mesh 'Seat')"));
            Assert.IsNull(PrepareHelp.SubjectPath("Assets/Bench.fbx"));
        }

        [TestCase("Bench/Seat", null)]
        [TestCase("Bench/Seat", "Quad")]
        [TestCase("Anna's Bench/Bob's Seat", null)]
        [TestCase("Anna's Bench/Bob's Seat", "Bob's Quad'")]
        [TestCase("Bench'", "Seat")]
        [TestCase("", "Seat")]
        public void ASubject_IsReadAsItWasWritten_WhateverApostrophesTheNamesHold(string path, string mesh)
        {
            string subject = PrepareHelp.Subject(path, mesh);

            Assert.AreEqual(path, PrepareHelp.SubjectPath(subject), subject);
            Assert.AreEqual(mesh, PrepareHelp.SubjectMeshName(subject), subject);
        }

        [Test]
        public void ASubjectThatNamesNoNode_NamesNoMesh()
        {
            foreach (string subject in new[] { null, "", "Assets/Bench.fbx", "LODs", "' (mesh ')" })
                Assert.IsNull(PrepareHelp.SubjectMeshName(subject), subject);
        }

        [Test]
        public void FindingGeometry_GivesTheFacesAndVerticesAFindingIsAbout()
        {
            // A quad towards +z: its second face's normals flipped, its first vertex's lightmap UV outside.
            var mesh = new Mesh
            {
                vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1), Vector3.up, new Vector3(5, 5) },
                triangles = new[] { 0, 1, 2, 0, 2, 3 },
                normals = new[] { Vector3.forward, Vector3.forward, Vector3.forward, Vector3.forward, Vector3.forward },
                uv2 = new[] { new Vector2(-.05f, 0), Vector2.right, Vector2.one, Vector2.up, Vector2.zero },
            };
            owned.Add(mesh);

            Assert.IsTrue(FindingGeometry.Build("Flipped normals", mesh, null).IsEmpty, "no face is flipped");
            CollectionAssert.AreEqual(new[] { 4 }, FindingGeometry.Build("Unused vertices", mesh, null).points);
            var outside = FindingGeometry.Build(ModelRequirements.LightmapUvCheck, mesh, null);
            CollectionAssert.AreEqual(new[] { 0 }, outside.points, "the vertex outside [0,1]");
            Assert.AreEqual(6, outside.triangles.Count, "both faces are on it");

            mesh.normals = new[] { Vector3.back, Vector3.forward, Vector3.back, Vector3.back, Vector3.forward };
            CollectionAssert.AreEqual(new[] { 0, 2, 3 }, FindingGeometry.Build("Flipped normals", mesh, null).triangles, "the face all of whose normals point back");
            Assert.IsNull(FindingGeometry.Build("Units", mesh, null));
        }

        [Test]
        public void Preview_WhoseErrorsAFixCuresIsNotLoggedAsAnError()
        {
            var model = new Model();
            var target = PrepareTarget.ForSceneObject(Root("Bench"));

            var cured = PrepareRunner.Preview(target, new IPrepareStep[] { new Check(model), new FileFix(model) });
            var left = PrepareRunner.Preview(target, new IPrepareStep[] { new Check(model) });

            Assert.AreEqual(PrepareLevel.Error, cured.Level, "the finding is still an error");
            Assert.AreEqual(PrepareLevel.Warning, cured.LogLevel, "but it waits for the fix");
            Assert.AreEqual(PrepareLevel.Error, left.LogLevel, "no fix: an error");
            var other = PrepareRunner.Preview(target, new IPrepareStep[] { new Check(model, "Degenerate faces"), new FileFix(model) });
            Assert.AreEqual(PrepareLevel.Error, other.LogLevel, "the fix is for another check: Apply would stop on this error");
            var named = PrepareRunner.Preview(target, new IPrepareStep[] { new Check(model, subject: "'Bench/Other' (mesh 'Seat')"), new FileFix(model) });
            Assert.AreEqual(PrepareLevel.Warning, named.LogLevel, "the mesh the fix names, on a node of another name");
            var back = PrepareRunner.Preview(target, new IPrepareStep[] { new Check(model, subject: "'Other/Seat' (mesh 'Back')"), new FileFix(model) });
            Assert.AreEqual(PrepareLevel.Error, back.LogLevel, "another mesh on a node named as the fixed one");
        }

        [Test]
        public void Fix_IsSkippedOnWhatIsNotMadeFromAModel()
        {
            var result = PrepareRunner.Preview(PrepareTarget.ForSceneObject(Root("Bench")), new IPrepareStep[] { new FixStep() });
            StringAssert.Contains("not made from a model", result.Steps.Single().Skipped);
        }

        [Test]
        public void SceneObject_AFixAppliesFirstAndTheCheckThatWaitedLetsTheRestRun()
        {
            var model = new Model();
            var target = PrepareTarget.ForSceneObject(Root("Bench"));
            var steps = new IPrepareStep[] { new Check(model), new FileFix(model), new Change(model) };

            var plan = PrepareRunner.Preview(target, steps);
            Assert.IsFalse(plan.BlocksApply, "the error waits for the fix: " + plan);
            StringAssert.Contains("checked again once Fix has reimported the model", plan.Steps[0].Deferred);
            CollectionAssert.IsEmpty(model.applied, "a preview changes nothing");

            var result = PrepareRunner.Apply(target, steps);
            Assert.IsTrue(result.Applied, result.ToString());
            CollectionAssert.AreEqual(new[] { FixStep.StepName, ColliderStep.StepName }, model.applied);
            Assert.AreEqual(PrepareLevel.Unchanged, result.Steps[0].Report.Level, "checked again on the fixed model: " + result);
            CollectionAssert.AreEqual(steps.Select(s => s.Name), result.Steps.Select(s => s.Step.Name), "in the chain's order");
        }

        [Test]
        public void SceneObject_AnErrorTheFixDoesNotCureStopsTheRest()
        {
            var model = new Model { curable = false };
            var target = PrepareTarget.ForSceneObject(Root("Bench"));
            var steps = new IPrepareStep[] { new Check(model), new FileFix(model), new Change(model) };

            var result = PrepareRunner.Apply(target, steps);

            Assert.IsFalse(result.Applied, result.ToString());
            StringAssert.Contains("the model's FBX was changed, the object was not", result.Refused);
            StringAssert.StartsWith("partly applied", result.State());
            CollectionAssert.AreEqual(new[] { FixStep.StepName }, model.applied, "the Colliders step was stopped");
            StringAssert.StartsWith("not applied", result.Steps[2].Skipped);
        }

        // A prefab's run gives the same answers as a scene object's, and its file is written only when the steps were made.
        [Test]
        public void PrefabAsset_AnErrorTheFixDoesNotCureStopsTheRest_AndTheOneItCuresLetsThemBeSaved()
        {
            var model = new Model { curable = false };
            var target = Prefab("Bench");
            bool Collides() => AssetDatabase.LoadAssetAtPath<GameObject>(target.AssetPath).GetComponent<BoxCollider>() != null;

            var refused = PrepareRunner.Apply(target, new IPrepareStep[] { new Check(model), new FileFix(model), new Change(model) });

            Assert.IsFalse(refused.Applied, refused.ToString());
            StringAssert.Contains("the model's FBX was changed, the prefab was not", refused.Refused);
            StringAssert.Contains($"{ValidateStep.StepName} still has errors ({ModelRequirements.LightmapUvCheck})", refused.Refused);
            CollectionAssert.AreEqual(new[] { FixStep.StepName }, model.applied, "the Colliders step was stopped");
            Assert.AreEqual(PrepareLevel.Error, refused.Steps[0].Report.Level, "what the check found again: " + refused);
            StringAssert.StartsWith("not applied", refused.Steps[2].Skipped);
            Assert.IsFalse(Collides(), "the prefab's file stays as it was");

            var cured = new Model();
            var applied = PrepareRunner.Apply(target, new IPrepareStep[] { new Check(cured), new FileFix(cured), new Change(cured) });

            Assert.IsTrue(applied.Applied, applied.ToString());
            Assert.AreEqual(PrepareLevel.Unchanged, applied.Steps[0].Report.Level, "checked again on the fixed model: " + applied);
            Assert.IsTrue(Collides(), "the steps' changes are saved");
        }

        [Test]
        public void InSteps_AStepWithItsChangeInStepsMakesItSo_AndTheResultIsTheOneCallsOwn()
        {
            var model = new Model();
            var fix = new SlicedFix(model);
            var steps = new IPrepareStep[] { new Check(model), fix, new Change(model) };
            var target = PrepareTarget.ForSceneObject(Root("Bench"));
            PrepareResult result = null;
            int frames = 0;
            float last = 0f;

            using (var run = PrepareRunner.ApplySteps(target, new PrepareChain(null, "given", steps), r => result = r))
                while (run.MoveNext())
                {
                    Assert.GreaterOrEqual(run.Current, last, "the progress only goes on");
                    Assert.LessOrEqual(run.Current, 1f);
                    last = run.Current;
                    frames++;
                }

            Assert.GreaterOrEqual(frames, 2, "the fix gave the editor its frames");
            Assert.IsFalse(fix.calledAtOnce, "in steps, not in one call");
            Assert.IsNotNull(result);
            Assert.IsTrue(result.Applied, result.ToString());
            Assert.AreEqual("given", result.Recipe);
            CollectionAssert.AreEqual(new[] { FixStep.StepName, ColliderStep.StepName }, model.applied);
            CollectionAssert.AreEqual(steps.Select(s => s.Name), result.Steps.Select(s => s.Step.Name), "in the chain's order");

            // One call makes the same of it, through the step's Apply.
            var again = new Model();
            var atOnce = new SlicedFix(again);
            var called = PrepareRunner.Apply(PrepareTarget.ForSceneObject(Root("Bench")),
                new PrepareChain(null, "given", new IPrepareStep[] { new Check(again), atOnce, new Change(again) }));
            Assert.IsTrue(atOnce.calledAtOnce);
            Assert.AreEqual(result.ToString(), called.ToString());
        }

        [Test]
        public void InSteps_StoppedOnTheWay_TheRunIsReportedAsFarAsItCame()
        {
            var model = new Model();
            var steps = new IPrepareStep[] { new Check(model), new SlicedFix(model), new Change(model) };
            PrepareResult result = null;

            using (var run = PrepareRunner.ApplySteps(PrepareTarget.ForSceneObject(Root("Bench")), new PrepareChain(null, "given", steps), r => result = r))
            {
                Assert.IsTrue(run.MoveNext(), "the fix is under way");
                Assert.IsNull(result, "no result before the end");
            }

            Assert.IsNotNull(result, "a run stopped on the way still says how far it came");
            Assert.IsFalse(result.Applied, result.ToString());
            StringAssert.Contains("stopped before its end", result.Refused);
            CollectionAssert.IsEmpty(model.applied, "the fix did not reach its change, the step after it never ran");
            Assert.AreEqual(PrepareLevel.Warning, result.Steps[1].Report.Level, "the step stopped on the way gives its own report: " + result);
            StringAssert.StartsWith("not applied", result.Steps[2].Skipped);
        }

        [Test]
        public void SceneObject_AnErrorNoFixCuresStillBlocksApply()
        {
            var model = new Model();
            var target = PrepareTarget.ForSceneObject(Root("Bench"));

            var result = PrepareRunner.Apply(target, new IPrepareStep[] { new Check(model), new Change(model) });

            Assert.IsFalse(result.Applied, result.ToString());
            StringAssert.Contains(ValidateStep.StepName, result.Refused);
            CollectionAssert.IsEmpty(model.applied);
        }
    }
}
