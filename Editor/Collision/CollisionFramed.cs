using System.Threading;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// A mesh as the generators that build along its own axes start from it (<see cref="CollisionProxy"/>,
    /// <see cref="CollisionCompound"/>, <see cref="CollisionShapes"/>): holes a flat cap closes closed first, since a
    /// missing underside is no opening, its corners in the frame of its large flat faces, and the measure of the air
    /// around it. What is made of it goes back into the node's frame through <see cref="CollisionShapes.World"/>.
    /// Plain data, safe on a worker.
    /// </summary>
    internal sealed class CollisionFramed
    {
        /// <summary>Why no collider can be made of the mesh, or null; with one, the rest may be missing.</summary>
        internal string error;
        internal Vector3[] axes;
        /// <summary>The corners along the axes, and the faces on them.</summary>
        internal Vector3[] positions;
        internal int[] indices;
        internal float diagonal;
        internal CollisionAir air;

        internal static CollisionFramed Read(Vector3[] positions, int[] indices, CancellationToken cancel = default)
        {
            var mesh = new CollisionFramed();
            var repaired = CollisionOpenRepair.Repair(positions, indices, CollisionMeshBuilder.OpenMeshes.CloseHoles, 0, cancel: cancel);
            if (!CollisionShapes.HasArea(repaired.positions, repaired.indices)) { mesh.error = "The mesh has no faces with area"; return mesh; }
            mesh.axes = CollisionFrame.Axes(repaired.positions, repaired.indices);
            mesh.indices = repaired.indices;
            mesh.positions = new Vector3[repaired.positions.Length];
            for (int v = 0; v < mesh.positions.Length; v++) mesh.positions[v] = CollisionShapes.Local(repaired.positions[v], mesh.axes);
            mesh.diagonal = CollisionSimplifier.Diagonal(mesh.positions);
            if (!(mesh.diagonal > 0)) { mesh.error = "The mesh has no size"; return mesh; }
            mesh.air = new CollisionAir(mesh.positions, mesh.indices, CollisionPiece.ClosedTriangles(mesh.positions.Length, mesh.indices));
            return mesh;
        }
    }
}
