using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class VisibilityRoomWalkTests
    {
        static ProbeTriangle T(Vector3 a, Vector3 b, Vector3 c) => new ProbeTriangle(a, b, c, Vector3.up, 0, false);

        // A floor quad of two triangles from (x0, y, z0) to (x1, y, z1).
        static IEnumerable<ProbeTriangle> Quad(float x0, float z0, float x1, float z1, float y = 0f)
        {
            Vector3 a = new Vector3(x0, y, z0), b = new Vector3(x0, y, z1), c = new Vector3(x1, y, z1), d = new Vector3(x1, y, z0);
            yield return T(a, b, c);
            yield return T(a, c, d);
        }

        [Test]
        public void RoomJoinedThroughDoorIsAddedAndRoofIsNot()
        {
            var street = new List<ProbeTriangle>(Quad(0, 0, 10, 10));
            var built = new List<ProbeTriangle>();
            built.AddRange(Quad(0, 0, 10, 10));            // the street again: the level already has it
            built.AddRange(Quad(10, 4, 12, 6));             // the doorway, sharing corners with the room
            built.AddRange(Quad(12, 0, 20, 4));             // the room, in strips meeting the doorway's corners
            built.AddRange(Quad(12, 4, 20, 6));
            built.AddRange(Quad(12, 6, 20, 10));
            built.AddRange(Quad(12, 0, 20, 10, 6f));        // its roof, never joined
            var added = VisibilityScene.Joined(built, street, VisibilityScene.RoomReach);
            Assert.IsNotEmpty(added);
            foreach (var t in added)
            {
                Assert.Less(t.Center.y, 1f, "The roof is not reached from the street.");
                Assert.Greater(t.Center.x, 9f, "The street's own triangles are not added twice.");
            }
            Assert.IsTrue(added.Exists(t => t.Center.x > 14f), "The room behind the door is added.");
        }

        [Test]
        public void RoomMeetingDoorAtTJunctionIsAdded()
        {
            var street = new List<ProbeTriangle>(Quad(0, 0, 10, 10));
            var built = new List<ProbeTriangle>();
            built.AddRange(Quad(10, 4, 12, 6));             // the doorway: its corners lie on the room's edge, not on its corners
            built.AddRange(Quad(12, 0, 20, 10));            // the room in one quad
            var added = VisibilityScene.Joined(built, street, VisibilityScene.RoomReach);
            Assert.IsTrue(added.Exists(t => t.Center.x > 14f), "A T-junction joins the room to the doorway.");
        }

        [Test]
        public void LargeBuiltTriangleTouchingSmallLevelPatchIsJoined()
        {
            var level = new List<ProbeTriangle>(Quad(1.5f, 1.5f, 2.5f, 2.5f));
            var built = new List<ProbeTriangle> { T(new Vector3(0, 0, 0), new Vector3(0, 0, 128), new Vector3(128, 0, 0)) };
            var added = VisibilityScene.Joined(built, level, VisibilityScene.RoomReach);
            Assert.AreEqual(1, added.Count, "A 128 m triangle over a 1 m patch is found by its samples, not dropped, and kept: the patch covers little of it.");
        }

        [Test]
        public void SealedRoomBehindThinWallIsNotAdded()
        {
            var street = new List<ProbeTriangle>(Quad(0, 0, 10, 10));
            var room = new List<ProbeTriangle>(Quad(10.8f, 0, 20, 10)); // 0.8 m away, past a wall at x = 10.4
            bool Wall(Vector3 a, Vector3 b) => (a.x - 10.4f) * (b.x - 10.4f) < 0f;
            Assert.IsEmpty(VisibilityScene.Joined(room, street, VisibilityScene.RoomReach, Wall), "A wall between the floors keeps the room out.");
            Assert.IsNotEmpty(VisibilityScene.Joined(room, street, VisibilityScene.RoomReach), "Without the wall test the room is within reach.");
        }

        [Test]
        public void RoomReachedOnlyThroughUnwalkableSectorIsNotAdded()
        {
            var street = new List<ProbeTriangle>(Quad(0, 0, 10, 10));
            var built = new List<ProbeTriangle>();
            built.AddRange(Quad(10, 4, 12, 6));             // the passage the level's author made unwalkable
            built.AddRange(Quad(12, 0, 20, 10));            // the room past it
            var unwalkable = new List<ProbeTriangle>(Quad(10, 4, 12, 6));
            Assert.IsTrue(VisibilityScene.Joined(built, street, VisibilityScene.RoomReach).Exists(t => t.Center.x > 14f),
                "Without the unwalkable part the room is reached.");
            var added = VisibilityScene.Joined(built, street, VisibilityScene.RoomReach, null, unwalkable);
            Assert.IsEmpty(added, "No walk goes into the unwalkable passage, nor past it into the room.");
        }

        [Test]
        public void UnwalkableSectorNextToLevelIsNotAdded()
        {
            var street = new List<ProbeTriangle>(Quad(0, 0, 10, 10));
            var built = new List<ProbeTriangle>(Quad(10, 0, 14, 10)); // a yard beside the street, all of it unwalkable
            var added = VisibilityScene.Joined(built, street, VisibilityScene.RoomReach, null, new List<ProbeTriangle>(Quad(10, 0, 14, 10)));
            Assert.IsEmpty(added);
        }

        [Test]
        public void NarrowUnwalkableStripDropsTheTriangleOverIt()
        {
            var built = new List<ProbeTriangle>(Quad(0, 0, 8, 8));
            var strip = new List<ProbeTriangle>(Quad(3.6f, 0, 3.9f, 8)); // 0.3 m wide, between samples a metre apart
            Assert.IsEmpty(VisibilityScene.OffUnwalkable(built, strip));
            Assert.AreEqual(2, VisibilityScene.OffUnwalkable(built, new List<ProbeTriangle>(Quad(20, 20, 22, 22))).Count,
                "A far unwalkable part keeps every triangle.");
        }

        // A bots' graph scanned with the doors shut marks the basement past a door unwalkable: the open door lets it in.
        [Test]
        public void UnwalkableRoomBehindOpenDoorIsWalked()
        {
            var street = new List<ProbeTriangle>(Quad(0, 0, 10, 10));
            var built = new List<ProbeTriangle>();
            built.AddRange(Quad(9, 4, 11, 6));              // through the doorway
            built.AddRange(Quad(11, 0, 20, 4));             // the basement, in strips meeting the doorway's corners
            built.AddRange(Quad(11, 4, 20, 6));
            built.AddRange(Quad(11, 6, 20, 10));
            var basement = new List<ProbeTriangle>(Quad(11.2f, .2f, 19.8f, 9.8f));
            var door = new Bounds(new Vector3(10.5f, 1f, 5f), new Vector3(.1f, 2f, 1.1f));
            var shut = VisibilityScene.OpenedByDoors(basement, new[] { door }, out float opened);
            Assert.IsEmpty(shut, "The door opens the piece behind it.");
            Assert.That(opened, Is.EqualTo(8.6f * 9.6f).Within(.01f));
            Assert.IsTrue(VisibilityScene.Joined(built, street, VisibilityScene.RoomReach, null, shut).Exists(t => t.Center.x > 15f),
                "The basement is walked.");

            var far = new Bounds(new Vector3(40f, 1f, 5f), new Vector3(.1f, 2f, 1.1f));
            var kept = VisibilityScene.OpenedByDoors(basement, new[] { far }, out float none);
            Assert.AreEqual(basement.Count, kept.Count, "A door far off opens nothing.");
            Assert.AreEqual(0f, none);
            Assert.IsEmpty(VisibilityScene.Joined(built, street, VisibilityScene.RoomReach, null, kept).FindAll(t => t.Center.x > 15f),
                "With no door by it the basement stays out.");
        }

        // A triangle that passes a corner of the door's reach opens its piece, though its point nearest the door lies outside.
        [Test]
        public void UnwalkablePieceAtCornerOfDoorReachIsOpened()
        {
            var door = new Bounds(new Vector3(0f, .5f, 0f), new Vector3(.1f, 2f, 1.1f)); // grown: x ±1.55, z ±2.05
            // Its edge runs along x + z = 3.3: nearest the door at (1.65, 1.65), outside; at x 1.4 it is at z 1.9, inside.
            var piece = new List<ProbeTriangle> { T(new Vector3(.8f, -.5f, 2.5f), new Vector3(3.3f, -.5f, 0f), new Vector3(6f, -.5f, 6f)) };
            Assert.IsEmpty(VisibilityScene.OpenedByDoors(piece, new[] { door }, out float opened));
            Assert.Greater(opened, 0f);
        }

        [Test]
        public void NothingJoinedWithoutLevelWalking()
        {
            Assert.IsEmpty(VisibilityScene.Joined(new List<ProbeTriangle>(Quad(0, 0, 4, 4)), new List<ProbeTriangle>(), 1f));
        }
    }
}
