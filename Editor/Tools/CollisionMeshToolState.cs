// CollisionMeshToolState.cs — what Unity's Undo steps through on the Collision tab. A tab is no Unity object, so
// what the user chooses in it is written as text into one of these (one for the settings, one for each model's
// plan), and an Undo that changes the text is read back into the tab.

using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class CollisionMeshToolState : ScriptableObject
    {
        [SerializeField] internal string json = "";
    }
}
