// NearestLodTests.cs — which LODs of a part may stand in for one that leaves the model (FbxNodeRename.StandIns.cs), each by
// the names of the nodes down to it.
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System.Linq;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public class NearestLodTests
    {
        static string Nearest(string away, params string[] kept)
            => string.Join(" ", FbxNodeRename.NearestLods(away.Split('/'), kept.Select(k => k.Split('/')).ToList()).Select(k => kept[k]));

        [TestCase("Body_LOD1", "Body_LOD3 Body_LOD2 Body_LOD0", ExpectedResult = "Body_LOD0 Body_LOD2 Body_LOD3")]
        [TestCase("Body_LOD2", "Body Body_LOD1", ExpectedResult = "Body_LOD1 Body")]
        // Four wheels, each called the same: its own side's, though another's is as near by number.
        [TestCase("FL/Wheel_LOD1", "FR/Wheel_LOD1 FR/Wheel_LOD0 FL/Wheel_LOD0", ExpectedResult = "FL/Wheel_LOD0")]
        [TestCase("Car/FL/Wheel_LOD1", "Car/Wheel_LOD1 Car/FL/Spare/Wheel_LOD1 Car/FL/Wheel_LOD0", ExpectedResult = "Car/FL/Wheel_LOD0")]
        // A part's levels each under a node of their own, the number on both, on the node above, or that node's whole name.
        [TestCase("LOD1/Body_LOD1", "LOD0/Body_LOD0 LOD2/Body_LOD2", ExpectedResult = "LOD0/Body_LOD0 LOD2/Body_LOD2")]
        [TestCase("Car_LOD2/Body", "Car_LOD0/Body Car_LOD1/Body", ExpectedResult = "Car_LOD1/Body Car_LOD0/Body")]
        [TestCase("LOD2/Body", "LOD0/Body LOD1/Body", ExpectedResult = "LOD1/Body LOD0/Body")]
        // Moved under a node of their own but for the first: the nearest place there is.
        [TestCase("Levels/Body_LOD2", "Body_LOD0", ExpectedResult = "Body_LOD0")]
        // Two objects of one name, no levels of anything.
        [TestCase("Left/Door", "Right/Door", ExpectedResult = "")]
        public string TheLodsOfTheSamePartNearestFirst(string away, string kept) => Nearest(away, kept.Split(' '));
    }
}
#endif
