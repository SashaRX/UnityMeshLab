using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class LodGenerationToolTests
    {
        GameObject root;
        readonly List<Mesh> meshes = new List<Mesh>();

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("Root");
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(root);
            foreach (var mesh in meshes)
                if (mesh != null) Object.DestroyImmediate(mesh);
            meshes.Clear();
        }

        [TestCase("Asset_LOD999999999999999999999")]
        [TestCase("Asset_LOD8")]
        [TestCase("Asset_LOD100000000")]
        public void FindLodSiblings_RejectsUnsupportedIndices(string name)
        {
            var selected = CreateChild(name);

            Assert.That(FindLodSiblings(selected), Is.Null);
        }

        [Test]
        public void GenerationOptions_DefaultIsTheCore()
        {
            var tool = new LodGenerationTool();
            var build = typeof(LodGenerationTool).GetMethod("BuildGenerationOptions",BindingFlags.NonPublic|BindingFlags.Instance);
            var options = (LodPipelineOps.Options)build.Invoke(tool,new object[] {1});
            Assert.That(options.core.IsValid, Is.True);
            Assert.That(options.core.pixelError, Is.EqualTo(1));
            CollectionAssert.AreEqual(new[] {1f,1f,1f,1f}, options.pixelErrors, "each level starts at one pixel");
            Assert.That(options.core.freeShapeEdgesFrom, Is.EqualTo(1));
            Assert.That(options.core.reachRatio, Is.True);
            Assert.That(options.count, Is.EqualTo(2));
            CollectionAssert.AreEqual(new[] {1f/3,1f/9,1f/27,1f/81}, options.ratios);
            Assert.That(LodGenerationTool.SteppedRatios(.3f,3,2),Is.EqualTo(new[] {.1f,.03333333f}).Within(1e-7f));
        }

        [Test]
        public void FindLodSiblings_IgnoresUnsupportedSiblingIndices()
        {
            var selected = CreateChild("Asset_LOD0");
            CreateChild("Asset_LOD1");
            CreateChild("Asset_LOD999999999999999999999");
            CreateChild("Asset_LOD100000000");

            var siblings = FindLodSiblings(selected);

            Assert.That(siblings, Has.Count.EqualTo(2));
            Assert.That(siblings[0].lodIndex, Is.EqualTo(0));
            Assert.That(siblings[1].lodIndex, Is.EqualTo(1));
        }

        [Test]
        public void TheHintSaysWhichObjectsHoldTheLods()
        {
            StringAssert.StartsWith("'Asset_LOD0' and the objects of its name beside it", LodGenerationTool.LodsHint("Asset_LOD0", 2));
            StringAssert.StartsWith("2 objects under 'Asset' are named", LodGenerationTool.LodsHint("Asset", 2), "the parent is selected");
            StringAssert.StartsWith("'Asset_LOD0' has no other LOD", LodGenerationTool.LodsHint("Asset_LOD0", 1));
            StringAssert.StartsWith("One object under 'Asset'", LodGenerationTool.LodsHint("Asset", 1));
        }

        [Test]
        public void AModelOfOneMeshIsNotAskedAboutPartsWithFewerLods()
        {
            CreateChild("Body").AddComponent<MeshRenderer>();
            CreateChild("Body_COL").AddComponent<MeshRenderer>();
            Assert.AreEqual(1, LodGenerationTool.MeshesTaken(root), "a collision mesh is no part of the LODGroup");
            StringAssert.Contains("has one mesh", LodGenerationTool.NoGroupHint("Barrel", 1));

            CreateChild("Lid").AddComponent<MeshRenderer>();
            Assert.AreEqual(2, LodGenerationTool.MeshesTaken(root));
            StringAssert.Contains("without such names all go to LOD0", LodGenerationTool.NoGroupHint("Barrel", 2));
        }

        [Test]
        public void ASizeOnScreenIsWrittenToATenthAndTheSameOnEveryComputer()
        {
            var before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("ru-RU");   // a decimal comma
                Assert.AreEqual("50 %", LodGenerationTool.Percent(.5f));
                Assert.AreEqual("12.5 %", LodGenerationTool.Percent(.125f));
                Assert.AreEqual("0.25 %", LodGenerationTool.Percent(.0025f));
            }
            finally { CultureInfo.CurrentCulture = before; }
        }

        [Test]
        public void TheTwoLodGroupButtonsSayWhatBecomesOfLodGroupsFurtherDown()
        {
            StringAssert.Contains("stays with its meshes", AddLodGroupOptions.AddTooltip);
            StringAssert.Contains("is replaced by the new one", AddLodGroupOptions.CreateTooltip);
            Assert.AreEqual("", AddLodGroupOptions.ReplacedWords(0));
            StringAssert.Contains("The LODGroup below it is replaced", AddLodGroupOptions.ReplacedWords(1));
            StringAssert.Contains("The 3 LODGroups below it are replaced", AddLodGroupOptions.ReplacedWords(3));
        }

        [Test]
        public void NormalizeSingleLodTransitionForGeneration_AutoCreatedGroup_RestoresLod0Transition()
        {
            var lods = new List<LOD> { new LOD(0.01f, new Renderer[0]) };

            NormalizeSingleLodTransitionForGeneration(lods, 1);

            Assert.AreEqual(0.5f, lods[0].screenRelativeTransitionHeight);
        }

        [Test]
        public void ALevelThatIsNotLighterThanTheOneBeforeItSaysSo()
        {
            Assert.IsNull(LodGenerationTool.NotLighter(400, 0, 1000));
            Assert.AreEqual("not lighter than LOD1 (1,000 tris)", LodGenerationTool.NotLighter(1000, 1, 1000));
            Assert.AreEqual("not lighter than LOD0 (900 tris)", LodGenerationTool.NotLighter(1000, 0, 900));
            Assert.IsNull(LodGenerationTool.NotLighter(1000, 0, 0), "a level before it that is not made yet says nothing");
        }

        [Test]
        public void TheFirstLevelMadeIsHeldToTheSourceAndALaterStartToTheLevelBeforeIt()
        {
            var rows = new List<LodGenerationTool.LevelRow>
            {
                new LodGenerationTool.LevelRow { lod = 0, triangles = 1104, source = true },
                new LodGenerationTool.LevelRow { lod = 1, triangles = 400 },
            };
            Assert.AreEqual(1104, LodGenerationTool.LevelBefore(rows, 1).triangles);
            Assert.AreEqual(400, LodGenerationTool.LevelBefore(rows, 2).triangles);
            Assert.AreEqual(0, LodGenerationTool.LevelBefore(rows, 0).triangles);
        }

        [Test]
        public void NormalizeSingleLodTransitionForGeneration_ExistingTransition_PreservesValue()
        {
            var lods = new List<LOD> { new LOD(0.25f, new Renderer[0]) };

            NormalizeSingleLodTransitionForGeneration(lods, 1);

            Assert.AreEqual(0.25f, lods[0].screenRelativeTransitionHeight);
        }

        [Test]
        public void NormalizeSingleLodTransitionForGeneration_NotAppendingAfterLod0_PreservesValue()
        {
            var lods = new List<LOD> { new LOD(0.01f, new Renderer[0]) };

            NormalizeSingleLodTransitionForGeneration(lods, 2);

            Assert.AreEqual(0.01f, lods[0].screenRelativeTransitionHeight);
        }

        [Test]
        public void Generate_UsesEachLodRatioAndRegeneratesTheSameLevels()
        {
            var (tool, context) = CreateToolWithSource();
            SetField(tool, "generateLodCount", 3);
            SetField(tool, "generateLodRatios", new[] { 0.5f, 0.25f, 0.125f, 0.0625f });

            Generate(tool, 1);
            var first = GeneratedTriangleCounts(context);
            Assert.That(first, Has.Length.EqualTo(4));
            // Each ratio is a ceiling: the flat grid goes lighter where its error allows.
            Assert.That(first[1], Is.InRange(1, 400));
            Assert.That(first[2], Is.InRange(1, 200));
            Assert.That(first[3], Is.InRange(1, 100));
            var baseline = GetGenerationBaseline(tool);
            Assert.That(baseline.sourceTris, Is.EqualTo(800));
            Assert.That(baseline.startLod, Is.EqualTo(1), "generated levels are replaced by the next Generate");
            Assert.That(baseline.lastRatio, Is.EqualTo(1f), "generated counts must not clamp the sliders");

            SetField(tool, "generateLodCount", 2);
            SetField(tool, "generateLodRatios", new[] { 0.4f, 0.15f, 0.125f, 0.0625f });
            // The old UI counted the generated levels before clearing them.
            Generate(tool, 4);
            var second = GeneratedTriangleCounts(context);
            Assert.That(second, Has.Length.EqualTo(3));
            Assert.That(context.LodGroup.GetLODs()[1].renderers[0].name, Is.EqualTo("Grid_LOD1"));
            Assert.That(context.LodGroup.GetLODs()[2].renderers[0].name, Is.EqualTo("Grid_LOD2"));
            Assert.That(second[1], Is.InRange(1, 320));
            Assert.That(second[2], Is.InRange(1, 120));
        }

        static bool MadeWithOthers(LodGenerationTool tool)
        {
            tool.ReadGroup();
            tool.ReadMadeWithOthers();
            const string Said = "made with other settings";
            if (tool.MadeWithOthers) StringAssert.Contains(Said, tool.SaveNote);
            else StringAssert.DoesNotContain(Said, tool.SaveNote);
            return tool.MadeWithOthers;
        }

        [Test]
        public void SettingsChangedAfterGenerateAreSaidUntilTheNextOne()
        {
            var (tool, context) = CreateToolWithSource();
            SetField(tool, "generateLodCount", 1);
            Assert.IsFalse(MadeWithOthers(tool), "nothing made yet");
            Generate(tool, 1);
            Assert.IsFalse(MadeWithOthers(tool));

            SetField(tool, "generateLodRatios", new[] { 1f / 3, .2f, .1f, .05f });
            Assert.IsFalse(MadeWithOthers(tool), "the limit of a level that is not made");
            SetField(tool, "generateLodRatios", new[] { .2f, .1f, .05f, .02f });
            Assert.IsTrue(MadeWithOthers(tool));
            // An Undo of anything in the scene, or another model shown in between: the levels are the same ones.
            context.Refresh(context.LodGroup);
            tool.OnRefresh();
            Assert.IsTrue(MadeWithOthers(tool));

            Generate(tool, 1);
            Assert.IsFalse(MadeWithOthers(tool), "made again with them");
            SetField(tool, "generateLodCount", 2);
            Assert.IsTrue(MadeWithOthers(tool), "one more level is asked for");
            SetField(tool, "generateLodCount", 1);
            Assert.IsFalse(MadeWithOthers(tool), "and not any more");
        }

        [Test]
        public void ALevelBeforeTheStartIsNotSaidToBeMadeAgain()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            var (tool, context) = CreateToolWithAuthoredLevels(4);
            SetField(tool, "generateLodCount", 1);
            tool.StartAt(1);
            Generate(tool, 1);
            tool.ReadGroup();
            tool.StartAt(2);
            SetField(tool, "generateLodRatios", new[] { .2f, .1f, .05f, .02f });
            Assert.IsFalse(MadeWithOthers(tool), "LOD1 stays, whatever it was made with");
            tool.StartAt(1);
            Assert.IsTrue(MadeWithOthers(tool), "the next run would make it again, lighter");
            foreach (var made in context.GeneratedLodObjects) meshes.Add(made.GetComponent<MeshFilter>().sharedMesh);
        }

        [Test]
        public void TheLastLevelsMadeOneRunAfterAnotherAreMadeAgainFromWhereTheLastRunStarted()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            var (tool, context) = CreateToolWithAuthoredLevels(3);
            SetField(tool, "generateLodCount", 1);
            tool.StartAt(1);
            Generate(tool, 1);
            tool.ReadGroup();
            tool.StartAt(2);
            Generate(tool, 2);
            foreach (var made in context.GeneratedLodObjects) meshes.Add(made.GetComponent<MeshFilter>().sharedMesh);
            var first = context.LodGroup.GetLODs()[1].renderers[0];

            Assert.IsFalse(MadeWithOthers(tool), "nothing was changed");
            Assert.That(tool.StartLod, Is.EqualTo(2), "no level is the model's any more, and LOD1 still stays");
            tool.StartAt(1);
            Assert.That(tool.StartLod, Is.EqualTo(1), "it can be made again when asked");
            Assert.IsFalse(MadeWithOthers(tool), "another run than the last one");
            tool.StartAt(2);
            Assert.That(tool.StartLod, Is.EqualTo(2));

            SetField(tool, "generateLodRatios", new[] { .2f, .1f, .05f, .02f });
            Assert.IsTrue(MadeWithOthers(tool));
            Generate(tool, tool.StartLod);
            foreach (var made in context.GeneratedLodObjects) meshes.Add(made.GetComponent<MeshFilter>().sharedMesh);
            var lods = context.LodGroup.GetLODs();
            Assert.That(lods, Has.Length.EqualTo(3), "LOD2 is replaced, not taken out");
            Assert.That(lods[1].renderers[0], Is.SameAs(first));
            Assert.IsFalse(MadeWithOthers(tool));
        }

        [Test]
        public void LevelsMovedUpOverAnEmptyOneAreKnownByTheirRun()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            var (tool, context) = CreateToolWithAuthoredLevels(3);
            var lods = context.LodGroup.GetLODs();
            Object.DestroyImmediate(lods[1].renderers[0].gameObject);
            lods[1].renderers = new Renderer[0];
            context.LodGroup.SetLODs(lods);
            context.Refresh(context.LodGroup);
            SetField(tool, "generateLodCount", 2);
            tool.ReadGroup();
            Assert.That(tool.StartLod, Is.EqualTo(3));

            Generate(tool, 3);
            foreach (var made in context.GeneratedLodObjects) meshes.Add(made.GetComponent<MeshFilter>().sharedMesh);

            Assert.That(context.LodGroup.GetLODs(), Has.Length.EqualTo(4), "no empty level is left");
            Assert.IsFalse(MadeWithOthers(tool), "nothing was changed");
            Assert.That(tool.StartLod, Is.EqualTo(2));
            SetField(tool, "generateLodRatios", new[] { .2f, .1f, .05f, .02f });
            Assert.IsTrue(MadeWithOthers(tool));

            Undo.PerformUndo();
            context.Refresh(root.GetComponent<LODGroup>());
            tool.OnRefresh();
            tool.ReadGroup();
            Assert.That(tool.StartLod, Is.EqualTo(3), "LOD2 is the model's own again");
        }

        [Test]
        public void ALevelDeletedBeforeTheLastRunsIsMadeAgainAndItsPlaceIsNotLeftEmpty()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            var (tool, context) = CreateToolWithAuthoredLevels(2);
            SetField(tool, "generateLodCount", 1);
            Generate(tool, tool.StartLod);
            foreach (var made in context.GeneratedLodObjects) meshes.Add(made.GetComponent<MeshFilter>().sharedMesh);
            Object.DestroyImmediate(context.LodGroup.GetLODs()[1].renderers[0].gameObject);
            context.Refresh(context.LodGroup);
            tool.OnRefresh();

            Assert.IsFalse(MadeWithOthers(tool), "nothing was changed");
            Assert.That(tool.StartLod, Is.EqualTo(1), "LOD0 is all the model holds before the level made here");
            SetField(tool, "generateLodRatios", new[] { .2f, .1f, .05f, .02f });
            Assert.IsTrue(MadeWithOthers(tool), "the next run replaces the level that is left");
        }

        [Test]
        public void ARunThatClosedAnEmptyLevelUpStartsAgainAtItsOwnLevels()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            var (tool, context) = CreateToolWithAuthoredLevels(4);
            var lods = context.LodGroup.GetLODs();
            var last = lods[3].renderers[0];
            Object.DestroyImmediate(lods[1].renderers[0].gameObject);
            lods[1].renderers = new Renderer[0];
            context.LodGroup.SetLODs(lods);
            context.Refresh(context.LodGroup);
            SetField(tool, "generateLodCount", 1);
            tool.ReadGroup();
            tool.StartAt(2);

            for (int run = 0; run < 2; run++)
            {
                Generate(tool, tool.StartLod);
                foreach (var made in context.GeneratedLodObjects) meshes.Add(made.GetComponent<MeshFilter>().sharedMesh);
                tool.ReadGroup();
                Assert.That(tool.StartLod, Is.EqualTo(1), "run " + run);
                Assert.That(last != null, Is.True, "the model's last level is there after run " + run);
                Assert.That(context.LodGroup.GetLODs()[2].renderers, Is.EqualTo(new[] { last }));
            }
        }

        [Test]
        public void DeletedLevelsLeaveNoStartAtALevelOfTheModel()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            var (tool, context) = CreateToolWithAuthoredLevels(4);
            SetField(tool, "generateLodCount", 1);
            tool.StartAt(1);
            Generate(tool, 1);
            foreach (var made in context.GeneratedLodObjects) meshes.Add(made.GetComponent<MeshFilter>().sharedMesh);

            Undo.IncrementCurrentGroup();
            tool.ClearGeneratedLods();

            tool.ReadGroup();
            Assert.That(context.LodGroup.GetLODs(), Has.Length.EqualTo(3));
            Assert.That(tool.StartLod, Is.EqualTo(3), "after the levels the model has left");

            Undo.PerformUndo();
            context.Refresh(root.GetComponent<LODGroup>());
            tool.OnRefresh();
            tool.ReadGroup();
            Assert.That(tool.StartLod, Is.EqualTo(1), "the level made here is back, and so is its start");
            foreach (var made in context.GeneratedLodObjects) meshes.Add(made.GetComponent<MeshFilter>().sharedMesh);
        }

        [Test]
        public void LevelsAnUndoBringsBackAreTheTabsAgain()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            var (tool, context) = CreateToolWithSource();
            SetField(tool, "generateLodCount", 1);
            Generate(tool, 1);
            var first = context.GeneratedLodObjects[0];
            SetField(tool, "generateLodRatios", new[] { .2f, .1f, .05f, .02f });
            Generate(tool, 1);
            Assert.That(first == null, Is.True, "replaced");

            Undo.PerformUndo();
            context.Refresh(root.GetComponent<LODGroup>());
            tool.OnRefresh();

            Assert.That(context.GeneratedLodObjects, Has.Count.EqualTo(1));
            var back = context.GeneratedLodObjects[0];
            Assert.That(back == first, Is.True);
            Assert.That(context.GeneratedLodMeshes[back], Is.SameAs(back.GetComponent<MeshFilter>().sharedMesh));
            meshes.Add(context.GeneratedLodMeshes[back]);
            Assert.IsTrue(MadeWithOthers(tool), "it was made with the settings before");
        }

        [Test]
        public void ALevelLeftOutOfUv2TransferIsStillTheModels()
        {
            var (tool, context) = CreateToolWithAuthoredLevels(2);
            foreach (var entry in context.ForLod(1)) entry.include = false;

            tool.ReadGroup();

            Assert.That(tool.StartLod, Is.EqualTo(2), "it is not made again unasked");
        }

        [Test]
        public void Regenerate_KeepsEditedWorkingSourceAndItsBindings()
        {
            var (tool, context) = CreateToolWithSource();
            SetField(tool, "generateLodCount", 1);
            Generate(tool, 1);
            var previousMesh = context.GeneratedLodObjects[0].GetComponent<MeshFilter>().sharedMesh;
            var entry = context.MeshEntries[0];
            var working = Object.Instantiate(entry.originalMesh);
            meshes.Add(working);
            const int size = 20;
            var quads = new int[size*size*4];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    int vertex = y*(size+1)+x, offset = (y*size+x)*4;
                    quads[offset] = vertex; quads[offset+1] = vertex+size+1;
                    quads[offset+2] = vertex+size+2; quads[offset+3] = vertex+1;
                }
            working.SetIndices(quads, MeshTopology.Quads, 0);
            var colors = new Color[working.vertexCount];
            for (int i = 0; i < colors.Length; i++) colors[i] = Color.red;
            working.colors = colors;
            entry.repackedMesh = working;
            context.HasRepack = true;

            Generate(tool, 2);

            Assert.That(context.MeshEntries[0], Is.SameAs(entry));
            Assert.That(context.MeshEntries[0].repackedMesh, Is.SameAs(working));
            Assert.That(context.HasRepack, Is.True);
            Assert.That(previousMesh == null, Is.True, "Old generated mesh is released");
            Assert.That(context.GeneratedLodObjects, Has.Count.EqualTo(1));
            var generated = context.GeneratedLodObjects[0].GetComponent<MeshFilter>().sharedMesh;
            meshes.Add(generated);
            Assert.That(generated.colors, Is.Not.Empty);
            foreach (var color in generated.colors) Assert.That(color, Is.EqualTo(Color.red));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CancelGeneration_RestoresAuthoredLevelsAndReleasesPendingMeshes(bool afterCompleteLevel)
        {
            var (_, context) = CreateToolWithSource();
            var secondSource = CreateChild("Second_LOD0");
            secondSource.AddComponent<MeshFilter>().sharedMesh = CreateGrid();
            var secondRenderer = secondSource.AddComponent<MeshRenderer>();
            var oldChild = CreateChild("Authored_LOD1");
            oldChild.AddComponent<MeshFilter>().sharedMesh = CreateGrid();
            var oldRenderer = oldChild.AddComponent<MeshRenderer>();
            var originalLods = new[] {
                new LOD(.5f, new[] { context.MeshEntries[0].renderer, secondRenderer }),
                new LOD(.1f, new[] { oldRenderer })
            };
            context.LodGroup.SetLODs(originalLods);
            context.Refresh(context.LodGroup);
            var options = new LodPipelineOps.Options { count = 2, ratios = new[] { .5f, .25f }, core = LodPipelineOps.CoreOptions.Default };
            var pending = new List<Mesh>();
            bool CancelAfterCreatedMeshes()
            {
                foreach (var mesh in context.GeneratedLodMeshes.Values)
                    if (!pending.Contains(mesh)) pending.Add(mesh);
                return afterCompleteLevel ? pending.Count >= 2 && oldRenderer == null : pending.Count >= 1;
            }

            var result = LodPipelineOps.Generate(context, 1, options, cancelled: CancelAfterCreatedMeshes);

            Assert.That(result.ok, Is.False);
            Assert.That(result.error, Does.Contain("cancelled"));
            Assert.That(result.generatedObjects, Is.Empty);
            Assert.That(result.perLod, Is.Empty);
            Assert.That(context.GeneratedLodMeshes, Is.Empty);
            Assert.That(context.GeneratedLodObjects, Is.Empty);
            Assert.That(root.transform.childCount, Is.EqualTo(3));
            Assert.That(oldRenderer != null, Is.True, "Existing authored renderer survives cancellation");
            var restored = context.LodGroup.GetLODs();
            Assert.That(restored, Has.Length.EqualTo(2));
            Assert.That(restored[0].renderers, Is.EqualTo(originalLods[0].renderers));
            Assert.That(restored[1].renderers, Is.EqualTo(originalLods[1].renderers));
            Assert.That(pending, Has.Count.EqualTo(afterCompleteLevel ? 2 : 1));
            foreach (var mesh in pending) Assert.That(mesh == null, Is.True, "Cancelled geometry is released");
            Assert.That(UvProgress.Last.status, Is.EqualTo(Progress.Status.Canceled));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AbortRegenerationAfterClearing_RestoresGeneratedObjectsMeshesAndBindings(bool reducerFailure)
        {
            var (tool, context) = CreateToolWithSource();
            SetField(tool,"generateLodCount",1);
            Generate(tool,1);
            var previous = context.GeneratedLodObjects[0];
            var previousMesh = context.GeneratedLodMeshes[previous];
            meshes.Add(previousMesh);
            var previousEntries = context.MeshEntries.ToArray();
            if (reducerFailure)
            {
                var invalid = new Mesh { name = "InvalidWorkingSource" };
                meshes.Add(invalid);
                context.MeshEntries[0].repackedMesh = invalid;
                context.HasRepack = true;
            }
            var options = new LodPipelineOps.Options { count = 1,ratios = new[] {.25f},core = LodPipelineOps.CoreOptions.Default };

            var result = LodPipelineOps.Generate(context,1,options,
                cancelled: () => !reducerFailure && context.GeneratedLodObjects.Count == 0 && context.GeneratedLodMeshes.Count > 0,
                replaceGenerated: true);

            Assert.That(result.cancelled,Is.EqualTo(!reducerFailure));
            Assert.That(result.ok,Is.False);
            Assert.That(result.error,Is.Not.Empty);
            Assert.That(previous != null && previousMesh != null,Is.True);
            Assert.That(context.GeneratedLodObjects,Is.EqualTo(new[] {previous}));
            Assert.That(context.GeneratedLodMeshes,Has.Count.EqualTo(1));
            Assert.That(context.GeneratedLodMeshes[previous],Is.SameAs(previousMesh));
            Assert.That(context.MeshEntries,Is.EqualTo(previousEntries));
            Assert.That(context.LodGroup.GetLODs()[1].renderers[0].gameObject == previous,Is.True);
            Assert.That(GetGenerationBaseline(tool).startLod,Is.EqualTo(1));
            Assert.That(root.transform.childCount,Is.EqualTo(2));
        }

        [Test]
        public void GenerationBaseline_PreservesAuthoredLodsWhenGeneratedLevelsExist()
        {
            var source = CreateGrid();
            var authored = FirstTriangles(source, 0.5f);
            var generated = FirstTriangles(source, 0.25f);
            var group = root.AddComponent<LODGroup>();
            var renderers = new Renderer[3];
            var lodMeshes = new[] { source, authored, generated };
            for (int i = 0; i < renderers.Length; i++)
            {
                var child = CreateChild($"Grid_LOD{i}");
                child.AddComponent<MeshFilter>().sharedMesh = lodMeshes[i];
                renderers[i] = child.AddComponent<MeshRenderer>();
            }
            group.SetLODs(new[]
            {
                new LOD(0.5f, new[] { renderers[0] }),
                new LOD(0.25f, new[] { renderers[1] }),
                new LOD(0.125f, new[] { renderers[2] })
            });
            var context = new UvToolContext();
            context.Refresh(group);
            var owned = (List<GameObject>)typeof(UvToolContext)
                .GetProperty("GeneratedLodObjects", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(context);
            owned.Add(renderers[2].gameObject);
            var tool = new LodGenerationTool();
            tool.OnActivate(context, null);

            var baseline = GetGenerationBaseline(tool);
            Assert.That(baseline.sourceTris, Is.EqualTo(800));
            Assert.That(baseline.startLod, Is.EqualTo(2));
            Assert.That(baseline.lastRatio, Is.EqualTo((float)authored.triangles.Length / source.triangles.Length));
        }

        [Test]
        public void LevelsOfTheModelAreMadeAgainWhenTheRunStartsAtThem()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            var (tool, context) = CreateToolWithAuthoredLod1(out var authored);
            tool.ReadGroup();
            Assert.That(tool.StartLod, Is.EqualTo(2), "a level the model holds is kept unless asked");

            SetField(tool, "generateLodCount", 1);
            tool.StartAt(1);
            Assert.That(tool.StartLod, Is.EqualTo(1));
            Generate(tool, tool.StartLod);

            var lods = context.LodGroup.GetLODs();
            Assert.That(lods, Has.Length.EqualTo(2), "replaced, not added");
            Assert.That(authored == null, Is.True, "the model's own level went");
            var made = context.GeneratedLodObjects[0].GetComponent<Renderer>();
            meshes.Add(made.GetComponent<MeshFilter>().sharedMesh);
            Assert.That(lods[1].renderers, Is.EqualTo(new[] { made }));
            var entries = context.ForLod(1);
            Assert.That(entries, Has.Count.EqualTo(1), "the context lists the new level and not the one it replaced");
            Assert.That(entries[0].renderer, Is.SameAs(made));

            // A save hands the levels over to the model: the same levels are made again by the next run.
            context.GeneratedLodObjects.Clear();
            tool.ReadGroup();
            Assert.That(tool.StartLod, Is.EqualTo(1));
            tool.StartAt(2);
            Assert.That(tool.StartLod, Is.EqualTo(2), "unless the user adds a level");
        }

        [Test]
        public void ALevelWithAPartOfAnotherBelowItIsNotReplaced()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            var (_, context) = CreateToolWithAuthoredLod1(out var authored);
            var below = CreateChild("Grid_LOD2");
            below.transform.SetParent(authored.transform);
            below.AddComponent<MeshFilter>().sharedMesh = CreateGrid();
            var lods = new List<LOD>(context.LodGroup.GetLODs()) { new LOD(.05f, new Renderer[] { below.AddComponent<MeshRenderer>() }) };
            context.LodGroup.SetLODs(lods.ToArray());
            context.Refresh(context.LodGroup);
            var options = new LodPipelineOps.Options { count = 1, ratios = new[] { .5f }, core = LodPipelineOps.CoreOptions.Default };

            var result = LodPipelineOps.Generate(context, 1, options, replaceGenerated: true);

            Assert.That(result.ok, Is.False);
            Assert.That(result.error, Does.Contain("Grid_LOD2"));
            Assert.That(authored != null && below != null, Is.True);
        }

        [Test]
        public void ALevelOfTheModelAfterTheNewOnesStaysThroughEveryRun()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            var (tool, context) = CreateToolWithAuthoredLevels(4);
            var authored = context.LodGroup.GetLODs()[3].renderers[0];
            var entry = context.ForLod(3)[0];
            SetField(tool, "generateLodCount", 2);
            tool.StartAt(1);

            for (int run = 0; run < 3; run++)
            {
                Generate(tool, tool.StartLod);
                tool.ReadGroup();
                foreach (var made in context.GeneratedLodObjects) meshes.Add(made.GetComponent<MeshFilter>().sharedMesh);

                var lods = context.LodGroup.GetLODs();
                Assert.That(lods, Has.Length.EqualTo(4), "run " + run);
                Assert.That(authored != null, Is.True, "the model's own LOD3 is there after run " + run);
                Assert.That(lods[3].renderers, Is.EqualTo(new[] { authored }));
                Assert.That(lods[1].renderers[0].name, Is.EqualTo("Grid_LOD1"));
                Assert.That(lods[2].renderers[0].name, Is.EqualTo("Grid_LOD2"));
                Assert.That(context.GeneratedLodObjects, Has.Count.EqualTo(2));
                Assert.That(context.ForLod(3), Is.EqualTo(new[] { entry }), "the context lists it at its level");
                Assert.That(context.ForLod(1)[0].renderer, Is.SameAs(lods[1].renderers[0]));
                Assert.That(tool.StartLod, Is.EqualTo(1));
            }
        }

        [Test]
        public void FewerLevelsThanBeforeLeaveNoEmptyOneAndTheModelsOwnMovesUp()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            var (tool, context) = CreateToolWithAuthoredLevels(4);
            var authored = context.LodGroup.GetLODs()[3].renderers[0];
            SetField(tool, "generateLodCount", 2);
            tool.StartAt(1);
            Generate(tool, 1);
            foreach (var made in context.GeneratedLodObjects) meshes.Add(made.GetComponent<MeshFilter>().sharedMesh);
            float before = context.LodGroup.GetLODs()[2].screenRelativeTransitionHeight;

            SetField(tool, "generateLodCount", 1);
            Generate(tool, 1);
            meshes.Add(context.GeneratedLodObjects[0].GetComponent<MeshFilter>().sharedMesh);

            var lods = context.LodGroup.GetLODs();
            Assert.That(lods, Has.Length.EqualTo(3));
            Assert.That(lods[2].renderers, Is.EqualTo(new[] { authored }));
            Assert.That(lods[1].screenRelativeTransitionHeight, Is.EqualTo(before).Within(1e-5f), "it takes over where it did");
            Assert.That(context.ForLod(2)[0].renderer, Is.SameAs(authored));
            Assert.That(context.ForLod(3), Is.Empty);
        }

        [Test]
        public void ALevelMadeBeforeTheStartStays()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            var (tool, context) = CreateToolWithAuthoredLevels(4);
            SetField(tool, "generateLodCount", 2);
            tool.StartAt(1);
            Generate(tool, 1);
            foreach (var made in context.GeneratedLodObjects) meshes.Add(made.GetComponent<MeshFilter>().sharedMesh);
            var first = context.GeneratedLodObjects[0];

            SetField(tool, "generateLodCount", 1);
            SetField(tool, "generateLodRatios", new[] { .9f, .3f, .1f, .05f });
            tool.ReadGroup();
            tool.StartAt(2);
            Generate(tool, 2);

            var lods = context.LodGroup.GetLODs();
            Assert.That(lods, Has.Length.EqualTo(4));
            Assert.That(first != null, Is.True);
            Assert.That(lods[1].renderers[0].gameObject, Is.SameAs(first));
            Assert.That(context.GeneratedLodObjects, Has.Count.EqualTo(2), "both are in no file yet");
            Assert.That(context.GeneratedLodObjects, Does.Contain(first));
            Assert.That(lods[2].renderers[0].gameObject, Is.SameAs(context.GeneratedLodObjects[1]));
            meshes.Add(context.GeneratedLodObjects[1].GetComponent<MeshFilter>().sharedMesh);
        }

        [Test]
        public void AnEmptyLevelBeforeAKeptOneIsFilledAndTheKeptOneStays()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            var (tool, context) = CreateToolWithAuthoredLevels(3);
            var lods = context.LodGroup.GetLODs();
            var authored = lods[2].renderers[0];
            Object.DestroyImmediate(lods[1].renderers[0].gameObject);
            lods[1].renderers = new Renderer[0];
            context.LodGroup.SetLODs(lods);
            context.Refresh(context.LodGroup);
            SetField(tool, "generateLodCount", 1);
            tool.ReadGroup();
            tool.StartAt(1);

            Generate(tool, 1);

            lods = context.LodGroup.GetLODs();
            meshes.Add(context.GeneratedLodObjects[0].GetComponent<MeshFilter>().sharedMesh);
            Assert.That(lods, Has.Length.EqualTo(3));
            Assert.That(lods[1].renderers[0].gameObject, Is.SameAs(context.GeneratedLodObjects[0]));
            Assert.That(authored != null, Is.True);
            Assert.That(lods[2].renderers, Is.EqualTo(new[] { authored }));
        }

        [Test]
        public void APartShownAtAStayingLevelTooOnlyLeavesTheReplacedOne()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            var (tool, context) = CreateToolWithAuthoredLevels(2);
            var lods = context.LodGroup.GetLODs();
            var source = lods[0].renderers[0];
            lods[1].renderers = new[] { source, lods[1].renderers[0] };
            context.LodGroup.SetLODs(lods);
            context.Refresh(context.LodGroup);
            SetField(tool, "generateLodCount", 1);

            Generate(tool, 1);

            meshes.Add(context.GeneratedLodObjects[0].GetComponent<MeshFilter>().sharedMesh);
            Assert.That(source != null, Is.True, "LOD0's part is not destroyed with LOD1");
            lods = context.LodGroup.GetLODs();
            Assert.That(lods[0].renderers, Is.EqualTo(new[] { source }));
            Assert.That(lods[1].renderers, Is.EqualTo(new[] { context.GeneratedLodObjects[0].GetComponent<Renderer>() }));
            Assert.That(context.ForLod(1), Has.Count.EqualTo(1));
        }

        [Test]
        public void ALevelHoldingMoreThanItsMeshIsNotReplaced()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            var (_, context) = CreateToolWithAuthoredLod1(out var authored);
            var options = new LodPipelineOps.Options { count = 1, ratios = new[] { .5f }, core = LodPipelineOps.CoreOptions.Default };
            string Refusal() => LodPipelineOps.Generate(context, 1, options, replaceGenerated: true).error;

            var collider = authored.AddComponent<BoxCollider>();
            Assert.That(Refusal(), Does.Contain("BoxCollider"));
            Object.DestroyImmediate(collider);

            var lamp = new GameObject("Lamp");
            lamp.transform.SetParent(authored.transform);
            Assert.That(Refusal(), Does.Contain("'Lamp'"), "an empty node below it: a socket, a pivot");
            var light = new GameObject("Bulb").AddComponent<Light>();
            light.transform.SetParent(lamp.transform);
            Assert.That(Refusal(), Does.Contain("'Bulb'"));
            Assert.That(authored != null && lamp != null && light != null, Is.True);

            lamp.transform.SetParent(root.transform);
            var result = LodPipelineOps.Generate(context, 1, options, replaceGenerated: true);
            Assert.That(result.ok, Is.True, result.error);
            Assert.That(authored == null && light != null, Is.True);

            // A level made here holds nothing of the user's either, or the next run refuses in the same words.
            var made = context.GeneratedLodObjects[0];
            meshes.Add(made.GetComponent<MeshFilter>().sharedMesh);
            made.AddComponent<BoxCollider>();
            Assert.That(Refusal(), Does.Contain("BoxCollider"));
            Assert.That(made != null, Is.True);
        }

        [Test]
        public void ALevelTakenOutBeforeAKeptOneLeavesItsSlot()
        {
            var renderers = new Renderer[4];
            for (int i = 0; i < renderers.Length; i++) renderers[i] = CreateChild("Grid_LOD" + i).AddComponent<MeshRenderer>();
            var lods = new[]
            {
                new LOD(.5f, new[] { renderers[0] }), new LOD(.25f, new[] { renderers[1] }),
                new LOD(.125f, new[] { renderers[2] }), new LOD(.01f, new[] { renderers[3] })
            };
            var made = new[] { renderers[1].gameObject, renderers[2].gameObject };

            Assert.That(LodPipelineOps.MadeAgain(lods, made, 1), Is.EquivalentTo(made));
            Assert.That(LodPipelineOps.MadeAgain(lods, made, 2), Is.EquivalentTo(new[] { made[1] }), "one before the start stays");
            Assert.That(LodPipelineOps.MadeAgain(lods, null, 1), Is.Empty);

            var kept = LodPipelineOps.LodsBeforeGeneration(lods, made, out float cull);
            Assert.That(kept, Has.Count.EqualTo(4));
            Assert.That(kept[1].renderers, Is.Empty);
            Assert.That(kept[3].renderers, Is.EqualTo(new[] { renderers[3] }));
            Assert.That(cull, Is.EqualTo(.01f));

            kept = LodPipelineOps.LodsBeforeGeneration(lods, new[] { renderers[2].gameObject, renderers[3].gameObject }, out cull);
            Assert.That(kept, Has.Count.EqualTo(2), "nothing is kept after them: no slot stands empty at the end");
            Assert.That(cull, Is.EqualTo(.01f), "the model is culled where it was");

            kept = LodPipelineOps.WithoutEmptyLevels(new List<LOD> { lods[0], new LOD(.25f, new Renderer[0]), lods[2], lods[3] }, 4, out var slotNow);
            Assert.That(slotNow, Is.EqualTo(new[] { 0, -1, 1, 2 }));
            Assert.That(kept, Has.Count.EqualTo(3));
            Assert.That(kept[0].screenRelativeTransitionHeight, Is.EqualTo(.25f), "the level before shows on to where the next takes over");
        }

        [Test]
        public void AStartAfterALightLevelLowersTheLimitsForThatRunOnly()
        {
            var ratios = LodGenerationTool.SteppedRatios(1, 3, 4);
            Assert.That(LodGenerationTool.LimitsAfter(ratios, 1), Is.EqualTo(ratios).Within(1e-6f));
            Assert.That(LodGenerationTool.LimitsAfter(ratios, .1f), Is.EqualTo(LodGenerationTool.SteppedRatios(.1f, 3, 4)).Within(2e-3f));
            Assert.That(LodGenerationTool.LimitsAfter(ratios, .1f)[0], Is.EqualTo(.1f / 3).Within(1e-6f));
            Assert.That(ratios[0], Is.EqualTo(1f / 3).Within(1e-6f), "the limits as set stay");
            Assert.That(LodGenerationTool.LimitsAfter(new[] { .5f }, 1.4f)[0], Is.EqualTo(.5f), "a kept level heavier than the source lifts no limit");

            // An older store: lowered for the last start, or set by hand.
            Assert.That(LodGenerationTool.LimitsOfOlderStore(LodGenerationTool.SteppedRatios(.1f, 3, 4), 3, 2), Is.EqualTo(ratios).Within(1e-6f));
            var byHand = new[] { .4f, .3f, .1f, .05f };
            Assert.That(LodGenerationTool.LimitsOfOlderStore(byHand, 3, 3), Is.SameAs(byHand));
        }

        [Test]
        public void TheWordsOfARunNameItsLevels()
        {
            Assert.That(LodGenerationTool.LevelRange(1, 2), Is.EqualTo("LOD1–LOD2"));
            Assert.That(LodGenerationTool.LevelRange(3, 1), Is.EqualTo("LOD3"));
            Assert.That(LodGenerationTool.Replaced(new[] { 0, 1, 2, 3 }, 1, 2), Is.EqualTo("LOD1–LOD2"));
            Assert.That(LodGenerationTool.Replaced(new[] { 0, 1, 3 }, 1, 3), Is.EqualTo("LOD1, LOD3"));
            Assert.That(LodGenerationTool.Replaced(new[] { 0, 1 }, 2, 2), Is.Null);
            Assert.That(LodGenerationTool.Staying(new[] { 3 }), Does.StartWith("LOD3 belongs to the model and stays."));
            Assert.That(LodGenerationTool.Staying(new[] { 1, 2 }), Does.StartWith("LOD1–LOD2 belong to the model and stay."));
            Assert.That(LodGenerationTool.Staying(new[] { 1, 3 }), Does.StartWith("LOD1, LOD3 belong"));
            Assert.That(LodGenerationTool.Staying(new int[0]), Is.Null);
            Assert.That(LodGenerationTool.Renamed(new List<(string, string)> { ("Crate", "Crate_LOD0") }), Is.EqualTo("Renamed: Crate → Crate_LOD0"));
            Assert.That(LodGenerationTool.Renamed(new List<(string, string)>()), Is.Null);
        }

        [Test]
        public void LimitsMovedByHandAreToldFromTheOnesTheSliderSets()
        {
            var ratios = LodGenerationTool.SteppedRatios(1, 3, 4);
            Assert.That(LodGenerationTool.Evenly(ratios, 1, 3, 4), Is.True);
            ratios[1] = .2f;
            Assert.That(LodGenerationTool.Evenly(ratios, 1, 3, 4), Is.False);
            Assert.That(LodGenerationTool.Evenly(ratios, 1, 3, 1), Is.True, "a level that is not made does not count");
        }

        (LodGenerationTool tool, UvToolContext context) CreateToolWithAuthoredLod1(out GameObject authored)
        {
            var (tool, context) = CreateToolWithSource();
            authored = CreateChild("Grid_LOD1");
            authored.AddComponent<MeshFilter>().sharedMesh = CreateGrid();
            context.LodGroup.SetLODs(new[]
            {
                new LOD(.5f, new[] { context.MeshEntries[0].renderer }),
                new LOD(.1f, new Renderer[] { authored.AddComponent<MeshRenderer>() })
            });
            context.Refresh(context.LodGroup);
            return (tool, context);
        }

        // The model's own levels 0 to count - 1, each a grid under its own name.
        (LodGenerationTool tool, UvToolContext context) CreateToolWithAuthoredLevels(int count)
        {
            var (tool, context) = CreateToolWithSource();
            var lods = new List<LOD> { new LOD(.5f, new[] { context.MeshEntries[0].renderer }) };
            for (int lod = 1; lod < count; lod++)
            {
                var child = CreateChild("Grid_LOD" + lod);
                child.AddComponent<MeshFilter>().sharedMesh = CreateGrid();
                lods.Add(new LOD(.5f / (1 << lod), new Renderer[] { child.AddComponent<MeshRenderer>() }));
            }
            context.LodGroup.SetLODs(lods.ToArray());
            context.Refresh(context.LodGroup);
            tool.ReadGroup();
            return (tool, context);
        }

        (LodGenerationTool tool, UvToolContext context) CreateToolWithSource()
        {
            var child = CreateChild("Grid_LOD0");
            child.AddComponent<MeshFilter>().sharedMesh = CreateGrid();
            var renderer = child.AddComponent<MeshRenderer>();
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(0.5f, new[] { renderer }) });
            var context = new UvToolContext();
            context.Refresh(group);
            var tool = new LodGenerationTool();
            tool.OnActivate(context, null);
            return (tool, context);
        }

        // A lighter level by hand: the source's first share of triangles (the baseline counts triangles only).
        Mesh FirstTriangles(Mesh source, float share)
        {
            var copy = Object.Instantiate(source);
            var triangles = source.triangles;
            int keep = Mathf.RoundToInt(triangles.Length / 3 * share) * 3;
            copy.triangles = triangles[..keep];
            meshes.Add(copy);
            return copy;
        }

        Mesh CreateGrid()
        {
            const int size = 20;
            var vertices = new Vector3[(size + 1) * (size + 1)];
            var uv = new Vector2[vertices.Length];
            var triangles = new int[size * size * 6];
            for (int y = 0; y <= size; y++)
                for (int x = 0; x <= size; x++)
                {
                    int index = y * (size + 1) + x;
                    vertices[index] = new Vector3((float)x / size, 0f, (float)y / size);
                    uv[index] = new Vector2((float)x / size, (float)y / size);
                }
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    int vertex = y * (size + 1) + x;
                    int index = (y * size + x) * 6;
                    triangles[index] = vertex;
                    triangles[index + 1] = vertex + size + 1;
                    triangles[index + 2] = vertex + 1;
                    triangles[index + 3] = vertex + 1;
                    triangles[index + 4] = vertex + size + 1;
                    triangles[index + 5] = vertex + size + 2;
                }
            var mesh = new Mesh { name = "Grid", vertices = vertices, triangles = triangles, uv2 = uv };
            meshes.Add(mesh);
            return mesh;
        }

        int[] GeneratedTriangleCounts(UvToolContext context)
        {
            var lods = context.LodGroup.GetLODs();
            var counts = new int[lods.Length];
            for (int i = 0; i < lods.Length; i++)
            {
                Assert.That(lods[i].renderers, Has.Length.EqualTo(1));
                var mesh = lods[i].renderers[0].GetComponent<MeshFilter>().sharedMesh;
                if (!meshes.Contains(mesh)) meshes.Add(mesh);
                counts[i] = mesh.triangles.Length / 3;
            }
            return counts;
        }

        static void SetField(LodGenerationTool tool, string name, object value)
            => typeof(LodGenerationTool).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)
                .SetValue(tool, value);

        static (int sourceTris, int startLod, float lastRatio) GetGenerationBaseline(LodGenerationTool tool)
        {
            var args = new object[] { 0, 0, 0f };
            typeof(LodGenerationTool).GetMethod("GetGenerationBaseline", BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(tool, args);
            return ((int)args[0], (int)args[1], (float)args[2]);
        }

        static void Generate(LodGenerationTool tool, int startLod)
        {
            Undo.IncrementCurrentGroup();
            var job = tool.GenerateJob(startLod);
            Assert.That(job, Is.Not.Null);
            Assert.That(LodCoreGenerateTests.RunToEnd(job), Is.EqualTo(UiJobOutcome.Done));
        }

        GameObject CreateChild(string name)
        {
            var child = new GameObject(name);
            child.transform.SetParent(root.transform);
            return child;
        }

        // The helpers below are internal to the editor assembly, so the test
        // assembly reaches them through reflection like the other suites here.
        static void NormalizeSingleLodTransitionForGeneration(List<LOD> lods, int startLod)
        {
            var method = typeof(LodGenerationTool).GetMethod(
                "NormalizeSingleLodTransitionForGeneration",
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(method,
                "LodGenerationTool should expose the LOD0 transition normalization as a static helper");

            method.Invoke(null, new object[] { lods, startLod });
        }

        static List<(GameObject go, int lodIndex)> FindLodSiblings(GameObject go)
        {
            var method = typeof(LodGenerationTool).GetMethod(
                "FindLodSiblings", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(method, "LodGenerationTool should expose FindLodSiblings as a static helper");

            object result = method.Invoke(null, new object[] { go });
            if (result == null) return null;

            var siblings = new List<(GameObject go, int lodIndex)>();
            foreach (object item in (IEnumerable)result)
            {
                var type = item.GetType();
                siblings.Add((
                    (GameObject)type.GetField("Item1").GetValue(item),
                    (int)type.GetField("Item2").GetValue(item)));
            }
            return siblings;
        }
    }
}
