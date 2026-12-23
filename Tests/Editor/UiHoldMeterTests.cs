using System.Diagnostics;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.UnityMeshLab.Tests
{
    public class UiHoldMeterTests
    {
        static void Hold(double seconds)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < seconds) System.Threading.Thread.SpinWait(1000);
        }

        [TearDown]
        public void TearDown() => LogAssert.ignoreFailingMessages = false;

        // A span over the limit is named in the log with the button pressed before it.
        [Test]
        public void ASpanOverTheLimitIsLoggedAfterItsButton()
        {
            LogAssert.ignoreFailingMessages = true;
            UiHoldMeter.Pressed("Apply Names & Hierarchy");
            using (UiHoldMeter.Measure("Mesh Lab window", "reStruct", EventType.Used))
                Hold(UiHoldMeter.ReportSeconds + 0.05);
            StringAssert.Contains("Mesh Lab window, reStruct (Used) after 'Apply Names & Hierarchy' held the editor", UiHoldMeter.LastReport);
        }

        // A short span says nothing, and a span inside a span is measured as part of the outer one.
        [Test]
        public void AShortSpanAndAnInnerSpanSayNothing()
        {
            LogAssert.ignoreFailingMessages = true;
            using (UiHoldMeter.Measure("first")) { }
            string before = UiHoldMeter.LastReport;
            using (UiHoldMeter.Measure("outer"))
            using (UiHoldMeter.Measure("inner"))
                Hold(UiHoldMeter.ReportSeconds + 0.05);
            Assert.AreNotEqual(before, UiHoldMeter.LastReport);
            StringAssert.StartsWith("[Hold] outer", UiHoldMeter.LastReport);
        }

        // The time a dialog waits for the user is left out of the span it falls in: answering is no hold.
        [Test]
        public void ADialogsWaitIsNotAHold()
        {
            LogAssert.ignoreFailingMessages = true;
            using (UiHoldMeter.Measure("before")) Hold(UiHoldMeter.ReportSeconds + 0.05);
            string before = UiHoldMeter.LastReport;
            using (UiHoldMeter.Measure("asking"))
                UiHoldMeter.WhileUserAnswers(() => { Hold(UiHoldMeter.ReportSeconds + 0.05); return true; });
            Assert.AreEqual(before, UiHoldMeter.LastReport);
        }

        // A call of Unity's that nobody can split is no hold of the span it falls in; what the span does besides it is.
        [Test]
        public void UnitysOwnCallIsNotAHoldOfTheSpan()
        {
            LogAssert.ignoreFailingMessages = true;
            using (UiHoldMeter.Measure("before")) Hold(UiHoldMeter.ReportSeconds + 0.05);
            string before = UiHoldMeter.LastReport;
            using (UiHoldMeter.Measure("opening"))
                UiHoldMeter.UnityCall("a window of Unity's", () => Hold(UiHoldMeter.ReportSeconds + 0.05));
            Assert.AreEqual(before, UiHoldMeter.LastReport);
            using (UiHoldMeter.Measure("own work"))
            {
                UiHoldMeter.UnityCall("a window of Unity's", () => Hold(0.05));
                Hold(UiHoldMeter.ReportSeconds + 0.05);
            }
            StringAssert.StartsWith("[Hold] own work", UiHoldMeter.LastReport);
        }

        // Such a call from inside a dialog is the dialog's time already: counted twice, it would hide as much of the span's own.
        [Test]
        public void ACallOfUnitysInsideADialogIsCountedOnce()
        {
            using (UiHoldMeter.Measure("beside a dialog"))
            {
                UiHoldMeter.WhileUserAnswers(() => { UiHoldMeter.UnityCall("a window of Unity's", () => Hold(UiHoldMeter.ReportSeconds + 0.05)); return true; });
                Hold(UiHoldMeter.ReportSeconds + 0.05);
            }
            StringAssert.StartsWith("[Hold] beside a dialog", UiHoldMeter.LastReport);
        }

        // A dialog still open counts as the user's time already (a job's watch thread reads it while the dialog waits).
        [Test]
        public void AnsweringNowCountsTheDialogStillOpen()
        {
            long before = UiHoldMeter.AnsweringNow();
            long inside = 0;
            UiHoldMeter.WhileUserAnswers(() => { Hold(0.05); inside = UiHoldMeter.AnsweringNow(); return true; });
            long after = UiHoldMeter.AnsweringNow();
            Assert.Greater(inside - before, (long)(0.04 * Stopwatch.Frequency));
            Assert.GreaterOrEqual(after, inside);
            Hold(0.02);
            Assert.AreEqual(after, UiHoldMeter.AnsweringNow(), "Nothing counts once the dialog is closed");
        }

        // A hold names its longest parts, the longest first; a short part and a part outside a span are not named.
        [Test]
        public void AHoldNamesItsLongestParts()
        {
            LogAssert.ignoreFailingMessages = true;
            using (UiHoldMeter.Part("outside")) Hold(0.02);
            using (UiHoldMeter.Measure("window"))
            {
                using (UiHoldMeter.Part("canvas entries"))
                using (UiHoldMeter.Part("mesh copies")) Hold(UiHoldMeter.ReportSeconds);
                using (UiHoldMeter.Part("sidebar")) Hold(0.03);
                using (UiHoldMeter.Part("toolbar")) { }
            }
            StringAssert.StartsWith("[Hold] window", UiHoldMeter.LastReport);
            StringAssert.Contains("held the editor", UiHoldMeter.LastReport);
            StringAssert.Contains("most of it in: canvas entries", UiHoldMeter.LastReport);
            StringAssert.Contains("mesh copies", UiHoldMeter.LastReport);
            Assert.Less(UiHoldMeter.LastReport.IndexOf("canvas entries", System.StringComparison.Ordinal),
                UiHoldMeter.LastReport.IndexOf("sidebar", System.StringComparison.Ordinal));
            StringAssert.DoesNotContain("toolbar", UiHoldMeter.LastReport);
            StringAssert.DoesNotContain("outside", UiHoldMeter.LastReport);
        }
    }
}
