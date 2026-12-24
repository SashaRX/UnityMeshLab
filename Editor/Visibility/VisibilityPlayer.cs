// VisibilityPlayer.cs — the player of the project, whose eyes the Visibility tab looks through: kept in Project Settings
// ▸ Mesh Lab, so that a level gives everyone in the team the same result. The tab starts from it and may try other
// numbers, which stay on the computer they were typed on.

using System;

namespace SashaRX.UnityMeshLab
{
    /// <summary>The player's numbers of <see cref="VisibilitySettings"/> (its Part.Player), as the project keeps them.</summary>
    [Serializable]
    internal sealed class VisibilityPlayer
    {
        // The numbers a new project starts with are those of new settings: written down there alone.
        static readonly VisibilitySettings Usual = new VisibilitySettings();

        public float eyeHeight = Usual.eyeHeight, crouchEyeHeight = Usual.crouchEyeHeight, jumpHeight = Usual.jumpHeight;
        public float playerRadius = Usual.playerRadius, maxDistance = Usual.maxDistance;
        public bool parkour = Usual.parkour;
        public float climbHeight = Usual.climbHeight, jumpGap = Usual.jumpGap, dropHeight = Usual.dropHeight;

        // The project's settings live in an assembly that references this one: they put themselves in on load.
        internal static Func<VisibilityPlayer> ProjectSource { get; set; }

        /// <summary>The project's player; the usual one while the project names none a player could stand as.</summary>
        internal static VisibilityPlayer Project
        {
            get
            {
                var player = ProjectSource?.Invoke();
                return player != null && player.eyeHeight > 0f ? player : new VisibilityPlayer();
            }
        }

        internal static VisibilityPlayer Of(VisibilitySettings settings)
        {
            var player = new VisibilityPlayer();
            player.Take(settings);
            return player;
        }

        internal void Take(VisibilitySettings from)
        {
            (eyeHeight, crouchEyeHeight, jumpHeight) = (from.eyeHeight, from.crouchEyeHeight, from.jumpHeight);
            (playerRadius, maxDistance, parkour) = (from.playerRadius, from.maxDistance, from.parkour);
            (climbHeight, jumpGap, dropHeight) = (from.climbHeight, from.jumpGap, from.dropHeight);
        }

        internal void PutInto(VisibilitySettings settings)
        {
            (settings.eyeHeight, settings.crouchEyeHeight, settings.jumpHeight) = (eyeHeight, crouchEyeHeight, jumpHeight);
            (settings.playerRadius, settings.maxDistance, settings.parkour) = (playerRadius, maxDistance, parkour);
            (settings.climbHeight, settings.jumpGap, settings.dropHeight) = (climbHeight, jumpGap, dropHeight);
        }

        /// <summary>Whether <paramref name="settings"/> are of this player.</summary>
        internal bool Is(VisibilitySettings settings) => settings.parkour == parkour
            && (settings.eyeHeight, settings.crouchEyeHeight, settings.jumpHeight, settings.playerRadius, settings.maxDistance)
                .Equals((eyeHeight, crouchEyeHeight, jumpHeight, playerRadius, maxDistance))
            && (settings.climbHeight, settings.jumpGap, settings.dropHeight).Equals((climbHeight, jumpGap, dropHeight));

        /// <summary>
        /// Settings that are still of <paramref name="followed"/>, the project's player as they last knew it, take the
        /// project's as it is now; other numbers are the user's own and stay. The player to follow from here on.
        /// </summary>
        internal static VisibilityPlayer Follow(VisibilitySettings settings, VisibilityPlayer followed)
        {
            var project = Project;
            followed ??= new VisibilityPlayer();
            if (followed.Same(project)) return followed;
            if (followed.Is(settings)) project.PutInto(settings);
            return (VisibilityPlayer)project.MemberwiseClone();
        }

        bool Same(VisibilityPlayer other) => parkour == other.parkour
            && (eyeHeight, crouchEyeHeight, jumpHeight, playerRadius, maxDistance)
                .Equals((other.eyeHeight, other.crouchEyeHeight, other.jumpHeight, other.playerRadius, other.maxDistance))
            && (climbHeight, jumpGap, dropHeight).Equals((other.climbHeight, other.jumpGap, other.dropHeight));
    }
}
