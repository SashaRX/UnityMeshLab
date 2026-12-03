using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Exact-position, owner-scoped edge domains. Vertex contacts are a separate
    /// protected assembly relation, never authority to weld cracks or replace a surface.</summary>
    internal static class StructureProxySourceComponents
    {
        internal sealed class Capture
        {
            readonly Vector3[] positions;
            readonly int[] indices, owners, sourceIds, localIds, materials, nodes;
            internal int FaceCount => owners.Length;
            internal int VertexCount => positions.Length;
            internal Vector3 Position(int vertex) => positions[vertex];
            internal int Vertex(int corner) => indices[corner];
            internal int Owner(int face) => owners[face];
            internal int SourceId(int face) => sourceIds[face];
            internal int LocalId(int face) => localIds[face];
            internal int Material(int face) => materials[face];
            internal int Node(int face) => nodes[face];
            internal Vector3[] CopyPositions() => (Vector3[])positions.Clone();

            internal Capture(StructureProxyInput input, int maximumFaces, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (input == null || input.Positions == null || input.Indices == null ||
                    input.Indices.Length % 3 != 0 || input.FaceOwners == null || input.SourceTriangleIds == null)
                    throw new ArgumentException("Complete positions, triangle indices and face provenance required.");
                int count = input.Indices.Length / 3;
                if (maximumFaces < 1 || count > maximumFaces || input.Positions.Length > (long)maximumFaces * 3 || input.FaceOwners.Length != count ||
                    input.SourceTriangleIds.Length != count ||
                    input.FaceLocalTriangleIds != null && input.FaceLocalTriangleIds.Length != count ||
                    input.FaceMaterials != null && input.FaceMaterials.Length != count)
                    throw new ArgumentException("Invalid provenance lengths or capture face limit exceeded.");
                positions = (Vector3[])input.Positions.Clone(); indices = (int[])input.Indices.Clone();
                owners = (int[])input.FaceOwners.Clone(); sourceIds = (int[])input.SourceTriangleIds.Clone();
                localIds = input.FaceLocalTriangleIds == null ? Enumerable.Repeat(-1, count).ToArray() : (int[])input.FaceLocalTriangleIds.Clone();
                materials = input.FaceMaterials == null ? Enumerable.Repeat(-1, count).ToArray() : (int[])input.FaceMaterials.Clone();
                nodes = new int[count];
                for (int v = 0; v < positions.Length; ++v) {
                    if ((v & 1023) == 0) token.ThrowIfCancellationRequested();
                    var p = positions[v];
                    if (!Finite(p.x) || !Finite(p.y) || !Finite(p.z)) throw new ArgumentException("Nonfinite source position.");
                }
                var ids = new HashSet<(int, int)>();
                for (int f = 0; f < count; ++f) {
                    if ((f & 1023) == 0) token.ThrowIfCancellationRequested();
                    if (owners[f] < 0 || sourceIds[f] < 0 || !ids.Add((owners[f], sourceIds[f])))
                        throw new ArgumentException("Source IDs must be nonnegative and unique within each owner.");
                    if (input.Owners != null && owners[f] >= input.Owners.Length) throw new ArgumentException("Owner out of range.");
                    nodes[f] = input.Owners == null ? -1 : input.Owners[owners[f]].NodeId;
                    for (int k = 0; k < 3; ++k)
                        if ((uint)indices[f * 3 + k] >= (uint)positions.Length) throw new ArgumentException("Source index out of range.");
                }
                token.ThrowIfCancellationRequested();
            }
        }

        internal sealed class Component
        {
            internal readonly string Id, Fingerprint;
            internal readonly int OwnerId, NodeId;
            internal readonly ReadOnlyCollection<int> Faces;
            internal readonly int AssemblyId;
            internal Component(Capture source, List<int> faces, int assemblyId = -1, CancellationToken token = default)
            {
                AssemblyId = assemblyId;
                // Internal constructors are also used by certificate providers/tests.
                // Never retain or sort a caller-owned mutable face list.
                faces = new List<int>(faces);
                faces.Sort((a, b) => source.SourceId(a).CompareTo(source.SourceId(b)));
                Faces = faces.AsReadOnly(); OwnerId = source.Owner(faces[0]); NodeId = source.Node(faces[0]);
                Id = OwnerId + ":" + source.SourceId(faces[0]);
                using (var stream = new MemoryStream()) {
                    using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) {
                        foreach (int f in faces) {
                            if ((f & 1023) == 0) token.ThrowIfCancellationRequested();
                            writer.Write(source.Owner(f)); writer.Write(source.Node(f)); writer.Write(source.SourceId(f));
                            writer.Write(source.LocalId(f)); writer.Write(source.Material(f));
                            for (int k = 0; k < 3; ++k) {
                                int vertex = source.Vertex(f * 3 + k); writer.Write(vertex);
                                var p = source.Position(vertex);
                                writer.Write(p.x); writer.Write(p.y); writer.Write(p.z);
                            }
                        }
                    }
                    using (var hash = SHA256.Create()) Fingerprint = BitConverter.ToString(hash.ComputeHash(stream.ToArray())).Replace("-", "").ToLowerInvariant();
                }
            }
        }

        internal sealed class Inventory
        {
            internal readonly Capture Source;
            internal readonly ReadOnlyCollection<Component> Components;
            internal readonly ReadOnlyCollection<int> FaceComponents, PositionSlots;
            internal readonly ReadOnlyCollection<byte> RequiredLocks;
            internal readonly int AssemblyCount;
            internal Inventory(Capture source, List<Component> components, int[] faceComponents,
                int[] positionSlots, byte[] requiredLocks, int assemblyCount)
            {
                Source = source; Components = new List<Component>(components).AsReadOnly();
                FaceComponents = Array.AsReadOnly((int[])faceComponents.Clone());
                PositionSlots = Array.AsReadOnly((int[])positionSlots.Clone());
                RequiredLocks = Array.AsReadOnly((byte[])requiredLocks.Clone()); AssemblyCount = assemblyCount;
            }
        }

        internal static Inventory Build(StructureProxyInput input, int maximumFaces, CancellationToken token = default)
        {
            var source = new Capture(input, maximumFaces, token);
            var slots = MeshGeometry.WeldPositions(source.CopyPositions(), out int slotCount);
            token.ThrowIfCancellationRequested();
            var groups = new DisjointSet(source.FaceCount);
            var firstEdge = new Dictionary<(int, int, int), int>();
            for (int f = 0; f < source.FaceCount; ++f) {
                if ((f & 1023) == 0) token.ThrowIfCancellationRequested();
                for (int k = 0; k < 3; ++k) {
                    int a = slots[source.Vertex(f * 3 + k)], b = slots[source.Vertex(f * 3 + (k + 1) % 3)];
                    var key = (source.Owner(f), Math.Min(a, b), Math.Max(a, b));
                    if (firstEdge.TryGetValue(key, out int other)) groups.Union(f, other); else firstEdge.Add(key, f);
                }
            }
            var byRoot = new Dictionary<int, List<int>>();
            for (int f = 0; f < source.FaceCount; ++f) {
                if ((f & 1023) == 0) token.ThrowIfCancellationRequested();
                int root = groups.Find(f);
                if (!byRoot.TryGetValue(root, out var list)) byRoot.Add(root, list = new List<int>());
                list.Add(f);
            }
            var components = byRoot.Values.Select(faces => new Component(source, faces, token: token)).OrderBy(c => c.OwnerId)
                .ThenBy(c => source.SourceId(c.Faces[0])).ToList();
            var faceComponents = new int[source.FaceCount];
            for (int i = 0; i < components.Count; ++i) foreach (int f in components[i].Faces) faceComponents[f] = i;
            var assemblies = new DisjointSet(components.Count);
            var firstSlot = Enumerable.Repeat(-1, slotCount).ToArray(); var sharedSlot = new bool[slotCount];
            for (int f = 0; f < source.FaceCount; ++f) {
                if ((f & 1023) == 0) token.ThrowIfCancellationRequested();
                for (int k = 0; k < 3; ++k) {
                    int slot = slots[source.Vertex(f * 3 + k)], component = faceComponents[f];
                    if (firstSlot[slot] < 0) firstSlot[slot] = component;
                    else if (firstSlot[slot] != component) { sharedSlot[slot] = true; assemblies.Union(firstSlot[slot], component); }
                }
            }
            // Lock the complete incident face stars, not only a point. All render wedges
            // at their exact positions receive the same constraint, even across owners.
            var starSlots = new bool[slotCount];
            for (int f = 0; f < source.FaceCount; ++f) {
                if ((f & 1023) == 0) token.ThrowIfCancellationRequested();
                bool shared = false;
                for (int k = 0; k < 3; ++k) shared |= sharedSlot[slots[source.Vertex(f * 3 + k)]];
                if (shared) for (int k = 0; k < 3; ++k) starSlots[slots[source.Vertex(f * 3 + k)]] = true;
            }
            var locks = new byte[source.VertexCount];
            for (int i = 0; i < locks.Length; ++i) if (starSlots[slots[i]]) locks[i] = MeshoptNative.VertexLock;
            var labels = assemblies.Labels(out int assemblyCount);
            for (int i = 0; i < components.Count; ++i) components[i] = new Component(source, components[i].Faces.ToList(), labels[i], token);
            token.ThrowIfCancellationRequested();
            return new Inventory(source, components, faceComponents, slots, locks, assemblyCount);
        }

        internal static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
