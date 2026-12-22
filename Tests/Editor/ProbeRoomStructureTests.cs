using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // A room's probes from the structure of its air (ProbeRoomStructure): the room's corners as the outline's vertices, low and
    // high, every probe of the room inside it.
    public sealed class ProbeRoomStructureTests
    {
        private static readonly Matrix4x4[] Worlds =
        {
            Matrix4x4.identity,
            Matrix4x4.TRS(new Vector3(10f, 1f, -5f), Quaternion.Euler(0f, 37f, 0f), Vector3.one),
        };

        [TestCaseSource(nameof(Worlds))]
        public void ARoomsCornersAreTheVerticesOfItsAir(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.TwoRooms(world);
            var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None);
            var geometry = scene.Build();
            ProbeCandidateGenerator.MeasureFurniture(scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None);
            var notes = new System.Collections.Generic.List<string>();
            var candidates = ProbeRoomStructure.Place(space, scene.Triangles, geometry, scene.Sources, new ProbeCandidateSettings(), null, null, null, notes,
                CancellationToken.None);
            var own = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted && candidate.zone == "Area_A").ToList();
            var inverse = world.inverse;
            var local = own.Select(candidate => inverse.MultiplyPoint3x4(candidate.position)).ToList();
            string list = string.Join("\n", own.Select(candidate => $"{inverse.MultiplyPoint3x4(candidate.position)} {candidate.purpose} {candidate.reason}"))
                + "\n" + string.Join("\n", notes);

            Assert.IsNotEmpty(own, list);
            Assert.IsTrue(own.Any(candidate => candidate.reason.StartsWith(ProbeRoomStructure.Prefix)), list);
            // The openings as the generator puts them: the door's pair and the window's both faces.
            Assert.IsTrue(own.Any(candidate => candidate.purpose == ProbeCandidatePurpose.PortalLow || candidate.purpose == ProbeCandidatePurpose.PortalHigh), list);
            Assert.IsTrue(own.Any(candidate => candidate.purpose == ProbeCandidatePurpose.CornerLow), list);
            foreach (var corner in new[] { new Vector2(0f, 0f), new Vector2(4f, 0f), new Vector2(0f, 3f), new Vector2(4f, 3f) })
                Assert.IsTrue(local.Any(point => point.y < 1.3f && Vector2.Distance(new Vector2(point.x, point.z), corner) < .9f),
                    $"No low probe by room A's corner {corner}:\n{list}");
            Assert.IsTrue(local.Any(point => point.y > 1.5f), $"No high probe in room A:\n{list}");
            foreach (var point in own.Where(candidate => candidate.purpose != ProbeCandidatePurpose.WindowOutsideLow
                         && candidate.purpose != ProbeCandidatePurpose.WindowOutsideHigh).Select(candidate => inverse.MultiplyPoint3x4(candidate.position)))
                Assert.IsTrue(point.x > -.05f && point.x < 4.05f && point.z > -.05f && point.z < 3.05f && point.y > 0f && point.y < 2.7f,
                    $"Room A's probe {point} stands outside it:\n{list}");
        }

        // What stands on the floor by a wall is no rise of the floor: the air over a table and in a window's reveal over its
        // sill is reached with no walk onto them, and gives no probes "where the floor rises along the wall" (the probes round
        // every window and piece of furniture on Level_Plan, 2026-12-22). The room's own corners stay.
        [Test]
        public void ATableAndAWindowSillAreNoRiseOfTheFloor([Values(false, true)] bool standing)
        {
            var scene = ProbeTestGeometry.TwoRooms(Matrix4x4.identity);
            var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A" }, scene.WorldBounds(.3f),
                standing ? ProbeSpaceSettings.Stand() : ProbeSpaceSettings.Prone(), CancellationToken.None);
            var surface = ProbeOutdoorSurface.FromSpace(space, ProbeRoomStructure.ColumnSize, CancellationToken.None);
            var perched = surface.Spans.Where(span => span.perched).ToList();
            var walked = surface.Spans.Where(span => !span.perched).ToList();
            Assert.IsNotEmpty(walked, "the room's floor");
            var raised = new System.Collections.Generic.List<string>();
            for (int column = 0; column < surface.ColumnCount; column++)
                for (int at = surface.Start[column]; at < surface.Start[column + 1]; at++)
                    if (!surface.Spans[at].perched && surface.Spans[at].floor >= .2f)
                        raised.Add($"{surface.ColumnCenter(column)} floor {surface.Spans[at].floor:0.##} ceiling {surface.Spans[at].ceiling:0.##}");
            Assert.IsEmpty(raised, "the floor the player walks is the room's:\n" + string.Join("\n", raised));
            Assert.IsTrue(perched.All(span => span.floor > .5f), "air over the table (.8) and the sill (.9) only");

            var candidates = ProbeRoomStructure.Place(space, scene.Triangles, scene.Build(), scene.Sources, new ProbeCandidateSettings(), null, null, null, null,
                CancellationToken.None);
            var rises = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted && candidate.reason.Contains(ProbeStructurePlacement.RiseWords)).ToList();
            Assert.IsEmpty(rises, string.Join("\n", rises.Select(candidate => $"{candidate.position} {candidate.reason}")));
            Assert.IsTrue(candidates.Any(candidate => candidate.status == ProbeCandidateStatus.Accepted && candidate.purpose == ProbeCandidatePurpose.CornerLow));
        }

        [Test]
        public void AnOpenGroundRoleTakesARoomsPurpose()
        {
            Assert.AreEqual(ProbeCandidatePurpose.CornerHigh, ProbeRoomStructure.PurposeOf(ProbeRole.Corner, false));
            Assert.AreEqual(ProbeCandidatePurpose.PortalLow, ProbeRoomStructure.PurposeOf(ProbeRole.Opening, true));
            Assert.AreEqual(ProbeCandidatePurpose.FurnitureTop, ProbeRoomStructure.PurposeOf(ProbeRole.ObjectCorner, false));
            Assert.AreEqual(ProbeCandidatePurpose.LightEdgeLow, ProbeRoomStructure.PurposeOf(ProbeRole.ShadowVertex, true));
            Assert.AreEqual(ProbeRole.ShadowVertex, ProbeRoles.Room(ProbeCandidatePurpose.LightEdgeHigh));
        }
    }
}
