// UvFillData.cs — what the UV2 Transfer tab's Status and Validation fill modes paint.
// Status: a triangle takes its target shell's transfer status (GroupedShellTransfer's
// targetShellStatus through faceToTargetShell). Validation: the transfer's own report when
// the entry was transferred; otherwise the shown mesh's lightmap UV (UV2) is checked once
// (inverted, zero area, outside 0-1, overlaps, texel density) and kept until that UV changes,
// so the source LOD, a repacked mesh or a mesh with an authored UV2 shows its problems too.
// In the window that check runs on a worker, and the mesh is painted once it is in.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class UvFillData
    {
        /// <summary>Per-triangle status from the per-shell status of a transfer, or null when
        /// the result holds none. A face outside the result's shells is <see cref="TriangleStatus.None"/>.</summary>
        internal static TriangleStatus[] StatusFromShells(GroupedShellTransfer.TransferResult tr, int faceCount)
        {
            if (tr?.faceToTargetShell == null || tr.targetShellStatus == null || faceCount <= 0) return null;
            var status = new TriangleStatus[faceCount];
            int known = Mathf.Min(faceCount, tr.faceToTargetShell.Length);
            for (int f = 0; f < known; f++)
            {
                int shell = tr.faceToTargetShell[f];
                status[f] = shell >= 0 && shell < tr.targetShellStatus.Length
                    ? FromShell(tr.targetShellStatus[shell])
                    : TriangleStatus.None;
            }
            return status;
        }

        internal static TriangleStatus FromShell(GroupedShellTransfer.ShellStatus s)
        {
            switch (s)
            {
                case GroupedShellTransfer.ShellStatus.Accepted: return TriangleStatus.Accepted;
                case GroupedShellTransfer.ShellStatus.Degraded: return TriangleStatus.Ambiguous;
                case GroupedShellTransfer.ShellStatus.Poor: return TriangleStatus.UnavoidableMismatch;
                case GroupedShellTransfer.ShellStatus.Rejected: return TriangleStatus.Rejected;
                default: return TriangleStatus.None;
            }
        }

        /// <summary>The fill data each shown mesh is painted with, computed when first shown and
        /// kept while the mesh's arrays are the same ones (the canvas's cached UVs and triangles
        /// change with the mesh).</summary>
        internal sealed class Cache
        {
            sealed class StatusSlot { public GroupedShellTransfer.TransferResult tr; public int faces; public TriangleStatus[] status; }

            sealed class ValidationSlot
            {
                internal readonly MeshEntry entry;
                internal readonly Mesh mesh;
                Vector2[] uv2;
                int[] tri;
                internal TransferValidator.ValidationReport report;
                internal bool done;

                internal ValidationSlot(MeshEntry entry, Mesh mesh, Vector2[] uv2, int[] tri)
                { this.entry = entry; this.mesh = mesh; this.uv2 = uv2; this.tri = tri; }

                internal int Faces => tri.Length / 3;

                /// <summary>Whether the check is of this UV2. The canvas drops its arrays with every change of what it shows, a
                /// tick in the list too, and reads them again: the same values need no new check.</summary>
                internal bool Of(Mesh shown, Vector2[] shownUv2, int[] shownTri)
                {
                    if (mesh != shown) return false;
                    if (uv2 == shownUv2 && tri == shownTri) return true;
                    if (!Same(uv2, shownUv2) || !Same(tri, shownTri)) return false;
                    uv2 = shownUv2;
                    tri = shownTri;
                    return true;
                }

                static bool Same<T>(T[] a, T[] b) where T : IEquatable<T>
                {
                    if (a.Length != b.Length) return false;
                    for (int i = 0; i < a.Length; i++)
                        if (!a[i].Equals(b[i])) return false;
                    return true;
                }

                /// <summary>The check as work on arrays, for any thread: the mesh is read here, on the main one.</summary>
                internal Action Read()
                {
                    string name = mesh.name;
                    var positions = mesh.vertices;
                    var uv0 = mesh.uv;
                    var (ofUv2, ofTri) = (uv2, tri);
                    return () =>
                    {
                        try
                        {
                            report = TransferValidator.Validate(ofTri, positions, uv0, ofUv2);
                            TransferValidator.DetectUv2Overlaps(ofTri, ofUv2, report, null, log: false, CancellationToken.None);
                        }
                        catch (Exception ex) { UvtLog.Warn($"[Validation] '{name}': UV2 check failed: {ex.Message}"); }
                    };
                }
            }

            // So many faces are read and checked before the next are: small meshes together, since each batch waits for a
            // frame of the editor, and a large one alone.
            const int BatchFaces = 50000;

            readonly Dictionary<MeshEntry, StatusSlot> status = new Dictionary<MeshEntry, StatusSlot>();
            readonly Dictionary<MeshEntry, ValidationSlot> validation = new Dictionary<MeshEntry, ValidationSlot>();

            readonly Queue<ValidationSlot> waiting = new Queue<ValidationSlot>();
            readonly Action ready;
            bool running;

            /// <param name="ready">Called on the main thread when checks made on a worker are in. Without it a mesh is checked in
            /// the call that asks for it.</param>
            internal Cache(Action ready = null) => this.ready = ready;

            internal void Clear() { status.Clear(); validation.Clear(); waiting.Clear(); }

            /// <summary>These meshes were rewritten in place: what was found on them is of the UV before.</summary>
            internal void Drop(ICollection<Mesh> meshes)
            {
                foreach (var entry in validation.Where(held => meshes.Contains(held.Value.mesh)).Select(held => held.Key).ToArray())
                    validation.Remove(entry);
            }

            /// <summary>Begins no more checks: a mesh still waiting for one is asked for again when it is next shown.</summary>
            internal void Stop()
            {
                foreach (var slot in waiting)
                    if (Holds(slot)) validation.Remove(slot.entry);
                waiting.Clear();
            }

            bool Holds(ValidationSlot slot) => validation.TryGetValue(slot.entry, out var held) && held == slot;

            internal TriangleStatus[] Status(MeshEntry entry, int faceCount)
            {
                if (entry == null) return null;
                var tr = entry.shellTransferResult;
                if (tr == null) { status.Remove(entry); return null; }
                if (status.TryGetValue(entry, out var slot) && slot.tr == tr && slot.faces == faceCount) return slot.status;
                slot = new StatusSlot { tr = tr, faces = faceCount, status = StatusFromShells(tr, faceCount) };
                status[entry] = slot;
                return slot.status;
            }

            /// <summary>The transfer's report, else a check of <paramref name="mesh"/>'s UV2
            /// (<paramref name="uv2"/>, <paramref name="tri"/> the canvas's cached arrays of it); null while that check runs
            /// (<see cref="IsChecking"/>) and for a mesh without a UV2.</summary>
            internal TransferValidator.ValidationReport Validation(MeshEntry entry, Mesh mesh, Vector2[] uv2, int[] tri)
            {
                if (entry == null) return null;
                if (entry.validationReport?.perTriangle != null)
                {
                    validation.Remove(entry);
                    return entry.validationReport;
                }
                if (mesh == null || uv2 == null || uv2.Length == 0 || uv2.Length != mesh.vertexCount || tri == null)
                {
                    validation.Remove(entry);
                    return null;
                }
                if (validation.TryGetValue(entry, out var slot) && slot.Of(mesh, uv2, tri)) return slot.done ? slot.report : null;
                slot = new ValidationSlot(entry, mesh, uv2, tri);
                validation[entry] = slot;
                if (ready == null)
                {
                    slot.Read()();
                    slot.done = true;
                    return slot.report;
                }
                waiting.Enqueue(slot);
                if (!running) _ = CheckWaiting();
                return null;
            }

            /// <summary>Whether the mesh's check was asked for and is not in yet.</summary>
            internal bool IsChecking(MeshEntry entry) => validation.TryGetValue(entry, out var slot) && !slot.done;

            // One worker at a time: a model of hundreds of meshes leaves the cores to what else runs.
            async Task CheckWaiting()
            {
                running = true;
                try
                {
                    // Asked for while the window draws: nothing comes in before that drawing is over, so that its passes hold the
                    // same controls, and what it asks for besides is checked together.
                    await Task.Yield();
                    while (waiting.Count > 0)
                    {
                        var batch = new List<(ValidationSlot slot, Action check)>();
                        for (int faces = 0; waiting.Count > 0 && faces < BatchFaces;)
                        {
                            var slot = waiting.Dequeue();
                            // Gone, or another UV2 came in its place meanwhile.
                            if (!slot.mesh || !Holds(slot)) continue;
                            batch.Add((slot, slot.Read()));
                            faces += slot.Faces;
                        }
                        await Task.Run(() => batch.ForEach(read => read.check()));
                        foreach (var (slot, _) in batch) slot.done = true;
                        ready();
                    }
                }
                finally { running = false; }
            }
        }
    }
}
