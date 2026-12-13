using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // A test-only serialized-contract double, distinct from the vendor's global component.
    public sealed class BakeryDirectLight : MonoBehaviour
    {
        public float intensity = 1f, shadowSpread = .01f;
    }
}
