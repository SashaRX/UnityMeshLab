using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
{
    public sealed class ProbeDraftSceneTests
    {
        Scene a, b;
        string folder;
        LightProbesTool tool;
        bool active;
        string previousPreferences;
        string PreferencesKey => MeshLabWindowPreferences.Key("LightProbes");

        string PathA => folder + "/A.unity";
        string PathB => folder + "/B.unity";
        string FirstPath => folder + "/First.unity";
        string JsonB => ProbeDraft.PathFor(ProbeDraft.Folder, PathB);

        [SetUp]
        public void SetUp()
        {
            previousPreferences = EditorPrefs.HasKey(PreferencesKey) ? EditorPrefs.GetString(PreferencesKey) : null;
            string name = "MeshLabProbeScenes_" + System.Guid.NewGuid().ToString("N");
            folder = "Assets/" + name;
            AssetDatabase.CreateFolder("Assets", name);
            // The test runner's own scene is untitled, and the editor holds one untitled scene at a time:
            // A replaces it and is saved before B is added.
            a = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Assert.IsTrue(EditorSceneManager.SaveScene(a, PathA));
            b = NewUntitled();
            Activate(b);
            tool = new LightProbesTool();
            tool.OnActivate(null, null);
            active = true;
        }

        [TearDown]
        public void TearDown()
        {
            if (active)
                tool.OnDeactivate();
            active = false;
            // What a test left going behind the tab (a check, the watch over bakes and the scene) ends with the window.
            tool.OnWindowClosing();
            if (previousPreferences == null) EditorPrefs.DeleteKey(PreferencesKey);
            else EditorPrefs.SetString(PreferencesKey, previousPreferences);
            // Closes A and B, whichever are still open: the last open scene cannot be closed, only replaced.
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            // A read ahead the tab began may still hold the draft's file open: deleting it meanwhile fails on Windows.
            Assert.IsTrue(System.Threading.Tasks.Task.WaitAll(ProbeDraft.ReadsAheadRunning(), System.TimeSpan.FromSeconds(10)), "a read ahead of a draft did not end");
            string jsonA = ProbeDraft.PathFor(ProbeDraft.Folder, PathA);
            if (File.Exists(jsonA)) File.Delete(jsonA);
            if (File.Exists(JsonB)) File.Delete(JsonB);
            string firstJson = ProbeDraft.PathFor(ProbeDraft.Folder, FirstPath);
            if (File.Exists(firstJson)) File.Delete(firstJson);
            foreach (string scene in new[] { PathA, PathB, FirstPath })
            {
                string areasFile = ProbeDraft.PathFor(ProbeAreaSet.Folder, scene);
                if (File.Exists(areasFile)) File.Delete(areasFile);
                ProbeAreasLostTests.DeleteLocalFiles(scene);
            }
            if (Directory.Exists(ProbeDraft.Folder))
                foreach (string json in new[] { JsonB, firstJson })
                    foreach (var recovery in Directory.GetFiles(ProbeDraft.Folder, Path.GetFileName(json) + ".*.incoming.json"))
                        File.Delete(recovery);
            AssetDatabase.DeleteAsset(folder);
        }

        static Scene NewUntitled() => EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);

        // SetActiveScene answers false for the scene that is active already, as a scene just added is.
        static void Activate(Scene scene)
        {
            if (SceneManager.GetActiveScene() != scene)
                Assert.IsTrue(SceneManager.SetActiveScene(scene));
            Assert.AreEqual(scene, SceneManager.GetActiveScene());
        }

        ProbeDraft Select(Scene scene)
        {
            Activate(scene);
            // The same synchronization the tab performs at the start of its window draw.
            return tool.ReplaceDraft(SceneManager.GetActiveScene());
        }

        static ProbeRunResult Calculation(params Vector3[] positions)
        {
            var result = new ProbeRunResult();
            foreach (var position in positions)
                result.Candidates.Add(new ProbeCandidate { position = position, status = ProbeCandidateStatus.Accepted });
            return result;
        }

        void CheckWarning(bool expected)
        {
            Assert.AreEqual(expected, tool.ResultNotTaken, "Draft warning");
            Assert.AreEqual(expected, NextWords().Contains("Take Result"), NextWords());
            StringAssert.DoesNotContain("Take Result", tool.StatusText, "Said once, by the line with the button");
        }

        // The "Next:" line as the tab's header reads it.
        string NextWords()
        {
            CallTool("ReadNext");
            return ReadToolField<string>("nextWords") ?? "";
        }

        [Test]
        public void UndoAndRedoTakingBAfterAChangeTheWarningAndKeepManualEdits()
        {
            var draft = Select(b);
            var first = Calculation(Vector3.zero, Vector3.right, Vector3.forward);
            tool.SetRunOutcome(b, first, 1, false, null);
            tool.TakeResultIntoDraft();
            Undo.FlushUndoRecordObjects();
            draft.Move(new[] { 0 }, Vector3.up);
            draft.TogglePin(new[] { 1 });
            CheckWarning(false);

            var second = Calculation(Vector3.zero, Vector3.right, Vector3.left);
            tool.SetRunOutcome(b, second, 1, false, null);
            CheckWarning(true);
            Undo.IncrementCurrentGroup();
            tool.TakeResultIntoDraft();
            Undo.FlushUndoRecordObjects();

            void CheckDraft(string id, Vector3 generated, bool warning)
            {
                Assert.AreEqual(id, draft.takenResultId);
                CollectionAssert.AreEqual(new[] { Vector3.up, Vector3.right, generated }, draft.probes.Select(p => p.position));
                Assert.AreEqual(ProbeDraftOrigin.Moved, draft.probes[0].origin);
                Assert.AreEqual(Vector3.zero, draft.probes[0].generatedAt);
                Assert.IsTrue(draft.probes[1].pinned);
                CheckWarning(warning);
            }

            CheckDraft(second.Id, Vector3.left, false);
            Undo.PerformUndo();
            CheckDraft(first.Id, Vector3.forward, true);
            Undo.PerformRedo();
            CheckDraft(second.Id, Vector3.left, false);
        }

        // One calculation of the rooms and the open space after them: Take Result brings both halves, each replacing its own.
        [Test]
        public void ACalculationOfRoomsAndOpenSpaceGoesIntoTheDraftAsBothHalves()
        {
            var draft = Select(b);
            ProbeRunResult Both(Vector3 room, Vector3 open)
            {
                var rooms = new ProbeRunResult();
                rooms.Candidates.Add(new ProbeCandidate { position = room, status = ProbeCandidateStatus.Accepted, purpose = ProbeCandidatePurpose.Corner, zone = "Area_Test" });
                var openSpace = new ProbeRunResult { Outdoor = new ProbeOutdoorRun { Settings = new ProbeOutdoorSettings() } };
                openSpace.Candidates.Add(new ProbeCandidate { position = open, status = ProbeCandidateStatus.Accepted, purpose = ProbeCandidatePurpose.OutdoorLow });
                return rooms.WithOpenSpace(openSpace);
            }

            var first = Both(Vector3.zero, Vector3.right * 10f);
            tool.SetRunOutcome(b, first, 1, false, null);
            tool.TakeResultIntoDraft();
            CollectionAssert.AreEquivalent(new[] { Vector3.zero, Vector3.right * 10f }, draft.probes.Select(p => p.position));
            Assert.AreEqual(first.Id, draft.takenResultId);
            Assert.IsTrue(draft.probes.Any(p => ProbeDraft.OfOpenSpace(p.purpose, p.zone)));

            var second = Both(Vector3.forward, Vector3.left * 10f);
            tool.SetRunOutcome(b, second, 1, false, null);
            tool.TakeResultIntoDraft();
            CollectionAssert.AreEquivalent(new[] { Vector3.forward, Vector3.left * 10f }, draft.probes.Select(p => p.position));
            Assert.AreEqual(second.Id, draft.takenResultId);
        }

        // A calculation started over a result not taken yet and then cancelled, or that gave nothing, leaves that result.
        [TestCase(true, false)]
        [TestCase(false, false)]
        [TestCase(false, true)]
        public void ACalculationThatGivesNothingLeavesTheResultFromBefore(bool cancelled, bool failed)
        {
            Select(b);
            var first = Calculation(Vector3.zero, Vector3.right);
            tool.SetRunOutcome(b, first, 1, false, null);
            // The draft is empty: its panel has nothing to warn of, the "Next:" line says what to do.
            StringAssert.Contains("Take Result", NextWords());

            CallTool("PutResultAside", b, null);
            Assert.IsNull(ReadToolField<ProbeRunResult>("result"), "the run's own result takes its place");
            tool.SetRunOutcome(b, cancelled ? Calculation(Vector3.up) : null, 1, cancelled, failed ? "No ground" : null);

            Assert.AreSame(first, ReadToolField<ProbeRunResult>("result"));
            StringAssert.Contains("from before stands", tool.StatusText);
            if (failed) StringAssert.Contains("No ground", tool.StatusText);
            StringAssert.Contains("Take Result", NextWords());
            Assert.IsNull(ReadToolField<object>("before"));
        }

        // That a result is not kept yet stands in the "Next:" line, with its button: the line over it says how the
        // calculation went, and says it alone.
        [Test]
        public void ThatAResultIsNotKeptYetIsSaidOnce()
        {
            Select(b);
            tool.SetRunOutcome(b, Calculation(Vector3.zero), 1, false, null);
            Assert.AreEqual("1 probe in 1.0 s.", tool.StatusText);
            StringAssert.Contains("Until then they are not kept", NextWords());
            CallTool("SetStatus", "Report saved: Library/report.txt", false);
            Assert.AreEqual("Report saved: Library/report.txt", tool.StatusText);
        }

        // With no one room ticked the group holds the whole level, the open ground too: "Interior" would misname it.
        [Test]
        public void AGroupOfTheWholeLevelIsNotNamedAfterItsRooms()
        {
            Select(b);
            Assert.AreEqual("LightProbes", CallTool("DefaultGroupName"));
        }

        // The hierarchy was read by a calculation and gave no room, and the geometry is not asked: Calculate takes the open
        // ground alone. That is said where the rooms are listed, so the result leaves the list its place under it.
        [Test]
        public void TheResultTakesThePaneAloneOnlyWhileCalculateFindsRooms()
        {
            Select(b);
            Assert.IsEmpty(tool.ReadZones(inGui: false));
            var state = ReadToolField<object>("state");
            var geometry = state.GetType().GetField("roomsFromGeometry");
            bool NoRoomNeeded() => (bool)typeof(LightProbesTool).GetProperty("NoRoomNeeded", Private).GetValue(tool);

            geometry.SetValue(state, true);
            Assert.IsTrue(NoRoomNeeded());
            geometry.SetValue(state, false);
            var set = tool.Areas();
            set.TakeStructureByDefault();
            Assert.IsTrue(NoRoomNeeded(), "The hierarchy's rooms are still to be read");
            set.structureTickPending = false;
            Assert.IsTrue(LightProbesTool.StructureRoomsTaken(set), "Its switch stays on");
            Assert.IsFalse(NoRoomNeeded());
        }

        // The editor's own events of a write are waited for: the result the draft was taken from stands, as do the rooms
        // found with it, whether the write makes the group or fills it again. A wall moved after it still counts.
        [UnityTest]
        public IEnumerator AWriteToAGroupLeavesTheResultUpToDate()
        {
            var wall = new GameObject("Wall", typeof(BoxCollider));
            SceneManager.MoveGameObjectToScene(wall, b);
            var draft = Select(b);
            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
            draft = Select(b);
            // What was made and saved above is told before the result stands.
            for (int i = 0; i < EventFrames; i++) yield return null;
            var result = Calculation(Vector3.zero, Vector3.right);
            tool.SetRunOutcome(b, result, 1, false, null);
            tool.TakeResultIntoDraft();
            // The panel names a new group as it draws; here nothing is drawn.
            SetToolField("newGroupName", "Probes");
            var read = new ProbeRunResult();
            SetToolField("spaceRead", read);
            SetToolField("spaceReadScene", b);

            CallTool("WriteDraft");
            Assert.IsNotNull(draft.writeTarget, ReadToolField<string>("draftMessage"));
            for (int i = 0; i < EventFrames; i++) yield return null;
            Assert.IsFalse(ReadToolField<bool>("sceneChanged"), "A new group");
            Assert.AreSame(read, ReadToolField<ProbeRunResult>("spaceRead"));

            draft.Move(new[] { 0 }, Vector3.up);
            tool.DraftChanged();
            CallTool("WriteDraft");
            for (int i = 0; i < EventFrames; i++) yield return null;
            Assert.IsFalse(ReadToolField<bool>("sceneChanged"), "The group written again");
            StringAssert.DoesNotContain("scene changed", tool.StatusText);

            Undo.RecordObject(wall.transform, "Move the wall");
            wall.transform.position = Vector3.forward;
            Undo.FlushUndoRecordObjects();
            double deadline = EditorApplication.timeSinceStartup + 10;
            while (!ReadToolField<bool>("sceneChanged") && EditorApplication.timeSinceStartup < deadline) yield return null;
            Assert.IsTrue(ReadToolField<bool>("sceneChanged"), "A wall moved");
            Assert.IsNull(ReadToolField<ProbeRunResult>("spaceRead"));
            Assert.AreEqual("2 probes in 1.0 s. The scene changed. Calculate again before taking the result into the draft.", tool.StatusText,
                "One order, not two");
        }

        // The editor tells of its changes a frame after them: a few more than it needs.
        const int EventFrames = 5;

        [Test]
        public void ANewResultTakesThePlaceOfTheOneFromBefore()
        {
            Select(b);
            tool.SetRunOutcome(b, Calculation(Vector3.zero), 1, false, null);
            CallTool("PutResultAside", b, null);
            var second = Calculation(Vector3.up);
            tool.SetRunOutcome(b, second, 1, false, null);
            Assert.AreSame(second, ReadToolField<ProbeRunResult>("result"));
            Assert.IsNull(ReadToolField<object>("before"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void GroupReplacementAndUndoRestoreTheRightWarning(bool fromFinding)
        {
            var draft = Select(b);
            var result = Calculation(Vector3.right);
            tool.SetRunOutcome(b, result, 1, false, null);
            tool.TakeResultIntoDraft();
            Undo.FlushUndoRecordObjects();

            var group = new GameObject("Source").AddComponent<LightProbeGroup>();
            try
            {
                group.probePositions = new[] { Vector3.forward };
                Undo.IncrementCurrentGroup();
                if (fromFinding)
                    tool.TakeFinding(new BakedProbeCheck.Finding { group = group, position = Vector3.forward }, (title, message, ok, cancel) => true);
                else
                    tool.LoadGroup(group);
                Undo.FlushUndoRecordObjects();
                Assert.AreEqual(ProbeDraftOrigin.Imported, draft.probes.Single().origin);
                CheckWarning(true);
                Undo.PerformUndo();
                Assert.AreEqual(result.Id, draft.takenResultId);
                Assert.AreEqual(Vector3.right, draft.probes.Single().position);
                CheckWarning(false);
                Undo.PerformRedo();
                Assert.AreEqual(Vector3.forward, draft.probes.Single().position);
                CheckWarning(true);
            }
            finally { Object.DestroyImmediate(group.gameObject); }
        }

        // The rooms a check of the bake files its probes under: of every open scene, each by its own areas, read in steps, and
        // with an object destroyed on the way no room.
        [Test]
        public void TheRoomsOfTheBakedProbesAreReadInStepsFromEveryOpenScene()
        {
            void Room(Scene scene, string name, Vector3 at)
            {
                var room = GameObject.CreatePrimitive(PrimitiveType.Cube);
                room.name = name;
                room.transform.position = at;
                SceneManager.MoveGameObjectToScene(room, scene);
            }
            Activate(b);
            tool.Areas().areas.Add(new ProbeArea { kind = ProbeAreaKind.Rooms, namePrefix = "ProbeRoom_" });
            CallTool("AreasChanged", "Add an area");
            Room(b, "ProbeRoom_Here", Vector3.zero);
            Room(b, "ProbeRoom_Gone", Vector3.right * 9f);
            Room(b, "Crate", Vector3.right * 3f);
            Room(a, "ProbeRoom_NotByItsAreas", Vector3.right * 6f);

            List<(BakedProbeCheck.Room room, Bounds bounds)> rooms = null;
            using (var steps = (IEnumerator<float>)CallTool("BakedRoomsSteps", (System.Action<List<(BakedProbeCheck.Room room, Bounds bounds)>>)(read => rooms = read)))
            {
                float last = 0f;
                while (steps.MoveNext())
                {
                    last = steps.Current;
                    if (last > .9f && GameObject.Find("ProbeRoom_Gone") is GameObject gone)
                        Object.DestroyImmediate(gone);
                }
                Assert.That(last, Is.InRange(0f, 1.0001f));
            }
            CollectionAssert.AreEqual(new[] { "ProbeRoom_Here" }, rooms.Select(entry => entry.room.label));
            Assert.AreEqual("ProbeRoom_Here", BakedProbeCheck.RoomAt(Vector3.zero, rooms).label);
        }

        // A dark probe the draft holds already is selected in it: the draft keeps what it knows of every probe. One it does not
        // hold replaces the draft by its group only when the user says so.
        [Test]
        public void ADarkProbeTheDraftHoldsIsSelectedInItAndAnotherAsksBeforeReplacingTheDraft()
        {
            var draft = Select(b);
            var result = Calculation(Vector3.right);
            tool.SetRunOutcome(b, result, 1, false, null);
            tool.TakeResultIntoDraft();
            var group = new GameObject("Source").AddComponent<LightProbeGroup>();
            try
            {
                group.probePositions = new[] { Vector3.right, Vector3.forward };
                bool asked = false;
                tool.TakeFinding(new BakedProbeCheck.Finding { group = group, position = Vector3.right }, (title, message, ok, cancel) => { asked = true; return true; });
                Assert.IsFalse(asked, "The draft holds the probe: nothing to replace");
                Assert.AreEqual(ProbeDraftOrigin.Generated, draft.probes.Single().origin);
                Assert.AreEqual(result.Id, draft.takenResultId);

                tool.TakeFinding(new BakedProbeCheck.Finding { group = group, position = Vector3.forward }, (title, message, ok, cancel) => { asked = true; return false; });
                Assert.IsTrue(asked);
                Assert.AreEqual(ProbeDraftOrigin.Generated, draft.probes.Single().origin, "Declined: the draft stays");

                tool.LoadGroupAsked(group, (title, message, ok, cancel) => false);
                Assert.AreEqual(1, draft.probes.Count, "Declined: the draft stays");
                tool.LoadGroupAsked(group, (title, message, ok, cancel) => true);
                Assert.AreEqual(2, draft.probes.Count);
                Assert.IsTrue(draft.probes.All(probe => probe.origin == ProbeDraftOrigin.Imported));
            }
            finally { Object.DestroyImmediate(group.gameObject); }
        }

        // The rows' look at many findings at once answers as the click's own look at one does: a probe still in its group, one
        // gone from it, a group gone and a group of another scene.
        [Test]
        public void TheRowsOfDarkProbesKnowWhichOnesTheDraftCanTake()
        {
            Select(b);
            var group = Group("Source", Vector3.right);
            group.transform.position = Vector3.up;
            group.transform.localScale = Vector3.one * 2f;
            group.probePositions = new[] { Vector3.right, Vector3.forward };
            var other = Group("Elsewhere", Vector3.right);
            SceneManager.MoveGameObjectToScene(other.gameObject, a);
            var gone = Group("Gone", Vector3.right);
            BakedProbeCheck.Finding Finding(LightProbeGroup of, Vector3 at) => new BakedProbeCheck.Finding { group = of, position = at };
            var rows = new List<BakedProbeCheck.Finding>
            {
                Finding(group, new Vector3(2f, 1f, 0f)), Finding(group, new Vector3(0f, 1f, 2f)), Finding(group, Vector3.right),
                Finding(other, Vector3.right), Finding(gone, Vector3.right), Finding(null, Vector3.right),
            };
            Object.DestroyImmediate(gone.gameObject);

            var takeable = tool.Takeable(rows);
            CollectionAssert.AreEquivalent(rows.Take(2), takeable);
            foreach (var finding in rows)
                Assert.AreEqual((bool)CallTool("CanTakeFinding", finding), takeable.Contains(finding));
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        System.WeakReference[] TakeCalculation()
        {
            var value = Calculation(Vector3.right);
            var rooms = ProbeTestGeometry.Rooms(Matrix4x4.identity);
            var triangles = rooms.Triangles;
            var cancel = System.Threading.CancellationToken.None;
            var settings = ProbeSpaceSettings.Prone();
            settings.CellSize = .2f;
            value.Analysis = ProbeSpaceAnalysis.Run(triangles, rooms.Sources, triangles, new[] { "Area_A" }, rooms.WorldBounds(.3f), settings, cancel);
            value.Geometry = new ProbeGeometryIndex(triangles, cancel);
            value.Colliders = new ProbeColliderCapture.Result { Triangles = triangles };
            tool.SetRunOutcome(b, value, 1, false, null);
            tool.TakeResultIntoDraft();
            Undo.FlushUndoRecordObjects();
            // As once the Debug fold's layer of the air was drawn.
            SetToolField("airOf", value);
            return new[] { new System.WeakReference(value), new System.WeakReference(value.Analysis),
                new System.WeakReference(value.Geometry), new System.WeakReference(value.Colliders) };
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DroppingATakenCalculationReleasesIt(bool changeScene)
        {
            var draft = Select(b);
            var previous = TakeCalculation();
            if (changeScene)
                Select(a);
            else
                tool.SetRunOutcome(b, null, 1, true, null);
            System.GC.Collect();
            System.GC.WaitForPendingFinalizers();
            System.GC.Collect();
            Assert.IsFalse(previous.Any(reference => reference.IsAlive), "The live tool or draft still owns data from the discarded result.");
            Assert.AreEqual(Vector3.right, draft.probes.Single().position);
            CheckWarning(false);
            System.GC.KeepAlive(tool);
        }

        [Test]
        public void ReloadedDraftKeepsEditsAndCannotMatchANewCalculationWithIdenticalProbes()
        {
            var draft = Select(a);
            var result = Calculation(Vector3.right);
            tool.SetRunOutcome(a, result, 1, false, null);
            tool.TakeResultIntoDraft();
            draft.Move(new[] { 0 }, Vector3.up);
            draft.TogglePin(new[] { 0 });
            tool.DraftChanged();
            tool.OnDeactivate();
            active = false;
            tool.OnWindowClosing();
            Assert.IsTrue(draft == null, "The draft goes with the window, and is read from its file by the next one");
            tool = new LightProbesTool();
            tool.OnActivate(null, null);
            active = true;
            draft = Select(a);
            Assert.AreEqual(result.Id, draft.takenResultId);
            Assert.AreEqual(Vector3.right + Vector3.up, draft.probes.Single().position);
            Assert.IsTrue(draft.probes[0].pinned);
            CheckWarning(false);
            tool.SetRunOutcome(a, Calculation(Vector3.right), 1, false, null);
            CheckWarning(true);
        }

        // The draft by the common measure, against what the last calculation measured its own whole set against: a job of the
        // tab, also where the rooms' own check of the draft has nothing to go by (a result without the rooms' analysis).
        [Test]
        public void TheDraftIsMeasuredAgainstWhatTheCalculationsWholeSetWas()
        {
            Assume.That(UiJob.BusyReason, Is.Null, "No other operation holds the progress strip");
            const System.Reflection.BindingFlags own = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var measured = typeof(LightProbesTool).GetField("draftQuality", own);
            var updateIssues = typeof(LightProbesTool).GetMethod("UpdateIssues", own);
            var measureDraft = typeof(LightProbesTool).GetMethod("MeasureDraft", own);
            Assert.IsNotNull(measured);
            Assert.IsNotNull(updateIssues);
            Assert.IsNotNull(measureDraft);

            var draft = Select(b);
            var rendered = new ProbeTestGeometry(Matrix4x4.identity);
            int wall = rendered.Source("", true, "Wall", 6f, .2f);
            rendered.Box(new Vector3(-.1f, -1f, -5f), new Vector3(.1f, 4f, 5f), wall);
            var settings = new ProbeLayoutSettings();
            var result = Calculation();
            result.Quality = new ProbeQualityReport { Probes = 9, Players = 2 };
            result.QualityCheck = new ProbeQualityCheck
            {
                Receivers = new[]
                {
                    new ProbeReceiver { position = new Vector3(-1.5f, 1f, 0f), zone = "left" },
                    new ProbeReceiver { position = new Vector3(20f, 1f, 0f), zone = "far" },
                },
                Geometry = rendered.Build(), Sources = rendered.Sources, Settings = settings, Barrier = ProbeQuality.Barrier(rendered.Sources, settings),
            };
            tool.SetRunOutcome(b, result, 1, false, null);
            foreach (var position in new[] { new Vector3(-1f, 0f, -2f), new Vector3(-1f, 0f, 2f), new Vector3(-1f, 3f, 0f), new Vector3(-4f, 1f, 0f) })
                draft.Add(position, "Room");
            tool.DraftChanged();
            // As the panel's draw before the button is pressed.
            updateIssues.Invoke(tool, null);
            Assert.IsNull(measured.GetValue(tool));

            measureDraft.Invoke(tool, null);
            var job = UiJob.Current;
            Assert.IsNotNull(job, "the measure is a job of the tab");
            CollisionGenerateJobTests.Pump(job);

            var quality = (ProbeQualityReport)measured.GetValue(tool);
            Assert.IsNotNull(quality);
            Assert.AreEqual(4, quality.Probes);
            Assert.AreEqual(2, quality.Players);
            Assert.AreEqual(1, quality.PlayersOutside, "the far one");
            Assert.AreEqual(0, quality.PlayersLeaking, "the near one is inside its own side's probes");
            // Drawn again with the draft as it was: the measure stays. After an edit it was of other probes.
            updateIssues.Invoke(tool, null);
            Assert.AreSame(quality, measured.GetValue(tool));
            draft.Add(new Vector3(3f, 1f, 0f), "Room");
            tool.DraftChanged();
            updateIssues.Invoke(tool, null);
            Assert.IsNull(measured.GetValue(tool));
        }

        // The rooms' own check of the draft, as a job: the report is what the measure in one call gives, and one of a draft edited
        // while it was measured is not taken.
        [TestCase(false)]
        [TestCase(true)]
        public void TheDraftsCoverageIsMeasuredInAJob(bool edited)
        {
            Assume.That(UiJob.BusyReason, Is.Null, "No other operation holds the progress strip");
            var draft = Select(b);
            var rooms = ProbeTestGeometry.Rooms(Matrix4x4.identity);
            var value = Calculation();
            var none = System.Threading.CancellationToken.None;
            value.Analysis = ProbeSpaceAnalysis.Run(rooms.Triangles, rooms.Sources, rooms.Triangles, new[] { "Area_A" }, rooms.WorldBounds(.3f), ProbeSpaceSettings.Prone(), none);
            value.Geometry = new ProbeGeometryIndex(rooms.Triangles, none);
            value.Sources = rooms.Sources;
            tool.SetRunOutcome(b, value, 1, false, null);
            foreach (var position in new[] { new Vector3(.5f, .3f, .5f), new Vector3(3f, .3f, .5f), new Vector3(.5f, .3f, 2.5f), new Vector3(1.5f, 2.2f, 1.5f), new Vector3(3f, 2.2f, 2.5f) })
                draft.Add(position, "Area_A");
            tool.DraftChanged();
            CallTool("UpdateIssues");
            var expected = ProbeLayout.Measure(value.Analysis, value.Geometry, value.Sources, ProbeDraftChecks.AsCandidates(draft.probes, value.Candidates),
                new ProbeLayoutSettings { GlassIsolates = value.GlassIsolates }, Lightmapping.Tetrahedralize);
            Assert.IsNotEmpty(expected.Points, "the fixture");

            CallTool("MeasureDraft");
            var job = UiJob.Current;
            Assert.IsNotNull(job, "the measure is a job of the tab");
            Assert.IsNull(ReadToolField<object>("draftReport"), "nothing is measured in the button");
            if (edited)
            {
                draft.Add(Vector3.one, "Area_A");
                tool.DraftChanged();
            }
            CollisionGenerateJobTests.Pump(job);
            var report = ReadToolField<ProbeLayoutReport>("draftReport");
            if (edited)
            {
                Assert.IsNull(report, "of the probes as they were");
                return;
            }
            Assert.AreEqual(expected.Tetrahedra, report.Tetrahedra);
            Assert.AreEqual(expected.EdgesThroughWalls, report.EdgesThroughWalls);
            Assert.AreEqual(expected.Outside, report.Outside);
            CollectionAssert.AreEqual(expected.Edges, report.Edges);
            CollectionAssert.AreEqual(expected.Points.Select(point => (point.position, point.inside, point.leak)),
                report.Points.Select(point => (point.position, point.inside, point.leak)));
            Assert.IsNotNull(ReadToolField<object>("draftProblems"));
        }

        // After a bake: the draft refined in one job of the tab from the bake's measurement the tab holds (here one written by
        // hand: no bake in a test). A dark probe moves toward the lit one next to it, the redundant one goes; asked again of
        // the same bake, nothing is taken twice.
        [Test]
        public void TheDraftIsRefinedFromTheBakesMeasurementInOneJob()
        {
            Assume.That(UiJob.BusyReason, Is.Null, "No other operation holds the progress strip");
            const System.Reflection.BindingFlags own = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var prediction = typeof(LightProbesTool).GetField("prediction", own);
            var darkOnes = typeof(LightProbesTool).GetField("predictionDark", own);
            var darkKinds = typeof(LightProbesTool).GetField("predictionDarkKinds", own);
            var refined = typeof(LightProbesTool).GetField("refined", own);
            var refine = typeof(LightProbesTool).GetMethod("RefineFromBake", own);
            Assert.IsNotNull(prediction);
            Assert.IsNotNull(darkOnes);
            Assert.IsNotNull(darkKinds);
            Assert.IsNotNull(refined);
            Assert.IsNotNull(refine);

            var draft = Select(b);
            var positions = new[] { new Vector3(0f, 1f, 0f), new Vector3(2f, 1f, 0f), new Vector3(0f, 1f, 3f), new Vector3(6f, 1f, 0f), new Vector3(8f, 1f, 0f) };
            var measurement = new ProbeBakedPrediction.Measurement
            {
                neighbours = positions.Select(_ => new System.Collections.Generic.List<int>()).ToArray(),
            };
            for (int i = 0; i < positions.Length; i++)
            {
                draft.probes.Add(new ProbeDraftEntry { position = positions[i], generatedAt = positions[i], origin = ProbeDraftOrigin.Generated, zone = "Room" });
                // Told by the others with an error of a half: neither redundant nor missing a probe. The fourth is redundant.
                measurement.probes.Add(new ProbeBakedPrediction.Probe { index = i, position = positions[i], light = 1f, error = i == 3 ? .01f : .5f });
            }
            foreach (var (from, to) in new[] { (0, 1), (0, 2), (1, 2), (1, 3), (3, 4) })
            {
                measurement.neighbours[from].Add(to);
                measurement.neighbours[to].Add(from);
            }
            tool.DraftChanged();
            prediction.SetValue(tool, measurement);
            darkOnes.SetValue(tool, new System.Collections.Generic.HashSet<int> { 0 });
            darkKinds.SetValue(tool, new System.Collections.Generic.Dictionary<int, BakedProbeCheck.Darkness> { [0] = BakedProbeCheck.Darkness.Black });

            refine.Invoke(tool, null);
            var job = UiJob.Current;
            Assert.IsNotNull(job, "the refinement is a job of the tab");
            CollisionGenerateJobTests.Pump(job);

            Assert.AreEqual(4, draft.probes.Count, "the redundant probe is out");
            Assert.IsFalse(draft.probes.Any(probe => probe.position == positions[3]));
            var moved = draft.probes.Single(probe => probe.origin == ProbeDraftOrigin.Moved);
            // No geometry in the scene: the first place on the way to the nearer lit probe is free.
            Assert.That((moved.position - new Vector3(.25f, 1f, 0f)).magnitude, Is.LessThan(1e-4f));
            Assert.AreEqual(ProbeBakedRefine.MovedReason, moved.reason);
            Assert.AreEqual(measurement.id, draft.predictionId);
            StringAssert.Contains("1 dark probe moved toward the light", (string)refined.GetValue(tool));
            StringAssert.Contains("1 unneeded probe taken out", (string)refined.GetValue(tool));

            refine.Invoke(tool, null);
            job = UiJob.Current;
            Assert.IsNotNull(job);
            CollisionGenerateJobTests.Pump(job);
            Assert.AreEqual(4, draft.probes.Count);
            Assert.AreEqual("The bake asks for no change of the draft.", (string)refined.GetValue(tool));
        }

        // Each yield is advanced explicitly so these edits occur in the exact window under review, independently of the
        // editor's frame budget. The real planning iterator and draft mutations are used throughout.
        [TestCase(1)]
        [TestCase(2)]
        public void AnEditInEitherInitialRefinementSliceDropsTheOldBeforeMeasure(int slice)
        {
            PrepareRefinement(out var draft);
            bool edited = false;
            ProbeBakedRefine.Outcome? done = null;
            using (var steps = RefinementSteps(draft, () => edited = true, value => done = value))
            {
                for (int i = 0; i < slice; i++)
                    Assert.IsTrue(steps.MoveNext());
                var manual = new Vector3(20f, 1f, 0f);
                draft.Add(manual, "Room");
                tool.DraftChanged();
                Drain(steps);
                Assert.IsTrue(edited, "the before report belonged to the earlier version of the draft");
                Assert.IsTrue(done.HasValue && done.Value.Changed);
                Assert.IsTrue(draft.probes.Single(probe => probe.position == manual).pinned, "the new plan must keep the user's edit");
            }
        }

        [TestCase(1, false)]
        [TestCase(2, false)]
        [TestCase(1, true)]
        [TestCase(2, true)]
        public void ClearingOrReplacingTheDraftInAnInitialSliceStopsRefinement(int slice, bool replaceDraft)
        {
            PrepareRefinement(out var draft);
            string unchanged = EditorJsonUtility.ToJson(draft);
            ProbeBakedRefine.Outcome? done = null;
            using (var steps = RefinementSteps(draft, () => Assert.Fail("no before comparison should be used"), value => done = value))
            {
                for (int i = 0; i < slice; i++)
                    Assert.IsTrue(steps.MoveNext());
                if (replaceDraft)
                    Select(a);
                else
                    CallTool("ClearPrediction");
                Assert.DoesNotThrow(() => Drain(steps), "cleared findings and a replaced draft must not be dereferenced after a yield");
            }
            Assert.IsFalse(done.HasValue);
            Assert.AreEqual(unchanged, EditorJsonUtility.ToJson(draft));
            Assert.IsFalse(tool.HasBakedFindings);
            if (replaceDraft)
                Assert.IsEmpty(Select(a).probes);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ADraftEditIsCheckedBeforeTheNextPlanningSliceReadsItsIndices(bool pin)
        {
            PrepareRefinement(out var draft, 0, 4);
            ProbeBakedRefine.Outcome? done = null;
            using (var steps = RefinementSteps(draft, () => { }, value => done = value))
            {
                Assert.IsTrue(steps.MoveNext()); // before judging
                Assert.IsTrue(steps.MoveNext()); // before capturing draft indices
                Assert.IsTrue(steps.MoveNext()); // the first dark probe was planned
                Assert.That(steps.Current, Is.GreaterThan(.1f).And.LessThan(.9f));
                if (pin)
                    draft.TogglePin(new[] { 4 });
                else
                    draft.Remove(new[] { 1 }); // the cached draftAt[4] is now out of range
                tool.DraftChanged();
                string edited = EditorJsonUtility.ToJson(draft);
                Assert.DoesNotThrow(() => Drain(steps));
                Assert.IsFalse(done.HasValue, "a partial plan made for another draft version must not be applied");
                Assert.AreEqual(edited, EditorJsonUtility.ToJson(draft));
                StringAssert.Contains("changed while its refinement was planned", ReadToolField<string>("draftMessage"));
            }
        }

        [Test]
        public void ReplacingTheMeasurementBetweenPlanningSlicesDiscardsThePlan()
        {
            PrepareRefinement(out var draft, 0, 4);
            string unchanged = EditorJsonUtility.ToJson(draft);
            ProbeBakedRefine.Outcome? done = null;
            using (var steps = RefinementSteps(draft, () => { }, value => done = value))
            {
                for (int i = 0; i < 3; i++)
                    Assert.IsTrue(steps.MoveNext());
                SetToolField("prediction", new ProbeBakedPrediction.Measurement());
                Assert.DoesNotThrow(() => Drain(steps));
            }
            Assert.IsFalse(done.HasValue);
            Assert.AreEqual(unchanged, EditorJsonUtility.ToJson(draft));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ClearRejectsTheOldMeasurementsCompletionButAcceptsANewRun(bool failed)
        {
            PrepareRefinement(out _);
            var old = FinishedPredictionRun();
            CallTool("ClearPrediction");
            CallTool("PredictionMeasured", old, failed ? UiJobOutcome.Failed : UiJobOutcome.Done,
                failed ? new System.InvalidOperationException("the discarded run failed") : null);
            // The same guarded entry is used by RefineSteps when it measured the bake as its first phase.
            CallTool("TakePrediction", old);
            Assert.IsFalse(tool.HasBakedFindings, "the completed run restored the cleared prediction");
            Assert.IsNull(ReadToolField<object>("predictionDarkKinds"));
            Assert.IsNull(ReadToolField<string>("bakedError"), "a cleared run must not publish its late error either");

            var fresh = FinishedPredictionRun();
            CallTool("PredictionMeasured", fresh, UiJobOutcome.Done, null);
            Assert.IsTrue(tool.HasBakedFindings, "Clear must not prevent a later measurement from being accepted");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ResetAfterApplyingRefinementDoesNotRepublishItOrUndoTheAppliedChange(bool newBake)
        {
            Assume.That(UiJob.BusyReason, Is.Null, "No other operation holds the progress strip");
            PrepareRefinement(out var draft);
            CallTool("RefineFromBake");
            var job = UiJob.Current;
            Assert.IsNotNull(job);
            bool reset = false;
            string applied = null;
            var field = typeof(UiJob).GetField("steps", Private);
            var steps = (IEnumerator<float>)field.GetValue(job);
            field.SetValue(job, Interleave(steps, progress =>
            {
                if (progress < 1f || reset)
                    return;
                reset = true;
                applied = EditorJsonUtility.ToJson(draft);
                if (newBake)
                    tool.OnBaked();
                else
                    CallTool("ClearPrediction");
            }));
            CollisionGenerateJobTests.Pump(job);
            Assert.IsTrue(reset, "the context must be dropped after Apply, while the job is still running");
            Assert.AreEqual(4, draft.probes.Count);
            Assert.AreEqual(1, draft.probes.Count(probe => probe.origin == ProbeDraftOrigin.Moved));
            Assert.AreEqual(applied, EditorJsonUtility.ToJson(draft), "a completed draft change remains available to Undo");
            Assert.IsNull(ReadToolField<string>("refined"));
            Assert.IsNull(ReadToolField<object>("refinedBefore"));
            Assert.IsNull(ReadToolField<object>("refinedAfter"));
            Assert.IsFalse(tool.HasBakedFindings);
        }

        // Refined, a draft without the baked probes would take the missing ones alone; written to the baked group it would put
        // those few in place of the whole of it.
        [TestCase(true)]
        [TestCase(false)]
        public void ADraftWithoutTheBakedProbesIsNotRefined(bool empty)
        {
            Assume.That(UiJob.BusyReason, Is.Null, "No other operation holds the progress strip");
            PrepareRefinement(out var draft);
            draft.probes.Clear();
            if (!empty)
                for (int i = 0; i < 3; i++)
                    draft.Add(new Vector3(40f + 2f * i, 1f, 0f), "Another group's room");
            tool.DraftChanged();
            string unchanged = EditorJsonUtility.ToJson(draft);

            CallTool("RefineFromBake");

            Assert.IsNull(UiJob.Current, "no job is started");
            StringAssert.StartsWith(empty ? "The draft is empty" : "The draft is not the group that was baked", ReadToolField<string>("bakedError"));
            Assert.AreEqual(unchanged, EditorJsonUtility.ToJson(draft));
        }

        // The draft is held behind another tab: a refinement going when the tab is left is done there, as every tab's work is.
        [Test]
        public void ARefinementGoesOnWhenTheTabIsLeft()
        {
            Assume.That(UiJob.BusyReason, Is.Null, "No other operation holds the progress strip");
            PrepareRefinement(out var draft);
            CallTool("RefineFromBake");
            var job = UiJob.Current;
            Assert.IsNotNull(job);
            tool.OnDeactivate();
            active = false;
            CollisionGenerateJobTests.Pump(job);
            Assert.IsNotNull(ReadToolField<string>("refined"));
            Assert.IsNull(ReadToolField<string>("bakedError"));
            Assert.AreEqual(1, draft.probes.Count(probe => probe.origin == ProbeDraftOrigin.Moved));

            tool.OnActivate(null, null);
            active = true;
            Assert.AreSame(draft, Select(b));
            Assert.IsNotNull(ReadToolField<string>("refined"), "The return to the tab shows what was done");
        }

        // A draft put away before its refinement (its scene closed meanwhile) is not changed, and that is said.
        [Test]
        public void ADraftPutAwayBeforeItsRefinementIsSaid()
        {
            Assume.That(UiJob.BusyReason, Is.Null, "No other operation holds the progress strip");
            PrepareRefinement(out var draft);
            CallTool("RefineFromBake");
            var job = UiJob.Current;
            Assert.IsNotNull(job);
            SetToolField("draft", null);
            try { CollisionGenerateJobTests.Pump(job); }
            finally { SetToolField("draft", draft); }
            StringAssert.Contains("nothing was changed", ReadToolField<string>("bakedError"));
            Assert.IsNull(ReadToolField<string>("refined"));
        }

        // Clear says that Undo brings the probes back: also after another tab was shown, and while it is.
        [TestCase(false)]
        [TestCase(true)]
        public void UndoBringsAClearedDraftBackAfterTheTabWasLeft(bool returned)
        {
            var draft = Select(a);
            draft.Add(Vector3.right, "Room");
            tool.DraftChanged();
            Undo.IncrementCurrentGroup();
            Undo.RecordObject(draft, "Clear the probe draft");
            draft.Clear();
            tool.DraftChanged();
            Undo.FlushUndoRecordObjects();
            LeaveTheTab(returned);

            Undo.PerformUndo();
            Assert.IsTrue(tool.TakeUndo(), "The step was the draft's");
            Assert.AreSame(draft, Select(a));
            Assert.AreEqual(Vector3.right, draft.probes.Single().position);

            if (active)
                tool.OnDeactivate();
            active = false;
            tool.OnWindowClosing();
            Assert.IsTrue(draft == null, "The draft goes with the window");
        }

        // Ctrl+Z after something else was moved: what was measured of the draft, its checks and its message are of its version.
        [Test]
        public void AnUndoOfSomethingElseLeavesTheDraftAsItWasMeasured()
        {
            var draft = Select(b);
            var lamp = new GameObject("Lamp");
            draft.Add(Vector3.right, "Room");
            Undo.IncrementCurrentGroup();
            Undo.RecordObject(draft, "Add a probe");
            draft.Add(Vector3.left, "Room");
            tool.DraftChanged();
            EndClick();
            Undo.RecordObject(lamp.transform, "Move the lamp");
            lamp.transform.position = Vector3.up;
            EndClick();
            CallTool("UpdateIssues");
            var quality = new ProbeQualityReport();
            SetToolField("draftQuality", quality);
            int version = draft.version;

            Undo.PerformUndo();
            Assert.AreEqual(Vector3.zero, lamp.transform.position);
            Assert.AreEqual(version, draft.version, "the lamp's step");
            Assert.IsFalse(tool.TakeUndo(), "the lamp's step is the model's, not the draft's");
            CallTool("UpdateIssues");
            Assert.AreSame(quality, ReadToolField<object>("draftQuality"));

            Undo.PerformUndo();
            Assert.AreEqual(1, draft.probes.Count);
            Assert.Greater(draft.version, version, "the draft's step");
            Assert.IsTrue(tool.TakeUndo(), "the window hears of the step the tab followed first");
            Assert.IsFalse(tool.TakeUndo(), "answered once a step");
            CallTool("UpdateIssues");
            Assert.IsNull(ReadToolField<object>("draftQuality"));
        }

        // A step of the group alone, made before the draft held its probes: the draft is as it was, the group is not.
        [Test]
        public void AnUndoOfTheGroupAloneLeavesTheDraftToBeWritten()
        {
            var draft = Select(b);
            var group = Group("Edited by hand", Vector3.right);
            Undo.IncrementCurrentGroup();
            Undo.RecordObject(group, "Edit the group");
            group.probePositions = new[] { Vector3.up };
            EndClick();
            draft.Import(group);
            CallTool("DraftIsWritten");
            int version = draft.version;

            Undo.PerformUndo();
            CollectionAssert.AreEqual(new[] { Vector3.right }, group.probePositions);
            Assert.AreEqual(version, draft.version, "the group's step");
            Assert.IsTrue((bool)CallTool("DraftUnwritten"), "the group holds other probes now");
            Undo.PerformRedo();
            Assert.IsFalse((bool)CallTool("DraftUnwritten"), "and the draft's again");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void UndoBringsADeletedAreaBackAfterTheTabWasLeft(bool returned)
        {
            Select(b);
            tool.Areas().areas.Add(new ProbeArea { name = "Market" });
            CallTool("AreasChanged", "Add an area");
            Undo.IncrementCurrentGroup();
            tool.Areas().areas.Clear();
            CallTool("AreasChanged", "Delete an area");
            LeaveTheTab(returned);

            Undo.PerformUndo();
            Assert.IsTrue(tool.TakeUndo(), "The step was the areas'");
            Assert.AreEqual("Market", tool.Areas().areas.Single().name);
        }

        // "Save the scene to keep them", says the Areas step of a scene never saved: they are in the file with the save, also when
        // the tab is not drawn after it.
        [TestCase(false)]
        [TestCase(true)]
        public void TheAreasOfASceneNeverSavedAreKeptWithItsFirstSave(bool leaveTab)
        {
            Select(b);
            tool.Areas().areas.Add(new ProbeArea { name = "Market" });
            CallTool("AreasChanged", "Add an area");
            if (leaveTab)
                LeaveTheTab(false);
            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
            Assert.AreEqual("Market", ProbeAreaSet.Load(PathB).areas.Single().name);
        }

        // The file held by another program: an edit neither throws out of the tab's drawing nor is lost.
        [TestCase(false)]
        [TestCase(true)]
        public void AreasWhoseFileCannotBeWrittenAreWrittenByALaterTry(bool closeTheWindow)
        {
            Select(a);
            string file = ProbeDraft.PathFor(ProbeAreaSet.Folder, PathA);
            var areas = tool.Areas();
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("The areas of .* were not saved"));
            // A folder in the file's place.
            Directory.CreateDirectory(file);
            try
            {
                areas.areas.Add(new ProbeArea { name = "Market" });
                CallTool("AreasChanged", "Add an area");
                StringAssert.Contains("were not saved", ReadToolField<string>("status"));
                areas.areas.Add(new ProbeArea { name = "Yard" });
                CallTool("AreasChanged", "Add an area");
                // Another scene and back: the edits wait in memory, not in the file.
                Select(b);
                tool.Areas();
                Select(a);
                CollectionAssert.AreEqual(new[] { "Market", "Yard" }, tool.Areas().areas.Select(area => area.name));
            }
            finally { Directory.Delete(file); }

            if (closeTheWindow)
            {
                LeaveTheTab(false);
                tool.OnWindowClosing();
            }
            else
            {
                SetToolField("areasRetryAt", 0.0);
                CallTool("RetryAreas");
                StringAssert.DoesNotContain("were not saved", ReadToolField<string>("status"));
            }
            CollectionAssert.AreEqual(new[] { "Market", "Yard" }, ProbeAreaSet.Load(PathA).areas.Select(area => area.name));
        }

        void LeaveTheTab(bool andReturn)
        {
            tool.OnDeactivate();
            active = false;
            if (!andReturn)
                return;
            tool.OnActivate(null, null);
            active = true;
        }

        [TestCase(-1)]
        [TestCase(0)]
        [TestCase(1)]
        public void RefinementComparesOnlyTheDraftVersionsItChanged(int editStage)
        {
            Assume.That(UiJob.BusyReason, Is.Null, "No other operation holds the progress strip");
            PrepareRefinement(out var draft);
            var geometry = new ProbeTestGeometry(Matrix4x4.identity);
            var settings = new ProbeLayoutSettings();
            var result = Calculation();
            result.QualityCheck = new ProbeQualityCheck
            {
                Receivers = System.Array.Empty<ProbeReceiver>(), Geometry = geometry.Build(), Sources = geometry.Sources,
                Settings = settings, Barrier = ProbeQuality.Barrier(geometry.Sources, settings),
            };
            tool.SetRunOutcome(b, result, 1, false, null);
            CallTool("RefineFromBake");
            var job = UiJob.Current;
            Assert.IsNotNull(job);
            bool edited = false;
            if (editStage >= 0)
            {
                string phase = editStage == 1 ? "The draft after the refinement: the places and the objects" : "The draft after the refinement: Unity joins the probes";
                InsertBeforePhase(job, phase, () =>
                {
                    edited = true;
                    draft.Add(new Vector3(20f, 1f, 0f), "Room");
                    tool.DraftChanged();
                });
            }
            CollisionGenerateJobTests.Pump(job);
            Assert.AreEqual(editStage >= 0, edited);
            Assert.AreEqual(edited ? 5 : 4, draft.probes.Count, "four probes after refinement, then the user's addition when requested");
            StringAssert.Contains("1 unneeded probe taken out", ReadToolField<string>("refined"));
            var before = ReadToolField<ProbeQualityReport>("refinedBefore");
            var after = ReadToolField<ProbeQualityReport>("refinedAfter");
            if (edited)
            {
                Assert.IsNull(before, "the comparison must not mix the refinement with a later edit");
                Assert.IsNull(after);
            }
            else
            {
                Assert.IsNotNull(before, "the unchanged job must still publish its quality comparison");
                Assert.IsNotNull(after);
                Assert.AreEqual(5, before.Probes);
                Assert.AreEqual(4, after.Probes);
            }
        }

        [Test]
        public void RefinementKeepsPinnedProbesAndOneUndoRestoresMovesDeletionsGapsAndHistory()
        {
            Assume.That(UiJob.BusyReason, Is.Null, "No other operation holds the progress strip");
            var measurement = PrepareRefinement(out var draft, 0, 2);
            draft.probes[2].pinned = true; // a pinned dark probe
            draft.probes[4].pinned = true;
            measurement.probes[4].error = .01f; // a pinned redundant probe
            CallTool("JudgePrediction");
            var gap = new ProbeBakedPrediction.Gap { from = 1, to = 4, at = new Vector3(12f, 1f, 0f), length = 6f };
            SetToolField("gaps", new List<ProbeBakedPrediction.Gap> { gap });
            string before = EditorJsonUtility.ToJson(draft);
            Undo.IncrementCurrentGroup();
            CallTool("RefineFromBake");
            CollisionGenerateJobTests.Pump(UiJob.Current);
            Undo.FlushUndoRecordObjects();
            string after = EditorJsonUtility.ToJson(draft);
            Assert.AreNotEqual(before, after);
            Assert.AreEqual(5, draft.probes.Count, "one redundant probe out, one pinned gap probe in");
            Assert.IsTrue(draft.probes.Single(probe => probe.position == measurement.probes[2].position).pinned);
            Assert.IsTrue(draft.probes.Single(probe => probe.position == measurement.probes[4].position).pinned);
            Assert.IsTrue(draft.probes.Single(probe => probe.position == gap.at).pinned);
            Assert.AreEqual(1, draft.probes.Count(probe => probe.origin == ProbeDraftOrigin.Moved));
            Assert.AreEqual(measurement.id, draft.predictionId);
            CollectionAssert.Contains(draft.predictionTakenOut, 0);
            CollectionAssert.Contains(draft.predictionTakenOut, 3);
            CollectionAssert.Contains(draft.predictionAddedGaps, ProbeBakedRefine.GapKey(measurement, gap));
            Undo.PerformUndo();
            Assert.AreEqual(before, EditorJsonUtility.ToJson(draft), "one Undo restores the entire serialized draft, including its measurement history");
            Undo.PerformRedo();
            Assert.AreEqual(after, EditorJsonUtility.ToJson(draft));
        }

        [TestCase("pinned")]
        [TestCase("missing")]
        [TestCase("moving centre")]
        [TestCase("another room")]
        public void EmptyRefinementStopsNextForUnchangeableRedundantProbes(string protection)
        {
            PrepareNextRefinement(out var draft);
            ProtectNextFinding(draft, protection);
            string before = EditorJsonUtility.ToJson(draft);
            int version = draft.version;
            Assert.AreEqual(LightProbesNext.Kind.Refine, NextForCheckedBake(draft));

            var outcome = RunRefinementSteps(draft);

            Assert.IsFalse(outcome.Changed);
            Assert.AreEqual(before, EditorJsonUtility.ToJson(draft), "an empty Apply must not change probes or measurement history");
            Assert.AreEqual(version, draft.version, "an empty Apply is not a draft edit");
            Assert.AreEqual(LightProbesNext.Kind.None, NextForCheckedBake(draft));
            object remembered = ReadToolField<object>("emptyRefinement");
            Assert.IsNotNull(remembered);
            for (int layout = 0; layout < 10; layout++)
            {
                CallTool("ReadNext");
                Assert.AreEqual(0, CallTool("RefinementFindings"));
                Assert.AreSame(remembered, ReadToolField<object>("emptyRefinement"), "Layout reuses the completed plan's answer");
            }
            Assert.AreNotEqual(LightProbesNext.Kind.Write, ReadToolField<LightProbesNext.Kind>("next"), "no-op does not mark a written draft unwritten");
        }

        [TestCase("pinned")]
        [TestCase("missing")]
        [TestCase("moving centre")]
        public void EditingTheDraftRestoresNextAndAnApplicableRefinement(string protection)
        {
            var measurement = PrepareNextRefinement(out var draft);
            ProtectNextFinding(draft, protection);
            Assert.IsFalse(RunRefinementSteps(draft).Changed);
            Assert.AreEqual(0, CallTool("RefinementFindings"));

            if (protection == "pinned")
                draft.TogglePin(new[] { 3 });
            else if (protection == "missing")
            {
                int added = draft.Add(measurement.probes[3].position, null);
                draft.TogglePin(new[] { added });
            }
            else
                draft.Move(new[] { 3 }, Vector3.right * .05f);
            // Versioned draft operations invalidate the memo even before the tab receives its notification.
            Assert.AreEqual(LightProbesNext.Kind.Refine, NextForCheckedBake(draft));
            tool.DraftChanged();
            CallTool("ReadNext");
            Assert.AreEqual(LightProbesNext.Kind.Write, ReadToolField<LightProbesNext.Kind>("next"), "the existing write-first priority stays conservative");

            Assert.AreEqual(1, RunRefinementSteps(draft).redundant);
            Assert.IsNull(ReadToolField<object>("emptyRefinement"), "a nonempty plan must not dismiss the hint");
        }

        [Test]
        public void ChangingTheRoomRestoresNextForAnApplicableFinding()
        {
            PrepareNextRefinement(out var draft);
            ProtectNextFinding(draft, "another room");
            Assert.IsFalse(RunRefinementSteps(draft).Changed);
            Assert.AreEqual(LightProbesNext.Kind.None, NextForCheckedBake(draft));

            SetToolField("gapRoom", new BakedProbeCheck.Room(2, "The finding's room"));

            Assert.AreEqual(LightProbesNext.Kind.Refine, NextForCheckedBake(draft));
            Assert.AreEqual(1, RunRefinementSteps(draft).redundant);
        }

        [Test]
        public void ChangingTheThresholdRestoresNextWithoutReplacingTheMeasurement()
        {
            var measurement = PrepareNextRefinement(out var draft);
            measurement.probes[1].error = .075f;
            ProtectNextFinding(draft, "pinned");
            Assert.IsFalse(RunRefinementSteps(draft).Changed);
            Assert.AreEqual(0, CallTool("RefinementFindings"));

            SetNextThreshold("predictRedundant", .1f);

            Assert.AreEqual(LightProbesNext.Kind.Refine, NextForCheckedBake(draft), "even before the next judgement of the same measurement");
            Assert.AreEqual(1, RunRefinementSteps(draft).redundant, "the newly eligible probe can be removed");
            Assert.AreSame(measurement, ReadToolField<ProbeBakedPrediction.Measurement>("prediction"));
            Assert.IsTrue(draft.probes.Any(probe => probe.pinned), "the original protected finding stays");
        }

        [Test]
        public void ANewMeasurementWithTheSameProbeCountRestoresNext()
        {
            var original = PrepareNextRefinement(out var draft);
            ProtectNextFinding(draft, "pinned");
            Assert.IsFalse(RunRefinementSteps(draft).Changed);
            Assert.AreEqual(0, CallTool("RefinementFindings"));
            var fresh = new ProbeBakedPrediction.Measurement { neighbours = original.neighbours };
            foreach (var probe in original.probes)
                fresh.probes.Add(new ProbeBakedPrediction.Probe
                {
                    index = probe.index, position = probe.position, light = probe.light,
                    error = probe.index == 1 ? .01f : probe.error,
                });
            SetToolField("prediction", fresh);
            CallTool("JudgePrediction");

            Assert.AreEqual(original.probes.Count, fresh.probes.Count);
            Assert.AreEqual(LightProbesNext.Kind.Refine, NextForCheckedBake(draft));
            Assert.AreEqual(1, RunRefinementSteps(draft).redundant);
        }

        [Test]
        public void NewGapsRestoreNextAndAreApplied()
        {
            PrepareNextRefinement(out var draft);
            ProtectNextFinding(draft, "pinned");
            Assert.IsFalse(RunRefinementSteps(draft).Changed);
            Assert.AreEqual(0, CallTool("RefinementFindings"));
            var gap = new ProbeBakedPrediction.Gap { from = 1, to = 4, at = new Vector3(12f, 1f, 0f), length = 6f };
            SetToolField("gaps", new List<ProbeBakedPrediction.Gap> { gap });

            Assert.AreEqual(LightProbesNext.Kind.Refine, NextForCheckedBake(draft));
            Assert.AreEqual(1, RunRefinementSteps(draft).added);
            Assert.IsTrue(draft.probes.Any(probe => probe.position == gap.at));
        }

        [Test]
        public void DarkProbesLeftAndFilledGapsDoNotKeepSuggestingRefine()
        {
            var measurement = PrepareNextRefinement(out var draft);
            measurement.probes[3].error = .5f;
            measurement.neighbours[0].Clear();
            SetToolField("predictionDark", new HashSet<int> { 0 });
            SetToolField("predictionDarkKinds", new Dictionary<int, BakedProbeCheck.Darkness> { [0] = BakedProbeCheck.Darkness.Black });
            SetToolField("dark", new List<BakedProbeCheck.Finding> { new BakedProbeCheck.Finding { index = 0, kind = BakedProbeCheck.Darkness.Black } });
            CallTool("JudgePrediction");
            SetToolField("gaps", new List<ProbeBakedPrediction.Gap>
            {
                new ProbeBakedPrediction.Gap { from = 1, to = 4, at = draft.probes[1].position },
            });
            Assert.AreEqual(LightProbesNext.Kind.Refine, NextForCheckedBake(draft));

            var outcome = RunRefinementSteps(draft);

            Assert.IsFalse(outcome.Changed);
            Assert.AreEqual(1, outcome.left);
            StringAssert.Contains("stayed", outcome.Summary());
            Assert.AreEqual(LightProbesNext.Kind.None, NextForCheckedBake(draft));
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void AbandonedRefinementDoesNotDismissNext(int slices)
        {
            PrepareNextRefinement(out var draft);
            ProtectNextFinding(draft, "pinned");
            using (var steps = RefinementSteps(draft, () => { }, _ => Assert.Fail("Apply must not run")))
                for (int slice = 0; slice < slices; slice++)
                    Assert.IsTrue(steps.MoveNext());

            Assert.IsNull(ReadToolField<object>("emptyRefinement"));
            Assert.AreEqual(LightProbesNext.Kind.Refine, NextForCheckedBake(draft));
        }

        [TestCase("threshold")]
        [TestCase("room")]
        [TestCase("scene")]
        public void AnInputChangeAfterPlanningCannotDismissNextForTheNewInputs(string change)
        {
            PrepareNextRefinement(out var draft);
            ProtectNextFinding(draft, "pinned");
            ProbeBakedRefine.Outcome? done = null;
            using (var steps = RefinementSteps(draft, () => { }, value => done = value))
            {
                Assert.IsTrue(steps.MoveNext()); // before judging
                Assert.IsTrue(steps.MoveNext()); // before planning
                Assert.IsTrue(steps.MoveNext()); // empty plan is ready, not applied yet
                if (change == "threshold")
                    SetNextThreshold("predictRedundant", .1f);
                else if (change == "room")
                    SetToolField("gapRoom", new BakedProbeCheck.Room(7, "A different room"));
                else
                    NotifyNextGeometryChange(new GameObject("A new refinement wall", typeof(BoxCollider)).transform);
                Drain(steps);
            }

            Assert.IsTrue(done.HasValue);
            Assert.IsFalse(done.Value.Changed);
            Assert.IsNull(ReadToolField<object>("emptyRefinement"));
            Assert.AreEqual(LightProbesNext.Kind.Refine, NextForCheckedBake(draft));
        }

        [TestCase("threshold")]
        [TestCase("room")]
        public void AFilterChangeWhilePlanningAppliesNoNonEmptyPlan(string change)
        {
            PrepareNextRefinement(out var draft);
            int version = draft.version;
            ProbeBakedRefine.Outcome? done = null;
            using (var steps = RefinementSteps(draft, () => { }, value => done = value))
            {
                Assert.IsTrue(steps.MoveNext()); // before judging
                Assert.IsTrue(steps.MoveNext()); // before planning
                Assert.IsTrue(steps.MoveNext()); // the plan, which would take out the redundant probe, is ready
                if (change == "threshold")
                    SetNextThreshold("predictRedundant", .1f);
                else
                    SetToolField("gapRoom", new BakedProbeCheck.Room(7, "A different room"));
                Drain(steps);
            }

            Assert.IsFalse(done.HasValue, "a plan made under other filters must not be applied");
            Assert.AreEqual(version, draft.version);
            Assert.IsNull(ReadToolField<object>("emptyRefinement"));
        }

        [Test]
        public void AThresholdAwaitingJudgementCannotBeRememberedAsAnEmptyRefinement()
        {
            var measurement = PrepareNextRefinement(out var draft);
            measurement.probes[1].error = .075f;
            ProtectNextFinding(draft, "pinned");
            ProbeBakedRefine.Outcome? done = null;
            using (var steps = RefinementSteps(draft, () => { }, value => done = value))
            {
                Assert.IsTrue(steps.MoveNext());
                Assert.IsTrue(steps.MoveNext()); // old thresholds judged, snapshot not captured yet
                SetNextThreshold("predictRedundant", .1f);
                Drain(steps);
            }

            Assert.IsTrue(done.HasValue);
            Assert.IsFalse(done.Value.Changed, "this plan used the verdicts judged before the slider change");
            Assert.IsNull(ReadToolField<object>("emptyRefinement"), "the new threshold still needs judgement");
            Assert.AreEqual(LightProbesNext.Kind.Refine, NextForCheckedBake(draft));
            Assert.AreEqual(1, RunRefinementSteps(draft).redundant, "the next refinement judges and applies the new threshold");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ClearingOrBakingDropsTheEmptyRefinement(bool newBake)
        {
            PrepareNextRefinement(out var draft);
            ProtectNextFinding(draft, "pinned");
            Assert.IsFalse(RunRefinementSteps(draft).Changed);
            Assert.IsNotNull(ReadToolField<object>("emptyRefinement"));

            if (newBake) tool.OnBaked();
            else CallTool("ClearPrediction");

            Assert.IsNull(ReadToolField<object>("emptyRefinement"));
            Assert.IsNull(ReadToolField<ProbeBakedPrediction.Measurement>("prediction"));
            var run = FinishedPredictionRun();
            CallTool("TakePrediction", run);
            Assert.IsNotNull(ReadToolField<ProbeBakedPrediction.Measurement>("prediction"));
            Assert.IsNull(ReadToolField<object>("emptyRefinement"), "a fresh measurement does not inherit the old no-op");
        }

        [Test]
        public void ReplacingTheDraftAtTheSameVersionDoesNotInheritAnEmptyRefinement()
        {
            var measurement = PrepareNextRefinement(out var original);
            ProtectNextFinding(original, "pinned");
            Assert.IsFalse(RunRefinementSteps(original).Changed);
            int version = original.version;
            var replacement = Object.Instantiate(original);
            replacement.probes[3].pinned = false;
            replacement.version = version;
            SetToolField("draft", replacement);
            try
            {
                Assert.AreSame(measurement, ReadToolField<ProbeBakedPrediction.Measurement>("prediction"));
                Assert.AreEqual(LightProbesNext.Kind.Refine, NextForCheckedBake(replacement));
                Assert.AreEqual(1, RunRefinementSteps(replacement).redundant);
            }
            finally
            {
                SetToolField("draft", original);
                Object.DestroyImmediate(replacement);
            }
        }

        [Test]
        public void EveryGeometryEditRestoresNextEvenWhenTheCalculationWasAlreadyStale()
        {
            PrepareNextRefinement(out var draft);
            ProtectNextFinding(draft, "pinned");
            var wall = new GameObject("Next refinement wall", typeof(BoxCollider));
            SetToolField("sceneChanged", true);
            for (int edit = 0; edit < 2; edit++)
            {
                Assert.IsFalse(RunRefinementSteps(draft).Changed);
                Assert.AreEqual(0, CallTool("RefinementFindings"));
                tool.OnHierarchyChanged();
                Assert.AreEqual(0, CallTool("RefinementFindings"), "unrelated background hierarchy notifications must not resurrect the loop");
                wall.transform.position += Vector3.right;
                NotifyNextGeometryChange(wall.transform);
                Assert.AreEqual(LightProbesNext.Kind.Refine, NextForCheckedBake(draft));
            }
        }

        [Test]
        public void UndoOfAGroupOnlyWriteStillRequestsWriteAndRestoresTheRefinementHint()
        {
            PrepareNextRefinement(out var draft);
            ProtectNextFinding(draft, "pinned");
            var original = new[] { new Vector3(20f, 1f, 0f) };
            var group = Group("Next group Undo", original[0]);
            draft.writeTarget = group;
            Assert.IsFalse(RunRefinementSteps(draft).Changed);
            Assert.AreEqual(0, CallTool("RefinementFindings"));
            string before = EditorJsonUtility.ToJson(draft);
            draft.Write(null, out _);
            CallTool("DraftIsWritten");
            EndClick();

            Undo.PerformUndo();

            Assert.AreEqual(before, EditorJsonUtility.ToJson(draft), "only the group's probes changed through Undo");
            CollectionAssert.AreEqual(original, group.probePositions);
            Assert.Greater((int)CallTool("RefinementFindings"), 0);
            CallTool("ReadNext");
            Assert.AreEqual(LightProbesNext.Kind.Write, ReadToolField<LightProbesNext.Kind>("next"));
            Undo.PerformRedo();
            CollectionAssert.AreEqual(draft.probes.Select(probe => probe.position), group.probePositions);
            CallTool("ReadNext");
            Assert.AreEqual(LightProbesNext.Kind.Bake, ReadToolField<LightProbesNext.Kind>("next"), "Redo wrote it again: the group holds the draft");
        }

        ProbeBakedPrediction.Measurement PrepareNextRefinement(out ProbeDraft draft)
        {
            var measurement = PrepareRefinement(out draft);
            SetToolField("predictionDark", new HashSet<int>());
            SetToolField("predictionDarkKinds", new Dictionary<int, BakedProbeCheck.Darkness>());
            SetToolField("dark", new List<BakedProbeCheck.Finding>());
            CallTool("JudgePrediction");
            CallTool("DraftIsWritten");
            return measurement;
        }

        void ProtectNextFinding(ProbeDraft draft, string protection)
        {
            if (protection == "pinned") draft.TogglePin(new[] { 3 });
            else if (protection == "missing") draft.Delete(new[] { 3 });
            else if (protection == "moving centre")
            {
                draft.probes[3].purpose = ProbeCandidatePurpose.MovingCentre;
                draft.probes[3].reason = "The centre of Door, a moving object lit by the probes";
                draft.version++;
            }
            else
            {
                ReadToolField<ProbeBakedPrediction.Measurement>("prediction").probes[3].room = new BakedProbeCheck.Room(2, "The finding's room");
                SetToolField("gapRoom", new BakedProbeCheck.Room(1, "The selected room"));
            }
        }

        // The headless fixture has no baked LightProbes asset. Use the real tab findings with the pure workflow's checked-bake
        // facts; ReadNext itself is also exercised above for no-op and Write/Undo behaviour, which need no baked asset.
        LightProbesNext.Kind NextForCheckedBake(ProbeDraft draft) => LightProbesNext.Of(new LightProbesNext.Facts
        {
            draftProbes = draft.probes.Count, baked = 5, darkLooked = true, interpolationMeasured = true,
            findings = (int)CallTool("RefinementFindings"),
        });

        ProbeBakedRefine.Outcome RunRefinementSteps(ProbeDraft draft)
        {
            ProbeBakedRefine.Outcome? done = null;
            using (var steps = RefinementSteps(draft, () => { }, value => done = value))
                Drain(steps);
            Assert.IsTrue(done.HasValue, "the real refinement iterator must reach Apply");
            return done.Value;
        }

        void SetNextThreshold(string name, float value)
        {
            var state = ReadToolField<object>("state");
            state.GetType().GetField(name).SetValue(state, value);
        }

        void NotifyNextGeometryChange(Component component)
        {
            var builder = new ObjectChangeEventStream.Builder(Unity.Collections.Allocator.Temp);
            try
            {
                var args = new ChangeGameObjectOrComponentPropertiesEventArgs(SessionIds.UnityId(component.SessionId()), component.gameObject.scene);
                builder.PushChangeGameObjectOrComponentPropertiesEvent(ref args);
                var stream = builder.ToStream(Unity.Collections.Allocator.Temp);
                try { CallTool("OnSceneChanged", stream); }
                finally { stream.Dispose(); }
            }
            finally { builder.Dispose(); }
        }

        const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

        T ReadToolField<T>(string name) => (T)typeof(LightProbesTool).GetField(name, Private).GetValue(tool);
        void SetToolField(string name, object value) => typeof(LightProbesTool).GetField(name, Private).SetValue(tool, value);
        object CallTool(string name, params object[] args) => typeof(LightProbesTool).GetMethod(name, Private).Invoke(tool, args);

        ProbeBakedPrediction.Measurement PrepareRefinement(out ProbeDraft draft, params int[] darkIndices)
        {
            draft = Select(b);
            var positions = new[] { new Vector3(0f, 1f, 0f), new Vector3(2f, 1f, 0f), new Vector3(0f, 2f, 3f), new Vector3(6f, 1f, 0f), new Vector3(8f, 0f, 0f) };
            var measurement = new ProbeBakedPrediction.Measurement { neighbours = positions.Select(_ => new List<int>()).ToArray() };
            for (int i = 0; i < positions.Length; i++)
            {
                draft.probes.Add(new ProbeDraftEntry { position = positions[i], generatedAt = positions[i], origin = ProbeDraftOrigin.Generated, zone = "Room" });
                measurement.probes.Add(new ProbeBakedPrediction.Probe { index = i, position = positions[i], light = 1f, error = i == 3 ? .01f : .5f });
            }
            foreach (var (from, to) in new[] { (0, 1), (0, 2), (1, 2), (1, 3), (3, 4) })
            {
                measurement.neighbours[from].Add(to);
                measurement.neighbours[to].Add(from);
            }
            if (darkIndices.Length == 0)
                darkIndices = new[] { 0 };
            SetToolField("prediction", measurement);
            SetToolField("predictionDark", new HashSet<int>(darkIndices));
            SetToolField("predictionDarkKinds", darkIndices.ToDictionary(index => index, _ => BakedProbeCheck.Darkness.Black));
            var state = ReadToolField<object>("state");
            state.GetType().GetField("predictRedundant").SetValue(state, ProbeBakedPrediction.RedundantError);
            state.GetType().GetField("predictUndersampled").SetValue(state, ProbeBakedPrediction.UndersampledError);
            state.GetType().GetField("predictGapLength").SetValue(state, ProbeBakedPrediction.GapLength);
            tool.DraftChanged();
            return measurement;
        }

        IEnumerator<float> RefinementSteps(ProbeDraft draft, System.Action edited, System.Action<ProbeBakedRefine.Outcome> take) =>
            (IEnumerator<float>)CallTool("RefineSteps", draft, draft.version, ReadToolField<int>("predictionGeneration"), null, null, edited, take);

        static void Drain(IEnumerator<float> steps)
        {
            int count = 0;
            while (steps.MoveNext())
                Assert.That(++count, Is.LessThan(100), "the small refinement must finish");
        }

        object FinishedPredictionRun()
        {
            var measuring = new ProbeBakedPrediction.Measuring(System.Array.Empty<Vector3>(), System.Array.Empty<UnityEngine.Rendering.SphericalHarmonicsL2>(), null,
                new HashSet<int>(), Lightmapping.Tetrahedralize);
            using (var steps = measuring.Steps())
                Drain(steps);
            var type = typeof(LightProbesTool).GetNestedType("PredictionRun", System.Reflection.BindingFlags.NonPublic);
            var run = System.Activator.CreateInstance(type, true);
            type.GetField("generation").SetValue(run, ReadToolField<int>("predictionGeneration"));
            type.GetField("dark").SetValue(run, new Dictionary<int, BakedProbeCheck.Darkness>());
            type.GetField("measuring").SetValue(run, measuring);
            return run;
        }

        static IEnumerator<float> Interleave(IEnumerator<float> steps, System.Action<float> afterSlice)
        {
            using (steps)
                while (steps.MoveNext())
                {
                    afterSlice(steps.Current);
                    yield return steps.Current;
                }
        }

        // A real main-thread job phase at the boundary under test, without timing a worker or changing production hooks.
        static void InsertBeforePhase(UiJob job, string phase, System.Action action)
        {
            var field = typeof(UiJob).GetField("stages", Private);
            var stages = (IList)field.GetValue(job);
            int index = Enumerable.Range(0, stages.Count).Single(i => (string)stages[i].GetType().GetField("phase", Private).GetValue(stages[i]) == phase);
            var interleave = new UiJob("A draft edit between the refinement's phases").AtOnce("Edit the draft", action);
            stages.Insert(index, ((IList)field.GetValue(interleave))[0]);
        }

        static System.Collections.Generic.IEnumerator<float> Forever()
        {
            while (true)
                yield return 0f;
        }

        [Test]
        public void ABakeStopsTheCheckOfTheBakedProbesAndNoOtherJobOfTheTab()
        {
            // Another job of the tab, started after a check left its bake handler behind: the bake's end is not its to stop.
            var other = new UiJob("Another job").InSlices("Waiting", Forever);
            var run = typeof(MeshLabTab).GetMethod("Run", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.IsTrue((bool)run.Invoke(tool, new object[] { other }));
            try
            {
                tool.OnBaked();
                other.Advance();
                Assert.IsTrue(other.IsRunning, "a bake stopped a job that is no check of the baked probes");
            }
            finally
            {
                other.Cancel();
                other.Advance();
            }
            Assert.IsFalse(other.IsRunning);

            UiJobOutcome? outcome = null;
            var check = new UiJob("A check of the bake").InSlices("Waiting", Forever).Then((ended, error) => outcome = ended);
            tool.StartBakeCheck(check, "not started");
            try
            {
                Assert.IsTrue(check.IsRunning);
                tool.OnBaked();
                check.Advance();
            }
            finally
            {
                check.Cancel();
                check.Advance();
            }
            Assert.AreEqual(UiJobOutcome.Cancelled, outcome);
            Assert.IsFalse(check.IsRunning);
        }

        [Test]
        public void ACheckOfTheBakedProbesGoesOnBehindAnotherTabAndStopsWithTheWindow()
        {
            UiJobOutcome? outcome = null;
            var check = new UiJob("A check of the bake").InSlices("Waiting", Forever).Then((ended, error) => outcome = ended);
            tool.StartBakeCheck(check, "not started");
            try
            {
                Assert.IsTrue(check.IsRunning);
                tool.OnDeactivate();
                active = false;
                check.Advance();
                Assert.IsTrue(check.IsRunning, "leaving the tab stopped its check");
                Assert.IsTrue(tool.Working, "the tab's button does not show the check that goes on behind another tab");

                tool.OnWindowClosing();
                check.Advance();
            }
            finally
            {
                check.Cancel();
                check.Advance();
            }
            Assert.AreEqual(UiJobOutcome.Cancelled, outcome, "a check went on after the window closed");
            Assert.IsFalse(tool.Working);
        }

        // A check of the baked probes that ran through, as its job hands the findings to the tab.
        void DarkProbesFound()
        {
            var found = new System.Collections.Generic.List<BakedProbeCheck.Finding> { new BakedProbeCheck.Finding { position = Vector3.up, reason = "black" } };
            typeof(LightProbesTool).GetMethod("DarkFound", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(tool, new object[] { found, UiJobOutcome.Done, null });
        }

        [Test]
        public void WhatACheckFoundBehindAnotherTabIsThereOnReturn()
        {
            tool.OnDeactivate();
            active = false;
            DarkProbesFound();

            tool.OnActivate(null, null);
            active = true;
            Assert.IsTrue(tool.HasBakedFindings, "the return to the tab dropped what its check found meanwhile");
        }

        [Test]
        public void WhatACheckFoundIsDroppedWhenAnotherSceneIsOpenOnReturn()
        {
            DarkProbesFound();
            Assert.IsTrue(tool.HasBakedFindings);
            tool.OnDeactivate();
            active = false;

            Activate(a);
            tool.OnActivate(null, null);
            active = true;
            Assert.IsFalse(tool.HasBakedFindings, "the findings of one scene's bake are shown on another scene");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CalculationStatusOnlyOffersAvailableActions(bool showInScene)
        {
            tool.OnDeactivate();
            active = false;
            tool.OnWindowClosing();
            EditorPrefs.SetString(PreferencesKey, showInScene ? "{\"showInScene\":true}" : "{\"showInScene\":false}");
            tool = new LightProbesTool();
            tool.OnActivate(null, null);
            active = true;
            Select(b).Add(Vector3.right, "Room");

            var partial = Calculation(Vector3.up);
            partial.Interrupted = true;
            tool.SetRunOutcome(b, partial, 1, true, null);
            StringAssert.Contains("Cancelled part-way", tool.StatusText);
            Assert.AreEqual(UiState.Warning, tool.StatusState, "a result stopped part-way is one to look at");
            StringAssert.DoesNotContain("shown", tool.StatusText);
            StringAssert.DoesNotContain("shows", tool.StatusText);
            CheckWarning(true);

            tool.SetRunOutcome(a, partial, 1, false, null);
            CheckWarning(false);
            tool.SetRunOutcome(b, Calculation(), 1, false, null);
            CheckWarning(false);
            tool.SetRunOutcome(b, new ProbeRunResult { Outdoor = new ProbeOutdoorRun() }, 1, false, null);
            CheckWarning(true); // An empty outdoor result can clear the previous lattice.
        }

        [Test]
        public void AColliderMovedBetweenClearanceBatchesBlocksTakingTheStaleResult()
        {
            var draft = Select(b);
            var from = new Vector3(4010f, 4020f, 4030f);
            var previous = Calculation(from + Vector3.left * 10f);
            previous.Outdoor = new ProbeOutdoorRun();
            previous.Candidates[0].purpose = ProbeCandidatePurpose.OutdoorLow;
            tool.SetRunOutcome(b, previous, 1, false, null);
            tool.TakeResultIntoDraft();
            var manual = from + Vector3.back * 10f;
            draft.Add(manual, "Room");
            var positions = draft.probes.Select(probe => probe.position).ToArray();
            int version = draft.version;

            var obstacle = new GameObject("Moving clearance obstacle");
            try
            {
                SceneManager.MoveGameObjectToScene(obstacle, b);
                obstacle.transform.position = from + Vector3.down * 10f;
                obstacle.AddComponent<BoxCollider>();
                var solid = ProbeRun.ColliderTest(b);
                var candidates = Enumerable.Range(0, ProbeOutdoorOptimizer.ClearBatchSize * 2)
                    .Select(i => new ProbeCandidate { position = from + Vector3.right * (i * 2f), purpose = ProbeCandidatePurpose.OutdoorLow }).ToList();
                int queries = 0;
                var optimizer = new ProbeOutdoorOptimizer(null, null, null, new ProbeOutdoorSettings(), null, null, System.Threading.CancellationToken.None)
                {
                    Solid = point => { queries++; return solid(point); },
                };
                using (var steps = optimizer.Clear(candidates).GetEnumerator())
                {
                    while (queries == 0)
                        Assert.IsTrue(steps.MoveNext());
                    Assert.Less(queries, candidates.Count, "paused while scanning the candidates");
                    Assert.IsFalse(solid(from));
                    obstacle.transform.position = from;
                    Physics.SyncTransforms();
                    Assert.IsTrue(solid(from), "the earlier free probe now overlaps the real collider");
                    Assert.IsTrue(ProbeSceneChanges.Matters(obstacle.transform));
                    // Set the flag that OnSceneChanged records, without depending on asynchronous editor event delivery.
                    var changed = typeof(LightProbesTool).GetField("sceneChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    Assert.IsNotNull(changed);
                    changed.SetValue(tool, true);
                    while (steps.MoveNext()) { }
                }

                Assert.AreEqual(from, candidates[0].position, "the completed scan does not revisit an earlier free probe");
                var stale = new ProbeRunResult { Outdoor = new ProbeOutdoorRun(), Candidates = candidates };
                tool.SetRunOutcome(b, stale, 1, false, null);
                CheckWarning(false);
                StringAssert.Contains("Calculate again", tool.StatusText);
                Assert.AreEqual(UiState.Stale, tool.StatusState, "a result of the scene as it was");
                tool.TakeResultIntoDraft();
                CollectionAssert.AreEqual(positions, draft.probes.Select(probe => probe.position));
                Assert.AreEqual(previous.Id, draft.takenResultId);
                Assert.AreEqual(version, draft.version, "reject before recording or applying a draft edit");

                // A new calculation starts with this flag reset, then clears against the current collider positions.
                typeof(LightProbesTool).GetField("sceneChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(tool, false);
                foreach (string _ in optimizer.Clear(candidates)) { }
                Assert.IsFalse(solid(candidates[0].position));
                var fresh = new ProbeRunResult { Outdoor = new ProbeOutdoorRun(), Candidates = candidates };
                tool.SetRunOutcome(b, fresh, 1, false, null);
                CheckWarning(true);
                StringAssert.DoesNotContain("Calculate again", tool.StatusText);
                Assert.AreEqual(UiState.Ok, tool.StatusState);
                tool.TakeResultIntoDraft();
                Assert.AreEqual(fresh.Id, draft.takenResultId);
                Assert.IsFalse(draft.probes.Any(probe => solid(probe.position)));
                Assert.IsTrue(draft.probes.Any(probe => probe.position == manual && probe.origin == ProbeDraftOrigin.Added));
                CheckWarning(false);
            }
            finally
            {
                Object.DestroyImmediate(obstacle);
            }
        }

        static LightProbeGroup Group(string name, Vector3 local)
        {
            var group = new GameObject(name).AddComponent<LightProbeGroup>();
            group.probePositions = new[] { local };
            return group;
        }

        static ProbeGroupInfo Info(LightProbeGroup group) =>
            new ProbeGroupInfo { group = group, positions = group.probePositions.Select(group.transform.TransformPoint).ToArray() };

        // Each simulated click is a separate editor undo group.
        static void EndClick()
        {
            Undo.FlushUndoRecordObjects();
            Undo.IncrementCurrentGroup();
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void EditGroupUndoRedoRestoresBothProbesAndWriteDestination(bool saved, bool writeAfterRedo)
        {
            var draft = Select(b);
            var first = Group("A", Vector3.right);
            var second = Group("B", Vector3.left);
            if (saved)
                Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));

            Undo.IncrementCurrentGroup();
            tool.EditGroup(Info(first), (title, message, ok, cancel) => true);
            EndClick();
            Undo.RecordObject(draft, "Move A's probe");
            draft.Move(new[] { 0 }, Vector3.up);
            EndClick();
            var moved = Vector3.right + Vector3.up;
            bool prompted = false;
            tool.EditGroup(Info(second), (title, message, ok, cancel) => { prompted = true; return false; });
            Assert.IsTrue(prompted);
            Assert.AreSame(first, draft.writeTarget);
            Assert.AreEqual(moved, draft.probes.Single().position);

            tool.EditGroup(Info(second), (title, message, ok, cancel) => true);
            EndClick();
            Undo.PerformUndo();
            Assert.AreSame(first, draft.writeTarget);
            Assert.AreEqual(moved, draft.probes.Single().position);
            Undo.PerformRedo();
            Assert.AreSame(second, draft.writeTarget);
            Assert.AreEqual(Vector3.left, draft.probes.Single().position);
            if (writeAfterRedo)
                draft.Move(new[] { 0 }, Vector3.up);
            else
                Undo.PerformUndo();

            draft.Write(null, out var written);
            Assert.AreSame(writeAfterRedo ? second : first, written);
            CollectionAssert.AreEqual(new[] { writeAfterRedo ? Vector3.right : moved }, first.probePositions);
            CollectionAssert.AreEqual(new[] { writeAfterRedo ? Vector3.left + Vector3.up : Vector3.left }, second.probePositions);
            Assert.AreEqual(2, b.GetRootGameObjects().Length);
        }

        [Test]
        public void ClearThenTakeResultWritesANewGroupAndLeavesTheSourceAlone()
        {
            var draft = Select(b);
            var source = Group("Source", Vector3.left);
            draft.Import(source);
            Undo.IncrementCurrentGroup();
            Undo.RecordObject(draft, "Clear the probe draft");
            draft.Clear();
            EndClick();
            Undo.PerformUndo();
            Assert.AreSame(source, draft.writeTarget);
            Undo.PerformRedo();
            draft.TakeResult(new[] { new ProbeCandidate { position = Vector3.up } });
            Assert.IsNull(draft.writeTarget);
            draft.Write("New group", out var written);
            Assert.AreSame(written, draft.writeTarget);
            Assert.AreNotSame(source, written);
            CollectionAssert.AreEqual(new[] { Vector3.left }, source.probePositions);
            CollectionAssert.AreEqual(new[] { Vector3.up }, written.probePositions);
        }

        [Test]
        public void DraftFileRestoresTheChosenGroupOnlyInItsOwnScene()
        {
            var draft = Select(b);
            var source = Group("Imported", Vector3.left);
            var choice = Group("Write here", Vector3.right);
            draft.Import(source);
            draft.writeTarget = choice;
            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
            draft.Save();
            var loaded = ProbeDraft.Load(PathB);
            try { Assert.AreSame(choice, loaded.writeTarget); }
            finally { Object.DestroyImmediate(loaded); }

            File.Copy(JsonB, ProbeDraft.PathFor(ProbeDraft.Folder, PathA), true);
            var copied = ProbeDraft.Load(PathA);
            try
            {
                Assert.IsNull(copied.writeTarget);
                Assert.AreEqual(Vector3.left, copied.probes.Single().position);
            }
            finally { Object.DestroyImmediate(copied); }
        }

        [Test]
        public void TheChosenGroupIsFoundByItsPathAndByItsIdWhenMoved()
        {
            var draft = Select(b);
            var other = Group("Write here", Vector3.left);
            var choice = Group("Write here", Vector3.right);
            draft.Import(other);
            draft.writeTarget = choice;
            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
            draft.Save();
            StringAssert.Contains("\"writeTargetPath\": \"Write here\"", File.ReadAllText(JsonB));

            // Two groups at one path: the one with the stored id is taken, not the first at the path.
            var loaded = ProbeDraft.Load(PathB);
            try { Assert.AreSame(choice, loaded.writeTarget); }
            finally { Object.DestroyImmediate(loaded); }

            choice.name = "Renamed";
            loaded = ProbeDraft.Load(PathB);
            try { Assert.AreSame(choice, loaded.writeTarget, "Not at its path any more: found by its id"); }
            finally { Object.DestroyImmediate(loaded); }
        }

        [Test]
        public void ALegacyDraftWithAnImportSourceRequiresChoosingWhereToWrite()
        {
            var source = Group("Old source", Vector3.left);
            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
            var draft = Select(b);
            draft.Import(source);
            draft.Save();
            string json = File.ReadAllText(JsonB).Replace("\"writeTargetId\"", "\"importedFrom\"");
            File.WriteAllText(JsonB, json);

            var loaded = ProbeDraft.Load(PathB);
            try
            {
                Assert.IsNull(loaded.writeTarget);
                Assert.AreEqual(Vector3.left, loaded.probes.Single().position);
            }
            finally { Object.DestroyImmediate(loaded); }
        }

        [Test]
        public void PrefabGroupSwitchSurvivesUndoRedoAndReopeningTheScene()
        {
            var template = Group("Probe prefab", Vector3.zero);
            string path = folder + "/Group.prefab";
            var asset = PrefabUtility.SaveAsPrefabAsset(template.gameObject, path);
            Assert.IsNotNull(asset);
            Object.DestroyImmediate(template.gameObject);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(asset, b);
            var group = instance.GetComponent<LightProbeGroup>();
            Undo.IncrementCurrentGroup();
            tool.SetGroupActive(group, false);
            EndClick();
            Assert.IsFalse(group.enabled);
            Assert.IsTrue(instance.activeSelf, "Off switches the component only: the GameObject may hold other things");
            Undo.PerformUndo();
            Assert.IsTrue(group.isActiveAndEnabled);
            Undo.PerformRedo();
            Assert.IsFalse(group.enabled);
            Assert.IsTrue(instance.activeSelf);
            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
            Select(a);
            Assert.IsTrue(EditorSceneManager.CloseScene(b, true));
            b = EditorSceneManager.OpenScene(PathB, OpenSceneMode.Additive);
            var reopened = b.GetRootGameObjects().Single().GetComponent<LightProbeGroup>();
            Assert.IsFalse(reopened.enabled);
            Assert.IsTrue(reopened.gameObject.activeSelf);
            Assert.IsTrue(new SerializedObject(reopened).FindProperty("m_Enabled").prefabOverride);
            Assert.IsFalse(new SerializedObject(reopened.gameObject).FindProperty("m_IsActive").prefabOverride);
            Assert.IsTrue(asset.activeSelf);
            Assert.IsTrue(asset.GetComponent<LightProbeGroup>().enabled);
        }

        [Test]
        public void GroupRoomMembershipUsesFreshAreaRulesWhenOnlyTheGroupsTimerHasElapsed()
        {
            var room = GameObject.CreatePrimitive(PrimitiveType.Cube);
            room.name = "Before rename";
            Group("Group", Vector3.zero);
            tool.Areas().areas.Add(new ProbeArea { kind = ProbeAreaKind.Rooms, namePrefix = "ProbeRoom_" });
            var before = tool.Groups(0);
            Assert.IsEmpty(before.Single().rooms);
            room.name = "ProbeRoom_One";
            tool.OnHierarchyChanged();
            Assert.AreSame(before, tool.Groups(1));
            var after = tool.Groups(2);
            CollectionAssert.AreEqual(new[] { (room.name, 1) }, after.Single().rooms);
            Assert.AreSame(after, tool.Groups(3));
        }

        void Edit(ProbeDraft draft)
        {
            draft.Add(Vector3.right, "Room");
            int second = draft.Add(Vector3.up, "Room");
            draft.TogglePin(new[] { second });
            int removed = draft.Add(Vector3.forward, "Room");
            draft.Delete(new[] { removed });
            tool.DraftChanged();
        }

        static void CheckEdits(ProbeDraft draft)
        {
            CollectionAssert.AreEqual(new[] { Vector3.right, Vector3.up }, draft.probes.Select(probe => probe.position));
            CollectionAssert.AreEqual(new[] { true, false }, draft.probes.Select(probe => probe.pinned));
            CollectionAssert.AreEqual(new[] { Vector3.forward }, draft.deleted);
        }

        void CheckFile() => CheckFile(PathB);

        static void CheckFile(string scenePath)
        {
            Assert.IsTrue(File.Exists(ProbeDraft.PathFor(ProbeDraft.Folder, scenePath)), scenePath);
            var loaded = ProbeDraft.Load(scenePath);
            try { CheckEdits(loaded); }
            finally { Object.DestroyImmediate(loaded); }
        }

        [Test]
        public void SwitchingBackRestoresTheSameDraftAndFirstSaveWritesItsEdits()
        {
            var held = Select(b);
            Edit(held);
            Assert.IsEmpty(Select(a).probes);
            Assert.AreSame(held, Select(b));
            CheckEdits(held);

            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
            Assert.AreSame(held, Select(b));
            CheckFile();
        }

        // An edit goes to the file on a worker, the draft edited on meanwhile: the editor does not wait for the disk, and the
        // file ends with the last edit.
        [UnityTest]
        public IEnumerator AnEditIsWrittenBehindTheEditorWithTheOnesAfterIt()
        {
            var draft = Select(a);
            Edit(draft);
            UiLater.Tick();
            Assert.IsTrue(draft.BeingWritten);
            draft.Add(Vector3.back, "Later");
            tool.DraftChanged();
            UiLater.Tick();
            double deadline = EditorApplication.timeSinceStartup + 10;
            while (draft.BeingWritten && EditorApplication.timeSinceStartup < deadline)
                yield return null;
            Assert.IsFalse(draft.BeingWritten);
            var loaded = ProbeDraft.Load(PathA);
            try { CollectionAssert.AreEqual(new[] { Vector3.right, Vector3.up, Vector3.back }, loaded.probes.Select(probe => probe.position)); }
            finally { Object.DestroyImmediate(loaded); }
        }

        // A probe dragged by its handle changes the draft with every move of the mouse: its file is written once, on release.
        [Test]
        public void ADraggedProbeIsWrittenOnceItIsLetGo()
        {
            var draft = Select(a);
            draft.Add(Vector3.right, "Room");
            int held = GUIUtility.hotControl;
            try
            {
                GUIUtility.hotControl = 7;
                for (int move = 0; move < 3; move++)
                {
                    draft.Move(new[] { 0 }, Vector3.up);
                    tool.DraftChanged();
                    UiLater.Tick();
                    Assert.IsFalse(draft.BeingWritten, "written while the handle is held");
                }
                GUIUtility.hotControl = 0;
                UiLater.Tick();
                Assert.IsTrue(draft.BeingWritten, "let go: written");
            }
            finally { GUIUtility.hotControl = held; }
        }

        // The other groups in the draft's place are looked for in the editor's ticks, not in the drawing, and compared with the
        // draft once a dragged probe is let go.
        [Test]
        public void TheGroupsInTheDraftsPlaceAreFoundBehindTheDrawingAndNotWhileAProbeIsDragged()
        {
            LightProbeGroup Group(string name, Vector3 at)
            {
                var group = new GameObject(name).AddComponent<LightProbeGroup>();
                group.transform.position = at;
                group.probePositions = new[] { Vector3.zero };
                return group;
            }
            void Compare() => CallTool("CompareWithGroups", new object[] { null });
            List<LightProbeGroup> Overlapping() => ReadToolField<List<LightProbeGroup>>("overlapping");

            var draft = Select(b);
            var near = Group("Near", Vector3.right);
            var far = Group("Far", Vector3.right * 100f);
            draft.Add(Vector3.right, "Room");
            Compare();
            Assert.IsEmpty(Overlapping(), "the drawing only asks");
            for (int tick = 0; tick < 100 && ReadToolField<object>("groupsLook") != null; tick++)
                CallTool("LookForGroups");
            Assert.IsNull(ReadToolField<object>("groupsLook"), "the look ended");
            Compare();
            CollectionAssert.AreEqual(new[] { near }, Overlapping());

            int held = GUIUtility.hotControl;
            try
            {
                GUIUtility.hotControl = 7;
                draft.Move(new[] { 0 }, Vector3.right * 99f);
                Compare();
                CollectionAssert.AreEqual(new[] { near }, Overlapping(), "not compared while the handle is held");
                GUIUtility.hotControl = 0;
                Compare();
                CollectionAssert.AreEqual(new[] { far }, Overlapping(), "let go");
            }
            finally { GUIUtility.hotControl = held; }
        }

        // While it is dragged only the probe itself is checked against the walls; the whole draft, its duplicates too, on release.
        [Test]
        public void ADraggedProbesRemarkFollowsItAndTheWholeCheckWaitsForTheRelease()
        {
            var draft = Select(b);
            var rooms = ProbeTestGeometry.Rooms(Matrix4x4.identity);
            var value = Calculation();
            value.Analysis = ProbeSpaceAnalysis.Run(rooms.Triangles, rooms.Sources, rooms.Triangles, new[] { "Area_A" }, rooms.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), System.Threading.CancellationToken.None);
            value.Geometry = new ProbeGeometryIndex(rooms.Triangles, System.Threading.CancellationToken.None);
            tool.SetRunOutcome(b, value, 1, false, null);
            Vector3 free = new Vector3(2.8f, 1.2f, 1.6f), wardrobe = new Vector3(3.5f, 1f, .55f), byTheWall = new Vector3(.02f, 1.2f, 1.5f);
            foreach (var position in new[] { wardrobe, free, byTheWall })
                draft.Add(position, "Room");
            tool.DraftChanged();
            CallTool("UpdateIssues");
            Dictionary<int, ProbeDraftIssue> Issues() => ReadToolField<Dictionary<int, ProbeDraftIssue>>("draftIssues");
            CollectionAssert.AreEquivalent(new[] { 0, 2 }, Issues().Keys, "the fixture: one in the wardrobe, one by the wall");

            ReadToolField<List<int>>("draftSelection").Add(0);
            int held = GUIUtility.hotControl;
            try
            {
                GUIUtility.hotControl = 7;
                draft.Move(new[] { 0 }, free + Vector3.up * .3f - wardrobe);
                tool.DraftChanged();
                CallTool("UpdateIssues");
                CollectionAssert.AreEquivalent(new[] { 2 }, Issues().Keys, "dragged out of the wardrobe");
                draft.Move(new[] { 0 }, Vector3.down * .3f);
                tool.DraftChanged();
                CallTool("UpdateIssues");
                CollectionAssert.AreEquivalent(new[] { 2 }, Issues().Keys, "on top of another: not asked while it is held");
                GUIUtility.hotControl = 0;
                CallTool("UpdateIssues");
                CollectionAssert.AreEquivalent(new[] { 1, 2 }, Issues().Keys, "let go: the whole draft is checked");
                Assert.AreEqual(ProbeDraftIssueKind.Duplicate, Issues()[1].kind);
            }
            finally { GUIUtility.hotControl = held; }
        }

        // The corners of a room's worth of probes, the point between them.
        static readonly Vector3[] Around = { Vector3.zero, new Vector3(4f, 0f, 0f), new Vector3(0f, 4f, 0f), new Vector3(0f, 0f, 4f), new Vector3(4f, 4f, 4f) };

        void InspectAround() => CallTool("Inspect", new Vector3(1f, 1f, 1f));

        string InspectedWords() => string.Join("\n", ReadToolField<List<string>>("inspectedLines") ?? new List<string>());

        void ShowStep(string name)
        {
            var state = ReadToolField<object>("state");
            var step = typeof(LightProbesTool).GetNestedType("Step", System.Reflection.BindingFlags.NonPublic);
            state.GetType().GetField("step").SetValue(state, System.Convert.ToInt32(System.Enum.Parse(step, name)));
        }

        // What the inspector says of a point is of the probes as they were at the click: gone once they are others.
        [TestCase("a probe moved")]
        [TestCase("a new result")]
        [TestCase("another scene")]
        [TestCase("the tab left")]
        public void AnInspectedPointIsForgottenWithTheProbesItWasReadFrom(string change)
        {
            var draft = Select(b);
            foreach (var position in Around)
                draft.Add(position, "Room");
            tool.DraftChanged();
            InspectAround();
            StringAssert.Contains("the draft, 5", InspectedWords());
            Assert.IsNotNull(ReadToolField<object>("inspected"));

            if (change == "a probe moved")
            {
                draft.Move(new[] { 0 }, Vector3.up);
                tool.DraftChanged();
            }
            else if (change == "a new result")
                tool.SetRunOutcome(b, Calculation(Vector3.right), 1, false, null);
            else if (change == "another scene")
                Select(a);
            else
                LeaveTheTab(false);
            Assert.IsNull(ReadToolField<object>("inspected"), change);
            Assert.IsEmpty(InspectedWords(), change);
        }

        [Test]
        public void TheInspectorJoinsAnUnchangedSetOfProbesOnce()
        {
            var draft = Select(b);
            foreach (var position in Around)
                draft.Add(position, "Room");
            InspectAround();
            var hull = ReadToolField<object>("inspectedHull");
            Assert.IsNotNull(hull);
            InspectAround();
            Assert.AreSame(hull, ReadToolField<object>("inspectedHull"), "the same probes");
            // Changed behind the tab's back: the positions tell.
            draft.Move(new[] { 0 }, Vector3.down);
            InspectAround();
            Assert.AreNotSame(hull, ReadToolField<object>("inspectedHull"), "a probe moved");
        }

        // Too few probes for a tetrahedron: said in words, with nothing to mark.
        [Test]
        public void AnInspectedPointOfAFewProbesHasItsAnswer()
        {
            Select(b).Add(Vector3.zero, "Room");
            InspectAround();
            Assert.IsNull(ReadToolField<object>("inspected"));
            StringAssert.Contains("the draft: fewer than 4 probes", InspectedWords());
        }

        // The Groups step shows the scene's groups alone: the inspector answers for them, not for the draft out of sight.
        [Test]
        public void InTheGroupsStepTheInspectorAnswersForTheGroups()
        {
            var draft = Select(b);
            foreach (var position in Around)
                draft.Add(position, "Room");
            var group = new GameObject("Probes").AddComponent<LightProbeGroup>();
            group.probePositions = Around.Take(4).ToArray();
            ShowStep("Groups");
            InspectAround();
            StringAssert.Contains("the scene's Light Probe Groups, 4", InspectedWords());

            tool.TakeGroups(b, new List<ProbeGroupInfo>(), new Dictionary<ProbeGroupInfo, List<int>>());
            Assert.IsNotEmpty(InspectedWords(), "read again as they were");
            group.probePositions = Around;
            tool.TakeGroups(b, new List<ProbeGroupInfo>(), new Dictionary<ProbeGroupInfo, List<int>>());
            Assert.IsEmpty(InspectedWords(), "a group changed");
        }

        // What takes the draft away while a worker writes it (another scene, Save As, the window's end) finds the last edits in
        // the file at once.
        [TestCase(true)]
        [TestCase(false)]
        public void ADraftThatGoesWhileItIsWrittenIsWhollyInItsFile(bool saveAs)
        {
            var draft = Select(a);
            draft.Add(Vector3.right, "Room");
            tool.DraftChanged();
            UiLater.Tick();
            Assert.IsTrue(draft.BeingWritten);
            Edit(draft);
            // The edit's own delayed write finds the one under way and leaves it to its end.
            UiLater.Tick();
            Assert.IsTrue(draft.BeingWritten);
            if (saveAs)
                Assert.IsTrue(EditorSceneManager.SaveScene(a, PathB));
            else
            {
                tool.OnDeactivate();
                active = false;
                tool.OnWindowClosing();
                Assert.IsTrue(draft == null);
            }
            var loaded = ProbeDraft.Load(PathA);
            try
            {
                CollectionAssert.AreEqual(new[] { Vector3.right, Vector3.right, Vector3.up }, loaded.probes.Select(probe => probe.position));
                CollectionAssert.AreEqual(new[] { Vector3.forward }, loaded.deleted);
            }
            finally { Object.DestroyImmediate(loaded); }
        }

        // Unity goes through the whole scene for the ID of an object the scene was not saved with yet (0.4-0.7 s in a level): the
        // draft does not ask for it until the scene is saved, and finds the group all the same.
        [UnityTest]
        public IEnumerator ANewGroupIsNamedByItsIdOnceItsSceneIsSaved()
        {
            string file = ProbeDraft.PathFor(ProbeDraft.Folder, PathA);
            var draft = Select(a);
            draft.Add(Vector3.right, "Room");
            draft.Write("New group", out var made);
            Assert.IsFalse(ProbeDraft.HasIdInScene(made));
            draft.Save();
            Assert.IsFalse(ProbeDraft.HasIdInScene(made), "The save gave it an ID");
            StringAssert.Contains("\"writeTargetId\": \"\"", File.ReadAllText(file));
            // Another of its name does not stand in for it.
            Group("New group", Vector3.left).transform.SetAsFirstSibling();
            var loaded = ProbeDraft.Load(PathA);
            try { Assert.AreSame(made, loaded.writeTarget); }
            finally { Object.DestroyImmediate(loaded); }

            Assert.IsTrue(EditorSceneManager.SaveScene(a, PathA));
            double deadline = EditorApplication.timeSinceStartup + 10;
            while (draft.BeingWritten && EditorApplication.timeSinceStartup < deadline)
                yield return null;
            Assert.IsFalse(draft.BeingWritten);
            StringAssert.Contains(GlobalObjectId.GetGlobalObjectIdSlow(made).ToString(), File.ReadAllText(file));
            loaded = ProbeDraft.Load(PathA);
            try { Assert.AreSame(made, loaded.writeTarget); }
            finally { Object.DestroyImmediate(loaded); }
        }

        [Test]
        public void ANewGroupGoneWithItsUnsavedSceneIsNoOtherOfItsName()
        {
            Activate(a);
            Group("Write here", Vector3.left);
            Assert.IsTrue(EditorSceneManager.SaveScene(a, PathA));
            var draft = Select(a);
            draft.Add(Vector3.right, "Room");
            draft.Write("Write here", out _);
            draft.Save();
            Assert.IsTrue(EditorSceneManager.CloseScene(a, true));
            a = EditorSceneManager.OpenScene(PathA, OpenSceneMode.Additive);
            var loaded = ProbeDraft.Load(PathA);
            try
            {
                Assert.IsNull(loaded.writeTarget);
                Assert.AreEqual(1, loaded.probes.Count);
            }
            finally { Object.DestroyImmediate(loaded); }
        }

        // The scene is saved with no tab holding the draft, or closed while a write from before its save is under way: the file
        // names the group by its ID all the same, and the scene opened again has it.
        [TestCase(false)]
        [TestCase(true)]
        public void ANewGroupIsNamedByItsIdWhateverTheDraftIsAtThen(bool beingWritten)
        {
            var draft = Select(a);
            draft.Add(Vector3.right, "Room");
            draft.Write("New group", out _);
            tool.DraftChanged();
            UiLater.Tick();
            Assert.IsTrue(draft.BeingWritten);
            if (!beingWritten)
            {
                tool.OnDeactivate();
                active = false;
                tool.OnWindowClosing();
                Assert.IsTrue(draft == null);
            }
            Assert.IsTrue(EditorSceneManager.SaveScene(a, PathA));
            Assert.IsTrue(EditorSceneManager.CloseScene(a, true));
            a = EditorSceneManager.OpenScene(PathA, OpenSceneMode.Additive);
            var loaded = ProbeDraft.Load(PathA);
            try
            {
                Assert.IsTrue(loaded.writeTarget != null, File.ReadAllText(ProbeDraft.PathFor(ProbeDraft.Folder, PathA)));
                Assert.AreEqual("New group", loaded.writeTarget.name);
            }
            finally { Object.DestroyImmediate(loaded); }
        }

        // The group deleted, the draft read without it, the deletion undone: it is the draft's group again.
        [Test]
        public void ANewGroupDeletedAndBroughtBackIsStillNamed()
        {
            var draft = Select(a);
            draft.Add(Vector3.right, "Room");
            draft.Write("New group", out var made);
            draft.Save();
            Undo.IncrementCurrentGroup();
            Undo.DestroyObjectImmediate(made.gameObject);
            var loaded = ProbeDraft.Load(PathA);
            try { Assert.IsTrue(loaded.writeTarget == null); }
            finally { Object.DestroyImmediate(loaded); }
            Undo.PerformUndo();
            loaded = ProbeDraft.Load(PathA);
            try
            {
                Assert.IsTrue(loaded.writeTarget != null);
                Assert.AreEqual("New group", loaded.writeTarget.name);
            }
            finally { Object.DestroyImmediate(loaded); }
        }

        // The write of the ID the file refuses is still to be made: the older file does not pass for the draft.
        [UnityTest]
        public IEnumerator AnIdTheFileRefusedIsWrittenByTheNextSave()
        {
            string file = ProbeDraft.PathFor(ProbeDraft.Folder, PathA);
            var draft = Select(a);
            draft.Add(Vector3.right, "Room");
            draft.Write("New group", out var made);
            draft.Save();
            string older = File.ReadAllText(file);
            // A directory in the file's place makes the swap fail on every OS.
            File.Delete(file);
            Directory.CreateDirectory(file);
            try
            {
                Assert.IsTrue(EditorSceneManager.SaveScene(a, PathA));
                Assert.IsTrue(draft.BeingWritten);
                double deadline = EditorApplication.timeSinceStartup + 10;
                while (draft.BeingWritten && EditorApplication.timeSinceStartup < deadline)
                    yield return null;
                Assert.IsFalse(draft.BeingWritten);
            }
            finally { Directory.Delete(file); }
            File.WriteAllText(file, older);
            draft.Save();
            StringAssert.Contains(GlobalObjectId.GetGlobalObjectIdSlow(made).ToString(), File.ReadAllText(file));
        }

        // A prefab's group has its ID through the instance: named by it once the scene is saved.
        [Test]
        public void AGroupOfAPrefabIsNamedByItsId()
        {
            Activate(a);
            var template = Group("Probe prefab", Vector3.zero);
            var asset = PrefabUtility.SaveAsPrefabAsset(template.gameObject, folder + "/Named.prefab");
            Object.DestroyImmediate(template.gameObject);
            var group = ((GameObject)PrefabUtility.InstantiatePrefab(asset, a)).GetComponent<LightProbeGroup>();
            Assert.IsTrue(EditorSceneManager.SaveScene(a, PathA));
            Assert.IsTrue(ProbeDraft.HasIdInScene(group));
            var draft = Select(a);
            draft.Import(group);
            draft.Save();
            StringAssert.Contains(GlobalObjectId.GetGlobalObjectIdSlow(group).ToString(), File.ReadAllText(ProbeDraft.PathFor(ProbeDraft.Folder, PathA)));
        }

        // A group chosen while a write is under way is in the write after it, also when the scene is gone by then.
        [Test]
        public void AGroupChosenDuringAWriteIsInTheFileOfTheSceneClosed()
        {
            Activate(a);
            var first = Group("First", Vector3.left);
            var second = Group("Second", Vector3.left);
            Assert.IsTrue(EditorSceneManager.SaveScene(a, PathA));
            var draft = Select(a);
            draft.writeTarget = first;
            Edit(draft);
            UiLater.Tick();
            Assert.IsTrue(draft.BeingWritten);
            draft.writeTarget = second;
            tool.DraftChanged();
            UiLater.Tick();
            Assert.IsTrue(draft.BeingWritten);
            Assert.IsTrue(EditorSceneManager.CloseScene(a, true));
            StringAssert.Contains("\"writeTargetPath\": \"Second\"", File.ReadAllText(ProbeDraft.PathFor(ProbeDraft.Folder, PathA)));
        }

        // The group goes with its scene before the draft's last write does: the file still names it.
        [TestCase(true, false)]
        [TestCase(true, true)]
        [TestCase(false, false)]
        [TestCase(false, true)]
        public void ADraftWrittenAsItsSceneGoesStillNamesItsGroup(bool saveAs, bool editedMeanwhile)
        {
            Activate(a);
            Group("Write here", Vector3.left);
            Assert.IsTrue(EditorSceneManager.SaveScene(a, PathA));
            var draft = Select(a);
            draft.writeTarget = GameObject.Find("Write here").GetComponent<LightProbeGroup>();
            Edit(draft);
            UiLater.Tick();
            Assert.IsTrue(draft.BeingWritten);
            if (editedMeanwhile)
            {
                draft.Add(Vector3.back, "Later");
                tool.DraftChanged();
            }
            if (saveAs)
                Assert.IsTrue(EditorSceneManager.SaveScene(a, PathB));
            else
                Assert.IsTrue(EditorSceneManager.CloseScene(a, true));
            string json = File.ReadAllText(ProbeDraft.PathFor(ProbeDraft.Folder, PathA));
            StringAssert.Contains("\"writeTargetPath\": \"Write here\"", json);
            StringAssert.Contains("\"writeTargetId\": \"GlobalObjectId_", json);
        }

        [TestCase(true, false)]
        [TestCase(true, true)]
        [TestCase(false, true)]
        public void SavingAndClosingWritesBeforeAnotherDraw(bool switchToA, bool leaveTab)
        {
            var held = Select(b);
            Edit(held);
            if (switchToA)
                Select(a);
            if (leaveTab)
            {
                tool.OnDeactivate();
                active = false;
            }
            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
            Assert.IsTrue(EditorSceneManager.CloseScene(b, true));
            CheckFile();
            Assert.IsTrue(held == null);
        }

        [Test]
        public void ClosingAnUntitledSceneReleasesItsDraftWhileTheTabIsInactive()
        {
            var discarded = Select(b);
            Edit(discarded);
            tool.OnDeactivate();
            active = false;
            Assert.IsTrue(EditorSceneManager.CloseScene(b, true));
            Assert.IsTrue(discarded == null);
            Assert.IsFalse(File.Exists(JsonB));

            b = NewUntitled();
            Activate(b);
            tool.OnActivate(null, null);
            active = true;
            var fresh = Select(b);
            Assert.IsEmpty(fresh.probes);
            Assert.IsEmpty(fresh.deleted);
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void RepeatedSaveAsWritesBeforeAnotherDraw(bool switchScene, bool leaveTab)
        {
            var edited = Select(b);
            Edit(edited);
            if (switchScene)
                Select(a);
            if (leaveTab)
            {
                tool.OnDeactivate();
                active = false;
            }

            Assert.IsTrue(EditorSceneManager.SaveScene(b, FirstPath));
            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
            CheckFile(FirstPath);
            CheckFile();
            if (!leaveTab && !switchScene)
            {
                Assert.AreSame(edited, Select(b));
                CheckEdits(edited);
            }
            Assert.IsTrue(EditorSceneManager.CloseScene(b, true));
            CheckFile();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LeavingTheSceneOrTabBetweenSavesStillWritesTheSecondPath(bool leaveTab)
        {
            Edit(Select(b));
            Assert.IsTrue(EditorSceneManager.SaveScene(b, FirstPath));
            if (leaveTab)
            {
                tool.OnDeactivate();
                active = false;
            }
            else
                Select(a);
            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
            Assert.IsTrue(EditorSceneManager.CloseScene(b, true));
            CheckFile(FirstPath);
            CheckFile();
        }

        [Test]
        public void AlreadyNamedSceneFollowsSaveAsWhileTheTabIsInactive()
        {
            Edit(Select(a));
            tool.OnDeactivate();
            active = false;
            Assert.IsTrue(EditorSceneManager.SaveScene(a, PathB));
            Assert.IsTrue(EditorSceneManager.CloseScene(a, true));
            CheckFile(PathA);
            CheckFile();
        }

        [Test]
        public void ReopenedToolUsesLatestEditsWhenTheSameSceneIsSavedAs()
        {
            Edit(Select(b));
            Assert.IsTrue(EditorSceneManager.SaveScene(b, FirstPath));
            tool.OnDeactivate();
            active = false;
            tool.OnWindowClosing();
            tool = new LightProbesTool();
            tool.OnActivate(null, null);
            active = true;
            var current = Select(b);
            current.Add(Vector3.forward, "After reopening");
            tool.DraftChanged();
            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
            Assert.IsTrue(EditorSceneManager.CloseScene(b, true));
            var saved = ProbeDraft.Load(PathB);
            try { Assert.AreEqual("After reopening", saved.probes.Last().zone); }
            finally { Object.DestroyImmediate(saved); }
        }

        // The editor holds one untitled scene at a time: the second is opened once the first has a path.
        [Test]
        public void UntitledScenesOpenedInTurnKeepIndependentDrafts()
        {
            var first = Select(b);
            Edit(first);
            Assert.IsTrue(EditorSceneManager.SaveScene(b, FirstPath));
            var another = NewUntitled();
            try
            {
                var second = Select(another);
                Assert.AreNotSame(first, second);
                CheckFile(FirstPath);
                Assert.IsEmpty(second.probes);
                Assert.IsEmpty(second.deleted);
                second.Add(Vector3.forward, "Other room");
                tool.DraftChanged();
                CheckEdits(Select(b));

                // Saved while the tab shows the other scene.
                Assert.IsTrue(EditorSceneManager.SaveScene(another, PathB));
                CheckEdits(Select(b));
                var restored = Select(another);
                CollectionAssert.AreEqual(new[] { Vector3.forward }, restored.probes.Select(probe => probe.position));
                Assert.IsEmpty(restored.deleted);
            }
            finally { EditorSceneManager.CloseScene(another, true); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SaveAsCopyKeepsTheOpenSceneAndItsDraft(bool existingDestination)
        {
            var source = Select(b);
            Edit(source);
            Assert.IsTrue(EditorSceneManager.SaveScene(b, FirstPath));
            string originalJson = File.ReadAllText(source.FilePath);
            string destination = existingDestination ? SeedDestination() : null;

            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB, true));
            Assert.IsTrue(File.Exists(PathB));
            Assert.AreEqual(FirstPath, b.path);
            Assert.AreSame(source, Select(b));
            CheckEdits(source);
            Assert.AreEqual(originalJson, File.ReadAllText(source.FilePath));
            if (existingDestination)
                Assert.AreEqual(destination, File.ReadAllText(JsonB));
            else
                Assert.IsFalse(File.Exists(JsonB));
        }

        string SeedDestination() => SeedDraft(PathB);

        static string SeedDraft(string scenePath)
        {
            var prior = ProbeDraft.Create(scenePath);
            try
            {
                prior.Add(Vector3.forward, "Destination");
                prior.Save();
                return File.ReadAllText(prior.FilePath);
            }
            finally { Object.DestroyImmediate(prior); }
        }

        [Test]
        public void SaveAsKeepsExistingDestinationAndFlushesPendingSourceEdits()
        {
            var source = Select(a);
            string destination = SeedDestination();
            Edit(source);
            Assert.IsTrue(EditorSceneManager.SaveScene(a, PathB));
            CheckFile(PathA);
            Assert.AreEqual(destination, File.ReadAllText(JsonB));
            var current = Select(a);
            CollectionAssert.AreEqual(new[] { Vector3.forward }, current.probes.Select(probe => probe.position));
            Assert.IsEmpty(current.deleted);
        }

        [Test]
        public void CopyOfAnUntitledSceneKeepsItsEditsInMemoryUntilFirstSave()
        {
            var source = Select(b);
            Edit(source);
            string destination = SeedDestination();
            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB, true));
            Assert.IsEmpty(b.path);
            Assert.AreSame(source, Select(b));
            CheckEdits(source);
            Assert.AreEqual(destination, File.ReadAllText(JsonB));
            Assert.IsTrue(EditorSceneManager.SaveScene(b, FirstPath));
            CheckFile(FirstPath);
        }

        void CheckIncoming()
        {
            string recovery = Directory.GetFiles(ProbeDraft.Folder, Path.GetFileName(JsonB) + ".*.incoming.json").Single();
            var incoming = ProbeDraft.Create(PathB);
            try
            {
                JsonUtility.FromJsonOverwrite(File.ReadAllText(recovery), incoming);
                CheckEdits(incoming);
            }
            finally { Object.DestroyImmediate(incoming); }
        }

        [Test]
        public void FirstSaveOverAnExistingDraftPreservesBothSetsOfEdits()
        {
            Edit(Select(b));
            string destination = SeedDestination();
            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
            Assert.AreEqual(destination, File.ReadAllText(JsonB));
            CheckIncoming();
            Assert.AreEqual("Destination", Select(b).probes.Single().zone);
        }

        [UnityTest]
        public IEnumerator DestinationCreatedWhileRetryIsPendingSurvives()
        {
            Edit(Select(b));
            Assert.IsTrue(EditorSceneManager.SaveScene(b, FirstPath));
            Directory.CreateDirectory(JsonB);
            try
            {
                Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
                Assert.IsTrue(EditorSceneManager.CloseScene(b, true));
            }
            finally { Directory.Delete(JsonB); }
            string destination = SeedDestination();
            double deadline = EditorApplication.timeSinceStartup + 10;
            string pattern = Path.GetFileName(JsonB) + ".*.incoming.json";
            while (Directory.GetFiles(ProbeDraft.Folder, pattern).Length == 0 && EditorApplication.timeSinceStartup < deadline)
                yield return null;
            Assert.AreEqual(destination, File.ReadAllText(JsonB));
            CheckFile(FirstPath);
            CheckIncoming();
        }

        [UnityTest]
        public IEnumerator BlockedSecondSaveRetriesAfterImmediateClose()
        {
            var source = Select(b);
            Edit(source);
            Assert.IsTrue(EditorSceneManager.SaveScene(b, FirstPath));
            Directory.CreateDirectory(JsonB);
            try
            {
                Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
                Assert.AreSame(source, Select(b));
                CheckEdits(source);
                Assert.IsTrue(EditorSceneManager.CloseScene(b, true));
                Assert.IsTrue(source != null);
                CheckFile(FirstPath);
            }
            finally { Directory.Delete(JsonB); }

            double deadline = EditorApplication.timeSinceStartup + 10;
            while (source != null && EditorApplication.timeSinceStartup < deadline)
                yield return null;
            Assert.IsTrue(source == null);
            CheckFile();
        }

        [UnityTest]
        public IEnumerator SaveAsDuringFailedFirstWriteRetriesBothPathsIndependently()
        {
            var source = Select(b);
            Edit(source);
            string firstJson = ProbeDraft.PathFor(ProbeDraft.Folder, FirstPath);
            Directory.CreateDirectory(firstJson);
            try
            {
                Assert.IsTrue(EditorSceneManager.SaveScene(b, FirstPath));
                Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
                var second = Select(b);
                CheckEdits(second);
                second.Add(Vector3.forward, "B only");
                tool.DraftChanged();
                Assert.IsTrue(EditorSceneManager.CloseScene(b, true));
            }
            finally { Directory.Delete(firstJson); }

            double deadline = EditorApplication.timeSinceStartup + 10;
            while (!File.Exists(firstJson) && EditorApplication.timeSinceStartup < deadline)
                yield return null;
            CheckFile(FirstPath);
            var loaded = ProbeDraft.Load(PathB);
            try { Assert.AreEqual("B only", loaded.probes.Last().zone); }
            finally { Object.DestroyImmediate(loaded); }
        }

        // The first write at First failed and another draft took First's file before the retry: the edits made since
        // go to First's recovery file, and Save As takes them to B instead of First's other draft.
        [Test]
        public void SaveAsAfterAFailedFirstWriteKeepsTheEditsWhenAnotherDraftTookTheOldPath()
        {
            var source = Select(b);
            Edit(source);
            string firstJson = ProbeDraft.PathFor(ProbeDraft.Folder, FirstPath);
            Directory.CreateDirectory(firstJson);
            try { Assert.IsTrue(EditorSceneManager.SaveScene(b, FirstPath)); }
            finally { Directory.Delete(firstJson); }
            string other = SeedDraft(FirstPath);
            var current = Select(b);
            Assert.AreSame(source, current);
            current.Add(Vector3.left, "Current");
            tool.DraftChanged();

            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));

            Assert.AreEqual(other, File.ReadAllText(firstJson));
            Assert.AreEqual(1, Directory.GetFiles(ProbeDraft.Folder, Path.GetFileName(firstJson) + ".*.incoming.json").Length);
            var shown = Select(b);
            Assert.AreEqual(PathB, shown.scenePath);
            Assert.AreEqual("Current", shown.probes.Last().zone);
            var loaded = ProbeDraft.Load(PathB);
            try
            {
                Assert.AreEqual(3, loaded.probes.Count);
                Assert.AreEqual("Current", loaded.probes.Last().zone);
                Assert.IsFalse(loaded.probes.Any(probe => probe.zone == "Destination"));
            }
            finally { Object.DestroyImmediate(loaded); }
        }

        [UnityTest]
        public IEnumerator ABlockedFirstSaveOfAnInactiveSceneRetriesWithTheSameEdits()
        {
            var held = Select(b);
            Edit(held);
            Select(a);
            // A directory at the JSON destination makes the atomic rename fail on every OS.
            Directory.CreateDirectory(JsonB);
            try
            {
                Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
                Assert.AreSame(held, Select(b));
                CheckEdits(held);
                Select(a);
                Assert.IsTrue(EditorSceneManager.CloseScene(b, true));
                Assert.IsTrue(held != null, "The failed write must survive closing the saved scene.");
                Directory.Delete(JsonB);
                double deadline = EditorApplication.timeSinceStartup + 10;
                while (held != null && EditorApplication.timeSinceStartup < deadline)
                    yield return null;
                Assert.IsTrue(held == null, "The editor update should release the parked draft after the retry succeeds.");
                CheckFile();
            }
            finally
            {
                if (Directory.Exists(JsonB))
                    Directory.Delete(JsonB);
                // Drain a pending write even when an assertion failed before the normal retry.
                if (held != null && b.IsValid() && b.isLoaded && b.path == PathB)
                {
                    Select(b);
                    Select(a);
                }
            }
        }
    }
}
