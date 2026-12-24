// ModelInstance.cs — a model opened as an instance in a preview scene of its own, for a batch that makes its LODs, its
// lightmap UV or its collision (ModelLods, UvTransferWorkflow.MakeForModel, CollisionMeshTool.MakeForModel): which of its
// meshes the batch takes, and its Undo records dropped before it goes.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class ModelInstance
    {
        /// <summary>
        /// The LOD group the model's meshes are read through: every mesh a MeshRenderer draws but the collision meshes. A
        /// model with none: one made here, on the instance alone, with every mesh in its one level. A model with one: its
        /// own, and in <paramref name="leftOut"/> the meshes it shows at no level, which each caller treats by a rule of its
        /// own. Null with <paramref name="refusal"/> for a model with no mesh or several groups. <paramref name="what"/>: what the
        /// batch makes, as the refusals say it ("levels", "a collider").
        /// </summary>
        internal static LODGroup Group(GameObject root, string what, out List<Renderer> leftOut, out string refusal)
        {
            var own = Sources(root, what, out var meshes, out leftOut, out refusal);
            if (refusal != null || own != null) return own;
            var made = root.AddComponent<LODGroup>();
            made.SetLODs(new[] { new LOD(.01f, meshes.ToArray()) });
            return made;
        }

        /// <summary>
        /// What <see cref="Group"/> takes, read of an instance or of the model's asset and nothing changed: the
        /// <paramref name="meshes"/>, and the model's own LOD group (null: it has none yet, or it is refused).
        /// </summary>
        internal static LODGroup Sources(GameObject root, string what, out List<Renderer> meshes, out List<Renderer> leftOut, out string refusal)
        {
            refusal = null;
            leftOut = new List<Renderer>();
            meshes = root.GetComponentsInChildren<MeshFilter>(true)
                .Where(filter => filter.sharedMesh != null && !MeshNaming.IsCollision(filter.name))
                .Select(filter => filter.GetComponent<MeshRenderer>()).Where(renderer => renderer != null)
                .Cast<Renderer>().ToList();
            if (meshes.Count == 0)
            {
                refusal = $"the model has no mesh to make {what} of";
                return null;
            }
            var groups = root.GetComponentsInChildren<LODGroup>(true);
            if (groups.Length == 0) return null;
            if (groups.Length > 1)
            {
                refusal = SeveralGroups(groups.Length, what);
                return null;
            }
            var held = new HashSet<Renderer>(groups[0].GetLODs().SelectMany(level => level.renderers ?? Array.Empty<Renderer>()));
            leftOut.AddRange(meshes.Where(renderer => !held.Contains(renderer)));
            return groups[0];
        }

        /// <summary>Why a batch makes nothing of a model with <paramref name="groups"/> LOD groups; <paramref name="what"/> as in <see cref="Group"/>.</summary>
        internal static string SeveralGroups(int groups, string what) => $"the model has {groups} LOD groups; a batch makes {what} of a model with one or none";

        /// <summary>Takes the instance's objects and components out of the Undo stack: no Undo of the user's steps back into them.</summary>
        internal static void ClearUndo(GameObject root)
        {
            if (root == null) return;
            foreach (var part in root.GetComponentsInChildren<Transform>(true))
            {
                Undo.ClearUndo(part.gameObject);
                foreach (var component in part.GetComponents<Component>())
                    if (component != null) Undo.ClearUndo(component);
            }
        }
    }
}
