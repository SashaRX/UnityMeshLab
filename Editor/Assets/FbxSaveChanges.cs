// FbxSaveChanges.cs — what a save changes in one FBX, in a few words for the row of the overwrite
// question (FbxOverwritePrompt): "UV2, colours · LOD1–2 added · collision +3 / −1".
//
// Only what the save already knows before it writes is worded: the channels the write would
// take, the structure plan of the full save, the collision of the sidecar. Nothing here reads a
// file or makes an import.
using System;
using System.Collections.Generic;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    internal static class FbxSaveChanges
    {
        const string Separator = " · ";

        /// <summary>A file the save keeps whose edits the check could not read: it says so rather than nothing.</summary>
        internal const string Unread = "edits not read before the save (see the log after it)";

        /// <summary>What the full save's check found it would change in one file.</summary>
        internal readonly struct Found
        {
            /// <summary>For the file's row of the overwrite question.</summary>
            internal readonly string words;
            /// <summary>For the name proposed for a new file: what it will hold ("_uv", "_lods").</summary>
            internal readonly string suffix;

            internal Found(string words, string suffix)
            {
                this.words = words;
                this.suffix = suffix;
            }
        }

        /// <summary>The parts that say something, joined; null when none does.</summary>
        internal static string Join(IEnumerable<string> parts)
        {
            var said = (parts ?? Enumerable.Empty<string>()).Where(p => !string.IsNullOrEmpty(p)).ToList();
            return said.Count == 0 ? null : string.Join(Separator, said);
        }

        internal static string Join(params string[] parts) => Join((IEnumerable<string>)parts);

        /// <summary>The per-vertex channels of <paramref name="intent"/>: "UV2, colours, normals"; null for none.</summary>
        internal static string Channels(FbxExportIntent intent)
        {
            var parts = new List<string>();
            for (int uv = 0; uv < 8; uv++) if (intent.IncludesUv(uv)) parts.Add("UV" + uv);
            if ((intent & FbxExportIntent.VertexColors) != 0) parts.Add("colours");
            if ((intent & FbxExportIntent.Normals) != 0) parts.Add("normals");
            if ((intent & FbxExportIntent.Tangents) != 0) parts.Add("tangents");
            return parts.Count == 0 ? null : string.Join(", ", parts);
        }

        /// <summary>A narrow save's words: its channels, and the LOD hierarchy when it rebuilds it.</summary>
        internal static string OfIntent(FbxExportIntent intent)
            => Join(Channels(intent), (intent & (FbxExportIntent.Hierarchy | FbxExportIntent.LodGroup)) != 0 ? "LOD hierarchy rebuilt" : null);

        /// <summary>
        /// LOD meshes written, by name: "LOD1–2 added", "LOD1, LOD3 added", or "2 LODs added" when the names carry no level.
        /// <paramref name="how"/>: "replaced" for those that take the place of the file's own.
        /// </summary>
        internal static string Lods(IEnumerable<string> names, string how = "added")
        {
            var list = (names ?? Enumerable.Empty<string>()).ToList();
            if (list.Count == 0) return null;
            var levels = list.Select(MeshNaming.LodIndex).ToList();
            if (levels.Any(l => l < 0)) return Count(list.Count, "LOD", "LODs") + " " + how;
            var distinct = levels.Distinct().OrderBy(l => l).ToList();
            if (distinct.Count == 1) return $"LOD{distinct[0]} {how}";
            bool run = distinct[distinct.Count - 1] - distinct[0] == distinct.Count - 1;
            return run ? $"LOD{distinct[0]}–{distinct[distinct.Count - 1]} {how}"
                : string.Join(", ", distinct.Select(l => "LOD" + l)) + " " + how;
        }

        /// <summary>Collision meshes written and collision nodes taken out: "collision +3 / −1"; null for neither.</summary>
        internal static string Collision(int added, int removed)
        {
            if (added <= 0 && removed <= 0) return null;
            if (removed <= 0) return $"collision +{added}";
            if (added <= 0) return $"collision −{removed}";
            return $"collision +{added} / −{removed}";
        }

        /// <summary>The collision a sidecar holds for the file: its meshes (a hull each) and the nodes that leave.</summary>
        internal static string OfCollision(Uv2DataAsset data)
        {
            if (data == null) return null;
            int added = data.collisionEntries?.Where(entry => entry != null).Sum(entry => Math.Max(1, entry.positionOffsets?.Length ?? 0)) ?? 0;
            var removals = data.collisionRemovals;
            int removed = removals == null ? 0 : removals.keys.Count + removals.handMade.Count;
            return Collision(added, removed);
        }

        /// <summary>
        /// A source level written reduced (LOD Gen's Reduce LOD0): the one change of a save that takes away detail nothing
        /// in the project keeps, so the question names it.
        /// </summary>
        internal static string Reduced(string mesh, int full, int reduced)
            => $"'{mesh}' {full:N0} → {reduced:N0} tris: the full mesh leaves the file";

        internal static string Count(int n, string one, string many) => n == 1 ? "1 " + one : n + " " + many;

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        /// <summary>The full save of one file: the channels it writes and its structure plan.</summary>
        internal static string Of(FbxStructurePlan plan, FbxExportIntent channels)
        {
            if (plan == null) return Channels(channels);
            int merged = plan.merges.Count;
            var reduced = plan.reshaped.Select(r => (r.name, r.mesh, full: LodSourceReductions.FullOf(r.mesh))).Where(r => r.full != null).ToList();
            int faces = Math.Max(0, plan.reshaped.Count - merged - reduced.Count);
            int removed = plan.removedCollisionKeys.Count + plan.removedHandMade.Count;
            int pivots = Math.Max(plan.nodeMoves.Count, plan.pointShifts.Count);
            return Join(
                Channels(channels),
                Lods(plan.lods.Where(l => l.takesPlace).Select(l => l.name), "replaced"),
                Lods(plan.lods.Where(l => !l.takesPlace).Select(l => l.name)),
                Join(reduced.Select(r => Reduced(r.name, LodMeshData.TriangleCount(r.full), LodMeshData.TriangleCount(r.mesh)))),
                faces > 0 ? "faces of " + Count(faces, "mesh", "meshes") : null,
                merged > 0 ? Count(plan.merges.Sum(m => m.absorbed.Count + 1), "node", "nodes") + " merged into " + merged : null,
                plan.splits.Count > 0 ? Count(plan.splits.Count, "mesh", "meshes") + " split by material" : null,
                plan.joins.Count > 0 ? "weld in " + Count(plan.joins.Count, "mesh", "meshes") : null,
                Collision(plan.collisions.Sum(c => Math.Max(1, c.meshes?.Count ?? 0)), removed),
                plan.rootPlacements.Count > 0 ? Count(plan.rootPlacements.Count, "collision", "collisions") + " to the root" : null,
                plan.materials.Count > 0 ? "materials of " + Count(plan.materials.Count, "renderer", "renderers") : null,
                pivots > 0 ? "pivot of " + Count(pivots, "node", "nodes") : null,
                plan.refusals.Count > 0 ? Count(plan.refusals.Count, "change", "changes") + " refused" : null);
        }
#endif
    }
}
