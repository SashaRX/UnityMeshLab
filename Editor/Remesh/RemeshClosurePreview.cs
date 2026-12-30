using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// The Holes view of a captured model: every part with its lids as one mesh in the space of one of them, the rims of the
    /// holes and the list of them. Plain arrays, worked out on a worker; the meshes are made of them on the main thread.
    /// </summary>
    internal sealed class RemeshClosurePreview
    {
        internal RemeshMeshData surface;
        internal int[] patchFaces;
        internal string[] contourNames, contourReasons, contourInfo;
        internal Vector3[][] contourEdges;
        internal Color[] contourColors;
        internal string selectionWarning, loopRanges;
        string rimsName;
        Vector3[] rims;
        int[] rimIndices;
        Color[] rimColors;

        internal static RemeshClosurePreview Of(string name, IReadOnlyList<RemeshPipeline.Node> nodes, RemeshPipeline.Node around, CancellationToken token)
        {
            var original = new Color(.35f, .4f, .45f);
            int corners = 0;
            foreach (var node in nodes) corners += (node.support?.indices ?? node.source.indices).Length;
            var positions = new Vector3[corners]; var colors = new Color[corners]; var indices = new int[corners];
            var patchFaces = new List<int>();
            var rims = new List<Vector3>(); var rimColors = new List<Color>();
            var contourNames = new List<string> { "All holes" };
            var contourEdges = new List<Vector3[]>();
            var contourColors = new List<Color>(); var contourReasons = new List<string>();
            var contourInfo = new List<string>();
            var selectionWarnings = new List<string>(); var loopRanges = new List<string>();
            var toSpace = around.LocalToRoot.inverse;
            int corner = 0;
            foreach (var node in nodes) {
                token.ThrowIfCancellationRequested();
                var support = node.support;
                if (support != null) {
                    loopRanges.Add(node.name + (support.loops == 0 ? ": no holes" : $": 0..{support.loops - 1}"));
                    if (support.selectionWarning != null) selectionWarnings.Add(node.name + ": " + support.selectionWarning);
                }
                var p = support?.positions ?? node.source.positions;
                var ix = support?.indices ?? node.source.indices;
                var matrix = toSpace * node.LocalToRoot;
                for (int f = 0; f < ix.Length / 3; ++f) {
                    int patch = support?.facePatches == null ? 0 : support.facePatches[f];
                    if (patch != 0) patchFaces.Add(corner / 3);
                    var color = patch == 0 ? original :
                        patch % 2 == 1 ? ViewportHighlight.Cap : ViewportHighlight.Closure;
                    for (int k = 0; k < 3; ++k, ++corner) {
                        positions[corner] = matrix.MultiplyPoint3x4(p[ix[f * 3 + k]]); colors[corner] = color; indices[corner] = corner;
                    }
                }
                if (support?.boundaryLoops == null) continue;
                for (int loopId = 0; loopId < support.boundaryLoops.Length; ++loopId) {
                    var loop = support.boundaryLoops[loopId]; var pairs = new Vector3[loop.Length * 2];
                    bool refused = support.loopFailures.TryGetValue(loopId, out string reason);
                    bool bridged = support.bridgePartners.TryGetValue(loopId,out int partner);
                    bool fallback = support.bridgeCapFallbacks.TryGetValue(loopId, out string bridgeFailure);
                    contourInfo.Add(bridged ? $"Holes {loopId} and {partner} joined: " + support.bridgeSearch[loopId] :
                        fallback ? "Given a lid of its own, since joining failed: " + bridgeFailure : null);
                    var rimColor = refused ? ViewportHighlight.Refused : ViewportHighlight.Hole;
                    for (int k = 0; k < loop.Length; ++k) {
                        pairs[k * 2] = matrix.MultiplyPoint3x4(p[loop[k]]);
                        pairs[k * 2 + 1] = matrix.MultiplyPoint3x4(p[loop[(k + 1) % loop.Length]]);
                        rims.Add(pairs[k * 2]); rims.Add(pairs[k * 2 + 1]);
                        rimColors.Add(rimColor); rimColors.Add(rimColor);
                    }
                    string state = refused ? ", not closed" : bridged ? $", joined to hole {partner}" : fallback ? ", lid of its own" : "";
                    contourNames.Add($"{node.name} / hole {loopId} ({loop.Length} edges){state}"); contourEdges.Add(pairs);
                    contourColors.Add(rimColor); contourReasons.Add(reason);
                }
            }
            var rimIndices = new int[rims.Count];
            for (int i = 0; i < rimIndices.Length; ++i) rimIndices[i] = i;
            return new RemeshClosurePreview {
                surface = new RemeshMeshData(name + "_Closure", positions, indices) { colors = colors }.Complete(token),
                patchFaces = patchFaces.ToArray(), rimsName = name + "_ClosureRims",
                rims = rims.ToArray(), rimIndices = rimIndices, rimColors = rimColors.ToArray(),
                contourNames = contourNames.ToArray(), contourEdges = contourEdges.ToArray(),
                contourColors = contourColors.ToArray(), contourReasons = contourReasons.ToArray(), contourInfo = contourInfo.ToArray(),
                selectionWarning = selectionWarnings.Count == 0 ? null : string.Join("\n", selectionWarnings),
                loopRanges = loopRanges.Count == 0 ? null : string.Join("; ", loopRanges)
            };
        }

        /// <summary>The faces of the lids alone, or the surface without them. Three points of the surface belong to each face alone,
        /// so a face is taken with its own; safe on a worker.</summary>
        internal RemeshMeshData Part(bool lids, CancellationToken token)
        {
            int faces = surface.indices.Length / 3, corners = 3 * (lids ? patchFaces.Length : faces - patchFaces.Length);
            var positions = new Vector3[corners]; var normals = new Vector3[corners]; var colors = new Color[corners]; var indices = new int[corners];
            int corner = 0;
            void Take(int face)
            {
                for (int k = 0; k < 3; ++k, ++corner) {
                    int from = face * 3 + k;
                    positions[corner] = surface.positions[from]; normals[corner] = surface.normals[from]; colors[corner] = surface.colors[from];
                    indices[corner] = corner;
                }
            }
            // The lids' faces are named in the order they come.
            if (lids) foreach (int face in patchFaces) Take(face);
            else for (int face = 0, lid = 0; face < faces; ++face) {
                if ((face & 65535) == 0) token.ThrowIfCancellationRequested();
                if (lid < patchFaces.Length && patchFaces[lid] == face) ++lid;
                else Take(face);
            }
            return new RemeshMeshData(surface.name + (lids ? "_Patches" : "_Original"), positions, indices) { normals = normals, colors = colors };
        }

        internal Mesh RimsToMesh()
        {
            var mesh = new Mesh { name = rimsName, hideFlags = HideFlags.HideAndDontSave,
                indexFormat = rims.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(rims); mesh.SetIndices(rimIndices, MeshTopology.Lines, 0); mesh.RecalculateBounds();
            mesh.SetColors(rimColors);
            return mesh;
        }
    }
}
