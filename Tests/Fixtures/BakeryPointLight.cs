using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // A serialized-contract double, not the vendor's global BakeryPointLight.
    // The test-only, non-Editor fixture assembly lets Unity attach it to an unsaved scene.
    public sealed class BakeryPointLight : MonoBehaviour
    {
        public enum Projection { Omni, Cookie, Cubemap, IES, Cone }
        public enum Direction { NegativeY, PositiveZ }
        public float intensity = 1f, cutoff = 10f;
        public Projection projMode;
        public Direction directionMode;
        public Texture2D cookie;
        public Object iesFile;
    }
}
