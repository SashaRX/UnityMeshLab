using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    // A dump of what the open scene's bake holds and what can be seen round its probes, for experiments with placement cues
    // away from the project: the baked light probes' SH with the open sky, the sun, the albedo and the baked lamps round each,
    // the reflection probes with the mean of their baked cubemaps, the materials' albedo, the lights, the moving objects'
    // probes. Reads only: nothing in the scene or the assets changes. Written as tab-separated files under Logs/.
    internal static class ProbeLightDebug
    {
        internal const string MenuPath = "Tools/Mesh Lab/Diagnostics/Light Probes — Export Light Debug";
        // Directions round each probe: a Fibonacci sphere.
        internal const int Rays = 160;
        // How far a ray looks for a surface, and for the sun. The render geometry is read over the box that holds every such
        // ray from the baked probes (Reach), so a ray that leaves it has nothing in its way.
        internal const float RayLength = 300f;
        internal const float SunLength = 1000f;
        // When the geometry in that box is past the snapshot's limit, both lengths are halved, down to this.
        internal const float MinReach = 50f;
        // A cubemap's faces are read at this size.
        private const int FaceSize = 32;

        [MenuItem(MenuPath)]
        private static void ExportFromMenu()
        {
            var scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || string.IsNullOrEmpty(scene.path))
            {
                UiDialogs.Ask("Export Light Debug", "Open a saved scene first.", "OK");
                return;
            }
            string folder = Path.Combine("Logs", "MeshLabLightDebug", $"{scene.name}_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}");
            if (UiJob.BusyReason is string busy)
            {
                UiDialogs.Ask("Export Light Debug", busy, "OK");
                return;
            }
            string summary = null;
            new UiJob("Export Light Debug")
                .InSlices("Exporting", () => Invariant(Exporting(scene, folder, null, written => summary = written)))
                .Then((outcome, error) =>
                {
                    if (summary == null)
                    {
                        if (error != null) UvtLog.Error("Light debug export failed: " + error.Message);
                        else UvtLog.Info($"Light debug export not finished ({outcome}).");
                        return;
                    }
                    Debug.Log($"Mesh Lab: light debug written to {Path.GetFullPath(folder)}\n{summary}");
                    if (!Application.isBatchMode)
                        EditorUtility.RevealInFinder(Path.Combine(folder, "summary.txt"));
                })
                .Start();
        }

        // Writes the dump of a scene into folder and returns the summary. progress: the step and its share done; true cancels.
        internal static string Export(Scene scene, string folder, Func<string, float, bool> progress = null)
        {
            string step = "", summary = null;
            using (var export = Invariant(Exporting(scene, folder, named => step = named, written => summary = written)))
                while (export.MoveNext())
                    if (progress != null && progress(step, export.Current))
                        throw new OperationCanceledException();
            return summary;
        }

        // A step's work runs under the invariant culture (the numbers in the files), the editor's between the steps.
        internal static IEnumerator<float> Invariant(IEnumerator<float> steps)
        {
            var thread = Thread.CurrentThread;
            var culture = thread.CurrentCulture;
            try
            {
                while (true)
                {
                    thread.CurrentCulture = CultureInfo.InvariantCulture;
                    bool more;
                    try { more = steps.MoveNext(); }
                    finally { thread.CurrentCulture = culture; }
                    if (!more) yield break;
                    yield return steps.Current;
                }
            }
            finally
            {
                thread.CurrentCulture = CultureInfo.InvariantCulture;
                try { steps.Dispose(); }
                finally { thread.CurrentCulture = culture; }
            }
        }

        // The export in steps of a job: stepped names each step, done takes the summary at the end.
        static IEnumerator<float> Exporting(Scene scene, string folder, Action<string> stepped, Action<string> done)
        {
            var temporary = new List<UnityEngine.Object>();
            try
            {
                Directory.CreateDirectory(folder);
                var summary = new StringBuilder();
                summary.AppendLine($"scene {scene.path}");
                summary.AppendLine($"unity {Application.unityVersion}, render pipeline {GraphicsSettings.currentRenderPipeline?.name ?? "built-in"}, graphics {SystemInfo.graphicsDeviceType}");
                summary.AppendLine($"mixed lighting: {MixedMode()}");
                var rules = ProbeSceneRules.Project.ForScene(scene);
                var roots = scene.GetRootGameObjects();

                { stepped?.Invoke("lights"); yield return 0f; }
                var lights = roots.SelectMany(root => root.GetComponentsInChildren<Light>(false)).Where(light => light.isActiveAndEnabled).ToList();
                var sun = RenderSettings.sun != null ? RenderSettings.sun
                    : lights.Where(light => light.type == LightType.Directional).OrderByDescending(light => light.intensity).FirstOrDefault();
                var toSun = sun != null ? -sun.transform.forward : Vector3.up;
                var lamps = lights.Where(light => (light.type == LightType.Point || light.type == LightType.Spot) && light.lightmapBakeType != LightmapBakeType.Realtime).ToList();
                var lightRows = new StringBuilder("path\ttype\tbake\tintensity\tr\tg\tb\trange\tspot_angle\tx\ty\tz\tdx\tdy\tdz\tshadows\tbounce\n");
                foreach (var light in lights)
                {
                    var at = light.transform.position;
                    var forward = light.transform.forward;
                    var colour = light.color;
                    lightRows.Append($"{ProbeSceneCapture.PathOf(light.transform)}\t{light.type}\t{light.lightmapBakeType}\t{light.intensity:F3}\t{colour.r:F3}\t{colour.g:F3}\t{colour.b:F3}\t");
                    lightRows.Append($"{light.range:F2}\t{light.spotAngle:F1}\t{at.x:F3}\t{at.y:F3}\t{at.z:F3}\t{forward.x:F3}\t{forward.y:F3}\t{forward.z:F3}\t{light.shadows}\t{light.bounceIntensity:F2}\n");
                }
                File.WriteAllText(Path.Combine(folder, "lights.tsv"), lightRows.ToString());
                summary.AppendLine($"lights on: {lights.Count}; sun {(sun != null ? ProbeSceneCapture.PathOf(sun.transform) + " " + sun.lightmapBakeType : "none")}; "
                    + "point and spot in the bake: " + string.Join(", ", lamps.GroupBy(light => light.type + " " + light.lightmapBakeType).Select(group => $"{group.Key} {group.Count()}")));

                { stepped?.Invoke("reflection probes"); yield return .05f; }
                var reflection = roots.SelectMany(root => root.GetComponentsInChildren<ReflectionProbe>(false)).Where(probe => probe.isActiveAndEnabled).ToList();
                var reflectionRows = new StringBuilder("index\tpath\tmode\tcx\tcy\tcz\tsx\tsy\tsz\timportance\tblend\tbox_projection\tintensity\ttexture\tmean\tr\tg\tb\t+x\t-x\t+y\t-y\t+z\t-z\n");
                int read = 0;
                for (int i = 0; i < reflection.Count; i++)
                {
                    var probe = reflection[i];
                    var box = probe.bounds;
                    var texture = probe.mode == ReflectionProbeMode.Custom ? probe.customBakedTexture : probe.bakedTexture;
                    string where = texture != null ? AssetDatabase.GetAssetPath(texture) : "";
                    var faces = texture != null ? CubemapFaces(texture, temporary) : null;
                    reflectionRows.Append($"{i}\t{ProbeSceneCapture.PathOf(probe.transform)}\t{probe.mode}\t{box.center.x:F3}\t{box.center.y:F3}\t{box.center.z:F3}\t{box.size.x:F3}\t{box.size.y:F3}\t{box.size.z:F3}\t");
                    reflectionRows.Append($"{probe.importance}\t{probe.blendDistance:F2}\t{probe.boxProjection}\t{probe.intensity:F3}\t{(texture == null ? "none" : where.Length > 0 ? where : texture.name)}\t");
                    if (faces == null)
                        reflectionRows.Append("\t\t\t\t\t\t\t\t\t\n");
                    else
                    {
                        read++;
                        var mean = faces.Aggregate(Color.clear, (sum, face) => sum + face) / 6f;
                        reflectionRows.Append($"{Luma(mean):F5}\t{mean.r:F5}\t{mean.g:F5}\t{mean.b:F5}\t{string.Join("\t", faces.Select(face => Luma(face).ToString("F5")))}\n");
                    }
                }
                File.WriteAllText(Path.Combine(folder, "reflection_probes.tsv"), reflectionRows.ToString());
                summary.AppendLine($"reflection probes on: {reflection.Count}, their baked cubemaps read: {read}");

                { stepped?.Invoke("the scene's probe groups"); yield return .1f; }
                var groups = roots.SelectMany(root => root.GetComponentsInChildren<LightProbeGroup>(false)).ToList();
                var placed = new StringBuilder("x\ty\tz\tgroup\n");
                int placedCount = 0;
                foreach (var group in groups)
                    foreach (var local in group.probePositions)
                    {
                        var at = group.transform.TransformPoint(local);
                        placed.Append($"{at.x:F3}\t{at.y:F3}\t{at.z:F3}\t{ProbeSceneCapture.PathOf(group.transform)}\n");
                        placedCount++;
                    }
                File.WriteAllText(Path.Combine(folder, "scene_probes.tsv"), placed.ToString());

                { stepped?.Invoke("moving objects"); yield return .12f; }
                var skipped = new List<string>();
                var centres = ProbeMovingCentres.Find(scene, rules, new ProbeCandidateSettings().MinSpacing, skipped);
                var zones = ProbeSceneCapture.Zones(scene, rules);
                string ZoneOf(Vector3 at) => zones.Where(zone => zone.Value.Contains(at)).OrderBy(zone => zone.Value.size.sqrMagnitude).Select(zone => zone.Key).FirstOrDefault() ?? "";
                var solid = ProbeRun.ColliderTest(scene);
                var moving = new StringBuilder("name\tside\tx\ty\tz\tzone\tin_collider\n");
                foreach (var centre in centres)
                    moving.Append($"{centre.name}\t{(centre.side ? 1 : 0)}\t{centre.position.x:F3}\t{centre.position.y:F3}\t{centre.position.z:F3}\t{ZoneOf(centre.position)}\t{(solid(centre.position) ? 1 : 0)}\n");
                foreach (string why in skipped)
                    moving.Append($"# skipped: {why}\n");
                File.WriteAllText(Path.Combine(folder, "moving.tsv"), moving.ToString());
                summary.AppendLine($"Probe at Centre ({string.Join("; ", rules.centreComponents ?? new List<string>())}): {centres.Count} probes, {centres.Count(centre => centre.side)} of them at leaves' sides; skipped {skipped.Count}");

                var baked = LightmapSettings.lightProbes;
                var positions = baked != null ? baked.positions : new Vector3[0];
                var sh = baked != null ? baked.bakedProbes : new SphericalHarmonicsL2[0];
                summary.AppendLine($"probes: {placedCount} in the scene's {groups.Count} groups, {positions.Length} baked"
                    + (placedCount == positions.Length ? "" : " (the bake is of another layout)"));
                if (positions.Length == 0)
                {
                    File.WriteAllText(Path.Combine(folder, "summary.txt"), summary.ToString());
                    done(summary.ToString());
                    yield break;
                }

                { stepped?.Invoke("render geometry round the baked probes"); yield return .15f; }
                var probesBox = new Bounds(positions[0], Vector3.zero);
                foreach (var at in positions)
                    probesBox.Encapsulate(at);
                float rayLength = 0f, sunLength = 0f;
                var region = default(Bounds);
                ProbeGeometrySnapshot snapshot = null;
                using (var capture = CaptureReach(scene, rules, probesBox, toSun, read => (snapshot, region, rayLength, sunLength) = read))
                    while (capture.MoveNext())
                        yield return .15f;
                stepped?.Invoke("the rays' index");
                yield return .17f;
                ProbeGeometryIndex index = null;
                using (var wait = UiJob.Wait("The rays' index", token => new ProbeGeometryIndex(snapshot.BuildTriangles(token), token), built => index = built, .17f))
                    while (wait.MoveNext())
                        yield return wait.Current;
                var sources = snapshot.Sources;
                // What the bake sees: a moving object (no Contribute GI) and glass are not in its way; the sun's and the lamps'
                // light also passes what casts no shadows.
                var inTheBake = new ProbeSourceFilter(source => !sources[source].moves && !sources[source].transparent);
                var shades = new ProbeSourceFilter(source => inTheBake.Accepts(source) && sources[source].castsShadows);
                summary.AppendLine($"rays: {Rays} round each probe, {rayLength:F0} m; sun ray {sunLength:F0} m; render geometry read over "
                    + $"{region.size.x:F0} x {region.size.y:F0} x {region.size.z:F0} m, which holds every ray"
                    + (rayLength < RayLength || sunLength < SunLength ? " (shortened: the geometry for the full lengths is past the snapshot's limit)" : ""));
                var albedo = new Dictionary<Material, float>();
                int unreadable = 0;
                var materialRows = new StringBuilder("material\tshader\tcolour_r\tcolour_g\tcolour_b\ttexture\ttexture_r\ttexture_g\ttexture_b\talpha_weighted\talbedo\n");
                float AlbedoOf(int source)
                {
                    var material = sources[source].material;
                    if (material == null)
                        return -1f;
                    if (albedo.TryGetValue(material, out float known))
                        return known;
                    var read = ReadAlbedo(material, temporary);
                    if (read.unreadable)
                        unreadable++;
                    var texture = read.textureMean;
                    materialRows.Append($"{material.name}\t{(material.shader != null ? material.shader.name : "none")}\t{read.colour.r:F4}\t{read.colour.g:F4}\t{read.colour.b:F4}\t");
                    materialRows.Append($"{(read.map != null ? read.map.name : "none")}\t{texture.r:F4}\t{texture.g:F4}\t{texture.b:F4}\t{(read.alphaWeighted ? 1 : 0)}\t{read.albedo:F4}\n");
                    return albedo[material] = read.albedo;
                }
                float LampLight(Vector3 at, bool baked2, bool seen)
                {
                    float sum = 0f;
                    foreach (var lamp in lamps)
                    {
                        if ((lamp.lightmapBakeType == LightmapBakeType.Baked) != baked2)
                            continue;
                        var to = lamp.transform.position - at;
                        float distance = to.magnitude;
                        if (distance > lamp.range || distance < 1e-3f)
                            continue;
                        if (lamp.type == LightType.Spot && Vector3.Angle(lamp.transform.forward, -to) > lamp.spotAngle * .5f)
                            continue;
                        if (seen && index.Ray(at, to / distance, distance - .05f, out _, shades))
                            continue;
                        float fall = 1f - Mathf.Clamp01(distance / lamp.range);
                        sum += lamp.intensity * Luma(lamp.color) * fall * fall / (1f + distance * distance);
                    }
                    return sum;
                }
                int ReflectionAt(Vector3 at)
                {
                    int best = -1;
                    for (int i = 0; i < reflection.Count; i++)
                        if (reflection[i].bounds.Contains(at) && (best < 0 || reflection[i].importance > reflection[best].importance
                            || reflection[i].importance == reflection[best].importance && reflection[i].bounds.size.sqrMagnitude < reflection[best].bounds.size.sqrMagnitude))
                            best = i;
                    return best;
                }
                var directions = MeshGeometry.SphereDirections(Rays);

                var rows = new StringBuilder("x\ty\tz\tl0\tr\tg\tb\tl1\tsky\tsun\talbedo\talbedo_down\talbedo_up\thits\tdistance\t"
                    + "lamps_baked_seen\tlamps_baked_near\tlamps_mixed_seen\tlamps_mixed_near\treflection\tzone\n");
                for (int p = 0; p < positions.Length; p++)
                {
                    if ((p & 31) == 0)
                        { stepped?.Invoke($"baked probes {p} of {positions.Length}"); yield return .2f + .8f * p / positions.Length; }
                    var at = positions[p];
                    float skyOpen = 0f, skyAll = 0f, albedoSum = 0f, albedoCount = 0f, downSum = 0f, downCount = 0f, upSum = 0f, upCount = 0f, distance = 0f;
                    int hits = 0;
                    foreach (var direction in directions)
                    {
                        bool hit = index.Ray(at, direction, rayLength, out var surface, inTheBake);
                        if (direction.y > 0f)
                        {
                            skyAll += direction.y;
                            if (!hit)
                                skyOpen += direction.y;
                        }
                        if (!hit)
                            continue;
                        hits++;
                        distance += surface.distance;
                        float value = AlbedoOf(surface.source);
                        if (value < 0f)
                            continue;
                        albedoSum += value;
                        albedoCount++;
                        if (direction.y < -.2f) { downSum += value; downCount++; }
                        else if (direction.y > .2f) { upSum += value; upCount++; }
                    }
                    bool sunSeen = sun != null && !index.Ray(at, toSun, sunLength, out _, shades);
                    var coefficients = sh[p];
                    float l0 = (coefficients[0, 0] + coefficients[1, 0] + coefficients[2, 0]) / 3f;
                    float l1 = 0f;
                    for (int channel = 0; channel < 3; channel++)
                        l1 += Mathf.Sqrt(coefficients[channel, 1] * coefficients[channel, 1] + coefficients[channel, 2] * coefficients[channel, 2] + coefficients[channel, 3] * coefficients[channel, 3]) / 3f;
                    rows.Append($"{at.x:F3}\t{at.y:F3}\t{at.z:F3}\t{l0:F5}\t{coefficients[0, 0]:F5}\t{coefficients[1, 0]:F5}\t{coefficients[2, 0]:F5}\t{l1:F5}\t");
                    rows.Append($"{(skyAll > 0f ? skyOpen / skyAll : 0f):F4}\t{(sunSeen ? 1 : 0)}\t{(albedoCount > 0 ? albedoSum / albedoCount : -1f):F4}\t");
                    rows.Append($"{(downCount > 0 ? downSum / downCount : -1f):F4}\t{(upCount > 0 ? upSum / upCount : -1f):F4}\t{hits}\t{(hits > 0 ? distance / hits : -1f):F2}\t");
                    rows.Append($"{LampLight(at, true, true):F4}\t{LampLight(at, true, false):F4}\t{LampLight(at, false, true):F4}\t{LampLight(at, false, false):F4}\t{ReflectionAt(at)}\t{ZoneOf(at)}\n");
                }
                File.WriteAllText(Path.Combine(folder, "baked_probes.tsv"), rows.ToString());
                File.WriteAllText(Path.Combine(folder, "materials.tsv"), materialRows.ToString());
                int withMaterial = sources.Count(source => source.material != null);
                summary.AppendLine($"render geometry: {sources.Count} sources, {withMaterial} with a material, {albedo.Count} materials met by the rays, "
                    + $"{unreadable} with a texture that could not be read and {albedo.Values.Count(value => value < 0f) - unreadable} with an all-transparent clipped one (albedo -1), "
                    + $"{albedo.Values.Count(value => value >= .99f)} white (a shader or texture that did not load reads as white)");
                File.WriteAllText(Path.Combine(folder, "summary.txt"), summary.ToString());
                done(summary.ToString());
            }
            finally
            {
                foreach (var created in temporary)
                {
                    if (created is RenderTexture texture)
                        texture.Release();
                    UnityEngine.Object.DestroyImmediate(created);
                }
            }
        }

        private static float Luma(Color colour) => .2126f * colour.r + .7152f * colour.g + .0722f * colour.b;

        private static string MixedMode()
        {
            try
            {
                var settings = Lightmapping.lightingSettings;
                return $"{settings.mixedBakeMode}, lightmapper {settings.lightmapper}, baked GI {settings.bakedGI}";
            }
            catch (Exception)
            {
                return "no Lighting Settings asset";
            }
        }

        // The render geometry over the box that holds every ray from the probes, the lengths halved while it is past the
        // snapshot's limit: to take, with the box and the lengths. In steps, each a slice of a frame.
        private static IEnumerator<float> CaptureReach(Scene scene, ProbeSceneRules rules, Bounds probes, Vector3 toSun,
            Action<(ProbeGeometrySnapshot snapshot, Bounds region, float rayLength, float sunLength)> take)
        {
            var slice = System.Diagnostics.Stopwatch.StartNew();
            bool Due() => slice.Elapsed.TotalSeconds >= UiJob.SliceSeconds;
            ProbeSceneObjects objects = null;
            using (var walk = ProbeSceneObjects.ReadSteps(scene, Due, read => objects = read))
                while (walk.MoveNext())
                {
                    yield return 0f;
                    slice.Restart();
                }
            float rayLength = RayLength, sunLength = SunLength;
            ProbeGeometrySnapshot snapshot = null;
            while (snapshot == null)
            {
                var region = Reach(probes, toSun, rayLength, sunLength);
                using (var capture = ProbeSceneCapture.CaptureSteps(objects, region, rules, 0f, Due, read => snapshot = read))
                    while (MoreFits(capture, rayLength > MinReach || sunLength > MinReach))
                    {
                        yield return 0f;
                        slice.Restart();
                    }
                if (snapshot != null)
                {
                    take((snapshot, region, rayLength, sunLength));
                    yield break;
                }
                rayLength = Mathf.Max(MinReach, rayLength * .5f);
                sunLength = Mathf.Max(MinReach, sunLength * .5f);
            }
        }

        // The next step of a capture; false when it is over, and when its geometry is past the snapshot's limit and may still
        // be read over less (shorter): nothing was taken then.
        private static bool MoreFits(IEnumerator<float> capture, bool shorter)
        {
            try
            {
                return capture.MoveNext();
            }
            catch (ProbeSnapshotTooLargeException) when (shorter)
            {
                return false;
            }
        }

        // The box that holds every ray from the probes: rayLength each way round their box, sunLength towards the sun.
        internal static Bounds Reach(Bounds probes, Vector3 toSun, float rayLength, float sunLength)
        {
            var region = probes;
            region.Expand(rayLength * 2f);
            var sunward = probes;
            sunward.center += toSun.normalized * sunLength;
            region.Encapsulate(sunward);
            return region;
        }

        internal struct AlbedoRead
        {
            public Color colour, textureMean;
            public Texture map;
            public bool alphaWeighted;
            // The texture could not be read.
            public bool unreadable;
            // -1: the texture could not be read, or an alpha-clipped one is transparent all over (nothing of it is drawn).
            public float albedo;
        }

        // A material's albedo: the luminance of its base colour times its base texture's mean colour, channel by channel. Both
        // are linear in a project in linear colour space (the colour is stored as sRGB, the texture is sampled to linear); an
        // alpha-clipped material's texture is weighted by its alpha, so the holes of a leaf card do not count.
        internal static AlbedoRead ReadAlbedo(Material material, List<UnityEngine.Object> temporary)
        {
            var read = new AlbedoRead { colour = BaseColour(material), textureMean = Color.white, map = BaseMap(material), alphaWeighted = AlphaClipped(material) };
            if (QualitySettings.activeColorSpace == ColorSpace.Linear)
                read.colour = read.colour.linear;
            if (read.map != null)
            {
                var (mean, unreadable) = TextureMean(read.map, read.alphaWeighted, temporary);
                read.unreadable = unreadable;
                if (mean == null)
                {
                    read.albedo = -1f;
                    return read;
                }
                read.textureMean = mean.Value;
            }
            read.albedo = Mathf.Clamp01(Luma(new Color(read.colour.r * read.textureMean.r, read.colour.g * read.textureMean.g, read.colour.b * read.textureMean.b)));
            return read;
        }

        private static Color BaseColour(Material material)
        {
            if (material.HasProperty("_BaseColor"))
                return material.GetColor("_BaseColor");
            return material.HasProperty("_Color") ? material.GetColor("_Color") : Color.white;
        }

        private static Texture BaseMap(Material material)
        {
            var map = material.HasProperty("_BaseMap") ? material.GetTexture("_BaseMap") : null;
            if (map == null && material.HasProperty("_MainTex"))
                map = material.GetTexture("_MainTex");
            return map;
        }

        private static bool AlphaClipped(Material material) =>
            material.IsKeywordEnabled("_ALPHATEST_ON") || (material.HasProperty("_AlphaClip") && material.GetFloat("_AlphaClip") > .5f);

        // The mean colour of a 2D texture drawn into a 64 px target (its mips average the rest): works for textures that are
        // not readable or compressed. Weighted by alpha when asked; no mean when it cannot be read (unreadable) or, weighted,
        // is transparent all over.
        private static (Color? mean, bool unreadable) TextureMean(Texture texture, bool weighByAlpha, List<UnityEngine.Object> temporary)
        {
            if (texture.dimension != TextureDimension.Tex2D)
                return (null, true);
            var target = RenderTexture.GetTemporary(64, 64, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var read = new Texture2D(64, 64, TextureFormat.RGBA32, false, true);
            temporary.Add(read);
            var previous = RenderTexture.active;
            try
            {
                Graphics.Blit(texture, target);
                RenderTexture.active = target;
                read.ReadPixels(new Rect(0, 0, 64, 64), 0, 0);
                float r = 0f, g = 0f, b = 0f, weight = 0f;
                foreach (var pixel in read.GetPixels())
                {
                    float w = weighByAlpha ? pixel.a : 1f;
                    r += pixel.r * w;
                    g += pixel.g * w;
                    b += pixel.b * w;
                    weight += w;
                }
                return (weight > 0f ? new Color(r / weight, g / weight, b / weight, 1f) : (Color?)null, false);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Mesh Lab: {texture.name} could not be read for its albedo: {e.Message}");
                return (null, true);
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
            }
        }

        // The mean colour of each face of a cubemap (+x, -x, +y, -y, +z, -z), converted into a small HDR cube first; null when
        // the texture is no cubemap or cannot be converted.
        internal static Color[] CubemapFaces(Texture texture, List<UnityEngine.Object> temporary)
        {
            if (texture.dimension != TextureDimension.Cube)
                return null;
            // ConvertTexture writes into a texture, not a render target; the faces are copied from it to one to be read.
            var cube = new Cubemap(FaceSize, TextureFormat.RGBAHalf, false);
            var face = new RenderTexture(FaceSize, FaceSize, 0, RenderTextureFormat.ARGBHalf);
            var read = new Texture2D(FaceSize, FaceSize, TextureFormat.RGBAHalf, false, true);
            temporary.Add(cube);
            temporary.Add(face);
            temporary.Add(read);
            var previous = RenderTexture.active;
            try
            {
                face.Create();
                if (!Graphics.ConvertTexture(texture, cube))
                {
                    Debug.LogWarning($"Mesh Lab: {texture.name} could not be converted to read its faces.");
                    return null;
                }
                var faces = new Color[6];
                for (int side = 0; side < 6; side++)
                {
                    Graphics.CopyTexture(cube, side, 0, face, 0, 0);
                    RenderTexture.active = face;
                    read.ReadPixels(new Rect(0, 0, FaceSize, FaceSize), 0, 0);
                    var pixels = read.GetPixels();
                    var sum = Color.clear;
                    foreach (var pixel in pixels)
                        sum += pixel;
                    faces[side] = sum / pixels.Length;
                }
                return faces;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Mesh Lab: the faces of {texture.name} could not be read: {e.Message}");
                return null;
            }
            finally
            {
                RenderTexture.active = previous;
            }
        }
    }
}
