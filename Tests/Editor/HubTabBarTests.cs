using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // The hub's row of tabs in a window too narrow for all of them (HubTabBar): every tab stays in reach.
    public sealed class HubTabBarTests
    {
        // Thirteen tabs of 90 px in a row of 646 px: the hub's 800 px window less the controls at its right.
        const float Tab = 90f, Content = 13 * Tab, Row = 646f;

        [Test]
        public void ARowWithRoomForEveryTabDoesNotScroll()
        {
            Assert.IsFalse(HubTabBar.Overflows(Content, Content));
            Assert.IsFalse(HubTabBar.Overflows(Content, 1900f));
            Assert.IsTrue(HubTabBar.Overflows(Content, Row));
            Assert.AreEqual(0f, HubTabBar.Reveal(300f, 5 * Tab, Tab, Content, 1900f), "Wide again: back to the start");
        }

        [Test]
        public void TheActiveTabIsBroughtIntoViewWhole()
        {
            float view = Row - HubTabBar.MenuWidth;
            Assert.AreEqual(0f, HubTabBar.Reveal(0f, 2 * Tab, Tab, Content, view), "In view: the row stays");
            // The last tab ends at the row's end.
            Assert.AreEqual(Content - view, HubTabBar.Reveal(0f, 12 * Tab, Tab, Content, view));
            // A tab cut by the right edge moves in by what was cut.
            float cut = HubTabBar.Reveal(0f, 7 * Tab, Tab, Content, view);
            Assert.AreEqual(8 * Tab - view, cut);
            // A tab to the left of the view starts the view.
            Assert.AreEqual(Tab, HubTabBar.Reveal(500f, Tab, Tab, Content, view));
            for (int i = 0; i < 13; i++)
            {
                float scroll = HubTabBar.Reveal(cut, i * Tab, Tab, Content, view);
                Assert.That(i * Tab, Is.GreaterThanOrEqualTo(scroll - 1e-3f), "tab " + i);
                Assert.That((i + 1) * Tab, Is.LessThanOrEqualTo(scroll + view + 1e-3f), "tab " + i);
            }
        }

        [Test]
        public void ATabWiderThanTheViewShowsItsStart()
        {
            Assert.AreEqual(3 * Tab, HubTabBar.Reveal(0f, 3 * Tab, Tab, Content, 50f));
        }

        [Test]
        public void TheWheelMovesTheRowOnEitherAxisAndStopsAtItsEnds()
        {
            float view = Row - HubTabBar.MenuWidth;
            Assert.AreEqual(HubTabBar.WheelStep, HubTabBar.Wheel(0f, new Vector2(0f, 3f), Content, view), 1e-3f, "A notch down: a step right");
            Assert.AreEqual(HubTabBar.WheelStep, HubTabBar.Wheel(0f, new Vector2(3f, 0f), Content, view), 1e-3f, "A sideways wheel too");
            Assert.AreEqual(0f, HubTabBar.Wheel(10f, new Vector2(0f, -3f), Content, view), "Not past the start");
            Assert.AreEqual(Content - view, HubTabBar.Wheel(Content, new Vector2(0f, 3f), Content, view), "Not past the end");
        }

        [Test]
        public void ATabsProgressLiesAlongItsLowerEdge()
        {
            var tab = new Rect(100f, 0f, 80f, 22f);

            var track = HubTabBar.ProgressTrack(tab);
            Assert.AreEqual(tab.yMax, track.yMax, 1e-4f, "On the tab's lower edge");
            Assert.AreEqual(HubTabBar.ProgressHeight, track.height, 1e-4f);
            Assert.Greater(track.xMin, tab.xMin, "Inside the button's sides");
            Assert.Less(track.xMax, tab.xMax);

            Assert.AreEqual(0f, HubTabBar.ProgressFill(track, 0f).width, 1e-4f);
            Assert.AreEqual(track.width * .25f, HubTabBar.ProgressFill(track, .25f).width, 1e-3f);
            Assert.AreEqual(track.width, HubTabBar.ProgressFill(track, 3f).width, 1e-3f, "Never past the tab");
            Assert.AreEqual(track, HubTabBar.ProgressFill(track, -1f), "Not known: the whole bar, in its own colour");
        }

        [Test]
        public void TheTintOfATabAtWorkPulses()
        {
            Assert.AreEqual(0f, HubTabBar.Pulse(0d), 1e-4f, "Dim at the start");
            Assert.AreEqual(1f, HubTabBar.Pulse(HubTabBar.PulseSeconds / 2d), 1e-4f, "Bright half way");
            Assert.AreEqual(0f, HubTabBar.Pulse(HubTabBar.PulseSeconds), 1e-3f, "And dim again");
            Assert.AreEqual(HubTabBar.Pulse(.3d), HubTabBar.Pulse(.3d + 7d * HubTabBar.PulseSeconds), 1e-3f, "The same every time round");
            for (int i = 0; i <= 40; i++)
                Assert.That(HubTabBar.Pulse(i * .137d), Is.InRange(0f, 1f));
            Assert.Less(UiTheme.TabProgressWash(0f).a, UiTheme.TabProgressWash(1f).a, "Bright is more of the tint");
            Assert.Greater(UiTheme.TabProgressWash(0f).a, 0f, "Its dimmest still shows how far the work is");
            Assert.Less(UiTheme.TabProgressWash(1f).a, .6f, "Its brightest still lets the name be read");
        }

        [Test]
        public void AGlintRunsAlongTheBarOfATabAtWork()
        {
            var track = HubTabBar.ProgressTrack(new Rect(100f, 0f, 80f, 22f));

            Assert.AreEqual(0f, HubTabBar.ProgressGlint(track, 0d).width, 1e-4f, "It enters from the left end");
            float before = track.xMin - 1f;
            for (int i = 1; i < 20; i++)
            {
                var glint = HubTabBar.ProgressGlint(track, HubTabBar.GlintSeconds * i / 20d);
                Assert.That(glint.xMin, Is.GreaterThanOrEqualTo(track.xMin - 1e-3f), "step " + i);
                Assert.That(glint.xMax, Is.LessThanOrEqualTo(track.xMax + 1e-3f), "step " + i);
                Assert.That(glint.width, Is.LessThanOrEqualTo(track.width * HubTabBar.GlintPart + 1e-3f));
                Assert.Greater(glint.xMax, before, "It moves to the right, step " + i);
                before = glint.xMax - 1e-3f;
                Assert.AreEqual(track.y, glint.y, 1e-4f);
                Assert.AreEqual(track.height, glint.height, 1e-4f);
            }
        }

        [Test]
        public void TheRowIsRepaintedForATabAtWorkAFewTimesASecond()
        {
            Assert.IsFalse(HubTabBar.AnimationDue(10d, 10d));
            Assert.IsFalse(HubTabBar.AnimationDue(10d + HubTabBar.AnimationInterval / 2d, 10d));
            Assert.IsTrue(HubTabBar.AnimationDue(10d + HubTabBar.AnimationInterval * 1.5d, 10d));
            Assert.IsTrue(HubTabBar.AnimationDue(1d, 10d), "The clock started again, as after a script reload");
            Assert.That(HubTabBar.AnimationInterval, Is.InRange(.03d, .25d));
        }

        [Test]
        public void TheDonePartOfATabAtWorkIsTinted()
        {
            var tab = new Rect(100f, 0f, 80f, 22f);
            var track = HubTabBar.ProgressTrack(tab);

            var wash = HubTabBar.ProgressWash(tab, .25f);
            Assert.AreEqual(HubTabBar.ProgressFill(track, .25f).width, wash.width, 1e-3f, "As far as the bar under it");
            Assert.AreEqual(track.xMin, wash.xMin, 1e-4f);
            Assert.AreEqual(tab.yMin, wash.yMin, 1e-4f);
            Assert.AreEqual(track.yMin, wash.yMax, 1e-4f, "Down to the bar, not over it");
            Assert.AreEqual(track.width, HubTabBar.ProgressWash(tab, -1f).width, 1e-3f, "Not known: the whole button");
            Assert.AreEqual(0f, HubTabBar.ProgressWash(tab, 0f).width, 1e-4f);
        }

        [Test]
        public void ATabAtWorkSaysSoInItsTooltip()
        {
            StringAssert.Contains("42 %", HubTabBar.ProgressTooltip("Visibility", .42f));
            StringAssert.Contains("working", HubTabBar.ProgressTooltip("Visibility", -1f));
            StringAssert.StartsWith("Visibility", HubTabBar.ProgressTooltip("Visibility", .42f));
        }
    }
}
