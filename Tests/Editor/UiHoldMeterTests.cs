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
    }
}
