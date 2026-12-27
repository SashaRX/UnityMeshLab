// UvTransferStepsTests.cs — the steps a stage of UV2 Transfer runs in (UvTransferWorkflow.RunSteps): work a step hands
// over is done before the next step, on a worker or in the call alike; an error in it ends the steps and lets them clean
// up; a Cancel stops them before the next one, but for steps that put meshes back.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public class UvTransferStepsTests
    {
        // Off the test's thread: the steps go on in no context of Unity's, so that they can be waited for here.
        static bool Run(IEnumerable<object> steps, bool useAsync, bool toTheEnd = false) =>
            Task.Run(() => UvTransferWorkflow.RunSteps(steps, useAsync, toTheEnd)).GetAwaiter().GetResult();

        static IEnumerable<object> Meshes(int count, List<string> log)
        {
            try
            {
                for (int i = 0; i < count; i++)
                {
                    int mesh = i;
                    log.Add("read " + mesh);
                    yield return (Action)(() => log.Add("work " + mesh));
                    log.Add("write " + mesh);
                    yield return null;
                }
            }
            finally { log.Add("over"); }
        }

        [Test]
        public void WorkAStepHandsOverIsDoneBeforeTheNextStep([Values(false, true)] bool useAsync)
        {
            var log = new List<string>();
            Assert.IsTrue(Run(Meshes(2, log), useAsync));
            CollectionAssert.AreEqual(new[] { "read 0", "work 0", "write 0", "read 1", "work 1", "write 1", "over" }, log);
        }

        [Test]
        public void AnErrorInTheWorkEndsTheStepsAndLetsThemCleanUp([Values(false, true)] bool useAsync)
        {
            bool cleaned = false;
            IEnumerable<object> Steps()
            {
                try { yield return (Action)(() => throw new InvalidOperationException("a mesh the work cannot take")); }
                finally { cleaned = true; }
            }
            var error = Assert.Throws<InvalidOperationException>(() => Run(Steps(), useAsync));
            Assert.AreEqual("a mesh the work cannot take", error.Message);
            Assert.IsTrue(cleaned);
        }

        [Test]
        public void TheCornersOfSeveralMeshesStandInTheOrderOfTheMeshes()
        {
            var meshes = new[] { new[] { Vector2.zero, Vector2.right, Vector2.up }, Array.Empty<Vector2>(), new[] { Vector2.one, Vector2.left, Vector2.down } };
            CollectionAssert.AreEqual(meshes.SelectMany(corners => corners), UvTransferWorkflow.JoinCorners(meshes));
        }

        /// <summary>What the steps go on over is asked for after every wait: the model may have been read again in it.</summary>
        [Test]
        public void TheStepsEndWhereTheyMayNotGoOnAfterAWait()
        {
            var log = new List<string>();
            void Resumed() => throw new OperationCanceledException("another model");
            Assert.Catch<OperationCanceledException>(() =>
                Task.Run(() => UvTransferWorkflow.RunSteps(Meshes(2, log), true, resumed: Resumed)).GetAwaiter().GetResult());
            CollectionAssert.AreEqual(new[] { "read 0", "work 0", "over" }, log);
        }

        /// <summary>Work of more than a moment for one mesh takes a token: a Cancel is heard before the mesh is through.</summary>
        [Test]
        public void ACancelStopsWorkWithATokenHalfWay()
        {
            UvProgress.Begin("Steps", cancelable: true);
            try
            {
                var log = new List<string>();
                IEnumerable<object> CancelledInTheWork()
                {
                    try
                    {
                        yield return (Action<CancellationToken>)(token =>
                        {
                            UvProgress.RequestCancelFromAnyThread();
                            if (token.WaitHandle.WaitOne(10000)) log.Add("heard");
                            token.ThrowIfCancellationRequested();
                        });
                        log.Add("written");
                    }
                    finally { log.Add("over"); }
                }
                Assert.IsFalse(Run(CancelledInTheWork(), true));
                CollectionAssert.AreEqual(new[] { "heard", "over" }, log);
            }
            finally { while (UvProgress.IsActive) UvProgress.Cancel(); }
        }

        [Test]
        public void WorkWithATokenIsDoneBeforeTheNextStep([Values(false, true)] bool useAsync)
        {
            var log = new List<string>();
            IEnumerable<object> Steps()
            {
                yield return (Action<CancellationToken>)(_ => log.Add("work"));
                log.Add("write");
            }
            Assert.IsTrue(Run(Steps(), useAsync));
            CollectionAssert.AreEqual(new[] { "work", "write" }, log);
        }

        [Test]
        public void ACancelStopsBeforeTheNextStep_ButNotStepsThatPutMeshesBack()
        {
            UvProgress.Begin("Steps", cancelable: true);
            try
            {
                var log = new List<string>();
                IEnumerable<object> CancelledAtTheWork()
                {
                    yield return (Action)(() => UvProgress.RequestCancelFromAnyThread());
                    log.Add("written");
                }
                Assert.IsFalse(Run(CancelledAtTheWork(), true), "The steps say that they did not run to their end.");
                CollectionAssert.IsEmpty(log, "What was worked out before a Cancel is not written.");
                Assert.IsFalse(Run(Meshes(1, log), true));
                CollectionAssert.IsEmpty(log, "A stage after the cancelled one does nothing.");
                Assert.IsTrue(Run(Meshes(2, log), true, toTheEnd: true));
                Assert.AreEqual(2, log.Count(line => line.StartsWith("write", StringComparison.Ordinal)));
            }
            finally { while (UvProgress.IsActive) UvProgress.Cancel(); }
        }
    }
}
