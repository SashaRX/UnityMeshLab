// VertexColorPreview.cs: a result of the Baking tab seen on the model. Copies of the meshes with the result in their
// vertex colours stand in the MeshFilters under an unlit material, a few put there a tick, and the model's own meshes
// and materials come back in one call. One for the baked occlusion, one for the colour layers.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    internal sealed class VertexColorPreview
    {
        /// <summary>An object to show with colours.</summary>
        internal readonly struct Target
        {
            internal readonly MeshFilter filter;
            internal readonly MeshRenderer renderer;
            internal readonly Mesh source;
            internal readonly Object colorsOf;
            internal readonly Action<Mesh> paint;

            /// <param name="filter">The object's mesh, which the copy stands in for.</param>
            /// <param name="renderer">Its materials, which the preview's stands in for.</param>
            /// <param name="source">The mesh the copy is made of.</param>
            /// <param name="colorsOf">What the colours belong to: the targets of one, with one source, wear one copy.</param>
            /// <param name="paint">Writes the colours into the copy.</param>
            internal Target(MeshFilter filter, MeshRenderer renderer, Mesh source, Object colorsOf, Action<Mesh> paint)
            {
                this.filter = filter;
                this.renderer = renderer;
                this.source = source;
                this.colorsOf = colorsOf;
                this.paint = paint;
            }

            internal bool Stands => filter != null && renderer != null && source != null;
        }

        // A mesh made for the preview, and the Show whose colours it holds.
        sealed class Copy
        {
            internal Mesh source, mesh;
            internal int painted;
        }

        // An object under the preview: the copy put into it and what it had before.
        sealed class Swap
        {
            internal MeshFilter filter;
            internal MeshRenderer renderer;
            internal Mesh own, worn;
            internal Material[] materials;
            internal Copy copy;
        }

        readonly string part;
        readonly Func<Material> material;
        readonly Action showAgain, changed;
        readonly UiPreviewScheduler.Work work;
        readonly Dictionary<MeshFilter, Swap> swaps = new Dictionary<MeshFilter, Swap>();
        readonly Dictionary<Object, Copy> copies = new Dictionary<Object, Copy>();
        List<Target> targets = new List<Target>();
        // The target to paint next and how many are left to; which Show they are of; the material they are under.
        int next, left, shows;
        Material shownWith;

        /// <param name="part">What is shown, as a step that takes long is named in the log.</param>
        /// <param name="material">The unlit material to show vertex colours with.</param>
        /// <param name="showAgain">Asked for the preview again once the save or Play it was taken off for is over.</param>
        /// <param name="changed">The preview went on the model or off it.</param>
        internal VertexColorPreview(string part, Func<Material> material, Action showAgain, Action changed)
        {
            this.part = part;
            this.material = material;
            this.showAgain = showAgain;
            this.changed = changed;
            work = new UiPreviewScheduler.Work(Step);
        }

        /// <summary>It stands on the model, or is being put there.</summary>
        internal bool On => left > 0 || swaps.Count > 0;

        /// <summary>
        /// Shows <paramref name="wanted"/>, the first of an object's targets, and nothing else: what stands already takes the
        /// new colours in place. The first are on the model at once, the rest in the ticks after.
        /// </summary>
        internal void Show(List<Target> wanted)
        {
            var filters = new HashSet<MeshFilter>();
            targets = wanted.Where(target => target.Stands && filters.Add(target.filter)).ToList();
            foreach (var swap in swaps.Values.Where(swap => !filters.Contains(swap.filter)).ToList()) TakeOff(swap);
            if (targets.Count == 0) { Restore(); return; }
            // From where the last one was cut short: colours that change with every move of a slider reach the last mesh too.
            if (next >= targets.Count) next = 0;
            left = targets.Count;
            shows++;
            shownWith = material();
            // Known before the first swap: whatever reads or saves the scene from now on finds a preview to take off.
            PreviewMeshSwaps.Register(this, RestoreFor, CollectMaterialLayers);
            if (Step(Stopwatch.GetTimestamp() + (long)(UiPreviewScheduler.SliceSeconds * Stopwatch.Frequency)) == UiPreviewScheduler.Result.Continue)
                work.Schedule();
        }

        UiPreviewScheduler.Result Step(long until)
        {
            try
            {
                using (UiHoldMeter.Measure(part))
                    do
                    {
                        if (left == 0) return UiPreviewScheduler.Result.Done;
                        Put(targets[next]);
                        next = (next + 1) % targets.Count;
                        left--;
                    } while (left > 0 && Stopwatch.GetTimestamp() < until);
            }
            catch
            {
                // Half a preview is none: the model's own come back, and the caller or the scheduler says what failed.
                Restore();
                throw;
            }
            if (left > 0) return UiPreviewScheduler.Result.Continue;
            work.Cancel();
            targets = new List<Target>();
            if (swaps.Count == 0) Restore(); else changed();
            return UiPreviewScheduler.Result.Done;
        }

        void Put(Target target)
        {
            // Deleted since it was asked for.
            if (!target.Stands) return;
            var copy = CopyFor(target);
            if (copy.painted != shows) { target.paint(copy.mesh); copy.painted = shows; }
            if (swaps.TryGetValue(target.filter, out var swap))
            {
                if (swap.copy == copy && swap.worn != null) return;
                // A copy destroyed by something else leaves the filter empty; any other mesh there is the user's.
                if (target.filter.sharedMesh != swap.worn) return;
            }
            else
            {
                swap = new Swap { filter = target.filter, renderer = target.renderer, own = target.filter.sharedMesh, materials = target.renderer.sharedMaterials };
                swaps.Add(target.filter, swap);
                target.renderer.sharedMaterials = Enumerable.Repeat(shownWith, swap.materials.Length).ToArray();
            }
            swap.copy = copy;
            swap.worn = copy.mesh;
            target.filter.sharedMesh = copy.mesh;
        }

        Copy CopyFor(Target target)
        {
            if (copies.TryGetValue(target.colorsOf, out var copy) && copy.source == target.source && copy.mesh != null) return copy;
            if (copy != null) DestroyLater(copy.mesh);
            var readable = MeshAccess.Readable(target.source, out bool isCopy);
            var mesh = isCopy ? readable : Object.Instantiate(target.source);
            mesh.hideFlags = HideFlags.HideAndDontSave;
            return copies[target.colorsOf] = new Copy { source = target.source, mesh = mesh };
        }

        /// <summary>
        /// The model's own meshes and materials go back at once (a save or another preview needs them now); the copies are
        /// destroyed in the ticks after, a few a tick: a level's thousands took 100–200 ms in one call.
        /// </summary>
        internal void Restore()
        {
            work.Cancel();
            targets = new List<Target>();
            next = left = 0;
            PreviewMeshSwaps.Unregister(this);
            if (swaps.Count == 0 && copies.Count == 0) return;
            foreach (var swap in swaps.Values.ToList()) TakeOff(swap);
            foreach (var copy in copies.Values) DestroyLater(copy.mesh);
            copies.Clear();
            changed();
        }

        // Only what is still the preview's goes back: a mesh or a material slot the user assigned meanwhile stays.
        void TakeOff(Swap swap)
        {
            swaps.Remove(swap.filter);
            if (swap.filter != null && swap.filter.sharedMesh == swap.worn) swap.filter.sharedMesh = swap.own;
            if (swap.renderer != null)
                swap.renderer.sharedMaterials = PreviewSafetyGuard.MaterialsForWrite(swap.renderer, swap.materials, shownWith);
        }

        // Its caches are told now, the mesh is destroyed later.
        static void DestroyLater(Mesh copy)
        {
            if (copy == null) return;
            VertexChannels.RaiseChanged(copy);
            UiDestroyLater.Destroy(copy);
        }

        /// <summary>The model's own mesh of <paramref name="filter"/>, where <paramref name="mesh"/> in it is the preview's.</summary>
        internal bool TryGetOwn(MeshFilter filter, Mesh mesh, out Mesh own)
        {
            own = null;
            if (!swaps.TryGetValue(filter, out var swap) || swap.worn != mesh) return false;
            own = swap.own;
            return true;
        }

        // While its copies stand in the MeshFilters the preview is listed in PreviewMeshSwaps: a scene or prefab save, a
        // scene closing, play mode and the hub's rebuild after Undo put the model's own back first, so nothing of it is
        // saved or read as the model's. again: a save or play mode shows it once more afterwards; another preview taking
        // the model does not. A save's own delayed steps (FbxSceneSaveGuard's Resume puts the scene edits' working meshes
        // back) run in the same delayed batch: the preview waits one batch more so that it finds those meshes.
        void RestoreFor(bool again)
        {
            Restore();
            if (again) UiLater.Run(ShowAfterSave);
        }

        void ShowAfterSave() => UiLater.Run(() => showAgain());

        // The authored slots under the preview material, so a material inspection reads them, not the preview.
        void CollectMaterialLayers(Renderer renderer, List<PreviewSafetyGuard.MaterialLayer> layers)
        {
            foreach (var swap in swaps.Values)
                if (swap.filter != null && swap.renderer == renderer)
                    layers.Add(new PreviewSafetyGuard.MaterialLayer(shownWith, swap.materials));
        }
    }
}
