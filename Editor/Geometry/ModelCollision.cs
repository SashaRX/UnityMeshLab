// ModelCollision.cs — a model's collision made by a plan and written into its FBX with no tab shown: what
// the making came to, and the way to it for code that is no tab (the Prepare chain's Collision step).
//
// The making is the Collision tab's own (CollisionMeshTool.MakeForModel, in CollisionMeshTool.Batch.cs),
// which gives it here when the editor loads: a step asks through Make and never names the tab.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>What making a model's collision came to.</summary>
    internal sealed class ModelCollision
    {
        /// <summary>Why nothing was written, or null. The model is as it was.</summary>
        internal string refusal;
        /// <summary>The model's FBX holds the collision now.</summary>
        internal bool written;
        /// <summary>Each part of the plan with what it came to, also when nothing was written.</summary>
        internal readonly List<CollisionReport.Node> parts = new List<CollisionReport.Node>();
        /// <summary>The collider meshes made and their triangles.</summary>
        internal int colliders, triangles;
        /// <summary>What the model's triangle limit came to; null with no limit.</summary>
        internal CollisionBudget.Result budget;

        /// <summary>
        /// Makes the collision of the model at <paramref name="modelPath"/> by <paramref name="plan"/> and writes it
        /// into the model's FBX, in steps that yield their progress from 0 to 1. <paramref name="sliced"/>: the steps
        /// are a job's (the build and the file's read on workers, the editor drawing meanwhile); else they run in the
        /// call that drains them. <paramref name="over"/> hears the result; it is not called when the steps are
        /// stopped first, and the model is then as it was: its file is written in the last step.
        /// </summary>
        internal delegate IEnumerator<float> Maker(string modelPath, CollisionPlan.Model plan, bool sliced, Action<ModelCollision> over);

        /// <summary>The Collision tab's making, given by the tab when the editor loads.</summary>
        internal static Maker Make { get; set; }

        /// <summary>
        /// Whether the model at <paramref name="modelPath"/> has collision: a node named as a collision mesh
        /// (<see cref="MeshNaming.IsCollision"/>) that holds a mesh, made by hand or by an earlier save.
        /// </summary>
        internal static bool Has(string modelPath, out string node)
        {
            node = null;
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
            if (asset == null) return false;
            foreach (var filter in asset.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null || !MeshNaming.IsCollision(filter.name)) continue;
                node = filter.name;
                return true;
            }
            return false;
        }
    }
}
