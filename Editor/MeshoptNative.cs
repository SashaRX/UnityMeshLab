// MeshoptNative.cs — P/Invoke declarations for meshoptimizer functions in xatlas-unity bridge
// Place in Assets/Editor/

using System.Runtime.InteropServices;

namespace SashaRX.UnityMeshLab
{
    public static class MeshoptNative
    {
        const string DLL = "xatlas-unity";

        /// <summary>
        /// Full meshoptimizer pipeline: vertex dedup → cache → overdraw → fetch.
        /// vertexData must be interleaved with position (float3) as the first 12 bytes.
        /// Returns: 0=OK, 1=null ptr, 2=stride&lt;12, 3=indexCount not multiple of 3.
        /// </summary>
        [DllImport(DLL)]
        public static extern int meshoptOptimize(
            byte[]   vertexData,
            uint     vertexCount,
            uint     vertexStride,
            uint     dedupStride,
            uint[]   indices,
            uint     indexCount,
            float    overdrawThreshold,
            byte[]   outVertexData,
            uint[]   outIndices,
            out uint outVertexCount);

        /// <summary>
        /// Mesh simplification with attribute preservation via meshopt_simplifyWithAttributes.
        /// Reduces triangle count while respecting weighted vertex attributes (normals, UVs).
        /// Returns: 0=OK, 1=null ptr, 2=stride&lt;12, 3=indexCount%3!=0, 4=attributeCount&gt;16.
        /// </summary>
        [System.Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        [DllImport(DLL)]
        public static extern int meshoptSimplify(
            byte[]    vertexData,
            uint      vertexCount,
            uint      vertexStride,
            uint[]    indices,
            uint      indexCount,
            float[]   attributes,
            uint      attributeStride,
            float[]   attributeWeights,
            uint      attributeCount,
            float     targetRatio,
            float     targetError,
            uint      options,
            uint[]    outIndices,
            out uint  outIndexCount,
            out float outResultError);

        /// <summary>
        /// The version of <see cref="meshoptSimplifyConstrained"/>: 1 takes Lock / Protect with
        /// LockBorder, Sparse, ErrorAbsolute, Prune and Permissive; 2 also Regularize and
        /// RegularizeLight; 3 also PreserveFolds, ErrorClamped and
        /// <see cref="meshoptSimplifyConstrainedUpdate"/>. A caller that passes an option asks for its version first: an
        /// older plugin answers less (or has no such entry point) and is not called.
        /// </summary>
        [DllImport(DLL)]
        internal static extern int meshoptConstraintVersion();

        // Additive ABI: byte count must equal vertexCount, including unused wedges.
        [DllImport(DLL)]
        internal static extern int meshoptSimplifyConstrained(
            byte[] vertexData, uint vertexCount, uint vertexStride,
            uint[] indices, uint indexCount,
            float[] attributes, uint attributeStride,
            float[] attributeWeights, uint attributeCount,
            byte[] vertexLocks, uint lockCount,
            float targetRatio, float targetError, uint options,
            uint[] outIndices, out uint outIndexCount, out float outResultError);

        [DllImport(DLL, EntryPoint = "meshoptFilterFaces")]
        static extern int meshoptFilterFacesNative(float[] positions, uint vertexCount,
            uint[] indices, uint indexCount, uint[] output);

        /// <summary>
        /// meshopt_filterIndexBuffer on float3 positions: the faces without a degenerate or a
        /// repeated triangle (one and its reverse both stay). The number of indices kept in
        /// <paramref name="output"/>, or -1 when the arrays do not hold a triangle list.
        /// </summary>
        internal static int meshoptFilterFaces(float[] positions, uint[] indices, uint[] output)
        {
            if (positions == null || indices == null || output == null ||
                positions.Length % 3 != 0 || indices.Length % 3 != 0 || output.Length < indices.Length)
                return -1;
            return meshoptFilterFacesNative(positions, (uint)(positions.Length / 3), indices, (uint)indices.Length, output);
        }

        /// <summary>
        /// meshopt_simplifyWithUpdate with the constrained call's checks (version 3): positions
        /// (float3 packed), attributes and indices are updated in place, the kept vertices moved
        /// to where they fit the source best.
        /// </summary>
        [DllImport(DLL)]
        internal static extern int meshoptSimplifyConstrainedUpdate(
            float[] positions, uint vertexCount,
            uint[] indices, uint indexCount,
            float[] attributes, float[] attributeWeights, uint attributeCount,
            byte[] vertexLocks,
            float targetRatio, float targetError, uint options,
            out uint outIndexCount, out float outResultError);

        internal const byte VertexLock = 1;
        internal const byte VertexProtect = 2;

        // meshopt simplify option flags (match meshoptimizer.h enum)
        [System.Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public const uint SimplifyLockBorder    = 1;
        [System.Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public const uint SimplifySparse        = 2;
        public const uint SimplifyErrorAbsolute = 4;
        public const uint SimplifyPrune         = 8;
        public const uint SimplifyRegularize    = 1 << 4;
        // meshoptimizer v1.3, pinned in Native~/CMakeLists.txt; existing options ABI.
        public const uint SimplifyPermissive    = 1 << 5;
        public const uint SimplifyRegularizeLight = 1 << 6;
        /// <summary>Keep fold lines between opposite-facing triangles (version 3).</summary>
        public const uint SimplifyPreserveFolds = 1 << 7;
        /// <summary>Clamp the attribute error to the position error's scale (version 3).</summary>
        public const uint SimplifyErrorClamped = 1 << 8;
    }
}
