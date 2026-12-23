// GuideLesson.cs — a lesson: steps that take the user through a job in the window itself.
//
// A lesson is a page of the guide whose second-level headings are its steps, each with a
// comment saying what it points at and what makes it done:
//
//   <!-- step target="Fine-tuning > Max Triangles" done=press -->
//
//   target  the control the step is about, by the words on it; a path names the fold it
//           stands in ("Fine-tuning > Max Triangles"). None: the step only tells.
//   tab     the tab the step happens in (its id); the lesson's own tab without it.
//   done    next     the user presses Next (the default)
//           model    a model is shown in the window; in a tab that works on a model of its own choice
//                    (IUvToolOwnModel), that one is chosen
//           tab      the step's tab is open
//           press    the target was pressed
//           finish   the target was pressed and the work it started is over; work that was cancelled or
//                    stopped by an error does not count: the step waits for another press, or for Next
//           visible  the target is on the screen (a fold was opened)
//   stay    yes: what the user did gets its tick and the step waits for Next, for a step that still has something to
//           read or to look at then. Without it the next step comes by itself a moment after the tick.
//
// GuideLessonRun is a lesson being taken: which step, and whether what the window shows
// makes it done. It holds no Unity object: the window tells it what it sees.
using System;
using System.Collections.Generic;

namespace SashaRX.UnityMeshLab
{
    internal enum GuideStepDone
    {
        Next,
        Model,
        Tab,
        Press,
        Finish,
        Visible,
    }

    internal sealed class GuideStep
    {
        internal string Title;
        /// <summary>The control the step points at, from the fold inwards; empty for a step that only tells.</summary>
        internal string[] Target = Array.Empty<string>();
        internal string Tab;
        internal GuideStepDone Done;
        /// <summary>Done, the step waits for Next: there is something to read or to look at in it still.</summary>
        internal bool Stay;
        /// <summary>The user is asked to press the target.</summary>
        internal bool AsksPress => Done == GuideStepDone.Press || Done == GuideStepDone.Finish;
        internal readonly List<GuideBlock> Blocks = new List<GuideBlock>();

        internal static GuideStep From(GuideMark mark, string lessonTab)
        {
            var step = new GuideStep { Tab = mark?["tab"] ?? lessonTab, Stay = mark?["stay"] == "yes" };
            string target = mark?["target"];
            if (!string.IsNullOrEmpty(target))
                step.Target = Array.ConvertAll(target.Split('>'), part => part.Trim());
            if (Enum.TryParse(mark?["done"] ?? "next", true, out GuideStepDone done)) step.Done = done;
            return step;
        }
    }

    /// <summary>What the window sees at one moment, as a lesson's step asks for it.</summary>
    internal struct GuideSight
    {
        internal string Tab;
        /// <summary>A model is shown, or the tab has one of its own.</summary>
        internal bool Model;
        /// <summary>Work is in flight, in any tab.</summary>
        internal bool Busy;
        /// <summary>How many pieces of work have ended without their result so far (<see cref="UvProgress.CutShort"/>).</summary>
        internal int CutShort;
        /// <summary>The step's target is on the screen.</summary>
        internal bool Target;
        /// <summary>The step's tab is shown, and neither its target nor a closed title over it is drawn.</summary>
        internal bool Missing;
        /// <summary>Seconds, from any start.</summary>
        internal double Time;
    }

    internal sealed class GuideLessonRun
    {
        // Work a press starts begins an update or two after it: this long after the press an idle window means it is over.
        internal const double WorkStartsWithin = .8;
        // A step done by what the user did stays this long with its tick before the next one comes.
        internal const double TickSeconds = .9;
        // A tab just opened, or one that lays itself out anew, draws its controls a moment later.
        internal const double MissingAfter = .6;

        internal readonly GuidePage Lesson;
        internal int Index { get; private set; }
        /// <summary>What the step asked for is there.</summary>
        internal bool StepDone { get; private set; }
        /// <summary>The work the step waited for ended without its result: the step waits for another press, or for Next.</summary>
        internal bool WorkCutShort { get; private set; }
        /// <summary>What the step is about is not in the window: a step before was left out, or it is not for this model.</summary>
        internal bool Missing { get; private set; }

        // What was there already when the step came waits for Next: only a change the user made moves the lesson on by itself.
        bool first = true, byUser;
        double doneAt, pressedAt = -1, missingAt = -1;
        // The work cut short so far, as last seen and at the press.
        int cutSeen, cutAtPress;

        internal GuideLessonRun(GuidePage lesson)
        {
            Lesson = lesson;
        }

        internal GuideStep Step => Lesson.Steps[Index];
        internal bool Last => Index == Lesson.Steps.Count - 1;
        /// <summary>The step's button was pressed and the work it started goes on.</summary>
        internal bool Working => Step.Done == GuideStepDone.Finish && pressedAt >= 0 && !StepDone && !WorkCutShort;

        internal void Go(int index)
        {
            Index = Math.Max(0, Math.Min(Lesson.Steps.Count - 1, index));
            StepDone = WorkCutShort = Missing = false;
            first = true;
            byUser = false;
            pressedAt = missingAt = -1;
        }

        /// <summary>A control was pressed (its label's <see cref="UiLandmarks.Key"/>).</summary>
        internal void Pressed(string key, double time)
        {
            var target = Step.Target;
            if (target.Length == 0 || key != UiLandmarks.Key(target[target.Length - 1])) return;
            pressedAt = time;
            cutAtPress = cutSeen;
            WorkCutShort = false;
        }

        /// <summary>Holds the step against what the window shows. True when the lesson moved to the next step.</summary>
        internal bool Look(GuideSight sight)
        {
            cutSeen = sight.CutShort;
            bool over = Step.Done == GuideStepDone.Finish && WorkOver(sight);
            // Work that failed once the step is done was other work.
            WorkCutShort = over && !StepDone && cutSeen != cutAtPress;
            // A press and its work, once done, stay done: what the user runs from then on is other work.
            bool done = StepDone && Step.AsksPress || (over ? !WorkCutShort : Holds(sight));
            if (done && !StepDone)
            {
                byUser = !first;
                doneAt = sight.Time;
            }
            StepDone = done;
            first = false;
            LookForTarget(sight);
            if (!done || Step.Stay || !byUser || Last || sight.Time - doneAt < TickSeconds) return false;
            Go(Index + 1);
            return true;
        }

        // Of a step that waits for a model, for its tab or for its target to appear, the words of the step say how to get there.
        void LookForTarget(GuideSight sight)
        {
            bool missing = sight.Missing && !sight.Busy && !StepDone && (Step.Done == GuideStepDone.Next || Step.AsksPress);
            if (!missing) missingAt = -1;
            else if (missingAt < 0) missingAt = sight.Time;
            Missing = missing && sight.Time - missingAt >= MissingAfter;
        }

        // The work a press started is over, whichever way it ended.
        bool WorkOver(GuideSight sight) => pressedAt >= 0 && !sight.Busy && sight.Time - pressedAt > WorkStartsWithin;

        // Of a step that waits for work: never by itself, WorkOver says it.
        bool Holds(GuideSight sight) => Step.Done switch
        {
            GuideStepDone.Model => sight.Model,
            GuideStepDone.Tab => sight.Tab == Step.Tab,
            GuideStepDone.Press => pressedAt >= 0,
            GuideStepDone.Visible => sight.Target,
            _ => false,
        };
    }
}
