using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public sealed class ProbeCandidatesTests
    {
        private const float Tolerance = .12f;

        private static readonly Matrix4x4[] Worlds =
        {
            Matrix4x4.identity,
            Matrix4x4.TRS(new Vector3(10f, 1f, -5f), Quaternion.Euler(0f, 37f, 0f), Vector3.one),
        };

        [TestCaseSource(nameof(Worlds))]
        public void FreeRoomCornersGetLowAndHighProbes(Matrix4x4 world)
        {
            var (scene, candidates) = Generate(world);
            AssertNear(scene, candidates, new Vector3(.15f, .15f, .15f), ProbeCandidatePurpose.CornerLow);
            AssertNear(scene, candidates, new Vector3(.15f, 2.55f, .15f), ProbeCandidatePurpose.CornerHigh);
            AssertNear(scene, candidates, new Vector3(3.85f, .15f, 2.85f), ProbeCandidatePurpose.CornerLow);
            AssertNear(scene, candidates, new Vector3(3.85f, 2.55f, 2.85f), ProbeCandidatePurpose.CornerHigh);
        }

        // Level_Plan, 2026-12-17: corner probes stood on the outer face of a facade, under its cornices and by its window
        // pediments. A corner of a room has the room round it; by the outer face of a wall half the level directions meet nothing.
        [TestCaseSource(nameof(Worlds))]
        public void APlaceOnTheOuterFaceOfAWallIsNoCornerOfTheRoom(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.Rooms(world);
            var geometry = scene.Build();
            var axes = world.rotation;
            Assert.Less(ProbeCandidateGenerator.OpenSides(geometry, axes, scene.At(new Vector3(.15f, .15f, .15f))), ProbeCandidateGenerator.OutsideSides, "a floor corner of the room");
            Assert.Less(ProbeCandidateGenerator.OpenSides(geometry, axes, scene.At(new Vector3(3.85f, 2.55f, .15f))), ProbeCandidateGenerator.OutsideSides, "a ceiling corner of the room");
            Assert.GreaterOrEqual(ProbeCandidateGenerator.OpenSides(geometry, axes, scene.At(new Vector3(-.4f, 1.5f, 1.5f))), ProbeCandidateGenerator.OutsideSides, "by the outer face of the west wall");
        }

        [TestCaseSource(nameof(Worlds))]
        public void OpenCentreGetsNoCandidate(Matrix4x4 world)
        {
            var (scene, candidates) = Generate(world);
            var centre = scene.At(new Vector3(2.6f, 1.35f, 1.8f));
            Assert.IsFalse(Accepted(candidates).Any(candidate => (candidate.position - centre).magnitude < .6f));
        }

        [TestCaseSource(nameof(Worlds))]
        public void PortalGetsPairsOnBothSides(Matrix4x4 world)
        {
            // The 0.9 m door: one line in its middle (PortalOneLine), low and high on each side; a wide opening gets both jambs.
            foreach (var (oneLine, expected) in new[] { (new ProbeCandidateSettings().PortalOneLine, 4), (.5f, 8) })
            {
                var scene = ProbeTestGeometry.Rooms(world);
                var candidates = ProbeCandidateGenerator.Run(Space(scene, false), scene.Triangles, scene.Sources,
                    new ProbeCandidateSettings { PortalOneLine = oneLine }, CancellationToken.None);
                var portal = candidates.Where(candidate => candidate.portal >= 0).ToList();
                Assert.AreEqual(expected, portal.Count, expected == 4 ? "One line × low/high × two sides" : "Two jambs × low/high × two sides");
                foreach (var candidate in portal)
                {
                    Assert.AreEqual(ProbeCandidateStatus.Accepted, candidate.status, candidate.check);
                    var partner = candidates[candidate.pair];
                    Assert.AreEqual(candidate.purpose, partner.purpose);
                    Assert.AreNotEqual(candidate.zone, partner.zone);
                    if (expected == 4)
                        StringAssert.Contains(": middle,", candidate.reason);
                }
            }
        }

        // An opening's cells are looked for round its box alone: the same ones, in the same order, as in the whole grid, also in
        // a turned one and for a box that reaches past the grid.
        [TestCaseSource(nameof(Worlds))]
        public void AnOpeningsCellsAreThoseOfTheWholeGridInItsBox(Matrix4x4 world)
        {
            var space = Space(ProbeTestGeometry.Rooms(world), false);
            var grid = space.Grid;
            Assert.AreEqual(world == Matrix4x4.identity, grid.Aligned);
            var first = space.Portals[0];
            var past = new ProbeSpacePortal { zoneA = first.zoneA, zoneB = first.zoneB, localBounds = first.localBounds };
            past.localBounds.Encapsulate(grid.Origin - Vector3.one);
            foreach (var portal in space.Portals.Concat(space.ShellPortals).Append(past))
                foreach (bool closed in new[] { false, true })
                {
                    var box = portal.localBounds;
                    box.Expand(grid.CellSize * 2f);
                    var zones = closed ? space.ZoneBelow : space.ReachZone;
                    var whole = Enumerable.Range(0, grid.Count).Where(index => (closed ? space.Shell[index] : space.Has(index, ProbeCellStates.Portal))
                        && box.Contains(grid.ToLocal(grid.Center(index))) && (zones[index] == portal.zoneA || zones[index] == portal.zoneB)).ToList();
                    Assert.IsNotEmpty(whole);
                    CollectionAssert.AreEqual(whole, ProbeCandidateGenerator.PortalCells(space, portal, closed));
                }
        }

        // A ground plane beside the rooms is furniture by the rules and has no volume: the limit of cells was worked out from its
        // volume and held nothing, and a plane of hundreds of metres was measured in cells of 5 cm.
        [Test]
        public void AFlatMeshIsNotMeasuredAndAThinOneInFewCells()
        {
            var settings = new ProbeCandidateSettings();
            var corner = new Vector3(100f, 0f, 100f);
            var plane = new ProbeGeometrySource { group = "Ground", kind = ProbeGeometryClass.Furniture, groupExtents = corner };
            var triangle = new ProbeTriangle(-corner, new Vector3(-100f, 0f, 100f), corner, Vector3.up, 0, false);
            ProbeCandidateGenerator.MeasureFurniture(new[] { triangle }, new[] { plane }, settings, CancellationToken.None);
            Assert.AreEqual((0f, 0f), (plane.groupVolume, plane.groupSeatCover));
            Assert.IsFalse(ProbeCandidateGenerator.IsLarge(plane, settings));

            var fence = new Vector3(500f, 30f, 0f);
            float cell = ProbeCandidateGenerator.BodyCell(fence, settings);
            Assert.Less((fence.x / cell + 2f) * (fence.y / cell + 2f) * 2f, 8f * settings.FurnitureVolumeMaxCells);
            var sofa = new Vector3(2f, .9f, .8f);
            Assert.AreEqual(settings.FurnitureVolumeCell, ProbeCandidateGenerator.BodyCell(sofa, settings), "a piece of furniture keeps the fine cell");
        }

        // spec §6.1: a closed door gets pairs on both sides of its leaf; the side that is not analysed (room B) is rejected with a reason.
        [TestCaseSource(nameof(Worlds))]
        // The user's decision: a static door never opens, so for the light it is a wall; no pairs, one rejected record says why.
        public void StaticClosedDoorGetsNoPairs(Matrix4x4 world)
        {
            var (_, candidates) = Generate(world, closedDoor: true);
            var portal = candidates.Where(candidate => candidate.portal >= 0).ToList();
            Assert.AreEqual(1, portal.Count, string.Join("\n", portal.Select(candidate => $"#{candidate.portal} {candidate.purpose} {candidate.status} {candidate.position:F2} {candidate.reason} | {candidate.check}")));
            Assert.AreEqual(ProbeCandidateStatus.Rejected, portal[0].status);
            StringAssert.Contains("DoorLeaf", portal[0].reason);
        }

        [TestCaseSource(nameof(Worlds))]
        public void AcceptedCandidatesKeepClearanceAndStayReachable(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.Rooms(world);
            var space = Space(scene, false);
            var candidates = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None);
            var geometry = scene.Build();
            foreach (var candidate in Accepted(candidates))
            {
                Assert.IsTrue(space.Grid.TryCell(candidate.position, out int index) && space.Has(index, ProbeCellStates.Reachable), candidate.reason);
                Assert.IsTrue(geometry.Nearest(candidate.position, 5f, out var hit));
                Assert.GreaterOrEqual(hit.distance, .05f, candidate.reason);
            }
        }

        [TestCaseSource(nameof(Worlds))]
        public void AcceptedCandidatesKeepMinimumSpacing(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.Rooms(world);
            var settings = new ProbeCandidateSettings();
            var candidates = ProbeCandidateGenerator.Run(Space(scene, false), scene.Triangles, scene.Sources, settings, CancellationToken.None);
            var geometry = scene.Build();
            var accepted = Accepted(candidates).ToList();
            for (int i = 0; i < accepted.Count; i++)
            for (int j = i + 1; j < accepted.Count; j++)
            {
                if (accepted[i].zone != accepted[j].zone || !geometry.Visible(accepted[i].position, accepted[j].position))
                    continue;
                Assert.GreaterOrEqual((accepted[i].position - accepted[j].position).magnitude, settings.MinSpacing,
                    $"{accepted[i].reason} / {accepted[j].reason}");
            }
        }

        [TestCaseSource(nameof(Worlds))]
        public void OpeningClosedByColliderStillGetsPairOnReachableSide(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.Rooms(world);
            var colliders = ProbeTestGeometry.Rooms(world, closedDoor: true);
            var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, colliders.Triangles, new[] { "Area_A" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None);
            var portal = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None)
                .Where(candidate => candidate.portal >= 0).ToList();
            Assert.IsNotEmpty(portal);
            Assert.IsTrue(portal.All(candidate => candidate.reason.Contains("closed")));
            Assert.IsTrue(portal.Any(candidate => candidate.zone == "Area_A" && candidate.status == ProbeCandidateStatus.Accepted));
            Assert.IsTrue(portal.Where(candidate => candidate.zone == "Area_B").All(candidate => candidate.status == ProbeCandidateStatus.Rejected),
                "Room B is not reachable when only A is selected");
        }

        // The real scene's ProtrusionHigh inside a door leaf's BoxCollider: a room's probes were held to the seen geometry
        // alone. A collider the model does not show (an invisible block in a corner, a collider wider than its model) holds
        // no probe of the room, whichever stage put it there; without it the corner has its probes.
        [TestCaseSource(nameof(Worlds))]
        public void NoProbeOfARoomStandsInACollider(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.Rooms(world);
            var colliders = ProbeTestGeometry.Rooms(world);
            var min = new Vector3(0f, 0f, 0f);
            var max = new Vector3(.6f, 2.7f, .6f);
            colliders.Box(min, max, colliders.Source("Area_A", false, "InvisibleBlock", .6f, .6f));
            bool InBlock(ProbeCandidate candidate)
            {
                var local = world.inverse.MultiplyPoint3x4(candidate.position);
                return local.x > min.x - .05f && local.x < max.x + .05f && local.y > min.y - .05f && local.y < max.y + .05f
                    && local.z > min.z - .05f && local.z < max.z + .05f;
            }

            var open = ProbeCandidateGenerator.Run(Space(scene, false), scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None);
            Assert.IsTrue(open.Any(candidate => candidate.status == ProbeCandidateStatus.Accepted && InBlock(candidate)), "the corner without the block has probes");

            var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, colliders.Triangles, new[] { "Area_A" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None);
            var blocked = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None);
            var inside = blocked.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted && InBlock(candidate)).ToList();
            Assert.IsEmpty(inside, string.Join("\n", inside.Select(candidate => $"{candidate.purpose} {candidate.position:F2} {candidate.reason}")));
            Assert.IsTrue(blocked.Any(candidate => candidate.status == ProbeCandidateStatus.Accepted && candidate.zone == "Area_A"), "the room keeps its probes");
        }

        // A thing not baked into the lighting (a door that opens, a prop that moves) shapes no baked light: no probes of its own.
        [TestCaseSource(nameof(Worlds))]
        public void WardrobeThatMovesGetsNoProbesOfItsOwn(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.Rooms(world);
            scene.Sources.First(source => source.group == "Wardrobe").moves = true;
            var candidates = ProbeCandidateGenerator.Run(Space(scene, false), scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None);
            Assert.IsFalse(candidates.Any(candidate => candidate.reason.Contains("Wardrobe")));
        }

        [TestCaseSource(nameof(Worlds))]
        public void WardrobeGetsProbesTableOnLegsDoesNot(Matrix4x4 world)
        {
            var (scene, candidates) = Generate(world);
            Assert.IsTrue(candidates.Any(candidate => candidate.reason.Contains("Wardrobe")), "A closed 0.84 m³ wardrobe is large");
            Assert.IsFalse(candidates.Any(candidate => candidate.reason.Contains("Table")), "A table top on thin legs has little body");
            // 0.84 m³ of body; conservative rasterization adds about a cell on each face.
            Assert.That(scene.Sources.First(source => source.group == "Wardrobe").groupVolume, Is.InRange(.8f, 1.3f));
            Assert.Less(scene.Sources.First(source => source.group == "Table").groupVolume, .15f);
        }

        [TestCaseSource(nameof(Worlds))]
        public void WindowWithoutGlassIsAnOpeningWithSupportsOnTheRoomSide(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.Rooms(world, window: true);
            var space = Space(scene, false);
            var opening = space.Leaks.Single(leak => leak.opening);
            Assert.IsTrue(opening.window, "The sill is 1 m above the floor");
            Assert.AreEqual("Area_A", space.Zones[opening.roomZone].name);

            var candidates = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None);
            // A metre wide: one line in its middle, low and high, as a doorway of that width.
            AssertNear(scene, candidates, new Vector3(1.5f, 1.15f, .15f), ProbeCandidatePurpose.WindowLow, .15f);
            AssertNear(scene, candidates, new Vector3(1.5f, 1.85f, .15f), ProbeCandidatePurpose.WindowHigh, .15f);
            Assert.AreEqual(2, candidates.Count(IsWindow));
        }

        // A window wider than a doorway's one line keeps both its jambs; one so low that its two heights would stand a step
        // apart has one height, in its middle.
        [Test]
        public void AWideWindowKeepsBothJambsAndALowOneTakesOneHeight()
        {
            var scene = ProbeTestGeometry.Rooms(Matrix4x4.identity, window: true);
            var space = Space(scene, false);

            var wide = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings { PortalOneLine = .5f }, CancellationToken.None);
            Assert.AreEqual(4, wide.Count(IsWindow), "two jambs, low and high");
            AssertNear(scene, wide, new Vector3(1f, 1.15f, .15f), ProbeCandidatePurpose.WindowLow, .15f);
            AssertNear(scene, wide, new Vector3(2f, 1.85f, .15f), ProbeCandidatePurpose.WindowHigh, .15f);

            // The window's heights stand 0.7 m apart.
            var low = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings { OpeningOneHeight = 1f }, CancellationToken.None);
            Assert.AreEqual(1, low.Count(IsWindow), "one line, one height");
            AssertNear(scene, low, new Vector3(1.5f, 1.5f, .15f), ProbeCandidatePurpose.WindowLow, .15f);
        }

        private static bool IsWindow(ProbeCandidate candidate) =>
            candidate.purpose == ProbeCandidatePurpose.WindowLow || candidate.purpose == ProbeCandidatePurpose.WindowHigh;

        [Test]
        public void ADoorsLeafInAWallIsNoFurnitureToStandProbesRound()
        {
            // A static door's leaf: 0.9 m wide, 2.1 m tall, 6 cm deep, turned either way.
            Assert.IsTrue(ProbeCandidateGenerator.IsDoorPanel(new ProbeGeometrySource { groupExtents = new Vector3(.45f, 1.05f, .03f) }));
            Assert.IsTrue(ProbeCandidateGenerator.IsDoorPanel(new ProbeGeometrySource { groupExtents = new Vector3(.03f, 1.05f, .45f) }));
            // A wardrobe is deeper, a low panel is no door, a long partition is a wall of its own.
            Assert.IsFalse(ProbeCandidateGenerator.IsDoorPanel(new ProbeGeometrySource { groupExtents = new Vector3(.45f, 1.05f, .3f) }));
            Assert.IsFalse(ProbeCandidateGenerator.IsDoorPanel(new ProbeGeometrySource { groupExtents = new Vector3(.45f, .5f, .03f) }));
            Assert.IsFalse(ProbeCandidateGenerator.IsDoorPanel(new ProbeGeometrySource { groupExtents = new Vector3(2.5f, 1.05f, .03f) }));
        }

        // The user's decision of 2026-12-16: a window whose glass never breaks or opens is a wall and gets no probes; a pane
        // that opens in play keeps the probes on its jambs.
        [TestCase(false)]
        [TestCase(true)]
        public void AGlazedWindowGetsProbesOnlyWhenItsPaneOpens(bool opens)
        {
            var scene = ProbeTestGeometry.Rooms(Matrix4x4.identity, window: true);
            scene.Sources.Add(new ProbeGeometrySource { path = "Pane", area = "Area_A", group = "Pane", groupSize = 1f, groupThickness = .02f, kind = ProbeGeometryClass.Glass, opens = opens });
            scene.Box(new Vector3(1f, 1f, -.06f), new Vector3(2f, 2f, -.02f), scene.Sources.Count - 1);
            var space = Space(scene, false);
            Assert.AreEqual(1, space.Glazed.Count, "The pane in the wall's hole is a glazed window");
            Assert.AreEqual(opens, ProbeCandidateGenerator.PaneOpens(space.Glazed[0], scene.Build(), scene.Sources));

            var candidates = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None);
            bool atWindow = candidates.Any(candidate => candidate.purpose == ProbeCandidatePurpose.WindowLow || candidate.purpose == ProbeCandidatePurpose.WindowHigh);
            Assert.AreEqual(opens, atWindow);
        }

        // Level_Plan, 2026-12-17: a facade's windows stood full of probes, at the corners of each reveal, on the frames and the
        // trim as if they were furniture, at the edges of the jambs. A window is no corner of the room and no furniture.
        [Test]
        public void AWindowsRevealFrameAndJambsGetNoProbesOfTheirOwn()
        {
            var scene = ProbeTestGeometry.Rooms(Matrix4x4.identity, window: true);
            var space = Space(scene, false);
            ProbeCandidate At(ProbeCandidatePurpose purpose, float x, float y, float z) =>
                new ProbeCandidate { position = new Vector3(x, y, z), found = new Vector3(x, y, z), zone = "Area_A", purpose = purpose, reason = "test" };
            var sill = At(ProbeCandidatePurpose.CornerLow, 1.5f, 1.15f, -.05f);
            var frame = At(ProbeCandidatePurpose.FurnitureTop, 1.5f, 2.3f, .05f);
            var jamb = At(ProbeCandidatePurpose.ProtrusionLow, 1f, .15f, .15f);
            var desk = At(ProbeCandidatePurpose.FurnitureTop, 1.5f, .9f, .6f);
            var corner = At(ProbeCandidatePurpose.CornerLow, .15f, .15f, .15f);
            var beside = At(ProbeCandidatePurpose.CornerHigh, 3f, 2.55f, .15f);
            var own = At(ProbeCandidatePurpose.WindowLow, 1f, 1.15f, .15f);
            var candidates = new List<ProbeCandidate> { sill, frame, jamb, desk, corner, beside, own };
            ProbeCandidateGenerator.LeaveWindowsToTheirOwnProbes(space, scene.Build(), new ProbeCandidateSettings(), candidates);

            foreach (var gone in new[] { sill, frame, jamb })
            {
                Assert.AreEqual(ProbeCandidateStatus.Rejected, gone.status, gone.purpose.ToString());
                Assert.AreEqual(ProbeCandidateGenerator.InWindow, gone.check);
            }
            Assert.AreNotEqual(ProbeCandidateStatus.Rejected, desk.status, "a desk under the sill stands in the room");
            Assert.AreNotEqual(ProbeCandidateStatus.Rejected, corner.status, "the room's own corner");
            Assert.AreNotEqual(ProbeCandidateStatus.Rejected, beside.status, "the ceiling's corner a metre from the window");
            Assert.AreNotEqual(ProbeCandidateStatus.Rejected, own.status, "the window's own probe on its jamb");

            // And in the whole run: nothing but the window's own probes stands at it.
            var all = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None);
            Assert.IsFalse(Accepted(all).Any(candidate => (candidate.purpose == ProbeCandidatePurpose.CornerLow || candidate.purpose == ProbeCandidatePurpose.CornerHigh)
                && candidate.position.x > 1f && candidate.position.x < 2f && candidate.position.y > 1f && candidate.position.y < 2f && candidate.position.z < .1f));
        }

        // A through window: the light on its outer face is the street's, so the room's jamb probes get partners outside the wall.
        [TestCaseSource(nameof(Worlds))]
        public void WindowWithoutGlassGetsProbesOnItsOuterFaceToo(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.Rooms(world, window: true);
            var candidates = ProbeCandidateGenerator.Run(Space(scene, false), scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None);
            AssertNear(scene, candidates, new Vector3(1.5f, 1.15f, -.35f), ProbeCandidatePurpose.WindowOutsideLow, .15f);
            AssertNear(scene, candidates, new Vector3(1.5f, 1.85f, -.35f), ProbeCandidatePurpose.WindowOutsideHigh, .15f);
            foreach (var outside in Accepted(candidates).Where(candidate => ProbeCandidateGenerator.IsOutside(candidate.purpose)))
            {
                Assert.IsNull(outside.zone, "Outside the rooms");
                Assert.AreEqual("Area_A", outside.sourceRoom);
                Assert.AreEqual(candidates[outside.pair].found, outside.sourceRoomPoint);
                Assert.That(candidates[outside.pair].purpose, Is.EqualTo(ProbeCandidatePurpose.WindowLow).Or.EqualTo(ProbeCandidatePurpose.WindowHigh));
                Assert.AreEqual(candidates.IndexOf(outside), candidates[outside.pair].pair);
            }
        }

        // A leaf of a door that opens in play (a network door, ProbeGeometrySource.opens): the opening stays an opening for the light.
        [TestCaseSource(nameof(Worlds))]
        public void MovingDoorLeafLeavesPairsOnBothSides(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.Rooms(world, closedDoor: true);
            var leaf = scene.Sources.First(source => source.group == "DoorLeaf");
            leaf.moves = true;
            leaf.opens = true;
            var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A", "Area_B" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None);
            var portal = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None)
                .Where(candidate => candidate.portal >= 0).ToList();
            var accepted = portal.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).ToList();
            Assert.IsTrue(accepted.Any(candidate => candidate.zone == "Area_A") && accepted.Any(candidate => candidate.zone == "Area_B"),
                string.Join("\n", portal.Select(candidate => $"{candidate.zone} {candidate.purpose} {candidate.status} {candidate.reason} | {candidate.check}")));
            Assert.IsFalse(portal.Any(candidate => candidate.reason.Contains("closed by the leaf")));
        }

        // The user (2026-12-14): "not every door opens, no probes there". A leaf not baked into the lighting that is no moving
        // object of the rules never opens: its doorway is a wall for the probes, as a static door's.
        [TestCaseSource(nameof(Worlds))]
        public void ADoorThatNeverOpensGetsNoPairsBakedOrNot(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.Rooms(world, closedDoor: true);
            var leaf = scene.Sources.First(source => source.group == "DoorLeaf");
            leaf.moves = true;
            leaf.opens = false;
            var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A", "Area_B" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None);
            var portal = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None)
                .Where(candidate => candidate.portal >= 0).ToList();
            Assert.IsTrue(portal.Any(candidate => candidate.reason.Contains("closed by the leaf")));
            Assert.IsFalse(portal.Any(candidate => candidate.status == ProbeCandidateStatus.Accepted),
                string.Join("\n", portal.Select(candidate => $"{candidate.zone} {candidate.purpose} {candidate.status} {candidate.reason}")));
        }

        // An empty frame round a doorway (a static model, its box round the opening's middle) closes nothing: no leaf crosses
        // the opening, so its pairs stay.
        [TestCaseSource(nameof(Worlds))]
        public void AnEmptyDoorFrameLeavesTheDoorwayItsPairs(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.Rooms(world);
            int frame = scene.Source("Area_A", false, "DoorFrame", 2.1f, .24f);
            scene.Box(new Vector3(1.5f, 0f, 2.98f), new Vector3(1.56f, 2.1f, 3.22f), frame);
            scene.Box(new Vector3(2.34f, 0f, 2.98f), new Vector3(2.4f, 2.1f, 3.22f), frame);
            scene.Box(new Vector3(1.56f, 2.04f, 2.98f), new Vector3(2.34f, 2.1f, 3.22f), frame);
            var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A", "Area_B" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None);
            var portal = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None)
                .Where(candidate => candidate.portal >= 0).ToList();
            Assert.IsFalse(portal.Any(candidate => candidate.reason.Contains("closed by the leaf")),
                string.Join("\n", portal.Select(candidate => $"{candidate.zone} {candidate.purpose} {candidate.status} {candidate.reason}")));
            Assert.IsTrue(portal.Any(candidate => candidate.status == ProbeCandidateStatus.Accepted && candidate.zone == "Area_A"));
            Assert.IsTrue(portal.Any(candidate => candidate.status == ProbeCandidateStatus.Accepted && candidate.zone == "Area_B"));
        }

        // A static post in the middle of a doorway crosses its middle line, not its width: the passages on either side of it
        // stay one open doorway with its pairs.
        [TestCaseSource(nameof(Worlds))]
        public void APostInTheMiddleOfADoorwayDoesNotCloseIt(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.Rooms(world);
            int post = scene.Source("Area_A", false, "DoorPost", 2.1f, .06f);
            scene.Box(new Vector3(1.92f, 0f, 3.02f), new Vector3(1.98f, 2.1f, 3.18f), post);
            var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A", "Area_B" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None);
            var portal = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None)
                .Where(candidate => candidate.portal >= 0).ToList();
            Assert.IsFalse(portal.Any(candidate => candidate.reason.Contains("closed by the leaf")),
                string.Join("\n", portal.Select(candidate => $"{candidate.zone} {candidate.purpose} {candidate.status} {candidate.reason}")));
            Assert.IsTrue(portal.Any(candidate => candidate.status == ProbeCandidateStatus.Accepted));
        }

        // What a doorway's rays hit closes it only at a leaf's size: a door leaf or each leaf of a double door, never a sofa or a
        // chair standing in front of it, which keeps its furniture probes.
        [Test]
        public void OnlyALeafSizedPartClosesADoorway()
        {
            const float width = 1.1f, height = 2.1f;
            Assert.IsTrue(ProbeCandidateGenerator.ClosesOpening(new Bounds(Vector3.zero, new Vector3(1f, 2.05f, .05f)), width, height), "a leaf");
            Assert.IsTrue(ProbeCandidateGenerator.ClosesOpening(new Bounds(Vector3.zero, new Vector3(.5f, 2f, .05f)), width, height), "half of a double door");
            Assert.IsFalse(ProbeCandidateGenerator.ClosesOpening(new Bounds(Vector3.zero, new Vector3(.9f, .8f, .9f)), width, height), "a sofa's end in front");
            Assert.IsFalse(ProbeCandidateGenerator.ClosesOpening(new Bounds(Vector3.zero, new Vector3(2f, .8f, .9f)), width, height), "a sofa across it");
            // Beside a closed door (its plane at 0 along the normal), a leaf is a panel in the opening's plane; a wardrobe of a
            // leaf's height is deeper, a shallow cabinet in front of the doorway is thin but off the plane.
            Assert.IsTrue(ProbeCandidateGenerator.Thin(-.025f, .025f), "a leaf");
            Assert.IsFalse(ProbeCandidateGenerator.Thin(-.3f, .3f), "a wardrobe");
            Assert.IsTrue(ProbeCandidateGenerator.InPlane(-.005f, .045f, 0f), "a leaf");
            Assert.IsTrue(ProbeCandidateGenerator.InPlane(.095f, .145f, 0f), "a leaf on a wall's face");
            Assert.IsFalse(ProbeCandidateGenerator.InPlane(-.5f, -.3f, 0f), "a shallow cabinet");
        }

        // A door's model filed as architecture (Level_Plan's Door_09_Static is furniture in one room, architecture in another)
        // closes its doorway as a leaf all the same, and a leaf that closes a doorway gets no furniture probes of its own.
        [TestCaseSource(nameof(Worlds))]
        public void ALeafOfAnyClassClosesItsDoorwayAndGetsNoFurnitureProbes(Matrix4x4 world)
        {
            foreach (var kind in new[] { ProbeGeometryClass.Furniture, ProbeGeometryClass.Architecture })
            {
                var scene = ProbeTestGeometry.Rooms(world, closedDoor: true);
                var leaf = scene.Sources.First(source => source.group == "DoorLeaf");
                leaf.kind = kind;
                leaf.architecture = kind == ProbeGeometryClass.Architecture;
                leaf.opens = false;
                var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A", "Area_B" }, scene.WorldBounds(.3f),
                    ProbeSpaceSettings.Prone(), CancellationToken.None);
                var candidates = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None);
                var portal = candidates.Where(candidate => candidate.portal >= 0).ToList();
                // As architecture the leaf may seal the doorway for the voxels already: then there is no opening to close.
                Assert.IsTrue(portal.Any(candidate => candidate.reason.Contains("closed by the leaf DoorLeaf")) || kind == ProbeGeometryClass.Architecture && portal.Count == 0,
                    kind + "\n" + string.Join("\n", portal.Select(candidate => $"{candidate.zone} {candidate.purpose} {candidate.status} {candidate.reason}")));
                Assert.IsFalse(portal.Any(candidate => candidate.status == ProbeCandidateStatus.Accepted), kind.ToString());
                Assert.IsFalse(candidates.Any(candidate => candidate.reason != null && candidate.reason.Contains("object DoorLeaf")), kind.ToString());
            }
        }

        // Two probes are two places only across the shell, large furniture that stays and glass while it isolates: what opens
        // or moves is not baked.
        [Test]
        public void WhatOpensOrMovesDoesNotMakeTwoPlacesNorGlassThatLetsTheLightThrough()
        {
            var sources = new List<ProbeGeometrySource>
            {
                new ProbeGeometrySource { group = "Wall", kind = ProbeGeometryClass.Architecture },
                new ProbeGeometrySource { group = "Reception", kind = ProbeGeometryClass.Glass },
                new ProbeGeometrySource { group = "Door", kind = ProbeGeometryClass.Architecture, opens = true },
                new ProbeGeometrySource { group = "Shutter", kind = ProbeGeometryClass.Architecture, moves = true },
                // The shell not baked into the lightmaps never moves: a wall all the same.
                new ProbeGeometrySource { group = "Partition", kind = ProbeGeometryClass.Architecture, architecture = true, moves = true },
                // A wardrobe (tall furniture) is a wall; a stool is not, nor a wardrobe that opens.
                new ProbeGeometrySource { group = "Wardrobe", kind = ProbeGeometryClass.Furniture, groupExtents = new Vector3(.6f, 1f, .3f), groupVolume = 1.44f },
                new ProbeGeometrySource { group = "Stool", kind = ProbeGeometryClass.Furniture, groupExtents = new Vector3(.2f, .05f, .2f), groupVolume = .016f },
                new ProbeGeometrySource { group = "SlidingWardrobe", kind = ProbeGeometryClass.Furniture, groupExtents = new Vector3(.6f, 1f, .3f), groupVolume = 1.44f, opens = true },
            };
            var walls = ProbeCandidateGenerator.SpacingWallFilter(sources, new ProbeCandidateSettings());
            CollectionAssert.AreEqual(new[] { true, true, false, false, true, true, false, false }, Enumerable.Range(0, sources.Count).Select(walls.Accepts).ToArray());
            var clear = ProbeCandidateGenerator.SpacingWallFilter(sources, new ProbeCandidateSettings { GlassIsolates = false });
            CollectionAssert.AreEqual(new[] { true, false, false, false, true, true, false, false }, Enumerable.Range(0, sources.Count).Select(clear.Accepts).ToArray());
        }

        // A doorway into covered floor filed under no room (a wing without zones): probes on the room's side, and the exit is reported.
        [TestCaseSource(nameof(Worlds))]
        public void DoorIntoAPartWithoutRoomsGetsTheRoomSideAndIsReported(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.Rooms(world);
            scene.Sources.First(source => source.group == "ShellB").area = null;
            var space = Space(scene, false);
            Assert.AreEqual(1, space.Exits.Count, "One doorway into the part without a zone");
            Assert.AreEqual("Area_A", space.Zones[space.Exits[0].zoneA].name);

            var portal = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None)
                .Where(candidate => candidate.portal >= 0).ToList();
            Assert.IsNotEmpty(portal);
            Assert.IsTrue(portal.All(candidate => candidate.zone == "Area_A" && candidate.pair < 0 && candidate.reason.Contains("no room")),
                string.Join("\n", portal.Select(candidate => $"{candidate.zone} {candidate.status} {candidate.reason}")));
            Assert.IsTrue(portal.Any(candidate => candidate.status == ProbeCandidateStatus.Accepted));
        }

        // The reachable volume of a stairwell runs on up under the next flight; a probe of the room stays inside its walls' box.
        [TestCaseSource(nameof(Worlds))]
        public void ProbeOutsideTheBoxOfItsRoomIsOutOfIt(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.Rooms(world);
            var space = Space(scene, false);
            var settings = new ProbeCandidateSettings();
            Assert.IsNull(ProbeCandidateGenerator.OutsideRoomBox(space, new ProbeCandidate { zone = "Area_A", position = scene.At(new Vector3(2f, 2.55f, 1.5f)) }, settings));
            Assert.IsNotNull(ProbeCandidateGenerator.OutsideRoomBox(space, new ProbeCandidate { zone = "Area_A", position = scene.At(new Vector3(2f, 5f, 1.5f)) }, settings));
            Assert.IsNull(ProbeCandidateGenerator.OutsideRoomBox(space, new ProbeCandidate { zone = null, position = scene.At(new Vector3(2f, 5f, 1.5f)) }, settings));
        }

        [TestCaseSource(nameof(Worlds))]
        public void ChairGetsNoProbesOfItsOwn(Matrix4x4 world)
        {
            var (_, candidates) = Generate(world, chair: true);
            Assert.IsFalse(candidates.Any(candidate => candidate.reason != null && candidate.reason.Contains("Chair")), "A chair is only an obstacle");
        }

        [TestCaseSource(nameof(Worlds))]
        public void WardrobeAgainstWallKeepsOnlyReachableCorners(Matrix4x4 world)
        {
            var (scene, candidates) = Generate(world);
            AssertNear(scene, candidates, new Vector3(3.05f, 2.15f, 1f), ProbeCandidatePurpose.FurnitureTop);
            // Over the wardrobe the gap behind it opens up to the ceiling: the back corner stays there, at the offset from the wall.
            AssertNear(scene, candidates, new Vector3(3.05f, 2.15f, .15f), ProbeCandidatePurpose.FurnitureTop);
            // The 0.25 m gap between the wardrobe back and the wall, below the wardrobe top, is not reachable.
            var gap = new Bounds(new Vector3(3.55f, 1f, .12f), new Vector3(.6f, 2f, .24f));
            var inverse = world.inverse;
            Assert.IsFalse(Accepted(candidates).Any(candidate => gap.Contains(inverse.MultiplyPoint3x4(candidate.position))), "A probe in the gap behind the wardrobe");
        }

        [TestCaseSource(nameof(Worlds))]
        public void PierGetsProbesAtItsConvexCorners(Matrix4x4 world)
        {
            var (scene, candidates) = Generate(world, pier: true);
            AssertNear(scene, candidates, new Vector3(.51f, .15f, .89f), ProbeCandidatePurpose.ProtrusionLow, .15f);
            AssertNear(scene, candidates, new Vector3(.51f, 2.55f, .89f), ProbeCandidatePurpose.ProtrusionHigh, .15f);
            AssertNear(scene, candidates, new Vector3(.51f, .15f, 1.51f), ProbeCandidatePurpose.ProtrusionLow, .15f);
        }

        [TestCaseSource(nameof(Worlds))]
        public void FrameArmchairGetsProbesChairAndTableDoNot(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.Rooms(world, armchair: true);
            var candidates = ProbeCandidateGenerator.Run(Space(scene, false), scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None);
            var armchair = scene.Sources.First(source => source.group == "FrameArmchair");
            var table = scene.Sources.First(source => source.group == "Table");
            Assert.Less(armchair.groupVolume, .55f * 8f * armchair.groupExtents.x * armchair.groupExtents.y * armchair.groupExtents.z, "Its box is mostly air");
            Assert.Greater(armchair.groupSeatCover, .8f, "The seat covers its plan");
            Assert.Less(table.groupSeatCover, .3f, "At seat height a table has only its legs");
            Assert.IsTrue(ProbeCandidateGenerator.IsArmchair(armchair, new ProbeCandidateSettings()));
            Assert.IsTrue(Accepted(candidates).Any(candidate => candidate.reason != null && candidate.reason.Contains("FrameArmchair")));
            Assert.IsFalse(candidates.Any(candidate => candidate.reason != null && candidate.reason.Contains("Table")));
        }

        [TestCaseSource(nameof(Worlds))]
        public void NoFloorCornerInTheGapUnderACabinetOnLegs(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.Rooms(world, table: false, raisedCabinet: true);
            var candidates = ProbeCandidateGenerator.Run(Space(scene, false), scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None);
            var inverse = world.inverse;
            var under = new Bounds(new Vector3(.9f, .275f, .3f), new Vector3(1.8f, .55f, .6f));
            string all = string.Join("\n", candidates.Where(candidate => candidate.purpose == ProbeCandidatePurpose.CornerLow)
                .Select(candidate => $"{candidate.status} {inverse.MultiplyPoint3x4(candidate.position):F2} {candidate.check} | {candidate.reason}"));
            Assert.IsFalse(Accepted(candidates).Any(candidate => under.Contains(inverse.MultiplyPoint3x4(candidate.position))), all);
            // The cabinet's own outer corners stay; the room's other floor corners too.
            AssertNear(scene, candidates, new Vector3(3.85f, .15f, 2.85f), ProbeCandidatePurpose.CornerLow, .2f);
        }

        [TestCaseSource(nameof(Worlds))]
        public void CorridorsJoinedWithoutJambsGetPairsAtTheJoint(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.Corridors(world);
            var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A" }, scene.WorldBounds(.3f), ProbeSpaceSettings.Prone(), CancellationToken.None);
            Assert.AreEqual(1, space.Portals.Count, "The zone boundary is a portal");
            var candidates = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None);
            var inverse = world.inverse;
            var pairs = candidates.Where(candidate => candidate.purpose == ProbeCandidatePurpose.PortalLow || candidate.purpose == ProbeCandidatePurpose.PortalHigh).ToList();
            string all = string.Join("\n", pairs.Select(candidate => $"{candidate.purpose} {candidate.status} {inverse.MultiplyPoint3x4(candidate.position):F2} {candidate.check}"));
            // Both sides by both walls, low and high: the side walls run on, so each stands off the wall as well as off the joint.
            foreach (string zone in new[] { "Area_A", "Area_B" })
                Assert.AreEqual(4, pairs.Count(candidate => candidate.zone == zone && candidate.status != ProbeCandidateStatus.Rejected), $"{zone}\n{all}");
            Assert.IsTrue(pairs.Where(candidate => candidate.status != ProbeCandidateStatus.Rejected)
                .All(candidate => inverse.MultiplyPoint3x4(candidate.position).x is >= .14f and <= 1.86f), all);
        }

        [TestCaseSource(nameof(Worlds))]
        public void BenchAtTheFootOfABedSharesItsOutline(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.Rooms(world, table: false, bedAndBench: true);
            var candidates = ProbeCandidateGenerator.Run(Space(scene, false), scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None);
            var inverse = world.inverse;
            var joint = candidates.Where(candidate => candidate.check != null && candidate.check.StartsWith("Joint")).ToList();
            string all = string.Join("\n", candidates.Where(candidate => candidate.reason != null && (candidate.reason.Contains("Bed") || candidate.reason.Contains("Bench")))
                .Select(candidate => $"{candidate.purpose} {candidate.status} {inverse.MultiplyPoint3x4(candidate.position):F2} {candidate.check} | {candidate.reason}"));

            // The bench's back corners lean against the bed, the bed's floor corners at its foot stand by the bench: joints.
            // Floor probes stand an offset above the floor cell's top, about 0.2 m.
            foreach (var local in new[] { new Vector3(1.05f, .6f, 1.55f), new Vector3(2.95f, .6f, 1.55f), new Vector3(1.05f, .2f, 1.25f), new Vector3(2.95f, .2f, 1.25f) })
                Assert.IsTrue(joint.Any(candidate => (inverse.MultiplyPoint3x4(candidate.position) - local).magnitude < .06f), $"No joint at {local}\n{all}");
            // The bed's top over the bench and the bench's front stay: outer corners of the pair.
            Assert.IsFalse(joint.Any(candidate => candidate.purpose == ProbeCandidatePurpose.FurnitureTop && candidate.reason.Contains("Bed")), all);
            AssertNear(scene, candidates, new Vector3(1.05f, .85f, 1.25f), ProbeCandidatePurpose.FurnitureTop);
            AssertNear(scene, candidates, new Vector3(1.05f, .6f, .75f), ProbeCandidatePurpose.FurnitureTop);
            AssertNear(scene, candidates, new Vector3(1.05f, .2f, .75f), ProbeCandidatePurpose.FurnitureLow);
        }

        [TestCaseSource(nameof(Worlds))]
        public void SmallItemsGetNoProbesOfTheirOwn(Matrix4x4 world)
        {
            var (_, candidates) = Generate(world);
            Assert.IsFalse(candidates.Any(candidate => candidate.reason != null && candidate.reason.Contains("Cup")));
        }

        [Test]
        public void SameInputGivesSameCandidates()
        {
            var first = Generate(Matrix4x4.identity).candidates.Select(candidate => candidate.position).ToList();
            var second = Generate(Matrix4x4.identity).candidates.Select(candidate => candidate.position).ToList();
            CollectionAssert.AreEqual(first, second);
        }

        private static IEnumerable<ProbeCandidate> Accepted(List<ProbeCandidate> candidates) =>
            candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted);

        private static void AssertNear(ProbeTestGeometry scene, List<ProbeCandidate> candidates, Vector3 local, ProbeCandidatePurpose purpose, float tolerance = Tolerance)
        {
            var target = scene.At(local);
            var closest = Accepted(candidates).Where(candidate => candidate.purpose == purpose)
                .OrderBy(candidate => (candidate.position - target).sqrMagnitude).FirstOrDefault();
            Assert.IsNotNull(closest, $"No accepted {purpose} candidate. All of that purpose:\n" + string.Join("\n",
                candidates.Select(candidate => $"{candidate.purpose} {candidate.status} {candidate.position:F3} {candidate.check} | {candidate.reason}")));
            Assert.Less((closest.position - target).magnitude, tolerance, $"{purpose} near {local}: closest at {(closest.position - target).magnitude:0.000} m ({closest.reason})");
        }

        private static (ProbeTestGeometry scene, List<ProbeCandidate> candidates) Generate(Matrix4x4 world, bool closedDoor = false, bool pier = false, bool chair = false)
        {
            var scene = ProbeTestGeometry.Rooms(world, closedDoor: closedDoor, pier: pier, chair: chair);
            var candidates = ProbeCandidateGenerator.Run(Space(scene, closedDoor), scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None);
            return (scene, candidates);
        }

        private static ProbeSpaceAnalysis Space(ProbeTestGeometry scene, bool closedDoor) =>
            ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A" }, scene.WorldBounds(.3f), ProbeSpaceSettings.Prone(), CancellationToken.None);

        private static ProbeSpaceLeak Light(float along, float bottom, float width, float height, int room = 0, float depth = 0f, bool glazed = false) => new ProbeSpaceLeak
        {
            opening = true, window = bottom > .3f, glazed = glazed, roomZone = room, inward = Vector3.forward, along = Vector3.right,
            center = new Vector3(along, bottom + height * .5f, depth), width = width, bottom = bottom, top = bottom + height,
            bounds = new Bounds(new Vector3(along, bottom + height * .5f, depth), new Vector3(width, height, .1f)), cells = 1,
        };

        // A window of two sashes beside a mullion with a transom light over them is one opening for the light, with one set of
        // jamb probes: read as three, a real level's window held 16 probes.
        [Test]
        public void TheLightsOfOneWindowAreOneOpening()
        {
            var whole = ProbeCandidateGenerator.WholeOpenings(new[]
            {
                Light(-.4f, 1f, .64f, 1.12f), Light(.36f, 1f, .56f, 1.12f), Light(-.04f, 2.28f, 1.36f, .48f),
            });
            Assert.AreEqual(1, whole.Count, "Two sashes and the transom light over them are one window");
            Assert.AreEqual(1.36f, whole[0].width, 1e-4f);
            Assert.AreEqual(1f, whole[0].bottom, 1e-4f);
            Assert.AreEqual(2.76f, whole[0].top, 1e-4f);
            Assert.AreEqual(-.04f, whole[0].center.x, 1e-4f);
            Assert.IsTrue(whole[0].window);
            // In any order, and with the frame read once more as a whole round them.
            var lights = new[] { Light(-.04f, 2.28f, 1.36f, .48f), Light(-.04f, 1.84f, 1.44f, 1.92f - .08f), Light(.36f, 1f, .56f, 1.12f), Light(-.4f, 1f, .64f, 1.12f) };
            lights[1].bottom = .96f;
            lights[1].top = 2.88f;
            Assert.AreEqual(1, ProbeCandidateGenerator.WholeOpenings(lights).Count, "The transom light first, the frame as a whole among them");
            Assert.AreEqual(1, ProbeCandidateGenerator.WholeOpenings(new[] { Light(-.7f, 1f, .6f, 1.2f), Light(0f, 1f, .6f, 1.2f), Light(.7f, 1f, .6f, 1.2f) }).Count, "Three sashes in a row");
        }

        [Test]
        public void WindowsApartStayApart()
        {
            Assert.AreEqual(2, ProbeCandidateGenerator.WholeOpenings(new[] { Light(0f, 1f, .6f, 1.2f), Light(1.2f, 1f, .6f, 1.2f) }).Count, "A pier between two windows");
            Assert.AreEqual(2, ProbeCandidateGenerator.WholeOpenings(new[] { Light(0f, 1f, .6f, 1.2f), Light(0f, 3.6f, .6f, 1.2f) }).Count, "The window of the storey above");
            Assert.AreEqual(2, ProbeCandidateGenerator.WholeOpenings(new[] { Light(0f, 1f, .6f, 1.2f), Light(.7f, 1f, .6f, 1.2f, room: 1) }).Count, "Another room's window");
            // A row of basement windows of different sizes, a narrow pier between each two: no rectangle together.
            Assert.AreEqual(4, ProbeCandidateGenerator.WholeOpenings(new[]
            {
                Light(0f, 1f, 1.2f, .4f), Light(1.5f, .5f, 1.52f, 1.52f), Light(3f, 1f, 1.12f, .72f), Light(4.25f, 1f, 1.12f, .72f + .4f),
            }).Count, "Windows of different heights in a row");
            // The same sill, each lintel a cell higher than the last: three windows, as a real level's basement row.
            Assert.AreEqual(3, ProbeCandidateGenerator.WholeOpenings(new[]
            {
                Light(0f, 1.24f, 1.44f, .56f), Light(1.5f, 1.24f, 1.28f, .64f), Light(2.8f, 1.24f, 1.04f, .72f),
            }).Count, "Lintels a cell out of line");
            Assert.AreEqual(2, ProbeCandidateGenerator.WholeOpenings(new[] { Light(0f, 1f, .6f, 1.2f), Light(.7f, 1f, .6f, 1.2f, depth: 1f) }).Count, "A window in another wall");
        }

        // A light with no glass beside a glazed one stays an opening of its own: its outer probe is not looked for through
        // the other's pane.
        [Test]
        public void AnOpenLightIsNotJoinedToAGlazedOne()
        {
            Assert.AreEqual(2, ProbeCandidateGenerator.WholeOpenings(new[] { Light(0f, 1f, .6f, 1.2f, glazed: true), Light(.7f, 1f, .6f, 1.2f) }).Count);
            var glazed = ProbeCandidateGenerator.WholeOpenings(new[] { Light(0f, 1f, .6f, 1.2f, glazed: true), Light(.7f, 1f, .6f, 1.2f, glazed: true) });
            Assert.AreEqual(1, glazed.Count);
            Assert.IsTrue(glazed[0].glazed);
        }

        // Lights each a little deeper than the last do not add up to one window across planes, in either order.
        [Test]
        public void LightsSteppingOutOfThePlaneAreNotOneWindow()
        {
            var lights = new[] { Light(0f, 1f, 1f, 1.2f), Light(1.375f, 1f, 1.5f, 1.2f, depth: .1875f), Light(3.25f, 1f, 2f, 1.2f, depth: .375f) };
            Assert.AreEqual(2, ProbeCandidateGenerator.WholeOpenings(lights).Count);
            Assert.AreEqual(2, ProbeCandidateGenerator.WholeOpenings(lights.Reverse().ToArray()).Count);
        }

        // Each light's frame is read from its own cells and can be turned a little from its neighbour's.
        [Test]
        public void TwoLightsAreOneWindowInEitherOrder()
        {
            var straight = Light(0f, 1f, 1f, 1.2f);
            var turned = Light(1.1f, 1f, 1f, 1.2f);
            turned.inward = new Vector3(.28f, 0f, .96f);
            turned.along = new Vector3(.96f, 0f, -.28f);
            Assert.AreEqual(ProbeCandidateGenerator.OneWindow(straight, turned), ProbeCandidateGenerator.OneWindow(turned, straight));
        }
    }
}
