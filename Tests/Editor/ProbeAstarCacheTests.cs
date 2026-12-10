// ProbeAstarCache reads an A* Pathfinding cache from its bytes on a worker, as AstarData.LoadFromCache would load it into the
// editor in one main-thread call (718 ms on Level_Plan). The caches here are written in A* 5's layout by the test itself
// (NavmeshBase.SerializeExtraInfo); a layout the reader does not know gives null, and the capture then lets A* load it.
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeAstarCacheTests
    {
        // A navmesh tile: its vertices in metres (written in millimetres), its triangles and which are walkable.
        sealed class Tile
        {
            public int x, z, w = 1, d = 1;
            public Vector3[] verts;
            public int[] tris;
            public bool[] walkable;
            public bool cut;
        }

        static byte[] Extra(int xCount, int zCount, List<Tile> tiles)
        {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                writer.Write(xCount);
                writer.Write(zCount);
                for (int z = 0; z < zCount; z++)
                    for (int x = 0; x < xCount; x++)
                    {
                        // A slot of a larger tile names the tile's own corner.
                        var tile = tiles.First(t => x >= t.x && x < t.x + t.w && z >= t.z && z < t.z + t.d);
                        writer.Write(tile.x);
                        writer.Write(tile.z);
                        if (tile.x != x || tile.z != z) continue;
                        writer.Write(tile.w);
                        writer.Write(tile.d);
                        writer.Write(tile.tris.Length);
                        foreach (int index in tile.tris) writer.Write(index);
                        for (int copy = 0; copy < 2; copy++)
                        {
                            writer.Write(tile.verts.Length);
                            foreach (var v in tile.verts)
                            {
                                writer.Write(Mathf.RoundToInt(v.x * 1000f));
                                writer.Write(Mathf.RoundToInt(v.y * 1000f));
                                writer.Write(Mathf.RoundToInt(v.z * 1000f));
                            }
                        }
                        writer.Write(tile.cut);
                        if (tile.cut)
                        {
                            writer.Write(1); writer.Write(7u);
                            writer.Write(1); writer.Write(1); writer.Write(2); writer.Write(3);
                            writer.Write(3); writer.Write(0); writer.Write(0); writer.Write(0);
                        }
                        writer.Write(tile.tris.Length / 3);
                        for (int n = 0; n < tile.tris.Length / 3; n++)
                        {
                            writer.Write(0u);
                            writer.Write(tile.walkable[n] ? 1u : 0u);
                            writer.Write(0); writer.Write(0); writer.Write(0);
                        }
                    }
            }
            return stream.ToArray();
        }

        static byte[] Cache(string version, string[] types, params byte[][] extras)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            {
                void Entry(string name, byte[] bytes)
                {
                    using var entry = zip.CreateEntry(name).Open();
                    entry.Write(bytes, 0, bytes.Length);
                }
                string names = string.Join(", ", types.Select(type => "\"" + type + "\""));
                Entry("meta.json", Encoding.UTF8.GetBytes(
                    $"{{\"version\": {version}, \"graphs\": {types.Length}, \"guids\": [], \"typeNames\": [{names}]}}"));
                for (int g = 0; g < extras.Length; g++)
                {
                    Entry("graph" + g + ".json", Encoding.UTF8.GetBytes("{}"));
                    if (extras[g] != null) Entry("graph" + g + "_extra.binary", extras[g]);
                }
            }
            return stream.ToArray();
        }

        static Tile Floor(int x, int z, Vector3 origin, bool firstWalkable = true, bool secondWalkable = true) => new Tile
        {
            x = x, z = z,
            verts = new[] { origin, origin + new Vector3(0f, 0f, 10f), origin + new Vector3(10f, 0f, 10f), origin + new Vector3(10f, 0f, 0f) },
            // Clockwise seen from above, as A* winds them.
            tris = new[] { 0, 1, 2, 0, 2, 3 },
            walkable = new[] { firstWalkable, secondWalkable },
        };

        [Test]
        public void TheCachesNavmeshTrianglesAreReadWalkableAndNot()
        {
            var bots = Extra(2, 1, new List<Tile> { Floor(0, 0, new Vector3(5f, 1f, 5f), true, false), Floor(1, 0, new Vector3(15f, 1f, 5f)) });
            var read = ProbeAstarCache.Read(Cache("5.4.6", new[] { "Pathfinding.RecastGraph" }, bots));

            Assert.IsNotNull(read);
            Assert.AreEqual(4, read.nodes);
            Assert.AreEqual(3, read.walkable.Count);
            Assert.AreEqual(1, read.unwalkable.Count);
            Assert.AreEqual(ProbeNavMeshCapture.Unwalkable, read.unwalkable[0].source);
            Assert.AreEqual(0, read.walkable[0].source);
            Assert.Greater(read.walkable[0].normal.y, .99f, "the normal points up");
            Assert.Less(Vector3.Distance(new Vector3(5f, 1f, 5f), read.walkable[0].a), 1e-4f);
            Assert.Less(Vector3.Distance(new Vector3(5f, 1f, 15f), read.walkable[0].b), 1e-4f);
        }

        [Test]
        public void AGraphWithNoWalkableNodeIsLeftOutAndTileSlotsAreReadOnce()
        {
            // A tile two slots wide: the second slot names the first, its nodes are not read twice.
            var wide = Floor(0, 0, new Vector3(0f, 0f, 0f));
            wide.w = 2;
            wide.cut = true;
            var bots = Extra(2, 1, new List<Tile> { wide });
            var off = Extra(1, 1, new List<Tile> { Floor(0, 0, new Vector3(0f, 0f, 0f), false, false) });
            var read = ProbeAstarCache.Read(Cache("5.4.6", new[] { "Pathfinding.RecastGraph", "Pathfinding.RecastGraph" }, bots, off));

            Assert.IsNotNull(read);
            Assert.AreEqual(2, read.walkable.Count);
            Assert.AreEqual(0, read.unwalkable.Count, "a graph that walks nowhere closes nothing");
            Assert.AreEqual(1, read.silent);
        }

        [Test]
        public void AGraphOfAnotherKindIsSkipped()
        {
            var bots = Extra(1, 1, new List<Tile> { Floor(0, 0, Vector3.zero) });
            var read = ProbeAstarCache.Read(Cache("5.4.6", new[] { "Pathfinding.GridGraph", "Pathfinding.RecastGraph" }, new byte[] { 1, 2, 3 }, bots));

            Assert.IsNotNull(read);
            Assert.AreEqual(2, read.walkable.Count);
        }

        [Test]
        public void ALayoutItDoesNotKnowGivesNull()
        {
            var bots = Extra(1, 1, new List<Tile> { Floor(0, 0, Vector3.zero) });
            Assert.IsNull(ProbeAstarCache.Read(Cache("4.3.80", new[] { "Pathfinding.RecastGraph" }, bots)), "before 5.2 the tiles have no cut byte");
            Assert.IsNull(ProbeAstarCache.Read(Cache("5.4.6", new[] { "Pathfinding.RecastGraph" }, bots.Take(bots.Length - 3).ToArray())), "cut short");
            Assert.IsNull(ProbeAstarCache.Read(Cache("5.4.6", new[] { "Pathfinding.RecastGraph" }, bots.Concat(new byte[4]).ToArray())), "bytes past the end");
            Assert.IsNull(ProbeAstarCache.Read(new byte[] { 1, 2, 3, 4 }), "no zip");
        }

        [Test]
        public void TheVersionAndTypesAreReadFromMetaAsAStarWritesIt()
        {
            Assert.IsTrue(ProbeAstarCache.Meta("{\"version\": 5.4.6, \"graphs\": 2, \"guids\": [\"a\", \"b\"], \"typeNames\": [\"Pathfinding.RecastGraph\", \"\"]}",
                out var version, out var types));
            Assert.AreEqual(new System.Version(5, 4, 6), version);
            CollectionAssert.AreEqual(new[] { "Pathfinding.RecastGraph", "" }, types);
        }

        // The capture of a scene whose AstarPath has no graph with nodes reads the cache itself, and A* is not asked to load it.
        [Test]
        public void ASceneGraphWithNoNodesIsReadFromItsCacheWithoutLoadingIt()
        {
            var scene = SceneManager.GetActiveScene();
            var holder = new GameObject("Cached graph fixture");
            var cache = ScriptableObject.CreateInstance<VisibilityAstarCacheFixture>();
            try
            {
                var graph = holder.AddComponent<VisibilityAstarFixture>();
                cache.bytes = Cache("5.4.6", new[] { "Pathfinding.RecastGraph" },
                    Extra(1, 1, new List<Tile> { Floor(0, 0, new Vector3(6000f, 0f, 6000f), true, false) }));
                graph.data.file_cachedStartup = cache;

                var unwalkable = new List<ProbeTriangle>();
                var walkable = ProbeAstarCapture.Capture(scene, typeof(VisibilityAstarFixture), out string source, unwalkable);

                Assert.AreEqual(1, walkable.Count);
                Assert.AreEqual(1, unwalkable.Count);
                Assert.AreEqual(0, graph.data.loadedFromCache, "A*'s own load is not asked for");
                StringAssert.Contains("its cache", source);

                // A cache it cannot read is loaded by A* as before.
                cache.bytes = new byte[] { 1, 2, 3 };
                ProbeAstarCapture.Capture(scene, typeof(VisibilityAstarFixture), out _);
                Assert.AreEqual(1, graph.data.loadedFromCache);
            }
            finally
            {
                Object.DestroyImmediate(holder);
                Object.DestroyImmediate(cache);
            }
        }
    }
}
