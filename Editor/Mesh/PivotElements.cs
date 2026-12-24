// PivotElements.cs — the elements of one mesh and of its LODs, for reStruct: each element (a piece whose
// polygons share no point with another's, vertices at one place counted as one) coloured, matched across the
// LODs and picked by a click. The matching is the paint library's (VertexPaintModel: the lowest LOD's elements
// are the keys, an element of another LOD takes the key of the nearest by centre); picking one key picks that
// element on every LOD.
//
// Read on the main thread (Read: the meshes as the instance shows them, in its root's space), worked out on a
// worker (Work: elements, keys, a ray tree per LOD), drawn on the main thread (Overlay).
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    internal sealed class PivotElements
    {
        internal sealed class Lod
        {
            /// <summary>The node (an index into the target's nodes) and its name.</summary>
            public int node;
            public string name;
            /// <summary>Its LOD level from its name; -1 for a mesh with no LOD suffix.</summary>
            public int lodIndex;
            /// <summary>The mesh in the instance root's space, its name, and the map from its own space to the root's.</summary>
            public VertexPaintMesh mesh;
            public string meshName;
            public Matrix4x4 rootFromNode;
            /// <summary>The mesh's vertices in its own space, as read: what a pick hands the FBX write (a round trip through the
            /// root's space would lose the precision the match needs, far from the root).</summary>
            public Vector3[] localPositions;
            public TriangleBvh rays;
            /// <summary>The element of each triangle of mesh.AllTriangles.</summary>
            public int[] triangleKey;
            public int elements;
        }

        public readonly PivotTarget target;
        /// <summary>The node the elements were asked for.</summary>
        public readonly int node;
        public readonly List<Lod> lods = new List<Lod>();

        /// <summary>Another mesh the tab draws, in the instance root's space: a click on it in front of an element is not that element's.</summary>
        internal sealed class Occluder
        {
            /// <summary>Its source, as the target's shownSource names it.</summary>
            public Transform source;
            public Vector3[] positions;
            public int[] triangles;
            public TriangleBvh rays;
        }

        public readonly List<Occluder> occluders = new List<Occluder>();
        /// <summary>The number of keys: the lowest LOD's elements.</summary>
        public int keys;
        public bool Ready { get; private set; }

        PivotElements(PivotTarget target, int node)
        {
            this.target = target;
            this.node = node;
        }

        /// <summary>
        /// Main thread, a mesh a step (a UiJob's InSlices): the node's mesh and the meshes of its other LODs (its
        /// siblings of the same name but for the LOD suffix), as the instance shows them, then every other mesh the
        /// tab draws as an occluder. `found` gets the result at the end: null when the node shows no mesh.
        /// </summary>
        internal static IEnumerator<float> Reading(PivotTarget target, int node, System.Action<PivotElements> found)
        {
            found(null);
            if (target == null || node < 0 || node >= target.nodes.Count || !target.nodes[node].hasMesh) yield break;
            var picked = target.nodes[node];
            string key = MeshNaming.GroupKey(picked.name);
            bool lodded = MeshNaming.LodIndex(picked.name) >= 0;
            var elements = new PivotElements(target, node);
            int steps = target.nodes.Count + target.shown.Count;
            for (int i = 0; i < target.nodes.Count; i++)
            {
                var n = target.nodes[i];
                bool member = i == node || (lodded && n.hasMesh && n.parent == picked.parent && !MeshNaming.IsCollision(n.name)
                    && MeshNaming.LodIndex(n.name) >= 0 && MeshNaming.GroupKey(n.name) == key);
                if (!member) continue;
                int shown = target.shownSource.IndexOf(n.model);
                if (shown < 0 || shown >= target.shown.Count || target.shown[shown].mesh == null) continue;
                var (mesh, rootFromNode, _) = target.shown[shown];
                int lod = MeshNaming.LodIndex(n.name);
                elements.lods.Add(new Lod
                {
                    node = i,
                    name = n.name,
                    lodIndex = lod,
                    meshName = mesh.name,
                    rootFromNode = rootFromNode,
                    localPositions = LocalPositions(mesh),
                    mesh = VertexPaintMesh.Read(mesh, rootFromNode, Mathf.Max(0, lod), elements.lods.Count),
                });
                yield return (float)i / steps;
            }
            if (elements.lods.Count == 0) yield break;
            elements.lods.Sort((a, b) => a.lodIndex.CompareTo(b.lodIndex));

            // Every other mesh the tab may draw, its LODs' siblings left out (the tab draws one LOD of them).
            var members = new HashSet<Transform>();
            foreach (var lod in elements.lods) members.Add(target.nodes[lod.node].model);
            for (int k = 0; k < target.shown.Count && k < target.shownSource.Count; k++)
            {
                var source = target.shownSource[k];
                var (mesh, rootFromNode, _) = target.shown[k];
                if (mesh == null || members.Contains(source)) continue;
                var readable = MeshAccess.Readable(mesh, out bool isCopy);
                try
                {
                    if (readable != null)
                    {
                        var positions = readable.vertices;
                        for (int i = 0; i < positions.Length; i++) positions[i] = rootFromNode.MultiplyPoint3x4(positions[i]);
                        elements.occluders.Add(new Occluder { source = source, positions = positions, triangles = readable.triangles });
                    }
                }
                finally { if (isCopy && readable != null) Object.DestroyImmediate(readable); }
                yield return (float)(target.nodes.Count + k) / steps;
            }
            found(elements);
        }

        /// <summary>Worker: every LOD's elements, their keys and a tree for the rays of a click.</summary>
        internal void Work(CancellationToken cancel)
        {
            var model = new VertexPaintModel(lods.ConvertAll(l => l.mesh));
            int referenceLod = int.MaxValue;
            foreach (var lod in lods) referenceLod = Mathf.Min(referenceLod, lod.mesh.lodIndex);
            keys = 0;
            foreach (var lod in lods)
            {
                cancel.ThrowIfCancellationRequested();
                var mesh = model.meshes[lods.IndexOf(lod)];
                lod.elements = mesh.ElementCenters.Length;
                if (mesh.lodIndex == referenceLod) keys += lod.elements;
                var triangles = mesh.AllTriangles;
                lod.triangleKey = new int[triangles.Length / 3];
                for (int t = 0; t < lod.triangleKey.Length; t++) lod.triangleKey[t] = mesh.ElementKey(triangles[t * 3]);
                lod.rays = new TriangleBvh(mesh.positions, triangles, cancel);
            }
            foreach (var occluder in occluders)
            {
                cancel.ThrowIfCancellationRequested();
                occluder.rays = new TriangleBvh(occluder.positions, occluder.triangles, cancel);
            }
            Ready = true;
        }

        /// <summary>The key of the element a ray (in the instance root's space) meets first on a LOD; -1 for none.</summary>
        internal int KeyAt(int lod, Vector3 origin, Vector3 direction, out float distance)
        {
            distance = float.MaxValue;
            if (!Ready || lod < 0 || lod >= lods.Count) return -1;
            var hit = lods[lod].rays.Raycast(origin, direction.normalized, float.MaxValue);
            if (hit.triangleIndex < 0) return -1;
            distance = hit.t;
            return lods[lod].triangleKey[hit.triangleIndex];
        }

        /// <summary>Whether a mesh the tab draws, but for those `skip` leaves out, meets the ray nearer than `distance`.</summary>
        internal bool Occluded(Vector3 origin, Vector3 direction, float distance, System.Func<Transform, bool> skip)
        {
            if (!Ready) return false;
            var dir = direction.normalized;
            foreach (var occluder in occluders)
            {
                if (occluder.rays == null || skip(occluder.source)) continue;
                if (occluder.rays.Raycast(origin, dir, distance).triangleIndex >= 0) return true;
            }
            return false;
        }

        /// <summary>How many elements of a LOD have one of the keys.</summary>
        internal int Count(int lod, ICollection<int> picked)
        {
            return Ready && picked.Count > 0 ? Count(lods[lod].mesh, picked) : 0;
        }

        // Over the elements, not their vertices: an element has one key, and none is without a vertex.
        internal static int Count(VertexPaintMesh mesh, ICollection<int> picked)
        {
            int count = 0;
            for (int e = 0; e < mesh.ElementCenters.Length; e++)
                if (picked.Contains(mesh.elementKeys != null ? mesh.elementKeys[e] : e)) count++;
            return count;
        }

        static Vector3[] LocalPositions(Mesh mesh)
        {
            var readable = MeshAccess.Readable(mesh, out bool isCopy);
            try { return readable != null ? readable.vertices : System.Array.Empty<Vector3>(); }
            finally { if (isCopy && readable != null) Object.DestroyImmediate(readable); }
        }

        /// <summary>The places of a LOD's vertices whose element has one of the keys (or, with <paramref name="others"/>, has
        /// none of them), in its mesh's own space.</summary>
        internal Vector3[] PickedPlaces(int lod, ICollection<int> picked, bool others = false)
        {
            if (!Ready || picked.Count == 0) return System.Array.Empty<Vector3>();
            var l = lods[lod];
            var places = new List<Vector3>();
            for (int v = 0; v < l.mesh.VertexCount && v < l.localPositions.Length; v++)
                if (picked.Contains(l.mesh.ElementKey(v)) != others) places.Add(l.localPositions[v]);
            return places.ToArray();
        }

        /// <summary>Main thread: a LOD's mesh in the instance root's space, each vertex coloured by its element.</summary>
        internal Mesh Overlay(int lod)
        {
            var mesh = lods[lod].mesh;
            var overlay = new Mesh { name = "reStruct elements", hideFlags = HideFlags.HideAndDontSave };
            if (mesh.VertexCount > 65535) overlay.indexFormat = IndexFormat.UInt32;
            overlay.vertices = mesh.positions;
            overlay.triangles = mesh.AllTriangles;
            return overlay;
        }

        /// <summary>The colours of a LOD's overlay: each element its own, the picked ones lit.</summary>
        internal Color[] Colours(int lod, ICollection<int> picked)
        {
            var mesh = lods[lod].mesh;
            var colours = new Color[mesh.VertexCount];
            for (int v = 0; v < colours.Length; v++)
            {
                int key = mesh.ElementKey(v);
                colours[v] = picked.Contains(key) ? PivotPalette.ElementPicked : PivotPalette.Element(key);
            }
            return colours;
        }
    }
}
