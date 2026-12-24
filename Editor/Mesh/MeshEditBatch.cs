// MeshEditBatch.cs — A fix of many meshes of the model, made in steps and put in place in one.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// Edits the meshes of many entries over many frames and changes the scene once: <see cref="Edit"/> works on a copy that
    /// nothing shows, a mesh a call, and <see cref="Write"/> puts every copy in place in one Undo step, the way
    /// <see cref="MeshHygieneUtility.PrepareWritable"/> would have made each mesh writable. Disposed before
    /// <see cref="Write"/> (a Cancel, an error, the model read again) it leaves the scene and every mesh as they were.
    /// Main thread.
    /// </summary>
    internal sealed class MeshEditBatch : IDisposable
    {
        sealed class Pending
        {
            internal readonly MeshEntry Entry;
            internal readonly Mesh Source, Copy;
            // The mesh the renderer showed then: another one given to it since is not to be covered by the copy.
            internal readonly Mesh Shown;
            // How often the source was changed when the copy was taken: a change since then is not in the copy.
            internal readonly int Changes;
            internal readonly Action<Mesh> Written;
            // The copy is the scene's and its Undo's now, or gone into the mesh it was taken from.
            internal bool Placed;

            internal Pending(MeshEntry entry, Mesh source, Mesh copy, Action<Mesh> written)
            {
                Entry = entry;
                Source = source;
                Copy = copy;
                Shown = entry.meshFilter ? entry.meshFilter.sharedMesh : null;
                Changes = EditorUtility.GetDirtyCount(source);
                Written = written;
            }
        }

        readonly List<Pending> pending = new List<Pending>();

        /// <summary>How many meshes were changed and wait for <see cref="Write"/>.</summary>
        internal int Count => pending.Count;

        /// <summary>
        /// Takes a copy of the entry's mesh and has <paramref name="edit"/> change it; the copy is dropped when that says it
        /// changed nothing. False for that and for a mesh that cannot be edited, which is named in the log.
        /// <paramref name="written"/>, when given, gets the mesh once <see cref="Write"/> has put it on the renderer.
        /// </summary>
        internal bool Edit(MeshEntry entry, Func<Mesh, bool> edit, Action<Mesh> written = null)
        {
            var copy = MeshHygieneUtility.CopyToEdit(entry, out var source);
            if (copy == null) return false;
            // Nothing in the scene holds the copy between two frames: without this Unity unloads it with the unused assets.
            copy.hideFlags = HideFlags.HideAndDontSave;
            bool changed = false;
            try { changed = edit(copy); }
            finally { if (!changed) Object.DestroyImmediate(copy); }
            if (changed) pending.Add(new Pending(entry, source, copy, written));
            return changed;
        }

        /// <summary>Changes the copy the last <see cref="Edit"/> kept once more, in a step of its own.</summary>
        internal void EditLast(Action<Mesh> edit) => edit(pending[pending.Count - 1].Copy);

        /// <summary>
        /// Puts the edited meshes in place as one Undo step of its own named <paramref name="undoLabel"/>, tells the previews,
        /// and returns how many it put. A mesh changed or replaced since its copy was taken stays as it is now, named in the log.
        /// </summary>
        internal int Write(string undoLabel)
        {
            var written = new List<Mesh>();
            // Judged before the first is written: two renderers may show one mesh.
            var ready = pending.Where(Stands).ToList();
            if (ready.Count > 0)
                MeshHygieneUtility.AsOneUndoStep(undoLabel, () =>
                {
                    var users = new MeshUsers();
                    foreach (var one in ready)
                    {
                        // Said before: an error halfway must not have the copy destroyed under a renderer.
                        one.Placed = true;
                        var mesh = MeshHygieneUtility.PutInPlace(one.Entry, one.Copy, undoLabel, users);
                        if (mesh == null) { one.Placed = false; continue; }
                        written.Add(mesh);
                        one.Written?.Invoke(mesh);
                    }
                });
            Dispose();
            VertexChannels.RaiseChanged(written);
            return written.Count;
        }

        static bool Stands(Pending one)
        {
            var now = one.Entry.originalMesh ?? one.Entry.fbxMesh;
            if (now != null && now == one.Source && EditorUtility.GetDirtyCount(one.Source) == one.Changes
                && PreviewMeshSwaps.StillShows(one.Entry, one.Shown)) return true;
            UvtLog.Warn($"[Cleanup] '{one.Copy.name}' was changed while the fix ran and stays as it is now. Run the fix again.");
            return false;
        }

        /// <summary>Drops the copies that took no mesh's place.</summary>
        public void Dispose()
        {
            foreach (var one in pending)
                if (!one.Placed && one.Copy != null) Object.DestroyImmediate(one.Copy);
            pending.Clear();
        }
    }

    /// <summary>
    /// Which loaded MeshFilters and SkinnedMeshRenderers show each mesh, read once: <see cref="LodGroupUtility.IsMeshReferenced"/>
    /// for many meshes, where a search through every loaded object per mesh is too much. Whoever gives a renderer another mesh
    /// meanwhile says so through <see cref="Moved"/>.
    /// </summary>
    internal sealed class MeshUsers
    {
        readonly Dictionary<Mesh, List<Component>> users = new Dictionary<Mesh, List<Component>>();

        /// <summary>Nobody shows any mesh: for a question that is asked again later, when the answer counts.</summary>
        internal static readonly MeshUsers None = new MeshUsers(false);

        internal MeshUsers() : this(true) { }

        MeshUsers(bool read)
        {
            if (!read) return;
            foreach (var (user, mesh) in LodGroupUtility.LoadedMeshUsers()) Add(mesh, user);
        }

        void Add(Mesh mesh, Component user)
        {
            if (mesh == null) return;
            if (!users.TryGetValue(mesh, out var list))
            {
                list = new List<Component>();
                users.Add(mesh, list);
            }
            list.Add(user);
        }

        /// <summary>Whether a renderer other than <paramref name="except"/> shows <paramref name="mesh"/>; one destroyed since shows nothing.</summary>
        internal bool Shows(Mesh mesh, Component except = null)
            => mesh != null && users.TryGetValue(mesh, out var list) && list.Exists(user => user != null && user != except);

        /// <summary><paramref name="user"/> shows <paramref name="to"/> now and not <paramref name="from"/>.</summary>
        internal void Moved(Component user, Mesh from, Mesh to)
        {
            if (from != null && users.TryGetValue(from, out var list)) list.Remove(user);
            Add(to, user);
        }
    }
}
