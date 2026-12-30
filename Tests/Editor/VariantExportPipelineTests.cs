// VariantExportPipelineTests.cs — Bake & Export Variants paints copies of the meshes,
// marked as a written colour channel, and never the scene or asset meshes.
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public class VariantExportPipelineTests
    {
        readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void DestroyOwned()
        {
            foreach (var o in owned) if (o != null) Object.DestroyImmediate(o);
            owned.Clear();
        }

        Mesh Quad(string name, Color color)
        {
            var mesh = new Mesh { name = name };
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, new Vector3(1, 1, 0) };
            mesh.triangles = new[] { 0, 2, 1, 1, 2, 3 };
            mesh.colors32 = Enumerable.Repeat((Color32)color, 4).ToArray();
            owned.Add(mesh);
            return mesh;
        }

        MeshEntry Entry(string node, Mesh mesh)
        {
            var go = new GameObject(node);
            owned.Add(go);
            var filter = go.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            return new MeshEntry { renderer = go.AddComponent<MeshRenderer>(), meshFilter = filter, originalMesh = mesh, fbxMesh = mesh };
        }

        [Test]
        public void PaintedCopies_PaintCopiesMarkedAsWrittenColours()
        {
            var body = Quad("Body", Color.blue);
            var entry = Entry("Body", body);
            // A mesh made in memory is dirty from the start: only a new change counts.
            int dirtyCount = EditorUtility.GetDirtyCount(body);
            var meshes = new List<Mesh>();

            var copies = VariantExportPipeline.PaintedCopies(new[] { entry }, Color.red, meshes);
            owned.AddRange(meshes);

            var copy = copies.Single();
            Assert.AreSame(meshes.Single(), copy.originalMesh, "The painted mesh is the caller's to destroy.");
            Assert.AreNotSame(body, copy.originalMesh, "The entry's own mesh is never painted.");
            Assert.AreSame(body, copy.fbxMesh, "The copy still names the file's mesh.");
            Assert.AreEqual("Body", copy.originalMesh.name, "The save finds the file's mesh by name.");
            Assert.AreEqual(HideFlags.HideAndDontSave, copy.originalMesh.hideFlags);
            Assert.IsTrue((copy.writtenChannels & FbxExportIntent.VertexColors) != 0,
                "Without the mark a Read/Write-disabled import counts as unedited and nothing is written.");
            CollectionAssert.AreEqual(Enumerable.Repeat((Color32)Color.red, 4).ToArray(), copy.originalMesh.colors32);
            CollectionAssert.AreEqual(Enumerable.Repeat((Color32)Color.blue, 4).ToArray(), body.colors32, "The scene mesh keeps its colours.");
            Assert.AreEqual(dirtyCount, EditorUtility.GetDirtyCount(body), "The scene mesh is not changed.");
            Assert.AreEqual(FbxExportIntent.None, entry.writtenChannels, "The scene entry is left as it was.");
            Assert.AreSame(body, entry.originalMesh);
        }

        [Test]
        public void PaintedCopies_StartFromTheWorkingMesh()
        {
            var entry = Entry("Body", Quad("Body", Color.blue));
            var repacked = Quad("Body", Color.green);
            entry.repackedMesh = repacked;
            var meshes = new List<Mesh>();

            var copy = VariantExportPipeline.PaintedCopies(new[] { entry }, Color.red, meshes).Single();
            owned.AddRange(meshes);

            Assert.IsNull(copy.repackedMesh);
            Assert.IsNull(copy.transferredMesh);
            Assert.AreEqual(repacked.vertexCount, copy.originalMesh.vertexCount);
            CollectionAssert.AreEqual(Enumerable.Repeat((Color32)Color.green, 4).ToArray(), repacked.colors32);
        }

        [Test]
        public void PaintedCopies_LeaveOutCollisionExcludedAndEmptyEntries()
        {
            var collision = Entry("Body_COL", Quad("Body_COL", Color.blue));
            var excluded = Entry("Lid", Quad("Lid", Color.blue));
            excluded.include = false;
            var empty = Entry("Empty", new Mesh { name = "Empty" });
            owned.Add(empty.originalMesh);
            var noRenderer = new MeshEntry { originalMesh = Quad("Loose", Color.blue) };
            var meshes = new List<Mesh>();

            var copies = VariantExportPipeline.PaintedCopies(new[] { collision, excluded, empty, noRenderer, null }, Color.red, meshes);
            owned.AddRange(meshes);

            Assert.IsEmpty(copies);
            Assert.IsEmpty(meshes, "Nothing is copied for an entry that is left out.");
        }

        [Test]
        public void PaintedCopies_WithAStack_WorkItOutAcrossTheWholeModel()
        {
            var low = Entry("Low", Quad("Low", Color.blue));
            var high = Entry("High", Quad("High", Color.blue));
            high.renderer.transform.position = new Vector3(0, 10, 0);
            var stack = new VertexColorStack();
            stack.layers.Add(new VertexColorLayer
            {
                source = VertexColorSourceKind.Ramp,
                field = new VertexColorField { kind = VertexColorFieldKind.Linear, direction = Vector3.up },
                ramp = VertexColorRamp.Of(new VertexColorRampStop(0, Color.black), new VertexColorRampStop(1, Color.white)),
            });
            var meshes = new List<Mesh>();

            var copies = VariantExportPipeline.PaintedCopies(new[] { low, high },
                new VariantExportPipeline.Variant { suffix = "Height", stack = stack }, null, null, meshes);
            owned.AddRange(meshes);

            Assert.AreEqual(2, copies.Count);
            float lowTop = copies[0].originalMesh.colors.Max(c => c.r);
            float highBottom = copies[1].originalMesh.colors.Min(c => c.r);
            Assert.Less(lowTop, highBottom, "The ramp runs over both meshes together, the lower one darker.");
            Assert.AreEqual(0f, copies[0].originalMesh.colors.Min(c => c.r), 1e-3f, "The model's bottom is the ramp's start.");
            Assert.AreEqual(1f, copies[1].originalMesh.colors.Max(c => c.r), 1e-3f, "The model's top is the ramp's end.");
            Assert.IsTrue(copies.All(c => (c.writtenChannels & FbxExportIntent.VertexColors) != 0));
            CollectionAssert.AreEqual(Enumerable.Repeat((Color32)Color.blue, 4).ToArray(), low.originalMesh.colors32, "The scene mesh keeps its colours.");
        }

        [Test]
        public void PaintedCopies_WithAStack_StartFromTheColoursTheTabGives()
        {
            // The scene mesh already holds the stack's result (an Apply); the tab hands over the colours from before.
            var entry = Entry("Applied", Quad("Applied", new Color(0.5f, 0.5f, 0.5f, 1f)));
            var stack = new VertexColorStack { startFromExisting = true };
            stack.layers.Add(new VertexColorLayer
            {
                source = VertexColorSourceKind.Solid,
                color = new Color(0.5f, 0.5f, 0.5f, 1f),
                blend = VertexColorBlend.Multiply,
            });
            var before = Enumerable.Repeat(Color.white, 4).ToArray();
            var input = new Dictionary<Mesh, Color[]> { [entry.originalMesh] = before };
            var meshes = new List<Mesh>();

            var copy = VariantExportPipeline.PaintedCopies(new[] { entry },
                new VariantExportPipeline.Variant { suffix = "Half", stack = stack }, null, input, meshes).Single();
            owned.AddRange(meshes);

            Assert.AreEqual(0.5f, copy.originalMesh.colors.Max(c => c.r), 1e-2f,
                "White times one half: the stack is not laid a second time over its own result.");
        }

        // A step a frame, so that a test can act between any two.
        static UiJob StepByStep(System.Func<IEnumerator<float>> steps)
        {
            var job = new UiJob("Variant export test").InSlices("Steps", steps, sliceSeconds: 1e-9);
            Assert.IsTrue(job.Start(pump: false), UiJob.BusyReason);
            return job;
        }

        static void RunToItsEnd(UiJob job)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (job.IsRunning && clock.Elapsed.TotalSeconds < 30) job.Advance();
            Assert.IsFalse(job.IsRunning, "The job ended.");
        }

        [Test]
        public void PaintedCopies_InAJobsSteps_AreThoseMadeAtOnce()
        {
            var low = Entry("Low", Quad("Low", Color.blue));
            var high = Entry("High", Quad("High", Color.green));
            high.renderer.transform.position = new Vector3(2, 10, 0);
            var stack = new VertexColorStack { startFromExisting = true };
            stack.layers.Add(new VertexColorLayer
            {
                source = VertexColorSourceKind.Ramp, opacity = .6f,
                field = new VertexColorField { kind = VertexColorFieldKind.Linear, direction = Vector3.up },
                ramp = VertexColorRamp.Of(new VertexColorRampStop(0, Color.black), new VertexColorRampStop(1, Color.white)),
            });
            var variant = new VariantExportPipeline.Variant { suffix = "Height", stack = stack };
            var meshes = new List<Mesh>();
            var expected = VariantExportPipeline.PaintedCopies(new[] { low, high }, variant, null, null, meshes);
            var copies = new List<MeshEntry>();
            var batch = new VariantExportPipeline.Batch { entries = new[] { low, high }, sliced = true };

            var job = StepByStep(() => VariantExportPipeline.PaintedCopySteps(batch, variant, meshes, copies));
            var outcome = UiJobOutcome.Failed;
            job.Then((ended, _) => outcome = ended);
            try { RunToItsEnd(job); }
            finally { owned.AddRange(meshes); }

            Assert.AreEqual(UiJobOutcome.Done, outcome);
            Assert.AreEqual(expected.Count, copies.Count);
            for (int i = 0; i < copies.Count; i++)
                CollectionAssert.AreEqual(expected[i].originalMesh.colors, copies[i].originalMesh.colors, copies[i].originalMesh.name);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ExportVariantSteps_AModelChangedMeanwhileFailsTheVariant(bool deleted)
        {
            var low = Entry("Low", Quad("LowOfTheModel", Color.blue));
            var high = Entry("High", Quad("HighOfTheModel", Color.blue));
            var results = new List<VariantExportPipeline.Result>();
            var variant = new VariantExportPipeline.Variant { suffix = "Red", stack = VertexColorStack.Solid(Color.red) };
            var job = StepByStep(() => VariantExportPipeline.ExportVariantSteps(new UvToolContext().Assets, "Assets/None/Model.fbx", null,
                new[] { low, high }, new[] { variant }, results, sliced: true));
            job.Advance();
            Assert.IsTrue(job.IsRunning, "The first mesh is copied, the second is not.");
            Assert.IsEmpty(results);

            if (deleted) Object.DestroyImmediate(high.renderer.gameObject);
            else high.renderer.transform.position = Vector3.up;
            RunToItsEnd(job);

            Assert.IsFalse(results.Single().ok);
            StringAssert.Contains(deleted ? "removed" : "'High' was moved", results[0].error);
            Assert.IsEmpty(Resources.FindObjectsOfTypeAll<Mesh>().Where(m => m.name == "LowOfTheModel" && m != low.originalMesh), "The copies are destroyed.");
        }

        // A prefab placed inside another (a bus stop in a street prefab), as the user selects it in a scene.
        sealed class NestedPrefabs : System.IDisposable
        {
            public readonly string folder = "Assets/MeshLabVariantTest_" + System.Guid.NewGuid().ToString("N");
            public GameObject inner, outer, sceneOuter, sceneInnerChild;
            public Mesh oldMesh, newMesh;
            public string oldMeshPath, newMeshPath;

            public NestedPrefabs()
            {
                AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
                // An asset's main object takes the file's name: both meshes are "Body", as the file's mesh and the
                // variant's are, so each sits in a folder of its own.
                AssetDatabase.CreateFolder(folder, "Old");
                AssetDatabase.CreateFolder(folder, "New");
                oldMesh = new Mesh { name = "Body", vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 2, 1 } };
                oldMeshPath = folder + "/Old/Body.asset";
                AssetDatabase.CreateAsset(oldMesh, oldMeshPath);
                newMesh = new Mesh { name = "Body", vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 2, 1 } };
                newMeshPath = folder + "/New/Body.asset";
                AssetDatabase.CreateAsset(newMesh, newMeshPath);

                var innerGo = new GameObject("BusStop");
                var part = new GameObject("Tubes");
                part.transform.SetParent(innerGo.transform, false);
                part.AddComponent<MeshFilter>().sharedMesh = oldMesh;
                part.AddComponent<MeshRenderer>();
                inner = PrefabUtility.SaveAsPrefabAsset(innerGo, folder + "/BusStop.prefab");
                Object.DestroyImmediate(innerGo);

                var outerGo = new GameObject("Street");
                var placed = (GameObject)PrefabUtility.InstantiatePrefab(inner);
                placed.transform.SetParent(outerGo.transform, false);
                outer = PrefabUtility.SaveAsPrefabAsset(outerGo, folder + "/Street.prefab");
                Object.DestroyImmediate(outerGo);

                sceneOuter = (GameObject)PrefabUtility.InstantiatePrefab(outer);
                sceneInnerChild = sceneOuter.transform.Find("BusStop/Tubes").gameObject;
            }

            public void Dispose()
            {
                if (sceneOuter != null) Object.DestroyImmediate(sceneOuter);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void DestroyedMesh_NamesTheEntryWhoseWorkingMeshAnUndoDestroyed()
        {
            var go = new GameObject("Tubes");
            owned.Add(go);
            var kept = new Mesh { name = "Kept" };
            var working = new Mesh { name = "Working" };
            owned.Add(kept);
            var entry = new MeshEntry { renderer = go.AddComponent<MeshRenderer>(), include = true, fbxMesh = kept, repackedMesh = working };
            Assert.IsNull(VariantExportPipeline.DestroyedMesh(new[] { entry }));
            Object.DestroyImmediate(working);
            Assert.AreEqual("'Tubes'", VariantExportPipeline.DestroyedMesh(new[] { entry }),
                "A destroyed mesh is not null to ??: the variant must fail, not paint the wrong seed.");
            entry.include = false;
            Assert.IsNull(VariantExportPipeline.DestroyedMesh(new[] { entry }), "An entry left out is not read.");
        }

        [Test]
        public void DestroyedMesh_NamesAnEntryWhoseObjectWasDeleted()
        {
            var alive = new GameObject("Bench");
            var deleted = new GameObject("Tubes");
            owned.Add(alive);
            var mesh = new Mesh { name = "Body" };
            owned.Add(mesh);
            var kept = new MeshEntry { renderer = alive.AddComponent<MeshRenderer>(), include = true, fbxMesh = mesh };
            var lost = new MeshEntry { renderer = deleted.AddComponent<MeshRenderer>(), include = true, fbxMesh = mesh };
            Object.DestroyImmediate(deleted);
            Assert.IsNotNull(VariantExportPipeline.DestroyedMesh(new[] { kept, lost }),
                "A deleted object fails the variant; the other entry does not make it pass.");
        }

        [Test]
        public void MovedEntry_NamesAPartMovedInTheModelsFrameNotTheWholeModel()
        {
            var root = new GameObject("Bench");
            owned.Add(root);
            var part = new GameObject("Leg");
            part.transform.SetParent(root.transform, false);
            var entry = new MeshEntry { renderer = part.AddComponent<MeshRenderer>(), include = true };
            var entries = new[] { entry };
            var placements = VariantExportPipeline.Placements(entries, root.transform);
            root.transform.position = new Vector3(3f, 0f, 0f);
            root.transform.rotation = Quaternion.Euler(0f, 40f, 0f);
            Assert.IsNull(VariantExportPipeline.MovedEntry(entries, root.transform, placements),
                "The whole model moving changes nothing in its own frame.");
            part.transform.localScale = new Vector3(1f, 2f, 1f);
            Assert.AreEqual("Leg", VariantExportPipeline.MovedEntry(entries, root.transform, placements),
                "A part scaled between two variants would paint the later ones differently: the variant fails.");
            entry.include = false;
            Assert.IsNull(VariantExportPipeline.MovedEntry(entries, root.transform, placements), "An entry left out is not read.");
        }

        [Test]
        public void SourcePrefabOf_ANestedPrefabsPartGivesThatPrefabsOwnAsset()
        {
            using (var p = new NestedPrefabs())
            {
                Assert.AreSame(p.inner, VariantExportPipeline.SourcePrefabOf(p.sceneInnerChild),
                    "The nearest prefab's own asset root, not an object inside the street prefab.");
                Assert.AreSame(p.outer, VariantExportPipeline.SourcePrefabOf(p.sceneOuter));
                var loose = new GameObject("Loose");
                owned.Add(loose);
                Assert.IsNull(VariantExportPipeline.SourcePrefabOf(loose));
                Assert.IsNull(VariantExportPipeline.SourcePrefabOf(null));
            }
        }

        [Test]
        public void BuildPrefabVariant_TakesTheAssetRootOfAnObjectInsideIt()
        {
            using (var p = new NestedPrefabs())
            {
                // The object the old lookup handed over: the bus stop as it stands inside the street asset.
                var insideOuter = p.outer.transform.Find("BusStop").gameObject;
                string output = p.folder + "/Street_Gray.prefab";

                Assert.DoesNotThrow(() => VariantExportPipeline.BuildPrefabVariant(insideOuter, p.oldMeshPath, p.newMeshPath, output),
                    "A variant needs a prefab instance root; an object inside an asset must not reach it.");

                var saved = AssetDatabase.LoadAssetAtPath<GameObject>(output);
                Assert.IsNotNull(saved);
                Assert.AreSame(p.newMesh, saved.transform.Find("BusStop/Tubes").GetComponent<MeshFilter>().sharedMesh);
                Assert.AreEqual(PrefabAssetType.Variant, PrefabUtility.GetPrefabAssetType(saved));
                Assert.AreSame(p.outer, PrefabUtility.GetCorrespondingObjectFromSource(saved), "A variant of the asset's root.");
            }
        }

        [Test]
        public void BuildPrefabVariant_FollowsTheSourcePrefabAndOverridesOnlyTheMeshes()
        {
            using (var p = new NestedPrefabs())
            {
                string output = p.folder + "/BusStop_Red.prefab";
                var saved = VariantExportPipeline.BuildPrefabVariant(p.inner, p.oldMeshPath, p.newMeshPath, output);

                Assert.AreEqual(PrefabAssetType.Variant, PrefabUtility.GetPrefabAssetType(saved));
                Assert.AreSame(p.inner, PrefabUtility.GetCorrespondingObjectFromSource(saved));
                Assert.AreSame(p.newMesh, saved.transform.Find("Tubes").GetComponent<MeshFilter>().sharedMesh);
                Assert.AreSame(p.oldMesh, p.inner.transform.Find("Tubes").GetComponent<MeshFilter>().sharedMesh, "The source keeps its mesh.");
                var overridden = PrefabUtility.GetPropertyModifications(saved)
                    .Where(m => m.target is Component c && !(c is Transform)).Select(m => m.propertyPath).Distinct().ToArray();
                CollectionAssert.AreEqual(new[] { "m_Mesh" }, overridden, "The mesh is the variant's only component override.");

                // A change to the source reaches the variant.
                var contents = PrefabUtility.LoadPrefabContents(AssetDatabase.GetAssetPath(p.inner));
                try
                {
                    contents.AddComponent<BoxCollider>();
                    PrefabUtility.SaveAsPrefabAsset(contents, AssetDatabase.GetAssetPath(p.inner));
                }
                finally { PrefabUtility.UnloadPrefabContents(contents); }
                Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<GameObject>(output).GetComponent<BoxCollider>());
            }
        }

        [Test]
        public void InstancesOf_TakesTheOutermostInstancesOfTheSourcePrefabOnce()
        {
            using (var p = new NestedPrefabs())
            {
                var selected = new[] { p.sceneInnerChild, p.sceneOuter, null, p.inner };
                CollectionAssert.AreEqual(new[] { p.sceneOuter }, VariantExportPipeline.InstancesOf(p.outer, selected));
                Assert.IsEmpty(VariantExportPipeline.InstancesOf(p.inner, selected),
                    "A bus stop inside the street's instance is the street prefab's to change.");
                Assert.IsEmpty(VariantExportPipeline.InstancesOf(null, selected));
            }
        }

        [Test]
        public void UseVariant_SwapsTheInstancesPrefabAndKeepsTheirOverridesAndNames()
        {
            using (var p = new NestedPrefabs())
            {
                var variant = VariantExportPipeline.BuildPrefabVariant(p.inner, p.oldMeshPath, p.newMeshPath, p.folder + "/BusStop_Red.prefab");
                var placed = (GameObject)PrefabUtility.InstantiatePrefab(p.inner);
                owned.Add(placed);
                placed.name = "BusStop (Corner)";
                placed.transform.position = new Vector3(3, 0, 7);
                PrefabUtility.RecordPrefabInstancePropertyModifications(placed.transform);

                Assert.AreEqual(1, VariantExportPipeline.UseVariant(new[] { placed, null }, variant));

                Assert.AreSame(variant, PrefabUtility.GetCorrespondingObjectFromSource(placed));
                Assert.AreEqual("BusStop (Corner)", placed.name);
                Assert.AreEqual(new Vector3(3, 0, 7), placed.transform.position);
                Assert.AreSame(p.newMesh, placed.transform.Find("Tubes").GetComponent<MeshFilter>().sharedMesh);

                Undo.PerformUndo();
                Assert.AreSame(p.inner, PrefabUtility.GetCorrespondingObjectFromSource(placed), "Undo puts the source prefab back.");
            }
        }

        // As a job swaps them, an instance a step while the editor is live: an edit of the user's between two of them is a
        // step of its own in the history, and the instances after it one more.
        [Test]
        public void UseVariantSteps_AnEditMadeMeanwhileIsNotUndoneWithTheInstances()
        {
            using (var p = new NestedPrefabs())
            {
                var variant = VariantExportPipeline.BuildPrefabVariant(p.inner, p.oldMeshPath, p.newMeshPath, p.folder + "/BusStop_Red.prefab");
                var placed = new List<GameObject>();
                for (int i = 0; i < 3; i++) placed.Add((GameObject)PrefabUtility.InstantiatePrefab(p.inner));
                owned.AddRange(placed);
                var edited = new GameObject("Edited"); owned.Add(edited);
                var starts = new List<bool>();
                using (var steps = VariantExportPipeline.UseVariantSteps(placed, variant, starts.Add))
                {
                    Assert.IsTrue(steps.MoveNext());
                    Assert.IsTrue(steps.MoveNext());
                    Undo.IncrementCurrentGroup();
                    Undo.RecordObject(edited.transform, "Move");
                    edited.transform.position = Vector3.one;
                    Undo.FlushUndoRecordObjects();
                    UiJob.RunToEnd(steps);
                }
                CollectionAssert.AreEqual(new[] { true, false, true }, starts);

                Undo.PerformUndo();
                Assert.AreSame(p.inner, PrefabUtility.GetCorrespondingObjectFromSource(placed[2]));
                Assert.AreSame(variant, PrefabUtility.GetCorrespondingObjectFromSource(placed[1]));
                Assert.AreEqual(Vector3.one, edited.transform.position, "The edit is not part of it.");
                Undo.PerformUndo();
                Assert.AreEqual(Vector3.zero, edited.transform.position);
                Undo.PerformUndo();
                foreach (var instance in placed) Assert.AreSame(p.inner, PrefabUtility.GetCorrespondingObjectFromSource(instance));
            }
        }

        [Test]
        public void UseVariant_LeavesAnInstanceOfAnotherPrefab()
        {
            using (var p = new NestedPrefabs())
            {
                var variant = VariantExportPipeline.BuildPrefabVariant(p.inner, p.oldMeshPath, p.newMeshPath, p.folder + "/BusStop_Red.prefab");
                // Offered as a bus stop, then changed to a street before the offer is used.
                var other = (GameObject)PrefabUtility.InstantiatePrefab(p.outer);
                owned.Add(other);

                Assert.AreEqual(0, VariantExportPipeline.UseVariant(new[] { other }, variant));
                Assert.AreSame(p.outer, PrefabUtility.GetCorrespondingObjectFromSource(other));
                Assert.AreEqual(0, VariantExportPipeline.UseVariant(new[] { p.sceneOuter }, null));
            }
        }

        [Test]
        public void BuildPrefabVariant_MovesTheSourceFilesCollidersAndLeavesOtherFilesMeshes()
        {
            using (var p = new NestedPrefabs())
            {
                // The game's prefab: a MeshCollider on the file's mesh beside the renderer, and a part from another file
                // whose mesh has the same name.
                AssetDatabase.CreateFolder(p.folder, "Other");
                var otherMesh = new Mesh { name = "Body", vertices = new[] { Vector3.zero, Vector3.forward, Vector3.up }, triangles = new[] { 0, 2, 1 } };
                AssetDatabase.CreateAsset(otherMesh, p.folder + "/Other/Body.asset");
                var contents = PrefabUtility.LoadPrefabContents(p.folder + "/BusStop.prefab");
                contents.transform.Find("Tubes").gameObject.AddComponent<MeshCollider>().sharedMesh = p.oldMesh;
                var bench = new GameObject("Bench");
                bench.transform.SetParent(contents.transform, false);
                bench.AddComponent<MeshFilter>().sharedMesh = otherMesh;
                bench.AddComponent<MeshRenderer>();
                bench.AddComponent<MeshCollider>().sharedMesh = otherMesh;
                PrefabUtility.SaveAsPrefabAsset(contents, p.folder + "/BusStop.prefab");
                PrefabUtility.UnloadPrefabContents(contents);
                string output = p.folder + "/BusStop_Gray.prefab";

                VariantExportPipeline.BuildPrefabVariant(AssetDatabase.LoadAssetAtPath<GameObject>(p.folder + "/BusStop.prefab"),
                    p.oldMeshPath, p.newMeshPath, output);

                var saved = AssetDatabase.LoadAssetAtPath<GameObject>(output);
                Assert.AreSame(p.newMesh, saved.transform.Find("Tubes").GetComponent<MeshFilter>().sharedMesh);
                Assert.AreSame(p.newMesh, saved.transform.Find("Tubes").GetComponent<MeshCollider>().sharedMesh,
                    "A collider on the source file's mesh takes the variant's: the variant does not reference the source file.");
                Assert.AreSame(otherMesh, saved.transform.Find("Bench").GetComponent<MeshFilter>().sharedMesh,
                    "A mesh of another file keeps its reference, though its name is the same.");
                Assert.AreSame(otherMesh, saved.transform.Find("Bench").GetComponent<MeshCollider>().sharedMesh);
            }
        }

        [Test]
        public void ResolveSourcePrefab_InHierarchyModeIsTheRootsPrefabNotTheContexts()
        {
            using (var p = new NestedPrefabs())
            {
                // The tab's context still shows an earlier selection: another prefab's object.
                var earlierGo = new GameObject("Earlier");
                var earlier = PrefabUtility.SaveAsPrefabAsset(earlierGo, p.folder + "/Earlier.prefab");
                Object.DestroyImmediate(earlierGo);
                var earlierInstance = (GameObject)PrefabUtility.InstantiatePrefab(earlier);
                owned.Add(earlierInstance);
                var context = new UvToolContext();
                context.MeshEntries.Add(new MeshEntry { renderer = earlierInstance.AddComponent<MeshRenderer>() });
                var tool = new VertexColorBakingTool();
                tool.OnActivate(context, null);
                try
                {
                    Assert.AreSame(earlier, tool.ResolveSourcePrefab(), "Without Hierarchy mode: the model the context shows.");
                    const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                    typeof(VertexColorBakingTool).GetField("hierarchyMode", Private).SetValue(tool, true);
                    typeof(VertexColorBakingTool).GetField("hierarchyRoot", Private).SetValue(tool, p.sceneOuter.transform.Find("BusStop").gameObject);
                    Assert.AreSame(p.inner, tool.ResolveSourcePrefab(), "Hierarchy mode: the prefab of the root that is painted.");
                }
                finally { tool.OnDeactivate(); }
            }
        }
    }
}
