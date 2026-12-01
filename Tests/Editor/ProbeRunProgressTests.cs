using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeRunProgressTests
    {
        [Test]
        public void RoomByRoomProgressGoesUpThroughTheThreePassesToOne()
        {
            const int rooms = 4;
            float last = -1f;
            for (int pass = 0; pass < 3; pass++)
            {
                for (int room = 0; room < rooms; room++)
                {
                    float progress = ProbeRun.PassProgress(pass, room, rooms);
                    Assert.Greater(progress, last - 1e-6f, $"pass {pass}, room {room}");
                    Assert.That(progress, Is.InRange(0f, 1f));
                    last = progress;
                }
            }
            Assert.AreEqual(0f, ProbeRun.PassProgress(0, 0, rooms));
            Assert.AreEqual(ProbeRun.FirstPassShare, ProbeRun.PassProgress(1, 0, rooms), 1e-6f, "The first pass ends where the assembly starts");
            Assert.AreEqual(1f, ProbeRun.PassProgress(2, rooms, rooms), 1e-6f);
            Assert.AreEqual(0f, ProbeRun.PassProgress(0, 0, 0), "No rooms: no division by zero");
        }
    }
}
