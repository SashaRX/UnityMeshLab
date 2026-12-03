using System;
using UnityEngine;
using UnityEngine.Rendering;
namespace SashaRX.UnityMeshLab
{
    internal enum StructureProxyPreviewView { Source, Generated }

    /// <summary>Owns only meshes it creates from detached arrays. Never accepts an authored Mesh.</summary>
    internal sealed class StructureProxyPreviewMeshes : IDisposable
    {
        internal Mesh Source { get; private set; }
        internal Mesh Generated { get; private set; }
        internal void SetSource(Vector3[] vertices, int[] indices)
        {
            var replacement = Create(vertices, indices, "SOURCE snapshot (diagnostic only)");
            Dispose(); Source = replacement;
        }
        internal void SetGenerated(Vector3[] vertices, int[] indices)
        {
            var replacement = Create(vertices, indices, "GENERATED geometry (diagnostic only)");
            ClearGenerated(); Generated = replacement;
        }
        internal void ClearGenerated()
        { if (Generated) UnityEngine.Object.DestroyImmediate(Generated); Generated = null; }
        internal static bool DrawSource(StructureProxyPreviewView mode) => mode == StructureProxyPreviewView.Source;
        internal static bool DrawGenerated(StructureProxyPreviewView mode, bool certified) => mode == StructureProxyPreviewView.Generated && certified;
        internal MeshViewport3D.Item[] Items(StructureProxyPreviewView mode, bool certified, bool wireOnly)
        {
            var mesh = DrawSource(mode) ? Source : DrawGenerated(mode, certified) ? Generated : null;
            return mesh ? new[] { new MeshViewport3D.Item(mesh, Matrix4x4.identity) { WireOnly = wireOnly } }
                : Array.Empty<MeshViewport3D.Item>();
        }
        static Mesh Create(Vector3[] vertices, int[] indices, string name)
        {
            Mesh mesh = null;
            try {
                mesh = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave,
                    indexFormat = vertices.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
                mesh.vertices = vertices; mesh.triangles = indices;
                mesh.RecalculateBounds(); mesh.RecalculateNormals(); return mesh;
            }
            catch { if (mesh) UnityEngine.Object.DestroyImmediate(mesh); throw; }
        }
        public void Dispose()
        { ClearGenerated(); if (Source) UnityEngine.Object.DestroyImmediate(Source); Source = null; }
    }
}
