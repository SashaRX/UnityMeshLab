using NUnit.Framework;

namespace SashaRX.MeshLab.Tests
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

        [Test]
        public void TheStagesOfOneCalculationGoUpInTheOrderTheyRun()
        {
            string[] rooms = { "reading the scene's geometry", ProbeRun.TrianglesStage, "space: Grid done", "candidates: corners, openings, furniture", "Use points",
                "Coverage and isolation, pass 1: problem points 30", "Coverage and isolation, pass 3: problem points 4", "Optimisation", "Final check" };
            string[] open = { "reading the open space", "a NavMesh for the player from the colliders", ProbeRun.TrianglesStage, "the ground the player can stand on",
                "what is overhead", "the sun's shadow", "the kinds of places", "probes where the light changes", "measuring the light at the player's places", "laying the shell over the level", "checking where the player stands", "adding probes where the error is worst, round 1", "taking out the probes no place needs, round 1", "links between the probes" };
            AssertRising(rooms, false);
            AssertRising(open, true);
            // The structure's placement reads the places alone, at the point of the run where the rounds measure their light.
            Assert.AreEqual(ProbeRun.StageShare("measuring the light at the player's places", true), ProbeRun.StageShare(ProbeOutdoorOptimizer.PlacesStage, true));
            Assert.AreEqual(0f, ProbeRun.StageShare(null, false));
        }

        private static void AssertRising(string[] stages, bool openSpace)
        {
            float last = 0f;
            foreach (string stage in stages)
            {
                float share = ProbeRun.StageShare(stage, openSpace);
                Assert.Greater(share, last, stage);
                Assert.Less(share, 1f, stage);
                last = share;
            }
        }
    }
}
