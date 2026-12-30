// MeshHygieneUtility.cs — Shared helpers for mesh, name, and collision hygiene.
// Extracted from CleanupTool and LightmapTransferTool so cross-tool logic lives in
// one place and is consistent across tools.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;

namespace SashaRX.MeshLab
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
    /// A joined one stays one group for as long as nothing else was done between its steps: one Undo then takes all of it back.
    /// </summary>
    internal sealed class SlicedUndo : IDisposable
    {
        readonly string label;
        readonly bool joined;
        int group;
        bool open;

        internal SlicedUndo(string label, bool joined = false)
        {
            this.label = label;
            this.joined = joined;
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
            // What RecordObject was told of is compared here, or it would land in the group after this one.
            Undo.FlushUndoRecordObjects();
            Undo.CollapseUndoOperations(group);
            // A drag under way records into the group that is open, with no new one begun: it is never left ours.
            if (!joined || GUIUtility.hotControl != 0) Undo.IncrementCurrentGroup();
            open = false;
        }

        /// <summary>A new group for the next step, or a joined one's own again; called when the step resumes.</summary>
        internal void Resume()
        {
            if (open) return;
            if (joined && Undo.GetCurrentGroup() == group) open = true;
            else Open();
        }

        public void Dispose()
        {
            Pause();
            if (joined && Undo.GetCurrentGroup() == group) Undo.IncrementCurrentGroup();
        }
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
        /// Returns the total triangle count across all submeshes, a quad as two and lines and points as none. Safe to call on
        /// non-readable meshes.
        /// </summary>
        public static int GetTriangleCount(Mesh mesh) => mesh == null ? 0 : (int)Math.Min(int.MaxValue, MeshFaces.TriangleCount(mesh));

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
        internal static SlicedUndo BeginSlicedUndo(string label, bool joined = false) => new SlicedUndo(label, joined);

        /// <summary>
        /// Runs <paramref name="write"/> as one Undo step of its own named <paramref name="label"/>: for the last step of a job,
        /// which comes in whatever group the editor is at by then, and must not join what the user did before or does next.
        /// </summary>
        internal static void AsOneUndoStep(string label, Action write)
        {
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(label);
            try { write(); }
            finally
            {
                // What RecordObject was told of is compared here, or it would land in the group after this one.
                Undo.FlushUndoRecordObjects();
                Undo.CollapseUndoOperations(group);
                Undo.IncrementCurrentGroup();
            }
        }

        /// <summary>
        /// Keeps a change just made to <paramref name="changed"/> as an override of the prefab instance it is part of;
        /// nothing for an object of no instance. <see cref="Undo.RecordObject"/> stands before the change, this after it.
        /// </summary>
        internal static void RecordOverride(UnityEngine.Object changed)
        {
            if (PrefabUtility.IsPartOfPrefabInstance(changed)) PrefabUtility.RecordPrefabInstancePropertyModifications(changed);
        }

        // ── Mesh mutation helpers ──

        /// <summary>
        /// Whether an entry's mesh is imported from an FBX: a save of it keeps the file's own vertices and the material
        /// slots of its node.
        /// </summary>
        internal static bool FromFbx(MeshEntry entry)
        {
            var imported = entry?.fbxMesh;
            return imported != null && SidecarStore.IsFbxPath(AssetDatabase.GetAssetPath(imported));
        }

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
            if (!CanEdit(entry, null, out var source, out var edit)) return false;
            if (edit == MeshEdit.InPlace) mesh = source;
            else
            {
                mesh = EditableCopy(source);
                if (mesh == null) return false;
                TakeOver(entry, source, mesh, edit, undoLabel, null);
            }
            RecordWhole(mesh, undoLabel);
            return true;
        }

        /// <summary>
        /// A copy of the mesh <see cref="PrepareWritable"/> would make writable, for an edit that is put in place later by
        /// <see cref="PutInPlace"/>: nothing of the scene changes. Null (with a warning) when the mesh cannot be edited.
        /// </summary>
        internal static Mesh CopyToEdit(MeshEntry entry, out Mesh source)
        {
            // Whether another renderer shows the mesh too is asked when the edit is put in place.
            if (!CanEdit(entry, MeshUsers.None, out source, out _)) return null;
            var copy = EditableCopy(source);
            if (copy != null) copy.name = source.name;
            return copy;
        }

        /// <summary>
        /// Puts <paramref name="edited"/>, an edited <see cref="CopyToEdit"/> of the entry's mesh, where
        /// <see cref="PrepareWritable"/> and the same edit would have left the mesh, and returns the mesh the entry has now:
        /// the copy itself where that makes a clone, else the entry's own mesh with the copy's content, the copy gone. Null
        /// (with a warning) when the mesh cannot be edited any more; the copy is then left to the caller. With
        /// <paramref name="forThisRenderer"/> the edit goes with a change of this renderer alone (its material slots): a mesh
        /// of the scene that another renderer shows too is then left as it is there, and this one takes the copy.
        /// </summary>
        internal static Mesh PutInPlace(MeshEntry entry, Mesh edited, string undoLabel, MeshUsers users, bool forThisRenderer = false)
        {
            if (!CanEdit(entry, users, out var source, out var edit)) return null;
            if (forThisRenderer && edit == MeshEdit.InPlace && ShownBeside(users, source, entry.meshFilter)) edit = MeshEdit.CloneOfScene;
            if (edit != MeshEdit.InPlace)
            {
                edited.hideFlags = HideFlags.None;
                TakeOver(entry, source, edited, edit, undoLabel, users);
                RecordWhole(edited, undoLabel);
                return edited;
            }
            RecordWhole(source, undoLabel);
            var flags = source.hideFlags;
            CopyContent(edited, source);
            source.hideFlags = flags;
            EditorUtility.SetDirty(source);
            UnityEngine.Object.DestroyImmediate(edited);
            return source;
        }

        // CopySerialized leaves a mesh with bone weights without a vertex, so what is skinned or has blend shapes is copied
        // through the mesh's own calls.
        static void CopyContent(Mesh from, Mesh to)
        {
            if (!MeshAccess.IsDeformed(from))
            {
                // Emptied first: the copy's streams then come in place of the old ones whatever their layout.
                to.Clear();
                EditorUtility.CopySerialized(from, to);
                return;
            }
            to.name = from.name;
            new MeshVertexStreams(from).Write(to, Enumerable.Range(0, from.vertexCount).ToArray());
            to.indexFormat = from.indexFormat;
            to.subMeshCount = from.subMeshCount;
            for (int s = 0; s < from.subMeshCount; s++)
                to.SetIndices(from.GetIndices(s, false), from.GetTopology(s), s, true, (int)from.GetBaseVertex(s));
            var (positions, normals, tangents) = (new Vector3[from.vertexCount], new Vector3[from.vertexCount], new Vector3[from.vertexCount]);
            for (int shape = 0; shape < from.blendShapeCount; shape++)
                for (int frame = 0; frame < from.GetBlendShapeFrameCount(shape); frame++)
                {
                    from.GetBlendShapeFrameVertices(shape, frame, positions, normals, tangents);
                    to.AddBlendShapeFrame(from.GetBlendShapeName(shape), from.GetBlendShapeFrameWeight(shape, frame), positions, normals, tangents);
                }
            to.bounds = from.bounds;
        }

        // How a mesh is edited: as it is, or as a clone in its place, of an asset, of a mesh of the scene, of a scene edit
        // another renderer shows too, or of a pipeline working copy.
        enum MeshEdit { InPlace, CloneOfAsset, CloneOfScene, CloneOfShared, CloneOfWorkingCopy }

        // users: who shows which mesh, for many entries; null: the loaded objects are searched for this one.
        static bool ShownBeside(MeshUsers users, Mesh mesh, Component except)
            => users != null ? users.Shows(mesh, except) : LodGroupUtility.IsMeshReferenced(mesh, except);

        static bool CanEdit(MeshEntry entry, MeshUsers users, out Mesh source, out MeshEdit edit)
        {
            source = null;
            edit = MeshEdit.InPlace;
            if (entry == null) return false;
            source = entry.originalMesh ?? entry.fbxMesh;
            if (source == null) return false;

            // A scene edit another renderer shows too (the object was duplicated with it on) is
            // copied before it is edited: the edit on this renderer must leave the other as it is.
            bool shared = source == entry.sceneEditMesh && source != entry.fbxMesh && ShownBeside(users, source, entry.meshFilter);
            if (AssetDatabase.Contains(source)) edit = shared ? MeshEdit.CloneOfShared : MeshEdit.CloneOfAsset;
            else if (shared) edit = MeshEdit.CloneOfShared;
            else if (source != entry.fbxMesh && source != entry.sceneEditMesh) edit = MeshEdit.CloneOfWorkingCopy;
            // An unreadable mesh is edited in a readable copy (MeshAccess), which carries no
            // skinning or blend shapes; one that would be edited in place cannot be.
            if (!source.isReadable && MeshAccess.IsDeformed(source))
            {
                UvtLog.Warn($"[Cleanup] Skipped '{source.name}': it is skinned or has blend shapes and Read/Write is off, so its readable copy would lose them. Enable Read/Write on its importer to edit it.");
                return false;
            }
            if (!source.isReadable && edit == MeshEdit.InPlace)
            {
                UvtLog.Warn($"[Cleanup] Skipped '{source.name}': mesh not readable (enable Read/Write in import settings).");
                return false;
            }
            return true;
        }

        // The clone becomes the renderer's mesh and the entry's scene edit, recorded for Undo.
        static void TakeOver(MeshEntry entry, Mesh source, Mesh clone, MeshEdit edit, string undoLabel, MeshUsers users)
        {
            bool workingCopy = edit == MeshEdit.CloneOfWorkingCopy, shared = edit == MeshEdit.CloneOfShared;
            clone.name = workingCopy && entry.fbxMesh != null ? entry.fbxMesh.name : source.name;
            var prior = entry.sceneEditMesh;
            // The clone is the renderer's new mesh, not a pipeline working copy: Undo
            // destroys it together with the swap, and a context refresh keeps it
            // (MeshEntry.sceneEditMesh) instead of restoring the imported mesh over it.
            // The registry tells every later context which imported mesh it stands for.
            Undo.RegisterCreatedObjectUndo(clone, undoLabel);
            if (entry.meshFilter != null)
            {
                users?.Moved(entry.meshFilter, entry.meshFilter.sharedMesh, clone);
                Undo.RecordObject(entry.meshFilter, undoLabel);
                entry.meshFilter.sharedMesh = clone;
                RecordOverride(entry.meshFilter);
            }
            if (workingCopy)
            {
                // A pipeline working copy (the transfer workflow's weld or symmetry split) is not
                // Undo's to keep, so the edit goes into a clone that is: the clone is the renderer's
                // scene edit, which no reset destroys, and the copy goes through Undo, registered as
                // the working copy it was, of the scene edit it was taken from when there was one,
                // so an Undo of the edit brings the pipeline state back as it stood instead of
                // leaving a stray mesh on the renderer. That earlier edit, now part of the clone,
                // goes through Undo with the copy.
                SceneEditRegistry.Register(entry.meshFilter, entry.fbxMesh, source, workingCopy: true, baseline: prior);
                SceneEditRegistry.Register(entry.meshFilter, entry.fbxMesh, clone);
                // The clone carries the merge the earlier edit was (or the working copy was taken from).
                MeshMergeRecords.Carry(prior, clone);
                // The copy and the earlier edit go through Undo unless another renderer still shows
                // them (the object was duplicated while they were on it).
                if (!ShownBeside(users, source, null)) Undo.DestroyObjectImmediate(source);
                if (prior != null && prior != entry.fbxMesh && !AssetDatabase.Contains(prior) && !ShownBeside(users, prior, null))
                    Undo.DestroyObjectImmediate(prior);
            }
            else
            {
                SceneEditRegistry.Register(entry.meshFilter, shared ? entry.fbxMesh : source, clone);
                // A copy of a shared merge is still that merge.
                if (shared) MeshMergeRecords.Carry(source, clone);
            }
            entry.originalMesh = clone;
            entry.sceneEditMesh = clone;
        }

        // A complete snapshot, not RecordObject: the callers rewrite the whole mesh, and the
        // property diff of a recorded mesh against its rewrite, which Undo makes at its next
        // operation, grows with every such mesh in the group (minutes from the third mesh of an
        // Optimize Mesh run). For a clone it also gives Redo the rewritten geometry.
        static void RecordWhole(Mesh mesh, string undoLabel) => Undo.RegisterCompleteObjectUndo(mesh, undoLabel);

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
            return CountDegenerateTriangles(mesh.vertices, SubmeshIndices(mesh));
        }

        /// <summary><see cref="CountDegenerateTriangles(Mesh)"/> over the arrays of <see cref="SubmeshIndices"/>, safe on a worker.</summary>
        internal static int CountDegenerateTriangles(Vector3[] positions, IEnumerable<(MeshTopology topology, int[] indices)> submeshes)
            => submeshes.Where(s => s.topology == MeshTopology.Triangles || s.topology == MeshTopology.Quads)
                .Sum(s => MeshValidation.DegenerateFaceMask(positions, s.indices).Count(flat => flat));

        /// <summary>
        /// Each submesh's topology and indices, a submesh of quads as the two triangles of each, as Validate reads it
        /// (<see cref="MeshValidation.Triangles"/>). Requires a readable mesh.
        /// </summary>
        internal static List<(MeshTopology topology, int[] indices)> SubmeshIndices(Mesh mesh)
        {
            var submeshes = new List<(MeshTopology, int[])>(mesh.subMeshCount);
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                var topology = mesh.GetTopology(s);
                submeshes.Add((topology, topology == MeshTopology.Quads ? mesh.GetTriangles(s) : mesh.GetIndices(s)));
            }
            return submeshes;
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
            return CountDuplicateFaces(mesh.vertices, SubmeshIndices(mesh));
        }

        /// <summary><see cref="CountDuplicateFaces(Mesh)"/> over the arrays of <see cref="SubmeshIndices"/>, safe on a worker.</summary>
        internal static int CountDuplicateFaces(Vector3[] positions, IEnumerable<(MeshTopology topology, int[] indices)> submeshes)
            => submeshes.Sum(s => DuplicateTriangles(s.topology, s.indices, positions).Count(copy => copy));

        /// <summary>
        /// Per triangle of a submesh, whether it repeats an earlier face. <paramref name="triangles"/> are
        /// <see cref="MeshFaces.Triangles(Mesh, int)"/>, <paramref name="topology"/> the submesh's own. A quad is compared
        /// whole, by its four corners, so both its triangles are copies or neither is.
        /// </summary>
        internal static bool[] DuplicateTriangles(MeshTopology topology, int[] triangles, Vector3[] positions)
        {
            if (!MeshFaces.Is(topology)) return Array.Empty<bool>();
            if (topology == MeshTopology.Triangles) return MeshValidation.DuplicateFaceMask(positions, triangles);
            var quads = new int[triangles.Length / 6 * 4];
            for (int q = 0, t = 0; q < quads.Length; q += 4, t += 6)
                (quads[q], quads[q + 1], quads[q + 2], quads[q + 3]) = (triangles[t], triangles[t + 1], triangles[t + 2], triangles[t + 5]);
            var copies = MeshValidation.DuplicateQuadMask(positions, quads);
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
            var kept = WithoutFaces(tris, 3, MeshValidation.DegenerateFaceMask(verts, tris));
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
        /// Returns a per-vertex boolean mask where true = vertex not referenced by any submesh:
        /// by no face, and by no line or point either.
        /// Returns null for unreadable meshes.
        /// </summary>
        internal static bool[] GetUnusedVertexMask(Mesh mesh)
        {
            if (mesh == null || !mesh.isReadable) return null;
            return UnusedVertexMask(mesh.vertexCount, SubmeshIndices(mesh));
        }

        /// <summary><see cref="GetUnusedVertexMask"/> over the arrays of <see cref="SubmeshIndices"/>, safe on a worker.</summary>
        internal static bool[] UnusedVertexMask(int vertexCount, IEnumerable<(MeshTopology topology, int[] indices)> submeshes)
        {
            var unused = Enumerable.Repeat(true, vertexCount).ToArray();
            foreach (var (_, indices) in submeshes)
                foreach (int i in indices)
                    if (i >= 0 && i < unused.Length) unused[i] = false;
            return unused;
        }

        /// <summary>
        /// Returns the number of vertices <see cref="GetUnusedVertexMask"/> marks.
        /// Requires a readable mesh; returns 0 when unreadable.
        /// </summary>
        public static int CountUnusedVertices(Mesh mesh)
            => GetUnusedVertexMask(mesh)?.Count(unused => unused) ?? 0;

        /// <summary>
        /// Removes unreferenced vertices and remaps submesh indices; every submesh keeps its
        /// topology, quads too, and every vertex attribute its format. Skips meshes
        /// with blend shapes (remap can corrupt deltas) and returns 0. Caller owns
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

            var topologies = new MeshTopology[mesh.subMeshCount];
            var indices = new int[topologies.Length][];
            // Vertices keep the order the faces name them in first: -1 for one that nothing has named.
            var oldToNew = Enumerable.Repeat(-1, mesh.vertexCount).ToArray();
            var order = new List<int>(oldToNew.Length);
            for (int s = 0; s < topologies.Length; s++)
            {
                topologies[s] = mesh.GetTopology(s);
                indices[s] = mesh.GetIndices(s);
                for (int i = 0; i < indices[s].Length; i++)
                {
                    int old = indices[s][i];
                    if (oldToNew[old] < 0)
                    {
                        oldToNew[old] = order.Count;
                        order.Add(old);
                    }
                    indices[s][i] = oldToNew[old];
                }
            }

            int removed = oldToNew.Length - order.Count;
            if (removed == 0) return 0;

            new MeshVertexStreams(mesh).Write(mesh, order);
            mesh.subMeshCount = topologies.Length;
            for (int s = 0; s < topologies.Length; s++) mesh.SetIndices(indices[s], topologies[s], s);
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
