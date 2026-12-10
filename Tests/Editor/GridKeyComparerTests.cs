using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class GridKeyComparerTests
    {
        [Test]
        public void EqualityIsTheCellsOwn()
        {
            var a2 = new Vector2Int(-3, 7);
            Assert.IsTrue(GridKeyComparer.Cell2.Equals(a2, new Vector2Int(-3, 7)));
            Assert.IsFalse(GridKeyComparer.Cell2.Equals(a2, new Vector2Int(7, -3)));
            Assert.AreEqual(GridKeyComparer.Cell2.GetHashCode(a2), GridKeyComparer.Cell2.GetHashCode(new Vector2Int(-3, 7)));

            var a3 = new Vector3Int(1, -2, 3);
            Assert.IsTrue(GridKeyComparer.Cell3.Equals(a3, new Vector3Int(1, -2, 3)));
            Assert.IsFalse(GridKeyComparer.Cell3.Equals(a3, new Vector3Int(3, -2, 1)));
            Assert.AreEqual(GridKeyComparer.Cell3.GetHashCode(a3), GridKeyComparer.Cell3.GetHashCode(new Vector3Int(1, -2, 3)));
        }

        [Test]
        public void GridCellsSpread()
        {
            var flat = new List<Vector2Int>();
            for (int x = -100; x < 100; x++)
                for (int y = -100; y < 100; y++)
                    flat.Add(new Vector2Int(x, y));
            Assert.Greater(flat.Select(GridKeyComparer.Cell2.GetHashCode).Distinct().Count(), flat.Count * 99 / 100);

            var floor = new List<Vector3Int>();
            for (int x = -100; x < 100; x++)
                for (int z = -100; z < 100; z++)
                    floor.Add(new Vector3Int(x, 0, z));
            for (int x = 0; x < 30; x++)
                for (int y = 0; y < 30; y++)
                    for (int z = 0; z < 30; z++)
                        floor.Add(new Vector3Int(x, y + 1, z));
            Assert.Greater(floor.Select(GridKeyComparer.Cell3.GetHashCode).Distinct().Count(), floor.Count * 99 / 100);
        }

        [Test]
        public void CollectionsKeepInsertionOrder()
        {
            var keys = new List<Vector3Int>();
            for (int i = 0; i < 500; i++) keys.Add(new Vector3Int(i * 7 % 23, i % 5 - 2, -i));
            var mixed = new Dictionary<Vector3Int, int>(GridKeyComparer.Cell3);
            var plain = new Dictionary<Vector3Int, int>();
            foreach (var k in keys) { mixed[k] = k.x; plain[k] = k.x; }
            CollectionAssert.AreEqual(plain.Keys.ToList(), mixed.Keys.ToList());
        }
    }
}
