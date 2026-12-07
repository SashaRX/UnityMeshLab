using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>A part that is not closed made closed before it is decomposed; corners joined by position alone.</summary>
    public class CollisionOpenRepairTests
    {
        // A wall 4 wide, 3 high, 0.2 thick with a doorway 1 wide and 2 high from its bottom edge,
        // wound outwards; withUnderside false leaves out the two faces it stands on, as a barrier
        // modelled without its underside. Every face has its own corners, as a model splits them.
        static void Wall(bool withUnderside, out Vector3[] positions, out int[] indices)
        {
            var outline = new[] { new Vector2(0, 0), new Vector2(1.5f, 0), new Vector2(1.5f, 2), new Vector2(2.5f, 2),
                new Vector2(2.5f, 0), new Vector2(4, 0), new Vector2(4, 3), new Vector2(0, 3) };
            var corners = new Vector3[16];
            for (int i = 0; i < 8; i++)
            {
                corners[i] = new Vector3(outline[i].x, outline[i].y, 0);
                corners[i + 8] = new Vector3(outline[i].x, outline[i].y, .2f);
            }
            var cap = new[] { 0, 1, 2, 0, 2, 7, 2, 3, 7, 3, 6, 7, 3, 4, 5, 3, 5, 6 };
            var faces = new List<int>();
            for (int t = 0; t < cap.Length; t += 3)
            {
                faces.AddRange(new[] { cap[t], cap[t + 2], cap[t + 1] });
                faces.AddRange(new[] { cap[t] + 8, cap[t + 1] + 8, cap[t + 2] + 8 });
            }
            for (int i = 0; i < 8; i++)
            {
                int j = (i + 1) % 8;
                bool underside = outline[i].y == 0 && outline[j].y == 0 && (i == 0 || i == 4);
                if (underside && !withUnderside) continue;
                faces.AddRange(new[] { i, j, j + 8, i, j + 8, i + 8 });
            }
            positions = faces.Select(f => corners[f]).ToArray();
            indices = Enumerable.Range(0, faces.Count).ToArray();
        }

        [Test]
        public void AClosedPartStaysAsItIs()
        {
            Wall(true, out var positions, out var indices);
            var repaired = CollisionOpenRepair.Repair(positions, indices, CollisionMeshBuilder.OpenMeshes.CloseHoles, .5f);
            Assert.AreEqual(CollisionOpenRepair.Outcome.Closed, repaired.outcome, "Split at every face, joined by position it is closed.");
            Assert.AreEqual(16, repaired.positions.Length);
        }

        [Test]
        public void AMissingUndersideIsCappedAndTheDoorwayStaysOpen()
        {
            Wall(false, out var positions, out var indices);
            Assert.IsFalse(CollisionCoacd.Closed(Welded(positions, indices)));
            var repaired = CollisionOpenRepair.Repair(positions, indices, CollisionMeshBuilder.OpenMeshes.CloseHoles, .5f);
            Assert.AreEqual(CollisionOpenRepair.Outcome.Capped, repaired.outcome, repaired.reason);
            Assert.IsTrue(CollisionCoacd.Closed(repaired.indices));
            Assert.AreEqual(2, repaired.capsAdded, "One cap under each foot.");
            for (int t = 0; t < repaired.indices.Length; t += 3)
            {
                var a = repaired.positions[repaired.indices[t]];
                var b = repaired.positions[repaired.indices[t + 1]];
                var c = repaired.positions[repaired.indices[t + 2]];
                if (a.y != 0 || b.y != 0 || c.y != 0) continue;
                float x = (a.x + b.x + c.x) / 3;
                Assert.IsFalse(x > 1.5f && x < 2.5f, "No cap spans the doorway.");
            }
        }

        [Test]
        public void LeaveOpenLeavesThePartOpen()
        {
            Wall(false, out var positions, out var indices);
            var repaired = CollisionOpenRepair.Repair(positions, indices, CollisionMeshBuilder.OpenMeshes.Leave, .5f);
            Assert.AreEqual(CollisionOpenRepair.Outcome.Open, repaired.outcome);
            Assert.IsFalse(CollisionCoacd.Closed(repaired.indices));
        }

        [Test]
        public void ARemeshKeepsAnOpeningThreeCellsWide()
        {
            Assert.AreEqual(128, CollisionOpenRepair.Resolution(10, 0), "No opening kept: the remesher's default.");
            Assert.AreEqual(60, CollisionOpenRepair.Resolution(10, .5f), "A 0.5 opening on a 10 diagonal: cells of a sixth.");
            Assert.AreEqual(CollisionOpenRepair.MaxResolution, CollisionOpenRepair.Resolution(1000, .01f));
            Assert.AreEqual(CollisionOpenRepair.MinResolution, CollisionOpenRepair.Resolution(1, 1));
        }

        [Test]
        public void CornersFarFromTheOriginWeldAsNearIt()
        {
            var far = new Vector3(100000, 100000, 100000);
            var points = new[] { far, far + new Vector3(1e-6f, 0, 0), far + Vector3.one, far + new Vector3(.5f, .5f, .5f) };
            var slots = CollisionWeld.Slots(points, CollisionWeld.Tolerance(points), out int count, out _);
            Assert.AreEqual(3, count, "Float steps out there are ~0.008, so the first two are one position.");
            Assert.AreEqual(slots[0], slots[1]);
            CollisionWeld.Slots(points, 1e-12f, out int tiny, out _);
            Assert.AreEqual(3, tiny, "A tolerance far under the mesh size still welds exact repeats.");
        }

        [Test]
        public void ARemeshThatWouldCloseTheKeptOpeningsIsRefused()
        {
            Assert.AreEqual(10000, CollisionOpenRepair.Needed(1000, .3f), "Unclamped: what the kept openings need.");
            Wall(false, out var positions, out var indices);
            // A fin on the top front edge: that edge has three faces, so no flat cap closes the part.
            var top = new[] { new Vector3(4, 3, 0), new Vector3(0, 3, 0), new Vector3(2, 4, 0) };
            positions = positions.Concat(top).ToArray();
            indices = indices.Concat(new[] { indices.Length, indices.Length + 1, indices.Length + 2 }).ToArray();
            var repaired = CollisionOpenRepair.Repair(positions, indices, CollisionMeshBuilder.OpenMeshes.Remesh, .001f);
            Assert.AreEqual(CollisionOpenRepair.Outcome.Open, repaired.outcome, "Left to V-HACD rather than remeshed over its openings.");
            StringAssert.StartsWith("remesh refused", repaired.reason);
        }

        [Test]
        public void CornersAHairApartAreOneVertexAndCornersApartAreNot()
        {
            var points = new[] { Vector3.zero, new Vector3(1e-7f, 0, 0), Vector3.one, new Vector3(1, 1, 1.01f) };
            var slots = CollisionWeld.Slots(points, CollisionWeld.Tolerance(points), out int count, out var welded);
            Assert.AreEqual(3, count);
            Assert.AreEqual(slots[0], slots[1]);
            Assert.AreNotEqual(slots[2], slots[3]);
            Assert.AreEqual(Vector3.zero, welded[slots[1]], "The slot keeps the first position seen.");
        }

        [Test]
        public void TheReportSaysWhichPartsWereClosed()
        {
            var node = new CollisionReport.Node { built = CollisionReport.Built.Hulls, mesh = "Barrier", cappedParts = 1, remeshedParts = 2 };
            Assert.AreEqual("Holes closed by flat caps in 1 part; 2 parts remeshed into a closed solid", CollisionReport.Repaired(node));
            CollectionAssert.Contains(CollisionReport.Remarks(node), CollisionReport.Repaired(node));
            Assert.IsNull(CollisionReport.Repaired(new CollisionReport.Node()));
        }

        static int[] Welded(Vector3[] positions, int[] indices)
        {
            CollisionCoacd.Weld(positions, indices, out _, out var faces);
            return faces;
        }
    }
}
