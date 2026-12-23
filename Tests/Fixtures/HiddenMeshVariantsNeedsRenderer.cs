// A script that cannot be without its renderer, for the tests of Make Prefabs Without Them: Unity refuses to destroy the renderer
// beside it. Outside the editor tests' assembly, and in a file of its own name, so the script is saved with a prefab.
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    [RequireComponent(typeof(MeshRenderer))]
    public sealed class HiddenMeshVariantsNeedsRenderer : MonoBehaviour { }
}
