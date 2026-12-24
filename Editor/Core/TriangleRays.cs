// TriangleRays.cs — ray and nearest-point queries over one static triangle mesh, through the meshlab-rays plugin
// (Native~/src/meshlab_rays.cpp) when it is in the package and loads, else through TriangleBvh in C#. Both answer
// the same questions on the same triangles, hit from either side: whether anything stands on a segment (Occluded), the
// closest hit (Raycast), the nearest point (FindNearest). Built once on any thread, then queried from any number of
// threads at once. Alpha-tested holes (TriangleAlphaClip) open the occlusion test as they open TriangleBvh.Occluded; the
// closest hit ignores them, as TriangleBvh.Raycast does. Answers agree with TriangleBvh's up to ties (a ray through a shared edge may name the other
// triangle) and the last bits of a distance; a caller that needs TriangleBvh's own answer bit for bit keeps a TriangleBvh.
// Why and how fast: Documentation~/Dev/Native/NATIVE_RAYS.md.

using System;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class TriangleRays : IDisposable
    {
        readonly TriangleBvh bvh;
        readonly NativeRays.SceneHandle owner;
        // The owner's pointer, read once: the queries pass it as it is, as a handle counted on every call would make threads
        // fight over its count (a third of the speed lost on four threads). Freed only by Dispose or with this object.
        readonly IntPtr scene;
        readonly Vector3[] vertices;
        readonly int[] triangles;
        // Each triangle its own group, for the managed tree's RaycastInGroups / FindNearestInGroups: made on first use.
        int[] identity;

        TriangleRays(TriangleBvh bvh, NativeRays.SceneHandle owner, Vector3[] vertices, int[] triangles)
        {
            this.bvh = bvh;
            this.owner = owner;
            scene = owner != null ? owner.Pointer : IntPtr.Zero;
            this.vertices = vertices;
            this.triangles = triangles;
        }

        /// <summary>Whether the queries run in the native plugin (false: TriangleBvh in C#).</summary>
        internal bool Native => owner != null;

        internal int TriangleCount => triangles.Length / 3;

        /// <summary>The managed tree when the queries run in C# (null on the plugin): for a caller with a kernel of its own over it.</summary>
        internal TriangleBvh Managed => bvh;

        /// <summary>
        /// The triangles' tree: native when the plugin loads and nativeAllowed (and TriangleRays.UseNative) say so, else a
        /// TriangleBvh. Any thread; the arrays are read, not kept by the native scene (the managed one keeps them). Throws
        /// OperationCanceledException once cancel is requested (the native build itself, a fraction of the managed one, runs
        /// to its end).
        /// </summary>
        internal static TriangleRays Build(Vector3[] vertices, int[] triangles, CancellationToken cancel = default, bool nativeAllowed = true)
            => Build(vertices, triangles, null, cancel, nativeAllowed);

        /// <summary>Build, with holes for the occlusion test (null: every triangle solid); the managed tree takes them as Clip.</summary>
        internal static TriangleRays Build(Vector3[] vertices, int[] triangles, TriangleAlphaClip clip, CancellationToken cancel = default,
            bool nativeAllowed = true)
        {
            if (vertices == null) throw new ArgumentNullException(nameof(vertices));
            if (triangles == null) throw new ArgumentNullException(nameof(triangles));
            cancel.ThrowIfCancellationRequested();
            if (nativeAllowed && UseNative && triangles.Length >= 3 && Valid(vertices, triangles))
            {
                var handle = NativeRays.Create(vertices, triangles, clip);
                if (handle != null)
                {
                    // A cancel that came during the build frees the scene here, not at some later finalization.
                    try
                    {
                        AfterNativeCreate?.Invoke();
                        cancel.ThrowIfCancellationRequested();
                    }
                    catch
                    {
                        handle.Dispose();
                        throw;
                    }
                    return new TriangleRays(null, handle, vertices, triangles);
                }
            }
            return new TriangleRays(new TriangleBvh(vertices, triangles, cancel) { Clip = clip }, null, vertices, triangles);
        }

        /// <summary>A TriangleBvh built elsewhere, answered through this type (always managed).</summary>
        internal static TriangleRays Of(TriangleBvh bvh)
            => new TriangleRays(bvh ?? throw new ArgumentNullException(nameof(bvh)), null, bvh.Vertices, bvh.Triangles);

        /// <summary>Tests: called right after the native scene is made, before Build hands it on.</summary>
        internal static Action AfterNativeCreate { get; set; }

        /// <summary>Off: every new tree is a TriangleBvh (tests, benchmarks, a comparison by hand).</summary>
        internal static bool UseNative { get; set; } = true;

        /// <summary>Whether the plugin is in the package and answers the version this side speaks.</summary>
        internal static bool NativeAvailable => NativeRays.Available;

        // The native scene takes only whole triangles on existing vertices; anything else goes to the managed tree, which
        // answers it as before.
        static bool Valid(Vector3[] vertices, int[] triangles)
        {
            if (triangles.Length % 3 != 0) return false;
            int n = vertices.Length;
            foreach (int index in triangles)
                if ((uint)index >= (uint)n) return false;
            return true;
        }

        /// <summary>Whether anything stands on the ray before maxDist (direction of unit length).</summary>
        internal bool Occluded(Vector3 origin, Vector3 direction, float maxDist)
        {
            if (owner == null) return bvh.Occluded(origin, direction, maxDist);
            bool blocked = NativeRays.Occluded(scene, origin, direction, maxDist);
            // The scene is freed with its owner: this object stays reachable until the call is over.
            GC.KeepAlive(owner);
            return blocked;
        }

        /// <summary>The closest hit before maxDist; triangleIndex -1 for none. barycentric: (1-v-w, v, w) of the corners.</summary>
        internal TriangleBvh.RayHit Raycast(Vector3 origin, Vector3 direction, float maxDist)
        {
            if (owner == null) return bvh.Raycast(origin, direction, maxDist);
            var hit = NativeRays.Intersect(scene, origin, direction, maxDist);
            GC.KeepAlive(owner);
            if (hit.triangle < 0) return new TriangleBvh.RayHit { triangleIndex = -1, t = maxDist };
            return new TriangleBvh.RayHit { triangleIndex = hit.triangle, t = hit.distance, barycentric = new Vector3(1f - hit.u - hit.v, hit.u, hit.v) };
        }

        /// <summary>The nearest point of any triangle within maxDist (no limit: float.MaxValue); triangleIndex -1 for none.</summary>
        internal TriangleBvh.HitResult FindNearest(Vector3 point, float maxDist)
        {
            if (owner == null) return maxDist >= float.MaxValue ? bvh.FindNearest(point) : bvh.FindNearest(point, maxDist);
            // Nothing lies within no reach (the plugin reads 0 as no limit).
            if (!(maxDist > 0f)) return new TriangleBvh.HitResult { triangleIndex = -1, distSq = maxDist * maxDist };
            var near = NativeRays.Nearest(scene, point, maxDist >= float.MaxValue ? 0f : maxDist);
            GC.KeepAlive(owner);
            // None found: the bound searched, as TriangleBvh answers it.
            if (near.triangle < 0) return new TriangleBvh.HitResult { triangleIndex = -1, distSq = maxDist >= float.MaxValue ? float.MaxValue : maxDist * maxDist };
            int f = near.triangle * 3;
            // The point and its weights as TriangleBvh works them out, on the triangle the plugin found.
            var closest = TriangleBvh.ClosestPointOnTriangle(point, vertices[triangles[f]], vertices[triangles[f + 1]], vertices[triangles[f + 2]], out var bary);
            return new TriangleBvh.HitResult { triangleIndex = near.triangle, point = closest, barycentric = bary, distSq = (closest - point).sqrMagnitude };
        }

        /// <summary>
        /// The closest hit at minDist or farther (a ray leaving the surface it starts on), among the triangles allowed takes:
        /// allowed[t] != 0 (null: every triangle; shorter than the triangles: none past its end). Build allowed once for many
        /// queries, never per ray.
        /// </summary>
        internal TriangleBvh.RayHit Raycast(Vector3 origin, Vector3 direction, float maxDist, float minDist, byte[] allowed)
        {
            if (owner == null) return bvh.RaycastInGroups(origin, direction, maxDist, minDist, Identity(), Taking(allowed));
            if (allowed != null && allowed.Length < TriangleCount) allowed = Padded(allowed);
            var hit = NativeRays.Intersect(scene, origin, direction, maxDist, minDist, allowed);
            GC.KeepAlive(owner);
            if (hit.triangle < 0) return new TriangleBvh.RayHit { triangleIndex = -1, t = maxDist };
            return new TriangleBvh.RayHit { triangleIndex = hit.triangle, t = hit.distance, barycentric = new Vector3(1f - hit.u - hit.v, hit.u, hit.v) };
        }

        /// <summary>The nearest point within maxDist among the triangles allowed takes (as Raycast's); triangleIndex -1 for none.</summary>
        internal TriangleBvh.HitResult FindNearest(Vector3 point, float maxDist, byte[] allowed)
        {
            if (owner == null) return bvh.FindNearestInGroups(point, maxDist, Identity(), Taking(allowed));
            if (!(maxDist > 0f)) return new TriangleBvh.HitResult { triangleIndex = -1, distSq = maxDist * maxDist };
            if (allowed != null && allowed.Length < TriangleCount) allowed = Padded(allowed);
            var near = NativeRays.Nearest(scene, point, maxDist >= float.MaxValue ? 0f : maxDist, allowed);
            GC.KeepAlive(owner);
            if (near.triangle < 0) return new TriangleBvh.HitResult { triangleIndex = -1, distSq = maxDist >= float.MaxValue ? float.MaxValue : maxDist * maxDist };
            int f = near.triangle * 3;
            var closest = TriangleBvh.ClosestPointOnTriangle(point, vertices[triangles[f]], vertices[triangles[f + 1]], vertices[triangles[f + 2]], out var bary);
            return new TriangleBvh.HitResult { triangleIndex = near.triangle, point = closest, barycentric = bary, distSq = (closest - point).sqrMagnitude };
        }

        /// <summary>
        /// Which triangles a query faces, built once for many queries: the triangles' normals and those that count from either
        /// side (null: none). A ray takes a triangle only when dot(normal, direction) &lt;= 0, or it counts from either side
        /// (TriangleBvh.RaycastFacingFiltered); a nearest-point query only when dot(normal, query normal) &gt;= dotMin, |dot| for
        /// one that counts from either side (TriangleBvh.FindNearestNormalFiltered).
        /// </summary>
        internal sealed class Facing : IDisposable
        {
            internal readonly Vector3[] normals;
            internal readonly bool[] either;
            internal readonly byte[] eitherBytes;
            // The arrays pinned once for the plugin: an array passed per call is pinned per call, or copied where the runtime
            // does not take Vector3 as blittable, which costs more than the query.
            GCHandle normalsPin, eitherPin;

            internal Facing(Vector3[] normals, bool[] either)
            {
                this.normals = normals ?? throw new ArgumentNullException(nameof(normals));
                this.either = either;
                normalsPin = GCHandle.Alloc(normals, GCHandleType.Pinned);
                if (either == null) return;
                eitherBytes = new byte[either.Length];
                for (int i = 0; i < either.Length; i++) eitherBytes[i] = either[i] ? (byte)1 : (byte)0;
                eitherPin = GCHandle.Alloc(eitherBytes, GCHandleType.Pinned);
            }

            internal IntPtr Normals => normalsPin.IsAllocated ? normalsPin.AddrOfPinnedObject() : throw new ObjectDisposedException(nameof(Facing));
            internal IntPtr Either => eitherPin.IsAllocated ? eitherPin.AddrOfPinnedObject() : IntPtr.Zero;

            /// <summary>Unpins the arrays; only once the last query through them is over.</summary>
            public void Dispose()
            {
                if (normalsPin.IsAllocated) normalsPin.Free();
                if (eitherPin.IsAllocated) eitherPin.Free();
            }
        }

        /// <summary>The closest hit before maxDist on a triangle facing (null: any triangle); TriangleBvh.RaycastFacingFiltered.</summary>
        internal TriangleBvh.RayHit Raycast(Vector3 origin, Vector3 direction, float maxDist, Facing facing)
        {
            if (facing == null) return Raycast(origin, direction, maxDist);
            if (owner == null) return bvh.RaycastFacingFiltered(origin, direction, maxDist, facing.normals, facing.either);
            var hit = NativeRays.IntersectFacing(scene, origin, direction, maxDist, 0f, facing, direction);
            GC.KeepAlive(owner);
            return RayHitOf(hit, maxDist);
        }

        /// <summary>
        /// The hit on [0, maxDist) closest to origin + direction * preferredT (TriangleBvh.RaycastClosestToTarget), on a triangle
        /// facing (null: any). The returned t is the ray's own. On the plugin three queries answer it: the first hit from the
        /// target on, the first hit from the target back toward the origin, and the first in a hair's breadth around the target;
        /// the nearest of them, the one nearer the origin at a tie.
        /// </summary>
        internal TriangleBvh.RayHit RaycastClosestToTarget(Vector3 origin, Vector3 direction, float maxDist, float preferredT, Facing facing)
        {
            if (owner == null) return bvh.RaycastClosestToTarget(origin, direction, maxDist, preferredT, facing?.normals, facing?.either);
            if (!(preferredT > 0f)) return Raycast(origin, direction, maxDist, facing);
            if (!(maxDist > 0f)) return new TriangleBvh.RayHit { triangleIndex = -1, t = maxDist };
            preferredT = Mathf.Min(preferredT, maxDist);
            // The target is rounded, and a surface through it would fall between the two queries: a third, a hair's breadth
            // long around it, takes it. Nothing behind the origin is on the segment.
            float hair = Mathf.Max(preferredT, 1e-3f) * 1e-5f;
            var target = origin + direction * preferredT;
            var ahead = Intersect(origin, direction, maxDist, preferredT, facing, direction);
            // Past the origin by a hair: a hit on the origin itself is on the segment, one at the ray's very end would not count.
            var back = Intersect(target, -direction, preferredT + hair, 0f, facing, direction);
            var around = Intersect(origin, direction, Mathf.Min(maxDist, preferredT + hair), Mathf.Max(0f, preferredT - hair), facing, direction);
            GC.KeepAlive(owner);
            if (back.triangle >= 0)
            {
                if (back.distance > preferredT) back.triangle = -1;
                else back.distance = preferredT - back.distance;
            }
            var best = ahead;
            // Nearer the target wins; at a tie, the hit nearer the origin, as the tree's.
            if (Better(back, best, preferredT)) best = back;
            if (Better(around, best, preferredT)) best = around;
            return RayHitOf(best, maxDist);
        }

        NativeRays.Hit Intersect(Vector3 origin, Vector3 direction, float maxDist, float minDist, Facing facing, Vector3 facingDirection)
            => facing == null ? NativeRays.Intersect(scene, origin, direction, maxDist, minDist, null)
                : NativeRays.IntersectFacing(scene, origin, direction, maxDist, minDist, facing, facingDirection);

        static bool Better(NativeRays.Hit hit, NativeRays.Hit best, float preferredT)
        {
            if (hit.triangle < 0) return false;
            if (best.triangle < 0) return true;
            float a = Mathf.Abs(hit.distance - preferredT), b = Mathf.Abs(best.distance - preferredT);
            if (a < b) return true;
            if (a > b) return false;
            if (hit.distance < best.distance) return true;
            if (hit.distance > best.distance) return false;
            return hit.triangle < best.triangle;
        }

        /// <summary>The nearest point within maxDist on a triangle facing toward normal (TriangleBvh.FindNearestNormalFiltered).</summary>
        internal TriangleBvh.HitResult FindNearest(Vector3 point, Vector3 normal, float dotMin, float maxDist, Facing facing)
        {
            if (facing == null) return FindNearest(point, maxDist);
            if (owner == null) return bvh.FindNearestNormalFiltered(point, normal, facing.normals, dotMin, maxDist, facing.either);
            if (!(maxDist > 0f)) return new TriangleBvh.HitResult { triangleIndex = -1, distSq = maxDist * maxDist };
            var near = NativeRays.NearestFacing(scene, point, maxDist >= float.MaxValue ? 0f : maxDist, facing, normal, dotMin);
            GC.KeepAlive(owner);
            return NearOf(point, near, maxDist);
        }

        static TriangleBvh.RayHit RayHitOf(NativeRays.Hit hit, float maxDist)
        {
            if (hit.triangle < 0) return new TriangleBvh.RayHit { triangleIndex = -1, t = maxDist };
            return new TriangleBvh.RayHit { triangleIndex = hit.triangle, t = hit.distance, barycentric = new Vector3(1f - hit.u - hit.v, hit.u, hit.v) };
        }

        TriangleBvh.HitResult NearOf(Vector3 point, NativeRays.Near near, float maxDist)
        {
            if (near.triangle < 0) return new TriangleBvh.HitResult { triangleIndex = -1, distSq = maxDist >= float.MaxValue ? float.MaxValue : maxDist * maxDist };
            int f = near.triangle * 3;
            var closest = TriangleBvh.ClosestPointOnTriangle(point, vertices[triangles[f]], vertices[triangles[f + 1]], vertices[triangles[f + 2]], out var bary);
            return new TriangleBvh.HitResult { triangleIndex = near.triangle, point = closest, barycentric = bary, distSq = (closest - point).sqrMagnitude };
        }

        int[] Identity()
        {
            var groups = Volatile.Read(ref identity);
            if (groups != null) return groups;
            groups = new int[TriangleCount];
            for (int i = 0; i < groups.Length; i++) groups[i] = i;
            Interlocked.CompareExchange(ref identity, groups, null);
            return identity;
        }

        static Func<int, bool> Taking(byte[] allowed)
        {
            if (allowed == null) return null;
            return t => t < allowed.Length && allowed[t] != 0;
        }

        // A list shorter than the triangles leaves the rest out; the plugin reads one byte per triangle.
        byte[] Padded(byte[] allowed)
        {
            var whole = new byte[TriangleCount];
            Array.Copy(allowed, whole, allowed.Length);
            return whole;
        }

        /// <summary>
        /// Frees the native scene at once (it is freed with the object otherwise). Only once the last query is over: a query
        /// in flight on another thread, or one after it, would read freed memory.
        /// </summary>
        public void Dispose() => owner?.Dispose();
    }

    // The plugin's entry points. A missing library, a missing entry or another ABI version leaves it unavailable, once and for
    // all in the domain: the managed tree answers instead.
    internal static class NativeRays
    {
        const string Library = "meshlab-rays";
        const int Version = 4;

        [StructLayout(LayoutKind.Sequential)]
        internal struct Ray
        {
            public Vector3 origin, direction;
            public float maxDistance;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Hit
        {
            public int triangle;
            public float distance, u, v;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Near
        {
            public int triangle;
            public float distSq;
            public Vector3 point;
        }

        // The scene's pointer, released once: by Dispose or, once nothing holds it, by the finalizer.
        internal sealed class SceneHandle : IDisposable
        {
            IntPtr pointer;
            // What the scene holds outside the managed heap, told to the collector so that scenes nobody disposes do not
            // pile up before a collection finds them.
            readonly long bytes;

            internal SceneHandle(IntPtr pointer, long bytes)
            {
                this.pointer = pointer;
                this.bytes = Math.Max(1, bytes);
                GC.AddMemoryPressure(this.bytes);
                Interlocked.Increment(ref live);
            }

            internal IntPtr Pointer => pointer;

            public void Dispose()
            {
                Release();
                GC.SuppressFinalize(this);
            }

            ~SceneHandle() => Release();

            void Release()
            {
                var released = Interlocked.Exchange(ref pointer, IntPtr.Zero);
                if (released == IntPtr.Zero) return;
                meshLabRaysDestroy(released);
                GC.RemoveMemoryPressure(bytes);
                Interlocked.Decrement(ref live);
            }

            [DllImport(Library)] static extern void meshLabRaysDestroy(IntPtr scene);
        }

        static int live;

        /// <summary>Native scenes made and not yet freed (tests: every owner gives back what it took).</summary>
        internal static int LiveScenes => Volatile.Read(ref live);

        /// <summary>The ABI this side speaks; a library that answers another is not used.</summary>
        internal static int ExpectedVersion => Version;

        [DllImport(Library)] static extern int meshLabRaysVersion();
        [DllImport(Library)] static extern IntPtr meshLabRaysCreate(Vector3[] vertices, int vertexCount, int[] indices, int triangleCount);
        [DllImport(Library)] static extern IntPtr meshLabRaysCreateClipped(Vector3[] vertices, int vertexCount, int[] indices, int triangleCount,
            int[] maskOf, Vector2[] uvs, TriangleAlphaClip.Mask[] masks, int maskCount, byte[] texels, int texelCount);
        [DllImport(Library)] static extern int meshLabRaysOccluded1(IntPtr scene, ref Ray ray);
        [DllImport(Library)] static extern int meshLabRaysIntersect1(IntPtr scene, ref Ray ray, out Hit hit);
        [DllImport(Library)] static extern int meshLabRaysNearest1(IntPtr scene, ref Vector3 point, float maxDistance, out Near nearest);
        [DllImport(Library)] static extern int meshLabRaysIntersectAllowed1(IntPtr scene, ref Ray ray, float minDistance, byte[] allowed, int allowedCount, out Hit hit);
        [DllImport(Library)] static extern int meshLabRaysNearestAllowed1(IntPtr scene, ref Vector3 point, float maxDistance, byte[] allowed, int allowedCount, out Near nearest);
        [DllImport(Library)] static extern int meshLabRaysIntersectFacing1(IntPtr scene, ref Ray ray, float minDistance, IntPtr normals, int normalCount,
            IntPtr either, int eitherCount, ref Vector3 facing, out Hit hit);
        [DllImport(Library)] static extern int meshLabRaysNearestFacing1(IntPtr scene, ref Vector3 point, float maxDistance, IntPtr normals, int normalCount,
            IntPtr either, int eitherCount, ref Vector3 normal, float dotMin, out Near nearest);

        static int state; // 0 not tried, 1 available, -1 not

        internal static bool Available
        {
            get
            {
                if (state == 0)
                {
                    int found;
                    try { found = meshLabRaysVersion() == Version ? 1 : -1; }
                    catch (DllNotFoundException) { found = -1; }
                    catch (EntryPointNotFoundException) { found = -1; }
                    catch (BadImageFormatException) { found = -1; }
                    if (Interlocked.CompareExchange(ref state, found, 0) == 0)
                        UvtLog.Info(found > 0 ? "Rays: meshlab-rays plugin." : "Rays: managed TriangleBvh (meshlab-rays plugin not found).");
                }
                return state > 0;
            }
        }

        internal static SceneHandle Create(Vector3[] vertices, int[] triangles, TriangleAlphaClip clip = null)
        {
            if (!Available) return null;
            int triangleCount = triangles.Length / 3;
            IntPtr pointer;
            if (clip != null && clip.Any)
            {
                // A clip that does not cover every triangle and vertex is not one the plugin can read: the managed tree takes it.
                if (clip.maskOf.Length < triangleCount || clip.uvs.Length < vertices.Length) return null;
                pointer = meshLabRaysCreateClipped(vertices, vertices.Length, triangles, triangleCount, clip.maskOf, clip.uvs,
                    clip.masks, clip.masks.Length, clip.texels, clip.texels.Length);
            }
            else pointer = meshLabRaysCreate(vertices, vertices.Length, triangles, triangleCount);
            // The copies of the vertices and triangles and the tree over them (about 64 bytes a triangle at medium quality).
            long bytes = vertices.Length * 12L + triangleCount * (12L + 64L);
            return pointer != IntPtr.Zero ? new SceneHandle(pointer, bytes) : null;
        }

        internal static bool Occluded(IntPtr scene, Vector3 origin, Vector3 direction, float maxDistance)
        {
            var ray = new Ray { origin = origin, direction = direction, maxDistance = maxDistance };
            return meshLabRaysOccluded1(scene, ref ray) != 0;
        }

        internal static Hit Intersect(IntPtr scene, Vector3 origin, Vector3 direction, float maxDistance)
        {
            var ray = new Ray { origin = origin, direction = direction, maxDistance = maxDistance };
            return meshLabRaysIntersect1(scene, ref ray, out var hit) != 0 ? hit : new Hit { triangle = -1 };
        }

        internal static Near Nearest(IntPtr scene, Vector3 point, float maxDistance)
            => meshLabRaysNearest1(scene, ref point, maxDistance, out var near) != 0 ? near : new Near { triangle = -1 };

        internal static Hit Intersect(IntPtr scene, Vector3 origin, Vector3 direction, float maxDistance, float minDistance, byte[] allowed)
        {
            var ray = new Ray { origin = origin, direction = direction, maxDistance = maxDistance };
            return meshLabRaysIntersectAllowed1(scene, ref ray, minDistance, allowed, allowed?.Length ?? 0, out var hit) != 0 ? hit : new Hit { triangle = -1 };
        }

        internal static Near Nearest(IntPtr scene, Vector3 point, float maxDistance, byte[] allowed)
            => meshLabRaysNearestAllowed1(scene, ref point, maxDistance, allowed, allowed?.Length ?? 0, out var near) != 0 ? near : new Near { triangle = -1 };

        // facingDirection: the direction the triangles must face against (the ray's own, or the projection's for a ray cast back).
        internal static Hit IntersectFacing(IntPtr scene, Vector3 origin, Vector3 direction, float maxDistance, float minDistance,
            TriangleRays.Facing facing, Vector3 facingDirection)
        {
            var ray = new Ray { origin = origin, direction = direction, maxDistance = maxDistance };
            int hits = meshLabRaysIntersectFacing1(scene, ref ray, minDistance, facing.Normals, facing.normals.Length, facing.Either,
                facing.eitherBytes?.Length ?? 0, ref facingDirection, out var hit);
            GC.KeepAlive(facing);
            return hits != 0 ? hit : new Hit { triangle = -1 };
        }

        internal static Near NearestFacing(IntPtr scene, Vector3 point, float maxDistance, TriangleRays.Facing facing, Vector3 normal, float dotMin)
        {
            int found = meshLabRaysNearestFacing1(scene, ref point, maxDistance, facing.Normals, facing.normals.Length, facing.Either,
                facing.eitherBytes?.Length ?? 0, ref normal, dotMin, out var near);
            GC.KeepAlive(facing);
            return found != 0 ? near : new Near { triangle = -1 };
        }
    }
}
