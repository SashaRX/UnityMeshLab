// VisibilityPlayerFields.cs — the rows of the player Visibility looks through, drawn alike in its tab and in
// Project Settings ▸ Mesh Lab ▸ Player, so the same number has the same name and the same words in both.
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class VisibilityPlayerFields
    {
        static readonly string[] MovementLabels = { "Walks only", "Walks, crouches, jumps", "Climbs and drops (parkour)", "Own values" };
        static readonly string[] WithoutOwn = { MovementLabels[0], MovementLabels[1], MovementLabels[2] };

        /// <summary>The rows of the player's numbers.</summary>
        internal static void Draw(VisibilitySettings s)
        {
            var moves = s.Moves;
            // Own values is what other numbers amount to, never a choice: shown while they do.
            var labels = moves == VisibilitySettings.Movement.Own ? MovementLabels : WithoutOwn;
            int chosen = UiFields.Popup("The player", "What the player of this game does to get about. A choice fills in Crouch, Jump and " +
                "the parkour reach below; change any of them and it reads Own values. The more the player can do, the more places are tried and the fewer objects count as never seen.",
                (int)moves, labels);
            if (chosen != (int)moves) s.Move((VisibilitySettings.Movement)chosen);
            UiFields.NumberRow("Eye height, m", "Stand: how high the camera is over the floor. Crouch: the camera while crouching, 0 when the player cannot. " +
                "+ Jump: how much a jump adds to it, 0 when the player cannot. Take the numbers from the game's player.", () =>
            {
                s.eyeHeight = Mathf.Max(.05f, UiFields.Number("Stand", s.eyeHeight));
                s.crouchEyeHeight = Mathf.Max(0f, UiFields.Number("Crouch", s.crouchEyeHeight));
                s.jumpHeight = Mathf.Max(0f, UiFields.Number("+ Jump", s.jumpHeight));
            });
            s.parkour = UiFields.Check("Parkour",
                "The player also climbs, jumps and drops onto what no walk reaches: a box, a ledge, a roof, the next roof over a gap. " +
                "Every floor within the reach below, with no wall in the way, is tried too, and again from each floor so reached. " +
                "Off: only what can be walked to.", s.parkour);
            if (s.parkour)
                UiFields.NumberRow("Reach, m", "Climb: the highest floor the player gets up onto from where it stands. " +
                    "Jump: the widest gap between two floors' edges the player jumps across. Drop: the deepest the player drops down " +
                    "onto a floor. 0 turns that move off (with Jump 0, a climb or a drop still takes the player from one floor's edge onto the next).", () =>
                {
                    s.climbHeight = Mathf.Max(0f, UiFields.Number("Climb", s.climbHeight));
                    s.jumpGap = Mathf.Max(0f, UiFields.Number("Jump", s.jumpGap));
                    s.dropHeight = Mathf.Max(0f, UiFields.Number("Drop", s.dropHeight));
                });
            s.playerRadius = Mathf.Max(.05f, UiFields.Float("Player radius, m", "Half the player's width. Where the level's own NavMesh does not " +
                "reach (rooms behind doors, parkour, a level without one), a passage narrower than twice this is not walked and a ledge narrower is not stood on.", s.playerRadius));
            s.maxDistance = Mathf.Max(0f, UiFields.Float("Max view distance, m", "The furthest the player sees. An object further than this from every place " +
                "cannot be told, even in the open (a skyline, a far mountain): it is listed as Too far, and never turned off with the others. 0: no limit, slower on a large level.", s.maxDistance));
        }

        /// <summary>What is set, in the header of the closed box.</summary>
        internal static string Summary(VisibilitySettings s)
        {
            string eyes = $"eye {UiNumber.Of(s.eyeHeight, "0.##")} m";
            if (s.crouchEyeHeight > 0f) eyes += $", crouch {UiNumber.Of(s.crouchEyeHeight, "0.##")}";
            if (s.jumpHeight > 0f) eyes += $", jump +{UiNumber.Of(s.jumpHeight, "0.##")}";
            if (s.parkour) eyes += $"; parkour {UiNumber.Of(s.climbHeight, "0.##")}/{UiNumber.Of(s.jumpGap, "0.##")}/{UiNumber.Of(s.dropHeight, "0.##")} m";
            return $"{eyes}; view {(s.maxDistance > 0f ? UiNumber.Of(s.maxDistance, "0.##") + " m" : "unlimited")}";
        }
    }
}
