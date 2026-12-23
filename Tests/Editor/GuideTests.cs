using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // The guide beside the tabs: its Markdown read, a lesson taken step by step, a control found by its words.
    public class GuideTests
    {
        const string Page = @"<!-- page tab=cleanup order=20 -->
# Cleanup: check a model and fix it

Finds what is **wrong** with a model.
It goes on here.

## Controls

| Control | What it does |
|---|---|
| **Check All** | Runs every check. |
| **Fix** / **Fix N meshes** | Repairs what was found. |

1. First
2. Second [the lesson](lessons/first-steps.md)
   - deeper

> [!NOTE]
> A note.

```mermaid
graph TD
```
";

        static List<GuideBlock> Of(List<GuideBlock> blocks, GuideBlockKind kind) => blocks.FindAll(block => block.Kind == kind);

        [Test]
        public void APageIsReadIntoItsBlocks()
        {
            var blocks = GuideText.Parse(Page);
            Assert.AreEqual("Finds what is <b>wrong</b> with a model. It goes on here.", Of(blocks, GuideBlockKind.Paragraph)[0].Text);
            Assert.AreEqual(2, Of(blocks, GuideBlockKind.Row).Count, "The head of a table and its rule are no rows");
            Assert.AreEqual("Runs every check.", Of(blocks, GuideBlockKind.Row)[0].Detail);
            Assert.AreEqual("2", Of(blocks, GuideBlockKind.Number)[1].Detail);
            Assert.AreEqual(1, Of(blocks, GuideBlockKind.Bullet)[0].Level);
            Assert.AreEqual("A note.", Of(blocks, GuideBlockKind.Note)[0].Text);
            Assert.IsEmpty(Of(blocks, GuideBlockKind.Code), "A diagram's source is not shown");
        }

        [Test]
        public void ALinkKeepsWhereItLeads()
        {
            var item = Of(GuideText.Parse(Page), GuideBlockKind.Number)[1];
            Assert.AreEqual("the lesson", item.Links[0].Text);
            Assert.AreEqual("lessons/first-steps.md", item.Links[0].Target);
        }

        [Test]
        public void StarsInCodeAreTheUsersToType()
        {
            Assert.AreEqual("Type <b>SM_*</b> or <b>*</b>", GuideText.Parse("Type `SM_*` or `*`")[0].Text);
        }

        [Test]
        public void APageKnowsItsTabItsTitleAndItsControls()
        {
            var page = GuidePage.Parse("cleanup", Page);
            Assert.AreEqual("cleanup", page.Tab);
            Assert.AreEqual(20, page.Order);
            Assert.IsFalse(page.IsLesson);
            Assert.AreEqual("Cleanup: check a model and fix it", page.Title);
            Assert.AreEqual("Finds what is wrong with a model. It goes on here.", page.Summary);
            Assert.AreEqual("Repairs what was found.", page.Controls[UiLandmarks.Key("Fix 12 meshes")]);
            Assert.AreEqual("Check a model and fix it", new GuideBook(new[] { page }).JobOfTab("cleanup"));
        }

        const string LessonText = @"<!-- lesson tab=cleanup order=1 minutes=5 -->
# First steps

What you will do.

## Show a model
<!-- step done=model -->

Select it.

## Check it
<!-- step target=""Check All"" done=finish -->

Press it.

## The end

That is all.
";

        [Test]
        public void ALessonsHeadingsAreItsSteps()
        {
            var lesson = GuidePage.Parse("first-steps", LessonText);
            Assert.IsTrue(lesson.IsLesson);
            Assert.AreEqual(5, lesson.Minutes);
            CollectionAssert.AreEqual(new[] { "Show a model", "Check it", "The end" }, lesson.Steps.Select(step => step.Title));
            CollectionAssert.AreEqual(new[] { GuideStepDone.Model, GuideStepDone.Finish, GuideStepDone.Next }, lesson.Steps.Select(step => step.Done));
            CollectionAssert.AreEqual(new[] { "Check All" }, lesson.Steps[1].Target);
            Assert.AreEqual("cleanup", lesson.Steps[1].Tab, "A step without a tab is in the lesson's");
            Assert.AreEqual("Press it.", lesson.Steps[1].Blocks[0].Text);
        }

        [Test]
        public void WhatTheUserDidMovesTheLessonOn()
        {
            var run = new GuideLessonRun(GuidePage.Parse("first-steps", LessonText));
            Assert.IsFalse(run.Look(new GuideSight { Time = 0 }));
            Assert.IsFalse(run.Look(new GuideSight { Model = true, Time = 1 }), "The tick is seen first");
            Assert.IsTrue(run.StepDone);
            Assert.IsTrue(run.Look(new GuideSight { Model = true, Time = 1 + GuideLessonRun.TickSeconds + .1 }));
            Assert.AreEqual(1, run.Index);
        }

        [Test]
        public void WhatWasThereAlreadyWaitsForNext()
        {
            var run = new GuideLessonRun(GuidePage.Parse("first-steps", LessonText));
            run.Look(new GuideSight { Model = true, Time = 0 });
            Assert.IsTrue(run.StepDone);
            Assert.IsFalse(run.Look(new GuideSight { Model = true, Time = 100 }));
            Assert.AreEqual(0, run.Index);
        }

        [Test]
        public void AStepOfWorkEndsWhenTheWorkDoes()
        {
            var run = new GuideLessonRun(GuidePage.Parse("first-steps", LessonText));
            run.Go(1);
            run.Look(new GuideSight { Time = 0 });
            run.Pressed(UiLandmarks.Key("Another button"), 1);
            run.Look(new GuideSight { Time = 5 });
            Assert.IsFalse(run.StepDone);
            run.Pressed(UiLandmarks.Key("Check All"), 6);
            run.Look(new GuideSight { Time = 6.1 });
            Assert.IsFalse(run.StepDone, "The work may not have begun yet");
            run.Look(new GuideSight { Busy = true, Time = 8 });
            Assert.IsFalse(run.StepDone);
            run.Look(new GuideSight { Time = 9 });
            Assert.IsTrue(run.StepDone);
        }

        // At the step of the press, with work cut short once already before it.
        static GuideLessonRun AfterThePress(int cutBefore)
        {
            var run = new GuideLessonRun(GuidePage.Parse("first-steps", LessonText));
            run.Go(1);
            run.Look(new GuideSight { CutShort = cutBefore, Time = 0 });
            run.Pressed(UiLandmarks.Key("Check All"), 1);
            run.Look(new GuideSight { CutShort = cutBefore, Busy = true, Time = 2 });
            return run;
        }

        [Test]
        public void WorkThatWasCancelledOrFailedLeavesItsStepOpen()
        {
            var run = AfterThePress(0);
            Assert.IsFalse(run.Look(new GuideSight { CutShort = 1, Time = 3 }));
            Assert.IsFalse(run.StepDone, "There is no result to go on to");
            Assert.IsTrue(run.WorkCutShort, "and the pane says so");
            Assert.IsFalse(run.Look(new GuideSight { CutShort = 1, Time = 30 }), "The lesson does not move on by itself");
            Assert.AreEqual(1, run.Index);

            run.Pressed(UiLandmarks.Key("Check All"), 31);
            Assert.IsFalse(run.WorkCutShort, "Pressed again: the work runs anew");
            run.Look(new GuideSight { CutShort = 1, Busy = true, Time = 32 });
            run.Look(new GuideSight { CutShort = 1, Time = 33 });
            Assert.IsTrue(run.StepDone);
            Assert.IsTrue(run.Look(new GuideSight { CutShort = 1, Time = 33 + GuideLessonRun.TickSeconds + .1 }));
        }

        [Test]
        public void NextLeavesAStepWhoseWorkWasCutShort()
        {
            var run = AfterThePress(0);
            run.Look(new GuideSight { CutShort = 1, Time = 3 });
            run.Go(run.Index + 1);
            Assert.AreEqual(2, run.Index);
            Assert.IsFalse(run.WorkCutShort);
        }

        [Test]
        public void WorkCutShortBeforeThePressOrAfterTheStepIsNotItsWork()
        {
            var run = AfterThePress(3);
            run.Look(new GuideSight { CutShort = 3, Time = 3 });
            Assert.IsTrue(run.StepDone);
            run.Look(new GuideSight { CutShort = 4, Time = 3.1 });
            Assert.IsTrue(run.StepDone, "Done stays done: what failed now is other work");
        }

        [Test]
        public void AStepWithMoreToReadStaysWithItsTick()
        {
            var run = new GuideLessonRun(GuidePage.Parse("first-steps", LessonText.Replace("done=finish", "done=finish stay=yes")));
            Assert.IsFalse(run.Lesson.Steps[0].Stay);
            Assert.IsTrue(run.Lesson.Steps[1].Stay);
            run.Go(1);
            run.Look(new GuideSight { Time = 0 });
            run.Pressed(UiLandmarks.Key("Check All"), 1);
            Assert.IsTrue(run.Working);
            Assert.IsFalse(run.Look(new GuideSight { Time = 3 }));
            Assert.IsTrue(run.StepDone, "Done, and it says so");
            Assert.IsFalse(run.Working);
            Assert.IsFalse(run.Look(new GuideSight { Time = 60 }), "What it came to is read first: Next leads on");

            Assert.IsFalse(run.Look(new GuideSight { Busy = true, Time = 61 }));
            Assert.IsTrue(run.StepDone, "Other work started meanwhile takes nothing back");
            run.Look(new GuideSight { CutShort = 1, Time = 62 });
            Assert.IsTrue(run.StepDone);
            Assert.IsFalse(run.WorkCutShort);
        }

        [Test]
        public void AControlThatIsNotThereIsSaidAfterAMoment()
        {
            var run = new GuideLessonRun(GuidePage.Parse("first-steps", LessonText));
            run.Go(1);
            run.Look(new GuideSight { Missing = true, Time = 0 });
            Assert.IsFalse(run.Missing, "A tab just opened draws its controls a moment later");
            run.Look(new GuideSight { Missing = true, Time = GuideLessonRun.MissingAfter + .1 });
            Assert.IsTrue(run.Missing);
            run.Look(new GuideSight { Missing = true, Busy = true, Time = 2 });
            Assert.IsFalse(run.Missing, "While work runs a tab may show less");
            run.Look(new GuideSight { Missing = true, Time = 3 });
            Assert.IsFalse(run.Missing, "The moment is counted anew");

            run.Go(0);
            run.Look(new GuideSight { Missing = true, Time = 10 });
            run.Look(new GuideSight { Missing = true, Time = 20 });
            Assert.IsFalse(run.Missing, "A step that waits for a model says itself how to show one");
        }

        [Test]
        public void NextIsQuietWhileSomethingElseIsToBePressed()
        {
            GuideStep Step(GuideStepDone done) => new GuideStep { Done = done };
            Assert.AreEqual(UiRole.Primary, GuidePane.NextRole(Step(GuideStepDone.Next), false));
            foreach (var done in new[] { GuideStepDone.Press, GuideStepDone.Finish, GuideStepDone.Model, GuideStepDone.Tab, GuideStepDone.Visible })
            {
                Assert.AreEqual(UiRole.Neutral, GuidePane.NextRole(Step(done), false), done.ToString());
                Assert.AreEqual(UiRole.Apply, GuidePane.NextRole(Step(done), true), done.ToString());
            }
        }

        [Test]
        public void ThePointerSaysWhatTheUserCanDoWithTheControl()
        {
            var press = new GuideStep { Done = GuideStepDone.Press };
            var read = new GuideStep();
            var button = Mark("Check All", 0);
            var off = new UiLandmark("Check All", null, new Rect(0, 0, 100, 20), enabled: false);
            Assert.AreEqual("Press this", UvToolHub.PointerWords(press, button, true, false, false));
            Assert.AreEqual("Look here", UvToolHub.PointerWords(read, button, true, false, false));
            Assert.AreEqual("It is off now: point at it to read why", UvToolHub.PointerWords(press, off, true, false, false));
            Assert.AreEqual("Wait: the work is running", UvToolHub.PointerWords(press, off, true, false, true), "It is off because it works");
            Assert.AreEqual("Open this first", UvToolHub.PointerWords(press, button, true, true, false), "The button of the step's tab");

            var closed = Mark("Mesh Data", 0).Ending(1, true);
            Assert.AreEqual("Open this first", UvToolHub.PointerWords(press, closed, false, false, false));
            Assert.AreEqual("Press this", UvToolHub.PointerWords(press, closed, true, false, false), "The title itself is what the step asks to press");
            Assert.AreEqual("Open this first", UvToolHub.PointerWords(read, closed, true, false, false), "What the step tells about is inside");
            Assert.AreEqual("Look here", UvToolHub.PointerWords(press, Mark("Mesh Data", 0).Ending(3), false, false, false), "It is open: the control is not there");
        }

        [Test]
        public void WhatThePointerAndThePaneSayIsInRussianToo()
        {
            var language = GuideLibrary.Language;
            try
            {
                GuideLibrary.Language = GuideLanguage.Russian;
                foreach (string words in new[] { "Press this", "Look here", "Open this first", "Wait: the work is running", "It is off now: point at it to read why", GuidePane.MissingWords })
                    Assert.AreNotEqual(words, GuideWords.Of(words));
            }
            finally { GuideLibrary.Language = language; }
        }

        [Test]
        public void ALessonStaysInItsSteps()
        {
            var run = new GuideLessonRun(GuidePage.Parse("first-steps", LessonText));
            run.Go(-3);
            Assert.AreEqual(0, run.Index);
            run.Go(30);
            Assert.IsTrue(run.Last);
        }

        [TestCase("Fix 3 meshes", "Fix 12 meshes")]
        [TestCase("Fix 3 meshes", "Fix N meshes")]
        [TestCase("NaN / Inf", "nan / inf")]
        [TestCase("Work on 'Crate'", "Work on")]
        [TestCase("Fine-tuning (changed)", "Fine-tuning")]
        [TestCase("Target: UV0", "Target")]
        [TestCase("Save…", "Save")]
        [TestCase("\u25B8 Source", "Source")]
        [TestCase("<b>Check All</b>", "check all")]
        [TestCase("LOD2 pixel error", "LOD0 pixel error")]
        [TestCase("LOD12 triangle limit, %", "LOD N triangle limit, %")]
        public void TwoLabelsOfOneControlAreOne(string drawn, string named) =>
            Assert.AreEqual(UiLandmarks.Key(named), UiLandmarks.Key(drawn));

        [Test]
        public void ANamesDigitIsKept()
        {
            Assert.AreNotEqual(UiLandmarks.Key("UV1"), UiLandmarks.Key("UV2"));
            Assert.AreNotEqual(UiLandmarks.Key("LOD0"), UiLandmarks.Key("LOD1"));
            Assert.AreEqual("lod0", UiLandmarks.Key("LOD0 (S)"), "a level's button, the source marked");
            Assert.AreNotEqual(UiLandmarks.Key("LOD1 pixel error"), UiLandmarks.Key("LOD1 triangle limit, %"));
            Assert.AreEqual("3d", UiLandmarks.Key("3D"));
        }

        static UiLandmark Mark(string label, float y, bool onScreen = true) => new UiLandmark(label, null, new Rect(0, y, 100, 20), onScreen);

        [Test]
        public void AControlInAClosedFoldIsFoundByItsFold()
        {
            var closed = new[] { Mark("Bake", 0), Mark("Fine-tuning", 20) };
            Assert.IsTrue(UiLandmarks.Find(closed, new[] { "Fine-tuning", "Radius" }, out var found, out bool reached));
            Assert.AreEqual("Fine-tuning", found.Label);
            Assert.IsFalse(reached);

            var open = new[] { Mark("Radius", 0), Mark("Fine-tuning", 20), Mark("Radius", 40) };
            Assert.IsTrue(UiLandmarks.Find(open, new[] { "Fine-tuning", "Radius" }, out found, out reached));
            Assert.IsTrue(reached);
            Assert.AreEqual(40, found.Rect.y, "The one inside the fold, not its namesake over it");
        }

        [Test]
        public void ATitleHoldsOnlyWhatStandsInIt()
        {
            // Mesh Data is closed: the Check All after it is another part's.
            var closed = new[] { Mark("Check All", 0), Mark("Mesh Data", 20).Ending(2), Mark("LOD Levels", 40), Mark("Check All", 60) };
            Assert.IsTrue(UiLandmarks.Find(closed, new[] { "Mesh Data", "Check All" }, out var found, out bool reached));
            Assert.AreEqual("Mesh Data", found.Label);
            Assert.IsFalse(reached);

            var open = new[] { Mark("Check All", 0), Mark("Mesh Data", 20).Ending(3), Mark("Check All", 40), Mark("Check All", 60) };
            Assert.AreEqual(2, UiLandmarks.Find(open, new[] { "Mesh Data", "Check All" }, out reached));
            Assert.IsTrue(reached);

            Assert.IsFalse(UiLandmarks.Find(open, new[] { "Materials", "Check All" }, out _, out _), "A part that is not drawn is not one of its buttons");
        }

        [Test]
        public void ATitleWithNothingUnderItIsClosed()
        {
            UiLandmark Defaults(float y) => new UiLandmark("Defaults", null, new Rect(200, y + 1, 60, 18));
            Assert.IsTrue(UiLandmarks.NothingUnder(new[] { Mark("Bake", 0), Mark("Fine-tuning", 20) }, 1));
            Assert.IsTrue(UiLandmarks.NothingUnder(new[] { Mark("Fine-tuning", 20), Defaults(20) }, 0), "Defaults stands on the title's own row");
            Assert.IsFalse(UiLandmarks.NothingUnder(new[] { Mark("Fine-tuning", 20), Defaults(20), Mark("Radius", 40) }, 0));
        }

        [Test]
        public void AControlUnderTheColumnsFootIsNotOnTheScreen()
        {
            var column = new Rect(0, 40, 300, 700);
            Rect scrolled = UiColumns.OverFoot(column, 100);
            Assert.AreEqual(640f, scrolled.yMax);
            Assert.AreEqual(column, UiColumns.OverFoot(column, 0));
            var button = new Rect(10, 700, 200, 24);
            UiLandmarks.InColumn(button, column, out bool onScreen);
            Assert.IsTrue(onScreen, "It is inside the column");
            UiLandmarks.InColumn(button, scrolled, out onScreen);
            Assert.IsFalse(onScreen, "and behind its foot: it is scrolled in");
            Rect inside = UiLandmarks.InColumn(new Rect(10, 630, 200, 24), scrolled, out onScreen);
            Assert.IsFalse(onScreen, "Less than half of it is in view");
            Assert.AreEqual(10f, inside.height);
        }

        [Test]
        public void APressIsOfTheControlTheStepIsAbout()
        {
            var marks = new[] { Mark("Check All", 0), Mark("Mesh Data", 20).Ending(3), Mark("Check All", 40) };
            var path = new[] { "Mesh Data", "Check All" };
            string key = UiLandmarks.Key("Check All");
            Assert.IsTrue(UiLandmarks.IsPressOf(marks, path, key, new Vector2(10, 50)));
            Assert.IsFalse(UiLandmarks.IsPressOf(marks, path, key, new Vector2(10, 10)), "Its namesake over it");
            Assert.IsTrue(UiLandmarks.IsPressOf(marks, path, key, null), "By the keyboard: there is no place to go by");
            Assert.IsFalse(UiLandmarks.IsPressOf(marks, new[] { "Mesh Data", "Fix All" }, UiLandmarks.Key("Mesh Data"), null), "The title of a control not there");
        }

        [Test]
        public void AControlIsExplainedByThePageOfWhoeverDrawsIt()
        {
            var book = new GuideBook(new[]
            {
                GuidePage.Parse("window", "<!-- page order=2 -->\n# The window\n\nWords.\n\n| Control | What it does |\n|---|---|\n| **Clear** | Lets go of the island. |\n"),
                GuidePage.Parse("cleanup", "<!-- page tab=cleanup order=20 -->\n# Cleanup: check\n\nWords.\n\n| Control | What it does |\n|---|---|\n| **Check All** | Runs every check. |\n"),
            });
            UiLandmark Drawn(string label, bool ofWindow) => new UiLandmark(label, "Its tooltip.", default, true, ofWindow);
            Assert.AreEqual("Lets go of the island.", GuidePane.Explain(book, "cleanup", Drawn("Clear", true)));
            Assert.AreEqual("Its tooltip.", GuidePane.Explain(book, "cleanup", Drawn("Clear", false)), "The tab's own Clear is not the window's");
            Assert.AreEqual("Runs every check.", GuidePane.Explain(book, "cleanup", Drawn("Check All", false)));
        }

        [Test]
        public void ATabsPageAndItsLessonHaveOneNameAndTwoIds()
        {
            Assert.AreEqual("cleanup", GuideLibrary.IdOf("/package/Guide/en/cleanup.md"));
            Assert.AreEqual("lessons/cleanup", GuideLibrary.IdOf(@"C:\package\Guide\en\lessons\cleanup.md"));
            var book = new GuideBook(new[] { GuidePage.Parse("cleanup", Page), GuidePage.Parse("lessons/cleanup", LessonText), GuidePage.Parse("lessons/first-steps", LessonText) });
            Assert.IsFalse(book.Find("../cleanup.md#controls").IsLesson);
            Assert.IsTrue(book.Find("lessons/cleanup.md").IsLesson);
            Assert.IsTrue(book.Find("../lessons/cleanup.md").IsLesson);
            Assert.AreEqual("lessons/first-steps", book.Find("first-steps.md").Id, "A lesson linked from the lesson beside it");
            Assert.IsNotNull(book.Find(GuideLibrary.FirstLesson));
        }

        [Test]
        public void ThePageUnderItsLessonsButtonDoesNotSendToTheLessonAgain()
        {
            const string text = "<!-- page tab=cleanup order=20 -->\n# Cleanup: check\n\nWhat it does.\n\n"
                + "First time here? Take the lesson [Check a model](lessons/cleanup.md).\n\n## Then\n\nAlso in [Check a model](lessons/cleanup.md).\n";
            var page = GuidePage.Parse("cleanup", text);
            var shown = page.UnderItsLesson("lessons/cleanup");
            Assert.AreEqual(page.Blocks.Count - 1, shown.Count, "The line over the first heading is the button's work here");
            Assert.AreEqual(1, shown.Count(block => block.Links != null), "A link further down stays");
            Assert.AreSame(shown, page.UnderItsLesson("lessons/cleanup"), "The same blocks every frame: the page is laid out once");
            var other = GuidePage.Parse("cleanup", text);
            Assert.AreEqual(other.Blocks.Count, other.UnderItsLesson("lessons/first-steps").Count);
        }

        [Test]
        public void TheButtonOnARowIsTakenBeforeTheRow()
        {
            var marks = new[] { new UiLandmark("Row", null, new Rect(0, 0, 200, 20)), new UiLandmark("Fix", null, new Rect(150, 0, 40, 20)) };
            Assert.IsTrue(UiLandmarks.At(marks, new Vector2(160, 10), out var found));
            Assert.AreEqual("Fix", found.Label);
            Assert.IsTrue(UiLandmarks.At(marks, new Vector2(10, 10), out found));
            Assert.AreEqual("Row", found.Label);
            Assert.IsFalse(UiLandmarks.At(marks, new Vector2(10, 100), out _));
        }

        [Test]
        public void TheWordsStandBesideTheControlInsideTheWindow()
        {
            var bounds = new Rect(0, 0, 800, 600);
            var size = new Vector2(200, 60);
            foreach (var target in new[] { new Rect(10, 10, 80, 20), new Rect(700, 300, 90, 20), new Rect(5, 570, 790, 25), new Rect(5, 5, 790, 25) })
            {
                Rect box = GuidePointer.Beside(target, size, bounds);
                Assert.IsFalse(box.Overlaps(target), $"{box} over {target}");
                Assert.IsTrue(bounds.Contains(box.min) && box.xMax <= bounds.xMax && box.yMax <= bounds.yMax, $"{box} leaves the window");
            }
        }

        static readonly Vector2 Words = new Vector2(230, 41);

        // A sidebar with a foot beside a canvas between its bars, as a tab of one model stands in a window with the guide open.
        static readonly Rect Window = new Rect(0, 0, 1014, 830), Body = new Rect(0, 40, 1014, 790), Canvas = new Rect(336, 100, 678, 710);
        static readonly Rect Sidebar = new Rect(0, 40, 330, 720), Bars = new Rect(336, 40, 678, 790), Rows = new Rect(0, 0, 1360, 40);

        static UiLandmark At(string label, Rect rect, Rect column) => new UiLandmark(label, null, rect, column: column);

        static Rect WordsBeside(UiLandmark[] marks, int self, Rect canvas) =>
            GuidePointer.Beside(marks[self].Rect, Words, Window, UvToolHub.RoomsFor(marks[self].Rect, marks[self].Column, Body, canvas), marks, self);

        static void CoversNothing(Rect box, UiLandmark[] marks)
        {
            foreach (var mark in marks) Assert.IsFalse(box.Overlaps(mark.Rect), $"{box} over {mark.Label}");
            Assert.IsTrue(box.xMin >= Window.xMin && box.yMin >= Window.yMin && box.xMax <= Window.xMax && box.yMax <= Window.yMax, $"{box} leaves the window");
        }

        [Test]
        public void TheWordsKeepOffTheOtherControls()
        {
            var foot = new Rect(0, 760, 330, 70);
            var marks = new[]
            {
                At("Vertices", new Rect(5, 95, 50, 18), Sidebar), At("Textures", new Rect(55, 95, 50, 18), Sidebar),
                At("AO", new Rect(5, 115, 22, 18), Sidebar), At("Colours", new Rect(27, 115, 50, 18), Sidebar),
                At("Overwrite FBX", new Rect(3, 800, 155, 24), foot), At("Export New FBX", new Rect(160, 800, 155, 24), foot),
                At("LOD0", new Rect(340, 42, 40, 18), Bars), At("Frame", new Rect(960, 42, 40, 18), Bars), At("Pick", new Rect(340, 80, 100, 18), Bars),
                At("UV", new Rect(500, 780, 90, 22), Bars), At("3D", new Rect(590, 780, 90, 22), Bars), At("Wire", new Rect(340, 812, 36, 18), Bars),
                At("Model", new Rect(80, 0, 80, 20), Rows), At("Surface", new Rect(160, 0, 80, 20), Rows), At("Level", new Rect(240, 0, 80, 20), Rows),
                At("Cleanup", new Rect(0, 20, 80, 20), Rows), At("reStruct", new Rect(80, 20, 80, 20), Rows),
                At("Guide", new Rect(1300, 20, 60, 20), Rows),
            };
            for (int i = 0; i < marks.Length; i++) CoversNothing(WordsBeside(marks, i, Canvas), marks);
            Assert.AreEqual(Canvas.xMin, WordsBeside(marks, 2, Canvas).xMin, 10f, "Of a control of the sidebar: over the canvas, at its edge");
        }

        [Test]
        public void TheWordsStandUnderTheRowsOfTabsInAFullWindowTab()
        {
            var whole = new[] { At("Model", new Rect(80, 0, 80, 20), Rows), At("Surface", new Rect(160, 0, 80, 20), Rows), At("Start", new Rect(0, 20, 80, 20), Rows) };
            Rect box = WordsBeside(whole, 0, default);
            CoversNothing(box, whole);
            Assert.AreEqual(80f, box.xMin);
            Assert.Greater(box.yMin, Body.yMin, "Under both rows, not only its own");
        }

        [Test]
        public void TheWordsOfASettingStandPastItsColumnInAFullWindowTab()
        {
            var column = new Rect(0, 46, 370, 780);
            var pane = new Rect(376, 46, 638, 780);
            var marks = new[] { At("Width", new Rect(5, 290, 330, 20), column), At("Square", new Rect(5, 312, 330, 20), column), At("Save Included", new Rect(5, 340, 360, 30), column),
                At("Suffix", new Rect(385, 290, 500, 20), pane) };
            Assert.GreaterOrEqual(WordsBeside(marks, 0, default).xMin, column.xMax, "One control across the window is covered before a neighbour is");
            var room = UvToolHub.RoomsFor(marks[3].Rect, pane, Body, default).Single();
            Assert.AreEqual(pane.xMin, room.xMax, .001f, "A control at the left edge of the result pane has the settings column beside it");
            Assert.IsEmpty(UvToolHub.RoomsFor(new Rect(868, 64, 92, 18), pane, Body, default), "One far into the pane has the sides of its own");
        }

        [Test]
        public void TheWordsKeepOffWhatTheStepAsksToRead()
        {
            var pane = new Rect(376, 46, 638, 780);
            var texts = new[] { new UiTextPlace(new Rect(385, 248, 300, 18), pane), new UiTextPlace(new Rect(385, 318, 400, 32), pane), new UiTextPlace(new Rect(385, 352, 300, 16), pane) };
            var marks = new[] { At("Show", new Rect(385, 290, 90, 24), pane), At("Fix", new Rect(800, 290, 90, 24), pane) };
            // A title over the button and two findings close under it: level with the button's own edge there is room.
            Rect box = GuidePointer.Beside(marks[0].Rect, Words, Window, null, marks, 0, texts);
            CoversNothing(box, marks);
            foreach (var text in texts) Assert.IsFalse(box.Overlaps(text.Rect), $"{box} over the words at {text.Rect}");

            // Without the title: over the button, not on the finding under it nor on the button beside it.
            marks[1] = At("Fix", new Rect(481, 290, 90, 24), pane);
            box = GuidePointer.Beside(marks[0].Rect, Words, Window, null, marks, 0, new[] { texts[1] });
            CoversNothing(box, marks);
            Assert.IsFalse(box.Overlaps(texts[1].Rect), $"{box} over the words at {texts[1].Rect}");
        }

        [Test]
        public void TheWordsOfASettingStandUnderTheBoxThatSaysThereIsNoResult()
        {
            var column = new Rect(0, 46, 370, 780);
            var pane = new Rect(376, 46, 638, 780);
            var none = new UiTextPlace(new Rect(385, 48, 600, 54), pane);
            var marks = new[] { At("Width", new Rect(5, 60, 330, 20), column), At("Square", new Rect(5, 82, 330, 20), column) };
            Rect box = GuidePointer.Beside(marks[0].Rect, Words, Window, UvToolHub.RoomsFor(marks[0].Rect, column, Body, default), marks, 0, new[] { none });
            CoversNothing(box, marks);
            Assert.GreaterOrEqual(box.xMin, column.xMax);
            Assert.GreaterOrEqual(box.yMin, none.Rect.yMax, "Under the box, which is read");
        }

        [Test]
        public void WhereEveryPlaceCoversSomethingTheFewestAreCovered()
        {
            var bounds = new Rect(0, 0, 300, 200);
            var marks = new List<UiLandmark> { new UiLandmark("Bake", null, new Rect(10, 90, 280, 20)) };
            for (int i = 0; i < 3; i++) marks.Add(new UiLandmark("Under " + i, null, new Rect(10, 112 + 20 * i, 280, 18)));
            marks.Add(new UiLandmark("Over", null, new Rect(10, 50, 280, 18)));
            Rect box = GuidePointer.Beside(marks[0].Rect, Words, bounds, null, marks, 0);
            Assert.Less(box.yMax, marks[0].Rect.yMin);
        }

        [Test]
        public void TheShadeFallsOnWholeRowsAndLeavesTheGuide()
        {
            var parts = UvToolHub.ShadedParts(new Vector2(1360, 850), 1014, 40, 828);
            var label = new Rect(990, 5, 180, 20);
            Assert.IsTrue(parts.Any(part => part.Contains(label.min) && part.Contains(label.max)), "The version, across the pane's edge, is in one part");
            Assert.IsFalse(parts.Any(part => part.Overlaps(new Rect(1020, 45, 340, 780))), "The guide itself is read");
            for (int i = 0; i < parts.Length; i++)
                for (int j = i + 1; j < parts.Length; j++) Assert.IsFalse(parts[i].Overlaps(parts[j]), "Shaded twice");
        }

        [Test]
        public void TheShadeLeavesTheControlOpen()
        {
            var hole = new Rect(100, 100, 50, 20);
            var parts = GuidePointer.Around(hole, new Rect(0, 0, 400, 300));
            Assert.AreEqual(400 * 300 - 50 * 20, parts.Sum(part => part.width * part.height), .01f);
            Assert.IsFalse(parts.Any(part => part.Overlaps(hole)));
            Assert.AreEqual(0f, GuidePointer.Shade(GuidePointer.ShadeSeconds));
            Assert.AreEqual(1f, GuidePointer.Shade(0d));
        }

        [Test]
        public void TheGuideLeavesTheTabItsRoom()
        {
            Assert.AreEqual(UiTheme.GuideWidth, UvToolHub.GuideWidthFor(UiTheme.GuideWidth, 2000));
            Assert.AreEqual(UiTheme.GuideMinWidth, UvToolHub.GuideWidthFor(UiTheme.GuideMaxWidth, 500));
            Assert.AreEqual(UiTheme.GuideMaxWidth, UvToolHub.GuideWidthFor(5000, 6000));
            Assert.AreEqual(800f, UvToolHub.LeastWidth(false, true), "without the guide as it always was");
        }

        // The window at its narrowest with the guide open: the settings at their own width, a canvas that can be read, and the
        // right column of a tab that has one.
        [TestCase(true)]
        [TestCase(false)]
        public void TheNarrowestWindowWithTheGuideHasRoomForTheTab(bool rightColumn)
        {
            float window = UvToolHub.LeastWidth(true, rightColumn);
            float guide = UvToolHub.GuideWidthFor(UiTheme.GuideWidth, window, rightColumn);
            Assert.AreEqual(UiTheme.GuideMinWidth, guide, .001f);
            var widths = UvToolHub.ResolveColumnWidths(window - guide - UiTheme.SplitWidth, UiTheme.SidebarWidth, 360f, rightColumn);
            Assert.AreEqual(UiTheme.SidebarWidth, widths.x, .001f);
            Assert.GreaterOrEqual(widths.y, 200f - .001f);
            Assert.AreEqual(rightColumn ? UiTheme.RightColumnMinWidth : 0f, widths.z, .001f);
        }

        [Test]
        public void TheCardsFillTheWidth()
        {
            Assert.AreEqual(1, StartTool.CardColumns(100));
            Assert.AreEqual(2, StartTool.CardColumns(UiTheme.CardMinWidth * 2 + 1));
            Assert.AreEqual(4, StartTool.CardColumns(100000));
        }

        // ── The pages in the package ──

        static string Root => Path.Combine(UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(UvToolHub).Assembly).resolvedPath, GuideLibrary.Folder);

        static GuideBook Book(GuideLanguage language)
        {
            var book = GuideLibrary.Read(Root, language);
            Assert.IsFalse(book.Empty, "The guide is in the package: " + Root);
            return book;
        }

        [Test]
        public void TheGuideIsTheSameInBothLanguages()
        {
            var english = Book(GuideLanguage.English);
            var russian = Book(GuideLanguage.Russian);
            CollectionAssert.AreEquivalent(english.Pages.Select(page => page.Id), russian.Pages.Select(page => page.Id));
            CollectionAssert.AreEquivalent(english.Lessons.Select(page => page.Id), russian.Lessons.Select(page => page.Id));
            foreach (var lesson in english.Lessons)
            {
                var other = russian.Find(lesson.Id);
                Assert.AreEqual(lesson.Steps.Count, other.Steps.Count, lesson.Id);
                for (int i = 0; i < lesson.Steps.Count; i++)
                {
                    CollectionAssert.AreEqual(lesson.Steps[i].Target, other.Steps[i].Target, $"{lesson.Id}, step {i + 1}");
                    Assert.AreEqual(lesson.Steps[i].Done, other.Steps[i].Done, $"{lesson.Id}, step {i + 1}");
                    Assert.AreEqual(lesson.Steps[i].Tab, other.Steps[i].Tab, $"{lesson.Id}, step {i + 1}");
                    Assert.AreEqual(lesson.Steps[i].Stay, other.Steps[i].Stay, $"{lesson.Id}, step {i + 1}");
                }
            }
        }

        [Test]
        public void EveryPageAndStepIsOfATabThereIs([Values] bool russian)
        {
            var book = Book(russian ? GuideLanguage.Russian : GuideLanguage.English);
            foreach (var page in book.Pages.Concat(book.Lessons))
            {
                Assert.IsNotEmpty(page.Title, page.Id);
                Assert.IsNotEmpty(page.Summary, page.Id);
                if (page.Tab != null) Assert.IsNotNull(HubTabGroups.Info(page.Tab), $"{page.Id}: {page.Tab}");
                foreach (var step in page.Steps)
                    if (step.Tab != null) Assert.IsNotNull(HubTabGroups.Info(step.Tab), $"{page.Id}: {step.Title}");
            }
            Assert.IsNotNull(book.Find(GuideLibrary.FirstLesson), "The tour the Start tab offers");
            Assert.IsNotNull(book.Find(GuidePane.WindowPage), "What the window's own controls do");
        }

        // The Start tab's cards under Whole jobs are the pages marked job=yes: with none marked the cards are never drawn.
        [Test]
        public void TheGuideHasAPageOfWholeJobs([Values] bool russian)
        {
            var book = Book(russian ? GuideLanguage.Russian : GuideLanguage.English);
            var jobs = book.Pages.FindAll(page => page.IsJob);
            Assert.IsNotEmpty(jobs, "A page marked job=yes: the Start tab's cards under Whole jobs");
            foreach (var job in jobs)
                Assert.IsNull(job.Tab, job.Id + ": a whole job goes over several tabs");
        }

        // Every tab the window names, but Start, whose page is the window's.
        [Test]
        public void EveryTabHasItsPage([Values] bool russian)
        {
            var book = Book(russian ? GuideLanguage.Russian : GuideLanguage.English);
            var without = HubTabGroups.All.SelectMany(group => group.Tabs).Select(tab => tab.ToolId)
                .Where(id => id != HubTabGroups.StartId && book.OfTab(id) == null).ToList();
            Assert.IsEmpty(without, "Tabs with no page in Documentation~/Guide: " + string.Join(", ", without));
        }

        [Test]
        public void ALinkLeadsToAPageOfTheGuide([Values] bool russian)
        {
            var book = Book(russian ? GuideLanguage.Russian : GuideLanguage.English);
            var broken = new List<string>();
            foreach (var page in book.Pages.Concat(book.Lessons))
                foreach (var block in page.Blocks.Concat(page.Steps.SelectMany(step => step.Blocks)))
                    foreach (var link in (IEnumerable<GuideLink>)block.Links ?? Array.Empty<GuideLink>())
                        if (!link.Target.Contains("://") && book.Find(link.Target) == null) broken.Add($"{page.Id}: {link.Target}");
            Assert.IsEmpty(broken);
        }
    }
}
