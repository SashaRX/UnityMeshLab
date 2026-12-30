using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// The changed copies of the shown meshes that a preview puts on their renderers (the islands' colours, the lightmap's
    /// UVs): made one after another in the editor's updates and put on all together, so that a level neither holds the
    /// editor nor stands half in the preview. A small model has them within the call that asks.
    /// </summary>
    internal sealed class PreviewCopies
    {
        /// <summary>Models of no more renderers, and of no more vertices than <see cref="ShellPreviewColors.VerticesAtOnce"/>, are done at once.</summary>
        internal const int RenderersAtOnce = 64;

        readonly Func<MeshEntry, Mesh, Mesh> make;
        readonly Action<List<(MeshEntry entry, Mesh copy)>> putOn;
        readonly Func<bool> wanted;
        readonly Action failed;
        readonly Queue<(MeshEntry entry, Mesh mesh)> waiting = new Queue<(MeshEntry, Mesh)>();
        readonly List<(MeshEntry entry, Mesh copy)> made = new List<(MeshEntry, Mesh)>();
        readonly UiPreviewScheduler.Work work;
        long vertices;

        /// <param name="make">A mesh's copy; null leaves its renderer as it is.</param>
        /// <param name="putOn">Takes every copy over once the last is made; the list is empty when there was none to make.</param>
        /// <param name="wanted">Whether the preview is still on, asked before each turn.</param>
        /// <param name="failed">Called when either threw, before what was made is dropped and the exception goes on.</param>
        internal PreviewCopies(Func<MeshEntry, Mesh, Mesh> make, Action<List<(MeshEntry entry, Mesh copy)>> putOn, Func<bool> wanted, Action failed = null)
        {
            this.make = make; this.putOn = putOn; this.wanted = wanted; this.failed = failed;
            work = new UiPreviewScheduler.Work(Turn);
        }

        internal void Add(MeshEntry entry, Mesh mesh)
        {
            waiting.Enqueue((entry, mesh));
            vertices += mesh.vertexCount;
        }

        /// <summary>Makes the copies of what was added.</summary>
        internal void Start()
        {
            if (waiting.Count <= RenderersAtOnce && vertices <= ShellPreviewColors.VerticesAtOnce) Make(long.MaxValue);
            else work.Schedule();
        }

        /// <summary>Forgets what waits and destroys the copies no renderer has yet.</summary>
        internal void Drop()
        {
            work.Cancel();
            waiting.Clear(); vertices = 0;
            foreach (var (_, copy) in made) if (copy) Object.DestroyImmediate(copy);
            made.Clear();
        }

        UiPreviewScheduler.Result Turn(long until)
        {
            if (!wanted()) Drop();
            else Make(until);
            return waiting.Count > 0 ? UiPreviewScheduler.Result.Continue : UiPreviewScheduler.Result.Done;
        }

        void Make(long until)
        {
            try
            {
                while (waiting.Count > 0)
                {
                    if (Stopwatch.GetTimestamp() >= until) return;
                    var (entry, mesh) = waiting.Dequeue();
                    if (!entry.renderer || !mesh) continue;
                    var copy = make(entry, mesh);
                    if (copy) made.Add((entry, copy));
                }
                putOn(made);
            }
            catch
            {
                failed?.Invoke();
                Drop();
                throw;
            }
            made.Clear(); vertices = 0;
        }
    }
}
