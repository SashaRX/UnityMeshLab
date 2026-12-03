using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Owns a frozen copy of captured managed bake data. Unity lightmap handles
    /// are retained as identities only; their external resource bytes are not frozen.
    /// No source arrays/objects are exposed. Callers receive another independent copy.</summary>
    internal sealed class StructureProxyGuardedDonorSnapshot
    {
        readonly RemeshSource frozen;
        readonly long maximumBytes;
        internal readonly long CopiedArrayBytes;
        internal int TriangleCount => frozen.indices.Length / 3;
        internal bool HasExternalLightmapHandles => frozen.lightmapRefs != null && frozen.lightmapRefs.Length != 0;

        internal StructureProxyGuardedDonorSnapshot(RemeshSource source, long maximumBytes, CancellationToken token)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (maximumBytes < 1) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
            RequireCompletedReadbacks(source);
            this.maximumBytes = maximumBytes;
            var copier = new Copier(maximumBytes, token);
            frozen = copier.Copy(source); CopiedArrayBytes = copier.ArrayBytes;
            token.ThrowIfCancellationRequested();
        }

        internal RemeshSource CreateDetachedCopy(CancellationToken token = default) => new Copier(maximumBytes, token).Copy(frozen);

        internal static void RequireCompletedReadbacks(RemeshSource source)
        {
            if (source.TextureReadbacks == null || !source.TextureReadbacks.IsCompleted)
                throw new InvalidOperationException("Complete source texture readbacks before diagnostic snapshot capture.");
            source.TextureReadbacks.GetAwaiter().GetResult();
        }

        sealed class Copier
        {
            readonly long limit;
            readonly CancellationToken token;
            readonly Dictionary<RemeshSource.Image, RemeshSource.Image> images = new Dictionary<RemeshSource.Image, RemeshSource.Image>();
            internal long ArrayBytes { get; private set; }
            internal Copier(long limit, CancellationToken token) { this.limit = limit; this.token = token; }

            void Allocate(int count, int elementBytes)
            {
                token.ThrowIfCancellationRequested();
                long bytes = (long)count * elementBytes;
                if (bytes > limit - ArrayBytes) throw new InvalidOperationException("Managed donor snapshot byte budget exceeded; no diagnostic result returned.");
                ArrayBytes += bytes;
            }
            T[] Clone<T>(T[] source, int bytes)
            {
                if (source == null) return null;
                Allocate(source.Length, bytes); return (T[])source.Clone();
            }
            TOut[] Objects<TIn, TOut>(TIn[] source, Func<TIn, TOut> clone)
            {
                if (source == null) return null;
                Allocate(source.Length, IntPtr.Size); var result = new TOut[source.Length];
                for (int i = 0; i < source.Length; ++i) { token.ThrowIfCancellationRequested(); result[i] = clone(source[i]); }
                return result;
            }
            internal RemeshSource Copy(RemeshSource source)
            {
                token.ThrowIfCancellationRequested();
                var result = new RemeshSource {
                    TextureReadbacks = Task.CompletedTask,
                    positions = Clone(source.positions, 12), normals = Clone(source.normals, 12), tangents = Clone(source.tangents, 16),
                    uv = Clone(source.uv, 8), uv2 = Clone(source.uv2, 8), colors = Clone(source.colors, 16), hasColors = source.hasColors,
                    indices = Clone(source.indices, 4), faceMaterials = Clone(source.faceMaterials, 4), faceLightmaps = Clone(source.faceLightmaps, 4),
                    lightmapRefs = Objects(source.lightmapRefs, CloneLightmapRef), lightmaps = Objects(source.lightmaps, CloneLightmap),
                    materials = Objects(source.materials, CloneSurface), diagonal = source.diagonal, groundNormal = source.groundNormal,
                    warnings = Clone(source.warnings, IntPtr.Size), vertexRenderer = Clone(source.vertexRenderer, 4),
                    rendererToSpace = Clone(source.rendererToSpace, 64), rendererLayer = Clone(source.rendererLayer, 4),
                    sourceTriangleIds = Clone(source.sourceTriangleIds, 4), faceLocalTriangleIds = Clone(source.faceLocalTriangleIds, 4),
                    sourceTriangleCount = source.sourceTriangleCount,
                    // Struct storage plus immutable string references, conservatively accounted.
                    structureOwners = Clone(source.structureOwners, 128), structureNodes = Clone(source.structureNodes, 32)
                };
                token.ThrowIfCancellationRequested(); return result;
            }
            static RemeshSource.LightmapRef CloneLightmapRef(RemeshSource.LightmapRef source) => source == null ? null : new RemeshSource.LightmapRef {
                color = source.color, direction = source.direction, scaleOffset = source.scaleOffset
            };
            RemeshBeauty.Lightmap CloneLightmap(RemeshBeauty.Lightmap source) => source == null ? null : new RemeshBeauty.Lightmap {
                pixels = Clone(source.pixels, 16), width = source.width, height = source.height, st = source.st,
                dirPixels = Clone(source.dirPixels, 16), dirWidth = source.dirWidth, dirHeight = source.dirHeight, hasDir = source.hasDir
            };
            RemeshSource.Surface CloneSurface(RemeshSource.Surface source) => source == null ? null : new RemeshSource.Surface {
                color = CloneMap(source.color), normal = CloneMap(source.normal), metal = CloneMap(source.metal), ao = CloneMap(source.ao), emission = CloneMap(source.emission),
                tint = source.tint, emissionTint = source.emissionTint, metallic = source.metallic, smoothness = source.smoothness,
                normalScale = source.normalScale, aoStrength = source.aoStrength, normalFrameMode = source.normalFrameMode,
                smoothnessFromAlbedo = source.smoothnessFromAlbedo, twoSided = source.twoSided
            };
            RemeshSource.Map CloneMap(RemeshSource.Map source) => source == null ? null : new RemeshSource.Map {
                image = CloneImage(source.image), scale = source.scale, offset = source.offset
            };
            RemeshSource.Image CloneImage(RemeshSource.Image source)
            {
                if (source == null) return null;
                if (images.TryGetValue(source, out var existing)) return existing;
                var result = new RemeshSource.Image {
                    pixels = Clone(source.pixels, 4), hdrPixels = Clone(source.hdrPixels, 16), srgb = source.srgb,
                    normalReadback = source.normalReadback, width = source.width, height = source.height, wrapU = source.wrapU, wrapV = source.wrapV
                };
                images.Add(source, result); return result;
            }
        }
    }
}
