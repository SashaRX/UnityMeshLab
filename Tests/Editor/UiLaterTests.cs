using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// Work put off to the next editor update. Unity holds EditorApplication.delayCall back while its window is not in focus,
    /// so a calculation of several parts stopped until the user came back; the editor update runs all along.
    /// </summary>
    public class UiLaterTests
    {
        readonly List<string> calls = new List<string>();

        void First() => calls.Add("first");
        void Second() => calls.Add("second");

        [SetUp]
        public void SetUp()
        {
            // What other tests left waiting runs before, not in, a test's own updates.
            UiLater.Tick();
            calls.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            UiLater.Cancel(First);
            UiLater.Cancel(Second);
        }

        [UnityTest]
        public IEnumerator TheEditorUpdateRunsWhatWaits()
        {
            UiLater.Run(First);
            Assert.IsEmpty(calls, "Never inside the event that asked");
            double deadline = EditorApplication.timeSinceStartup + 5;
            while (calls.Count == 0 && EditorApplication.timeSinceStartup < deadline) yield return null;
            CollectionAssert.AreEqual(new[] { "first" }, calls);
            yield return null;
            Assert.AreEqual(1, calls.Count, "Once");
        }

        [Test]
        public void CallsRunInTheOrderAskedAndOneAskedMeanwhileWaitsForTheNextUpdate()
        {
            UiLater.Run(() => { calls.Add("asks"); UiLater.Run(Second); });
            UiLater.Run(First);
            UiLater.Tick();
            CollectionAssert.AreEqual(new[] { "asks", "first" }, calls);
            UiLater.Tick();
            CollectionAssert.AreEqual(new[] { "asks", "first", "second" }, calls);
        }

        [Test]
        public void ACancelledCallDoesNotRunAlsoInTheUpdateThatCancelsIt()
        {
            UiLater.Run(() => UiLater.Cancel(First));
            UiLater.Run(First);
            UiLater.Run(Second);
            UiLater.Tick();
            CollectionAssert.AreEqual(new[] { "second" }, calls);
        }

        [Test]
        public void RunOnceKeepsOneAsk()
        {
            UiLater.RunOnce(First);
            UiLater.RunOnce(First);
            Assert.AreEqual(1, UiLater.Waiting().Count(call => call == First));
            UiLater.Tick();
            Assert.AreEqual(1, calls.Count);
        }

        [Test]
        public void ACallThatThrowsIsLoggedAndTheRestRun()
        {
            UiLater.Run(() => throw new InvalidOperationException("broken action"));
            UiLater.Run(First);
            LogAssert.Expect(LogType.Error, new Regex("broken action"));
            UiLater.Tick();
            CollectionAssert.AreEqual(new[] { "first" }, calls);
        }

        // What may wait for the focus: warm-ups, a read ahead, a check that only logs, an old window's migration, which
        // moves the focus itself.
        static readonly string[] MayWaitForFocus =
        {
            "Editor/Burst/ProbeBurstRays.cs",
            "Editor/Burst/ReverseUvBurstRaster.cs",
            "Editor/Burst/TriangleBvhBurstQueries.cs",
            "Editor/Burst/VisibilityBurstRays.cs",
            "Editor/Probes/ProbeDraft.cs",
            "Editor/Textures/TextureChannelPackerWindow.cs",
            "Editor/Uv2AssetPostprocessor.cs",
        };

        [Test]
        public void NothingAUserWaitsForGoesThroughDelayCall()
        {
            string root = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(UvToolHub).Assembly).resolvedPath;
            var found = Directory.GetFiles(Path.Combine(root, "Editor"), "*.cs", SearchOption.AllDirectories)
                .Where(file => Regex.IsMatch(File.ReadAllText(file), @"EditorApplication\s*\.\s*delayCall\s*[+\-]?="))
                .Select(file => file.Substring(root.Length + 1).Replace('\\', '/'))
                .Except(MayWaitForFocus);
            CollectionAssert.IsEmpty(found, "delayCall does not run while Unity is not in focus: use UiLater.Run");
        }
    }
}
