using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Detached capture evidence. Arrays are read-only by contract for the lifetime of a
    /// build. No Unity objects, selection names or scene callbacks are consumed by reconstruction.</summary>
    internal sealed class StructureProxyInput
    {
        public Vector3[] Positions;
        public int[] Indices;
        public int[] FaceOwners;
        public int[] FaceMaterials;
        public int[] SourceTriangleIds;
        // Original flattened mesh triangle ordinal within each owner, unchanged by filtering.
        // Optional for legacy captures; required only for safe per-instance template reuse.
        public int[] FaceLocalTriangleIds;
        public StructureProxySourceOwner[] Owners;
        public StructureProxySourceNode[] Nodes;
        public Vector3 Up = Vector3.up;
    }

    [System.Serializable]
    internal struct StructureProxySourceOwner
    {
        public int NodeId;
        public Bounds LocalBounds;
        public Matrix4x4 LocalToCapture;
        // Authored mesh identity and detached local geometry content, never name classifiers.
        public string SourceMeshId;
        public string GeometrySignature;
    }

    [System.Serializable]
    internal struct StructureProxySourceNode
    {
        public int ParentId;
        public int SiblingIndex;
        // Provenance for reports only. It must never be used as a classification key.
        public string RelativePath;
    }
}
