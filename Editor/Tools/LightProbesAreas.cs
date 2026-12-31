// LightProbesAreas.cs — the Light Probes tab's steps and its Areas step. An area is a part of the open scene picked by hand:
// a street the open space is calculated over, a group of rooms, what is left out, or the volume nothing is calculated
// outside of (ProbeAreaSet, kept per scene in a file of the project). The step lists the areas in the settings column and shows the
// chosen one beside it: its objects, rule and boxes.
// The steps put the tab's work in order: areas, calculation, draft, after a bake.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    internal sealed partial class LightProbesTool
    {
        // Calculate: the rooms, then the open space around them. The values are saved: OpenSpace, a step of its own once, is shown
        // as Calculate.
        internal enum Step { Areas, Calculate, Draft, Bake, Groups, OpenSpace }

        static readonly string[] KindNames = { "Street", "Rooms", "Exclude", "Volume" };
        static readonly string[] KindHelp =
        {
            "Open ground: Calculate takes its colliders for the open ground, and a named room under it is no room",
            "Rooms: an object that holds named rooms is their group; an object that holds none is a room itself",
            "Left out: its objects are not read, and the open ground gets no probe in its boxes",
            "The calculation's volume: its boxes and the boxes round its objects. With one on, nothing outside is calculated: a room "
                + "whose middle is outside is not listed, and the open ground ends at the volume's sides",
        };
        // The objects missing from the scene that the warning names before "and N more".
        const int MissingShown = 6;

        ProbeAreaSet areas;
        // The same areas as Undo steps, while the tab shows them.
        ProbeAreaUndo areasUndo;
        // An Undo step of the areas was read back and the window was not told yet (TakeUndo).
        bool areasUndone;
        // The scene the areas belong to: an untitled scene keeps its areas when it is first saved under a path.
        Scene areasScene;
        // A box moved or sized by its handles since the mouse went down: written when the drag ends.
        bool boxDragged;
        ProbeAreaScope areaScope;
        int areaScopeVersion = -1;
        bool areaScopeQueued;
        // The box being edited in the Scene view: its area and its index there, -1 for none.
        int editArea = -1, editBox = -1;
        // The area the pane beside the list shows.
        int chosenArea;
        Vector2 areaScroll;
        // The chosen area's objects as the pane lists them, and the areas and scope they were looked up for.
        List<AreaObjectRow> areaRows;
        ProbeArea areaRowsOf;
        ProbeAreaScope areaRowsScope;
        // What the areas name and the scene no longer has, as the frame being drawn shows it.
        List<string> missingObjects;
        readonly BoxBoundsHandle boxHandle = new BoxBoundsHandle();

        // The open scene's areas, loaded when the scene changes.
        internal ProbeAreaSet Areas()
        {
            var scene = SceneManager.GetActiveScene();
            if (areas != null && areas.scenePath != scene.path && scene == areasScene)
                AreasFollowScene();
            // Another scene, even one with the same (empty) path as the last: its own areas.
            else if (areas == null || scene != areasScene || areas.scenePath != scene.path)
            {
                areasScene = scene;
                areas = KeptAreas(scene.path);
                ReleaseAreasUndo();
                areaScope = null;
                areaScopeVersion = -1;
                editArea = editBox = -1;
                chosenArea = 0;
                areaRows = null;
                missingObjects = null;
                (volumeProblem, volumeProblemOf) = (null, null);
                (lostAreas, lostWords) = (null, null);
                if (areas.ReplacedKept)
                    SetStatus(AreasReplaced, false);
                // Said of the areas shown until now.
                else if (status == AreasGone || status == AreasBack || status == AreasReplaced)
                    SetStatus(resultLine, false);
            }
            // Made before any edit: the first step undoes to the areas as they are now.
            if (areasUndo == null && IsActive)
                areasUndo = ProbeAreaUndo.Of(areas);
            return areas;
        }

        // A scene's areas as they were left. Edits whose file could not be written yet are not in it: the set that waits for it
        // is the scene's.
        ProbeAreaSet KeptAreas(string scenePath) => areasUnsaved.Find(waiting => waiting.scenePath == scenePath) ?? ProbeAreaSet.Load(scenePath);

        // When the areas' file was last asked whether version control or another editor changed it.
        double areasAskedAt;
        const double AreasAskSeconds = 2;

        // Areas changed outside the window (an update from version control) are read again: an edit here would else be made on
        // the old ones and saved over the new. Not while a calculation or a drag of a box works with the ones shown,
        // or an edit of them still waits for its file.
        void TakeAreasFromDisk()
        {
            double now = EditorApplication.timeSinceStartup;
            if (areas == null || areasUnsaved.Contains(areas) || boxDragged || Busy || Calculating || areasScene != SceneManager.GetActiveScene() || now - areasAskedAt < AreasAskSeconds)
                return;
            areasAskedAt = now;
            if (!areas.ChangedOnDisk())
                return;
            areas = null;
            Areas();
            ForgetZones();
            SceneView.RepaintAll();
            SetStatus(areas.LossFound ? AreasGone : areas.ReplacedKept ? AreasReplaced : AreasReadAgain, false);
        }

        // The same scene under a new path (saved for the first time, or saved as): its areas go with it.
        void AreasFollowScene() => WriteAreas(areas, edited: true, follow: true);

        // The scene was saved: its areas are written now, not at the next draw of the tab. Behind another tab, or with the window
        // closed right after the save, that draw does not come, and the areas of a scene never saved before would be lost.
        void AreasFollowSave(Scene saved)
        {
            if (areas != null && areasScene == saved && areas.scenePath != saved.path)
                AreasFollowScene();
        }

        void ReleaseAreasUndo()
        {
            if (areasUndo != null)
                areasUndo.Release();
            areasUndo = null;
        }

        // An Undo or a Redo of an edit of the areas: they are saved and read again as after the edit itself.
        void UndoAreas()
        {
            if (areas == null || areasUndo == null || areasScene != SceneManager.GetActiveScene())
                return;
            bool taken = areas.LostIsTaken;
            if (!areasUndo.Restore(areas))
                return;
            areasUndone = true;
            if (taken != areas.LostIsTaken)
                SetStatus(taken ? AreasGone : AreasBack, false);
            ChooseArea(ChosenArea(areas));
            missingObjects = null;
            SaveAreas();
        }

        internal ProbeAreaScope AreaScope(bool force = false) => ReadAreaScope(force, Event.current != null);

        // Shared by the GUI and synchronous callers; tests exercise both without replacing Unity's global Event.current.
        internal ProbeAreaScope ReadAreaScope(bool force, bool inGui)
        {
            var set = Areas();
            double now = EditorApplication.timeSinceStartup;
            // Keep the last snapshot for drawing. Outside GUI events, callers that need fresh rules can read them now.
            bool needsRead = force || areaScope == null || areaScopeVersion != set.version
                || ZonesNeedReading(true, areaScopeStale, now, areaScopeReadAt);
            if (needsRead && !inGui)
                RefreshAreaScope();
            // A read the user cancelled is not started again by the next frame, forced or not (the room list forces one when the
            // hierarchy left it out of date): an edit of the areas or a return to the tab is. A run reads the areas itself.
            else if (needsRead && !areaScopeQueued && IsActive && !AreaScopeDeclined(set))
            {
                areaScopeQueued = true;
                SubscribeAreaScopeRefresh(RefreshAreaScopeAfterGui);
            }
            return areaScope ?? (areaScope = new ProbeAreaScope());
        }

        // A placeholder or an older area's snapshot is for drawing only, never for rebuilding room identities.
        bool AreaScopeReady => areaScope != null && areaScopeVersion >= 0 && areas != null && areaScopeVersion == areas.version
            && areasScene == SceneManager.GetActiveScene() && !areaScopeQueued;

        // The areas and the rooms of the list as they are now, or read by the job that read the areas: asking for either walks no
        // scene. The tab opened again, or a change of the hierarchy while it is shown, asks for a new read.
        bool RoomsRead => AreaScopeReady && !areaScopeStale && (zones != null ? !zonesStale && zonesScene == areasScene
            : zoneRead != null && ReferenceEquals(zoneRead.scope, areaScope) && zoneRead.scene == areasScene);

        // The read in flight (a job of the tab) until it is over; one of them whose answer is not taken (dropped for another
        // read, the tab left, the areas forgotten); the areas a read the user cancelled was of.
        UiJob areaScopeJob, areaScopeDropped;
        int declinedVersion = -2;
        Scene declinedScene;
        // Hierarchy changes counted: one during a read leaves what it read out of date.
        int hierarchyChanges;

        bool AreaScopeDeclined(ProbeAreaSet set) => declinedVersion == set.version && declinedScene == SceneManager.GetActiveScene();

        // In one call, outside a GUI event: a caller that needs the scope now (tests, a synchronous reader). The tab's own reads
        // are a job of short steps (ReadAreaScopeInSteps).
        void RefreshAreaScope()
        {
            CancelAreaScopeRefresh();
            var set = Areas();
            TakeAreaScope(set.Resolve(SceneManager.GetActiveScene()), set.version, false, null);
        }

        // The rooms the job that read a scope read with it (ProbeSceneCapture.ZoneBoxes and the rooms' keys, a walk over the scene
        // each): the room list's next reading of that scope takes them instead of walking the scene in a frame. The boxes are of
        // every room, the calculation's volume or not: the list keeps those in it, the found rooms are kept out of all (zoneOwners).
        sealed class ZoneRead
        {
            public ProbeAreaScope scope;
            public Scene scene;
            public List<(Transform zone, Bounds bounds)> boxes;
            public ProbeSceneRules keyed;
            // The hand-placed reference probes, and the identity of each room's object and its parents (Chains).
            public List<Vector3> reference;
            public Dictionary<Transform, string> identities;
        }

        // Objects whose identities are read in one step: GetGlobalObjectIdsSlow takes a while per object on a level.
        const int IdentitiesPerStep = 64;

        ZoneRead zoneRead;

        // The rooms of a scope just read, in the short steps of the same job.
        IEnumerator<float> ZoneSteps(Scene scene, ProbeAreaScope scope, Action<ZoneRead> take)
        {
            var rules = ProjectRules.WithAreas(scope);
            List<(Transform zone, Bounds bounds)> boxes = null;
            List<Transform> objects = null;
            using (var steps = ProbeSceneCapture.ZoneBoxesSteps(scene, rules, read => boxes = read, withinVolume: false))
            {
                while (steps.MoveNext())
                    yield return .5f * steps.Current;
            }
            using (var steps = ProbeZoneKeys.ZoneObjectsSteps(scene, rules, read => objects = read))
            {
                while (steps.MoveNext())
                    yield return .5f + .5f * steps.Current;
            }
            // An object destroyed during the walk's later steps is no room, nor one the second walk no longer read as a room
            // (renamed meanwhile): the boxes and the keys are of the same rooms.
            objects.RemoveAll(zone => zone == null);
            var rooms = new HashSet<Transform>(objects);
            boxes.RemoveAll(box => box.zone == null || !rooms.Contains(box.zone));
            yield return 1f;
            UiJob.Doing("the hand-placed reference probes");
            var reference = ProbeSceneCapture.ReferencePoints(scene, rules);
            var chained = boxes.SelectMany(box => ChainOf(box.zone)).Distinct().ToArray();
            var identities = new Dictionary<Transform, string>();
            for (int first = 0; first < chained.Length; first += IdentitiesPerStep)
            {
                yield return 1f;
                UiJob.Doing("the identities of the rooms and the objects over them");
                ChainIdentities(chained, first, IdentitiesPerStep, identities);
            }
            yield return 1f;
            UiJob.Doing("the rooms' keys");
            // Destroyed during the identities' steps: no room of this read, and no key (a key reads the room's name).
            boxes.RemoveAll(box => box.zone == null);
            objects.RemoveAll(zone => zone == null);
            take(new ZoneRead { scope = scope, scene = scene, boxes = boxes, keyed = rules.WithZoneKeys(ProbeZoneKeys.Of(objects)),
                reference = reference, identities = identities });
        }

        // A scope read for the areas at version, its room list read again from it at the next draw (from rooms, when the same
        // job read them).
        void TakeAreaScope(ProbeAreaScope scope, int version, bool staleSince, ZoneRead rooms)
        {
            zoneRead = rooms;
            areaScope = scope;
            areaScopeVersion = version;
            areaScopeStale = staleSince;
            areaScopeReadAt = EditorApplication.timeSinceStartup;
            declinedVersion = -2;
            zones = null;
            zoneReference = null;
            zoneTree = null;
            // The groups are filed under the rooms of this scope: a read of them under the last one is dropped.
            DropGroupsRead();
            groupInfos = null;
            RequestRepaint?.Invoke();
        }

        // The areas read as the tab's job: an object or a few hundred a step on the main thread, the structure's analysis on a
        // worker (ProbeAreaSet.Resolving), so the editor is never held for the scene's whole reading. Then, with the scope
        // taken, then runs (a calculation's start), and more adds stages after the read (a street's own scope). False when the
        // job cannot start now: another job holds the strip.
        bool ReadAreaScopeInSteps(Action then = null, Func<UiJob, UiJob> more = null)
        {
            var set = Areas();
            var scene = SceneManager.GetActiveScene();
            int version = set.version, changes = hierarchyChanges;
            ProbeAreaScope read = null;
            ZoneRead rooms = null;
            var job = new UiJob(ToolName)
                .InSlices("Reading the areas", () => set.Resolving(scene, true, true, scope => read = scope))
                .InSlices("Reading the rooms", () => ZoneSteps(scene, read, zoned => rooms = zoned));
            if (more != null)
                job = more(job);
            job.Then((outcome, error) =>
            {
                if (ReferenceEquals(areaScopeJob, job))
                    areaScopeJob = null;
                // A calculation's read that went on behind another tab: the rooms are not watched any longer.
                if (then != null && !IsActive)
                    WatchRooms(false);
                // Dropped meanwhile (the tab left, a read in one call): what it read is not the tab's.
                if (ReferenceEquals(areaScopeDropped, job))
                {
                    areaScopeDropped = null;
                    NotStarted(then);
                    return;
                }
                areaScopeQueued = false;
                SayReadEnd(outcome, error, set, scene);
                // Another scene, or the areas edited while they were read: the next frame asks for a read of them as they are.
                if (outcome != UiJobOutcome.Done || read == null || !ReferenceEquals(set, areas) || set.version != version
                    || scene != SceneManager.GetActiveScene())
                {
                    if (outcome == UiJobOutcome.Done)
                        NotStarted(then);
                    RequestRepaint?.Invoke();
                    return;
                }
                // A calculation's own read is the scene as the calculation starts: a change during it does not mark it out of date.
                // Its rooms are another matter: moved or renamed meanwhile, they are read again as the calculation starts, so
                // the boxes it keeps for the draft are of the rooms it calculates.
                bool changed = changes != hierarchyChanges;
                TakeAreaScope(read, version, then == null && changed, then != null && changed ? null : rooms);
                then?.Invoke();
            });
            var previous = areaScopeJob;
            areaScopeJob = job;
            if (Run(job))
            {
                areaScopeForStart = then != null;
                return true;
            }
            areaScopeJob = previous;
            return false;
        }

        // The read in flight is a calculation's own, not the view's: leaving the tab, or coming back to it, does not stop it.
        bool areaScopeForStart;

        bool StartReads => areaScopeForStart && areaScopeJob != null && areaScopeJob.IsRunning && !ReferenceEquals(areaScopeDropped, areaScopeJob);

        // A read of the areas cancelled (declined until the areas or the scene change) or failed, said in the status.
        void SayReadEnd(UiJobOutcome outcome, Exception error, ProbeAreaSet set, Scene scene)
        {
            if (outcome == UiJobOutcome.Cancelled)
            {
                declinedVersion = set.version;
                declinedScene = scene;
                SetStatus("Reading the areas was cancelled: the rooms are listed once the areas change or the tab is opened again.", false);
            }
            else if (outcome == UiJobOutcome.Failed)
                SetStatus("Reading the areas: " + error?.Message, true);
        }

        // A calculation whose read was dropped (the areas forgotten, edited or another scene meanwhile) does not start: the
        // status says so, not a button that did nothing.
        void NotStarted(Action then)
        {
            if (then != null && !closed)
                SetStatus("The areas or the scene changed while they were read: nothing was started. Start it again.", false);
        }

        // Another of the tab's jobs starts now, or once the view's read of the areas in flight is over (it is short): the strip
        // holds one job at a time, and a read cancelled for it would leave the job waiting for its end anyway.
        // A start left waiting goes on when the tab is left, as soon as the view's read, cancelled then, is over. It is dropped
        // when the window closes meanwhile (DropDeferredStarts), and when another scene is active by then.
        internal void AfterAreaRead(Action start)
        {
            var reading = ViewRead();
            if (reading == null || !reading.IsRunning)
            {
                start();
                return;
            }
            int asked = deferredStarts;
            var scene = SceneManager.GetActiveScene();
            reading.Then((outcome, error) =>
            {
                if (asked != deferredStarts)
                    return;
                // Asked in another scene than the one now active: what it would start is not the scene the user asked about.
                if (scene == SceneManager.GetActiveScene())
                    start();
                else
                    SetStatus("Another scene was opened before it could start: nothing was started. Start it again.", false);
            });
        }

        // The view's read in flight, of the areas or of the probe groups (a dropped one until it is over): the strip holds one job.
        UiJob ViewRead() => new[] { areaScopeJob, groupsJob, groupsDropped }.FirstOrDefault(job => job != null && job.IsRunning);

        // Counts the times the window closed: a start waiting for a read from before is out of date.
        int deferredStarts;

        void DropDeferredStarts() => deferredStarts++;

        // The view's read, asked for by a frame: started after the GUI event, as a job. With the strip held by another job it
        // waits for the next editor tick, and so on until that job is over.
        internal void RefreshAreaScopeAfterGui()
        {
            // The read may have been dropped, or made in one call, since it was asked for.
            if (!areaScopeQueued)
                return;
            UnsubscribeAreaScopeRefresh(RefreshAreaScopeAfterGui);
            // One is reading for the tab already; a dropped one still ending holds the strip a tick more (below).
            if (areaScopeJob != null && !ReferenceEquals(areaScopeJob, areaScopeDropped))
                return;
            if (!IsActive)
            {
                areaScopeQueued = false;
                return;
            }
            if (!ReadAreaScopeInSteps())
                SubscribeAreaScopeRefresh(RefreshAreaScopeAfterGui);
        }

        // The list of delayed calls is shared; each tool owns only its own.
        static void SubscribeAreaScopeRefresh(EditorApplication.CallbackFunction callback) => UiLater.Run(callback);
        static void UnsubscribeAreaScopeRefresh(EditorApplication.CallbackFunction callback) => UiLater.Cancel(callback);

        // A read in one call, a calculation's own read or leaving the tab supersedes the view's read, queued or in flight: the
        // scene is not read twice. A calculation's own read ends here too when what it reads is forgotten (ForgetZones).
        void CancelAreaScopeRefresh()
        {
            UnsubscribeAreaScopeRefresh(RefreshAreaScopeAfterGui);
            areaScopeQueued = false;
            var job = areaScopeJob;
            if (job == null || !job.IsRunning)
                return;
            // Kept as the read in flight until it is over: another of the tab's jobs waits for its end (AfterAreaRead).
            areaScopeDropped = job;
            job.Cancel();
        }

        // The areas with only one street among them: the other streets are left for their own run. Read by the run's job.
        ProbeAreaSet StreetSet(ProbeArea street)
        {
            var set = Areas();
            return new ProbeAreaSet { scenePath = set.scenePath, areas = set.areas.Where(area => area.kind != ProbeAreaKind.Street || ReferenceEquals(area, street)).ToList() };
        }

        // The areas for the open space of everything outside the rooms: the streets keep their zones open ground but do not make the
        // region.
        ProbeAreaScope AreaScopeOutsideRooms()
        {
            // The same areas as the scope just read: a copy with the flag, not a second reading of the scene.
            var scope = AreaScope().Copy();
            scope.StreetsMakeRegion = false;
            return scope;
        }

        // An edit of the areas, already made: one Undo step, named by what was done.
        void AreasChanged(string edit)
        {
            if (areasUndo != null)
                areasUndo.Record(areas, edit);
            SaveAreas();
        }

        void SaveAreas()
        {
            WriteAreas(areas, edited: true);
            ForgetZones();
            SceneView.RepaintAll();
        }

        // The areas whose file could not be written, of the scene shown or of one left since: written by a later try.
        readonly List<ProbeAreaSet> areasUnsaved = new List<ProbeAreaSet>();
        double areasRetryAt;
        // What the header says meanwhile, to take back once they are written.
        string areasNotSaved;

        // A file held by another program (an antivirus, a sync client), or kept read-only by version control until it is checked out,
        // neither loses the edit nor throws out of the tab's drawing: the areas stay in memory, the header says so, and the write is
        // tried again every few seconds. edited: what the areas pick changed; a later try writes the same again. follow: the scene
        // has another path, and its areas go there.
        void WriteAreas(ProbeAreaSet set, bool edited, bool follow = false)
        {
            // Waited for once: each later try, or an edit made meanwhile, only looks whether the file is free.
            bool wait = closed || !areasUnsaved.Contains(set);
            try
            {
                if (follow)
                    set.Follow(areasScene.path);
                else if (!edited)
                    set.TryAgain(wait);
                else if (wait)
                    set.Save();
                else
                    set.SaveNow();
            }
            catch (Exception error) when (error is System.IO.IOException || error is UnauthorizedAccessException)
            {
                AreasNotSaved(set, error, edited);
                return;
            }
            if (!areasUnsaved.Remove(set) || areasUnsaved.Count > 0)
                return;
            // Another status since: the words are not on screen any longer.
            if (statusIsError && status == areasNotSaved)
                SetStatus(resultLine, false);
            areasNotSaved = null;
            RequestRepaint?.Invoke();
        }

        void AreasNotSaved(ProbeAreaSet set, Exception error, bool edited)
        {
            string what = $"The areas of {set.scenePath} were not saved: {error.Message}";
            if (closed)
            {
                UvtLog.Warn($"Light probes: {what} The window is closed: the last edits of the areas are lost.");
                return;
            }
            string every = $"every {UiNumber.Of(SaveRetrySeconds, "0")} s";
            if (!areasUnsaved.Contains(set))
            {
                areasUnsaved.Add(set);
                UvtLog.Warn($"Light probes: {what} Trying again {every}.");
            }
            // Said for each edit, not for each try: another status may have come since.
            if (edited)
            {
                areasNotSaved = $"{what} The edits are in memory; the write is tried again {every}.";
                SetStatus(areasNotSaved, true);
            }
            areasRetryAt = EditorApplication.timeSinceStartup + SaveRetrySeconds;
            Updates(RetryAreas, true);
            RequestRepaint?.Invoke();
        }

        void RetryAreas()
        {
            if (EditorApplication.timeSinceStartup < areasRetryAt)
                return;
            Updates(RetryAreas, false);
            foreach (var set in areasUnsaved.ToArray())
                WriteAreas(set, edited: false);
        }

        // The window closes, and the areas go with it: the last try.
        void ReleaseAreas()
        {
            Updates(RetryAreas, false);
            foreach (var set in areasUnsaved.ToArray())
                WriteAreas(set, edited: false);
            areasUnsaved.Clear();
            areasNotSaved = null;
            ReleaseAreasUndo();
        }

        // ── Areas the project lost ──

        // What this computer still has of them and the scene does not (ProbeAreaSet.LostNow), and the words of it. Read once a
        // frame on Layout; null: nothing to offer.
        List<ProbeArea> lostAreas;
        string lostWords;
        const string AreasReadAgain = "The areas of this scene were changed in the project's files and are read again.";
        const string AreasReplaced = AreasReadAgain + " Those known here before are kept in Library/MeshLab/ProbeAreas.";
        const string AreasGone = "The areas of this scene are gone from the project's files. Step 1 offers them back.";
        const string AreasBack = "The lost areas are back in the project. Commit the file in " + ProbeAreaSet.ProjectFolder + ", so that version control keeps them.";

        internal void ReadLostAreas()
        {
            var set = Areas();
            var lost = set.LostNow();
            (lostAreas, lostWords) = lost.Count > 0 ? (lost, LostWords(lost.Select(area => area.name).ToList(), set.Lost.KeptAt.ToLocalTime())) : (null, null);
        }

        internal static string LostWords(IReadOnlyCollection<string> names, DateTime kept) =>
            $"Areas of this scene are gone from the project: their file in {ProbeAreaSet.ProjectFolder} was deleted or damaged, its changes were discarded in version "
            + $"control, or this branch does not have it. This computer still has {MeshValidation.Plural(names.Count, "area", "areas")} as of "
            + $"{kept.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}: {string.Join(", ", names.Take(MissingShown))}"
            + (names.Count > MissingShown ? $" and {names.Count - MissingShown} more." : ".");

        void DrawLostAreas()
        {
            if (lostAreas == null)
                return;
            UiStatus.Message(UiState.Warning, lostWords);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Restore Areas", "Puts them back into the list and into the project's file; the areas drawn since stay. Undo (Ctrl+Z) takes them "
                        + "out again.", UiRole.Apply))
                    Later(RestoreAreas);
                if (UiActions.Button("Don't Restore", "Goes on without them and does not offer them again. The copy stays on this computer, in "
                        + "Library/MeshLab/ProbeAreas."))
                    Later(LeaveLostAreas);
            }
        }

        internal void RestoreAreas()
        {
            var set = Areas();
            // Another scene since the click, or the areas came back by themselves.
            if (set.LostNow().Count == 0)
                return;
            int had = set.areas.Count;
            set.TakeLost();
            ChooseArea(Mathf.Clamp(had, 0, set.areas.Count - 1));
            missingObjects = null;
            // Said before the save: one that fails has its own words.
            SetStatus(AreasBack, false);
            AreasChanged("Restore the lost areas");
        }

        internal void LeaveLostAreas()
        {
            Areas().LeaveLost();
            SetStatus("Goes on without the lost areas.", false);
            RequestRepaint?.Invoke();
        }

        // ── Areas ──

        const string HierarchyRoomsFold = "LightProbes.HierarchyRooms", GeometryRoomsFold = "LightProbes.GeometryRooms";
        const string RemoveObjectHelp = "Take the object out of the area; Undo (Ctrl+Z) puts it back";
        const string NoAreasHint = "Nothing has to be set up here: Calculate (step 2) finds the rooms and takes everything the player can stand on outside them as "
            + "open ground. Add a Street for open ground that lies inside a room's objects, or several streets to calculate one at a time; Exclude "
            + "leaves a part out, a Volume limits the calculation to a box.";

        // The settings column: what an area is, a new one from the selection, the scene's areas, then what the readings of the
        // rooms find.
        void DrawAreasSettings()
        {
            var set = Areas();
            UiStatus.Note("An area is a part of this scene picked by hand: objects from the Hierarchy, a rule by name, tag or layer, and boxes drawn in the "
                + "Scene view. Optional: without areas the whole scene is taken. The scene is not changed.");
            UiStatus.Note("Saved by themselves in " + ProbeAreaSet.ProjectFolder + ", a file for each scene. Commit it, and your team works with the same areas.");
            if (string.IsNullOrEmpty(set.scenePath))
                UiStatus.Line(UiState.Warning, "This scene was never saved, so its areas are only in memory. Save the scene to keep them.",
                    "Until the scene is saved they go when another scene is opened, the window closes, Play starts or scripts compile.");
            DrawLostAreas();
            UiSection.Draw("New area", DrawNewArea, "An area of the objects selected in the Hierarchy; none selected: an empty area");
            if (set.areas.Count > 0)
                DrawAreasOf(set);
            UiSection.Gap();
            DrawRoomLooks();
        }

        // The two readings that find rooms, looked at before a calculation: an addition, closed until asked for, under the areas.
        // Calculate makes both by itself (its Rooms box, step 2), which is said over them.
        void DrawRoomLooks()
        {
            UiStatus.Note("Optional: see which rooms Calculate would find. It finds them by itself (step 2, Rooms).");
            UiSection.FoldBox(HierarchyRoomsFold, "Rooms from the hierarchy", () => StructureReport != null ? RoomCount(StructureReport.Rooms.Count) : "not looked at",
                DrawStructure, openByDefault: false);
            UiSection.FoldBox(GeometryRoomsFold, "Rooms from the geometry", () => FoundInSpace && FoundRooms != null ? RoomCount(FoundRooms.Count) : "not looked at",
                DrawAutomaticAreas, openByDefault: false);
        }

        // The scene's areas to pick one from, and what is wrong with them.
        void DrawAreasOf(ProbeAreaSet set)
        {
            UiSection.Draw($"Areas: {set.areas.Count}", () => DrawAreaList(set), "A click on a name shows the area's objects, rule and boxes beside the list");
            // Read when the tab is laid out: a frame is drawn against one list of the missing.
            if (Event.current.type == EventType.Layout || missingObjects == null)
                missingObjects = AreaScope().Missing;
            UiStatus.Message(UiState.Warning, volumeProblem);
            if (missingObjects.Count > 0)
                UiStatus.Message(UiState.Warning, "Objects an area names that the scene no longer has (deleted or renamed and moved): "
                    + string.Join(", ", missingObjects.Take(MissingShown))
                    + (missingObjects.Count > MissingShown ? $" and {missingObjects.Count - MissingShown} more" : ""));
        }

        void DrawNewArea()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                for (int kind = 0; kind < KindNames.Length; kind++)
                {
                    if (UiActions.Button(KindNames[kind], KindHelp[kind] + ". Takes the objects selected in the Hierarchy; none selected: an empty area"))
                        AddArea((ProbeAreaKind)kind);
                }
            }
        }

        void DrawAreaList(ProbeAreaSet set)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                foreach (ProbeAreaKind kind in Enum.GetValues(typeof(ProbeAreaKind)))
                    UiStatus.Swatch(ProbePalette.Area(kind), KindNames[(int)kind], KindHelp[(int)kind]);
                GUILayout.FlexibleSpace();
                if (UiActions.Chip(ref state.showAreas, "Show", "Draw the areas' boxes in the Scene view"))
                    SceneView.RepaintAll();
            }
            int chosen = ChosenArea(set);
            for (int i = 0; i < set.areas.Count; i++)
                DrawAreaRow(set.areas[i], i, i == chosen);
        }

        // The area the pane beside the list shows: the one clicked, else the first.
        int ChosenArea(ProbeAreaSet set) => set.areas.Count == 0 ? -1 : Mathf.Clamp(chosenArea, 0, set.areas.Count - 1);

        void DrawAreaRow(ProbeArea area, int index, bool chosen)
        {
            using (UiList.Row())
            {
                UiStatus.Swatch(area.enabled ? ProbePalette.Area(area.kind) : ProbePalette.Dimmed(ProbePalette.Area(area.kind)), "", KindHelp[(int)area.kind]);
                bool enabled = GUILayout.Toggle(area.enabled, new GUIContent("", "On: a calculation reads the area"), GUILayout.Width(UiTheme.CheckWidth));
                if (enabled != area.enabled)
                {
                    area.enabled = enabled;
                    AreasChanged(enabled ? "Switch an area on" : "Switch an area off");
                }
                if (GUILayout.Button(new GUIContent(area.name, "Click: its objects, rule and boxes beside the list"), chosen ? EditorStyles.boldLabel : EditorStyles.label,
                        GUILayout.MinWidth(UiTheme.NumberWidth), GUILayout.ExpandWidth(true)))
                    ChooseArea(index);
                GUILayout.Label(new GUIContent(AreaHolds(area), "What the area picks: objects from the Hierarchy, a rule, boxes"), EditorStyles.miniLabel,
                    GUILayout.ExpandWidth(false));
            }
        }

        void ChooseArea(int index)
        {
            chosenArea = index;
            editArea = editBox = -1;
            areaRows = null;
            SceneView.RepaintAll();
        }

        // An area's contents in a few words: "3 objects, rule, 1 box".
        internal static string AreaHolds(ProbeArea area)
        {
            var parts = new List<string>();
            if (area.objects.Count > 0)
                parts.Add(MeshValidation.Plural(area.objects.Count, "object", "objects"));
            if (area.HasRule)
                parts.Add("rule");
            if (area.structure && area.kind == ProbeAreaKind.Rooms)
                parts.Add("rooms from the hierarchy");
            if (area.boxes.Count > 0)
                parts.Add(MeshValidation.Plural(area.boxes.Count, "box", "boxes"));
            return parts.Count > 0 ? string.Join(", ", parts) : "empty";
        }

        void AddArea(ProbeAreaKind kind)
        {
            var scene = SceneManager.GetActiveScene();
            var picked = Selection.transforms.Where(transform => transform.gameObject.scene == scene).ToList();
            var set = Areas();
            var area = new ProbeArea
            {
                kind = kind,
                name = picked.Count == 1 ? picked[0].name : $"{KindNames[(int)kind]} {set.areas.Count(other => other.kind == kind) + 1}",
                objects = picked.Select(ProbeAreaSet.Reference).ToList(),
            };
            set.areas.Add(area);
            ChooseArea(set.areas.Count - 1);
            AreasChanged("Add an area");
        }

        // The pane beside the list: the chosen area, or what having no areas means.
        void DrawAreaPane(bool running)
        {
            var set = Areas();
            int index = ChosenArea(set);
            if (index < 0)
            {
                UiEmptyState.Draw("No areas: the whole scene", NoAreasHint);
                return;
            }
            if (UiColumns.ResultStacked)
            {
                DrawArea(set, index, running);
                return;
            }
            // Up and down only: the rows keep to the pane's width.
            areaScroll = EditorGUILayout.BeginScrollView(areaScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
            DrawArea(set, index, running);
            EditorGUILayout.EndScrollView();
        }

        // One area: its name, kind and actions, then its objects, rule and boxes.
        void DrawArea(ProbeAreaSet set, int index, bool running)
        {
            var area = set.areas[index];
            float width = UiColumns.ResultWidth - UiTheme.SettingsChrome;
            bool changed = false;
            EditorGUI.BeginChangeCheck();
            UiFlow.Fields(width,
                () => area.name = UiFields.Text("Name", "The area's name in the list and over its boxes in the Scene view", area.name),
                () => area.kind = (ProbeAreaKind)UiFields.Popup("Kind", KindHelp[(int)area.kind], (int)area.kind, KindNames));
            changed |= EditorGUI.EndChangeCheck();
            if (DrawAreaActions(set, index, running))
                return;
            UiStatus.Note(area.note);
            UiSection.Draw($"Objects: {area.objects.Count}", () => changed |= DrawAreaObjects(area), "Objects from the Hierarchy; what lies under them comes with them");
            UiSection.Draw("Rule", () => changed |= DrawAreaRule(area, width), "Objects that match every field set: the highest match is taken, with what lies under it");
            UiSection.Draw($"Boxes: {area.boxes.Count}", () => changed |= DrawAreaBoxes(area, index), "Boxes drawn in the Scene view");
            if (changed)
                AreasChanged("Edit an area");
        }

        // The street's own calculation, Select, Delete. True when the area is gone.
        bool DrawAreaActions(ProbeAreaSet set, int index, bool running)
        {
            var area = set.areas[index];
            using (new EditorGUILayout.HorizontalScope())
            {
                if (area.kind == ProbeAreaKind.Street && UiActions.Button("Calculate This Street", "Calculate the open ground of this street alone: no rooms, no other street",
                        UiRole.Neutral,
                        running ? RunningReason : area.enabled ? null : "The area is off: tick it in the list first.", GUILayout.ExpandWidth(false)))
                    Later(() => StartOutdoorRun(index));
                if (UiActions.Button("Select", "Select the area's objects in the Hierarchy and frame them with its boxes", UiRole.Neutral, null, GUILayout.ExpandWidth(false)))
                    SelectArea(area);
                GUILayout.FlexibleSpace();
                if (UiActions.Button("Delete", $"Delete the area with what it picks ({AreaHolds(area)}); the objects stay in the scene. Undo (Ctrl+Z) brings the area back.",
                        UiRole.Danger, null, GUILayout.ExpandWidth(false)))
                {
                    set.areas.RemoveAt(index);
                    ChooseArea(Mathf.Max(0, index - 1));
                    AreasChanged("Delete an area");
                    return true;
                }
            }
            return false;
        }

        // An object of the chosen area as the pane lists it: found or not, and what is wrong with picking it.
        sealed class AreaObjectRow
        {
            public ProbeAreaObject item;
            public bool found;
            public UiState state;
            public string remark;
        }

        // Looked up when the tab is laid out and the areas, the chosen one or the scene changed: never while a frame is drawn.
        List<AreaObjectRow> AreaRows(ProbeArea area)
        {
            var scope = AreaScope();
            bool fits = areaRows != null && areaRowsOf == area && areaRows.Count == area.objects.Count;
            if (fits && (areaRowsScope == scope || Event.current.type != EventType.Layout))
                return areaRows;
            var scene = SceneManager.GetActiveScene();
            var rules = ProjectRules.WithAreas(scope);
            areaRows = area.objects.Select(item => AreaRow(scene, area, item, rules)).ToList();
            areaRowsOf = area;
            areaRowsScope = scope;
            return areaRows;
        }

        static AreaObjectRow AreaRow(Scene scene, ProbeArea area, ProbeAreaObject item, ProbeSceneRules rules)
        {
            var picked = ProbeAreaSet.Find(scene, item);
            var row = new AreaObjectRow { item = item, found = picked != null, state = UiState.Ok };
            if (picked == null)
            {
                row.state = UiState.Warning;
                row.remark = "The scene no longer has it (deleted, or renamed and moved).";
                return row;
            }
            if (area.kind != ProbeAreaKind.Street)
                return row;
            // Exclude wins over Street: a street object an Exclude area also takes gives the open space no ground.
            if (rules.Areas != null && rules.Areas.IsExcluded(picked))
            {
                row.state = UiState.Error;
                row.remark = "An Exclude area also takes this object (or what holds it), and Exclude wins: the open ground takes none of its colliders. "
                    + "Take it out of the Exclude area.";
                return row;
            }
            // A street is the ground outside: an object filed under a room is most likely picked by mistake.
            // The rules the calculation uses: a Rooms area makes rooms the zone prefix does not name.
            var room = rules.ZoneRootOf(picked);
            if (room != null)
            {
                row.state = UiState.Warning;
                row.remark = $"It lies in the room {room.name}: a street is the ground outside (roads, yards, roofs one walks on). "
                    + "Its room's box still keeps the open ground's probes out.";
            }
            return row;
        }

        bool DrawAreaObjects(ProbeArea area)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                bool added = UiActions.Button("Add Selected", "Add the objects selected in the Hierarchy; what lies under them comes with them", UiRole.Neutral, null,
                    GUILayout.ExpandWidth(false)) && AddSelected(area);
                GUILayout.FlexibleSpace();
                if (added)
                    return true;
            }
            foreach (var row in AreaRows(area))
            {
                using (UiList.Row())
                {
                    if (UiActions.Row("−", RemoveObjectHelp, UiTheme.RowIconButtonWidth))
                    {
                        area.objects.Remove(row.item);
                        return true;
                    }
                    GUILayout.Label(new GUIContent(row.item.path, row.item.path), row.found ? EditorStyles.label : EditorStyles.boldLabel);
                }
                if (row.remark != null)
                    UiStatus.Line(row.state, row.remark);
            }
            return false;
        }

        // The objects selected in the Hierarchy join the area, each once. True when one was added.
        static bool AddSelected(ProbeArea area)
        {
            var scene = SceneManager.GetActiveScene();
            bool added = false;
            foreach (var transform in Selection.transforms.Where(transform => transform.gameObject.scene == scene))
            {
                var reference = ProbeAreaSet.Reference(transform);
                if (area.objects.All(item => item.id != reference.id))
                {
                    area.objects.Add(reference);
                    added = true;
                }
            }
            return added;
        }

        static bool DrawAreaRule(ProbeArea area, float width)
        {
            EditorGUI.BeginChangeCheck();
            UiFlow.Fields(width,
                () => area.namePrefix = UiFields.Text("Name starts with", "Empty: any name", area.namePrefix),
                () => area.tag = UiFields.OptionalTag("Tag", "Ticked: objects with this tag", area.tag),
                () => area.layer = UiFields.OptionalLayer("Layer", "Ticked: objects on this layer", area.layer));
            if (area.kind == ProbeAreaKind.Rooms)
                area.structure = UiFields.Check("Rooms from the hierarchy", StructureRuleHelp, area.structure);
            return EditorGUI.EndChangeCheck();
        }

        bool DrawAreaBoxes(ProbeArea area, int index)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                bool add = UiActions.Button("Add Box", "A 10 × 6 × 10 m box where the Scene view looks, to size with its handles", UiRole.Neutral, null,
                    GUILayout.ExpandWidth(false));
                GUILayout.FlexibleSpace();
                if (add)
                {
                    var view = SceneView.lastActiveSceneView;
                    area.boxes.Add(new ProbeAreaBox { center = view != null ? view.pivot : Vector3.zero });
                    EditBox(index, area.boxes.Count - 1);
                    return true;
                }
            }
            for (int i = 0; i < area.boxes.Count; i++)
            {
                if (DrawAreaBox(area, index, i))
                    return true;
            }
            return false;
        }

        // A box's line: delete it, edit it with handles, where it is. True when the box is gone.
        bool DrawAreaBox(ProbeArea area, int index, int boxIndex)
        {
            var box = area.boxes[boxIndex];
            using (UiList.Row())
            {
                if (UiActions.Row("−", "Delete the box; Undo (Ctrl+Z) brings it back", UiTheme.RowIconButtonWidth))
                {
                    area.boxes.RemoveAt(boxIndex);
                    EditBox(-1, -1);
                    return true;
                }
                bool editing = editArea == index && editBox == boxIndex;
                if (UiActions.Chip(ref editing, "Edit", "Move and size the box with handles in the Scene view"))
                {
                    if (editing)
                    {
                        EditBox(index, boxIndex);
                        Frame(box.center);
                    }
                    else
                        EditBox(-1, -1);
                }
                string placed = $"{box.center.ToString("F1", CultureInfo.InvariantCulture)}, size {box.size.ToString("F1", CultureInfo.InvariantCulture)}";
                GUILayout.Label(box.Box.Turned ? placed + $", turned {UiNumber.Of(box.yaw, "0.#")}°" : placed);
            }
            return false;
        }

        // The box the Scene view gives handles to: an area and its box, or -1 and -1 for none.
        void EditBox(int area, int box)
        {
            editArea = area;
            editBox = box;
            if (area >= 0)
                state.showAreas = true;
            SceneView.RepaintAll();
        }

        static void SelectArea(ProbeArea area)
        {
            var scene = SceneManager.GetActiveScene();
            var objects = area.objects.Select(item => ProbeAreaSet.Find(scene, item)).Where(found => found != null).Select(found => (UnityEngine.Object)found.gameObject).ToArray();
            Selection.objects = objects;
            var points = objects.Select(item => ((GameObject)item).transform.position).Concat(area.boxes.Select(box => box.center)).ToList();
            if (points.Count > 0)
                FrameAll(points);
        }

        // The areas' boxes, and the one being edited with handles; while the Areas step is shown.
        void DrawAreasScene()
        {
            if (!state.showAreas || (Step)state.step != Step.Areas || areas == null)
                return;
            for (int a = 0; a < areas.areas.Count; a++)
            {
                var area = areas.areas[a];
                var color = ProbePalette.Area(area.kind);
                for (int b = 0; b < area.boxes.Count; b++)
                {
                    var box = area.boxes[b];
                    if (a == editArea && b == editBox)
                    {
                        // In the box's own frame: a found room's box turned along its walls is sized along them.
                        var frame = box.Box.Matrix;
                        boxHandle.center = Vector3.zero;
                        boxHandle.size = box.size;
                        boxHandle.handleColor = color;
                        boxHandle.wireframeColor = color;
                        // The handles use the mouse up, so its type is read before them.
                        var eventType = Event.current.type;
                        EditorGUI.BeginChangeCheck();
                        using (new Handles.DrawingScope(frame))
                            boxHandle.DrawHandle();
                        var moved = Handles.PositionHandle(box.center, box.Box.Rotation);
                        if (EditorGUI.EndChangeCheck())
                        {
                            box.center = moved != box.center ? moved : frame.MultiplyPoint3x4(boxHandle.center);
                            box.size = boxHandle.size;
                            boxDragged = true;
                            RequestRepaint?.Invoke();
                        }
                        // Written when the drag ends, not on every frame of it.
                        if (boxDragged && (eventType == EventType.MouseUp || Event.current.type == EventType.MouseUp))
                        {
                            boxDragged = false;
                            AreasChanged("Move or size an area's box");
                        }
                        continue;
                    }
                    if (Event.current.type != EventType.Repaint)
                        continue;
                    using (new Handles.DrawingScope(area.enabled ? color : ProbePalette.Dimmed(color), box.Box.Matrix))
                        Handles.DrawWireCube(Vector3.zero, box.size);
                    Handles.Label(box.center + Vector3.up * box.size.y * .5f, area.name, EditorStyles.miniLabel);
                }
            }
        }
    }
}
