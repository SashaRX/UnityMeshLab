// A runtime-assembly component for real serialized-reference and ObjectChangeEvents tests.
// Unity cannot attach an editor-assembly MonoBehaviour to a scene or persist it in a prefab.
using System;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class FbxReferenceFixture : MonoBehaviour
    {
        [Serializable]
        public sealed class Slot
        {
            public UnityEngine.Object asset;
            public int marker;
        }

        public UnityEngine.Object asset;
        public Slot[] slots = { new Slot(), new Slot() };
        public int tick;
    }
}
