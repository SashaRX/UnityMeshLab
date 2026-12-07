// UvFillData.cs — what the UV2 Transfer tab's Status and Validation fill modes paint.
// Status: a triangle takes its target shell's transfer status (GroupedShellTransfer's
// targetShellStatus through faceToTargetShell). Validation: the transfer's own report when
// the entry was transferred; otherwise the shown mesh's lightmap UV (UV2) is checked once
// (inverted, zero area, outside 0-1, overlaps, texel density) and kept until that UV changes,
// so the source LOD, a repacked mesh or a mesh with an authored UV2 shows its problems too.
using System.Collections.Generic;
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

        /// <summary>Counts of a validation report for the status bar: the problems a lightmap shows.</summary>
        internal static string Summary(IEnumerable<TransferValidator.ValidationReport> reports)
        {
            int meshes = 0, tris = 0, overlap = 0, oob = 0, inverted = 0, zero = 0, stretched = 0, texel = 0;
            foreach (var r in reports)
            {
                if (r == null) continue;
                meshes++;
                tris += r.totalTriangles;
                overlap += r.overlapTriangleCount;
                oob += r.oobCount;
                inverted += r.invertedCount;
                zero += r.zeroAreaCount;
                stretched += r.stretchedCount;
                texel += r.texelDensityBadCount;
            }
            if (meshes == 0) return "";
            if (overlap + oob + inverted + zero + stretched + texel == 0) return $"UV2 clean ({tris} tri)";
            var parts = new List<string>();
            if (overlap > 0) parts.Add($"Overlap {overlap}");
            if (oob > 0) parts.Add($"Outside 0-1 {oob}");
            if (inverted > 0) parts.Add($"Inverted {inverted}");
            if (zero > 0) parts.Add($"Zero area {zero}");
            if (stretched > 0) parts.Add($"Stretched {stretched}");
            if (texel > 0) parts.Add($"Texel {texel}");
            return string.Join(", ", parts) + " tri";
        }

        /// <summary>The fill data each shown mesh is painted with, computed when first shown and
        /// kept while the mesh's arrays are the same ones (the canvas's cached UVs and triangles
        /// change with the mesh).</summary>
        internal sealed class Cache
        {
            sealed class StatusSlot { public GroupedShellTransfer.TransferResult tr; public int faces; public TriangleStatus[] status; }
            sealed class ValidationSlot { public Vector2[] uv2; public int[] tri; public TransferValidator.ValidationReport report; }

            readonly Dictionary<MeshEntry, StatusSlot> status = new Dictionary<MeshEntry, StatusSlot>();
            readonly Dictionary<MeshEntry, ValidationSlot> validation = new Dictionary<MeshEntry, ValidationSlot>();

            internal void Clear() { status.Clear(); validation.Clear(); }

            internal TriangleStatus[] Status(MeshEntry entry, int faceCount)
            {
                if (entry == null) return null;
                var own = entry.transferState?.triangleStatus;
                if (own != null && own.Length > 0) return own;
                var tr = entry.shellTransferResult;
                if (tr == null) { status.Remove(entry); return null; }
                if (status.TryGetValue(entry, out var slot) && slot.tr == tr && slot.faces == faceCount) return slot.status;
                slot = new StatusSlot { tr = tr, faces = faceCount, status = StatusFromShells(tr, faceCount) };
                status[entry] = slot;
                return slot.status;
            }

            /// <summary>The transfer's report, else a check of <paramref name="mesh"/>'s UV2
            /// (<paramref name="uv2"/>, <paramref name="tri"/> the canvas's cached arrays of it).</summary>
            internal TransferValidator.ValidationReport Validation(MeshEntry entry, Mesh mesh, Vector2[] uv2, int[] tri)
            {
                if (entry == null) return null;
                if (entry.validationReport?.perTriangle != null) return entry.validationReport;
                if (mesh == null || uv2 == null || uv2.Length == 0 || uv2.Length != mesh.vertexCount || tri == null)
                {
                    validation.Remove(entry);
                    return null;
                }
                if (validation.TryGetValue(entry, out var slot) && slot.uv2 == uv2 && slot.tri == tri) return slot.report;
                TransferValidator.ValidationReport report = null;
                try
                {
                    report = TransferValidator.Validate(mesh, uv2);
                    TransferValidator.DetectUv2Overlaps(mesh, uv2, report, null, log: false);
                }
                catch (System.Exception ex) { UvtLog.Warn($"[Validation] '{mesh.name}': UV2 check failed: {ex.Message}"); }
                validation[entry] = new ValidationSlot { uv2 = uv2, tri = tri, report = report };
                return report;
            }
        }
    }
}
