// RemeshSourceTrees.cs: what a bake builds of its source and what no target changes: the tree of its triangles, their
// normals turned outward, which of them count from behind, the rays in the meshlab-rays plugin and the tree on the GPU. A bake of one
// source into several meshes makes one of these and gives it to each (RemeshBaker.BakeOver); a bake into one mesh makes
// its own. Who makes it disposes it, once no bake over it runs.

using System;
using System.Threading;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal sealed class RemeshSourceTrees : IDisposable
    {
        readonly RemeshSettings settings;
        readonly object raysLock = new object();
        // The CPU resolver's rays in the meshlab-rays plugin, made on the first CPU band; null where the plugin is missing or
        // off: the resolver walks Bvh. Answers agree with Bvh's up to ties.
        TriangleRays rays;
        TriangleRays.Facing facing;
        bool raysTried;
        GpuBvh gpu;
        bool gpuTried;

        /// <summary>Of <paramref name="source"/> as it stands: it is not changed while bakes run over this.</summary>
        /// <param name="settings">Which faces count from behind; the same for every bake over this.</param>
        internal RemeshSourceTrees(RemeshSource source, RemeshSettings settings)
        {
            Source = source;
            this.settings = settings;
        }

        internal RemeshSource Source { get; }
        internal TriangleBvh Bvh { get; private set; }
        /// <summary>The faces' normals, turned outward by the winding probe; null before <see cref="Build"/>.</summary>
        internal Vector3[] FaceNormals { get; private set; }
        /// <summary>The faces whose back counts as surface too; null for none.</summary>
        internal bool[] TwoSided { get; private set; }
        /// <summary>The probe found which way the faces look: the projection takes only those that face it.</summary>
        internal bool FacingFilter { get; private set; }

        /// <summary>Builds the tree and orients the faces; nothing on a later call. No Unity object: safe on a worker.</summary>
        internal void Build(CancellationToken token)
        {
            if (FaceNormals != null) return;
            Bvh = new TriangleBvh(Source.positions, Source.indices);
            token.ThrowIfCancellationRequested();
            TwoSided = Source.TwoSidedFaces(settings.sourceBackfaces);
            var normals = MeshGeometry.FaceNormals(Source.positions, Source.indices);
            int winding = Source.wholeWinding ?? RemeshBaker.ProbeWinding(Bvh, Source.positions, normals, TwoSided);
            FacingFilter = winding != 0;
            if (winding < 0)
                for (int f = 0; f < normals.Length; ++f) normals[f] = -normals[f];
            FaceNormals = normals;
        }

        /// <summary>The plugin's rays with the facing filter, or null where they are not to be had.</summary>
        internal TriangleRays NativeRays(out TriangleRays.Facing facingOut)
        {
            lock (raysLock) {
                if (!raysTried) {
                    raysTried = true;
                    if (TriangleRays.UseNative && TriangleRays.NativeAvailable) {
                        var built = TriangleRays.Build(Source.positions, Source.indices);
                        if (built.Native) {
                            rays = built;
                            facing = FacingFilter ? new TriangleRays.Facing(FaceNormals, TwoSided) : null;
                        }
                    }
                }
                facingOut = facing;
                return rays;
            }
        }

        /// <summary>The tree on the GPU, made by <paramref name="create"/> for the first bake that asks. Main thread.</summary>
        internal GpuBvh Gpu(Func<GpuBvh> create)
        {
            if (gpuTried) return gpu;
            gpuTried = true;
            return gpu = create();
        }

        /// <summary>Main thread when a bake ran on the GPU.</summary>
        public void Dispose()
        {
            gpu?.Dispose();
            gpu = null;
            lock (raysLock) {
                rays?.Dispose(); rays = null;
                facing?.Dispose(); facing = null;
            }
        }
    }
}
