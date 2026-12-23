// A script that cannot be without its mesh filter, for the tests of Make Prefabs Without Them: Unity refuses to destroy the filter
// beside it, though the renderer can go. In a file of its own name, as the fixtures' other scripts are.
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    [RequireComponent(typeof(MeshFilter))]
    public sealed class HiddenMeshVariantsNeedsFilter : MonoBehaviour { }
}
