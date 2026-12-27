// VisibilityTool.Actions.cs — what the Visibility tab does with the objects never seen, over the list it does it to: turns
// them off in the open scene (their meshes, with Undo; or their meshes but not their shadows), or saves prefabs without
// their meshes and uses those here (HiddenMeshVariants). Both take the listed objects no place saw, never one the player
// sees or one too far from every place to tell; the mostly hidden go along only when asked for, for this result alone.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.MeshLab
{
    internal sealed partial class VisibilityTool
    {
        // What the tab's job does when it is none of a run's (StartAside), in words; null: it reads the open scenes for one.
        string aside;
        // The mostly hidden objects go with the never seen: asked for anew with each result, never kept.
        bool alsoMostly;
        // The listed objects Turn Off takes that are still on, those of them that are mostly hidden, and the listed never seen
        // in all: counted when the list, a renderer or the choice changed.
        bool turnableDirty = true;
        int turnable, turnableMostly, listedNever;
        // The shadow mode of each renderer left on for its shadow alone, as it was (VisibilityRendererSwitch), by instance id.
        readonly Dictionary<int, ShadowCastingMode> formerShadows = new Dictionary<int, ShadowCastingMode>();

        const string ShadowsGo = "They also stop casting shadows: check roofs and outer walls.";
        // What turning off an object the player sees does to the result, as what changed (staleWhy) and as a sentence.
        const string SeenTurnedOff = "objects the player sees were turned off here";
        const string SeenMeans = "What stands behind an object the player sees can come into view without it, so the result goes out of date.";
        const string NeverSeenMeans = "Never seen: the player saw no part of it from any place that was tried. A very small gap can be missed.";

        // What a turned off object does with its shadow, for a row's tooltip.
        string ShadowWords => state.keepShadows ? "Its shadow stays (Keep their shadows is on)." : "It also stops casting its shadow: check roofs and outer walls.";

        // Whether Turn Off takes the object: no place saw it, or the user asked for what is mostly hidden, too.
        bool Goes(VisibilityResult r) => r.NeverSeen || alsoMostly && r.state == VisibilityState.MostlyHidden;

        void CountTurnable()
        {
            turnableDirty = false;
            turnable = turnableMostly = listedNever = 0;
            foreach (var r in listed)
            {
                if (r.NeverSeen) listedNever++;
                if (!Goes(r) || !AnyRendererOn(r.target)) continue;
                turnable++;
                if (!r.NeverSeen) turnableMostly++;
            }
        }

        // The two ways to be rid of the never seen objects, each with what it means for the level under it.
        void DrawNeverSeen()
        {
            if (turnableDirty) CountTurnable();
            UiSection.FoldBox("Visibility.NeverSeen", "What to do with never seen objects", () => $"{UiNumber.Count(listedNever)} listed", () =>
            {
                bool mostly = alsoMostly;
                // What was asked stands until it is done.
                using (new EditorGUI.DisabledScope(aside != null))
                    UiFlow.Fields(UiColumns.ResultWidth - UiTheme.SettingsChrome,
                        () => alsoMostly = UiFields.Check("Mostly hidden too", "On: Turn Off also takes the listed Mostly hidden objects, though the player does see a small part of them. " +
                            SeenMeans + " Off again with every new result.", alsoMostly),
                        () => state.keepShadows = UiFields.Check("Keep their shadows", "On: an object turned off goes on casting its shadow (Cast Shadows is set to Shadows Only), " +
                            "so a roof keeps the sun out of the rooms. Off: its shadow goes with it, and nothing of it is drawn.", state.keepShadows));
                if (mostly != alsoMostly) CountTurnable();

                string what = alsoMostly ? "Turn Off Never Seen and Mostly Hidden" : "Turn Off Never Seen";
                if (UiActions.Button($"{what} ({UiNumber.Count(turnable)})…", "Turns off the meshes of these listed objects in the open scenes, after a question. Their objects and colliders stay. " +
                        (state.keepShadows ? "Their shadows stay." : ShadowsGo), UiRole.Apply, NothingToTurnOff() ?? TurnOffBlockedBy() ?? JobBlockedBy, GUILayout.ExpandWidth(false)))
                    Later(TurnOffNeverSeen);
                UiStatus.Note("In this scene only. They can be turned back on at any time: Turned off, above the list.");

                if (UiActions.Button($"Make Prefabs Without Them ({UiNumber.Count(listedNever)})…", "Saves a new prefab beside each prefab these listed objects are part of, without their meshes and " +
                        "with its LOD Groups set for what is left, and uses it in the open scenes in place of the old one, after a question. The old prefabs do not change. " +
                        "Mostly hidden objects are never taken. " + ShadowsGo, UiRole.Apply,
                        (listedNever == 0 ? "No listed object is never seen." : null) ?? TurnOffBlockedBy() ?? JobBlockedBy, GUILayout.ExpandWidth(false)))
                    Later(MakePrefabs);
                UiStatus.Note("Saves new prefab files beside the old ones and uses them here: the meshes are gone from the level for good. Undo does not delete the files.");
            });
        }

        string NothingToTurnOff()
        {
            if (turnable > 0) return null;
            return listedNever == 0 ? "No listed object is never seen." : "The listed never seen objects are off already.";
        }

        // Why renderers cannot be turned off now; null when they can. Turning back on is always allowed.
        string TurnOffBlockedBy()
        {
            if (Calculating) return "A calculation is running.";
            if (Busy) return JobBlockedBy;
            return stale && !useStale ? "This result may be out of date: press Calculate, or Use It Anyway over the list." : null;
        }

        // Over the list, while the result does not describe the scene for sure: what changed, and the way to use it all the same.
        void DrawAge()
        {
            if (!stale || Running)
            {
                UiStatus.Note(KeptWords());
                return;
            }
            string since = $"{ChangeWords()} The list is as it was calculated {When(resultTime)}.";
            if (useStale)
            {
                UiStatus.Line(UiState.Stale, since + " Used all the same.");
                return;
            }
            UiStatus.Message(UiState.Stale, since + " An object that was hidden may show now: turning off waits for Calculate.");
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                if (UiActions.Row("Use It Anyway", "Lets this result be used all the same: for a change that opens no view, a moved crate, a new lamp or a file this level does not use. " +
                        "Do not use it when a wall, a door or the way the player walks changed.", UiTheme.LabelWidth))
                {
                    useStale = true;
                    // An object made empty since may hold walls by now: its deletion counts from here on.
                    VisibilitySceneChanges.ForgetMade();
                }
            }
        }

        string ChangeWords() => ChangeWords(staleWhy);

        // What changed since the result, as a sentence. A file imported or deleted is not said to have changed the scene.
        internal static string ChangeWords(string what)
        {
            if (string.IsNullOrEmpty(what))
                return "Whether the scene changed since this result is not known: it was kept from an earlier session, or the scene was opened anew.";
            return $"{(VisibilitySceneChanges.IsOfAFile(what) ? "A file" : "The scene")} changed since this result: {what}.";
        }

        // The listed never seen objects (and, asked for, the mostly hidden) turned off, after a question that says what goes.
        void TurnOffNeverSeen()
        {
            if (!IsActive || (TurnOffBlockedBy() ?? JobBlockedBy) != null) return;
            if (listDirty) RebuildList();
            var going = listed.FindAll(r => Goes(r) && AnyRendererOn(r.target));
            var objects = new List<UnityEngine.Object>();
            int renderers = 0;
            foreach (var (result, own) in RenderersOf(going, false, VisibilityRendererSwitch.Shows))
            {
                if (own.Count == 0) continue;
                renderers += own.Count;
                objects.Add(result.target.gameObject);
                objects.AddRange(own);
            }
            if (renderers == 0) { SetStatus("The listed never seen objects are off already.", false); return; }
            if (!UiDialogs.Ask("Turn off never seen objects", TurnOffQuestion(going, renderers), "Turn Off", "Cancel")) return;
            // Their lasting ids first, a few a step: Unity is slow to give them, and nothing goes off that its record could not
            // turn back on.
            var ids = new Dictionary<UnityEngine.Object, string>(objects.Count);
            StartAside(new UiJob(ToolName).InSlices("Noting the objects to turn off", () => VisibilityHiddenRecord.Asking(objects, ids)),
                "Turning objects off", (outcome, error) => TurnOffNoted(going, ids, outcome, error));
        }

        // The editor was live since the question: what is gone or off by now is left out, and a change of the scene counts as
        // it does before the question.
        void TurnOffNoted(List<VisibilityResult> going, Dictionary<UnityEngine.Object, string> ids, UiJobOutcome outcome, Exception error)
        {
            if (outcome != UiJobOutcome.Done)
            {
                SetStatus(outcome == UiJobOutcome.Cancelled ? "Cancelled: nothing was turned off." : "Nothing was turned off: " + error?.Message, outcome == UiJobOutcome.Failed);
                return;
            }
            string blocked = results == null ? "The result is gone with its scenes." : TurnOffBlockedBy();
            if (blocked != null) { SetStatus("Nothing was turned off. " + blocked, false); return; }
            going.RemoveAll(r => r.target.gameObject == null || !AnyRendererOn(r.target));
            Toggle(going, false, "Turn hidden objects off", ids);
            SetStatus($"Turned off {UiNumber.Count(going.Count)} object(s). Save the scene to keep it so. " + (notRemembered == 0
                ? "Turned off, above the list, turns them back on."
                : $"{UiNumber.Count(notRemembered)} of them are in a scene that was never saved: only Undo turns those back on."), false);
        }

        string TurnOffQuestion(List<VisibilityResult> going, int renderers)
        {
            int mostly = going.FindAll(r => !r.NeverSeen).Count;
            var words = new List<string> { $"Turn off {UiNumber.Count(going.Count)} object(s), {UiNumber.Count(renderers)} mesh(es) with their LODs?", NeverSeenMeans };
            if (mostly > 0) words.Add($"{UiNumber.Count(mostly)} of them are Mostly hidden: the player does see a small part of them. " + SeenMeans);
            words.Add(MoveWords(going));
            words.Add(state.keepShadows ? "Their shadows stay." : ShadowsGo + " Keep their shadows, over the button, leaves them their shadows.");
            if (stale) words.Add(ChangeWords());
            words.Add("Their objects and colliders stay. Undo turns them back on, and so does Turned off, above the list, at any time. Nothing is kept until you save the scene.");
            return string.Join("\n\n", words.FindAll(line => line != null));
        }

        // Which of the objects may come into view in the game, moved by a script or an animation: null when none can be told to.
        string MoveWords(List<VisibilityResult> going)
        {
            if (!anyStatic) return "Nothing in this level is marked static, so things that move (lifts, vehicles, characters) cannot be told from the rest: look the list through for them.";
            int moving = going.FindAll(MayMove).Count;
            return moving == 0 ? null : $"{UiNumber.Count(moving)} of them are not marked static and may come into view in the game: their rows say (moves?).";
        }

        // Prefabs without the listed never seen objects' meshes (HiddenMeshVariants), as the tab's job in two parts: first a
        // look at which prefabs they are of, so the question can say what will be saved, then a prefab a step.
        void MakePrefabs()
        {
            if (!IsActive || TurnOffBlockedBy() != null) return;
            if (listDirty) RebuildList();
            var never = listed.FindAll(r => r.NeverSeen);
            var hidden = new List<Renderer>();
            // What the parts of a LODGroup share goes only with every part of it, and a part turned off by hand is not one
            // nobody sees.
            foreach (var (_, own) in RenderersOf(never, false, renderer => true, offCounts: false)) hidden.AddRange(own);
            if (hidden.Count == 0) { SetStatus("No listed object is never seen.", false); return; }
            var plan = new HiddenMeshVariants.Plan();
            StartAside(new UiJob(ToolName).InSlices("Looking at the prefabs", () => HiddenMeshVariants.Look(hidden, plan)),
                "Looking at the prefabs of the never seen objects", (outcome, error) => PrefabsSeen(plan, never, outcome, error));
        }

        // A job of the tab that is no run's: the result it is about is the one shown.
        void StartAside(UiJob job, string words, Action<UiJobOutcome, Exception> then)
        {
            job.Then((outcome, error) =>
            {
                aside = null;
                then(outcome, error);
                // A run that ended meanwhile left the scenes opened or closed since to this.
                ScenesSettled();
            });
            aside = words;
            if (Run(job)) SetStatus(words + "…", false);
            else
            {
                aside = null;
                SetStatus(JobBlockedBy ?? words + ": this could not start.", true);
            }
        }

        void PrefabsSeen(HiddenMeshVariants.Plan plan, List<VisibilityResult> never, UiJobOutcome outcome, Exception error)
        {
            if (outcome != UiJobOutcome.Done)
            {
                SetStatus(outcome == UiJobOutcome.Cancelled ? "Cancelled." : error?.Message ?? "The prefabs could not be read.", outcome == UiJobOutcome.Failed);
                return;
            }
            if (plan.items.Count == 0)
            {
                SetStatus("No prefab to save: " + plan.LeftWords(), false);
                return;
            }
            SetStatus("", false);
            Later(() => AskAndSave(plan, never));
        }

        void AskAndSave(HiddenMeshVariants.Plan plan, List<VisibilityResult> never)
        {
            // Asked after the look, which ran while the editor was live: a question is no answer to another tab, or to a scene
            // that changed meanwhile.
            if (!IsActive)
            {
                SetStatus("The prefabs were looked at while another tab was shown, and none was saved: press Make Prefabs Without Them again.", false);
                return;
            }
            string blocked = TurnOffBlockedBy();
            if (blocked != null)
            {
                SetStatus("The prefabs were looked at, none was saved. " + blocked, false);
                return;
            }
            if (!UiDialogs.Ask("Make prefabs without never seen objects", PrefabQuestion(plan, never), plan.New > 0 ? "Save Prefabs" : "Use Prefabs", "Cancel")) return;
            StartAside(new UiJob(ToolName).InSlices("Saving prefabs", () => HiddenMeshVariants.Save(plan)),
                plan.New > 0 ? "Saving prefabs" : "Putting the prefabs in place", (outcome, error) => Removed(plan.report, outcome, error));
        }

        string PrefabQuestion(HiddenMeshVariants.Plan plan, List<VisibilityResult> never)
        {
            var words = new List<string> { plan.Question(), plan.LeftWords(), NeverSeenMeans, MoveWords(never), ShadowsGo };
            if (stale) words.Add(ChangeWords());
            return string.Join("\n\n", words.FindAll(line => !string.IsNullOrEmpty(line)));
        }

        void Removed(HiddenMeshVariants.Report report, UiJobOutcome outcome, Exception error)
        {
            // The instances swapped lost their hidden objects: the rows of those are gone with them.
            byObject = null;
            listDirty = true;
            if (report.instances > 0)
            {
                // Named for what it was, not for the first of the imports and replaced objects it was made of.
                stale = false;
                MarkStale("new prefabs took the place of " + UiNumber.Count(report.instances) + " object(s)");
            }
            string words = report.Words();
            if (outcome == UiJobOutcome.Cancelled) words = "Cancelled. " + words;
            else if (outcome == UiJobOutcome.Failed) words = (error?.Message ?? "The prefabs could not be saved.") + " " + words;
            UvtLog.Info("[Visibility] " + words + (report.paths.Count > 0 ? " " + string.Join(", ", report.paths) : ""));
            SetStatus(words, outcome == UiJobOutcome.Failed || report.problems.Count > 0);
            SceneView.RepaintAll();
        }

        void SetRenderers(IReadOnlyList<VisibilityResult> which, bool on, string undoName) =>
            Toggle(which, on, undoName, new Dictionary<UnityEngine.Object, string>());

        // ids: the lasting ids of what goes off, as far as they are known (RecordOff).
        void Toggle(IReadOnlyList<VisibilityResult> which, bool on, string undoName, Dictionary<UnityEngine.Object, string> ids)
        {
            // Check at the mutation boundary as well as in the UI: bulk and row actions must never consume an unfinished
            // calculation, nor one out of date unless the user took it as it is. Hidden results have already exhausted their
            // remaining eyes in VisibilityAnalysis.
            if (!on && (stale && !useStale || Running)) return;
            var renderers = new List<Renderer>();
            // Each object's renderers this toggle changes: what the record of the turned off keeps.
            var changed = RenderersOf(which, on, renderer => VisibilityRendererSwitch.Shows(renderer) != on);
            foreach (var (_, own) in changed) renderers.AddRange(own);
            if (renderers.Count == 0) return;
            Switch(renderers, on, undoName, FormerShadow);
            UvtLog.Info($"[Visibility] {(on ? "Turned on" : "Turned off")} {renderers.Count} renderer(s).");
            if (!on) RecordOff(changed, ids);
            // One nobody saw stood before nothing anybody saw. Taken as it is after that once, the result is not asked about
            // again for the next one.
            if (!on && changed.Exists(c => c.renderers.Count > 0 && !c.result.NeverSeen) && !(useStale && staleWhy == SeenTurnedOff))
                MarkStale(SeenTurnedOff);
            SceneView.RepaintAll();
            Repaint();
        }

        // The renderers shown or taken out of the picture in one Undo step, as changes of the tab's own.
        void Switch(List<Renderer> renderers, bool on, string undoName, Func<Renderer, ShadowCastingMode> former)
        {
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.RecordObjects(renderers.ToArray(), undoName);
            foreach (var renderer in renderers)
            {
                ownToggles[renderer.GetInstanceID()] = VisibilityScene.ViewSignature(renderer);
                if (on) VisibilityRendererSwitch.Show(renderer, former(renderer));
                else
                {
                    formerShadows[renderer.GetInstanceID()] = renderer.shadowCastingMode;
                    VisibilityRendererSwitch.Hide(renderer, state.keepShadows);
                }
                if (PrefabUtility.IsPartOfPrefabInstance(renderer))
                    PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            }
            Undo.CollapseUndoOperations(group);
            turnableDirty = true;
        }

        // The shadow mode a renderer had before its shadow alone was kept: of this session, else from the record of the turned off.
        ShadowCastingMode FormerShadow(Renderer renderer)
        {
            if (formerShadows.TryGetValue(renderer.GetInstanceID(), out var mode)) return mode;
            FindIfBack();
            foreach (var row in turnedOffRows)
                for (int i = 0; i < row.renderers.Length; i++)
                    if (row.renderers[i] == renderer) return row.entry.Former(row.entry.renderers[i]);
            return ShadowCastingMode.ShadowsOnly;
        }

        /// <summary>
        /// Each object's renderers that <paramref name="take"/> chooses, a renderer once. A LODGroup's parts share the later
        /// LODs' renderers that are no part's (VisibilityTarget.groupRest: a mesh merged from the parts): they go with the
        /// first of the LODGroup's parts in <paramref name="which"/>, and only once every part of the LODGroup goes (each is
        /// in <paramref name="which"/> or, when <paramref name="offCounts"/>, has its renderers off already); with
        /// <paramref name="anyPart"/>, with any part (turning back on: a part shown shows the merged mesh too).
        /// </summary>
        List<(VisibilityResult result, List<Renderer> renderers)> RenderersOf(IReadOnlyList<VisibilityResult> which, bool anyPart,
            Predicate<Renderer> take, bool offCounts = true)
        {
            var chosen = new List<(VisibilityResult result, List<Renderer> renderers)>(which.Count);
            var taken = new HashSet<Renderer>();
            HashSet<VisibilityTarget> going = null;
            foreach (var r in which)
            {
                var own = new List<Renderer>();
                TakeInto(own, r.target.renderers, take, taken);
                var rest = r.target.groupRest;
                if (rest != null && rest.Length > 0)
                {
                    if (!anyPart && going == null) going = TargetsOf(which);
                    if (anyPart || EveryPartGoes(r.target, going, offCounts)) TakeInto(own, rest, take, taken);
                }
                chosen.Add((r, own));
            }
            return chosen;
        }

        // The renderers take chooses that no object took before, added to own.
        static void TakeInto(List<Renderer> own, Renderer[] from, Predicate<Renderer> take, HashSet<Renderer> taken)
        {
            foreach (var renderer in from)
                if (renderer != null && take(renderer) && taken.Add(renderer)) own.Add(renderer);
        }

        static HashSet<VisibilityTarget> TargetsOf(IReadOnlyList<VisibilityResult> which)
        {
            var targets = new HashSet<VisibilityTarget>();
            foreach (var r in which) targets.Add(r.target);
            return targets;
        }

        // Whether every part of the part's LODGroup is among going or, when offCounts, has its renderers off already. A
        // LODGroup with a part the run did not judge (its mesh could not be read) keeps what its parts share.
        bool EveryPartGoes(VisibilityTarget part, HashSet<VisibilityTarget> going, bool offCounts)
        {
            if (results == null || part.group == null) return false;
            if (byObject == null) byObject = ByObject(results);
            if (!byObject.TryGetValue(part.group, out var parts)) return false;
            int judged = 0;
            foreach (var other in parts)
            {
                if (other.target.group != part.group) continue;
                judged++;
                if (!going.Contains(other.target) && !(offCounts && !AnyRendererOn(other.target))) return false;
            }
            return judged >= part.groupParts;
        }
    }
}
