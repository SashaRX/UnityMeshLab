using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // Role of geometry in space analysis (spec §9.1). Glass is a barrier for isolation but is told apart for windows.
    internal enum ProbeGeometryClass : byte
    {
        Architecture = 1,
        Glass = 2,
        Furniture = 4,
    }

    // One renderer submesh. Names are hints for reports and filters, never a substitute for shape checks.
    [Serializable]
    internal sealed class ProbeGeometrySource
    {
        public string path;
        public ProbeGeometryClass kind;
        public string area;
        public string group;
        public Bounds groupBounds;
        // Oriented box of the object in its own axes (upright objects only; otherwise world axes). For furniture candidates.
        public Vector3 groupCenter;
        public Quaternion groupRotation = Quaternion.identity;
        public Vector3 groupExtents;
        public float groupSize;
        public float groupThickness;
        // Volume of the furniture object's body in m³ (ProbeCandidateGenerator.MeasureFurniture), -1 until measured.
        public float groupVolume = -1f;
        // Share of the object's plan taken at seat height (0.25–0.55 m over its bottom): an armchair's seat, a table's legs only.
        public float groupSeatCover;
        public bool architecture;
        public bool transparent;
        // Not baked into the lighting (no Contribute GI static flag): it moves in play, a door that opens. A leaf that moves
        // leaves its opening open for the light; a static one is a wall.
        public bool moves;
        // Its renderer casts shadows (Cast Shadows not Off). With `moves`, whether it is in a baked sun's shadow.
        public bool castsShadows = true;
        // The material the submesh renders with; null for a submesh past the renderer's materials.
        public Material material;
    }

    // Copy of scene geometry taken on the main thread. Building triangles from it is safe on a worker.
    internal sealed class ProbeGeometrySnapshot
    {
        private struct MeshCopy
        {
            public Vector3[] Vertices;
            public int[][] Submeshes;
        }

        private struct Instance
        {
            public int Mesh;
            public Matrix4x4 Matrix;
            public int FirstSource;
        }

        private readonly List<MeshCopy> _meshes = new List<MeshCopy>();
        private readonly List<Instance> _instances = new List<Instance>();
        private readonly List<ProbeGeometrySource> _sources = new List<ProbeGeometrySource>();
        private readonly List<(Bounds bounds, int source)> _boxes = new List<(Bounds bounds, int source)>();
        private long _triangleCount;

        public IReadOnlyList<ProbeGeometrySource> Sources => _sources;
        public int InstanceCount => _instances.Count;
        public long TriangleCount => _triangleCount;

        public int AddMesh(Vector3[] vertices, int[][] submeshes)
        {
            _meshes.Add(new MeshCopy { Vertices = vertices, Submeshes = submeshes });
            return _meshes.Count - 1;
        }

        public void AddInstance(int mesh, Matrix4x4 matrix, IReadOnlyList<ProbeGeometrySource> submeshSources)
        {
            var copy = _meshes[mesh];
            if (submeshSources.Count != copy.Submeshes.Length)
                throw new ArgumentException($"Expected {copy.Submeshes.Length} submesh sources, got {submeshSources.Count}.");

            _instances.Add(new Instance { Mesh = mesh, Matrix = matrix, FirstSource = _sources.Count });
            _sources.AddRange(submeshSources);
            foreach (var indices in copy.Submeshes)
                _triangleCount += indices.Length / 3;
        }

        // A world-space box standing in for an object (12 triangles, outward normals).
        public void AddBox(Bounds bounds, ProbeGeometrySource source)
        {
            _sources.Add(source);
            _boxes.Add((bounds, _sources.Count - 1));
            _triangleCount += 12;
        }

        public int BoxCount => _boxes.Count;

        // Front-face normals follow Unity's rendering: a mirrored transform flips the winding, so the sign of the determinant flips the normal back.
        public ProbeTriangle[] BuildTriangles(CancellationToken cancel)
        {
            var result = new List<ProbeTriangle>((int)Math.Min(_triangleCount, int.MaxValue));
            foreach (var instance in _instances)
            {
                cancel.ThrowIfCancellationRequested();
                var mesh = _meshes[instance.Mesh];
                var world = new Vector3[mesh.Vertices.Length];
                for (int i = 0; i < world.Length; i++)
                    world[i] = instance.Matrix.MultiplyPoint3x4(mesh.Vertices[i]);

                float side = instance.Matrix.determinant < 0 ? -1f : 1f;
                for (int submesh = 0; submesh < mesh.Submeshes.Length; submesh++)
                {
                    int source = instance.FirstSource + submesh;
                    bool architecture = _sources[source].architecture;
                    var indices = mesh.Submeshes[submesh];
                    for (int i = 0; i < indices.Length; i += 3)
                    {
                        var a = world[indices[i]];
                        var b = world[indices[i + 1]];
                        var c = world[indices[i + 2]];
                        var cross = Vector3.Cross(b - a, c - a);
                        float length = cross.magnitude;
                        if (length < 1e-10f)
                            continue;
                        result.Add(new ProbeTriangle(a, b, c, cross * (side / length), source, architecture));
                    }
                }
            }
            foreach (var (bounds, source) in _boxes)
                AddBoxTriangles(result, bounds, source, _sources[source].architecture);
            return result.ToArray();
        }

        private static readonly int[][] BoxFaces =
        {
            new[] { 0, 4, 6, 2 }, new[] { 1, 3, 7, 5 },
            new[] { 0, 1, 5, 4 }, new[] { 2, 6, 7, 3 },
            new[] { 0, 2, 3, 1 }, new[] { 4, 5, 7, 6 },
        };

        private static void AddBoxTriangles(List<ProbeTriangle> result, Bounds bounds, int source, bool architecture)
        {
            var min = bounds.min; var max = bounds.max;
            var corners = new Vector3[8];
            for (int i = 0; i < 8; i++)
                corners[i] = new Vector3((i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z);
            foreach (var face in BoxFaces)
            {
                var normal = Vector3.Cross(corners[face[1]] - corners[face[0]], corners[face[2]] - corners[face[0]]).normalized;
                if (Vector3.Dot(normal, (corners[face[0]] + corners[face[2]]) * .5f - bounds.center) < 0f)
                    normal = -normal;
                result.Add(new ProbeTriangle(corners[face[0]], corners[face[1]], corners[face[2]], normal, source, architecture));
                result.Add(new ProbeTriangle(corners[face[0]], corners[face[2]], corners[face[3]], normal, source, architecture));
            }
        }
    }
}
