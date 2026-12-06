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

namespace SashaRX.UnityMeshLab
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
        // How far a ray looks for a surface, and for the sun.
        internal const float RayLength = 300f;
        internal const float SunLength = 1000f;
        // The render geometry read round the baked probes this far past them.
        internal const float Margin = 50f;
        // A cubemap's faces are read at this size.
        private const int FaceSize = 32;

        [MenuItem(MenuPath)]
        private static void ExportFromMenu()
        {
            var scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || string.IsNullOrEmpty(scene.path))
            {
                EditorUtility.DisplayDialog("Export Light Debug", "Open a saved scene first.", "OK");
                return;
            }
            string folder = Path.Combine("Logs", "MeshLabLightDebug", $"{scene.name}_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}");
            try
            {
                string summary = Export(scene, folder, (step, share) => EditorUtility.DisplayCancelableProgressBar("Export Light Debug", step, share));
                Debug.Log($"Mesh Lab: light debug written to {Path.GetFullPath(folder)}\n{summary}");
                if (!Application.isBatchMode)
                    EditorUtility.RevealInFinder(Path.Combine(folder, "summary.txt"));
            }
            catch (OperationCanceledException)
            {
                Debug.Log("Mesh Lab: light debug export cancelled.");
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        // Writes the dump of a scene into folder and returns the summary. progress: the step and its share done; true cancels.
        internal static string Export(Scene scene, string folder, Func<string, float, bool> progress = null)
        {
            var culture = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            var temporary = new List<UnityEngine.Object>();
            try
            {
                Directory.CreateDirectory(folder);
                void Step(string step, float share)
                {
                    if (progress != null && progress(step, share))
                        throw new OperationCanceledException();
                }
                var summary = new StringBuilder();
                summary.AppendLine($"scene {scene.path}");
                summary.AppendLine($"unity {Application.unityVersion}, render pipeline {GraphicsSettings.currentRenderPipeline?.name ?? "built-in"}, graphics {SystemInfo.graphicsDeviceType}");
                summary.AppendLine($"mixed lighting: {MixedMode()}");
                var rules = (MeshLabProjectSettings.Instance.probeScene ?? new ProbeSceneRules()).ForScene(scene);
                var roots = scene.GetRootGameObjects();

                Step("lights", 0f);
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

                Step("reflection probes", .05f);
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

                Step("the scene's probe groups", .1f);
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

                Step("moving objects", .12f);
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
                    return summary.ToString();
                }

                Step("render geometry round the baked probes", .15f);
                var region = new Bounds(positions[0], Vector3.zero);
                foreach (var at in positions)
                    region.Encapsulate(at);
                region.Expand(Margin * 2f);
                var snapshot = ProbeSceneCapture.Capture(scene, region, rules);
                var index = new ProbeGeometryIndex(snapshot.BuildTriangles(CancellationToken.None), CancellationToken.None);
                var materials = SourceMaterials(scene, snapshot.Sources);
                var albedo = new Dictionary<Material, float>();
                var materialRows = new StringBuilder("material\tshader\tcolour\ttexture\ttexture_mean\talbedo\n");
                float AlbedoOf(int source)
                {
                    var material = source >= 0 && source < materials.Length ? materials[source] : null;
                    if (material == null)
                        return -1f;
                    if (albedo.TryGetValue(material, out float known))
                        return known;
                    var colour = material.HasProperty("_BaseColor") ? material.GetColor("_BaseColor") : material.HasProperty("_Color") ? material.GetColor("_Color") : Color.white;
                    var map = material.HasProperty("_BaseMap") ? material.GetTexture("_BaseMap") : material.HasProperty("_MainTex") ? material.GetTexture("_MainTex") : null;
                    float mean = map != null ? TextureMean(map, temporary) : 1f;
                    float value = Mathf.Clamp01(Luma(colour) * Mathf.Max(mean, 0f));
                    materialRows.Append($"{material.name}\t{material.shader.name}\t{Luma(colour):F4}\t{(map != null ? map.name : "none")}\t{mean:F4}\t{value:F4}\n");
                    return albedo[material] = value;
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
                        if (seen && index.Ray(at, to / distance, distance - .05f, out _))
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
                var directions = new Vector3[Rays];
                for (int i = 0; i < Rays; i++)
                {
                    float y = 1f - (i + .5f) * 2f / Rays, radius = Mathf.Sqrt(1f - y * y), phi = i * Mathf.PI * (3f - Mathf.Sqrt(5f));
                    directions[i] = new Vector3(Mathf.Cos(phi) * radius, y, Mathf.Sin(phi) * radius);
                }

                var rows = new StringBuilder("x\ty\tz\tl0\tr\tg\tb\tl1\tsky\tsun\talbedo\talbedo_down\talbedo_up\thits\tdistance\t"
                    + "lamps_baked_seen\tlamps_baked_near\tlamps_mixed_seen\tlamps_mixed_near\treflection\tzone\n");
                for (int p = 0; p < positions.Length; p++)
                {
                    if ((p & 255) == 0)
                        Step($"baked probes {p} of {positions.Length}", .2f + .8f * p / positions.Length);
                    var at = positions[p];
                    float skyOpen = 0f, skyAll = 0f, albedoSum = 0f, albedoCount = 0f, downSum = 0f, downCount = 0f, upSum = 0f, upCount = 0f, distance = 0f;
                    int hits = 0;
                    foreach (var direction in directions)
                    {
                        bool hit = index.Ray(at, direction, RayLength, out var surface);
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
                    bool sunSeen = sun != null && !index.Ray(at, toSun, SunLength, out _);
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
                int withMaterial = materials.Count(material => material != null);
                summary.AppendLine($"render geometry: {snapshot.Sources.Count} sources, {withMaterial} with a material, {albedo.Count} materials read "
                    + $"({albedo.Values.Count(value => value >= .99f)} white: a shader or texture that did not load reads as white)");
                File.WriteAllText(Path.Combine(folder, "summary.txt"), summary.ToString());
                return summary.ToString();
            }
            finally
            {
                foreach (var created in temporary)
                {
                    if (created is RenderTexture texture)
                        texture.Release();
                    UnityEngine.Object.DestroyImmediate(created);
                }
                Thread.CurrentThread.CurrentCulture = culture;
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

        // The material of each render-geometry source: its renderer by path, the source's place among that renderer's
        // submeshes (a renderer's sources are added in submesh order). Two renderers of one path share the first's materials.
        private static Material[] SourceMaterials(Scene scene, IReadOnlyList<ProbeGeometrySource> sources)
        {
            var byPath = new Dictionary<string, Renderer>();
            foreach (var renderer in scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Renderer>(false)))
            {
                string path = ProbeSceneCapture.PathOf(renderer.transform);
                if (!byPath.ContainsKey(path))
                    byPath[path] = renderer;
            }
            var materials = new Material[sources.Count];
            for (int i = 0, submesh = 0; i < sources.Count; i++)
            {
                submesh = i > 0 && sources[i - 1].path == sources[i].path ? submesh + 1 : 0;
                if (byPath.TryGetValue(sources[i].path, out var renderer))
                {
                    var shared = renderer.sharedMaterials;
                    if (submesh < shared.Length)
                        materials[i] = shared[submesh];
                }
            }
            return materials;
        }

        // The mean luminance of a texture drawn into a 64 px target: works for textures that are not readable or compressed.
        private static float TextureMean(Texture texture, List<UnityEngine.Object> temporary)
        {
            var target = RenderTexture.GetTemporary(64, 64, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var read = new Texture2D(64, 64, TextureFormat.RGBA32, false, true);
            temporary.Add(read);
            var previous = RenderTexture.active;
            try
            {
                Graphics.Blit(texture, target);
                RenderTexture.active = target;
                read.ReadPixels(new Rect(0, 0, 64, 64), 0, 0);
                return read.GetPixels().Average(colour => Luma(colour));
            }
            catch (Exception)
            {
                return -1f;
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
