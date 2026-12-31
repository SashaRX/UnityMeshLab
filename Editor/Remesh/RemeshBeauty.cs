using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// Scene lighting captured on the main thread at bake start and sampled from the
    /// bake workers: realtime/mixed direct light (shadowed by rays through the source
    /// BVH), baked lightmaps (decoded to linear at readback — RGBM on desktop, direct
    /// HDR), the ambient probe (evaluated by Unity itself into a direction grid the
    /// workers interpolate) and reflection probes (equirectangular readbacks).
    /// Scene data stays in world space; queries take capture-space points and normals
    /// and convert through the bound space matrix, so one snapshot serves the weld and
    /// every keep-hierarchy node (ForSpace). Baked-only lights are skipped — their
    /// contribution already lives in the lightmap, so nothing is counted twice.
    /// </summary>
    internal sealed class RemeshBeauty
    {
        internal sealed class Lightmap
        {
            public Color[] pixels;            // linear, decoded
            public int width, height;
            public Vector4 st;                // renderer.lightmapScaleOffset: uv2 * xy + zw
            // Directional mode: rgb = dominant direction (encoded, NOT unit length —
            // its length is the directionality), a = the rebalancing coefficient.
            public Color[] dirPixels;
            public int dirWidth, dirHeight;
            public bool hasDir;
        }

        internal sealed class Probe
        {
            public Color[][] mips;             // equirect mip chain, sharpest first
            public int[] widths, heights;      // per level
            public int mipCount;
            public Bounds bounds;              // world space
            public bool bounded;
            public Vector3 worldPos, boxMin, boxMax;
            public bool boxProjection;
            public float importance, blendDistance;
        }

        struct Directional { public Vector3 dir; public Color color; public float shadowStrength; public int cullingMask; public bool bakedDirect; }
        struct Local
        {
            public Vector3 pos, axis;         // world space (axis used when spot)
            public Color color;
            public float rangeSqr, range, innerCos, outerCos, shadowStrength;
            public bool spot;
            public int cullingMask;
            public bool bakedDirect;          // Subtractive mixed light: lightmapped receivers carry its direct term already
        }

        const int AmbientW = 32, AmbientH = 16;

        // Scene data lives in WORLD space; every query converts its capture-space
        // point/normal through localToWorld first, so one snapshot serves the weld and
        // every keep-hierarchy node alike (see ForSpace) and light ranges, distances and
        // attenuation all stay in the same units whatever the source root's scale.
        readonly Directional[] directionals;
        readonly Local[] locals;
        Probe[] probes = Array.Empty<Probe>();
        Probe fallbackProbe;
        readonly Color[] ambientGrid;         // evaluated by Unity on the main thread
        readonly bool flatAmbient, trilightAmbient;
        readonly Color ambientFlat, ambientSky, ambientEquator, ambientGround;
        readonly Vector3 viewPosition;        // world space; specular is baked for this vantage
        Matrix4x4 localToWorld, worldToLocal;
        TriangleBvh bvh;                      // capture-space source BVH, bound by the bake before workers run
        RemeshSource sourceGeometry;          // its faces' renderer layers, for the lights' culling masks
        SceneShadows sourceShadows;           // or the source's casters over a tree of their own, in capture space
        SceneShadows occluders;               // world-space scene shadow casters (other renderers, sibling nodes)
        float shadowEpsilon;
        /// <summary>What the scene shadow snapshot holds, for the bake status.</summary>
        internal string occluderSummary { get; private set; } = "";

        /// <summary>Capture the lighting environment around root for geometry expressed in
        /// root-local space. Main thread only.</summary>
        /// <param name="reflections">Read the reflection probes (GPU readbacks), for Specular. Off: no specular.</param>
        /// <param name="rootCasts">The root's own renderers are scene shadow casters. Off for a caller that binds
        /// its own shadow geometry for them (BindShadows), as the Baking tab does per LOD.</param>
        /// <param name="sceneCasts">Read the scene's shadow casters here. Off for a caller that reads them in steps
        /// (SceneCasterSteps).</param>
        internal RemeshBeauty(GameObject root, float sourceDiagonal, bool reflections = true, bool rootCasts = true, bool sceneCasts = true)
        {
            SetSpace(root.transform.localToWorldMatrix, sourceDiagonal);

            var dirList = new List<Directional>();
            var locList = new List<Local>();
            foreach (var light in Object.FindObjectsByType<Light>(FindObjectsSortMode.None)) {
                if (!light.enabled || !light.gameObject.activeInHierarchy) continue;
                // Baked-only lights live in the lightmap; including them again would
                // double-count. A Mixed light's direct term is realtime, except under
                // Subtractive mixed lighting, where the lightmap carries it for static
                // receivers (dynamic ones still get it realtime): see Direct.
                var baking = light.bakingOutput;
                if (baking.lightmapBakeType == LightmapBakeType.Baked) continue;
                bool bakedDirect = baking.lightmapBakeType == LightmapBakeType.Mixed && baking.mixedLightingMode == MixedLightingMode.Subtractive;
                Color color = LightColor(light);
                float shadowStrength = light.shadows == LightShadows.None ? 0f : light.shadowStrength;
                // The light's culling mask decides per captured renderer (layer) whether
                // it lights and shadows that face at all; see Direct.
                int mask = light.cullingMask;
                if (light.type == LightType.Directional) {
                    dirList.Add(new Directional {
                        dir = -(light.transform.rotation * Vector3.forward).normalized,
                        color = color, shadowStrength = shadowStrength, cullingMask = mask, bakedDirect = bakedDirect,
                    });
                }
                else if (light.type == LightType.Point) {
                    locList.Add(new Local { pos = light.transform.position, color = color,
                        rangeSqr = light.range * light.range, range = light.range, shadowStrength = shadowStrength, cullingMask = mask, bakedDirect = bakedDirect });
                }
                else if (light.type == LightType.Spot) {
                    float outer = light.spotAngle * 0.5f * Mathf.Deg2Rad;
                    float inner = Mathf.Min(light.innerSpotAngle * 0.5f * Mathf.Deg2Rad, outer - 1e-4f);
                    locList.Add(new Local { pos = light.transform.position, axis = light.transform.forward.normalized,
                        color = color, rangeSqr = light.range * light.range, range = light.range,
                        innerCos = Mathf.Cos(inner), outerCos = Mathf.Cos(outer), spot = true, shadowStrength = shadowStrength, cullingMask = mask, bakedDirect = bakedDirect });
                }
            }
            directionals = dirList.ToArray();
            locals = locList.ToArray();

            if (RenderSettings.ambientMode == AmbientMode.Flat) {
                flatAmbient = true;
                ambientFlat = RenderSettings.ambientLight.linear;
                ambientGrid = null;
            }
            else if (RenderSettings.ambientMode == AmbientMode.Trilight) {
                trilightAmbient = true;
                ambientSky = RenderSettings.ambientSkyColor.linear;
                ambientEquator = RenderSettings.ambientEquatorColor.linear;
                ambientGround = RenderSettings.ambientGroundColor.linear;
                ambientGrid = null;
            }
            else {
                // Unity evaluates its own SH (exact math, main thread); ambient is L2-low-
                // frequency, so a 32×16 direction grid with worker-side bilinear lookup is
                // visually exact without porting ShadeSH9's packed constants.
                ambientGrid = AmbientGrid(RenderSettings.ambientProbe);
            }

            if (reflections)
                foreach (bool _ in ReflectionSteps(root)) { /* every step at once */ }

            // Shadow rays also test the rest of the scene: a neighbouring building, a
            // canopy, or a sibling keep-hierarchy node shadows the source in the game, and
            // the source's own BVH cannot see them.
            // Only their meshes are read here: the geometry (up to the budget's millions of triangles) and the tree over it are
            // built later by the first shadow ray, on a bake worker, in the meshlab-rays plugin where it loads.
            if (sceneCasts)
                using (var steps = SceneCasterSteps(root, rootCasts))
                    while (steps.MoveNext()) { /* every step at once */ }

            // Specular is view-dependent; bake it for the scene view camera's vantage
            // when one is open, else a three-quarter view of the object.
            var sceneCamera = SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView.camera : null;
            Bounds world = ComputeWorldBounds(root);
            viewPosition = sceneCamera != null
                ? sceneCamera.transform.position
                : world.center + new Vector3(0.55f, 0.45f, -0.7f).normalized * (world.extents.magnitude * 2.5f + 1f);
        }

        /// <summary>The lighting around root as the constructor reads it with everything on, a few ms a frame: the reflection
        /// probes a level at a time, the scene's shadow casters a renderer at a time. Main thread.</summary>
        internal static async Task<RemeshBeauty> CaptureAsync(GameObject root, float sourceDiagonal, CancellationToken token)
        {
            var frame = new RemeshFrameSlice();
            var beauty = new RemeshBeauty(root, sourceDiagonal, reflections: false, sceneCasts: false);
            foreach (bool _ in beauty.RestSteps(root)) {
                await frame.Rest(token);
                if (!root) throw new InvalidOperationException("The original model was deleted while the light around it was read.");
            }
            return beauty;
        }

        IEnumerable<bool> RestSteps(GameObject root)
        {
            foreach (bool step in ReflectionSteps(root)) yield return step;
            using var casters = SceneCasterSteps(root, rootCasts: true);
            while (casters.MoveNext()) yield return true;
        }

        /// <summary>The same scene snapshot for geometry captured in another space (a
        /// keep-hierarchy node): shares the probe, lightmap and light data, converts
        /// through the given matrix instead. Bind the node's own BVH before baking.</summary>
        internal RemeshBeauty ForSpace(Matrix4x4 spaceToWorld, float sourceDiagonal)
        {
            var copy = (RemeshBeauty)MemberwiseClone();
            copy.bvh = null; copy.sourceGeometry = null; copy.sourceShadows = null;
            copy.SetSpace(spaceToWorld, sourceDiagonal);
            return copy;
        }

        /// <summary>
        /// A light's colour times its intensity, linear, as Unity hands it to the shaders: with linear intensities (URP sets
        /// them) the light's colour temperature tints it, without them (Built-in by default) the intensity scales the colour as
        /// it is picked and there is no temperature.
        /// </summary>
        internal static Color LightColor(Light light)
        {
            if (!GraphicsSettings.lightsUseLinearIntensity) return (light.color * light.intensity).linear;
            Color color = light.color.linear * light.intensity;
            return light.useColorTemperature && GraphicsSettings.lightsUseColorTemperature
                ? color * Mathf.CorrelatedColorTemperatureToRGB(light.colorTemperature) : color;
        }

        void SetSpace(Matrix4x4 spaceToWorld, float sourceDiagonal)
        {
            localToWorld = spaceToWorld;
            worldToLocal = spaceToWorld.inverse;
            shadowEpsilon = Mathf.Max(sourceDiagonal * 2e-3f, 1e-5f);
        }

        /// <summary>The bake's source BVH (capture space) and the source it was built from
        /// (its faces' renderer layers), used for direct-light shadow rays.</summary>
        internal void BindShadows(TriangleBvh sourceBvh, RemeshSource source) { bvh = sourceBvh; sourceGeometry = source; }

        /// <summary>The source's own shadow casters, in capture space, for a caller that has no BVH of its own for them to share.</summary>
        internal void BindShadows(SceneShadows own) => sourceShadows = own;

        Vector3 WorldNormal(Vector3 n) => worldToLocal.transpose.MultiplyVector(n).normalized;

        /// <summary>Direct light at a source point on a renderer of the given GameObject
        /// layer: lights whose culling mask excludes the layer neither light nor shadow it,
        /// and a lightmapped receiver skips the Subtractive mixed lights its lightmap
        /// already carries.</summary>
        internal Color Direct(Vector3 p, Vector3 n, int layer, bool lightmapped = false)
        {
            var sum = Color.black;
            int layerBit = 1 << (layer & 31);
            Vector3 pw = localToWorld.MultiplyPoint3x4(p), nw = WorldNormal(n);
            Vector3 origin = p + n * shadowEpsilon;
            Vector3 originWorld = localToWorld.MultiplyPoint3x4(origin);
            for (int i = 0; i < directionals.Length; ++i) {
                var d = directionals[i];
                if ((d.cullingMask & layerBit) == 0 || (d.bakedDirect && lightmapped)) continue;
                float ndl = Vector3.Dot(nw, d.dir);
                if (ndl <= 0f) continue;
                float shadow = d.shadowStrength > 0f
                    ? Shadow(origin, worldToLocal.MultiplyVector(d.dir).normalized, float.MaxValue, originWorld, d.dir, float.MaxValue, d.cullingMask) * d.shadowStrength : 0f;
                if (shadow >= 1f) continue;
                sum += d.color * (ndl * (1f - shadow));
            }
            for (int i = 0; i < locals.Length; ++i) {
                var l = locals[i];
                if ((l.cullingMask & layerBit) == 0 || (l.bakedDirect && lightmapped)) continue;
                Vector3 toLight = l.pos - pw;
                float distSq = toLight.sqrMagnitude;
                if (distSq > l.rangeSqr || distSq < 1e-10f) continue;
                float dist = Mathf.Sqrt(distSq);
                Vector3 dir = toLight / dist;
                float weight = Vector3.Dot(nw, dir);
                if (weight <= 0f) continue;
                if (l.spot) {
                    float axis = -Vector3.Dot(dir, l.axis); // receiver looks along -axis toward the spot
                    if (axis <= l.outerCos) continue;
                    weight *= Mathf.SmoothStep(l.outerCos, l.innerCos, axis);
                }
                // URP physical falloff: inverse square, smoothly clamped at range.
                float q = dist / l.range;
                float window = Mathf.Max(0f, 1f - q * q * q * q);
                float attenuation = window * window / Mathf.Max(distSq, 1e-6f);
                float shadow = 0f;
                if (l.shadowStrength > 0f) {
                    // The shadow segment runs in capture space, so its length is the
                    // capture-space distance to the light, whatever the root's scale.
                    Vector3 toLightLocal = worldToLocal.MultiplyPoint3x4(l.pos) - p;
                    Vector3 toLightWorld = l.pos - originWorld;
                    shadow = Shadow(origin, toLightLocal.normalized, toLightLocal.magnitude,
                        originWorld, toLightWorld.normalized, toLightWorld.magnitude, l.cullingMask) * l.shadowStrength;
                }
                sum += l.color * (weight * attenuation * (1f - shadow));
            }
            return sum;
        }

        /// <summary>Ambient irradiance for a surface direction (capture space). Thread-safe.</summary>
        internal Color Ambient(Vector3 n)
        {
            Vector3 nw = WorldNormal(n);
            if (flatAmbient) return ambientFlat;
            if (trilightAmbient) {
                float up = nw.y * 0.5f + 0.5f;
                return up < 0.5f
                    ? Color.Lerp(ambientGround, ambientEquator, up * 2f)
                    : Color.Lerp(ambientEquator, ambientSky, (up - 0.5f) * 2f);
            }
            return SampleBilinear(ambientGrid, AmbientW, AmbientH, EquirectUV(nw));
        }

        /// <summary>An SH probe evaluated by Unity (main thread) into the direction grid Ambient reads.</summary>
        internal static Color[] AmbientGrid(SphericalHarmonicsL2 sh)
        {
            var grid = new Color[AmbientW * AmbientH];
            var directions = new Vector3[grid.Length];
            int i = 0;
            for (int y = 0; y < AmbientH; ++y)
                for (int x = 0; x < AmbientW; ++x, ++i) {
                    float phi = (x + 0.5f) / AmbientW * 2f * Mathf.PI;
                    float theta = (y + 0.5f) / AmbientH * Mathf.PI;
                    directions[i] = new Vector3(
                        Mathf.Sin(theta) * Mathf.Cos(phi), Mathf.Cos(theta), Mathf.Sin(theta) * Mathf.Sin(phi));
                }
            sh.Evaluate(directions, grid);
            return grid;
        }

        /// <summary>A grid from AmbientGrid (a light probe's) for a surface direction (capture space). Thread-safe.</summary>
        internal Color AmbientFrom(Color[] grid, Vector3 n)
            => grid == null ? Color.black : SampleBilinear(grid, AmbientW, AmbientH, EquirectUV(WorldNormal(n)));

        /// <summary>Probe reflection seen from a source point (capture space): V points from
        /// the surface toward the viewer. Ports the game's specular path: URP's
        /// BoxProjectedCubemapDirection, the prefiltered-mip remap r(1.7−0.7r)·maxMip
        /// with the fractional part lerped between two levels, and
        /// EnvironmentBRDFSpecular (surface reduction 1/(r²+1), grazing term
        /// saturate(smoothness+reflectivity), Schlick Fresnel on NdotV).</summary>
        internal Color Specular(Vector3 p, Vector3 n, Color albedo, float metallic, float smoothness)
        {
            Vector3 worldP = localToWorld.MultiplyPoint3x4(p);
            ProbeWeights(worldP, out var first, out float w0, out var second, out float w1);
            if (first == null && fallbackProbe == null) return Color.black;
            Vector3 v = viewPosition - worldP;
            if (v.sqrMagnitude < 1e-10f) return Color.black;
            v.Normalize();
            Vector3 nw = WorldNormal(n);
            Vector3 worldR = Vector3.Reflect(-v, nw).normalized;
            float roughness = Mathf.Clamp01(1f - smoothness);
            Color sample = Color.black;
            float rest = 1f;
            if (first != null) { sample += SampleProbe(first, worldR, worldP, roughness) * w0; rest -= w0; }
            if (second != null && rest > 0f) { float w = rest * w1; sample += SampleProbe(second, worldR, worldP, roughness) * w; rest -= w; }
            if (fallbackProbe != null && rest > 0f) sample += SampleProbe(fallbackProbe, worldR, worldP, roughness) * rest;
            float surfaceReduction = 1f / (roughness * roughness + 1f);
            Vector3 f0 = Vector3.Lerp(new Vector3(0.04f, 0.04f, 0.04f),
                new Vector3(albedo.r, albedo.g, albedo.b), metallic);
            float grazingComponent = Mathf.Clamp01(smoothness + Mathf.Lerp(0.04f, 1f, metallic));
            float fresnel = Mathf.Pow(1f - Mathf.Clamp01(Vector3.Dot(nw, v)), 5f);
            Vector3 specular = Vector3.Lerp(f0, new Vector3(grazingComponent, grazingComponent, grazingComponent), fresnel) * surfaceReduction;
            return new Color(specular.x * sample.r, specular.y * sample.g, specular.z * sample.b, 0f);
        }

        // One probe's prefiltered reflection along the (box-projected) reflection ray:
        // the r(1.7−0.7r)·maxMip remap with the fractional part lerped between levels.
        internal static Color SampleProbe(Probe probe, Vector3 worldR, Vector3 worldP, float roughness)
        {
            Vector3 dir = probe.boxProjection ? BoxProjected(worldR, worldP, probe) : worldR;
            float remapped = roughness * (1.7f - 0.7f * roughness);
            float mipFloat = remapped * (probe.mipCount - 1);
            int m0 = Mathf.Clamp(Mathf.FloorToInt(mipFloat), 0, probe.mipCount - 1);
            int m1 = Mathf.Min(m0 + 1, probe.mipCount - 1);
            return Color.Lerp(
                SampleEquirect(probe.mips[m0], probe.widths[m0], probe.heights[m0], dir),
                SampleEquirect(probe.mips[m1], probe.widths[m1], probe.heights[m1], dir),
                mipFloat - m0);
        }

        // URP BoxProjectedCubemapDirection, verbatim: the reflection ray is bent toward
        // the probe-box faces so reflections localize inside the probe's volume.
        static Vector3 BoxProjected(Vector3 r, Vector3 p, Probe probe)
        {
            var rb = new Vector3(
                (r.x > 0f ? probe.boxMax.x : probe.boxMin.x) - p.x,
                (r.y > 0f ? probe.boxMax.y : probe.boxMin.y) - p.y,
                (r.z > 0f ? probe.boxMax.z : probe.boxMin.z) - p.z);
            var t = new Vector3(rb.x / r.x, rb.y / r.y, rb.z / r.z);
            float fa = Mathf.Min(Mathf.Min(t.x, t.y), t.z);
            return p - probe.worldPos + r * fa;
        }

        internal Color SampleLightmap(Lightmap map, Vector2 uv2, Vector3 localNormal)
        {
            Vector2 uv = new Vector2(uv2.x * map.st.x + map.st.z, uv2.y * map.st.y + map.st.w);
            Color illuminance = SampleBilinear(map.pixels, map.width, map.height, uv, clamp: true);
            if (map.hasDir) {
                // The game's exact directional-lightmap response (URP EntityLighting's
                // SampleDirectionalLightmap): the encoded dominant direction is dotted
                // against the WORLD normal as a half-Lambert and the result is divided
                // by the texel's rebalancing coefficient. A flat colour would overlight
                // every surface whose normal disagrees with the dominant direction.
                Color d = SampleBilinear(map.dirPixels, map.dirWidth, map.dirHeight, uv, clamp: true);
                Vector3 dir = new Vector3(d.r, d.g, d.b) - new Vector3(0.5f, 0.5f, 0.5f);
                float halfLambert = Vector3.Dot(WorldNormal(localNormal), dir) + 0.5f;
                float scale = halfLambert / Mathf.Max(1e-4f, d.a);
                illuminance = new Color(illuminance.r * scale, illuminance.g * scale, illuminance.b * scale, 1f);
            }
            return illuminance;
        }

        // ── plumbing ──

        // The source's own casters in capture space, then the scene's shadow casters in
        // world space (the same segment, expressed in each space). A caster on a layer
        // the light's culling mask excludes casts no shadow for that light, as in the
        // game's shadow pass, so the ray steps past such hits.
        float Shadow(Vector3 origin, Vector3 dir, float maxDist, Vector3 originWorld, Vector3 dirWorld, float maxWorld, int cullingMask)
        {
            if (sourceShadows != null ? sourceShadows.Blocks(origin, dir, maxDist, cullingMask)
                    : Occluded(bvh, sourceGeometry, origin, dir, maxDist, cullingMask, shadowEpsilon)) return 1f;
            if (occluders != null && occluders.Blocks(originWorld, dirWorld, maxWorld, cullingMask)) return 1f;
            return 0f;
        }

        // The scene's shadow casters, or a source's own: their tree, built once by the first shadow ray, on the bake's worker that asks
        // (TriangleRays: the plugin where it loads, else TriangleBvh; the others wait for it), shared by every copy ForSpace makes and queried from the bake's workers. A light's culling mask
        // leaves out the casters on the layers it excludes: a mask that takes every caster asks whether anything stands on
        // the segment at all, any other the closest hit among the casters it takes (one list per mask, made once). The
        // casters a mask leaves out are passed through, not stepped past one hit at a time.
        internal sealed class SceneShadows
        {
            readonly Lazy<RemeshSource> geometry;
            readonly Lazy<TriangleRays> rays;
            readonly ConcurrentDictionary<int, byte[]> taken = new ConcurrentDictionary<int, byte[]>();
            static readonly byte[] Every = new byte[0];

            internal SceneShadows(RemeshSource geometry) : this(() => geometry) { }

            internal SceneShadows(IReadOnlyList<RemeshShadowCaster> casters) : this(() => RemeshShadowCaster.Join(casters)) { }

            SceneShadows(Func<RemeshSource> read)
            {
                geometry = new Lazy<RemeshSource>(read, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);
                rays = new Lazy<TriangleRays>(() => TriangleRays.Build(geometry.Value.positions, geometry.Value.indices),
                    System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);
            }

            internal bool Blocks(Vector3 origin, Vector3 dir, float maxDist, int cullingMask)
            {
                var allowed = Taken(cullingMask);
                if (allowed == null) return false;
                var tree = rays.Value;
                if (ReferenceEquals(allowed, Every)) return tree.Occluded(origin, dir, maxDist);
                return tree.Raycast(origin, dir, maxDist, 0f, allowed).triangleIndex >= 0;
            }

            // Every: the mask takes all casters; null: none.
            byte[] Taken(int cullingMask) => taken.GetOrAdd(cullingMask, mask => {
                var casters = geometry.Value;
                int count = casters.indices.Length / 3, kept = 0;
                var allowed = new byte[count];
                for (int t = 0; t < count; ++t)
                    if ((mask & (1 << (FaceLayer(casters, t) & 31))) != 0) { allowed[t] = 1; ++kept; }
                if (kept == 0) return null;
                return kept == count ? Every : allowed;
            });
        }

        static bool Occluded(TriangleBvh tree, RemeshSource geometry, Vector3 origin, Vector3 dir, float maxDist, int cullingMask, float epsilon)
        {
            if (tree == null) return false;
            float travelled = 0f;
            while (travelled < maxDist) {
                var hit = tree.Raycast(origin, dir, maxDist - travelled);
                if (hit.triangleIndex < 0) return false;
                if (geometry == null || (cullingMask & (1 << (FaceLayer(geometry, hit.triangleIndex) & 31))) != 0) return true;
                float step = hit.t + epsilon;
                origin += dir * step; travelled += step;
            }
            return false;
        }

        // The GameObject layer of a captured face: the renderer it came from.
        static int FaceLayer(RemeshSource geometry, int face)
        {
            if (geometry.vertexRenderer == null || geometry.rendererLayer == null) return 0;
            return geometry.rendererLayer[geometry.vertexRenderer[geometry.indices[face * 3]]];
        }

        // Unity's probe blending, per sample: a probe's weight is 1 inside its box and
        // falls to 0 across its blend distance outside it; the two highest-importance
        // probes with weight share the sample (second one takes what the first leaves),
        // and the environment reflection takes the rest ("Blend Probes and Skybox").
        void ProbeWeights(Vector3 world, out Probe first, out float firstWeight, out Probe second, out float secondWeight)
        {
            first = second = null; firstWeight = secondWeight = 0f;
            for (int i = 0; i < probes.Length; ++i) {
                var probe = probes[i];
                float weight = 1f;
                if (probe.bounded) {
                    var box = probe.bounds;
                    Vector3 outside = Vector3.Max(Vector3.zero, Vector3.Max(box.min - world, world - box.max));
                    float distance = outside.magnitude;
                    if (distance > 0f) weight = probe.blendDistance > 0f ? Mathf.Clamp01(1f - distance / probe.blendDistance) : 0f;
                    if (weight <= 0f) continue;
                }
                if (first == null || Before(probe, first)) { second = first; secondWeight = firstWeight; first = probe; firstWeight = weight; }
                else if (second == null || Before(probe, second)) { second = probe; secondWeight = weight; }
            }
        }

        // Unity orders candidates by importance, then by volume (the smaller box wins).
        static bool Before(Probe a, Probe b)
        {
            if (!Mathf.Approximately(a.importance, b.importance)) return a.importance > b.importance;
            float va = a.bounded ? a.bounds.size.x * a.bounds.size.y * a.bounds.size.z : float.MaxValue;
            float vb = b.bounded ? b.bounds.size.x * b.bounds.size.y * b.bounds.size.z : float.MaxValue;
            return va < vb;
        }

        const long OccluderTriangleBudget = 4_000_000;

        /// <summary>The scene's shadow casters outside the source's own BVH, read in world space, a renderer a step (main
        /// thread), for a snapshot made without them (sceneCasts off); ForSpace is for after the last step. Nearest to the
        /// source first, up to a triangle budget so a city block does not turn one bake into a scene-wide BVH build.</summary>
        internal IEnumerator<bool> SceneCasterSteps(GameObject root, bool rootCasts)
        {
            var casters = new List<Renderer>();
            foreach (bool step in RemeshSource.CollectSceneShadowCasterSteps(casters)) yield return step;
            if (casters.Count == 0) yield break;
            Bounds world = ComputeWorldBounds(root);
            // Only casters near the source take part: its bounds grown by twice their size
            // on every side. A tower three blocks away at a low sun is out of reach, and a
            // city scene no longer turns one bake into a scene-wide capture.
            Bounds reach = world; reach.Expand(world.size * 4f);
            var near = new List<(Renderer renderer, float distance)>();
            foreach (var renderer in casters) {
                yield return true;
                if (!renderer) continue;
                var bounds = renderer.bounds;
                if (renderer.transform.IsChildOf(root.transform) ? rootCasts : bounds.Intersects(reach))
                    near.Add((renderer, bounds.SqrDistance(world.center)));
            }
            near.Sort((a, b) => a.distance.CompareTo(b.distance));
            var read = new List<RemeshShadowCaster>(near.Count);
            var shown = new Dictionary<Mesh, RemeshShadowCaster>();
            long triangles = 0, cast = 0; int chosen = 0, skipped = 0;
            foreach (var (renderer, _) in near) {
                yield return true;
                long count = renderer ? TriangleCount(renderer) : -1;
                if (count < 0) continue;
                if (triangles + count > OccluderTriangleBudget) { ++skipped; continue; }
                triangles += count; ++chosen;
                var caster = RemeshShadowCaster.Read(renderer, Matrix4x4.identity, shown);
                if (caster == null) continue;
                read.Add(caster);
                cast += caster.Triangles;
            }
            // No occluder that can be read: the bake runs without scene shadows.
            if (read.Count == 0) yield break;
            occluders = new SceneShadows(read);
            occluderSummary = $"{chosen:N0} scene shadow caster(s) within reach, {cast:N0} triangles" +
                (skipped > 0 ? $" ({skipped:N0} farthest renderer(s) over the {OccluderTriangleBudget / 1_000_000}M-triangle budget left out)" : "");
        }

        // A renderer's triangles as its mesh counts them; -1 without a mesh.
        static long TriangleCount(Renderer renderer)
        {
            var mesh = RemeshSource.MeshOf(renderer);
            return mesh ? MeshFaces.TriangleCount(mesh) : -1;
        }

        static Vector2 EquirectUV(Vector3 dir)
        {
            float u = Mathf.Atan2(dir.z, dir.x) / (2f * Mathf.PI);
            if (u < 0f) u += 1f;
            float v = Mathf.Acos(Mathf.Clamp(dir.y, -1f, 1f)) / Mathf.PI;
            return new Vector2(u, v);
        }

        internal static Color SampleEquirect(Color[] pixels, int width, int height, Vector3 dir)
            => SampleBilinear(pixels, width, height, EquirectUV(dir));

        // clamp: lightmap regions are sub-rects of the atlas, so their edges clamp
        // (wrapping would read the far edge). Equirect maps wrap around the horizon only:
        // past the first row stands the pole, not the ground on the other side.
        static Color SampleBilinear(Color[] pixels, int width, int height, Vector2 uv, bool clamp = false)
        {
            if (pixels == null || pixels.Length == 0) return Color.black;
            float x = uv.x * width - 0.5f, y = uv.y * height - 0.5f;
            int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
            float fx = x - ix, fy = y - iy;
            Color At(int xx, int yy) => clamp
                ? pixels[Mathf.Clamp(yy, 0, height - 1) * width + Mathf.Clamp(xx, 0, width - 1)]
                : pixels[Mathf.Clamp(yy, 0, height - 1) * width + Wrap(xx, width)];
            Color Row(int yy) => Color.LerpUnclamped(At(ix, yy), At(ix + 1, yy), fx);
            return Color.LerpUnclamped(Row(iy), Row(iy + 1), fy);
        }

        static int Wrap(int v, int size) => v < 0 ? v + size : v >= size ? v - size : v;

        static Bounds ComputeWorldBounds(GameObject root) => MeshTransform.WorldBounds(root, new Bounds(root.transform.position, Vector3.one));

        // Cubemap → equirect readback through Hidden/MeshLab/RemeshBeautyEquirect
        // (directions in world axes, linear). lod samples the probe's own prefiltered
        // mip — the roughness blur the game samples. decode: the probe's HDR decode values,
        // which carry its intensity and undo its encoding, as unity_SpecCube0_HDR in the game.
        internal static Color[] ReadEquirect(Texture cube, Vector4 decode, int lod, int width, int height)
        {
            var shader = Shader.Find("Hidden/MeshLab/RemeshBeautyEquirect");
            if (!shader || !cube) return null;
            var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            try {
                material.SetFloat("_Lod", lod); material.SetVector("_Decode", decode);
                return GpuReadback.ReadColors(cube, width, height, material);
            }
            finally { Object.DestroyImmediate(material); }
        }

        // Seven-level equirectangular mip chain (256×128 halving down), mirroring the
        // prefiltered mip chain the game samples with its r(1.7−0.7r)·maxMip remap, where
        // maxMip is Unity's UNITY_SPECCUBE_LOD_STEPS, 6, whatever the probe's own size.
        internal const int ProbeMips = 7;

        // The reflection probes that can show on the model and the environment behind them, a level a step.
        IEnumerable<bool> ReflectionSteps(GameObject root)
        {
            // A model whose renderers are switched off has no bounds here: every probe is read for it.
            Bounds model = MeshTransform.WorldBounds(root, new Bounds(Vector3.zero, Vector3.one * float.MaxValue));
            var read = new List<Probe>();
            foreach (var rp in Object.FindObjectsByType<ReflectionProbe>(FindObjectsSortMode.None)) {
                if (!rp || !rp.enabled || !rp.gameObject.activeInHierarchy) continue;
                var texture = ShownTexture(rp, out Vector4 decode);
                float blend = Mathf.Max(0f, rp.blendDistance);
                if (texture == null || !Reaches(rp.bounds, blend, model)) continue;
                var probe = new Probe { bounds = rp.bounds, bounded = true, importance = rp.importance, worldPos = rp.transform.position,
                    boxMin = rp.bounds.min, boxMax = rp.bounds.max, boxProjection = rp.boxProjection, blendDistance = blend };
                foreach (bool step in LevelSteps(probe, texture, decode)) yield return step;
                if (probe.mipCount > 0) read.Add(probe);
            }
            probes = read.ToArray();
            // Outside every probe (and in each probe's blend band) the game falls back to
            // the environment reflection: the custom cubemap in Custom mode, else the
            // reflection Unity generated from the skybox.
            Texture environment = RenderSettings.defaultReflectionMode == DefaultReflectionMode.Custom
                ? RenderSettings.customReflectionTexture : ReflectionProbe.defaultTexture;
            var behind = new Probe();
            if (environment)
                foreach (bool step in LevelSteps(behind, environment, ReflectionProbe.defaultTextureHDRDecodeValues)) yield return step;
            fallbackProbe = behind.mipCount > 0 ? behind : null;
        }

        /// <summary>Whether a probe can weigh anything on the model (ProbeWeights): each one read costs a readback a level. The
        /// model's bounds count twice their size, as a skinned renderer's are not those of its pose.</summary>
        internal static bool Reaches(Bounds probe, float blendDistance, Bounds model)
        {
            probe.Expand(blendDistance * 2f);
            model.Expand(model.size);
            return probe.Intersects(model);
        }

        // What a probe shows, of its baked and its custom texture, with the values that decode it. A probe that shows neither
        // (a realtime one) stands for what was baked for it, plain, at its intensity: the values are of the texture it shows.
        static Texture ShownTexture(ReflectionProbe probe, out Vector4 decode)
        {
            var shown = probe.texture;
            bool kept = shown && (shown == probe.customBakedTexture || shown == probe.bakedTexture);
            decode = kept ? probe.textureHDRDecodeValues : new Vector4(probe.intensity, 1, 0, 0);
            if (kept) return shown;
            return probe.customBakedTexture ? probe.customBakedTexture : probe.bakedTexture;
        }

        static IEnumerable<bool> LevelSteps(Probe probe, Texture cube, Vector4 decode)
        {
            probe.mips = new Color[ProbeMips][]; probe.widths = new int[ProbeMips]; probe.heights = new int[ProbeMips];
            for (int lod = 0; lod < ProbeMips; ++lod) {
                int width = Mathf.Max(4, 256 >> lod), height = Mathf.Max(2, 128 >> lod);
                var read = ReadEquirect(cube, decode, lod, width, height);
                if (read == null) yield break;
                probe.mips[lod] = read; probe.widths[lod] = width; probe.heights[lod] = height;
                probe.mipCount = lod + 1;
                yield return true;
            }
        }

        // Lightmap readbacks are float (16 bytes per texel) and a scene lightmap can be
        // 8K or 16K, so only the REGION a renderer occupies (its scaleOffset rect, one
        // texel of padding) is read, and a region larger than this many texels is
        // downsampled to fit. 4M texels = 64 MiB per region.
        internal const int MaxLightmapPixels = 2048 * 2048;

        // Lightmap readback: the renderer's region of the lightmap blitted into a float
        // RT as linear light (Shaders/RemeshLightmapReadback). A texture imported as a
        // Lightmap holds the encoding of the active target (Project Settings, Lightmap
        // Encoding: none, RGBM or dLDR) and is decoded as the game's shaders decode it;
        // any other one (Bakery's plain 8-bit output, a float map) is light as it stands.
        // The optional direction texture needs no decode at all. The returned st maps uv2
        // into the region.
        internal static Lightmap ReadLightmap(Texture2D lightmap, Texture2D lightmapDir, Vector4 st)
        {
            var region = LightmapRegion(st, lightmap.width, lightmap.height, out Vector4 regionSt);
            var map = new Lightmap { st = regionSt };
            var blit = LightmapBlit();
            try {
                blit.SetFloat(LightProperty, LightIn(lightmap));
                map.pixels = ReadRegion(lightmap, region, blit, out map.width, out map.height);
                if (map.pixels == null) throw new InvalidOperationException(UnreadLightmap(lightmap.name));
                if (lightmapDir != null) {
                    blit.SetFloat(LightProperty, DirectionMap);
                    map.dirPixels = ReadRegion(lightmapDir, region, blit, out map.dirWidth, out map.dirHeight);
                    if (map.dirPixels == null) throw new InvalidOperationException(UnreadLightmap(lightmapDir.name));
                    map.hasDir = true;
                }
                return map;
            }
            finally { Object.DestroyImmediate(blit); }
        }

        /// <summary>
        /// As <see cref="ReadLightmap"/>, without waiting for the GPU: the region is on its way when this returns, and
        /// <paramref name="texels"/> says how much of the card's memory it holds until it is there. Main thread; needs
        /// asynchronous readback. The caller keeps <paramref name="blit"/> (<see cref="LightmapBlit"/>) while it asks.
        /// </summary>
        internal static Task<Lightmap> ReadLightmapAsync(Texture2D lightmap, Texture2D lightmapDir, Vector4 st, Material blit, out long texels)
        {
            var region = LightmapRegion(st, lightmap.width, lightmap.height, out Vector4 regionSt);
            var map = new Lightmap { st = regionSt, hasDir = lightmapDir != null };
            blit.SetFloat(LightProperty, LightIn(lightmap));
            var pixels = ReadRegionAsync(lightmap, region, blit, out map.width, out map.height);
            texels = (long)map.width * map.height;
            Task<Color[]> direction = null;
            if (map.hasDir) {
                blit.SetFloat(LightProperty, DirectionMap);
                direction = ReadRegionAsync(lightmapDir, region, blit, out map.dirWidth, out map.dirHeight);
                texels += (long)map.dirWidth * map.dirHeight;
            }
            return Arrived(map, pixels, direction, UnreadLightmap(lightmap.name));
        }

        static async Task<Lightmap> Arrived(Lightmap map, Task<Color[]> pixels, Task<Color[]> direction, string unread)
        {
            try { await (direction == null ? (Task)pixels : Task.WhenAll(pixels, direction)); }
            catch (InvalidOperationException e) { throw new InvalidOperationException(unread, e); }
            map.pixels = pixels.Result; map.dirPixels = direction?.Result;
            return map;
        }

        static string UnreadLightmap(string name) => "GPU readback of lightmap '" + name + "' failed.";

        // What the blit takes a map for (_Light).
        const string LightProperty = "_Light";
        const float DirectionMap = 0, PlainLight = 1, EncodedLight = 2;

        static float LightIn(Texture2D lightmap)
        {
            if (lightmap.format == TextureFormat.RGBAFloat || lightmap.format == TextureFormat.RGBAHalf) return PlainLight;
            return AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(lightmap)) is TextureImporter { textureType: TextureImporterType.Lightmap }
                ? EncodedLight : PlainLight;
        }

        /// <summary>The blit that takes a region out of a lightmap; whoever asks for it destroys it.</summary>
        internal static Material LightmapBlit()
        {
            var shader = Shader.Find("Hidden/MeshLab/RemeshLightmapReadback");
            if (!shader || !shader.isSupported) throw new InvalidOperationException("Remesh lightmap readback shader is unavailable.");
            return new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        }

        // The UV rect [x, y, x+width, y+height] of the lightmap that uv2 × st.xy + st.zw
        // covers, clamped to the texture and padded by one texel for bilinear reads,
        // plus the st that maps uv2 into that rect instead of the whole map.
        internal static Rect LightmapRegion(Vector4 st, int texWidth, int texHeight, out Vector4 regionSt)
        {
            float u0 = Mathf.Min(st.z, st.z + st.x), u1 = Mathf.Max(st.z, st.z + st.x);
            float v0 = Mathf.Min(st.w, st.w + st.y), v1 = Mathf.Max(st.w, st.w + st.y);
            float padU = 1f / Mathf.Max(1, texWidth), padV = 1f / Mathf.Max(1, texHeight);
            u0 = Mathf.Clamp01(u0 - padU); u1 = Mathf.Clamp01(u1 + padU);
            v0 = Mathf.Clamp01(v0 - padV); v1 = Mathf.Clamp01(v1 + padV);
            if (u1 - u0 < padU) { u0 = Mathf.Clamp01(u0 - padU); u1 = Mathf.Clamp01(u0 + 2 * padU); }
            if (v1 - v0 < padV) { v0 = Mathf.Clamp01(v0 - padV); v1 = Mathf.Clamp01(v0 + 2 * padV); }
            float w = u1 - u0, h = v1 - v0;
            regionSt = new Vector4(st.x / w, st.y / h, (st.z - u0) / w, (st.w - v0) / h);
            return new Rect(u0, v0, w, h);
        }

        // Region size in texels, downsampled uniformly when it exceeds MaxLightmapPixels.
        static void RegionSize(Rect region, int texWidth, int texHeight, out int width, out int height)
        {
            width = Mathf.Max(1, Mathf.CeilToInt(region.width * texWidth));
            height = Mathf.Max(1, Mathf.CeilToInt(region.height * texHeight));
            long pixels = (long)width * height;
            if (pixels > MaxLightmapPixels) {
                float scale = Mathf.Sqrt(MaxLightmapPixels / (float)pixels);
                width = Mathf.Max(1, Mathf.FloorToInt(width * scale));
                height = Mathf.Max(1, Mathf.FloorToInt(height * scale));
            }
        }

        static Color[] ReadRegion(Texture2D texture, Rect region, Material blit, out int width, out int height)
        {
            RegionSize(region, texture.width, texture.height, out width, out height);
            blit.SetVector("_Region", new Vector4(region.width, region.height, region.x, region.y));
            return GpuReadback.ReadColors(texture, width, height, blit);
        }

        static Task<Color[]> ReadRegionAsync(Texture2D texture, Rect region, Material blit, out int width, out int height)
        {
            RegionSize(region, texture.width, texture.height, out width, out height);
            blit.SetVector("_Region", new Vector4(region.width, region.height, region.x, region.y));
            return GpuReadback.ReadColorsAsync(texture, width, height, blit);
        }
    }
}
