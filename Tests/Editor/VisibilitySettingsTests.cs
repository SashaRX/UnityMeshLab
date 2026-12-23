using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>The Visibility tab's settings: each box knows whether it is at its defaults, and the player's movement is read from its values.</summary>
    public sealed class VisibilitySettingsTests
    {
        static readonly VisibilitySettings.Part[] Parts =
        {
            VisibilitySettings.Part.Player, VisibilitySettings.Part.Places, VisibilitySettings.Part.Objects, VisibilitySettings.Part.Blockers,
        };

        static VisibilitySettings Changed(VisibilitySettings.Part part)
        {
            var s = new VisibilitySettings();
            switch (part)
            {
                case VisibilitySettings.Part.Player: s.maxDistance = 900f; break;
                case VisibilitySettings.Part.Places: s.walkIntoRooms = !s.walkIntoRooms; break;
                case VisibilitySettings.Part.Objects: s.staticOnly = true; break;
                default: s.doorWords = new System.Collections.Generic.List<string> { "hatch" }; break;
            }
            return s;
        }

        [Test]
        public void AChangeShowsInItsOwnBoxAndGoesBackWithThatBoxAlone([Values(0, 1, 2, 3)] int box)
        {
            var part = Parts[box];
            var s = Changed(part);
            foreach (var other in Parts)
                Assert.AreEqual(other != part, s.IsDefault(other), other.ToString());

            foreach (var other in Parts)
                if (other != part) s.Reset(other);
            Assert.IsFalse(s.IsDefault(part), "Another box's Defaults leaves this one alone.");

            s.Reset(part);
            foreach (var other in Parts) Assert.IsTrue(s.IsDefault(other), other.ToString());
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void AMovementChosenIsTheOneReadBack(int movement)
        {
            var s = new VisibilitySettings { eyeHeight = 1.2f };
            s.Move((VisibilitySettings.Movement)movement);
            Assert.AreEqual((VisibilitySettings.Movement)movement, s.Moves);
            Assert.AreEqual(1.2f, s.eyeHeight, "The eye height is the camera's, whatever the player does.");

            s.crouchEyeHeight += .3f;
            Assert.AreEqual(VisibilitySettings.Movement.Own, s.Moves);
        }

        [Test]
        public void OwnValuesStayAsTheyAre()
        {
            var s = new VisibilitySettings { crouchEyeHeight = .6f, jumpHeight = 0f, parkour = false };
            Assert.AreEqual(VisibilitySettings.Movement.Own, s.Moves);
            s.Move(VisibilitySettings.Movement.Own);
            Assert.AreEqual(.6f, s.crouchEyeHeight);
            Assert.IsFalse(s.parkour);
        }

        [Test]
        public void AParkourReachThatIsNotUsedDoesNotMakeAWalkerSpecial()
        {
            var s = new VisibilitySettings { climbHeight = 9f };
            s.Move(VisibilitySettings.Movement.Walks);
            Assert.AreEqual(VisibilitySettings.Movement.Walks, s.Moves);
            Assert.AreEqual(9f, s.climbHeight);
        }
    }
}
