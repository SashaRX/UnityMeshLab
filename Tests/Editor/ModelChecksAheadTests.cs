// ModelChecksAheadTests.cs — a model's meshes checked on a worker before Validate asks for them: what a run of a
// job reports is word for word what one call reports, a mesh or a requirement changed in between is checked again,
// a model a step has changed is checked as it is then, and nothing is left when the target's turn is over.
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public class ModelChecksAheadTests
    {
        readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void Cleanup()
        {
            ModelChecksAhead.Forget();
            foreach (var o in owned) if (o) Object.DestroyImmediate(o);
            owned.Clear();
        }

        // A quad with a corner of its lightmap UV as far outside [0,1] as told.
        Mesh Quad(string name, float outside)
        {
            var mesh = new Mesh
            {
                name = name,
                vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1), Vector3.up },
                triangles = new[] { 0, 1, 2, 0, 2, 3 },
                uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up },
                uv2 = new[] { Vector2.zero, new Vector2(1f + outside, 0f), Vector2.one, Vector2.up },
                normals = Enumerable.Repeat(Vector3.forward, 4).ToArray(),
                tangents = Enumerable.Repeat(new Vector4(1, 0, 0, 1), 4).ToArray(),
            };
            owned.Add(mesh);
            return mesh;
        }

        GameObject Model(string name, params Mesh[] meshes)
        {
            var root = new GameObject(name);
            owned.Add(root);
            foreach (var mesh in meshes)
            {
                var node = new GameObject(mesh.name);
                node.transform.SetParent(root.transform, false);
                node.AddComponent<MeshFilter>().sharedMesh = mesh;
                node.AddComponent<MeshRenderer>();
            }
            return root;
        }

        static void CheckAhead(GameObject root, ModelRequirements requirements)
        {
            using var steps = ModelChecksAhead.Steps(PrepareTarget.ForSceneObject(root), requirements, .5f);
            while (steps.MoveNext()) Assert.AreEqual(.5f, steps.Current, "the progress stands while the meshes are checked");
        }

        static string Report(GameObject root, ModelRequirements requirements)
        {
            var report = new PrepareReport(root.name);
            ModelValidation.Validate(root, requirements, report);
            return report.ToString();
        }

        [Test]
        public void WhatIsFoundAhead_IsWhatTheCheckFindsItself_WordForWord()
        {
            // A fault of every kind the arrays are read for, on a render mesh, on another and on a collision mesh.
            var faulty = Quad("Seat", .05f);
            faulty.vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1), Vector3.up, new Vector3(2e-5f, 0), new Vector3(0, 2e-5f), new Vector3(5, 5) };
            faulty.triangles = new[] { 0, 1, 2, 0, 2, 3, 0, 4, 5, 1, 1, 2, 0, 2, 1, 2, 0, 1 };
            faulty.uv = Enumerable.Range(0, 7).Select(i => new Vector2(i == 6 ? float.NaN : 0f, i / 7f)).ToArray();
            faulty.uv2 = Enumerable.Range(0, 7).Select(i => new Vector2(i / 4f, .5f)).ToArray();
            faulty.normals = Enumerable.Repeat(Vector3.back, 7).ToArray();
            var bare = Quad("Back", 0f);
            bare.tangents = null;
            bare.uv2 = null;
            var collision = Quad("Seat_COL", .5f);
            collision.triangles = new[] { 0, 1, 1, 0, 1, 2 };
            var root = Model("Bench", faulty, bare, collision);
            var requirements = ModelRequirements.Default;
            requirements.maxVertices = 6;

            string inline = Report(root, requirements);
            foreach (string check in new[] { ModelRequirements.FiniteValuesCheck, ModelRequirements.DegenerateFacesCheck, ModelRequirements.VertexLimitCheck,
                         ModelRequirements.UnusedVerticesCheck, ModelRequirements.NonManifoldEdgesCheck, ModelRequirements.TinyFacesCheck,
                         ModelRequirements.ShortEdgesCheck, ModelRequirements.FlippedNormalsCheck, ModelRequirements.ChannelsCheck,
                         ModelRequirements.LightmapUvCheck, ModelRequirements.NoLightmapUvCheck })
                StringAssert.Contains(check, inline);

            CheckAhead(root, requirements);
            Assert.IsTrue(ModelChecksAhead.Take(faulty, "'Seat'", false, requirements, new PrepareReport("Bench")), "found ahead");
            Assert.IsTrue(ModelChecksAhead.Take(collision, "'Seat_COL'", true, requirements, new PrepareReport("Bench")), "found ahead");
            Assert.AreEqual(inline, Report(root, requirements));
        }

        [Test]
        public void AMeshOrARequirementChangedSince_IsCheckedAsItIsNow()
        {
            var mesh = Quad("Seat", .05f);
            var root = Model("Bench", mesh);
            var requirements = ModelRequirements.Default;
            CheckAhead(root, requirements);
            StringAssert.Contains(ModelRequirements.LightmapUvCheck, Report(root, requirements));

            requirements.lightmapInsideUnit = RequirementLevel.Off;
            Assert.IsFalse(ModelChecksAhead.Take(mesh, "'Seat'", false, requirements, new PrepareReport("Bench")), "other requirements");
            StringAssert.DoesNotContain(ModelRequirements.LightmapUvCheck, Report(root, requirements));

            CheckAhead(root, requirements);
            Assert.IsFalse(ModelChecksAhead.Take(mesh, "'Seat_COL'", true, requirements, new PrepareReport("Bench")), "checked as a render mesh");
            Assert.IsTrue(ModelChecksAhead.Take(mesh, "'Seat'", false, requirements, new PrepareReport("Bench")));
            mesh.Clear();
            Assert.IsFalse(ModelChecksAhead.Take(mesh, "'Seat'", false, requirements, new PrepareReport("Bench")), "another geometry");

            CheckAhead(root, requirements);
            ModelChecksAhead.Forget();
            Assert.IsFalse(ModelChecksAhead.Take(mesh, "'Seat'", false, requirements, new PrepareReport("Bench")), "nothing is left");
        }

        // What Fix has to mend is counted with the checks, and also on a mesh Validate does not look at; it is what the
        // step counts itself, and none is found exactly where its working copy would come out as it went in.
        [Test]
        public void WhatFixHasToMend_IsCountedAhead_AsTheStepCountsItItself()
        {
            var outside = Quad("Seat", .01f);
            var inside = Quad("Back", 0f);
            var unused = Quad("Leg", .5f);
            var flat = Quad("Seat_COL", .5f);
            flat.triangles = new[] { 0, 1, 1, 0, 1, 2 };
            var whole = Quad("Back_COL", .5f);
            var requirements = ModelRequirements.Default;
            requirements.lightmapInsideUnit = RequirementLevel.Off;
            var root = Model("Bench", outside, inside, flat, whole);
            var toFix = new[] { (outside, false), (inside, false), (unused, false), (flat, true), (whole, true) };

            using (var steps = ModelChecksAhead.Steps(PrepareTarget.ForSceneObject(root), requirements, .5f, toFix))
                while (steps.MoveNext()) { /* each step does its work */ }

            foreach (var (mesh, collision) in toFix)
            {
                var ahead = ModelChecksAhead.Faults(mesh, collision);
                Assert.AreEqual(FixStep.FaultsOf(mesh, collision), ahead, mesh.name);
                if (!collision) continue;
                var copy = Object.Instantiate(mesh);
                owned.Add(copy);
                Assert.AreEqual(ahead.Value.None, MeshHygieneUtility.RemoveDegenerateFaces(copy, out int stuck) + stuck == 0, mesh.name);
            }
            Assert.AreEqual(1, ModelChecksAhead.Faults(outside, false).Value.outside, "counted though Validate's check of it is off");
            Assert.IsTrue(ModelChecksAhead.Faults(inside, false).Value.None);
            Assert.IsFalse(ModelChecksAhead.Faults(unused, false).Value.None, "no node of the target uses it, the file has it");
            Assert.AreEqual(1, ModelChecksAhead.Faults(flat, true).Value.flatFaces);
            Assert.IsTrue(ModelChecksAhead.Faults(whole, true).Value.None, "a collision mesh's UV is nobody's");
            Assert.IsFalse(ModelChecksAhead.Take(unused, "'Leg'", false, requirements, new PrepareReport("Bench")), "Validate was not asked about it");

            outside.Clear();
            Assert.IsNull(ModelChecksAhead.Faults(outside, false), "another geometry: the step counts itself");
            CheckAhead(root, requirements);
            Assert.IsNull(ModelChecksAhead.Faults(inside, false), "nothing was asked for Fix");
        }

        [Test]
        public void WithValidateOff_OnlyWhatFixLooksAtIsRead()
        {
            var seat = Quad("Seat", .01f);
            var target = PrepareTarget.ForSceneObject(Model("Bench", seat, Quad("Back", 0f)));

            using (var steps = ModelChecksAhead.Steps(target, null, .5f, new[] { (seat, false) }))
                while (steps.MoveNext()) { /* each step does its work */ }

            Assert.AreEqual(1, ModelChecksAhead.Faults(seat, false).Value.outside);
            Assert.IsFalse(ModelChecksAhead.Take(seat, "'Seat'", false, ModelRequirements.Default, new PrepareReport("Bench")));
        }

        // Stands for Fix: the mesh's lightmap UV brought inside [0,1].
        sealed class Clamp : IImporterStep
        {
            readonly Mesh mesh;
            internal Clamp(Mesh mesh) { this.mesh = mesh; }
            public string Name => FixStep.StepName;
            public string Purpose => "";
            public string SkipReason(PrepareContext context) => null;
            public void Plan(PrepareContext context, PrepareReport report)
                => report.Add(PrepareLevel.Changed, "'Seat'", ModelRequirements.LightmapUvCheck, "clamped");
            public void Apply(PrepareContext context, PrepareReport report)
            {
                mesh.uv2 = mesh.uv2.Select(uv => Vector2.Min(uv, Vector2.one)).ToArray();
                Plan(context, report);
            }
        }

        [Test]
        public void InAJobsRun_TheModelAStepChanged_IsCheckedAsItIsThen()
        {
            var mesh = Quad("Seat", .05f);
            var target = PrepareTarget.ForSceneObject(Model("Bench", mesh));
            var validate = new ValidateStep();
            var chain = new PrepareChain(null, "given", new IPrepareStep[] { validate, new Clamp(mesh) });
            var results = new List<PrepareResult>();

            foreach (bool apply in new[] { false, true })
                using (var run = PrepareJob.Targets(new[] { (target, chain) }, apply, results.Add))
                    while (run.MoveNext()) { /* each step does its work */ }

            StringAssert.Contains(ModelRequirements.LightmapUvCheck, results[0].Steps[0].Report.ToString(), "what the preview found");
            Assert.IsTrue(results[1].Applied, results[1].ToString());
            Assert.AreEqual(0, results[1].Steps[0].Report.Count(PrepareLevel.Error), "checked again on the changed mesh: " + results[1]);
            Assert.IsFalse(ModelChecksAhead.Take(mesh, "'Seat'", false, validate.Requirements, new PrepareReport("Bench")), "nothing is left after the turn");
        }
    }
}
