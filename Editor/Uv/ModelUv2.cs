// ModelUv2.cs — a model's lightmap UV made as UV2 Transfer's Make Lightmap UVs makes it, and applied with no tab shown: what the
// making came to, and whether a model has it already. The making is UvTransferWorkflow.MakeForModel
// (UvTransferWorkflow.Batch.cs), which the Prepare chain's UV2 step runs.

using System.Collections.Generic;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    /// <summary>What making a model's lightmap UV came to.</summary>
    internal sealed class ModelUv2
    {
        /// <summary>Why nothing was applied, or null. The model is as it was.</summary>
        internal string refusal;
        /// <summary>The new UV2 is stored for the model's import (its sidecar, or the file) and the model reimported.</summary>
        internal bool applied;
        /// <summary>The meshes that took a new UV2: repacked on the source LOD, transferred on the others.</summary>
        internal int repacked, transferred;
        /// <summary>Shells the transfer could not place (they read one texel), and overlaps it fixed, over every level.</summary>
        internal int shellsRejected, overlapsFixed;
        /// <summary>The pipeline's own warnings worth a line of the report.</summary>
        internal readonly List<string> notes = new List<string>();

        /// <summary>
        /// Whether the model at <paramref name="modelPath"/> has a lightmap UV that UV2 Transfer made: its sidecar holds
        /// UV2 entries and sidecars are on, so every import replays them. With sidecars off an old sidecar is not replayed
        /// and counts for nothing. A UV2 the file brought with it is not counted: the step makes one packed for the lightmap.
        /// </summary>
        internal static bool Has(string modelPath)
            => Kept && !string.IsNullOrEmpty(modelPath) && SidecarStore.TryFindFirst(new[] { modelPath }, out _, out _, withUv2: true);

        /// <summary>Whether sidecars are on: the new UV2 is kept for every later import. Off, it lives until the model is imported again.</summary>
        internal static bool Kept => PostprocessorDefineManager.IsEnabled();
    }
}
