// A scene component exercising ProbeAstarCapture's public reflection contract without installing A* Pathfinding.
// Its name deliberately differs from AstarPath: it must never intercept discovery of a project's actual A* component.
// Outside the editor assembly so Unity can attach the component to an unsaved test scene.
using System;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class VisibilityAstarFixture : MonoBehaviour
    {
        [NonSerialized] public Data data = new Data();

        public void SetFloor(Vector3 centre, float half)
        {
            var a = centre + new Vector3(-half, 0f, -half);
            var b = centre + new Vector3(-half, 0f, half);
            var c = centre + new Vector3(half, 0f, half);
            var d = centre + new Vector3(half, 0f, -half);
            data.graphs = new[] { new Graph(new Tile(new Node(a, b, c), new Node(a, c, d))) };
        }

        public sealed class Data
        {
            public Graph[] graphs = Array.Empty<Graph>();
            // The cache the graphs are loaded from when they have no nodes (AstarData.file_cachedStartup), and how often A*'s
            // own load of it was asked for.
            public UnityEngine.Object file_cachedStartup;
            public int loadedFromCache;
            public void LoadFromCache() => loadedFromCache++;
        }

        public sealed class Graph
        {
            private readonly Tile[] _tiles;
            public Graph(params Tile[] tiles) => _tiles = tiles;
            public Tile[] GetTiles() => _tiles;

            public int CountNodes()
            {
                int count = 0;
                foreach (var tile in _tiles) count += tile.nodes.Length;
                return count;
            }
        }

        public sealed class Tile
        {
            public Node[] nodes;
            public Tile(params Node[] nodes) => this.nodes = nodes;
        }

        public sealed class Node
        {
            public bool Walkable = true;
            private readonly Int3[] _vertices;

            public Node(Vector3 a, Vector3 b, Vector3 c) => _vertices = new[] { new Int3(a), new Int3(b), new Int3(c) };
            public Int3 GetVertex(int index) => _vertices[index];
        }

        // A* stores vertices in integer millimetres and exposes its conversion to world-space Vector3.
        public readonly struct Int3
        {
            private readonly int _x, _y, _z;

            public Int3(Vector3 position)
            {
                _x = Mathf.RoundToInt(position.x * 1000f);
                _y = Mathf.RoundToInt(position.y * 1000f);
                _z = Mathf.RoundToInt(position.z * 1000f);
            }

            public static explicit operator Vector3(Int3 value) => new Vector3(value._x, value._y, value._z) * .001f;
        }
    }
}
