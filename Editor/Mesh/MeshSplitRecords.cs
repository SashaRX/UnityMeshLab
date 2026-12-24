// MeshSplitRecords.cs — which FBX node a Split by Material took apart, for the save that writes it into the file.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// What a Split by Material of an FBX-backed renderer made, by each part's mesh: the file, the
    /// node it took apart, the submeshes the part holds and their material at the split, the
    /// part's name, and whether the parts went under the node (it stays as their container) or
    /// beside it (it leaves the file). The FBX save writes each part as a node of its own and
    /// takes the source node's mesh out of the file, or says why it cannot (a node it cannot tell,
    /// a merge not saved yet). Records live as long as the editor session, like the scene objects
    /// they describe; a record is a few names per part.
    /// </summary>
    sealed class MeshSplitRecords : ScriptableSingleton<MeshSplitRecords>
    {
        [Serializable]
        internal sealed class Record
        {
            public Mesh part;
            public string fbxPath;
            /// <summary>The node taken apart and the FBX mesh it showed.</summary>
            public MeshMergeRecords.Part source;
            /// <summary>The submesh of the source the part holds, the first of them when it holds two.</summary>
            public int submesh;
            /// <summary>Every submesh the part holds, in its own submeshes' order, where it holds the quads and the triangles of one material (Keep Quads).</summary>
            public int[] submeshes;
            /// <summary>The part's object and node name.</summary>
            public string name;
            /// <summary>The submesh's material at the split: what the part's node takes unless its renderer was given another since.</summary>
            public Material material;
            /// <summary>The parts sit under the source object, which stays as their container.</summary>
            public bool underSource;
            /// <summary>Why the file cannot take this split; null or empty when it can (a domain reload brings null back as empty).</summary>
            public string refusal;
            /// <summary>
            /// The part's <see cref="MeshMergeRecords.Content"/> as the split made it from the file's
            /// untouched mesh; empty when the source was an edit.
            /// </summary>
            public string made;
            /// <summary>The split this part is one of: every part of it carries the same id.</summary>
            public string splitId;

            internal int[] Submeshes => submeshes != null && submeshes.Length > 0 ? submeshes : new[] { submesh };

            internal bool Refused => !string.IsNullOrEmpty(refusal);

            /// <summary>Whether <paramref name="result"/> is the part as the split made it from the file's mesh and not changed since.</summary>
            internal bool Untouched(Mesh result) => MeshMergeRecords.IsUntouched(made, result);
        }

        [SerializeField] List<Record> records = new List<Record>();

        /// <summary>Records <paramref name="record"/> for its part's mesh, replacing an earlier record of that mesh.</summary>
        internal static void Add(Record record)
        {
            if (record?.part == null) return;
            instance.records.RemoveAll(r => r.part == record.part);
            instance.records.Add(record);
        }

        /// <summary>The split that made <paramref name="part"/> from a node of <paramref name="fbxPath"/>; null when there is none.</summary>
        internal static Record Find(Mesh part, string fbxPath)
        {
            if (part == null || string.IsNullOrEmpty(fbxPath) || EditorUtility.IsPersistent(part)) return null;
            return instance.records.Find(r => r.part == part && string.Equals(r.fbxPath, fbxPath, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The parts of the split <paramref name="splitId"/> whose meshes live (an Undo of the split takes them away).</summary>
        internal static List<Record> PartsOf(string splitId)
            => string.IsNullOrEmpty(splitId) ? new List<Record>() : instance.records.FindAll(r => r.splitId == splitId && r.part != null);

        /// <summary>The FBX a split took <paramref name="part"/> from; null when no split made it.</summary>
        internal static string FileOf(Mesh part)
        {
            if (part == null || EditorUtility.IsPersistent(part)) return null;
            return instance.records.Find(r => r.part == part)?.fbxPath;
        }

        /// <summary>
        /// The record of every part of a split of <paramref name="entry"/>'s renderer into the FBX its
        /// mesh is imported from; empty when the mesh is not an FBX's. <paramref name="parts"/> are the
        /// created parts with their submeshes and the submeshes' material, <paramref name="contents"/> what each part holds
        /// when <see cref="KeepsContent"/>.
        /// </summary>
        internal static List<Record> ForSplit(MeshEntry entry, IReadOnlyList<(Mesh mesh, List<int> submeshes, Material material)> parts, bool underSource,
            IReadOnlyDictionary<Mesh, string> contents)
        {
            var records = new List<Record>();
            string fbxPath = entry?.fbxMesh != null ? AssetDatabase.GetAssetPath(entry.fbxMesh) : null;
            if (!SidecarStore.IsFbxPath(fbxPath) || entry.renderer == null) return records;
            var source = MeshMergeRecords.PartOf(entry, fbxPath);
            string refusal = Refusal(entry, fbxPath, source);
            source ??= new MeshMergeRecords.Part { meshName = entry.fbxMesh.name, nodeName = entry.renderer.name };
            string splitId = Guid.NewGuid().ToString("N");
            foreach (var (mesh, submeshes, material) in parts)
                records.Add(new Record
                {
                    part = mesh, fbxPath = fbxPath, source = source, submesh = submeshes[0], submeshes = submeshes.ToArray(), name = mesh.name,
                    material = material, underSource = underSource, refusal = refusal,
                    made = contents.TryGetValue(mesh, out string content) ? content : "", splitId = splitId,
                });
            return records;
        }

        /// <summary>Whether the parts of the entry's mesh are the file's own polygons, which a record knows by what they hold.</summary>
        internal static bool KeepsContent(MeshEntry entry)
            => entry?.fbxMesh != null && SidecarStore.IsFbxPath(AssetDatabase.GetAssetPath(entry.fbxMesh)) && MeshMergeRecords.FileInputUntouched(entry);

        // Why a split of the entry's node cannot be written into its file, or null when it can.
        static string Refusal(MeshEntry entry, string fbxPath, MeshMergeRecords.Part source)
        {
            string file = System.IO.Path.GetFileName(fbxPath);
            if (source == null)
                return $"'{entry.renderer.name}' was split, but which node of '{file}' it is cannot be told (no prefab instance of the model, and its mesh is shown by several nodes or none)";
            if (MeshMergeRecords.Find(entry.sceneEditMesh, fbxPath) != null)
                return $"'{entry.renderer.name}' was split after a merge that is not saved yet; save the merge into '{file}' first, then split";
            return null;
        }
    }
}
