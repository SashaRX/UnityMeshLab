using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab.Tests
{
    // The Areas view requests a scope without reading the scene from its GUI event. A calculation still reads it afresh.
    public sealed class ProbeAreaUiRegressionTests
    {
        string sceneFolder;
        string firstPath;
        LightProbesTool tool;
        string previousPreferences;
        string PreferencesKey => MeshLabWindowPreferences.Key("LightProbes");

        [SetUp]
        public void SetUp()
        {
            previousPreferences = EditorPrefs.HasKey(PreferencesKey) ? EditorPrefs.GetString(PreferencesKey) : null;
            string name = "MeshLabAreaUi_" + Guid.NewGuid().ToString("N");
            sceneFolder = "Assets/" + name;
            firstPath = sceneFolder + "/First.unity";
            AssetDatabase.CreateFolder("Assets", name);
            // Unity holds only one untitled scene. Replace the test runner's empty scene and save it before adding a second.
            var first = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Assert.IsTrue(EditorSceneManager.SaveScene(first, firstPath));
            tool = new LightProbesTool();
            tool.OnActivate(null, null);
        }

        [TearDown]
        public void TearDown()
        {

            if (tool != null)
            {
                tool.OnDeactivate();
                tool.OnWindowClosing();
            }
            if (previousPreferences == null) EditorPrefs.DeleteKey(PreferencesKey);
            else EditorPrefs.SetString(PreferencesKey, previousPreferences);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            if (firstPath != null)
            {
                // A read ahead the tab began may still hold the draft's file open: deleting it meanwhile fails on Windows.
                Assert.IsTrue(System.Threading.Tasks.Task.WaitAll(ProbeDraft.ReadsAheadRunning(), System.TimeSpan.FromSeconds(10)), "a read ahead of a draft did not end");
                string areaFile = ProbeDraft.PathFor(ProbeAreaSet.Folder, firstPath);
                string draftFile = ProbeDraft.PathFor(ProbeDraft.Folder, firstPath);
                if (File.Exists(areaFile)) File.Delete(areaFile);
                ProbeAreasLostTests.DeleteLocalFiles(firstPath);
                if (File.Exists(draftFile)) File.Delete(draftFile);
            }
            if (sceneFolder != null) AssetDatabase.DeleteAsset(sceneFolder);
        }

        // The Calculate step's one switch for the rooms the hierarchy shows: off before the first calculation, that one does not
        // put them in; an area that takes something else as well keeps it.
        [Test]
        public void TheHierarchysRoomsAreSwitchedInOnePlace()
        {
            var set = tool.Areas();
            Assert.IsTrue(set.StructureByDefaultPending);
            tool.TakeRoomsFromHierarchy(false);
            Assert.IsFalse(set.StructureByDefaultPending);
            Assert.IsFalse(LightProbesTool.StructureRoomsTaken(set));
            Assert.IsFalse(set.TakeStructureByDefault(), "decided by the user");

            tool.TakeRoomsFromHierarchy(true);
            Assert.IsTrue(LightProbesTool.StructureRoomsTaken(set));
            Assert.AreEqual(1, set.areas.Count, "the same area again, not a second one");

            set.areas[0].namePrefix = "Flat_";
            tool.TakeRoomsFromHierarchy(false);
            Assert.IsFalse(LightProbesTool.StructureRoomsTaken(set));
            Assert.IsTrue(set.areas[0].enabled, "its rule still names rooms");
        }

        void NewScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);

            SceneManager.SetActiveScene(scene);
        }

        int PendingReads => UiLater.Waiting().Count(callback =>
            ReferenceEquals(callback.Target, tool) && callback.Method.Name == nameof(LightProbesTool.RefreshAreaScopeAfterGui));

        // The tab's job (a read of the areas, an analysis of the structure) advanced to its end, as the editor's updates would.
        static void Pump()
        {
            var job = UiJob.Current;
            Assert.IsNotNull(job, "A job was started");
            CollisionGenerateJobTests.Pump(job);
        }

        ProbeAreaScope DrawScope(bool force = false) => tool.ReadAreaScope(force, inGui: true);
        ProbeAreaScope CurrentScope(bool force = false) => tool.ReadAreaScope(force, inGui: false);

        ProbeArea ByStructure(bool enabled = true)
        {
            var area = new ProbeArea { name = "By structure", kind = ProbeAreaKind.Rooms, structure = true, enabled = enabled };
            tool.Areas().areas.Add(area);
            return area;
        }

        [Test]
        public void DrawingDefersStructureAndObjectReadsAndCoalescesTheRequests()
        {
            var room = Room("Unlisted room", Vector3.zero);
            ByStructure();
            var street = new GameObject("Street marker");
            var item = new ProbeAreaObject { path = street.name };
            tool.Areas().areas.Add(new ProbeArea { kind = ProbeAreaKind.Street, objects = new List<ProbeAreaObject> { item } });

            var pending = DrawScope();
            Assert.IsNull(item.found, "Even resolving an area object is deferred until after the GUI event.");
            Assert.IsFalse(pending.Rooms.Contains(room.transform));
            Assert.AreSame(pending, DrawScope(), "One frame uses the same snapshot.");
            Assert.AreEqual(1, PendingReads, "Several views request one read, not one full scene analysis per view.");

            tool.RefreshAreaScopeAfterGui();
            Pump();
            Assert.AreEqual(0, PendingReads);
            var read = DrawScope();
            Assert.IsTrue(read.Rooms.Contains(room.transform), "The deferred read includes rooms inferred from real geometry.");
            Assert.AreEqual(street.transform, item.found);
            Assert.AreEqual(0, PendingReads, "Drawing a current snapshot queues no work.");
        }

        [Test]
        public void AChangedAreaKeepsItsSnapshotUntilTheDeferredRead()
        {
            var first = new GameObject("Chosen_first");
            var set = tool.Areas();
            set.areas.Add(new ProbeArea { kind = ProbeAreaKind.Street, namePrefix = "Chosen_" });
            var before = CurrentScope();
            Assert.IsTrue(before.Streets.Contains(first.transform));

            first.name = "Not chosen";
            var second = new GameObject("Chosen_second");
            set.version++;
            Assert.AreSame(before, DrawScope());
            Assert.IsFalse(before.Streets.Contains(second.transform), "Drawing did not rescan the hierarchy.");
            Assert.AreEqual(1, PendingReads);

            tool.RefreshAreaScopeAfterGui();
            Pump();
            CollectionAssert.AreEquivalent(new[] { second.transform }, DrawScope().Streets);
        }

        [Test]
        public void AForcedReadKeepsTheGuiSnapshotAndReadsFreshRulesOutsideGui()
        {
            var first = new GameObject("Chosen_first");
            tool.Areas().areas.Add(new ProbeArea { kind = ProbeAreaKind.Street, namePrefix = "Chosen_" });
            var before = CurrentScope();
            first.name = "Not chosen";
            var second = new GameObject("Chosen_second");

            // A room-list refresh can require current rules before the areas' own throttle expires. It still cannot scan in GUI.
            Assert.AreSame(before, DrawScope(force: true));
            Assert.AreEqual(1, PendingReads);
            Assert.IsFalse(before.Streets.Contains(second.transform));

            var current = CurrentScope(force: true);
            CollectionAssert.AreEquivalent(new[] { second.transform }, current.Streets);
            Assert.AreEqual(0, PendingReads, "The synchronous force read supersedes the queued view refresh.");
            Assert.AreSame(current, DrawScope());
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ACapturedCallbackDoesNotReadAgainAfterASynchronousRefresh(bool beforeRun)
        {
            var first = new GameObject("Chosen_first");
            tool.Areas().areas.Add(new ProbeArea { kind = ProbeAreaKind.Street, namePrefix = "Chosen_" });
            DrawScope();
            // The callback may already be on its way when an earlier one starts a synchronous read.
            var captured = UiLater.Waiting()
                .Single(callback => ReferenceEquals(callback.Target, tool) && callback.Method.Name == nameof(LightProbesTool.RefreshAreaScopeAfterGui));
            if (beforeRun)
            {
                tool.RefreshBeforeRun(() => { });
                Pump();
            }
            else
                CurrentScope(force: true);
            var fresh = CurrentScope();
            CollectionAssert.AreEquivalent(new[] { first.transform }, fresh.Streets);
            Assert.AreEqual(0, PendingReads);

            var second = new GameObject("Chosen_second");
            captured();
            Assert.AreSame(fresh, CurrentScope(), "The captured callback was cancelled even though the tab remains active.");
            Assert.IsFalse(fresh.Streets.Contains(second.transform), "No second hierarchy read ran after the synchronous snapshot.");
            Assert.AreEqual(0, PendingReads);
        }

        [Test]
        public void ACalculationReadsFreshStructureEvenBeforeThePendingViewRead()
        {
            ByStructure();
            DrawScope();
            Assert.AreEqual(1, PendingReads);
            var first = Room("First unlisted room", Vector3.zero);

            bool started = false;
            tool.RefreshBeforeRun(() => started = true);
            Assert.AreEqual(0, PendingReads, "The run's own read supersedes the pending view read.");
            Pump();
            Assert.IsTrue(started, "The run starts once the areas are read.");
            Assert.IsTrue(CurrentScope().Rooms.Contains(first.transform));

            // No editor update, hierarchy event or area version bump between the new room and the next run.
            var second = Room("Second unlisted room", Vector3.right * 10f);
            tool.RefreshBeforeRun(() => { });
            Pump();
            CollectionAssert.AreEquivalent(new[] { first.transform, second.transform }, CurrentScope().Rooms);
        }

        // An enabled Volume with no bounds: no calculation starts, the header names the area; a box given to it, or a collider put on
        // its object, brings back the line of the result still on screen.
        [TestCase(true)]
        [TestCase(false)]
        public void AVolumeWithoutBoundsStartsNoCalculationUntilItHasSome(bool byBox)
        {
            var marker = new GameObject("MLP Group 0");
            var area = new ProbeArea { name = marker.name, kind = ProbeAreaKind.Volume, objects = new List<ProbeAreaObject> { ProbeAreaSet.Reference(marker.transform) } };
            tool.Areas().areas.Add(area);
            var shown = new ProbeRunResult();
            shown.Candidates.Add(new ProbeCandidate { status = ProbeCandidateStatus.Accepted });
            tool.SetRunOutcome(SceneManager.GetActiveScene(), shown, 1, false, null);
            string line = tool.StatusText;
            Assert.IsNotEmpty(line);
            // A run over it was cancelled: the result stands again with its line, and what the header says of that run is not true
            // any more once the next start is refused.
            tool.PutResultAside(SceneManager.GetActiveScene(), null);
            tool.SetRunOutcome(SceneManager.GetActiveScene(), null, 1, true, null);
            Assert.That(tool.StatusText, Does.Contain("the result from before stands"));

            for (int press = 0; press < 2; press++)
            {
                ProbeStructureIntegrationFixture.Invoke(tool, "StartCalculation");
                Pump();
                Assert.AreEqual(UiState.Error, tool.StatusState);
                Assert.That(tool.StatusText, Does.Contain("\"MLP Group 0\" has no bounds"));
                Assert.IsNull(UiJob.Current, "Nothing goes on");
                tool.ReadVolumeProblem();
                Assert.AreEqual(tool.StatusText, VolumeProblem(), "The view's own look at the areas says the same");
            }

            if (byBox)
                area.boxes.Add(new ProbeAreaBox { center = Vector3.zero, size = Vector3.one * 10f });
            else
                marker.AddComponent<BoxCollider>();
            tool.Areas().version++;
            CurrentScope(force: true);
            tool.ReadVolumeProblem();
            Assert.IsNull(VolumeProblem());
            Assert.AreNotEqual(UiState.Error, tool.StatusState);
            Assert.AreEqual(line, tool.StatusText);
        }

        // The refusal in the header follows the areas: of two Volumes without bounds, the one switched off is no longer named, and
        // with the last one off nothing is refused. A status of something else is left as it is.
        [Test]
        public void TheRefusalNamesOnlyTheVolumesStillInTheWay()
        {
            var first = new ProbeArea { name = "First", kind = ProbeAreaKind.Volume };
            var second = new ProbeArea { name = "Second", kind = ProbeAreaKind.Volume };
            tool.Areas().areas.AddRange(new[] { first, second });
            ProbeStructureIntegrationFixture.Invoke(tool, "StartCalculation");
            Pump();
            Assert.That(tool.StatusText, Does.Contain("\"First\", \"Second\" have no bounds"));

            first.enabled = false;
            tool.Areas().version++;
            CurrentScope(force: true);
            tool.ReadVolumeProblem();
            Assert.AreEqual(UiState.Error, tool.StatusState);
            Assert.That(tool.StatusText, Does.Contain("The Volume \"Second\" has no bounds"));
            // The rooms found by their geometry too: refused by name, before anything is said of the list's rooms.
            tool.SetStatus("", false);
            tool.StartBoxRoomsRun(() => new List<(string room, ProbeTurnedBox box)>(), null, "Every room found is already in the list");
            Pump();
            Assert.That(tool.StatusText, Does.Contain("The Volume \"Second\" has no bounds"));

            tool.SetStatus("Something else", false);
            second.enabled = false;
            tool.ReadVolumeProblem();
            Assert.IsNull(VolumeProblem(), "Without a Volume that is on there is nothing to read");
            Assert.AreEqual("Something else", tool.StatusText);
        }

        // The areas' file goes while the tab is open (changes discarded in version control): the tab says so in every step and
        // puts them back in one Undo step.
        [Test]
        public void AreasThatLeftTheProjectAreOfferedAndPutBack()
        {
            LoseTheStreet();
            Assert.IsEmpty(tool.Areas().areas);
            Assert.That(tool.StatusText, Does.Contain("gone from the project's files"));
            Assert.AreEqual(UiState.Warning, StateOfAreas());
            Assert.AreEqual("1 area to restore", tool.StepState(LightProbesTool.Step.Areas));
            Assert.AreEqual(LightProbesNext.Kind.Areas, Next());

            Undo.IncrementCurrentGroup();
            tool.RestoreAreas();
            Undo.IncrementCurrentGroup();
            tool.ReadLostAreas();
            Assert.AreEqual("Street", tool.Areas().areas.Single().name);
            Assert.AreEqual(UiState.Ok, StateOfAreas());
            Assert.AreEqual(LightProbesNext.Kind.Calculate, Next());
            Assert.AreEqual("Street", ProbeAreaSet.Load(firstPath).areas.Single().name, "In the project's file again");

            Undo.PerformUndo();
            tool.TakeUndo();
            tool.ReadLostAreas();
            Assert.IsEmpty(tool.Areas().areas, "One step takes them out");
            Assert.AreEqual(UiState.Warning, StateOfAreas(), "and has them offered again");
            Assert.That(tool.StatusText, Does.Contain("Step 1 offers them back"));
            Assert.AreEqual("Street", ProbeAreaSet.Load(firstPath).LostNow().Single().name);
            Undo.PerformRedo();
            tool.TakeUndo();
            tool.ReadLostAreas();
            Assert.AreEqual("Street", tool.Areas().areas.Single().name);
            Assert.AreEqual(UiState.Ok, StateOfAreas());
            Assert.IsNull(ProbeAreaSet.Load(firstPath).Lost);
        }

        [Test]
        public void AreasLeftOutAreNotOfferedAgain()
        {
            LoseTheStreet();
            tool.LeaveLostAreas();
            tool.ReadLostAreas();
            Assert.AreEqual(UiState.Skipped, StateOfAreas());
            Assert.AreEqual(LightProbesNext.Kind.Calculate, Next());
            Assert.IsNull(ProbeAreaSet.Load(firstPath).Lost);
        }

        [Test]
        public void TheWordsOfALossStayWithItsScene()
        {
            LoseTheStreet();
            Assert.That(tool.StatusText, Does.Contain("gone from the project's files"));
            NewScene();
            tool.ReadLostAreas();
            Assert.That(tool.StatusText ?? "", Does.Not.Contain("gone from the project's files"));
            Assert.AreEqual(UiState.Skipped, StateOfAreas());
        }

        // The scene opened with another file in the project than this computer knew: said by the first read too.
        [Test]
        public void AreasReplacedWhileTheTabWasClosedAreSaid()
        {
            tool.Areas().areas.Add(new ProbeArea { name = "Street", kind = ProbeAreaKind.Street });
            tool.Areas().Save();
            File.WriteAllText(ProbeDraft.PathFor(ProbeAreaSet.Folder, firstPath), JsonUtility.ToJson(new ProbeAreaSet { scenePath = firstPath }, true));
            NewScene();
            tool.ReadLostAreas();
            SceneManager.SetActiveScene(SceneManager.GetSceneByPath(firstPath));
            tool.ReadLostAreas();
            Assert.IsEmpty(tool.Areas().areas);
            Assert.That(tool.StatusText, Does.Contain("Those known here before are kept"));
        }

        UiState? StateOfAreas() => tool.StateOf(LightProbesTool.Step.Areas, false);

        LightProbesNext.Kind Next()
        {
            ProbeStructureIntegrationFixture.Invoke(tool, "ReadNext");
            return ProbeStructureIntegrationFixture.Get<LightProbesNext.Kind>(tool, "next");
        }

        void LoseTheStreet()
        {
            tool.Areas().areas.Add(new ProbeArea { name = "Street", kind = ProbeAreaKind.Street });
            tool.Areas().Save();
            File.Delete(ProbeDraft.PathFor(ProbeAreaSet.Folder, firstPath));
            ProbeStructureIntegrationFixture.Invoke(tool, "TakeAreasFromDisk");
            tool.ReadLostAreas();
        }

        string VolumeProblem() => ProbeStructureIntegrationFixture.Get<string>(tool, "volumeProblem");

        [Test]
        public void ASceneSwitchNeverDrawsThePreviousScenesAreaScope()
        {
            var first = new GameObject("Chosen_first");
            var firstSet = tool.Areas();
            firstSet.areas.Add(new ProbeArea { kind = ProbeAreaKind.Street, namePrefix = "Chosen_" });
            var before = CurrentScope();
            firstSet.version++;
            DrawScope();
            Assert.AreEqual(1, PendingReads);

            NewScene();
            var second = new GameObject("Chosen_second");
            tool.Areas().areas.Add(new ProbeArea { kind = ProbeAreaKind.Street, namePrefix = "Chosen_" });
            var pending = DrawScope();
            Assert.AreNotSame(before, pending);
            Assert.IsFalse(pending.Streets.Contains(first.transform));
            Assert.AreEqual(1, PendingReads);

            tool.RefreshAreaScopeAfterGui();
            Pump();
            CollectionAssert.AreEquivalent(new[] { second.transform }, DrawScope().Streets);
        }

        [Test]
        public void RoomListDoesNotBuildFromAnUnreadAreaScope()
        {
            Room("Area_0", Vector3.zero);
            var chosen = Room("Unlisted room", Vector3.right * 10f);
            ByStructure();
            Assert.IsEmpty(tool.ReadZones(inGui: true), "Even a rules-named room must not produce a partial identity list.");
            Assert.AreEqual(1, PendingReads);
            tool.RefreshAreaScopeAfterGui();
            Pump();
            Assert.IsTrue(tool.ReadZones(inGui: true).Values.Any(bounds => bounds.Contains(Vector3.right * 10f + Vector3.up * 1.5f)));

            NewScene();
            var next = Room("Next unlisted room", Vector3.right * 20f);
            ByStructure();
            Assert.IsEmpty(tool.ReadZones(inGui: true), "The previous scene's keys must not be published.");
            tool.RefreshAreaScopeAfterGui();
            Pump();
            Assert.IsTrue(tool.ReadZones(inGui: true).Values.Any(bounds => bounds.Contains(Vector3.right * 20f + Vector3.up * 1.5f)));
        }

        [Test]
        public void LeavingTheTabCancelsItsReadAndTheCallbackDoesNotReviveIt()
        {
            var marker = new GameObject("Unread marker");
            var item = new ProbeAreaObject { path = marker.name };
            tool.Areas().areas.Add(new ProbeArea { kind = ProbeAreaKind.Street, objects = new List<ProbeAreaObject> { item } });
            DrawScope();
            Assert.AreEqual(1, PendingReads);

            tool.OnDeactivate();
            Assert.AreEqual(0, PendingReads);
            tool.RefreshAreaScopeAfterGui();
            Assert.IsNull(UiJob.Current, "A callback already handed to the editor starts no read after deactivation.");
            Assert.IsNull(item.found, "A callback already handed to the editor must also respect deactivation.");
            tool.OnWindowClosing();
            Assert.AreEqual(0, PendingReads);
        }

        [Test]
        public void ACancelledReadIsNotStartedAgainByAForcedRefresh()
        {
            tool.Areas().areas.Add(new ProbeArea { kind = ProbeAreaKind.Street, namePrefix = "Chosen_" });
            DrawScope();
            Assert.AreEqual(1, PendingReads);
            tool.RefreshAreaScopeAfterGui();
            var job = UiJob.Current;
            Assert.IsNotNull(job, "A read was started");
            job.Cancel();
            CollisionGenerateJobTests.Pump(job);
            Assert.IsNull(UiJob.Current);

            // The room list's refresh after a hierarchy change forces a read: still none after the user's cancel, and the list
            // is not read in the event from the old scope either.
            DrawScope(force: true);
            Assert.AreEqual(0, PendingReads, "A cancelled read stays stopped until the areas change or the tab is opened again.");

            tool.Areas().version++;
            DrawScope();
            Assert.AreEqual(1, PendingReads, "An edit of the areas reads them again.");
        }

        // The read timestamps put past the throttle: the next frame reads again what is stale.
        void PastThrottle()
        {
            foreach (var name in new[] { "zonesReadAt", "areaScopeReadAt" })
                typeof(LightProbesTool).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).SetValue(tool, -1000.0);
        }

        [Test]
        public void ACancelledStaleReadKeepsTheRoomListOnScreen()
        {
            Room("Area_0", Vector3.zero);
            Assert.IsEmpty(tool.ReadZones(inGui: true));
            tool.RefreshAreaScopeAfterGui();
            Pump();
            var listed = tool.ReadZones(inGui: true);
            Assert.IsNotEmpty(listed, "The room list was read");

            Room("Area_1", Vector3.right * 20f);
            tool.OnHierarchyChanged();
            PastThrottle();
            Assert.AreSame(listed, tool.ReadZones(inGui: true), "A stale list stays on screen while its read is queued");
            tool.RefreshAreaScopeAfterGui();
            var read = UiJob.Current;
            Assert.IsNotNull(read, "The stale scope is read again");
            read.Cancel();
            CollisionGenerateJobTests.Pump(read);

            PastThrottle();
            Assert.AreSame(listed, tool.ReadZones(inGui: true), "No room list is read in the GUI event from the scope whose read was cancelled");
            Assert.AreEqual(0, PendingReads);
        }

        [Test]
        public void AStartWaitingForTheReadGoesOnWhenTheTabIsLeftAndIsDroppedWhenTheWindowCloses()
        {
            tool.Areas().areas.Add(new ProbeArea { kind = ProbeAreaKind.Street, namePrefix = "Chosen_" });
            DrawScope();
            tool.RefreshAreaScopeAfterGui();
            var read = UiJob.Current;
            Assert.IsNotNull(read, "A read was started");
            bool waited = false;
            tool.AfterAreaRead(() => waited = true);
            Assert.IsFalse(waited, "A start waits for the read in flight");
            CollisionGenerateJobTests.Pump(read);
            Assert.IsTrue(waited, "and follows its end");

            tool.Areas().version++;
            DrawScope();
            tool.RefreshAreaScopeAfterGui();
            read = UiJob.Current;
            Assert.IsNotNull(read, "A second read was started");
            bool behind = false;
            tool.AfterAreaRead(() => behind = true);
            tool.OnDeactivate();
            Assert.IsFalse(behind, "The view's read is asked to stop, not over yet");
            CollisionGenerateJobTests.Pump(read);
            Assert.IsTrue(behind, "The tab left meanwhile: what the user started goes on");
            Assert.IsNull(UiJob.Current);

            tool.OnActivate(null, null);
            DrawScope();
            tool.RefreshAreaScopeAfterGui();
            read = UiJob.Current;
            Assert.IsNotNull(read, "A third read was started");
            bool dropped = true;
            tool.AfterAreaRead(() => dropped = false);
            tool.OnDeactivate();
            tool.OnWindowClosing();
            CollisionGenerateJobTests.Pump(read);
            Assert.IsTrue(dropped, "The window is gone: nothing starts in it");
            Assert.IsNull(UiJob.Current);
        }

        // A calculation reads the areas itself before it starts: that read is the calculation's, not the view's.
        [Test]
        public void ACalculationsOwnReadGoesOnWhenTheTabIsLeftAndShownAgain()
        {
            tool.Areas().areas.Add(new ProbeArea { kind = ProbeAreaKind.Street, namePrefix = "Chosen_" });
            bool started = false;
            tool.RefreshBeforeRun(() => started = true);
            var read = UiJob.Current;
            Assert.IsNotNull(read, "The start reads the areas");
            tool.OnDeactivate();
            Assert.IsTrue(read.IsRunning);
            tool.OnActivate(null, null);
            Assert.IsTrue(read.IsRunning);
            CollisionGenerateJobTests.Pump(read);
            Assert.IsTrue(started, "Neither leaving the tab nor the return stopped it");

            started = false;
            tool.RefreshBeforeRun(() => started = true);
            read = UiJob.Current;
            Assert.IsNotNull(read);
            tool.OnDeactivate();
            tool.OnWindowClosing();
            CollisionGenerateJobTests.Pump(read);
            Assert.IsFalse(started, "The window is gone: nothing starts in it");
            Assert.IsNull(UiJob.Current);
        }

        [Test]
        public void TakingStructureRoomsReenablesTheExistingAreaWithoutLosingItsContents()
        {
            var room = Room("Unlisted room", Vector3.zero);
            var area = ByStructure(enabled: false);
            area.name = "My rooms";
            var box = new ProbeAreaBox { center = Vector3.right * 20f };
            var reference = new ProbeAreaObject { path = "Missing manual room" };
            area.boxes.Add(box);
            area.objects.Add(reference);
            var set = tool.Areas();
            Assert.IsFalse(LightProbesTool.StructureRoomsTaken(set), "The view must offer Take These Rooms again.");
            Assert.IsFalse(set.Resolve(SceneManager.GetActiveScene()).Rooms.Contains(room.transform));

            tool.TakeStructureRooms();
            Assert.AreSame(area, set.areas.Single());
            Assert.IsTrue(LightProbesTool.StructureRoomsTaken(set));
            Assert.AreEqual("My rooms", area.name);
            Assert.AreSame(box, area.boxes.Single());
            Assert.AreSame(reference, area.objects.Single());
            Assert.IsTrue(set.Resolve(SceneManager.GetActiveScene()).Rooms.Contains(room.transform));
            int version = set.version;
            tool.TakeStructureRooms();
            Assert.AreEqual(version, set.version, "Taking already active structure rooms is a no-op.");
            Assert.AreEqual(1, set.areas.Count);
        }

        // The report on screen follows Take These Rooms: the warning that the rooms' walls are under no shell container goes
        // without Analyse Again, as the next analysis would give it.
        [Test]
        public void TakingStructureRoomsRefreshesTheReportOnScreen()
        {
            Room("Unlisted room", Vector3.zero);
            Room("Second unlisted room", Vector3.right * 20f);
            tool.AnalyseStructure();
            Pump();
            Assert.AreEqual(2, tool.StructureReport.Found);
            Assert.IsTrue(tool.StructureReport.Problems.Any(problem => problem.kind == ProbeStructureProblemKind.ShellContainer),
                "Before the rooms are taken their walls are under no container the rules name");

            tool.TakeStructureRooms();
            Pump();
            Assert.AreEqual(2, tool.StructureReport.Found, "The same rooms");
            StringAssert.Contains("2 rooms more", tool.StatusText, "The status counts the rooms of the report as taken");
            Assert.IsFalse(tool.StructureReport.Problems.Any(problem => problem.kind == ProbeStructureProblemKind.ShellContainer),
                "Taken by structure, what holds the walls is read as the shell");
        }

        [Test]
        public void AStructureFlagOnAnotherKindDoesNotHideTakingRooms()
        {
            var street = new ProbeArea { kind = ProbeAreaKind.Street, structure = true };
            var set = tool.Areas();
            set.areas.Add(street);
            Assert.IsFalse(LightProbesTool.StructureRoomsTaken(set));

            tool.TakeStructureRooms();
            Assert.AreEqual(2, set.areas.Count);
            Assert.AreSame(street, set.areas[0]);
            Assert.IsTrue(set.areas[1].enabled);
            Assert.AreEqual(ProbeAreaKind.Rooms, set.areas[1].kind);
            Assert.IsTrue(LightProbesTool.StructureRoomsTaken(set));
        }

        static GameObject Room(string name, Vector3 at)
        {
            var room = new GameObject(name);
            var shell = new GameObject("Shell");
            shell.transform.SetParent(room.transform, false);
            Piece(shell.transform, at, new Vector3(4f, .2f, 4f));
            Piece(shell.transform, at + new Vector3(0f, 1.5f, 2f), new Vector3(4f, 3f, .2f));
            Piece(shell.transform, at + new Vector3(0f, 1.5f, -2f), new Vector3(4f, 3f, .2f));
            Piece(shell.transform, at + new Vector3(2f, 1.5f, 0f), new Vector3(.2f, 3f, 4f));
            Piece(shell.transform, at + new Vector3(-2f, 1.5f, 0f), new Vector3(.2f, 3f, 4f));
            // A ceiling: a found room is a place a player stands in under a roof.
            Piece(shell.transform, at + new Vector3(0f, 3f, 0f), new Vector3(4f, .2f, 4f));
            return room;
        }

        static void Piece(Transform parent, Vector3 at, Vector3 size)
        {
            var piece = GameObject.CreatePrimitive(PrimitiveType.Cube);
            piece.transform.SetParent(parent, false);
            piece.transform.position = at;
            piece.transform.localScale = size;
        }
    }
}
