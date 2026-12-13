using System;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace SashaRX.UnityMeshLab {
    /// <summary>
    /// P/Invoke binding for the foil UV unwrapper bridge (meshlab_foil, built from Native~/foil).
    /// Signatures match Native~/foil/src/lib.rs exactly; change both together and bump the ABI version.
    /// </summary>
    internal static class FoilNative {
        const string Library = "meshlab_foil";
        internal const int AbiVersion = 1;
        const uint FlagFast = 1;

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int meshLabFoilVersion();
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int meshLabFoilUnwrap(float[] positions, uint vertexCount, int[] indices, uint indexCount,
            uint marginPx, uint resolution, float stretchLimit, uint flags,
            out IntPtr handle, out uint uvCount, out uint chartCount);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int meshLabFoilCopy(IntPtr handle, [Out] float[] uvs, uint uvCount, [Out] int[] cornerUvs, uint indexCount);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern uint meshLabFoilMessage(IntPtr handle, [Out] byte[] buffer, uint capacity);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern void meshLabFoilDestroy(IntPtr handle);

        /// <summary>foil's atlas: UVs inside 0..1 and one UV index per input corner, in input face order.</summary>
        internal sealed class Result {
            public Vector2[] uv;
            public int[] cornerUv;
            public int chartCount;
        }

        /// <summary>Throws with a plain reason when the plugin is missing or built for another ABI.</summary>
        internal static void CheckAvailable() {
            try {
                int native = meshLabFoilVersion();
                if (native != AbiVersion) {
                    throw new InvalidOperationException("Unsupported foil native ABI: expected " + AbiVersion + ", the loaded plugin reports " + native +
                        ". Update this package to the commit whose Build Native Libraries run finished, then restart Unity.");
                }
            } catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException || e is BadImageFormatException) {
                throw new InvalidOperationException("The foil unwrapper needs the meshlab_foil native plugin. Install the binaries from Build Native Libraries for this commit, then restart Unity, or switch Unwrapper back to xatlas.", e);
            }
        }

        /// <summary>
        /// Unwraps and packs one indexed triangle mesh. marginPx is the gap between islands in texels of
        /// resolution; stretchLimit at or below 1 keeps foil's default. Blocks until foil returns: it has no cancel.
        /// </summary>
        internal static Result Unwrap(Vector3[] positions, int[] indices, int marginPx, int resolution, float stretchLimit, bool fast) {
            if (positions == null || indices == null || positions.Length == 0 || indices.Length == 0 || indices.Length % 3 != 0) {
                throw new InvalidOperationException("foil unwrap failed: the mesh has no triangles.");
            }
            CheckAvailable();
            IntPtr handle = IntPtr.Zero;
            try {
                int code = meshLabFoilUnwrap(MeshSimplifier.PackPositions(positions), (uint)positions.Length, indices, (uint)indices.Length,
                    (uint)Math.Max(0, marginPx), (uint)Math.Max(0, resolution), stretchLimit, fast ? FlagFast : 0u,
                    out handle, out uint uvCount, out uint chartCount);
                if (code != 0) {
                    throw new InvalidOperationException("foil unwrap failed: " + Error(code, handle));
                }
                if (uvCount == 0 || uvCount > int.MaxValue / 2) {
                    throw new InvalidOperationException("foil unwrap failed: unusable UV count " + uvCount + ".");
                }
                var flat = new float[checked((int)uvCount * 2)];
                var result = new Result { uv = new Vector2[uvCount], cornerUv = new int[indices.Length], chartCount = (int)Math.Min(chartCount, int.MaxValue) };
                code = meshLabFoilCopy(handle, flat, uvCount, result.cornerUv, (uint)indices.Length);
                if (code != 0) {
                    throw new InvalidOperationException("foil unwrap output copy failed: " + Error(code, handle));
                }
                for (int i = 0; i < result.uv.Length; ++i) {
                    result.uv[i] = new Vector2(flat[i * 2], flat[i * 2 + 1]);
                }
                return result;
            } finally {
                if (handle != IntPtr.Zero) {
                    meshLabFoilDestroy(handle);
                }
            }
        }

        static string Error(int code, IntPtr handle) {
            string kind;
            switch (code) {
                case 1: kind = "invalid mesh buffers"; break;
                case 2: kind = "foil rejected the mesh"; break;
                case 3: kind = "foil stopped on an internal error"; break;
                case 4: kind = "foil returned no usable atlas"; break;
                default: kind = "native error " + code; break;
            }
            if (handle == IntPtr.Zero) {
                return kind;
            }
            uint length = meshLabFoilMessage(handle, null, 0);
            if (length == 0 || length > 4096) {
                return kind;
            }
            var bytes = new byte[length];
            uint written = Math.Min(meshLabFoilMessage(handle, bytes, length), length);
            return kind + " (" + Encoding.UTF8.GetString(bytes, 0, (int)written) + ")";
        }
    }
}
