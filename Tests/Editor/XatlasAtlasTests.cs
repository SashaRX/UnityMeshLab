using System;
using System.Collections;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>A pack that runs inline on a worker ends when its token is cancelled, gives the native session back, and leaves
    /// no stop request behind for the unwraps after it.</summary>
    public sealed class XatlasAtlasTests
    {
        int created, createdAtDestroy, destroyed;

        [SetUp]
        public void SetUp() => created = createdAtDestroy = destroyed = 0;

        // A library whose pack runs until it is asked to stop.
        XatlasNative.Api Stoppable(ManualResetEventSlim stop, ManualResetEventSlim packing = null) => new XatlasNative.Api
        {
            create = () => Interlocked.Increment(ref created),
            destroy = () => { createdAtDestroy = created; Interlocked.Increment(ref destroyed); },
            addUvMesh = (uv, vertices, indices, indexCount, materials, faces) => 0,
            computeCharts = () => { },
            packChartsPreserveShape = (size, padding, texels, resolution, bilinear, align, brute, rotate, axis) =>
            {
                packing?.Set();
                stop.Wait(TimeSpan.FromSeconds(20));
            },
            requestStop = stop.Set,
        };

        static void NeedsTheRemeshLibrary()
        {
            try { RemeshNative.CheckAvailable(); }
            catch (InvalidOperationException) { Assert.Ignore("Native library unavailable."); }
        }

        static RemeshNative.Geometry TwoCharts() => new RemeshNative.Geometry
        {
            positions = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward, Vector3.one, new Vector3(0, 1, 1) },
            normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.up, Vector3.up, Vector3.up },
            uv = new[] { Vector2.zero, Vector2.right, Vector2.up, new Vector2(2, 0), new Vector2(3, 0), new Vector2(2, 1) },
            indices = new[] { 0, 1, 2, 3, 4, 5 }, charts = new[] { 0, 0, 0, 1, 1, 1 }, chartCount = 2
        };

        [UnityTest]
        public IEnumerator CancelStopsTheRepackOfMergedIslandsAndFreesTheSession()
        {
            NeedsTheRemeshLibrary();
            using var stop = new ManualResetEventSlim(); using var packing = new ManualResetEventSlim();
            using var cancellation = new CancellationTokenSource();
            using (XatlasNative.UseForTests(Stoppable(stop, packing)))
            {
                var settings = new RemeshSettings { textureResolution = 64, padding = 1 };
                var repack = Task.Run(() => UvChartMerge.RepackForRepair(TwoCharts(), settings, cancellation.Token), cancellation.Token);
                while (!packing.IsSet && !repack.IsCompleted) yield return null;
                Assert.IsTrue(packing.IsSet, repack.Exception?.ToString() ?? "The islands reach the pack.");
                cancellation.Cancel();
                Assert.IsTrue(stop.IsSet, "Cancel asks the library to stop");
                while (!repack.IsCompleted) yield return null;
                Assert.IsTrue(repack.IsCanceled, "a stopped pack has no result");
                Assert.AreEqual(1, destroyed);
                Assert.AreEqual(2, createdAtDestroy, "a new atlas first: only it takes the request back");
                Assert.IsTrue(XatlasRepack.TryAcquireNativeSession(), "and the session is free");
                XatlasRepack.ReleaseNativeSession();
            }
        }

        [Test]
        public void AnAtlasThatWasNotStoppedIsMadeAndDestroyedOnce()
        {
            using var stop = new ManualResetEventSlim();
            using var cancellation = new CancellationTokenSource();
            using (XatlasNative.UseForTests(Stoppable(stop)))
            {
                new XatlasAtlas(cancellation.Token).Dispose();
                cancellation.Cancel();
                Assert.IsFalse(stop.IsSet, "a cancel after the pack stops no other one");
                Assert.AreEqual(1, created); Assert.AreEqual(1, destroyed);
            }
        }

        [Test]
        public void AnUnwrapAfterAStoppedPackSucceeds()
        {
            NeedsTheRemeshLibrary();
            Assert.IsTrue(XatlasRepack.TryAcquireNativeSession());
            try { new XatlasAtlas(new CancellationToken(true)).Dispose(); }
            finally { XatlasRepack.ReleaseNativeSession(); }
            var quad = new RemeshNative.IndexedMesh {
                positions = new[] { Vector3.zero, Vector3.right, Vector3.up, new Vector3(1, 1, 0) }, indices = new[] { 0, 2, 1, 1, 2, 3 } }.PrepareChannels();
            var unwrapped = RemeshNative.Unwrap(quad, new RemeshSettings { textureResolution = 64, padding = 1, reduceUvFragmentation = false }, default);
            Assert.AreEqual(2, unwrapped.indices.Length / 3);
        }
    }
}
