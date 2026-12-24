using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>The Visibility tab's settings: each box knows whether it is at its defaults, and the player's movement is read from its values.</summary>
    public sealed class VisibilitySettingsTests
    {
        VisibilityPlayer project;
        System.Func<VisibilityPlayer> source;

        [SetUp]
        public void SetUp()
        {
            source = VisibilityPlayer.ProjectSource;
            project = new VisibilityPlayer();
            VisibilityPlayer.ProjectSource = () => project;
        }

        [TearDown]
        public void TearDown() => VisibilityPlayer.ProjectSource = source;

        [Test]
        public void SettingsNobodyChangedFollowTheProjectsPlayer()
        {
            var s = new VisibilitySettings();
            var followed = VisibilityPlayer.Follow(s, new VisibilityPlayer());

            project = new VisibilityPlayer { eyeHeight = 1.2f, crouchEyeHeight = .7f, maxDistance = 80f };
            followed = VisibilityPlayer.Follow(s, followed);
            Assert.AreEqual(1.2f, s.eyeHeight);
            Assert.AreEqual(80f, s.maxDistance);
            Assert.IsTrue(s.IsDefault(VisibilitySettings.Part.Player));

            project = new VisibilityPlayer { eyeHeight = 1.4f };
            VisibilityPlayer.Follow(s, followed);
            Assert.AreEqual(1.4f, s.eyeHeight, "Also the next change");
        }

        [Test]
        public void NumbersTypedInTheTabStayUntilDefaults()
        {
            var s = new VisibilitySettings { eyeHeight = 1.9f };
            project = new VisibilityPlayer { eyeHeight = 1.2f };
            var followed = VisibilityPlayer.Follow(s, null);
            Assert.AreEqual(1.9f, s.eyeHeight, "Kept from before the project had a player");
            Assert.IsFalse(s.IsDefault(VisibilitySettings.Part.Player));

            s.eyeHeight = 1.7f;
            VisibilityPlayer.Follow(s, followed);
            Assert.AreEqual(1.7f, s.eyeHeight, "The usual number typed by hand is a number of the user's too");

            s.Reset(VisibilitySettings.Part.Player);
            Assert.AreEqual(1.2f, s.eyeHeight);
        }

        [Test]
        public void AMovementTakesTheNumbersOfTheProjectsPlayer()
        {
            project = new VisibilityPlayer { crouchEyeHeight = .7f, jumpHeight = 1.1f, climbHeight = 1.5f, jumpGap = 0f };
            var s = VisibilitySettingsOf(project);
            Assert.AreEqual(VisibilitySettings.Movement.ClimbsAndDrops, s.Moves);
            s.Move(VisibilitySettings.Movement.Walks);
            s.Move(VisibilitySettings.Movement.WalksCrouchesJumps);
            Assert.AreEqual(.7f, s.crouchEyeHeight);
            Assert.AreEqual(1.1f, s.jumpHeight);

            project = new VisibilityPlayer { crouchEyeHeight = 0f, jumpHeight = 0f, parkour = false };
            s.Move(VisibilitySettings.Movement.WalksCrouchesJumps);
            Assert.AreEqual(new VisibilitySettings().crouchEyeHeight, s.crouchEyeHeight, "A walker's project has no such numbers: the usual ones");
        }

        [Test]
        public void AProjectWhoseFileHasNoPlayerHasTheUsualOne()
        {
            project = null;
            Assert.IsTrue(new VisibilitySettings().IsDefault(VisibilitySettings.Part.Player));
            project = new VisibilityPlayer { eyeHeight = 0f, maxDistance = 0f };
            Assert.IsTrue(new VisibilitySettings().IsDefault(VisibilitySettings.Part.Player));
        }

        static VisibilitySettings VisibilitySettingsOf(VisibilityPlayer player)
        {
            var s = new VisibilitySettings();
            player.PutInto(s);
            return s;
        }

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
