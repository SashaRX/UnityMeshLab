// NearestLodTests.cs — which LODs of a part may stand in for one that leaves the model (FbxNodeRename.StandIns.cs), each by
// the names of the nodes down to it.
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System.Linq;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public class NearestLodTests
    {
        // Each by the names down to it, before the write and after a '>' what it is then; the first of them leaves.
        static string Nearest(string away, string[] others)
        {
            var renderers = new[] { away + ">" }.Concat(others).Select(o => o.Contains('>') ? o.Split('>') : new[] { o, o }).ToList();
            var lods = new FbxNodeRename.PartLods(renderers.Select(r => (r[0].Split('/'), r[1].Length > 0 ? r[1].Split('/') : null)));
            return string.Join(" ", lods.StandInsFor(0).Select(k => renderers[k][0]));
        }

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
        // Two objects of one name, no levels of anything; and two with levels each, the one leaving whole.
        [TestCase("Left/Door", "Right/Door", ExpectedResult = "")]
        [TestCase("FL/Wheel_LOD1", "FL/Wheel_LOD0> FR/Wheel_LOD0 FR/Wheel_LOD2", ExpectedResult = "")]
        // Numbers and names as the write leaves them: a new one in its place, the next one renumbered, a part renamed.
        [TestCase("Body_LOD1", "Body_LOD0 New>Body_LOD1", ExpectedResult = "New Body_LOD0")]
        [TestCase("Body_LOD2", "Body_LOD0 Body_LOD1> New>Body_LOD1", ExpectedResult = "New Body_LOD0")]
        [TestCase("Body_LOD1", "Body_LOD0 Body_LOD2>Body_LOD1 Body_LOD3>Body_LOD2", ExpectedResult = "Body_LOD2 Body_LOD0 Body_LOD3")]
        [TestCase("Body_LOD2", "Body_LOD0>Hull_LOD0 Body_LOD1>Hull_LOD1", ExpectedResult = "Body_LOD1 Body_LOD0")]
        [TestCase("Body", "New>Body", ExpectedResult = "New")]
        // Renumbered: the levels stand as they did, so two that leave have the same one next to them.
        [TestCase("Body_LOD1", "Body_LOD0> Body_LOD2>Body_LOD0 Body_LOD3>Body_LOD1", ExpectedResult = "Body_LOD2 Body_LOD3")]
        [TestCase("Body_LOD0", "Body_LOD1> Body_LOD2>Body_LOD0 Body_LOD3>Body_LOD1", ExpectedResult = "Body_LOD2 Body_LOD3")]
        [TestCase("Body_LOD2", "Body_LOD0 Body_LOD1> Body_LOD3>Body_LOD1 Body_LOD4>Body_LOD2", ExpectedResult = "Body_LOD3 Body_LOD4 Body_LOD0")]
        // Moved away from the one that stays; and two objects that change names.
        [TestCase("Body_LOD3", "Body_LOD0 Body_LOD1>LODs/Body_LOD1 Body_LOD2>LODs/Body_LOD2", ExpectedResult = "Body_LOD2 Body_LOD1 Body_LOD0")]
        [TestCase("FL/Wheel_LOD1", "FL/Wheel_LOD0>FR/Wheel_LOD0 FR/Wheel_LOD0>FL/Wheel_LOD0 FR/Wheel_LOD1>FL/Wheel_LOD1",
            ExpectedResult = "FL/Wheel_LOD0 FR/Wheel_LOD1 FR/Wheel_LOD0")]
        // A LOD made the collision mesh is drawn no more, a collision mesh made a LOD is.
        [TestCase("Body_LOD0", "Body_LOD1 Body_LOD2>Body_COL", ExpectedResult = "Body_LOD1")]
        [TestCase("Body_LOD2", "Body_LOD0 Body_LOD1> Body_COL>Body_LOD1", ExpectedResult = "Body_COL Body_LOD0")]
        [TestCase("Body_COL", "Body_LOD0", ExpectedResult = "")]
        public string TheLodsOfTheSamePartNearestFirst(string away, string others) => Nearest(away, others.Split(' '));
    }
}
#endif
