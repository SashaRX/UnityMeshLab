// MeshMergeRecords.cs — which FBX nodes a Merge took in, for the save that writes it into the file.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// What a Merge Same-Material of FBX-backed renderers made, by its merged mesh: the file, the
    /// node that kept its object and took the merged geometry, and the nodes whose objects the
    /// merge removed. The merged mesh is the kept renderer's scene edit of its imported mesh
    /// (<see cref="SceneEditRegistry"/>), so the FBX save writes it as that node's new geometry;
    /// this record tells the save to remove the other nodes from the file as well, or why it
    /// cannot (a part from another file or none). Records live as long as the editor session,
    /// like the scene edits they describe; none is dropped, not even one whose merged mesh is gone
    /// (Undo, a save that released it): an Undo can bring that mesh back, and the save of it must
    /// still remove the merged-away nodes. A record is a few names, one per merge made.
    /// </summary>
    sealed class MeshMergeRecords : ScriptableSingleton<MeshMergeRecords>
    {
        /// <summary>A node of the file as a renderer stands for it.</summary>
        [Serializable]
        internal sealed class Part
        {
            /// <summary>The FBX mesh the renderer showed, as Unity imported it.</summary>
            public string meshName;
            /// <summary>The model node the renderer is: its original prefab source's name, else the one node that shows its mesh.</summary>
            public string nodeName;
        }

        [Serializable]
        internal sealed class Record
        {
            public Mesh merged;
            public string fbxPath;
            public Part kept;
            public List<Part> absorbed = new List<Part>();
            /// <summary>Why the file cannot take this merge as an edit; null or empty when it can (a domain reload brings null back as empty).</summary>
            public string refusal;
            /// <summary>
            /// The merged mesh's <see cref="Content"/> as the merge made it from the file's untouched
            /// meshes; empty when an input was an edit (its faces or channels are not the file's).
            /// </summary>
            public string made;

            /// <summary>Whether the file cannot take this merge: <see cref="refusal"/> holds a reason.</summary>
            internal bool Refused => !string.IsNullOrEmpty(refusal);

            /// <summary>
            /// Whether <paramref name="result"/> is the merge as made from the file's meshes and not
            /// changed since: the save may then copy the file's own polygons for it.
            /// </summary>
            internal bool Untouched(Mesh result) => IsUntouched(made, result);

            /// <summary>Refuses the merge for <paramref name="why"/>, unless it is refused already or <paramref name="why"/> is empty.</summary>
            internal void Refuse(string why)
            {
                if (!Refused && !string.IsNullOrEmpty(why)) refusal = why;
            }
        }

        [SerializeField] List<Record> records = new List<Record>();

        internal static int Count => instance.records.Count;

        /// <summary>Records <paramref name="record"/> for its merged mesh, replacing an earlier record of that mesh.</summary>
        internal static void Add(Record record)
        {
            if (record?.merged == null) return;
            var records = instance.records;
            records.RemoveAll(r => r.merged == record.merged);
            records.Add(record);
        }

        /// <summary>
        /// <paramref name="to"/> replaces <paramref name="from"/> as the renderer's scene edit (a
        /// Cleanup edit of a merge's working copy, a copy of a shared edit): it carries the merge
        /// that made <paramref name="from"/>, which keeps its record for the Undo that brings it back.
        /// </summary>
        internal static void Carry(Mesh from, Mesh to)
        {
            if (from == null || to == null || from == to) return;
            var earlier = instance.records.Find(r => r.merged == from);
            if (earlier == null) return;
            Add(new Record { merged = to, fbxPath = earlier.fbxPath, kept = earlier.kept, absorbed = new List<Part>(earlier.absorbed), refusal = earlier.refusal, made = earlier.made });
        }

        /// <summary>
        /// A hash of everything of <paramref name="mesh"/> a save writes: positions, normals,
        /// tangents, colours, the eight UV channels and each submesh's topology and indices.
        /// Empty for no mesh. A mesh imported without Read/Write is read through a copy.
        /// </summary>
        internal static string Content(Mesh mesh)
        {
            if (mesh == null) return "";
            var readable = MeshAccess.Readable(mesh, out bool isCopy);
            try
            {
                var hash = new Hash128();
                AppendArray(ref hash, readable.vertices);
                AppendArray(ref hash, readable.normals);
                AppendArray(ref hash, readable.tangents);
                AppendArray(ref hash, readable.colors);
                var uv = new List<Vector4>();
                for (int channel = 0; channel < 8; channel++)
                {
                    readable.GetUVs(channel, uv);
                    AppendArray(ref hash, uv.ToArray());
                }
                hash.Append(readable.subMeshCount);
                for (int s = 0; s < readable.subMeshCount; s++)
                {
                    hash.Append((int)readable.GetTopology(s));
                    AppendArray(ref hash, readable.GetIndices(s));
                }
                return hash.ToString();
            }
            finally
            {
                if (isCopy) UnityEngine.Object.DestroyImmediate(readable);
            }
        }

        static void AppendArray<T>(ref Hash128 hash, T[] values) where T : unmanaged
        {
            hash.Append(values?.Length ?? 0);
            if (values != null && values.Length > 0) hash.Append(values);
        }

        internal static bool IsUntouched(string made, Mesh result)
            => !string.IsNullOrEmpty(made) && result != null && made == Content(result);

        /// <summary>
        /// Whether the mesh <paramref name="entry"/>'s renderer brings into a split or merge is the
        /// file's own: the imported mesh, a copy of it with nothing changed, or an earlier merge
        /// untouched since. An edit (Cleanup, Weld, a transfer) is not: the save keeps its changes
        /// and cannot copy the file's polygons for it.
        /// </summary>
        internal static bool FileInputUntouched(MeshEntry entry)
        {
            var imported = entry?.fbxMesh;
            var input = entry?.originalMesh ?? imported;
            if (input == null || imported == null) return false;
            if (input == imported) return true;
            var earlier = Find(input, AssetDatabase.GetAssetPath(imported));
            return earlier != null ? earlier.Untouched(input) : Content(input) == Content(imported);
        }

        /// <summary>The merge that made <paramref name="merged"/> from nodes of <paramref name="fbxPath"/>; null when there is none.</summary>
        internal static Record Find(Mesh merged, string fbxPath)
        {
            if (merged == null || string.IsNullOrEmpty(fbxPath)) return null;
            return instance.records.Find(r => r.merged == merged && string.Equals(r.fbxPath, fbxPath, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The node of the FBX that <paramref name="entry"/>'s renderer stands for, when its mesh is
        /// imported from <paramref name="fbxPath"/>; null otherwise (a generated mesh, another file).
        /// </summary>
        internal static Part PartOf(MeshEntry entry, string fbxPath)
        {
            var imported = entry?.fbxMesh;
            if (imported == null || entry.renderer == null || string.IsNullOrEmpty(fbxPath) || !EditorUtility.IsPersistent(imported)
                || !string.Equals(AssetDatabase.GetAssetPath(imported), fbxPath, StringComparison.OrdinalIgnoreCase))
                return null;
            // A prefab instance's child may be renamed, at any level of nested prefabs: its
            // model node is its original source's name.
            bool instanceOfModel = PrefabUtility.GetCorrespondingObjectFromSource(entry.renderer) != null;
            var original = instanceOfModel ? PrefabUtility.GetCorrespondingObjectFromOriginalSource(entry.renderer) : null;
            if (original != null)
            {
                // The source node must be of the mesh's own file: an instance of another model
                // showing this file's mesh names no node of it.
                if (!string.Equals(AssetDatabase.GetAssetPath(original), fbxPath, StringComparison.OrdinalIgnoreCase)) return null;
                return new Part { meshName = imported.name, nodeName = original.name };
            }
            return UnpackedPart(imported, fbxPath);
        }

        // An object no prefab instance of the model is known by its name only. Its mesh shown by
        // one node of the model is that node, whatever the object is called. Among several nodes
        // its name tells nothing (it may be renamed, or named as another of them): which node it
        // is cannot be told (null), and so for a mesh the model does not show.
        static Part UnpackedPart(Mesh imported, string fbxPath)
        {
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            var nodes = new List<string>();
            if (root != null)
                foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
                    if (filter.sharedMesh == imported) nodes.Add(filter.name);
            return nodes.Count == 1 ? new Part { meshName = imported.name, nodeName = nodes[0] } : null;
        }
    }
}
