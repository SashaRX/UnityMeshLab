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
//           model    a model is shown in the window
//           tab      the step's tab is open
//           press    the target was pressed
//           finish   the target was pressed and the work it started is over; work that was cancelled or
//                    stopped by an error does not count: the step waits for another press, or for Next
//           visible  the target is on the screen (a fold was opened)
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
        internal readonly List<GuideBlock> Blocks = new List<GuideBlock>();

        internal static GuideStep From(GuideMark mark, string lessonTab)
        {
            var step = new GuideStep { Tab = mark?["tab"] ?? lessonTab };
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
        /// <summary>A model is shown.</summary>
        internal bool Model;
        /// <summary>Work is in flight, in any tab.</summary>
        internal bool Busy;
        /// <summary>How many pieces of work have ended without their result so far (<see cref="UvProgress.CutShort"/>).</summary>
        internal int CutShort;
        /// <summary>The step's target is on the screen.</summary>
        internal bool Target;
        /// <summary>Seconds, from any start.</summary>
        internal double Time;
    }

    internal sealed class GuideLessonRun
    {
        // Work a press starts begins an update or two after it: this long after the press an idle window means it is over.
        internal const double WorkStartsWithin = .8;
        // A step done by what the user did stays this long with its tick before the next one comes.
        internal const double TickSeconds = .9;

        internal readonly GuidePage Lesson;
        internal int Index { get; private set; }
        /// <summary>What the step asked for is there.</summary>
        internal bool StepDone { get; private set; }
        /// <summary>The work the step waited for ended without its result: the step waits for another press, or for Next.</summary>
        internal bool WorkCutShort { get; private set; }

        // What was there already when the step came waits for Next: only a change the user made moves the lesson on by itself.
        bool first = true, byUser;
        double doneAt, pressedAt = -1;
        // The work cut short so far, as last seen and at the press.
        int cutSeen, cutAtPress;

        internal GuideLessonRun(GuidePage lesson)
        {
            Lesson = lesson;
        }

        internal GuideStep Step => Lesson.Steps[Index];
        internal bool Last => Index == Lesson.Steps.Count - 1;

        internal void Go(int index)
        {
            Index = Math.Max(0, Math.Min(Lesson.Steps.Count - 1, index));
            StepDone = WorkCutShort = false;
            first = true;
            byUser = false;
            pressedAt = -1;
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
            bool done = over ? !WorkCutShort : Holds(sight);
            if (done && !StepDone)
            {
                byUser = !first;
                doneAt = sight.Time;
            }
            StepDone = done;
            first = false;
            if (!done || !byUser || Last || sight.Time - doneAt < TickSeconds) return false;
            Go(Index + 1);
            return true;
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
