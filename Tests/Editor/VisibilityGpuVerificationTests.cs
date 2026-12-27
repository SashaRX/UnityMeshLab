using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
{
    // These tests supply VisibilitySeen through Run's render callback. They exercise the real triangle BVH;
    // a deterministic missed GPU pixel does not depend on the graphics API's pixel centres or MSAA.
    public sealed class VisibilityGpuVerificationTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public void GpuMissSeesThroughOpeningBeyond256NearestEyes(bool farEyeFirst)
        {
            var scene = VisibilityGpuFixture.Scene();
            var settings = VisibilityGpuFixture.Settings();
            var ground = scene.ground;
            float nearest = float.MaxValue;
            foreach (var place in ground)
                nearest = Mathf.Min(nearest, Mathf.Sqrt(scene.targets[0].bounds.SqrDistance(place + Vector3.up * settings.eyeHeight)));
            Assert.Greater(2f, 3f * VisibilityGpuFixture.Seen(scene, settings).pixelAngle * nearest,
                "The target itself must be wider than the narrow-object shortcut; only its opening is subpixel.");
            var nearOnly = new Vector3[VisibilityGpuFixture.NearEyes];
            Array.Copy(ground, nearOnly, nearOnly.Length);
            scene.ground = nearOnly;
            var blocked = VisibilityGpuFixture.Run(scene, settings, out var blockedProgress);
            Assert.AreEqual(0, blocked.seen, "Every near eye must be occluded in the control.");
            Assert.AreEqual(8192L, blockedProgress.rays);

            scene.ground = new[] { ground[ground.Length - 1] };
            var distant = VisibilityGpuFixture.Run(scene, settings, out var distantProgress);
            Assert.AreEqual(1, distant.seen, "The 4 mm slit must expose exactly one sampled point from the far eye.");
            Assert.AreEqual(32L, distantProgress.rays);
            scene.ground = ground;
            if (farEyeFirst) Array.Reverse(scene.ground);

            var full = VisibilityGpuFixture.Run(scene, settings, out var fullProgress);
            var gpu = VisibilityGpuFixture.RunMiss(scene, settings, out var gpuProgress);

            Assert.AreEqual(VisibilityState.MostlyHidden, full.state);
            Assert.AreEqual(1, full.seen);
            Assert.Greater(full.nearestSeen, 30f);
            VisibilityGpuFixture.Same(full, gpu, fullProgress, gpuProgress);
            Assert.AreEqual(8224L, fullProgress.rays);
            Assert.AreEqual(8224L, gpuProgress.rays, "Continue after the first 256 eyes without recasting their 8192 rays.");
            Assert.AreEqual(0, gpuProgress.byRender, "A rescued target cannot count as confirmed hidden after the GPU miss.");
        }

        [Test]
        public void ClosedOpeningRemainsHiddenAfterCheckingEveryEye()
        {
            var scene = VisibilityGpuFixture.Scene(sealedOpening: true);
            var settings = VisibilityGpuFixture.Settings();
            var full = VisibilityGpuFixture.Run(scene, settings, out var fullProgress);
            var gpu = VisibilityGpuFixture.RunMiss(scene, settings, out var gpuProgress);

            Assert.AreEqual(VisibilityState.Hidden, full.state);
            VisibilityGpuFixture.Same(full, gpu, fullProgress, gpuProgress);
            Assert.AreEqual(8224L, gpuProgress.rays);
            Assert.AreEqual(1, gpuProgress.byRender);
        }

        [Test]
        public void FarEyeOutsideViewDistanceCannotRescueGpuMiss()
        {
            var scene = VisibilityGpuFixture.Scene();
            var settings = VisibilityGpuFixture.Settings();
            settings.maxDistance = 25f;
            var full = VisibilityGpuFixture.Run(scene, settings, out var fullProgress);
            var gpu = VisibilityGpuFixture.RunMiss(scene, settings, out var gpuProgress);

            Assert.AreEqual(VisibilityState.Hidden, full.state);
            VisibilityGpuFixture.Same(full, gpu, fullProgress, gpuProgress);
            Assert.AreEqual(8192L, gpuProgress.rays);
        }

        [Test]
        public void VisibleNearestEyeStopsAfterOneRayPerSample()
        {
            var scene = VisibilityGpuFixture.Scene();
            var ground = new List<Vector3>(scene.ground) { new Vector3(0, 0, 9) };
            scene.ground = ground.ToArray();
            var settings = VisibilityGpuFixture.Settings();
            var full = VisibilityGpuFixture.Run(scene, settings, out var fullProgress);
            var gpu = VisibilityGpuFixture.RunMiss(scene, settings, out var gpuProgress);

            Assert.AreEqual(VisibilityState.Visible, full.state);
            Assert.AreEqual(32, full.seen);
            VisibilityGpuFixture.Same(full, gpu, fullProgress, gpuProgress);
            Assert.AreEqual(32L, gpuProgress.rays, "The complete check must retain the early exit on a visible sample.");
        }

        [Test]
        public void NullGpuResultUsesTheFullRayPath()
        {
            var scene = VisibilityGpuFixture.Scene();
            var settings = VisibilityGpuFixture.Settings();
            var full = VisibilityGpuFixture.Run(scene, settings, out var fullProgress);
            int calls = 0;
            var fallback = VisibilityGpuFixture.Run(scene, settings, out var fallbackProgress, (eyes, cancel) =>
            {
                calls++;
                Assert.AreEqual(257, eyes.Length);
                return null;
            });

            Assert.AreEqual(1, calls);
            VisibilityGpuFixture.Same(full, fallback, fullProgress, fallbackProgress);
            Assert.AreEqual(8224L, fallbackProgress.rays);
        }

        [Test]
        public void UnsuccessfulGpuPositiveEyeContinuesWithoutRecastingIt()
        {
            var scene = VisibilityGpuFixture.Scene();
            var settings = VisibilityGpuFixture.Settings();
            var full = VisibilityGpuFixture.Run(scene, settings, out var fullProgress);
            // A raster pixel can show a sliver outside our surface samples. The recorded near eye reaches no sample.
            var gpu = VisibilityGpuFixture.Run(scene, settings, out var gpuProgress,
                (eyes, cancel) => VisibilityGpuFixture.Seen(scene, settings, new[] { 0 }));

            VisibilityGpuFixture.Same(full, gpu, fullProgress, gpuProgress);
            Assert.AreEqual(8224L, gpuProgress.rays, "The recorded eye must not be tested a second time in the fallback.");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void GpuPositiveSliverKeepsExistingBackFaceRule(bool backFaces)
        {
            // The centred slit exposes real surface, but none of the 32 deterministic sample points.
            var scene = VisibilityGpuFixture.Scene(centreSlit: true);
            var settings = VisibilityGpuFixture.Settings();
            settings.backFaces = backFaces;
            var full = VisibilityGpuFixture.Run(scene, settings, out var fullProgress);
            var gpu = VisibilityGpuFixture.Run(scene, settings, out var gpuProgress,
                (eyes, cancel) => VisibilityGpuFixture.Seen(scene, settings, new[] { 256 }));

            Assert.AreEqual(VisibilityState.Hidden, full.state);
            Assert.AreEqual(0, gpu.seen);
            Assert.AreEqual(backFaces ? VisibilityState.MostlyHidden : VisibilityState.Hidden, gpu.state);
            Assert.AreEqual(8224L, fullProgress.rays);
            // Without back faces the view's pixel is checked on the panel's faces too: 2 faces x 4 points to the eye that
            // showed it, none of them through the 4 mm slit.
            Assert.AreEqual(backFaces ? 8224L : 8232L, gpuProgress.rays);
        }

        [Test]
        public void GpuPositiveSliverBeyondViewDistanceCannotRescueHiddenTarget()
        {
            var scene = VisibilityGpuFixture.Scene(centreSlit: true);
            var settings = VisibilityGpuFixture.Settings();
            settings.maxDistance = 25f;
            settings.backFaces = true;
            var full = VisibilityGpuFixture.Run(scene, settings, out var fullProgress);
            var gpu = VisibilityGpuFixture.Run(scene, settings, out var gpuProgress,
                (eyes, cancel) => VisibilityGpuFixture.Seen(scene, settings, new[] { 256 }));

            Assert.AreEqual(VisibilityState.Hidden, full.state);
            VisibilityGpuFixture.Same(full, gpu, fullProgress, gpuProgress);
            Assert.AreEqual(8192L, gpuProgress.rays);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void GpuMissRespectsBackFacesDuringCompleteVerification(bool backFaces)
        {
            var scene = VisibilityGpuFixture.Scene(reverseTarget: true);
            var settings = VisibilityGpuFixture.Settings();
            settings.backFaces = backFaces;
            var full = VisibilityGpuFixture.Run(scene, settings, out var fullProgress);
            var gpu = VisibilityGpuFixture.RunMiss(scene, settings, out var gpuProgress);

            Assert.AreEqual(backFaces ? VisibilityState.MostlyHidden : VisibilityState.Hidden, full.state);
            Assert.AreEqual(backFaces ? 1 : 0, full.seen);
            VisibilityGpuFixture.Same(full, gpu, fullProgress, gpuProgress);
            Assert.AreEqual(backFaces ? 8224L : 0L, gpuProgress.rays);
        }

        [Test]
        public void TrustedViewsStopAtTheNearestEyesAfterGpuMiss()
        {
            var scene = VisibilityGpuFixture.Scene();
            var settings = VisibilityGpuFixture.Settings();
            settings.trustViews = true;
            var gpu = VisibilityGpuFixture.RunMiss(scene, settings, out var progress);

            Assert.AreEqual(VisibilityState.Hidden, gpu.state, "Only the far eye sees it through the slit: trusting the views misses it.");
            Assert.AreEqual(8192L, progress.rays, "256 nearest eyes x 32 points, the far eye untried.");
            Assert.AreEqual(1, progress.byRender);
            Assert.AreEqual(1, progress.trustedHidden);
        }

        [Test]
        public void TrustedViewsStillTryEveryEyeForSeeThroughAndNarrowTargets()
        {
            foreach (var scene in new[] { VisibilityGpuFixture.Scene(seeThrough: true), VisibilityGpuFixture.Scene(targetHalfSize: .05f) })
            {
                var settings = VisibilityGpuFixture.Settings();
                settings.trustViews = true;
                var gpu = VisibilityGpuFixture.RunMiss(scene, settings, out var progress);
                Assert.AreEqual(1, gpu.seen, "Glass and narrow objects are not trusted to the views.");
                Assert.AreEqual(8224L, progress.rays);
                Assert.AreEqual(0, progress.trustedHidden);
            }
        }

        [Test]
        public void TrustedViewsLeaveARunWithoutViewsAsItWas()
        {
            var scene = VisibilityGpuFixture.Scene();
            var settings = VisibilityGpuFixture.Settings();
            settings.trustViews = true;
            var rays = VisibilityGpuFixture.Run(scene, settings, out var progress);
            Assert.AreEqual(1, rays.seen, "No views: every eye is tried.");
            Assert.AreEqual(8224L, progress.rays);
        }

        [Test]
        public void SeeThroughTargetStillUsesAllEyesAfterGpuMiss()
        {
            var scene = VisibilityGpuFixture.Scene(seeThrough: true);
            var settings = VisibilityGpuFixture.Settings();
            var full = VisibilityGpuFixture.Run(scene, settings, out var fullProgress);
            var gpu = VisibilityGpuFixture.RunMiss(scene, settings, out var gpuProgress);

            Assert.AreEqual(1, full.seen);
            VisibilityGpuFixture.Same(full, gpu, fullProgress, gpuProgress);
            Assert.AreEqual(8224L, gpuProgress.rays);
        }

        [Test]
        public void NarrowTargetStillUsesAllEyesAfterGpuMiss()
        {
            var scene = VisibilityGpuFixture.Scene(targetHalfSize: .05f);
            var settings = VisibilityGpuFixture.Settings();
            var full = VisibilityGpuFixture.Run(scene, settings, out var fullProgress);
            var gpu = VisibilityGpuFixture.RunMiss(scene, settings, out var gpuProgress);

            Assert.AreEqual(1, full.seen);
            VisibilityGpuFixture.Same(full, gpu, fullProgress, gpuProgress);
            Assert.AreEqual(8224L, gpuProgress.rays);
        }

        [Test]
        public void CancelledGpuResultCannotReturnAPartialClassification()
        {
            var scene = VisibilityGpuFixture.Scene();
            var settings = VisibilityGpuFixture.Settings();
            var progress = new VisibilityProgress();
            using (var source = new CancellationTokenSource())
            {
                Assert.Throws<OperationCanceledException>(() => VisibilityAnalysis.Run(scene, settings, progress, source.Token,
                    (eyes, cancel) =>
                    {
                        source.Cancel();
                        return VisibilityGpuFixture.Seen(scene, settings);
                    }));
            }
            Assert.AreEqual(0L, progress.rays);
        }
    }

    // Selected separately by the GPU runner, which requires every case to pass. Ordinary all-tests headless runs may
    // skip a Null graphics device; the explicit GPU runner rejects that skip as well as any rendering failure.
    [Category("VisibilityGpu")]
    public sealed class VisibilityRasterVerificationTests
    {
        [SetUp]
        public void RequireGraphicsDevice()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("Requires a graphics device. The explicit -Mode Gpu runner rejects skipped tests; run without -nographics.");
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        public void RealGpuReadbackMatchesFullRaysThroughOpening(bool sealedOpening, bool unobstructedEye)
        {
            var scene = VisibilityGpuFixture.Scene(sealedOpening: sealedOpening);
            if (unobstructedEye)
                scene.ground = new List<Vector3>(scene.ground) { new Vector3(0, 0, 9) }.ToArray();
            var settings = VisibilityGpuFixture.Settings();
            var full = VisibilityGpuFixture.Run(scene, settings, out var fullProgress);
            var progress = new VisibilityProgress();
            VisibilitySeen readback = null;
            var gpu = VisibilityAnalysis.Run(scene, settings, progress, CancellationToken.None, (eyes, cancel) =>
            {
                using (var raster = VisibilityRaster.TryCreate(scene, eyes, settings, progress, out string why))
                {
                    Assert.IsNotNull(raster, $"A real GPU run is required: {why}. " +
                        $"Device: {SystemInfo.graphicsDeviceName}; API: {SystemInfo.graphicsDeviceType}. Run without -nographics.");
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    while (!raster.Step(.05))
                    {
                        cancel.ThrowIfCancellationRequested();
                        Assert.Less(clock.Elapsed.TotalSeconds, 60d, $"VisibilityRaster did not finish the {eyes.Length}-eye fixture.");
                    }
                    readback = raster.Result();
                    return readback;
                }
            })[0];

            Assert.IsNotNull(readback);
            string kept = readback.eyes[0] == null ? "none" : string.Join(",", readback.eyes[0]);
            TestContext.Out.WriteLine($"GPU device={SystemInfo.graphicsDeviceName}; API={SystemInfo.graphicsDeviceType}; " +
                $"sealed={sealedOpening}; unobstructedEye={unobstructedEye}; seenEyes=[{kept}]; pixelAngle={readback.pixelAngle:R}");
            Assert.AreEqual(unobstructedEye ? VisibilityState.Visible : sealedOpening ? VisibilityState.Hidden : VisibilityState.MostlyHidden, full.state);
            Assert.AreEqual(unobstructedEye ? 32 : sealedOpening ? 0 : 1, full.seen);
            VisibilityGpuFixture.Same(full, gpu, fullProgress, progress);
            Assert.AreEqual(unobstructedEye ? 32L : 8224L, fullProgress.rays);
            Assert.LessOrEqual(progress.rays, fullProgress.rays);
            // All-zero readback would otherwise pass via the CPU fallback. The near eye must really mark the target;
            // the sealed control must not mark it at all (a bogus GPU hit would otherwise be rejected by the ray stage).
            if (unobstructedEye)
            {
                Assert.IsNotNull(readback.eyes[0], "The GPU must mark the unobstructed target.");
                CollectionAssert.Contains(readback.eyes[0], scene.ground.Length - 1);
            }
            if (sealedOpening) Assert.IsNull(readback.eyes[0], "The sealed wall must hide the target in the actual GPU result.");
            // A miss is deterministic in the injected tests above; raster coverage can differ across graphics APIs.
            if (readback.eyes[0] == null) Assert.AreEqual(8224L, progress.rays);
        }

        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        static T Field<T>(VisibilityRaster raster, string name) =>
            (T)typeof(VisibilityRaster).GetField(name, Private).GetValue(raster);

        // Deliberately omit the callback. Completion of the native request must be enough, even after the tab is gone.
        [UnityTest]
        public IEnumerator CancelWithThreeMissingCallbacksReclaimsOnlyCompletedBuffers()
        {
            if (!SystemInfo.supportsAsyncGPUReadback) Assert.Ignore("Requires asynchronous readback.");
            var scene = VisibilityGpuFixture.Scene();
            var flights = new List<VisibilityRaster.Flight>();
            using (var raster = VisibilityRaster.TryCreate(scene, scene.ground, VisibilityGpuFixture.Settings(),
                new VisibilityProgress(), null, true, out string why))
            {
                Assert.IsNotNull(raster, why);
                var queue = Field<Queue<VisibilityRaster.Flight>>(raster, "flying");
                var free = Field<Stack<VisibilityRaster.Rows>>(raster, "free");
                Assert.AreEqual(3, free.Count);
                while (free.Count > 0)
                {
                    var rows = free.Pop();
                    rows.read[0] = 123;
                    var flight = new VisibilityRaster.Flight(rows, flights.Count, 1);
                    var request = AsyncGPUReadback.Request(rows.seen, 4, 0);
                    typeof(VisibilityRaster.Flight).GetField("request", Private).SetValue(flight, request);
                    flights.Add(flight);
                    queue.Enqueue(flight);
                }
                raster.Dispose();
                Assert.AreEqual(3, VisibilityRaster.Flight.Draining);
                foreach (var flight in flights) Assert.IsTrue(flight.Rows.seen.IsValid());
                using var retry = VisibilityRaster.TryCreate(scene, scene.ground, VisibilityGpuFixture.Settings(),
                    new VisibilityProgress(), null, true, out string reason);
                Assert.IsNull(retry);
                StringAssert.Contains("pending", reason);
            }
            double until = EditorApplication.timeSinceStartup + 10;
            while (VisibilityRaster.Flight.Draining > 0)
            {
                Assert.Less(EditorApplication.timeSinceStartup, until, "No callback and no further raster.Step.");
                yield return null;
            }
            foreach (var flight in flights)
            {
                Assert.IsFalse(flight.Rows.seen.IsValid());
                flight.Answer(default); // a late duplicate, after the request data have expired
                flight.Drop(false);
                Assert.AreEqual(123u, flight.Rows.read[0]);
            }
            Assert.AreEqual(0, VisibilityRaster.Flight.Draining);
        }

        [Test]
        public void ShortReadbackCannotPublishOldBitsAndTeardownDrainsTheOtherRequest()
        {
            if (!SystemInfo.supportsAsyncGPUReadback) Assert.Ignore("Requires asynchronous readback.");
            var scene = VisibilityGpuFixture.Scene();
            var settings = VisibilityGpuFixture.Settings();
            var pieces = VisibilityPieces.Of(scene, settings.maxDistance);
            using var raster = VisibilityRaster.TryCreate(scene, scene.ground, settings,
                new VisibilityProgress(), pieces, true, out string why);
            Assert.IsNotNull(raster, why);
            while (pieces.Count > 0) raster.Step(0);
            var free = Field<Stack<VisibilityRaster.Rows>>(raster, "free");
            var queue = Field<Queue<VisibilityRaster.Flight>>(raster, "flying");
            var shortAnswer = new VisibilityRaster.Flight(free.Pop(), 0, 2);
            shortAnswer.Rows.read[1] = 77;
            queue.Enqueue(shortAnswer);
            typeof(VisibilityRaster.Flight).GetField("expected", Private).SetValue(shortAnswer, 2);
            var request = AsyncGPUReadback.Request(shortAnswer.Rows.seen, 4, 0);
            request.WaitForCompletion();
            shortAnswer.Answer(request);
            Assert.IsFalse(request.hasError);
            Assert.IsTrue(shortAnswer.There());
            Assert.IsNotNull(shortAnswer.Error);
            Assert.Throws<InvalidOperationException>(() => raster.Step(0));
            var pending = new VisibilityRaster.Flight(free.Pop(), 2, 1);
            pending.Ask(1);
            queue.Enqueue(pending);
            typeof(VisibilityRaster).GetMethod("Shutdown", Private).Invoke(raster, null);
            Assert.IsFalse(pending.Rows.seen.IsValid());
            Assert.IsFalse(shortAnswer.Rows.seen.IsValid());
            Assert.AreEqual(0, VisibilityRaster.Flight.Draining);
        }

        // Time only the main-thread Step calls. Frames between them and memory sampling are outside that interval.
        sealed class Steps
        {
            readonly List<double> ms = new List<double>();
            readonly long before = Profiler.GetTotalAllocatedMemoryLong();
            long peak;

            internal bool Run(VisibilityRaster raster)
            {
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                bool done = raster.Step(.002);
                ms.Add((System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000d / System.Diagnostics.Stopwatch.Frequency);
                peak = Math.Max(peak, Profiler.GetTotalAllocatedMemoryLong());
                return done;
            }

            internal void Report(string mode)
            {
                ms.Sort();
                TestContext.Out.WriteLine($"Visibility {mode} device={SystemInfo.graphicsDeviceName} api={SystemInfo.graphicsDeviceType} " +
                    $"steps={ms.Count} p95_ms={ms[(int)Math.Ceiling(.95 * ms.Count) - 1]:F3} max_ms={ms[ms.Count - 1]:F3} " +
                    $"unity_bytes_before={before} sampled_peak={peak} after_dispose={Profiler.GetTotalAllocatedMemoryLong()}");
            }
        }

        // The tab takes the answers on a later step than it asks, several batches on their way at once and as large as the
        // time allows. More eyes see the panel than are kept for an object, and which are kept depends on their order.
        [UnityTest]
        public IEnumerator AnswersTakenOnALaterStepAreTheOnesWaitedFor()
        {
            if (!SystemInfo.supportsAsyncGPUReadback) Assert.Ignore("Requires asynchronous readback.");
            var scene = VisibilityGpuFixture.Scene();
            var settings = VisibilityGpuFixture.Settings();
            scene.ground = new Vector3[400];
            for (int i = 0; i < scene.ground.Length; i++)
                scene.ground[i] = new Vector3(-1f + i % 20 * .1f, 1f + i / 20 * .07f - settings.eyeHeight, 3f + i % 7 * .5f);
            var full = VisibilityGpuFixture.Run(scene, settings, out _);
            var eyes = scene.eyes;
            Assert.AreEqual(400, eyes.Length);
            var sync = new Steps();
            VisibilitySeen waitedFor, deferred;
            using (var raster = VisibilityRaster.TryCreate(scene, eyes, settings, new VisibilityProgress(), out string why))
            {
                Assert.IsNotNull(raster, why);
                double until = EditorApplication.timeSinceStartup + 60;
                while (!sync.Run(raster))
                {
                    Assert.Less(EditorApplication.timeSinceStartup, until);
                    yield return null;
                }
                waitedFor = raster.Result();
            }
            sync.Report("sync");
            Assert.IsNotNull(waitedFor.eyes[0], "Every eye stands before the panel.");
            Assert.GreaterOrEqual(waitedFor.eyes[0].Length, VisibilityRaster.EyesKept);

            // Cancel as soon as an asynchronous batch is queued, independent of GPU speed.
            List<ComputeBuffer> cancelled;
            using (var raster = VisibilityRaster.TryCreate(scene, eyes, settings, new VisibilityProgress(), null, true, out string why))
            {
                Assert.IsNotNull(raster, why);
                cancelled = Field<List<VisibilityRaster.Rows>>(raster, "buffers").ConvertAll(row => row.seen);
                var queue = Field<Queue<VisibilityRaster.Flight>>(raster, "flying");
                double until = EditorApplication.timeSinceStartup + 60;
                while (queue.Count == 0)
                {
                    Assert.IsFalse(raster.Step(.002), "The whole fixture ran synchronously.");
                    Assert.Less(EditorApplication.timeSinceStartup, until);
                    if (queue.Count == 0) yield return null;
                }
            }
            double deadline = EditorApplication.timeSinceStartup + 10;
            while (cancelled.Exists(buffer => buffer.IsValid()))
            {
                Assert.Less(EditorApplication.timeSinceStartup, deadline, "Cancelled buffers still live.");
                yield return null;
            }

            var asyncSteps = new Steps();
            var progress = new VisibilityProgress();
            using (var raster = VisibilityRaster.TryCreate(scene, eyes, settings, progress, null, true, out string why))
            {
                Assert.IsNotNull(raster, why);
                double until = EditorApplication.timeSinceStartup + 60;
                var queue = Field<Queue<VisibilityRaster.Flight>>(raster, "flying");
                bool sent = false;
                while (!asyncSteps.Run(raster))
                {
                    sent |= queue.Count > 0;
                    Assert.Less(EditorApplication.timeSinceStartup, until, $"{progress.done} of {eyes.Length} eyes were answered for.");
                    yield return null;
                }
                Assert.IsTrue(sent, "An async comparison requires an actual readback.");
                Assert.AreEqual(eyes.Length, progress.done);
                deferred = raster.Result();
                CollectionAssert.AreEqual(waitedFor.eyes[0], deferred.eyes[0]);
                Assert.AreEqual(waitedFor.pixelAngle, deferred.pixelAngle);
            }
            asyncSteps.Report("async");
            var a = VisibilityGpuFixture.Run(scene, settings, out var syncProgress, (points, token) => waitedFor);
            var b = VisibilityGpuFixture.Run(scene, settings, out var asyncProgress, (points, token) => deferred);
            Assert.AreEqual(full.state, a.state);
            Assert.AreEqual(a.state, b.state);
            Assert.AreEqual(a.seen, b.seen);
            Assert.AreEqual(a.nearestSeen, b.nearestSeen, 1e-4f);
            Assert.AreEqual(syncProgress.rays, asyncProgress.rays);
        }
    }

    internal static class VisibilityGpuFixture
    {
        internal const int NearEyes = 256;
        const float EyeHeight = 1.7f;

        internal static VisibilitySettings Settings() => new VisibilitySettings
        {
            eyeHeight = EyeHeight, crouchEyeHeight = 0f, jumpHeight = 0f, samplesPerObject = 32,
            maxDistance = 100f, renderSize = 256,
        };

        // The panel is 2 x 2 m at z=10. A wall at z=0 contains a 4 mm vertical slit at x=0.0233.
        // 256 distinct near eyes are at x=3..3.75, z=-9..-9.75, all blocked. Only (0, 1.7, -20)
        // sees sample 0 through the slit. Its angular width is 0.0002 rad, below a 256px cubeface pixel;
        // the panel itself is broad enough from the nearer eyes to avoid the narrow-object fallback.
        internal static VisibilityScene Scene(bool sealedOpening = false, bool reverseTarget = false, bool seeThrough = false,
            float targetHalfSize = 1f, bool centreSlit = false)
        {
            var vertices = new List<Vector3>();
            var target = Rectangle(vertices, -targetHalfSize, targetHalfSize, EyeHeight - targetHalfSize,
                EyeHeight + targetHalfSize, 10f, reverseTarget);
            var occluders = new List<int>();
            if (!seeThrough) occluders.AddRange(target);
            if (sealedOpening) occluders.AddRange(Rectangle(vertices, -40f, 40f, -40f, 40f, 0f));
            else
            {
                float centre = centreSlit ? 0f : .0233f * targetHalfSize;
                float halfWidth = .002f * targetHalfSize;
                occluders.AddRange(Rectangle(vertices, -40f, centre - halfWidth, -40f, 40f, 0f));
                occluders.AddRange(Rectangle(vertices, centre + halfWidth, 40f, -40f, 40f, 0f));
            }
            var ground = new Vector3[NearEyes + 1];
            for (int i = 0; i < NearEyes; i++) ground[i] = new Vector3(3f + i % 16 * .05f, 0, -9f - i / 16 * .05f);
            ground[NearEyes] = new Vector3(0, 0, -20f);
            var scene = new VisibilityScene
            {
                vertices = vertices.ToArray(), occluders = occluders.ToArray(), ground = ground, spacingUsed = .05f,
            };
            scene.targets.Add(new VisibilityTarget
            {
                name = "panel behind slit", path = "panel behind slit", triangles = target, triangleCount = 2,
                vertexStart = 0, vertexEnd = 4, seeThrough = seeThrough, renderers = Array.Empty<Renderer>(),
                bounds = new Bounds(new Vector3(0, EyeHeight, 10f), new Vector3(targetHalfSize * 2f, targetHalfSize * 2f, 0f)),
            });
            return scene;
        }

        static int[] Rectangle(List<Vector3> vertices, float x0, float x1, float y0, float y1, float z, bool reverse = false)
        {
            int first = vertices.Count;
            vertices.Add(new Vector3(x0, y0, z)); vertices.Add(new Vector3(x1, y0, z));
            vertices.Add(new Vector3(x1, y1, z)); vertices.Add(new Vector3(x0, y1, z));
            return reverse ? new[] { first, first + 1, first + 2, first, first + 2, first + 3 }
                : new[] { first, first + 2, first + 1, first, first + 3, first + 2 };
        }

        internal static VisibilitySeen Seen(VisibilityScene scene, VisibilitySettings settings, int[] shown = null)
        {
            var seen = new VisibilitySeen { eyes = new int[scene.targets.Count][], pixelAngle = Mathf.PI * .5f / settings.renderSize };
            seen.eyes[0] = shown;
            return seen;
        }

        internal static VisibilityResult Run(VisibilityScene scene, VisibilitySettings settings, out VisibilityProgress progress,
            Func<Vector3[], CancellationToken, VisibilitySeen> render = null)
        {
            progress = new VisibilityProgress();
            return VisibilityAnalysis.Run(scene, settings, progress, CancellationToken.None, render)[0];
        }

        internal static VisibilityResult RunMiss(VisibilityScene scene, VisibilitySettings settings, out VisibilityProgress progress)
        {
            int calls = 0;
            var result = Run(scene, settings, out progress, (eyes, cancel) =>
            {
                calls++;
                Assert.AreEqual(scene.ground.Length, eyes.Length, "Exactly one eye height keeps the 256-eye boundary explicit.");
                return Seen(scene, settings);
            });
            Assert.AreEqual(1, calls, "This regression must execute the non-null GPU-result branch.");
            return result;
        }

        internal static void Same(VisibilityResult full, VisibilityResult gpu, VisibilityProgress fullProgress, VisibilityProgress gpuProgress)
        {
            TestContext.Out.WriteLine($"Full rays: {full.state}, {full.seen}/{full.samples}, {fullProgress.rays} rays; " +
                $"GPU: {gpu.state}, {gpu.seen}/{gpu.samples}, {gpuProgress.rays} rays.");
            Assert.AreEqual(full.state, gpu.state);
            Assert.AreEqual(full.seen, gpu.seen);
            Assert.AreEqual(full.samples, gpu.samples);
            Assert.AreEqual(full.Share, gpu.Share);
            Assert.AreEqual(full.underGround, gpu.underGround);
            Assert.AreEqual(full.nearestSeen, gpu.nearestSeen, 1e-4f);
        }
    }
}
