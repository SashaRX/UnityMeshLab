using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // The measure the placements are compared by: an object lit by the probes takes its light at a point inside it, so its own
    // surfaces are no wall between it and the probes; any other separating surface still is.
    public sealed class ProbeQualityTests
    {
        static ProbeSourceFilter Barrier(List<ProbeGeometrySource> sources)
        {
            var settings = new ProbeLayoutSettings();
            return new ProbeSourceFilter(source => ProbeLayout.Separates(sources[source], settings));
        }

        [Test]
        public void AnObjectsOwnShellIsNoWallButAnotherIs()
        {
            var rendered = new ProbeTestGeometry(Matrix4x4.identity);
            // A closed crate whose class separates light (as a car's glass or a pane), and a wall 3 m away.
            int crate = rendered.Source("", true, "Crate", 1f, 1f);
            int wall = rendered.Source("", true, "Wall", 6f, .2f);
            rendered.Box(new Vector3(-.5f, 0f, -.5f), new Vector3(.5f, 1f, .5f), crate);
            rendered.Box(new Vector3(2.9f, -1f, -3f), new Vector3(3.1f, 3f, 3f), wall);
            var geometry = rendered.Build();
            var barrier = Barrier(rendered.Sources);
            var centre = new Vector3(0f, .5f, 0f);
            var own = new HashSet<int> { crate };
            var near = new Vector3(-2f, .5f, 0f);
            var past = new Vector3(5f, .5f, 0f);

            Assert.IsTrue(ProbeQuality.Wall(geometry, barrier, centre, near, null, out _), "as the layouts measured it: its own shell a wall");
            Assert.IsFalse(ProbeQuality.Wall(geometry, barrier, centre, near, own, out _), "its own shell passed through");
            Assert.IsTrue(ProbeQuality.Wall(geometry, barrier, centre, past, own, out _), "the wall past it still separates");
        }

        [Test]
        public void ReceiversOutsideTheProbesAndBehindAWallAreCounted()
        {
            var rendered = new ProbeTestGeometry(Matrix4x4.identity);
            int wall = rendered.Source("", true, "Wall", 6f, .2f);
            rendered.Box(new Vector3(-.1f, -1f, -5f), new Vector3(.1f, 4f, 5f), wall);
            var geometry = rendered.Build();
            var barrier = Barrier(rendered.Sources);
            var settings = new ProbeLayoutSettings();
            var left = new List<Vector3> { new Vector3(-1f, 0f, -2f), new Vector3(-1f, 0f, 2f), new Vector3(-1f, 3f, 0f), new Vector3(-4f, 1f, 0f) };
            var inLeft = new ProbeReceiver { position = new Vector3(-1.5f, 1f, 0f), zone = "left" };

            var clean = ProbeQuality.Measure(left, new[] { inLeft }, geometry, barrier, settings, UnityEditor.Lightmapping.Tetrahedralize, null);
            Assert.AreEqual(0, clean.Problematic, "inside its own side's probes");

            // One probe past the wall: a receiver just past the wall blends the left side's; one far off is outside them all.
            var both = left.Concat(new[] { new Vector3(3f, 1f, 0f) }).ToList();
            var receivers = new[]
            {
                new ProbeReceiver { position = new Vector3(.5f, 1f, 0f), zone = "right" },
                new ProbeReceiver { position = new Vector3(20f, 1f, 0f), zone = "far" },
            };
            var report = ProbeQuality.Measure(both, receivers, geometry, barrier, settings, UnityEditor.Lightmapping.Tetrahedralize, null);

            Assert.AreEqual(2, report.Players);
            Assert.AreEqual(1, report.PlayersOutside, "the far one");
            Assert.AreEqual(1, report.PlayersLeaking, "the one past the wall");
            Assert.AreEqual("right", report.Problems.Single(problem => problem.inside).receiver.zone);
        }

        [Test]
        public void ClosePairsAreCountedOnce()
        {
            var probes = new List<Vector3> { Vector3.zero, new Vector3(.5f, 0f, 0f), new Vector3(.55f, 0f, .1f), new Vector3(3f, 0f, 0f) };
            Assert.AreEqual(3, ProbeQuality.ClosePairs(probes, .6f));
        }
    }
}
