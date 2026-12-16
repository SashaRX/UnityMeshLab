using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEditor;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>The base of a tab: what a tab gets without writing it.</summary>
    public class MeshLabTabTests
    {
        const int TimeoutMs = 10000;

        [Serializable]
        sealed class TabState
        {
            public bool showTuning;
            public float spacing = 3f;
        }

        // A tab that overrides only its identity and what the tests look at.
        sealed class Tab : MeshLabTab
        {
            public readonly List<string> Calls = new List<string>();
            public override string ToolName => "Base test";
            public override string ToolId => "base_test";
            public override int ToolOrder => 0;

            protected override void OnActivated() => Calls.Add(Context != null && IsActive ? "activated" : "activated without a context");
            protected override void OnDeactivating() => Calls.Add("deactivating");
            protected override void OnClosing() => Calls.Add("closing");

            // A run the tab advances itself, as some tabs do beside their job.
            public bool Going, GoingProgressKnown;
            protected override bool OwnWork => Going;
            protected override float OwnWorkProgress => GoingProgressKnown ? .25f : base.OwnWorkProgress;

            public bool Active => IsActive;
            public bool HasContext => Context != null;
            public void AskRepaint() => Repaint();
            public bool Start(UiJob job) => Run(job);
            public void Stop() => CancelJob();
            public string Blocked => JobBlockedBy;
            public TabState Load() => LoadPreferences<TabState>();
            public void Save(TabState state) => SavePreferences(state);
        }

        sealed class OldTab : MeshLabTab
        {
            public override string ToolName => "Old tab";
            public override string ToolId => "old_tab";
            public override int ToolOrder => 0;
            protected override string PreferencesSection => "OldTabWindow";
            public void Save(TabState state) => SavePreferences(state);
        }

        static readonly string[] Sections = { "base_test", "OldTabWindow" };

        [SetUp]
        public void SetUp()
        {
            Assume.That(UiJob.BusyReason, Is.Null, "No other operation holds the progress strip");
            Forget();
        }

        [TearDown]
        public void TearDown()
        {
            if (UiJob.Current != null)
            {
                var running = UiJob.Current;
                running.Cancel();
                Pump(running);
            }
            Forget();
        }

        static void Forget()
        {
            foreach (string section in Sections) EditorPrefs.DeleteKey(MeshLabWindowPreferences.Key(section));
        }

        static void Pump(UiJob running)
        {
            var clock = Stopwatch.StartNew();
            while (running.IsRunning && clock.ElapsedMilliseconds < TimeoutMs)
            {
                running.Advance();
                if (running.IsRunning) Thread.Sleep(1);
            }
            Assert.IsFalse(running.IsRunning, "The job ended");
        }

        [Test]
        public void ATabNeedsOnlyItsIdentity()
        {
            IUvTool tool = new Tab();
            Assert.AreEqual("base_test", tool.ToolId);
            Assert.DoesNotThrow(() =>
            {
                tool.OnRefresh();
                tool.OnDrawToolbarExtra();
                tool.OnDrawStatusBar();
                tool.OnDrawCanvasOverlay(null, 0f, 0f, 1f);
                tool.OnSceneGUI(null);
            });
            Assert.IsNotNull(tool.GetFillModes());
            Assert.IsFalse(tool.GetFillModes().Any());
            Assert.DoesNotThrow(() => ((Tab)tool).AskRepaint(), "Repaint before the hub set RequestRepaint");
        }

        [Test]
        public void ActivationSetsTheContextAndLeavingIsToldOnce()
        {
            var tab = new Tab();
            Assert.IsFalse(tab.Active);
            tab.OnDeactivate();
            CollectionAssert.IsEmpty(tab.Calls, "A tab never activated has nothing to give back");

            tab.OnActivate(new UvToolContext(), null);
            Assert.IsTrue(tab.Active);
            Assert.IsTrue(tab.HasContext);
            tab.OnDeactivate();
            tab.OnDeactivate();
            Assert.IsFalse(tab.Active);
            CollectionAssert.AreEqual(new[] { "activated", "deactivating" }, tab.Calls);
        }

        // A hold in the log names the action that held: the method, or for a lambda the method it stands in.
        [Test]
        public void AnActionIsNamedByItsMethod()
        {
            int captured = 3;
            Assert.AreEqual("MeshLabTabTests.Named", MeshLabTab.ActionName((EditorApplication.CallbackFunction)Named));
            Assert.AreEqual("MeshLabTabTests.AnActionIsNamedByItsMethod", MeshLabTab.ActionName((EditorApplication.CallbackFunction)(() => captured++)));
            Assert.AreEqual("MeshLabTabTests.AnActionIsNamedByItsMethod", MeshLabTab.ActionName((EditorApplication.CallbackFunction)(() => { })));
            Assert.AreEqual("?", MeshLabTab.ActionName(null));
        }

        static void Named() { }

        [Test]
        public void RepaintGoesToTheHub()
        {
            int repaints = 0;
            var tab = new Tab { RequestRepaint = () => repaints++ };
            tab.AskRepaint();
            Assert.AreEqual(1, repaints);
        }

        [Test]
        public void PreferencesAreKeptUnderTheTabsSection()
        {
            var tab = new Tab();
            var fresh = tab.Load();
            Assert.IsFalse(fresh.showTuning);
            Assert.AreEqual(3f, fresh.spacing, "Nothing kept: the defaults");

            tab.Save(new TabState { showTuning = true, spacing = 1.5f });
            Assert.IsTrue(EditorPrefs.HasKey(MeshLabWindowPreferences.Key("base_test")), "By default the section is the tool id");
            var kept = new Tab().Load();
            Assert.IsTrue(kept.showTuning);
            Assert.AreEqual(1.5f, kept.spacing);

            new OldTab().Save(new TabState());
            Assert.IsTrue(EditorPrefs.HasKey(MeshLabWindowPreferences.Key("OldTabWindow")), "A moved tab keeps the section it had");
            Assert.IsFalse(EditorPrefs.HasKey(MeshLabWindowPreferences.Key("old_tab")));
        }

        [Test]
        public void ARunningJobMakesTheTabBusyAndIdleWorkWaits()
        {
            int repaints = 0;
            var order = new List<string>();
            var tab = new Tab { RequestRepaint = () => repaints++ };
            IUvToolBusy busy = tab;
            Assert.IsFalse(busy.Busy);
            busy.WhenIdle(() => order.Add("at once"));
            CollectionAssert.AreEqual(new[] { "at once" }, order, "Idle: the action runs at once");
            Assert.IsNull(tab.Blocked);

            using (var release = new ManualResetEventSlim())
            {
                var job = new UiJob("Tab job")
                    .OnWorker("Work", worker => release.Wait(worker.Token))
                    .Then((outcome, error) => order.Add("then " + outcome));
                Assert.IsTrue(tab.Start(job));
                Assert.IsTrue(busy.Busy, "The hub keeps the context still while the job runs");
                Assert.That(repaints, Is.GreaterThan(0), "Starting redraws the tab");
                StringAssert.Contains("Tab job", tab.Blocked);
                Assert.IsFalse(tab.Start(new UiJob("Second").AtOnce("Write", () => { })), "One job per tab");

                busy.WhenIdle(() => order.Add("idle"));
                CollectionAssert.AreEqual(new[] { "at once" }, order, "Busy: the action waits");

                int before = repaints;
                release.Set();
                Pump(job);
                Assert.IsFalse(busy.Busy);
                CollectionAssert.AreEqual(new[] { "at once", "then Done", "idle" }, order, "The tab's own Then first, then who waited");
                Assert.That(repaints, Is.GreaterThan(before), "Ending redraws the tab");
            }
        }

        [Test]
        public void AJobStartedFromThenKeepsTheTabBusy()
        {
            var order = new List<string>();
            var tab = new Tab();
            IUvToolBusy busy = tab;
            using (var release = new ManualResetEventSlim())
            {
                var second = new UiJob("Second")
                    .OnWorker("Work", worker => release.Wait(worker.Token))
                    .Then((outcome, error) => order.Add("second " + outcome));
                var first = new UiJob("First")
                    .AtOnce("Write", () => { })
                    .Then((outcome, error) =>
                    {
                        order.Add("first " + outcome);
                        Assert.IsTrue(tab.Start(second), "The tab can start its next job from Then");
                    });
                Assert.IsTrue(tab.Start(first));
                busy.WhenIdle(() => order.Add("idle"));
                Pump(first);

                Assert.IsTrue(second.IsRunning);
                Assert.IsTrue(busy.Busy, "The first job's end does not clear the job that replaced it");
                CollectionAssert.AreEqual(new[] { "first Done" }, order, "Who waits for idle waits for the second job too");

                tab.Stop();
                Pump(second);
                Assert.IsFalse(busy.Busy);
                CollectionAssert.AreEqual(new[] { "first Done", "second Cancelled", "idle" }, order, "CancelJob reached the second job");
            }
        }

        [Test]
        public void AJobGoesOnWhenItsTabIsLeftAndStopsWithTheWindow()
        {
            UiJobOutcome? outcome = null;
            var tab = new Tab();
            IUvToolBackground shown = tab;
            tab.OnActivate(new UvToolContext(), null);
            Assert.IsFalse(shown.Working);
            using (var reported = new ManualResetEventSlim())
            {
                var job = new UiJob("Work behind another tab")
                    .OnWorker("Work", worker =>
                    {
                        worker.Report(.5f);
                        reported.Set();
                        worker.Token.WaitHandle.WaitOne();
                    })
                    .Then((result, error) => outcome = result);
                Assert.IsTrue(tab.Start(job));
                Assert.IsTrue(reported.Wait(TimeoutMs), "The worker started");

                tab.OnDeactivate();
                job.Advance();

                Assert.IsTrue(job.IsRunning, "Leaving the tab stopped its job");
                Assert.IsTrue(shown.Working, "The tab's button shows the job that goes on behind another tab");
                Assert.AreEqual(.5f, shown.WorkProgress, 1e-4f, "with the job's progress");
                Assert.IsNull(outcome);

                shown.OnWindowClosing();
                Pump(job);
            }

            Assert.AreEqual(UiJobOutcome.Cancelled, outcome, "The window's end is the job's");
            Assert.IsFalse(shown.Working);
            CollectionAssert.AreEqual(new[] { "activated", "deactivating", "closing" }, tab.Calls);
        }

        [Test]
        public void ATabsOwnRunShowsOnItsButtonLikeAJob()
        {
            var tab = new Tab();
            IUvToolBackground shown = tab;

            tab.Going = true;
            Assert.IsTrue(shown.Working);
            Assert.Less(shown.WorkProgress, 0f, "Not known until the tab says");
            tab.GoingProgressKnown = true;
            Assert.AreEqual(.25f, shown.WorkProgress, 1e-4f);

            tab.Going = false;
            Assert.IsFalse(shown.Working);
        }

        [Test]
        public void CancelJobCancelsTheTabsJob()
        {
            UiJobOutcome? outcome = null;
            var tab = new Tab();
            var job = new UiJob("Cancelled tab job")
                .OnWorker("Work", worker => worker.Token.WaitHandle.WaitOne())
                .Then((result, error) => outcome = result);
            Assert.IsTrue(tab.Start(job));
            tab.Stop();
            Pump(job);
            Assert.AreEqual(UiJobOutcome.Cancelled, outcome);
            Assert.IsFalse(((IUvToolBusy)tab).Busy);
            Assert.DoesNotThrow(tab.Stop, "Nothing to cancel");
        }
    }
}
