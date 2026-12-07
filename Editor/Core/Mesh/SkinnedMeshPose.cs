// SkinnedMeshPose.cs — a skinned mesh baked in the pose its bones hold now, for every reader of a
// scene's meshes (Remesh capture, Visibility).
using System;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class SkinnedMeshPose
    {
        /// <summary>BakeMesh after forcing a skinning re-evaluation. In edit mode BakeMesh
        /// returns the LAST evaluated pose, which can predate the current bone transforms
        /// (every part at its authored origin); reassigning the bone list marks the skinning
        /// dirty. Renderer scale is compensated; the caller applies the transform once.</summary>
        internal static void Bake(SkinnedMeshRenderer skin, Mesh mesh)
        {
            var bones = skin.bones;
            skin.bones = Array.Empty<Transform>();
            skin.bones = bones;
            skin.BakeMesh(mesh, true);
        }
    }
}
