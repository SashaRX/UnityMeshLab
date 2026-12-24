// MeshHygieneUtility.cs — Shared helpers for mesh, name, and collision hygiene.
// Extracted from CleanupTool and LightmapTransferTool so cross-tool logic lives in
// one place and is consistent across tools.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// RAII-style Undo group scope. Opens an undo group on construction, collapses
    /// on dispose. Usage:
    /// <code>using var _scope = MeshHygieneUtility.BeginUndoGroup("Cleanup: Weld");</code>
    /// </summary>
    internal struct UndoGroupScope : IDisposable
    {
        readonly int group;

        public UndoGroupScope(string label)
        {
            group = Undo.GetCurrentGroup();
            if (!string.IsNullOrEmpty(label))
                Undo.SetCurrentGroupName(label);
        }

        public void Dispose()
        {
            Undo.CollapseUndoOperations(group);
        }
    }

    /// <summary>
    /// The undo of an operation that runs in steps across frames (a <c>UiJob.InSlices</c> stage): each step is its own undo
    /// group of the label, closed before the editor gets its frame (<see cref="Pause"/>) and a new one opened after
    /// (<see cref="Resume"/>), so an edit the user makes between two steps keeps its own undo and is never collapsed into ours.
    /// </summary>
    internal sealed class SlicedUndo : IDisposable
    {
        readonly string label;
        int group;
        bool open;

        internal SlicedUndo(string label)
        {
            this.label = label;
            Open();
        }

        void Open()
        {
            Undo.IncrementCurrentGroup();
            group = Undo.GetCurrentGroup();
            if (!string.IsNullOrEmpty(label)) Undo.SetCurrentGroupName(label);
            open = true;
        }

        /// <summary>The step's changes become one undo group; called before the step yields.</summary>
        internal void Pause()
        {
            if (!open) return;
            Undo.CollapseUndoOperations(group);
            Undo.IncrementCurrentGroup();
            open = false;
        }

        /// <summary>A new group for the next step; called when the step resumes.</summary>
        internal void Resume()
        {
            if (!open) Open();
        }

        public void Dispose() => Pause();
    }

    internal static class MeshHygieneUtility
    {
        // ── Compiled regexes (shared, thread-safe) ──

        // The collision convention is the _COL token: Name_COL, Name_COL_Hull2, and the
        // suffixed variants assets carry (Name_COL_M, Name_COL_S…). The token rule keeps
        // ordinary words (_COLOR, _COLLECTION) out of the match.
        static readonly System.Text.RegularExpressions.Regex invalidCharsRegex =
            new System.Text.RegularExpressions.Regex(
                @"[^A-Za-z0-9_]",
                System.Text.RegularExpressions.RegexOptions.Compiled);

        static readonly System.Text.RegularExpressions.Regex collapseUnderscoreRegex =
            new System.Text.RegularExpressions.Regex(
                @"_+",
                System.Text.RegularExpressions.RegexOptions.Compiled);

        // ── LOD naming ──

        /// <summary>
        /// Highest number of LOD levels a Unity LODGroup supports. Name-derived
        /// indices at or above this are rejected rather than silently clamped.
        /// </summary>
        internal const int MaxLodLevels = MeshNaming.MaxLodLevels;

        /// <summary>Parses the trailing <c>_LOD{N}</c> suffix (see <see cref="MeshNaming.TryParseLod"/>).</summary>
        internal static bool TryParseLodIndex(string name, out int lodIndex) => MeshNaming.TryParseLod(name, out _, out lodIndex);

        // ── Name helpers ──

        /// <summary>
        /// True for strict collision node naming: ends with <c>_COL</c>, <c>_COL_Hull{N}</c>,
        /// or <c>_Collider</c> (case-insensitive). Used for pipeline hierarchy normalization.
        /// </summary>
        public static bool IsCollisionNodeName(string nodeName) => MeshNaming.IsCollision(nodeName);

        /// <summary>True if the name has a trailing LOD/COL/Collider/Collision suffix (see <see cref="MeshNaming.HasLodOrCollisionSuffix"/>).</summary>
        public static bool HasLodOrColSuffix(string name) => MeshNaming.HasLodOrCollisionSuffix(name);

        /// <summary>
        /// True if the name contains any characters outside the FBX-safe ASCII
        /// alphanumeric + underscore set.
        /// </summary>
        public static bool HasInvalidChars(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return invalidCharsRegex.IsMatch(name);
        }

        /// <summary>
        /// Replaces non-ASCII-alnum-underscore characters with underscore, collapses
        /// consecutive underscores, trims edges. Returns "Unnamed" for empty results.
        /// </summary>
        public static string SanitizeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "Unnamed";
            string clean = invalidCharsRegex.Replace(name, "_");
            clean = collapseUnderscoreRegex.Replace(clean, "_");
            clean = clean.Trim('_');
            return string.IsNullOrEmpty(clean) ? "Unnamed" : clean;
        }

        /// <summary>
        /// <see cref="SanitizeName"/> for an object of a model: a name with a LOD ending keeps it at its end, the number a
        /// 3D program puts after it going before ("Crate_LOD1.001" → "Crate_001_LOD1"). As plain text it would become
        /// "Crate_LOD1_001", which no longer names a level.
        /// </summary>
        internal static string SanitizeNodeName(string name)
            => MeshNaming.TryParseLodSuffix(name, out string baseName, out int lod)
                ? MeshNaming.LodName(SanitizeName(baseName), lod) : SanitizeName(name);

        // ── Collision enumeration ──

        /// <summary>
        /// Finds the direct children and grandchildren of <paramref name="root"/> named as
        /// collision (MeshNaming.IsCollision: a <c>_COL</c>, <c>_COL_*</c>, <c>_Collider</c> or
        /// <c>_Collision</c> suffix), each node judged by its own name: a hull under its
        /// <c>_COL</c> container, and a <c>_COL</c> node under a group of any name. A name that
        /// only contains "_Col" elsewhere ("Inside_Column_LOD0", "Chair_COLOR") is no collision node.
        /// </summary>
        public static List<GameObject> FindCollisionObjects(Transform root)
        {
            var result = new List<GameObject>();
            if (root == null) return result;
            foreach (Transform child in root)
            {
                if (MeshNaming.IsCollision(child.name)) result.Add(child.gameObject);
                foreach (Transform grandchild in child)
                    if (MeshNaming.IsCollision(grandchild.name)) result.Add(grandchild.gameObject);
            }
            return result;
        }

        // ── Mesh stats ──

        /// <summary>
        /// Returns the total triangle count across all submeshes, a quad as two. Safe to call on
        /// non-readable meshes.
        /// </summary>
        public static int GetTriangleCount(Mesh mesh)
        {
            return mesh == null ? 0 : (int)Math.Min(int.MaxValue, MeshFaces.TriangleCount(mesh));
        }

        /// <summary>
        /// Whether two meshes are the same shape: every position within a ten-thousandth of the mesh's size of its
        /// counterpart, and the same triangles in the same order. A mesh with Read/Write off is read through
        /// <see cref="MeshAccess"/>; one that cannot be read is no duplicate, since what is called one may be deleted.
        /// </summary>
        public static bool AreMeshesDuplicate(Mesh a, Mesh b)
        {
            if (a == b) return true;
            if (a == null || b == null) return false;
            if (a.vertexCount != b.vertexCount) return false;
            if (a.subMeshCount != b.subMeshCount) return false;
            for (int s = 0; s < a.subMeshCount; s++)
            {
                if (a.GetIndexCount(s) != b.GetIndexCount(s) || a.GetTopology(s) != b.GetTopology(s)) return false;
            }

            // The bounds first: they are there without reading the mesh.
            float eps = Mathf.Max(a.bounds.size.magnitude, b.bounds.size.magnitude) * DuplicateTolerance;
            // Compared this way round, a NaN is no match.
            if (!((a.bounds.center - b.bounds.center).magnitude <= eps)) return false;
            if (!((a.bounds.size - b.bounds.size).magnitude <= eps)) return false;

            Mesh readA = null, readB = null;
            bool copyA = false, copyB = false;
            try
            {
                readA = MeshAccess.Readable(a, out copyA);
                readB = MeshAccess.Readable(b, out copyB);
                return SameShape(readA, readB, eps);
            }
            catch (InvalidOperationException) { return false; } // the editor gives no copy of its data
            finally
            {
                if (copyA) UnityEngine.Object.DestroyImmediate(readA);
                if (copyB) UnityEngine.Object.DestroyImmediate(readB);
            }
        }

        /// <summary>How far apart two vertices of one shape may lie, as a part of the mesh's size: the noise of an export.</summary>
        const float DuplicateTolerance = 1e-4f;

        static bool SameShape(Mesh a, Mesh b, float eps)
        {
            var va = a.vertices;
            var vb = b.vertices;
            if (va.Length != a.vertexCount || vb.Length != va.Length) return false;
            for (int i = 0; i < va.Length; i++)
                if (!((va[i] - vb[i]).magnitude <= eps)) return false;
            for (int s = 0; s < a.subMeshCount; s++)
            {
                var ia = a.GetIndices(s);
                var ib = b.GetIndices(s);
                if (ia.Length != ib.Length) return false;
                for (int i = 0; i < ia.Length; i++)
                    if (ia[i] != ib[i]) return false;
            }
            return true;
        }

        // ── Undo group scope factory ──

        public static UndoGroupScope BeginUndoGroup(string label) => new UndoGroupScope(label);

        /// <summary>The undo of a fix that runs a mesh a step (<see cref="SlicedUndo"/>).</summary>
        internal static SlicedUndo BeginSlicedUndo(string label) => new SlicedUndo(label);

        // ── Mesh mutation helpers ──

        /// <summary>
        /// Prepares a MeshEntry for in-place mutation:
        /// <list type="bullet">
        /// <item>Resolves writable mesh (<c>originalMesh ?? fbxMesh</c>).</item>
        /// <item>Bails out with a warning if missing, or non-readable where it would be edited in place or
        /// is skinned or has blend shapes; else a non-readable mesh is cloned through <see cref="MeshAccess"/>.</item>
        /// <item>Clones asset-backed meshes, pipeline working copies and a scene edit another renderer
        /// shows too (a duplicated object), and re-wires <c>MeshFilter</c> + <c>entry.originalMesh</c>: the
        /// clone is <c>entry.sceneEditMesh</c>, which no reset destroys.</item>
        /// <item>Records the resulting mesh and its filter for Undo under <paramref name="undoLabel"/>, the
        /// mesh by a complete snapshot (a clone made here also as created), never a property record.</item>
        /// </list>
        /// Returns <c>false</c> when the entry cannot be safely mutated.
        /// </summary>
        public static bool PrepareWritable(MeshEntry entry, string undoLabel, out Mesh mesh)
        {
            mesh = null;
            if (entry == null) return false;
            var source = entry.originalMesh ?? entry.fbxMesh;
            if (source == null) return false;

            // A scene edit another renderer shows too (the object was duplicated with it on) is
            // copied before it is edited: the edit on this renderer must leave the other as it is.
            bool shared = source == entry.sceneEditMesh && source != entry.fbxMesh
                && LodGroupUtility.IsMeshReferenced(source, entry.meshFilter);
            bool assetOrShared = AssetDatabase.Contains(source) || shared;
            bool workingCopy = !assetOrShared && source != entry.fbxMesh && source != entry.sceneEditMesh;
            // An unreadable mesh is edited in a readable copy (MeshAccess), which carries no
            // skinning or blend shapes; one that would be edited in place cannot be.
            if (!source.isReadable && MeshAccess.IsDeformed(source))
            {
                UvtLog.Warn($"[Cleanup] Skipped '{source.name}': it is skinned or has blend shapes and Read/Write is off, so its readable copy would lose them. Enable Read/Write on its importer to edit it.");
                return false;
            }
            if (!source.isReadable && !(assetOrShared || workingCopy))
            {
                UvtLog.Warn($"[Cleanup] Skipped '{source.name}': mesh not readable (enable Read/Write in import settings).");
                return false;
            }

            if (assetOrShared)
            {
                var clone = EditableCopy(source);
                if (clone == null) return false;
                clone.name = source.name;
                // The clone is the renderer's new mesh, not a pipeline working copy: Undo
                // destroys it together with the swap, and a context refresh keeps it
                // (MeshEntry.sceneEditMesh) instead of restoring the imported mesh over it.
                // The registry tells every later context which imported mesh it stands for.
                Undo.RegisterCreatedObjectUndo(clone, undoLabel);
                if (entry.meshFilter != null)
                {
                    Undo.RecordObject(entry.meshFilter, undoLabel);
                    entry.meshFilter.sharedMesh = clone;
                    if (PrefabUtility.IsPartOfPrefabInstance(entry.meshFilter))
                        PrefabUtility.RecordPrefabInstancePropertyModifications(entry.meshFilter);
                }
                entry.originalMesh = clone;
                entry.sceneEditMesh = clone;
                SceneEditRegistry.Register(entry.meshFilter, shared ? entry.fbxMesh : source, clone);
                // A copy of a shared merge is still that merge.
                if (shared) MeshMergeRecords.Carry(source, clone);
                mesh = clone;
            }
            else if (workingCopy)
            {
                // A pipeline working copy (the transfer workflow's weld or symmetry split) is not
                // Undo's to keep, so the edit goes into a clone that is: the clone is the renderer's
                // scene edit, which no reset destroys, and the copy goes through Undo, registered as
                // the working copy it was, of the scene edit it was taken from when there was one,
                // so an Undo of the edit brings the pipeline state back as it stood instead of
                // leaving a stray mesh on the renderer. That earlier edit, now part of the clone,
                // goes through Undo with the copy.
                var prior = entry.sceneEditMesh;
                var clone = EditableCopy(source);
                if (clone == null) return false;
                clone.name = entry.fbxMesh != null ? entry.fbxMesh.name : source.name;
                Undo.RegisterCreatedObjectUndo(clone, undoLabel);
                if (entry.meshFilter != null)
                {
                    Undo.RecordObject(entry.meshFilter, undoLabel);
                    entry.meshFilter.sharedMesh = clone;
                    if (PrefabUtility.IsPartOfPrefabInstance(entry.meshFilter))
                        PrefabUtility.RecordPrefabInstancePropertyModifications(entry.meshFilter);
                }
                SceneEditRegistry.Register(entry.meshFilter, entry.fbxMesh, source, workingCopy: true, baseline: prior);
                SceneEditRegistry.Register(entry.meshFilter, entry.fbxMesh, clone);
                // The clone carries the merge the earlier edit was (or the working copy was taken from).
                MeshMergeRecords.Carry(prior, clone);
                // The copy and the earlier edit go through Undo unless another renderer still shows
                // them (the object was duplicated while they were on it).
                if (!LodGroupUtility.IsMeshReferenced(source)) Undo.DestroyObjectImmediate(source);
                if (prior != null && prior != entry.fbxMesh && !AssetDatabase.Contains(prior) && !LodGroupUtility.IsMeshReferenced(prior))
                    Undo.DestroyObjectImmediate(prior);
                entry.originalMesh = clone;
                entry.sceneEditMesh = clone;
                mesh = clone;
            }
            else
            {
                mesh = source;
            }

            // A complete snapshot, not RecordObject: the callers rewrite the whole mesh, and the
            // property diff of a recorded mesh against its rewrite, which Undo makes at its next
            // operation, grows with every such mesh in the group (minutes from the third mesh of an
            // Optimize Mesh run). For a clone it also gives Redo the rewritten geometry.
            Undo.RegisterCompleteObjectUndo(mesh, undoLabel);
            return true;
        }

        // The mesh to edit in place of source; null (with a warning) when an unreadable one cannot
        // be copied, so a batch fix skips that mesh instead of stopping halfway.
        static Mesh EditableCopy(Mesh source)
        {
            if (source.isReadable) return UnityEngine.Object.Instantiate(source);
            try { return MeshAccess.ReadableCopy(source); }
            catch (Exception error)
            {
                UvtLog.Warn($"[Cleanup] Skipped '{source.name}': its readable copy failed: {error.Message}");
                return null;
            }
        }

        // ── Degenerate triangle detection / removal ──

        /// <summary>
        /// Counts the faces without area: a repeated or missing vertex, or a height that is
        /// nothing next to the longest edge (<see cref="MeshValidation.DegenerateFaceMask"/>, the
        /// faces Prepare's Validate reports), however large the face. Requires a readable mesh;
        /// returns 0 when unreadable.
        /// </summary>
        public static int CountDegenerateTriangles(Mesh mesh)
        {
            if (mesh == null || !mesh.isReadable) return 0;
            var verts = mesh.vertices;
            int count = 0;
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                // A quad counts by its two triangles, as in Validate (MeshValidation.Triangles).
                var topology = mesh.GetTopology(s);
                if (topology != MeshTopology.Triangles && topology != MeshTopology.Quads) continue;
                count += MeshValidation.DegenerateFaceMask(verts, mesh.GetTriangles(s)).Count(flat => flat);
            }
            return count;
        }

        /// <summary>
        /// Removes the faces <see cref="CountDegenerateTriangles"/> counts and returns how many
        /// of them are gone. A triangle is dropped. A quad stays a quad: one with no area on
        /// either half is dropped, and one flat on one half only (three corners on a line) is
        /// split along its other diagonal, which gives both halves area. Caller is responsible
        /// for cloning asset-backed meshes and wrapping in an Undo group.
        /// </summary>
        public static int RemoveDegenerateTriangles(Mesh mesh)
        {
            if (mesh == null || !mesh.isReadable) return 0;
            int removed = RemoveDegenerateFaces(mesh, out int stuck);
            if (stuck > 0)
                UvtLog.Warn($"[Cleanup] {mesh.name}: {stuck} quad(s) with a doubled corner stay degenerate: a quad submesh cannot hold the triangle each is.");
            if (removed > 0)
            {
                mesh.RecalculateBounds();
                VertexChannels.RaiseChanged(mesh);
            }
            return removed;
        }

        /// <summary>
        /// <see cref="RemoveDegenerateTriangles"/> without its notifications, for a mesh nothing
        /// shows yet: the degenerate faces gone, and in <paramref name="stuck"/> the quads left
        /// flat on one half whichever diagonal splits them (two corners at one point).
        /// </summary>
        internal static int RemoveDegenerateFaces(Mesh mesh, out int stuck)
        {
            stuck = 0;
            var verts = mesh.vertices;
            int removed = 0;
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                var topology = mesh.GetTopology(s);
                if (topology == MeshTopology.Triangles) removed += RemoveFlatTriangles(mesh, s, verts);
                else if (topology == MeshTopology.Quads) removed += RemoveFlatQuads(mesh, s, verts, ref stuck);
            }
            return removed;
        }

        // ── Duplicate face detection / removal ──

        /// <summary>
        /// Counts the triangles that repeat another one of the same submesh: the same
        /// positions in the same winding (<see cref="MeshValidation.DuplicateFaceMask"/>). A quad
        /// that repeats another quad counts by its two triangles.
        /// Requires a readable mesh; returns 0 when unreadable.
        /// </summary>
        public static int CountDuplicateFaces(Mesh mesh)
        {
            if (mesh == null || !mesh.isReadable) return 0;
            var verts = mesh.vertices;
            int count = 0;
            for (int s = 0; s < mesh.subMeshCount; s++)
                count += DuplicateTriangles(mesh, s, verts).Count(copy => copy);
            return count;
        }

        /// <summary>
        /// Per triangle of <see cref="MeshFaces.Triangles(Mesh, int)"/>, whether it repeats an earlier face of its
        /// submesh. A quad is compared whole, by its four corners, so both its triangles are copies or neither is.
        /// </summary>
        internal static bool[] DuplicateTriangles(Mesh mesh, int submesh, Vector3[] positions)
        {
            if (mesh.GetTopology(submesh) != MeshTopology.Quads)
                return MeshValidation.DuplicateFaceMask(positions, MeshFaces.Triangles(mesh, submesh));
            var copies = MeshValidation.DuplicateQuadMask(positions, mesh.GetIndices(submesh));
            var halves = new bool[copies.Length * 2];
            for (int f = 0; f < halves.Length; f++) halves[f] = copies[f / 2];
            return halves;
        }

        /// <summary>
        /// Removes the triangles <see cref="CountDuplicateFaces"/> counts (the first of each
        /// set stays, quads stay quads) and returns how many are gone. Caller is responsible for
        /// cloning asset-backed meshes and wrapping in an Undo group.
        /// </summary>
        public static int RemoveDuplicateFaces(Mesh mesh)
        {
            if (mesh == null || !mesh.isReadable) return 0;
            var verts = mesh.vertices;
            int removed = 0;
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                var topology = mesh.GetTopology(s);
                if (!MeshFaces.Is(topology)) continue;
                bool quads = topology == MeshTopology.Quads;
                var faces = mesh.GetIndices(s);
                int corners = quads ? 4 : 3;
                var kept = WithoutFaces(faces, corners, quads
                    ? MeshValidation.DuplicateQuadMask(verts, faces) : MeshValidation.DuplicateFaceMask(verts, faces));
                if (kept.Count == faces.Length) continue;
                mesh.SetIndices(kept.ToArray(), topology, s);
                removed += (faces.Length - kept.Count) / corners * (corners - 2);
            }
            if (removed > 0) VertexChannels.RaiseChanged(mesh);
            return removed;
        }

        static List<int> WithoutFaces(int[] indices, int corners, bool[] drop)
        {
            var kept = new List<int>(indices.Length);
            for (int f = 0; f < drop.Length; f++)
                for (int k = 0; k < corners && !drop[f]; k++) kept.Add(indices[f * corners + k]);
            return kept;
        }

        static int RemoveFlatTriangles(Mesh mesh, int submesh, Vector3[] verts)
        {
            var tris = mesh.GetTriangles(submesh);
            var flat = MeshValidation.DegenerateFaceMask(verts, tris);
            var kept = new List<int>(tris.Length);
            for (int f = 0; f < flat.Length; f++)
            {
                if (flat[f]) continue;
                kept.Add(tris[f * 3]); kept.Add(tris[f * 3 + 1]); kept.Add(tris[f * 3 + 2]);
            }
            if (kept.Count != tris.Length) mesh.SetTriangles(kept, submesh);
            return (tris.Length - kept.Count) / 3;
        }

        // A quad a b c d is two triangles along its first diagonal: a b c and a c d (Unity's
        // split, and Validate's). Started from b it is the same face split along b d.
        static int RemoveFlatQuads(Mesh mesh, int submesh, Vector3[] verts, ref int stuck)
        {
            var quads = mesh.GetIndices(submesh);
            var halves = new int[quads.Length * 3];   // per quad: a b c, a c d, b c d, b d a
            for (int q = 0; q + 3 < quads.Length; q += 4)
            {
                int a = quads[q], b = quads[q + 1], c = quads[q + 2], d = quads[q + 3];
                new[] { a, b, c, a, c, d, b, c, d, b, d, a }.CopyTo(halves, q * 3);
            }
            var flat = MeshValidation.DegenerateFaceMask(verts, halves);
            var kept = new List<int>(quads.Length);
            int removed = 0;
            bool changed = false;
            for (int q = 0; q + 3 < quads.Length; q += 4)
            {
                bool first = flat[q], second = flat[q + 1];
                if (first && second) { removed += 2; changed = true; continue; }
                bool turn = (first || second) && !flat[q + 2] && !flat[q + 3];
                if (turn) { removed++; changed = true; }
                else if (first || second) stuck++;
                for (int k = 0; k < 4; k++) kept.Add(quads[q + (k + (turn ? 1 : 0)) % 4]);
            }
            if (changed) mesh.SetIndices(kept.ToArray(), MeshTopology.Quads, submesh);
            return removed;
        }

        // ── Unused vertex detection / compaction ──

        /// <summary>
        /// Returns a per-vertex boolean mask where true = vertex not referenced by any triangle.
        /// Returns null for unreadable meshes.
        /// </summary>
        internal static bool[] GetUnusedVertexMask(Mesh mesh)
        {
            if (mesh == null || !mesh.isReadable) return null;
            var used = new bool[mesh.vertexCount];
            int subCount = mesh.subMeshCount;
            for (int s = 0; s < subCount; s++)
            {
                var tris = mesh.GetTriangles(s);
                for (int t = 0; t < tris.Length; t++)
                    if (tris[t] >= 0 && tris[t] < used.Length) used[tris[t]] = true;
            }
            // Invert: true = unused
            var mask = new bool[mesh.vertexCount];
            for (int i = 0; i < mask.Length; i++)
                mask[i] = !used[i];
            return mask;
        }

        /// <summary>
        /// Returns the number of vertices not referenced by any submesh triangle.
        /// Requires a readable mesh.
        /// </summary>
        public static int CountUnusedVertices(Mesh mesh)
        {
            if (mesh == null || !mesh.isReadable) return 0;
            var used = new HashSet<int>();
            int subCount = mesh.subMeshCount;
            for (int s = 0; s < subCount; s++)
            {
                var tris = mesh.GetTriangles(s);
                for (int t = 0; t < tris.Length; t++) used.Add(tris[t]);
            }
            return Mathf.Max(0, mesh.vertexCount - used.Count);
        }

        /// <summary>
        /// Removes unreferenced vertices and remaps submesh indices; quads stay quads. Skips meshes
        /// with blend shapes (remap can corrupt deltas), or with lines or points, and returns 0. Caller owns
        /// cloning and Undo. Returns the number of vertices removed.
        /// </summary>
        public static int CompactVertices(Mesh mesh)
        {
            if (mesh == null || !mesh.isReadable) return 0;
            if (mesh.blendShapeCount > 0)
            {
                UvtLog.Warn($"[Cleanup] Skipped CompactVertices on '{mesh.name}' — blend shapes present.");
                return 0;
            }

            var topology = SubmeshTopology.Capture(mesh);
            if (topology == null)
            {
                UvtLog.Warn($"[Cleanup] Skipped CompactVertices on '{mesh.name}': a submesh of lines or points.");
                return 0;
            }

            var remapped = (int[])topology.Triangles.Clone();
            var oldToNew = new Dictionary<int, int>();
            var order = new List<int>(mesh.vertexCount);
            for (int t = 0; t < remapped.Length; t++)
            {
                int oi = remapped[t];
                if (!oldToNew.TryGetValue(oi, out int ni))
                {
                    oldToNew[oi] = ni = order.Count;
                    order.Add(oi);
                }
                remapped[t] = ni;
            }

            int srcVertCount = mesh.vertexCount;
            int newCount = order.Count;
            int removed = srcVertCount - newCount;
            if (removed <= 0) return 0;

            var srcPos = mesh.vertices;
            var srcNorm = mesh.normals;
            var srcTan = mesh.tangents;
            var srcColors = mesh.colors;
            var srcBw = mesh.boneWeights;

            bool hasNorm = srcNorm != null && srcNorm.Length == srcVertCount;
            bool hasTan = srcTan != null && srcTan.Length == srcVertCount;
            bool hasCol = srcColors != null && srcColors.Length == srcVertCount;
            bool hasBw = srcBw != null && srcBw.Length == srcVertCount;

            var newPos = new Vector3[newCount];
            var newNorm = hasNorm ? new Vector3[newCount] : null;
            var newTan = hasTan ? new Vector4[newCount] : null;
            var newColors = hasCol ? new Color[newCount] : null;
            var newBw = hasBw ? new BoneWeight[newCount] : null;

            var srcUvs = new List<Vector4>[8];
            var newUvs = new List<Vector4>[8];
            for (int ch = 0; ch < 8; ch++)
            {
                var tmp = new List<Vector4>();
                mesh.GetUVs(ch, tmp);
                if (tmp.Count == srcVertCount)
                {
                    srcUvs[ch] = tmp;
                    var dst = new List<Vector4>(newCount);
                    for (int i = 0; i < newCount; i++) dst.Add(default);
                    newUvs[ch] = dst;
                }
            }

            for (int ni = 0; ni < newCount; ni++)
            {
                int oi = order[ni];
                newPos[ni] = srcPos[oi];
                if (newNorm != null) newNorm[ni] = srcNorm[oi];
                if (newTan != null) newTan[ni] = srcTan[oi];
                if (newColors != null) newColors[ni] = srcColors[oi];
                if (newBw != null) newBw[ni] = srcBw[oi];
                for (int ch = 0; ch < 8; ch++)
                    if (newUvs[ch] != null)
                        newUvs[ch][ni] = srcUvs[ch][oi];
            }

            mesh.Clear();
            if (newCount > 65535)
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;

            mesh.SetVertices(newPos);
            if (newNorm != null) mesh.SetNormals(newNorm);
            if (newTan != null) mesh.SetTangents(newTan);
            if (newColors != null) mesh.SetColors(newColors);
            if (newBw != null) mesh.boneWeights = newBw;
            for (int ch = 0; ch < 8; ch++)
                if (newUvs[ch] != null)
                    mesh.SetUVs(ch, newUvs[ch]);

            topology.Apply(mesh, remapped);
            mesh.RecalculateBounds();
            // The compacted mesh keeps its instance ID — cached views (inspection
            // reports) must drop their pre-compaction copies.
            VertexChannels.RaiseChanged(mesh);
            return removed;
        }

        // ── Import Settings scan ──

        /// <summary>
        /// Describes a destructive Unity import flag on a model asset that conflicts
        /// with the tool's mesh/UV2 workflow.
        /// </summary>
        public struct ImportSettingsIssue
        {
            public enum Kind
            {
                GenerateSecondaryUV,
                WeldVertices,
                MeshCompression,
                MeshOptimization,
                /// <summary>No longer reported: the meshes are read whatever Read/Write says.</summary>
                NotReadable,
            }
            public string assetPath;
            public Kind kind;
            public string description;
            /// <summary>The setting damages lightmap UVs the model has; false: it would, once it has some.</summary>
            public bool isHardIssue;
        }

        /// <summary>
        /// Scans a ModelImporter for flags that conflict with the tool's UV2/mesh
        /// workflow. See <see cref="Uv2AssetPostprocessor.PrepareImportSettings"/>
        /// for the canonical enforcement logic — this scan only reports state. A model
        /// with lightmap UVs of the tool in its sidecar has hard issues; on any other
        /// these are Unity's own defaults, and nothing is broken yet.
        /// </summary>
        public static void ScanImportSettings(string assetPath, List<ImportSettingsIssue> sink)
            => ScanImportSettings(assetPath, sink, SidecarStore.TryFindFirst(new[] { assetPath }, out _, out _, withUv2: true));

        internal static void ScanImportSettings(string assetPath, List<ImportSettingsIssue> sink, bool hasLightmapUvs)
        {
            if (string.IsNullOrEmpty(assetPath) || sink == null) return;
            var importer = AssetImporter.GetAtPath(assetPath) as ModelImporter;
            if (importer == null) return;

            string fbxName = System.IO.Path.GetFileName(assetPath);
            // What the setting does to the lightmap UVs the model has, or would do to those it gets.
            string Words(string setting, string does) => hasLightmapUvs
                ? $"{fbxName}: {setting}: Unity {does} the lightmap UVs Mesh Lab made."
                : $"{fbxName}: {setting}. No fault now: it matters once Mesh Lab makes lightmap UVs for this model.";

            if (importer.generateSecondaryUV)
            {
                sink.Add(new ImportSettingsIssue
                {
                    assetPath = assetPath,
                    kind = ImportSettingsIssue.Kind.GenerateSecondaryUV,
                    isHardIssue = hasLightmapUvs,
                    description = Words("Generate Lightmap UVs is on", "writes its own over"),
                });
            }
            if (importer.weldVertices)
            {
                sink.Add(new ImportSettingsIssue
                {
                    assetPath = assetPath,
                    kind = ImportSettingsIssue.Kind.WeldVertices,
                    isHardIssue = hasLightmapUvs,
                    description = Words("Weld Vertices is on", "may change"),
                });
            }
            if (importer.meshCompression != ModelImporterMeshCompression.Off)
            {
                sink.Add(new ImportSettingsIssue
                {
                    assetPath = assetPath,
                    kind = ImportSettingsIssue.Kind.MeshCompression,
                    isHardIssue = hasLightmapUvs,
                    description = Words("Mesh Compression is " + importer.meshCompression, "rounds"),
                });
            }
            // Unity 2022.1+ unified the two booleans into this bitmask.
            var optFlags = importer.meshOptimizationFlags;
            if (optFlags != 0)
            {
                sink.Add(new ImportSettingsIssue
                {
                    assetPath = assetPath,
                    kind = ImportSettingsIssue.Kind.MeshOptimization,
                    isHardIssue = hasLightmapUvs,
                    description = Words("Optimize Mesh is on", "reorders the vertices and may no longer find"),
                });
            }
        }
    }
}
