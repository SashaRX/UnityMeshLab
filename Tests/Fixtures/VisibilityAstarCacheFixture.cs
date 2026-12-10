// Stands in for the TextAsset an AstarPath keeps its graph cache in (AstarData.file_cachedStartup): ProbeAstarCapture reads
// its bytes by reflection. Outside the editor assembly so the fixture's data can name it.
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class VisibilityAstarCacheFixture : ScriptableObject
    {
        public byte[] bytes;
    }
}
