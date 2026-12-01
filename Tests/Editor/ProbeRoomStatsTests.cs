using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeRoomStatsTests
    {
        [Test]
        public void EachRoomSaysItsProbesItsProblemsAndWhetherItWasCalculated()
        {
            var problems = new List<ProbeRoomProblems>
            {
                new ProbeRoomProblems { Room = "Area_Office", Places = new List<Vector3> { Vector3.zero, Vector3.one } },
            };
            var stats = ProbeRoomStats.Of(new[] { "Area_Lobby", "Area_Lobby", "Area_Office", null, "" }, problems,
                new[] { "Area_Lobby", "Area_Office", "Area_Roof" });

            Assert.AreEqual(2, stats["Area_Lobby"].Probes);
            Assert.AreEqual(ProbeRoomHealth.Fine, ProbeRoomStats.HealthOf(stats["Area_Lobby"]));
            Assert.AreEqual(2, stats["Area_Office"].Problems);
            Assert.AreEqual(ProbeRoomHealth.Problems, ProbeRoomStats.HealthOf(stats["Area_Office"]));
            Assert.AreEqual(ProbeRoomHealth.Empty, ProbeRoomStats.HealthOf(stats["Area_Roof"]), "Calculated, no probe");
            Assert.AreEqual(ProbeRoomHealth.NotCalculated, ProbeRoomStats.HealthOf(null), "Not in the calculation, no probe");
            Assert.IsFalse(stats.ContainsKey(""), "Probes filed under no room are not a room");
        }

        [Test]
        public void ADraftRoomIsRemovedWithoutKeepingItsPlacesEmpty()
        {
            var draft = ProbeDraft.Create(SceneManager.GetActiveScene().path);
            try
            {
                draft.TakeResult(new[]
                {
                    new ProbeCandidate { position = Vector3.zero, zone = "Area_A", purpose = ProbeCandidatePurpose.Corner },
                    new ProbeCandidate { position = Vector3.right, zone = "Area_B", purpose = ProbeCandidatePurpose.Corner },
                    new ProbeCandidate { position = Vector3.up, zone = "Area_A", purpose = ProbeCandidatePurpose.Corner },
                });
                Assert.AreEqual(2, draft.RemoveZone("Area_A"));
                Assert.AreEqual(1, draft.probes.Count);
                Assert.AreEqual("Area_B", draft.probes[0].zone);
                Assert.IsEmpty(draft.deleted, "A recalculation may put the room's probes back");
                // And it does: taking the result again brings them in.
                Assert.AreEqual(2, draft.TakeResult(new[]
                {
                    new ProbeCandidate { position = Vector3.zero, zone = "Area_A", purpose = ProbeCandidatePurpose.Corner },
                    new ProbeCandidate { position = Vector3.up, zone = "Area_A", purpose = ProbeCandidatePurpose.Corner },
                }));
            }
            finally
            {
                Object.DestroyImmediate(draft);
            }
        }
    }
}
