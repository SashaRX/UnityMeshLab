using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>A part that is not closed made closed before it is decomposed; corners joined by position alone.</summary>
    public class CollisionOpenRepairTests
    {
        [Test]
        public void AKeptRepairStillHonoursCancellation()
        {
            CollisionOpenRepair.ForgetRepairs();
            try
            {
                Wall(true, out var positions, out var indices);
                var first = CollisionOpenRepair.Repair(positions, indices, CollisionMeshBuilder.OpenMeshes.CloseHoles, .5f);
                Assert.AreEqual(CollisionOpenRepair.Outcome.Closed, first.outcome);
                using var cancel = new CancellationTokenSource();
                cancel.Cancel();
                Assert.Throws<System.OperationCanceledException>(() =>
                    CollisionOpenRepair.Repair(positions, indices, CollisionMeshBuilder.OpenMeshes.CloseHoles, .5f, cancel: cancel.Token));
                var next = CollisionOpenRepair.Repair(positions, indices, CollisionMeshBuilder.OpenMeshes.CloseHoles, .5f);
                CollectionAssert.AreEqual(first.positions, next.positions);
                CollectionAssert.AreEqual(first.indices, next.indices);
            }
            finally { CollisionOpenRepair.ForgetRepairs(); }
        }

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
        public void TheSameMeshAskedAgain_ComesToTheSameRepair_AndNothingAskerChangesReachesTheNext()
        {
            CollisionOpenRepair.ForgetRepairs();
            Wall(false, out var positions, out var indices);
            var first = CollisionOpenRepair.Repair(positions, indices, CollisionMeshBuilder.OpenMeshes.CloseHoles, .5f);
            var kept = (Vector3[])first.positions.Clone();
            first.positions[0] = new Vector3(99, 99, 99);
            first.indices[0] = first.indices[1];
            var again = CollisionOpenRepair.Repair(positions, indices, CollisionMeshBuilder.OpenMeshes.CloseHoles, .5f);
            Assert.AreEqual(first.outcome, again.outcome);
            Assert.AreEqual(first.capsAdded, again.capsAdded);
            CollectionAssert.AreEqual(kept, again.positions, "A repair handed out is a copy: changing it changes nothing kept.");
            Assert.IsTrue(CollisionCoacd.Closed(again.indices));

            // The mesh changed in place, or other settings: a repair of its own.
            positions[0] += Vector3.up * .25f;
            var moved = CollisionOpenRepair.Repair(positions, indices, CollisionMeshBuilder.OpenMeshes.CloseHoles, .5f);
            CollectionAssert.AreNotEqual(kept, moved.positions);
            var left = CollisionOpenRepair.Repair(positions, indices, CollisionMeshBuilder.OpenMeshes.Leave, .5f);
            Assert.AreEqual(CollisionOpenRepair.Outcome.Open, left.outcome);

            // Outside a remesh the gap and the error change nothing: another gap and error give the same repair.
            var capped = CollisionOpenRepair.Repair(positions, indices, CollisionMeshBuilder.OpenMeshes.CloseHoles, .5f, .1f);
            var otherSettings = CollisionOpenRepair.Repair(positions, indices, CollisionMeshBuilder.OpenMeshes.CloseHoles, 2f, .3f);
            Assert.AreEqual(capped.outcome, otherSettings.outcome);
            CollectionAssert.AreEqual(capped.positions, otherSettings.positions);
            CollectionAssert.AreEqual(capped.indices, otherSettings.indices);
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
            Assert.AreEqual("Holes closed by flat caps in 1 piece; 2 pieces rebuilt as a closed solid", CollisionReport.Repaired(node));
            var open = new CollisionReport.Node { built = CollisionReport.Built.Simplified, sheetParts = 1, openParts = 2, openReason = "edges shared by more than two faces" };
            Assert.AreEqual("1 piece without thickness kept as a sheet; 2 pieces left open (edges shared by more than two faces)", CollisionReport.Repaired(open));
            CollectionAssert.Contains(CollisionReport.Remarks(node), CollisionReport.Repaired(node));
            node.remeshMoved = .02f;
            StringAssert.Contains("(moved up to 2 cm, on top of the fit)", CollisionReport.Repaired(node));
            Assert.IsNull(CollisionReport.Repaired(new CollisionReport.Node()));
        }

        [Test]
        public void ASheetStaysASheet()
        {
            // A 2 × 2 plane of eight triangles: a cap would only lay a second plane on it.
            var positions = new List<Vector3>();
            var indices = new List<int>();
            for (int x = 0; x < 2; x++)
                for (int z = 0; z < 2; z++)
                {
                    int b = positions.Count;
                    positions.AddRange(new[] { new Vector3(x, 0, z), new Vector3(x, 0, z + 1), new Vector3(x + 1, 0, z + 1), new Vector3(x + 1, 0, z) });
                    indices.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
                }
            var repaired = CollisionOpenRepair.Repair(positions.ToArray(), indices.ToArray(), CollisionMeshBuilder.OpenMeshes.CloseHoles, .5f);
            Assert.AreEqual(CollisionOpenRepair.Outcome.Open, repaired.outcome);
            Assert.AreEqual(1, repaired.pieces.sheets);
            Assert.AreEqual(0, repaired.pieces.capped);
            Assert.AreEqual(24, repaired.indices.Length, "The plane as it was.");
            Assert.AreEqual(0, CollisionOpenRepair.Thickness(repaired.positions, repaired.indices), 1e-6f);
        }

        // A part's thickness decides whether a tube keeps its section: far from the model's pivot it is the same tube.
        [Test]
        public void AThinTubeFarFromTheOriginIsAsThickAsAtIt()
        {
            var points = new List<Vector3>();
            var indices = new List<int>();
            CollisionTestShapes.AddTube(points, indices, new[] { Vector2.zero, Vector2.right }, .01f, 12);
            float near = CollisionOpenRepair.Thickness(points.ToArray(), indices.ToArray());
            Assert.That(near, Is.EqualTo(.0096f).Within(.0003f), "nearly the tube's radius");
            foreach (var place in new[] { new Vector3(20, 0, 0), new Vector3(100, 100, 100) })
            {
                var moved = points.ConvertAll(p => p + place).ToArray();
                Assert.That(CollisionOpenRepair.Thickness(moved, indices.ToArray()), Is.EqualTo(near).Within(near * .02f), $"at {place}");
                Assert.That(CollisionOpenRepair.OpenThickness(moved, indices.ToArray()), Is.EqualTo(near).Within(near * .02f), $"open, at {place}");
            }
        }

        [Test]
        public void EachPieceTakesItsOwnBranch()
        {
            Wall(true, out var closedPositions, out var closedIndices);
            Wall(false, out var openPositions, out var openIndices);
            var shifted = openPositions.Select(p => p + new Vector3(0, 0, 5)).ToArray();
            var positions = closedPositions.Concat(shifted).ToArray();
            var indices = closedIndices.Concat(openIndices.Select(i => i + closedPositions.Length)).ToArray();
            var repaired = CollisionOpenRepair.Repair(positions, indices, CollisionMeshBuilder.OpenMeshes.CloseHoles, .5f);
            Assert.AreEqual(1, repaired.pieces.closed);
            Assert.AreEqual(1, repaired.pieces.capped);
            Assert.AreEqual(CollisionOpenRepair.Outcome.Capped, repaired.outcome, repaired.reason);
            Assert.IsTrue(CollisionCoacd.Closed(repaired.indices), "Both pieces closed: CoACD takes the whole.");
        }

        [Test]
        public void ACapThatWouldCutAnotherPieceIsNotMade()
        {
            Wall(false, out var wallPositions, out var wallIndices);
            // A block through the plane of the left foot's missing underside, inside the wall's foot.
            CollisionTestShapes.GridBox(new Vector3(.5f, .2f, .1f), 1, out var boxPositions, out var boxIndices);
            var box = boxPositions.Select(p => p + new Vector3(.75f, 0, .1f)).ToArray();
            var positions = wallPositions.Concat(box).ToArray();
            var indices = wallIndices.Concat(boxIndices.Select(i => i + wallPositions.Length)).ToArray();
            var repaired = CollisionOpenRepair.Repair(positions, indices, CollisionMeshBuilder.OpenMeshes.CloseHoles, .5f);
            Assert.AreEqual(1, repaired.pieces.closed, "The block.");
            Assert.AreEqual(0, repaired.pieces.capped);
            Assert.AreEqual(1, repaired.pieces.open);
            Assert.AreEqual("a flat cap would cut another piece", repaired.reason);
        }

        [Test]
        public void OfManyPiecesOnlyTheOnesACapWouldCutStayOpen()
        {
            var positions = new List<Vector3>();
            var indices = new List<int>();
            void Add(Vector3 size, Vector3 at, bool open)
            {
                CollisionTestShapes.GridBox(size, 1, out var points, out var faces);
                int start = positions.Count;
                positions.AddRange(points.Select(p => p + at));
                for (int t = 0; t < faces.Length; t += 3)
                    if (!open || Enumerable.Range(0, 3).Any(k => points[faces[t + k]].y > 0))
                        indices.AddRange(new[] { faces[t] + start, faces[t + 1] + start, faces[t + 2] + start });
            }
            // Twelve boxes without an underside; through the missing underside of every third stands a peg.
            for (int i = 0; i < 12; i++) Add(Vector3.one, new Vector3(i * 1.5f, .5f, 0), true);
            for (int i = 0; i < 12; i += 3) Add(new Vector3(.2f, .4f, .2f), new Vector3(i * 1.5f, 0, 0), false);
            var repaired = CollisionOpenRepair.Repair(positions.ToArray(), indices.ToArray(), CollisionMeshBuilder.OpenMeshes.CloseHoles, 0);
            Assert.AreEqual(4, repaired.pieces.closed, "The pegs.");
            Assert.AreEqual(8, repaired.pieces.capped, repaired.reason);
            Assert.AreEqual(4, repaired.pieces.open);
            for (int t = 0; t < repaired.indices.Length; t += 3)
            {
                var corners = Enumerable.Range(0, 3).Select(k => repaired.positions[repaired.indices[t + k]]).ToArray();
                if (corners.All(c => Mathf.Abs(c.y) < 1e-6f)) Assert.AreNotEqual(0, Mathf.RoundToInt(corners.Min(c => c.x + .5f) / 1.5f) % 3, "No cap over a peg.");
            }
        }

        [Test]
        public void ACancelEndsTheRepairInsteadOfAMeshLeftOpen()
        {
            CollisionOpenRepair.ForgetRepairs();
            Wall(false, out var positions, out var indices);
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            foreach (var mode in new[] { CollisionMeshBuilder.OpenMeshes.CloseHoles, CollisionMeshBuilder.OpenMeshes.Remesh })
                Assert.Throws<System.OperationCanceledException>(() => CollisionOpenRepair.Repair(positions, indices, mode, .5f, cancel: cancel.Token));
            Assert.AreEqual(CollisionOpenRepair.Outcome.Capped, CollisionOpenRepair.Repair(positions, indices, CollisionMeshBuilder.OpenMeshes.CloseHoles, .5f).outcome);
        }

        [Test]
        public void ARemeshForASimplifiedColliderStaysWithinItsError()
        {
            Assert.AreEqual(100, CollisionOpenRepair.Needed(10, 0, .05f), "Half a cell off at most: cells of 0.1 for an error of 0.05.");
            Assert.AreEqual(100, CollisionOpenRepair.Needed(10, .5f, .05f), "The finer of the two needs.");
            Assert.AreEqual(128, CollisionOpenRepair.Needed(10, 0, 0));
        }

        [Test]
        public void TheSimplifiedColliderIsMadeFromTheClosedPiece()
        {
            Wall(false, out var positions, out var indices);
            var result = CollisionSimplifier.Simplify(positions, indices, CollisionSimplifier.Settings.Default);
            Assert.IsTrue(result.ok, result.error);
            Assert.AreEqual(1, result.repair.capped);
            Assert.IsTrue(CollisionCoacd.Closed(result.repairedIndices), "The fit is measured against the capped wall.");
            var left = CollisionSimplifier.Simplify(positions, indices,
                new CollisionSimplifier.Settings { maxError = CollisionSimplifier.DefaultMaxError, featureAngle = CollisionSimplifier.DefaultFeatureAngle,
                    openMeshes = CollisionMeshBuilder.OpenMeshes.Leave });
            Assert.AreEqual(1, left.repair.open);
            Assert.IsFalse(CollisionCoacd.Closed(left.repairedIndices));
        }

        static int[] Welded(Vector3[] positions, int[] indices)
        {
            CollisionCoacd.Weld(positions, indices, out _, out var faces);
            return faces;
        }
    }
}
