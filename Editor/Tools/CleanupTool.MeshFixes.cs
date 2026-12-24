// CleanupTool.MeshFixes.cs — How a fix changes the model's meshes: each on a copy, a mesh a step
// of the tab's job, and all of them put in place in the job's last step as one Undo step. A
// Cancel, an error or an Undo before that step leaves the model as it was.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public partial class CleanupTool
    {
        // What a fix did to the copy of one mesh.
        sealed class MeshChange
        {
            // How many of its faces, vertices or channels it changed, for the fix's summary.
            internal readonly int Count;
            // The log's line about this mesh, said once the mesh is in place; null: the summary is enough.
            internal readonly string Line;
            // What changes on the renderer together with the mesh, in the same Undo step; null for nothing.
            internal readonly Action OnRenderer;

            internal MeshChange(int count, string line, Action onRenderer = null)
            {
                Count = count;
                Line = line;
                OnRenderer = onRenderer;
            }
        }

        // A button that edits every mesh of the model, run as the tab's job.
        void StartMeshEdit(string title, Func<IEnumerator<float>> edit)
            => RunMeshJob(new UiJob(title).InSlices("Editing meshes", edit), title);

        /// <summary>
        /// A fix of the meshes <paramref name="found"/>: <paramref name="edit"/> changes a copy of each, a mesh a step, and
        /// says what it did or null for nothing. The last step puts the changed ones in place in one Undo step named
        /// <paramref name="label"/>, with the rows of <paramref name="touches"/> out of date from there on, and gives
        /// <paramref name="done"/> the number of meshes and the sum of what was changed in them. <paramref name="before"/>
        /// are steps of their own ahead of a mesh's edit, given the share done; <paramref name="after"/> changes an edited
        /// copy further in the step after it and says what both did.
        /// </summary>
        IEnumerator<float> EditMeshes<T>(string label, IEnumerable<T> found, Func<T, MeshEntry> entryOf, Func<T, Mesh, MeshChange> edit,
            IEnumerable<MeshCheck> touches, Action<int, int> done,
            Func<T, float, IEnumerator<float>> before = null, Func<T, Mesh, MeshChange, MeshChange> after = null)
        {
            var list = found.ToList();
            using var batch = new MeshEditBatch();
            int step = 0, sum = 0, meshes = 0;
            foreach (var item in list)
            {
                float share = step++ / (list.Count + 1f);
                yield return share;
                if (before != null)
                    using (var ahead = before(item, share))
                        while (ahead.MoveNext()) yield return ahead.Current;
                var entry = entryOf(item);
                UiJob.Doing(EntryName(entry));
                MeshChange change = null;
                bool edited = false;
                OwnNotices(() => edited = batch.Edit(entry, mesh =>
                {
                    change = edit(item, mesh);
                    return change != null;
                }, _ =>
                {
                    sum += change.Count;
                    change.OnRenderer?.Invoke();
                    if (change.Line != null) UvtLog.Info(change.Line);
                }));
                if (!edited || after == null) continue;
                yield return share;
                UiJob.Doing(EntryName(entry));
                OwnNotices(() => batch.EditLast(mesh => change = after(item, mesh, change)));
            }
            yield return step / (list.Count + 1f);
            if (batch.Count > 0)
            {
                UiJob.Doing("the changed meshes put in place");
                // An edit goes to the entries the window shows: those of a model read again since are other ones.
                if (!StillShown(list.Select(entryOf)))
                {
                    UvtLog.Warn($"[Cleanup] {label}: the model was read again while it ran, so nothing was changed. Run it again.");
                    yield break;
                }
                MarkStale(touches);
                OwnNotices(() => meshes = batch.Write(label));
            }
            done(meshes, sum);
        }

        bool StillShown(IEnumerable<MeshEntry> entries)
        {
            if (ctx?.MeshEntries == null) return false;
            var shown = new HashSet<MeshEntry>(ctx.MeshEntries);
            return entries.All(shown.Contains);
        }

        // The notices of the tab's own edit move the context's version on. With the tab left meanwhile, coming back to it
        // would take them for a change of the model from elsewhere, and stop the job or drop what the checks found.
        void OwnNotices(Action edit)
        {
            bool known = leftAtVersion.HasValue && leftAtVersion == ctx?.PreviewCacheVersion;
            try { edit(); }
            finally { if (known) leftAtVersion = ctx?.PreviewCacheVersion; }
        }
    }
}
