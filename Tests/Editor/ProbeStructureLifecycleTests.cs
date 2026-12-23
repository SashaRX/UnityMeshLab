using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.UnityMeshLab.Tests
{
    // PR976: calculate orchestration and persisted user intent. These are real scene/UiJob/ProbeRun tests, deliberately
    // separate from PR974's stair geometry, corner and FixLeak quality tests.
    // No [NonParallelizable]: Unity's test framework ships NUnit 3.5, which has no such attribute; EditMode runs one test at a time.
    public sealed class ProbeStructureLifecycleTests
    {
        ProbeStructureIntegrationFixture fixture;

        [SetUp]
        public void SetUp() => fixture = new ProbeStructureIntegrationFixture();

        [TearDown]
        public void TearDown() => fixture?.Dispose();

        [Test]
        public void CalculateReadsStructureAndProducesMeasuredRoomProbesWithoutWritingTheScene()
        {
            var room = fixture.CreateRoom("Garage", Vector3.zero);
            // Persisted keys from an earlier session are essential: otherwise TickNew would hide a missing default tick.
            fixture.Seen.Add(room.name);
            byte[] sceneBefore = File.ReadAllBytes(fixture.Scene.path);
            var renderersBefore = room.GetComponentsInChildren<MeshRenderer>().Select(renderer => renderer.GetInstanceID()).ToArray();

            var result = fixture.StartAndFinish();

            ProbeStructureIntegrationFixture.AssertCalculated(result, room.name);
            Assert.Contains(room.transform, fixture.Scope.StructureRooms.ToList());
            Assert.IsTrue(fixture.Tool.Areas().structureByDefault);
            Assert.IsFalse(fixture.Tool.Areas().structureTickPending);
            Assert.AreEqual(1, fixture.Tool.Areas().areas.Count(area => area.kind == ProbeAreaKind.Rooms && area.structure));
            Assert.IsFalse(ProbeAreaSet.Load(fixture.Scene.path).structureTickPending, "The completed start is persisted for this scene.");
            CollectionAssert.AreEqual(sceneBefore, File.ReadAllBytes(fixture.Scene.path), "Calculate never saves the generated test scene.");
            CollectionAssert.AreEquivalent(renderersBefore, room.GetComponentsInChildren<MeshRenderer>().Select(renderer => renderer.GetInstanceID()));
            Assert.IsEmpty(fixture.Scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<LightProbeGroup>(true)),
                "Calculate produces a result; only the separate Write action creates scene probe groups.");
        }

        [UnityTest]
        public IEnumerator ShippedDefaultCompletesPlayerSpaceDiscoveryAndBothCalculationPhases()
        {
            var room = fixture.CreateRoom("Workshop_DefaultRoute", Vector3.zero);
            fixture.Seen.Add(room.name);
            fixture.SetState("roomsFromGeometry", true);
            // Deliver the fixture's queued hierarchy/ObjectChangeEvents before the read begins. A real scene edit during
            // PlayerSpace is intentionally rejected by production, and the setup edits must not look like such an edit.
            yield return null;
            yield return null;
            Physics.SyncTransforms();
            var reading = fixture.StartRead();
            var observedRuns = new HashSet<ProbeRun>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            // The default route has intentional run == null gaps: PlayerSpace -> Later(FindRooms) -> UiJob ->
            // Later(CalculateWithFoundRooms) -> room/open-space ProbeRun. Only the published final result ends this wait.
            while (fixture.Result == null || fixture.Result.SpaceOnly || fixture.Running != null || fixture.Tool.Busy)
            {
                if (fixture.Running != null) observedRuns.Add(fixture.Running);
                Assert.IsFalse(ProbeStructureIntegrationFixture.Get<bool>(fixture.Tool, "statusIsError"),
                    ProbeStructureIntegrationFixture.Get<string>(fixture.Tool, "status"));
                Assert.Less(clock.Elapsed.TotalSeconds, 180,
                    "The default calculation did not publish its final result across deferred jobs: "
                    + ProbeStructureIntegrationFixture.Get<string>(fixture.Tool, "status"));
                // No manual global delayCall invocation and no fabricated finder callback: Unity drives its own updates.
                yield return null;
            }

            Assert.IsFalse(reading.IsRunning);
            Assert.GreaterOrEqual(observedRuns.Count, 2, "The player-space prepass and final calculation must be different real runs.");
            var space = ProbeStructureIntegrationFixture.Get<ProbeRunResult>(fixture.Tool, "spaceRead");
            Assert.IsNotNull(space, "The prepass must succeed, not fall back through CalculateWithoutFoundRooms.");
            Assert.IsTrue(space.SpaceOnly);
            Assert.IsNotNull(space.Outdoor?.Surface, "The successful prepass must retain the actual player-space surface.");
            Assert.AreSame(space, ProbeStructureIntegrationFixture.Get<ProbeRunResult>(fixture.Tool, "foundRoomsOf"),
                "The real finder UiJob must publish its result from that prepass before Calculate continues.");
            Assert.IsNotNull(ProbeStructureIntegrationFixture.Get<List<ProbeFoundRoom>>(fixture.Tool, "foundRooms"));
            var result = fixture.Result;
            Assert.IsFalse(result.Interrupted);
            Assert.AreEqual(fixture.Scene.path, result.ScenePath);
            Assert.IsNotNull(result.RoomsHalf, "The final room phase must be retained in the completed combined calculation.");
            Assert.IsNotNull(result.OpenSpace, "Calculate must also complete its real open-space phase.");
            ProbeStructureIntegrationFixture.AssertCalculated(result, room.name);
            CollectionAssert.AreEquivalent(new[] { room.name }, fixture.Selected);
            Assert.Contains(room.transform, fixture.Scope.StructureRooms.ToList());
            Assert.IsFalse(fixture.Tool.Areas().structureTickPending);
            Assert.IsFalse(ProbeAreaSet.Load(fixture.Scene.path).structureTickPending);
            Assert.IsNull(fixture.Running);
            Assert.IsNull(UiJob.Current);
        }

        [Test]
        public void CancelledAreaReadKeepsTheDefaultPendingUntilTheRetryReallyStarts()
        {
            var room = fixture.CreateRoom("Workshop", Vector3.zero);
            fixture.Seen.Add(room.name);
            var read = fixture.StartRead();
            Assert.IsTrue(fixture.Tool.Areas().structureTickPending);
            read.Advance();
            Assert.IsTrue(read.IsRunning, "Cancel interrupts the read after it has entered its real sliced stage.");
            read.Cancel();
            ProbeStructureIntegrationFixture.CompleteRead(read);

            Assert.IsNull(fixture.Running);
            Assert.IsNull(fixture.Result);
            Assert.IsFalse(fixture.Selected.Contains(room.name), "Cancellation must not publish the unstarted selection.");
            Assert.IsTrue(ProbeAreaSet.Load(fixture.Scene.path).structureTickPending);

            var result = fixture.StartAndFinish();

            ProbeStructureIntegrationFixture.AssertCalculated(result, room.name);
            Assert.IsFalse(fixture.Tool.Areas().structureTickPending);
            Assert.AreEqual(1, fixture.Tool.Areas().areas.Count(area => area.kind == ProbeAreaKind.Rooms && area.structure));
        }

        [Test]
        public void SceneBStartDoesNotConsumeSceneAsDroppedReadAndReturnToAReallyCalculates()
        {
            var firstScene = fixture.Scene;
            var firstRoom = fixture.CreateRoom("Garage_A", Vector3.zero);
            fixture.Seen.Add(firstRoom.name);
            var firstRead = fixture.StartRead();
            var firstSet = fixture.Tool.Areas();
            firstRead.Advance();
            Assert.IsTrue(firstRead.IsRunning);

            var secondScene = fixture.CreateScene("Second");
            var secondRoom = fixture.CreateRoom("Cafe_B", Vector3.right * 30f);
            fixture.Seen.Add(secondRoom.name);
            ProbeStructureIntegrationFixture.CompleteRead(firstRead);
            Assert.IsNull(fixture.Running, "The completed read of A cannot start a calculation in B.");
            Assert.IsFalse(fixture.Selected.Contains(firstRoom.name));
            Assert.IsTrue(firstSet.structureTickPending);

            ProbeStructureIntegrationFixture.AssertCalculated(fixture.StartAndFinish(), secondRoom.name);
            Assert.IsFalse(ProbeAreaSet.Load(secondScene.path).structureTickPending);
            Assert.IsTrue(ProbeAreaSet.Load(firstScene.path).structureTickPending, "B must not acknowledge A's saved pending flag.");

            fixture.ActivateScene(firstScene);
            ProbeStructureIntegrationFixture.AssertCalculated(fixture.StartAndFinish(), firstRoom.name);
            Assert.IsFalse(ProbeAreaSet.Load(firstScene.path).structureTickPending);
        }

        [Test]
        public void LeavingTheTabDuringTheReadCalculatesBehindIt()
        {
            var room = fixture.CreateRoom("Entrance", Vector3.zero);
            fixture.Seen.Add(room.name);
            var read = fixture.StartRead();
            read.Advance();
            Assert.IsTrue(read.IsRunning);
            var draft = ProbeStructureIntegrationFixture.Get<ProbeDraft>(fixture.Tool, "draft");
            fixture.Tool.OnDeactivate();
            ProbeStructureIntegrationFixture.CompleteRead(read);

            Assert.IsNotNull(fixture.Running, "The calculation goes on when the tab is left, as every tab's work does.");
            Assert.AreSame(draft, ProbeStructureIntegrationFixture.Get<ProbeDraft>(fixture.Tool, "draft"), "The draft is held behind another tab: its Undo steps are of it.");
            ProbeStructureIntegrationFixture.AssertCalculated(fixture.FinishRun(), room.name);
            CollectionAssert.Contains(fixture.Selected, room.name);
            Assert.IsFalse(ProbeAreaSet.Load(fixture.Scene.path).structureTickPending);

            var result = fixture.Result;
            fixture.Tool.OnActivate(null, null);
            Assert.AreSame(result, fixture.Result, "The return to the tab shows it.");
        }

        // The rooms are looked for between two parts of the calculation, as a job. Another tab's job may hold the strip by then:
        // the calculation waits for its end behind that tab instead of being over with nothing calculated.
        [UnityTest]
        public IEnumerator ACalculationLeftBehindWaitsForAnotherTabsJob()
        {
            var room = fixture.CreateRoom("Workshop_Behind", Vector3.zero);
            fixture.SetState("roomsFromGeometry", true);
            // The setup's own hierarchy changes are delivered before the read begins: a scene edited during it is rejected.
            yield return null;
            yield return null;
            Physics.SyncTransforms();
            ProbeStructureIntegrationFixture.CompleteRead(fixture.StartRead());
            Assert.IsNotNull(fixture.Running, "The read of where the player can be is going on.");
            fixture.Tool.OnDeactivate();
            var work = (IUvToolOwnWork)fixture.Tool;
            var blocker = new UiJob("Another tab's work").InSlices("Holding the strip", OneStep);
            Assert.IsTrue(blocker.Start(pump: false));
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (fixture.Running != null)
                {
                    Assert.Less(clock.Elapsed.TotalSeconds, 180, "The read of where the player can be did not end.");
                    yield return null;
                }
                for (int i = 0; i < 5; i++)
                    yield return null;
                Assert.IsTrue(work.OwnWorkInFlight, "It waits, and the strip shows that it does: "
                    + ProbeStructureIntegrationFixture.Get<string>(fixture.Tool, "status"));
                Assert.IsNull(fixture.Result);
                Assert.AreSame(blocker, UiJob.Current);
            }
            finally
            {
                blocker.Cancel();
                ProbeStructureIntegrationFixture.CompleteRead(blocker);
            }
            var waiting = System.Diagnostics.Stopwatch.StartNew();
            while (fixture.Result == null || work.OwnWorkInFlight || fixture.Tool.Busy)
            {
                Assert.Less(waiting.Elapsed.TotalSeconds, 180, "The calculation did not go on after the other job: "
                    + ProbeStructureIntegrationFixture.Get<string>(fixture.Tool, "status"));
                yield return null;
            }
            ProbeStructureIntegrationFixture.AssertCalculated(fixture.Result, room.name);
        }

        // The tab opened again between the parts of a calculation forgets what it read of the scene: the next part reads it in
        // steps, as the first one did, also when another tab's job holds the strip, and never in one call on the main thread.
        [Test]
        public void ReturningBetweenTheCalculationsPartsReadsTheRoomsAgainInSteps()
        {
            var room = fixture.CreateRoom("Workshop_Return", Vector3.zero);
            fixture.Seen.Add(room.name);
            fixture.SetState("roomsFromGeometry", true);
            ProbeStructureIntegrationFixture.CompleteRead(fixture.StartRead());
            fixture.Tool.OnDeactivate();
            fixture.Tool.OnActivate(null, null);
            fixture.FinishRun(requireResult: false);
            Assert.IsNotNull(ProbeStructureIntegrationFixture.Get<ProbeRunResult>(fixture.Tool, "spaceRead"),
                ProbeStructureIntegrationFixture.Get<string>(fixture.Tool, "status"));
            Assert.IsNull(fixture.Scope, "The end of the read of where the player can be reads no areas.");

            UiLater.Tick();
            ProbeStructureIntegrationFixture.CompleteRead(UiJob.Current);
            var blocker = new UiJob("Another tab's work").InSlices("Holding the strip", OneStep);
            Assert.IsTrue(blocker.Start(pump: false));
            try
            {
                UiLater.Tick();
                Assert.IsNull(fixture.Running, "The rooms are not read: nothing starts with them yet.");
                Assert.IsNull(fixture.Scope, "Nor are they read in one call.");
                Assert.IsTrue(((IUvToolOwnWork)fixture.Tool).OwnWorkInFlight, "It waits for the other job.");
            }
            finally
            {
                blocker.Cancel();
                ProbeStructureIntegrationFixture.CompleteRead(blocker);
            }
            UiLater.Tick();
            Assert.IsNull(fixture.Running);
            ProbeStructureIntegrationFixture.CompleteRead(UiJob.Current);
            ProbeStructureIntegrationFixture.AssertCalculated(fixture.FinishRun(), room.name);
        }

        // Look for Rooms has the same two parts: the read of where the player can be is not thrown away because another tab's job
        // holds the strip at its end.
        [UnityTest]
        public IEnumerator LookingForRoomsWaitsForAnotherTabsJob()
        {
            fixture.CreateRoom("Workshop_Found", Vector3.zero);
            // The setup's own hierarchy changes are delivered before the read begins: a scene edited during it is rejected.
            yield return null;
            yield return null;
            Physics.SyncTransforms();
            ProbeStructureIntegrationFixture.Invoke(fixture.Tool, "FindRoomsAutomatically");
            ProbeStructureIntegrationFixture.CompleteRead(UiJob.Current);
            Assert.IsNotNull(fixture.Running, "The read of where the player can be is going on.");
            var work = (IUvToolOwnWork)fixture.Tool;
            var blocker = new UiJob("Another tab's work").InSlices("Holding the strip", OneStep);
            Assert.IsTrue(blocker.Start(pump: false));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                while (fixture.Running != null)
                {
                    Assert.Less(clock.Elapsed.TotalSeconds, 180, "The read of where the player can be did not end.");
                    yield return null;
                }
                for (int i = 0; i < 5; i++)
                    yield return null;
                Assert.IsTrue(work.OwnWorkInFlight, "It waits, and the strip shows that it does: "
                    + ProbeStructureIntegrationFixture.Get<string>(fixture.Tool, "status"));
                Assert.AreSame(blocker, UiJob.Current);
            }
            finally
            {
                blocker.Cancel();
                ProbeStructureIntegrationFixture.CompleteRead(blocker);
            }
            while (work.OwnWorkInFlight || fixture.Tool.Busy)
            {
                Assert.Less(clock.Elapsed.TotalSeconds, 180, "The rooms were not looked for after the other job.");
                yield return null;
            }
            var read = ProbeStructureIntegrationFixture.Get<ProbeRunResult>(fixture.Tool, "spaceRead");
            Assert.IsNotNull(read, ProbeStructureIntegrationFixture.Get<string>(fixture.Tool, "status"));
            Assert.AreSame(read, ProbeStructureIntegrationFixture.Get<ProbeRunResult>(fixture.Tool, "foundRoomsOf"), "The rooms were looked for in that read.");
            Assert.IsNull(fixture.Result, "Nothing is calculated after it.");
        }

        [Test]
        public void AreaEditedDuringTheReadIsDiscardedAndTheRetryUsesTheNewExclusion()
        {
            var kept = fixture.CreateRoom("Garage_Kept", Vector3.zero);
            var excluded = fixture.CreateRoom("Garage_Excluded", Vector3.right * 9f);
            fixture.Seen.AddRange(new[] { kept.name, excluded.name });
            var read = fixture.StartRead();
            read.Advance();
            Assert.IsTrue(read.IsRunning);
            Exclude(excluded);
            ProbeStructureIntegrationFixture.CompleteRead(read);

            Assert.IsNull(fixture.Running, "An area version change rejects the old callback.");
            Assert.IsTrue(fixture.Tool.Areas().structureTickPending);
            Assert.IsFalse(fixture.Selected.Contains(kept.name));
            ProbeStructureIntegrationFixture.AssertCalculated(fixture.StartAndFinish(), kept.name);
            Assert.IsFalse(fixture.Scope.StructureRooms.Contains(excluded.transform));
            Assert.IsFalse(fixture.Selected.Contains(excluded.name));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SwitchingOffOrDeletingTheDefaultAfterCancelledReadIsHonoured(bool delete)
        {
            var room = fixture.CreateRoom("FairStall", Vector3.zero);
            // A named control keeps this a real successful room calculation even with the structure area disabled.
            var named = fixture.CreateRoom("Area_Control", Vector3.right * 9f, "ShellByRule");
            fixture.Seen.Add(room.name);
            var read = fixture.StartRead();
            read.Cancel();
            ProbeStructureIntegrationFixture.CompleteRead(read);
            var set = fixture.Tool.Areas();
            var area = set.areas.Single(entry => entry.kind == ProbeAreaKind.Rooms && entry.structure);
            if (delete) set.areas.Remove(area);
            else area.enabled = false;
            set.Save();

            ProbeStructureIntegrationFixture.AssertCalculated(fixture.StartAndFinish(), named.name);

            Assert.IsFalse(fixture.Selected.Contains(room.name));
            Assert.IsFalse(fixture.Scope.StructureRooms.Contains(room.transform));
            Assert.IsFalse(set.structureTickPending);
            Assert.AreEqual(delete ? 0 : 1, set.areas.Count(entry => entry.kind == ProbeAreaKind.Rooms && entry.structure));
            if (!delete) Assert.IsFalse(area.enabled);
            // The user decision survives closing/reopening the tab and a second calculation, too.
            fixture.ReopenTool();
            ProbeStructureIntegrationFixture.AssertCalculated(fixture.StartAndFinish(), named.name);
            Assert.IsFalse(LightProbesTool.StructureRoomsTaken(fixture.Tool.Areas()));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AnExistingStructureAreaPreservesItsStateAndPreviouslyUntickedRoom(bool enabled)
        {
            var room = fixture.CreateRoom("Existing_Garage", Vector3.zero);
            var control = fixture.CreateRoom("Area_Control", Vector3.right * 9f, "ShellByRule");
            fixture.Seen.Add(room.name);
            var set = fixture.Tool.Areas();
            var area = new ProbeArea { name = "User rooms", kind = ProbeAreaKind.Rooms, structure = true, enabled = enabled };
            set.areas.Add(area);
            set.Save();

            ProbeStructureIntegrationFixture.AssertCalculated(fixture.StartAndFinish(), control.name);

            Assert.IsTrue(set.structureByDefault, "The migration records that the default has been considered.");
            Assert.IsFalse(set.structureTickPending, "An existing area never schedules the default's forced initial tick.");
            Assert.AreEqual(enabled, area.enabled);
            Assert.AreEqual(1, set.areas.Count(entry => entry.kind == ProbeAreaKind.Rooms && entry.structure));
            Assert.IsFalse(fixture.Selected.Contains(room.name), "An explicit area preserves the user's earlier untick.");
            Assert.AreEqual(enabled, fixture.Scope.StructureRooms.Contains(room.transform));
        }

        [Test]
        public void AStartRefusedByTheBusySchedulerKeepsItsDefaultForTheRetry()
        {
            var room = fixture.CreateRoom("Garage", Vector3.zero);
            fixture.Seen.Add(room.name);
            var blocker = new UiJob("A separate operation").InSlices("Holding the strip", OneStep);
            Assert.IsTrue(blocker.Start(pump: false));
            try
            {
                ProbeStructureIntegrationFixture.Invoke(fixture.Tool, "StartCalculation");
                Assert.AreSame(blocker, UiJob.Current, "The refused read must not replace the current job.");
                Assert.IsNull(fixture.Running);
                Assert.IsTrue(ProbeAreaSet.Load(fixture.Scene.path).structureTickPending);
                Assert.IsFalse(fixture.Selected.Contains(room.name));
            }
            finally
            {
                blocker.Cancel();
                ProbeStructureIntegrationFixture.CompleteRead(blocker);
            }

            ProbeStructureIntegrationFixture.AssertCalculated(fixture.StartAndFinish(), room.name);
        }

        [Test]
        public void ExplicitExcludedObjectIsNeverAdoptedByTheFirstStructureDefault()
        {
            var kept = fixture.CreateRoom("Cafe", Vector3.zero);
            var excluded = fixture.CreateRoom("Garage_Excluded", Vector3.right * 9f);
            Exclude(excluded);
            fixture.Seen.AddRange(new[] { kept.name, excluded.name });

            ProbeStructureIntegrationFixture.AssertCalculated(fixture.StartAndFinish(), kept.name);

            Assert.IsFalse(fixture.Scope.StructureRooms.Contains(excluded.transform));
            Assert.IsFalse(fixture.Tool.ReadZones(inGui: false).ContainsKey(excluded.name));
            Assert.IsFalse(fixture.Selected.Contains(excluded.name));
            Assert.IsTrue(fixture.Scope.IsExcluded(excluded.transform));
        }

        [Test]
        public void RerunAndTabReloadPreserveTheUsersUntickedRoom()
        {
            var kept = fixture.CreateRoom("Cafe", Vector3.zero);
            var unticked = fixture.CreateRoom("Garage", Vector3.right * 9f);
            fixture.Seen.AddRange(new[] { kept.name, unticked.name });
            ProbeStructureIntegrationFixture.AssertCalculated(fixture.StartAndFinish(), kept.name, unticked.name);
            Assert.IsTrue(fixture.Selected.Remove(unticked.name), "The user unticks an already calculated room.");

            ProbeStructureIntegrationFixture.AssertCalculated(fixture.StartAndFinish(), kept.name);
            Assert.IsFalse(fixture.Selected.Contains(unticked.name));
            Assert.IsTrue(fixture.Scope.StructureRooms.Contains(unticked.transform), "The room remains discovered; only its user tick is off.");
            fixture.ReopenTool();
            ProbeStructureIntegrationFixture.AssertCalculated(fixture.StartAndFinish(), kept.name);
            Assert.IsFalse(fixture.Selected.Contains(unticked.name));
            Assert.IsFalse(ProbeAreaSet.Load(fixture.Scene.path).structureTickPending);
        }

        [Test]
        public void CancellationDuringARealCalculationReleasesItAndAllowsTheNextRun()
        {
            var room = fixture.CreateRoom("Workshop", Vector3.zero);
            fixture.Seen.Add(room.name);
            ProbeStructureIntegrationFixture.CompleteRead(fixture.StartRead());
            var cancelled = fixture.Running;
            Assert.IsNotNull(cancelled);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (fixture.Running != null && !cancelled.Waiting && clock.Elapsed.TotalSeconds < 30)
            {
                fixture.StepRun();
                System.Threading.Thread.Yield();
            }
            Assert.IsTrue(cancelled.Waiting, "Cancel must reach a real worker stage, not an unstarted ProbeRun.");
            cancelled.Cancel();
            fixture.FinishRun(requireResult: false);

            Assert.IsTrue(cancelled.Cancelled);
            Assert.IsTrue(cancelled.Finished);
            Assert.IsNull(fixture.Running);
            Assert.IsNull(UiJob.Current);
            // The room is ticked by the run that tells whether the player stands in it: a cancelled one told nothing.
            Assert.IsTrue(ProbeAreaSet.Load(fixture.Scene.path).structureTickPending, "A cancelled run decides no room.");
            Assert.IsFalse(fixture.Selected.Contains(room.name));
            ProbeStructureIntegrationFixture.AssertCalculated(fixture.StartAndFinish(), room.name);
            Assert.IsTrue(fixture.Selected.Contains(room.name));
            Assert.IsFalse(fixture.Tool.Areas().structureTickPending);
        }

        // The structure reads a room whose floor is a collider with nothing drawn (the player stands on it under the roof), and
        // the room's own space analysis finds no floor with free air over it, so the player reaches no place of the room's own.
        // A room with no floor collider at all is not read as a room by the structure. seen: a key kept from an earlier
        // session; else the rooms are new to the list, which ticks new rooms by itself.
        [TestCase(true)]
        [TestCase(false)]
        public void ARoomWithNoFloorToStandOnIsLeftToTheOpenSpace(bool seen)
        {
            var standing = fixture.CreateRoom("Garage_Floor", Vector3.zero);
            var nowhere = fixture.CreateRoom("Garage_NoFloor", Vector3.right * 9f, drawnFloor: false);
            if (seen) fixture.Seen.AddRange(new[] { standing.name, nowhere.name });

            var result = fixture.StartAndFinish();

            CollectionAssert.AreEquivalent(new[] { standing.transform, nowhere.transform }, fixture.Scope.StructureRooms, "Both are read from the structure.");
            Assert.IsNotNull(result.OpenSpace);
            CollectionAssert.DoesNotContain(result.OpenSpace.Outdoor.Scope.InteriorNames, nowhere.name, "Left already in the run that decides it.");
            CollectionAssert.AreEquivalent(new[] { standing.name }, fixture.Selected);
            Assert.IsTrue(result.Standing[standing.name]);
            Assert.IsFalse(result.Standing[nowhere.name], "Its own analysis finds the player nowhere in it.");
            // Both are calculated by the run that decides them; the one left gives its probes up.
            CollectionAssert.AreEquivalent(new[] { standing.name, nowhere.name }, (result.RoomsHalf ?? result).Zones);
            Assert.IsTrue((result.RoomsHalf ?? result).Accepted.Any(candidate => candidate.zone == standing.name));
            Assert.IsFalse(result.Accepted.Any(candidate => candidate.zone == nowhere.name), "A room left to the open space keeps no probe of its own.");
            Assert.IsFalse(fixture.Tool.Areas().structureTickPending, "The default is decided: the next Calculate does not ask again.");

            // Left, it is no longer an interior the open space keeps out of; and the user may still take it as a room.
            var again = fixture.StartAndFinish();
            Assert.IsNotNull(again.OpenSpace);
            CollectionAssert.DoesNotContain(again.OpenSpace.Outdoor.Scope.InteriorNames, nowhere.name);
            CollectionAssert.AreEquivalent(new[] { standing.name }, fixture.Selected);
            fixture.Selected.Add(nowhere.name);
            fixture.StartAndFinish();
            CollectionAssert.AreEquivalent(new[] { standing.name, nowhere.name }, fixture.Selected);
        }

        // A room the user unticked by hand while the first decision was still pending (a cancelled run, then None) stays
        // unticked: the calculation does not decide it for them.
        [Test]
        public void ARoomTheUserUntickedIsNotDecidedForThem()
        {
            var standing = fixture.CreateRoom("Garage_Floor", Vector3.zero);
            fixture.Seen.Add(standing.name);
            fixture.UserTicks.Add(standing.name);

            var result = fixture.StartAndFinish();

            CollectionAssert.DoesNotContain(fixture.Selected, standing.name);
            Assert.IsFalse((result.RoomsHalf ?? result).Standing.ContainsKey(standing.name), "The run was not asked to decide it.");
        }

        [Test]
        public void TheFirstDefaultTicksExactKeysForRoomsWithIdenticalNamesAndPaths()
        {
            var first = fixture.CreateRoom("Garage", Vector3.zero);
            var second = fixture.CreateRoom("Garage", Vector3.right * 9f);
            var keys = ProbeZoneKeys.Of(new[] { first.transform, second.transform });
            var expected = new[] { keys[first.transform], keys[second.transform] };
            Assert.AreNotEqual(expected[0], expected[1], "The fixture must exercise disambiguated room identities.");
            Assert.IsFalse(expected.Contains(first.name), "A bare-name fallback must be insufficient for this fixture.");
            // If these were new keys, ReadZones/TickNew would tick them and mask a broken TickStructureRooms.
            fixture.Seen.AddRange(expected);

            var result = fixture.StartAndFinish();

            CollectionAssert.IsSubsetOf(expected, fixture.Selected);
            ProbeStructureIntegrationFixture.AssertCalculated(result, expected);
            Assert.AreEqual(2, fixture.Scope.StructureRooms.Count);
        }

        void Exclude(GameObject room)
        {
            var set = fixture.Tool.Areas();
            set.areas.Add(new ProbeArea
            {
                kind = ProbeAreaKind.Exclude,
                name = "User exclusion",
                objects = new List<ProbeAreaObject> { new ProbeAreaObject { path = ProbeSceneCapture.PathOf(room.transform) } },
            });
            set.Save();
        }

        static IEnumerator<float> OneStep()
        {
            yield return 1f;
        }
    }
}
