using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab
{
    // Standalone texture mode in the existing AO tab. Scene meshes/materials are
    // never replaced: its previews are owned transient meshes in the shared canvas.
    // Two bakes share it: the source's AO (linear), or with Lighting the model as the player sees it, its
    // albedo lit by the scene (RemeshBakeMode.Beauty: lights with ray shadows, lightmaps, ambient, reflection
    // probes) into one sRGB colour texture in its own UVs.
    internal sealed class TextureAoBakePanel
    {
        readonly bool lighting;
        string Name => lighting ? "Texture Lighting" : "Texture AO";
        string Idle => lighting ? "Bake the scene's light on the model into its existing UVs."
                                : "Bake source AO into the target's existing UVs.";

        internal TextureAoBakePanel(bool lighting = false)
        {
            this.lighting = lighting;
            if (lighting)
            {
                settings.bakeSourceAO = false;
                settings.bakeMode = RemeshBakeMode.Beauty;
            }
            status = Idle;
        }

        sealed class Result
        {
            internal string name;
            internal RemeshNative.Geometry geometry;
            internal RemeshBaker.Maps maps;
            internal byte[] tga;
            internal Mesh mesh;
            internal Texture2D texture;
            internal Material material;
            internal MeshEntry entry;
        }
        readonly RemeshSettings settings = new RemeshSettings { bakeSourceAO = true, textureResolution = 512,
            bakeSamples = 1, padding = 4, gpuProjection = true, vertexColorTint = false };
        static readonly string[] backendLabels = { "CPU", "GPU" };
        readonly List<Result> results = new List<Result>();
        GameObject sourceRoot;
        int uvChannel, resultIndex, generation;
        bool lod0Only = true, running;
        string status;
        CancellationTokenSource cancellation;
        Action repaint;

        internal bool IsRunning => running;
        /// <summary>The strip's Cancel: the bake stops at its next check.</summary>
        internal void Cancel() => cancellation?.Cancel();
        internal void Activate(Action requestRepaint) => repaint = requestRepaint;
        internal void Clear()
        {
            ++generation; cancellation?.Cancel();
            foreach (var r in results) Destroy(r);
            results.Clear(); resultIndex = 0;
            status = Idle;
        }
        /// <summary>The tab is left: a bake in flight goes on and its result waits for the return, anything else is cleared.</summary>
        internal void Deactivate()
        {
            if (!running) Clear();
            repaint = null;
        }
        static void Destroy(Result r)
        {
            if (r.mesh) Object.DestroyImmediate(r.mesh);
            if (r.texture) Object.DestroyImmediate(r.texture);
            if (r.material) Object.DestroyImmediate(r.material);
        }

        static readonly (string label, int value)[] RayCounts =
            { ("16", 16), ("32", 32), ("64", 64), ("128", 128), ("256", 256), ("512", 512), ("1024", 1024) };

        internal static void DrawSourceSettings(SourceAoSettings s)
        {
            s.samples = IntChoice("AO Rays", "Rays per sample of the source's AO.", s.samples, RayCounts);
            s.radius = UiFields.Slider("AO Radius / Bounds", "Longest ray, as a part of the source bounds' diagonal.", s.radius, .001f, 2f);
            s.intensity = UiFields.Slider("AO Intensity", "AO contrast. Above 1: darker.", s.intensity, .25f, 4f);
            s.bias = UiFields.Slider("AO Bias / Bounds", "Offset from the source surface against self-hits, as a part of the bounds' diagonal.", s.bias, .000001f, .005f);
            s.normalMap = UiFields.Check("Source Normal Map", "Turn the AO hemisphere by the material's tangent-space normal map, its tiling and strength.", s.normalMap);
            s.cosineWeighted = UiFields.Check("Cosine Weighted", "Rays near the normal count more.", s.cosineWeighted);
            s.binaryHit = UiFields.Check("Binary Hit", "Any hit occludes fully. Off: occlusion falls with distance.", s.binaryHit);
            s.backfaceCulling = UiFields.Check("Backface Culling", "Ignore hits on the back of triangles.", s.backfaceCulling);
            s.groundPlane = UiFields.Check("Ground Plane", "A virtual ground under the source occludes too.", s.groundPlane);
            if (s.groundPlane) s.groundOffset = UiFields.Slider("Ground Offset / Bounds", "Distance of the ground below the source, as a part of the bounds' diagonal.", s.groundOffset, 0, .2f);
        }

        internal void Draw(List<MeshEntry> targets, GameObject defaultSource)
        {
            var root = sourceRoot ? sourceRoot : defaultSource;
            using (new EditorGUI.DisabledScope(running))
            {
                UiSection.Draw("Source", () =>
                {
                    if (lighting)
                    {
                        sourceRoot = UiFields.Object("Lit Source Root", "The model whose lit surface is baked, with its own materials, lit by the scene. Empty: the selected model's root.", sourceRoot);
                        lod0Only = UiFields.Check("Source LOD0 Only", "Only the source's LOD0 is read for the colour and casts its shadows.", lod0Only);
                        UiStatus.Note("The scene's lights (with ray shadows), lightmaps, ambient and reflection probes, as the player sees them.");
                        return;
                    }
                    sourceRoot = UiFields.Object("AO Source Root", "High-detail source with its own materials. Empty: the selected model's root.", sourceRoot);
                    lod0Only = UiFields.Check("Source LOD0 Only", "Only the source's LOD0 casts the AO.", lod0Only);
                    DrawSourceSettings(settings.sourceAO);
                    settings.multiplySourceAO = UiFields.Check("Multiply Source AO", "Multiply by the source material's own AO map.", settings.multiplySourceAO);
                });
                UiSection.Gap();
                UiSection.Draw("Texture", () =>
                {
                    uvChannel = UiFields.IntSlider("Target UV", "The target's UV channel the texture is baked in.", uvChannel, 0, 7);
                    settings.gpuProjection = UiFields.Popup("Bake Device", lighting ? "Device for the projection." : "Device for the projection and the AO rays.", settings.gpuProjection ? 1 : 0, backendLabels) == 1;
                    if (!lighting && settings.gpuProjection && !SourceAoBaker.GpuSupported)
                        UiStatus.Line(UiState.Warning, "No GPU AO on this device: the bake uses the CPU.");
                    settings.textureResolution = IntChoice("Texture Size", "Width and height of the texture.", settings.textureResolution, TextureSizes);
                    settings.padding = UiFields.IntSlider("Padding", "Pixels added around each UV island.", settings.padding, 1, 32);
                    settings.dilationRadius = Mathf.Clamp(UiFields.Int("Dilation (px)",
                        "After the padding, the colour spreads from its nearest filled pixel by this much more. 0 keeps the padding alone.",
                        settings.dilationRadius), 0, RemeshSettings.MaxDilationRadius);
                    settings.bakeSamples = IntChoice("Samples per Texel", "Samples taken in each texel.", settings.bakeSamples, TexelSamples);
                    settings.projectionDistance = UiFields.Slider("Projection / Bounds", "How far a texel looks for the source, as a part of the bounds' diagonal.",
                        settings.projectionDistance, .001f, .2f);
                });
                UiSection.Gap();
                string blocked = targets.Count == 0 ? "Include a mesh to bake into."
                    : !root ? (lighting ? "Set the lit source root or select a model." : "Set the AO source root or select a model.")
                    : UiJob.BusyReason;
                UiStatus.Note($"Targets: {targets.Count} included mesh(es)");
                if (UiActions.Primary("Bake " + Name, lighting
                        ? "Bake the model as the scene lights it into a texture in the targets' UVs. Cancel in the strip at the bottom of the window."
                        : "Bake the source's AO into a texture in the targets' UVs. Cancel in the strip at the bottom of the window.", blocked))
                {
                    var inputs = targets.ToArray();
                    _ = Bake(inputs, root);
                }
            }
            UiStatus.Line(running ? UiState.Running : results.Count > 0 ? UiState.Ok : UiState.NotRun, status);
            if (results.Count == 0) return;
            UiSection.Gap();
            UiSection.Draw("Result", () =>
            {
                resultIndex = UiFields.Popup("Result", "The baked texture shown below.", Mathf.Clamp(resultIndex, 0, results.Count - 1), results.Select(r => r.name).ToArray());
                var selected = results[resultIndex];
                if (selected.texture) GUILayout.Label(selected.texture, GUILayout.Width(UiTheme.PreviewSize), GUILayout.Height(UiTheme.PreviewSize));
                if (UiActions.Button(lighting ? "Save Lit TGA" : "Save AO TGA", lighting
                        ? "Save the shown texture as an sRGB colour TGA (RLE) in the project."
                        : "Save the shown texture as a linear TGA (RLE) in the project.", UiRole.Apply, running ? "A bake is running." : null))
                    _ = Save(selected);
            });
        }

        static readonly (string label, int value)[] TextureSizes = { ("256", 256), ("512", 512), ("1024", 1024), ("2048", 2048) };
        static readonly (string label, int value)[] TexelSamples = { ("1", 1), ("4", 4), ("9", 9), ("16", 16) };

        static int IntChoice(string label, string tooltip, int value, (string label, int value)[] options)
        {
            int index = Math.Max(0, Array.FindIndex(options, o => o.value == value));
            index = UiFields.Popup(label, tooltip, index, options.Select(o => o.label).ToArray());
            return options[index].value;
        }

        async Task Bake(MeshEntry[] entries, GameObject root)
        {
            if (running) return;
            Clear(); running = true;
            var cts = new CancellationTokenSource(); cancellation = cts;
            var token = cts.Token; int version = generation;
            var completed = new List<Result>();
            RemeshSource readLightmaps = null;
            try {
                // Leave OnGUI before reading meshes/materials; all rasterization,
                // CPU sampling/encoding runs on workers; GPU dispatch and asynchronous
                // AO readback run on the editor thread without blocking for AO results.
                status = "Capturing source…"; repaint?.Invoke();
                await Task.Yield(); token.ThrowIfCancellationRequested();
                var options = JsonUtility.FromJson<RemeshSettings>(JsonUtility.ToJson(settings));
                options.Validate();
                var renderers = RemeshSource.CollectRenderers(root, lod0Only);
                var source = lighting
                    ? RemeshSource.Capture(Matrix4x4.identity, renderers, asyncTextures: true, captureRoot: root.transform)
                    : RemeshSource.Capture(Matrix4x4.identity, renderers, aoOnly: true, aoReadbackSettings: options, captureRoot: root.transform);
                await GpuReadback.AwaitReadbacks(source.TextureReadbacks, token);
                // The scene's light is read once on the main thread, in the capture's space (the root's frame);
                // its lightmap regions are read for the bake and dropped after it.
                RemeshBeauty beauty = null;
                if (lighting)
                {
                    status = "Reading the scene's lights…"; repaint?.Invoke();
                    beauty = new RemeshBeauty(root, source.diagonal).ForSpace(root.transform.localToWorldMatrix, source.diagonal);
                    source.ReadLightmaps();
                    readLightmaps = source;
                }
                for (int i = 0; i < entries.Length; ++i) {
                    token.ThrowIfCancellationRequested();
                    var entry = entries[i]; var mesh = entry.originalMesh;
                    if (!mesh || !entry.renderer) continue;
                    status = $"Texture AO: {i + 1}/{entries.Length} · {entry.renderer.name}"; repaint?.Invoke();
                    await Task.Yield(); token.ThrowIfCancellationRequested();
                    var geometry = CaptureTarget(mesh, uvChannel);
                    Matrix4x4 toSource = PreviewSpace.LocalToRoot(entry.renderer.transform, root.transform);
                    await Task.Run(() => TransformTarget(geometry, toSource), token);
                    var item = new Result { name = entry.renderer.name, geometry = geometry };
                    item.maps = await BakeMaps(source, geometry, options, token, beauty);
                    var pixels = lighting ? item.maps.color : item.maps.ao;
                    item.tga = await Task.Run(() => EncodeTgaRle(pixels, item.maps.size, item.maps.size, token), token);
                    completed.Add(item);
                }
                token.ThrowIfCancellationRequested();
                if (completed.Count == 0) throw new InvalidOperationException("No target mesh with usable UVs.");
                if (version != generation) return;
                foreach (var item in completed) {
                    token.ThrowIfCancellationRequested();
                    item.mesh = new Mesh { name = item.name + (lighting ? "_Lit_Preview" : "_AO_Preview"), hideFlags = HideFlags.HideAndDontSave,
                        indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
                    item.mesh.vertices = item.geometry.positions; item.mesh.normals = item.geometry.normals;
                    item.mesh.uv = item.geometry.uv; item.mesh.triangles = item.geometry.indices; item.mesh.RecalculateBounds();
                    item.texture = TextureAssets.FromPixels(lighting ? item.maps.color : item.maps.ao, item.maps.size, item.maps.size, !lighting);
                    var shader = Shader.Find("Unlit/Texture");
                    if (shader) item.material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, mainTexture = item.texture };
                    item.entry = new MeshEntry { originalMesh = item.mesh, previewTexture = item.texture };
                }
                results.AddRange(completed);
                completed.Clear();
                int misses = results.Sum(r => r.maps.misses);
                string backend = string.Join(", ", results.Select(r => BackendLabel(r.maps)).Distinct());
                status = $"{Name} ({backend}): {results.Count} map(s), {misses} projection misses. Preview uses target UV{uvChannel}.";
                if (!lighting && options.gpuProjection && results.Any(r => !r.maps.gpuAO)) status += " GPU AO unavailable; used CPU fallback.";
                if (beauty != null && !string.IsNullOrEmpty(beauty.occluderSummary)) status += " Shadows also from " + beauty.occluderSummary + ".";
                UvtLog.Info($"[{Name}] " + status);
            }
            catch (OperationCanceledException) { if (version == generation) status = Name + " cancelled."; }
            catch (Exception ex) { if (version == generation) { status = ex.Message; UvtLog.Error($"[{Name}] " + ex.Message); } }
            finally {
                readLightmaps?.ReleaseLightmaps();
                foreach (var item in completed) Destroy(item);
                if (ReferenceEquals(cancellation, cts)) cancellation = null;
                cts.Dispose(); running = false; repaint?.Invoke();
            }
        }

        // beauty (Lighting only): the scene's light in the source's space, folded into the colour map.
        internal static Task<RemeshBaker.Maps> BakeMaps(RemeshSource source, RemeshNative.Geometry geometry,
            RemeshSettings options, CancellationToken token, RemeshBeauty beauty = null)
        {
            if (beauty != null)
                return options.gpuProjection && GpuBvh.Supported
                    ? RemeshBaker.BakeAsync(source, geometry, geometry.tangents, options, token, beauty, RemeshBaker.CreateGpu)
                    : Task.Run(() => RemeshBaker.Bake(source, geometry, geometry.tangents, options, token, beauty), token);
            return options.gpuProjection && SourceAoBaker.GpuSupported
                ? RemeshBaker.BakeAsync(source, geometry, geometry.tangents, options, token, null, RemeshBaker.CreateGpu, gpuSourceAO: true)
                : Task.Run(() => RemeshBaker.Bake(source, geometry, geometry.tangents, options, token), token);
        }

        internal static string BackendLabel(RemeshBaker.Maps maps)
        {
            if (maps.beauty) return maps.gpu ? "GPU projection" : "CPU";
            if (maps.gpuAO) return "GPU";
            return maps.gpu ? "CPU AO / GPU projection" : "CPU";
        }

        internal static RemeshNative.Geometry CaptureTarget(Mesh mesh, int channel)
        {
            var readable = MeshAccess.Readable(mesh, out bool copy);
            try {
                if (channel == 0 && MeshUvState.IsDraft(readable))
                    throw new InvalidOperationException($"'{mesh.name}' has draft UV0. Unwrap it before texture AO baking.");
                var uv = UvTopology.ReadUv(readable, channel);
                if (uv == null || uv.Length != readable.vertexCount) throw new InvalidOperationException($"'{mesh.name}' has no complete UV{channel} stream.");
                var pipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
                bool urp = pipeline && pipeline.GetType().Name.Contains("Universal");
                return new RemeshNative.Geometry { positions = readable.vertices, indices = readable.triangles,
                    normals = readable.normals, tangents = readable.tangents, uv = uv,
                    normalFrameMode = urp ? RemeshNormalFrame.Mode.Urp : RemeshNormalFrame.Mode.BuiltIn };
            }
            finally { if (copy) Object.DestroyImmediate(readable); }
        }

        internal static void TransformTarget(RemeshNative.Geometry geometry, Matrix4x4 toSource)
        {
            var positions = geometry.positions; var indices = geometry.indices;
            bool missingNormals = geometry.normals.Length != positions.Length;
            if (missingNormals) geometry.normals = new Vector3[positions.Length];
            if (geometry.tangents.Length != positions.Length) geometry.tangents = new Vector4[positions.Length];
            var normals = geometry.normals; var tangents = geometry.tangents;
            Matrix4x4 normalMatrix = toSource.inverse.transpose;
            float determinant = toSource.determinant;
            if (float.IsNaN(determinant) || float.IsInfinity(determinant) || Mathf.Abs(determinant) < 1e-12f)
                throw new InvalidOperationException("Target transform has zero or invalid scale.");
            bool mirrored = determinant < 0;
            for (int i = 0; i < positions.Length; ++i) {
                positions[i] = toSource.MultiplyPoint3x4(positions[i]);
                normals[i] = MeshGeometry.UnitDirection(normalMatrix.MultiplyVector(normals[i]));
                Vector3 t = toSource.MultiplyVector(tangents[i]);
                tangents[i] = new Vector4(t.x, t.y, t.z, tangents[i].w * (mirrored ? -1 : 1));
            }
            if (mirrored)
                for (int i = 0; i < indices.Length; i += 3) { int b = indices[i + 1]; indices[i + 1] = indices[i + 2]; indices[i + 2] = b; }
            if (missingNormals) RemeshNative.GenerateSplitNormals(geometry, RemeshNormalWeighting.FaceArea);
            RemeshNative.OrthogonalizeTangents(geometry);
        }

        async Task Save(Result result)
        {
            string path = lighting
                ? EditorUtility.SaveFilePanelInProject("Save lit texture", result.name + "_Lit", "tga", "Save the lit sRGB colour texture with RLE compression.")
                : EditorUtility.SaveFilePanelInProject("Save texture AO", result.name + "_AO", "tga", "Save linear AO texture with RLE compression.");
            if (string.IsNullOrEmpty(path)) return;
            running = true;
            // Cancel from the strip stops a save that has not written yet; once the write starts it ends whole
            // (WholeFile), and the import of that whole file follows.
            var cts = new CancellationTokenSource(); cancellation = cts;
            var token = cts.Token;
            try {
                string absolute = Path.GetFullPath(path); byte[] tga = result.tga;
                await Task.Run(() => { token.ThrowIfCancellationRequested(); WholeFile.WriteAllBytes(absolute, tga); }, token);
                AssetDatabase.ImportAsset(path);
                TextureAssets.Configure(path, lighting ? TextureAssets.Kind.Color : TextureAssets.Kind.Linear, result.maps.size);
                status = (lighting ? "Saved lit colour: " : "Saved linear AO: ") + path;
            }
            catch (OperationCanceledException) { status = "Save cancelled: nothing written."; }
            catch (Exception ex) { status = ex.Message; UvtLog.Error($"[{Name}] Save failed: " + ex.Message); }
            finally {
                if (ReferenceEquals(cancellation, cts)) cancellation = null;
                cts.Dispose();
                running = false; repaint?.Invoke();
            }
        }

        // True-colour TGA, image type 10, 24-bit BGR, bottom-left origin. Packets
        // stay within scanlines and contain at most 128 pixels. AO is linear data;
        // no gamma conversion or coverage alpha is written into the saved texture.
        internal static byte[] EncodeTgaRle(Color32[] pixels, int width, int height, CancellationToken token = default)
        {
            if (pixels == null || width < 1 || width > ushort.MaxValue || height < 1 || height > ushort.MaxValue ||
                pixels.Length != checked(width * height)) throw new ArgumentException("Invalid TGA dimensions or pixels.");
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream)) {
                var header = new byte[18]; header[2] = 10; header[16] = 24;
                header[12] = (byte)width; header[13] = (byte)(width >> 8);
                header[14] = (byte)height; header[15] = (byte)(height >> 8);
                writer.Write(header);
                bool Same(int a, int b) => pixels[a].r == pixels[b].r && pixels[a].g == pixels[b].g && pixels[a].b == pixels[b].b;
                void Pixel(int i) { var p = pixels[i]; writer.Write(p.b); writer.Write(p.g); writer.Write(p.r); }
                for (int y = 0; y < height; ++y) {
                    token.ThrowIfCancellationRequested();
                    int i = y * width, end = i + width;
                    while (i < end) {
                        int count = 1;
                        while (count < 128 && i + count < end && Same(i, i + count)) ++count;
                        if (count > 1) { writer.Write((byte)(0x80 | (count - 1))); Pixel(i); }
                        else {
                            while (count < 128 && i + count < end) {
                                if (i + count + 1 < end && Same(i + count, i + count + 1)) break;
                                ++count;
                            }
                            writer.Write((byte)(count - 1));
                            for (int j = 0; j < count; ++j) Pixel(i + j);
                        }
                        i += count;
                    }
                }
                return stream.ToArray();
            }
        }

        internal bool GetUvContent(List<MeshEntry> entries)
        {
            if (results.Count == 0) return false;
            entries.Add(results[Mathf.Clamp(resultIndex, 0, results.Count - 1)].entry);
            return true;
        }
        internal bool Get3DContent(List<MeshViewport3D.Item> items)
        {
            if (results.Count == 0) return false;
            var r = results[Mathf.Clamp(resultIndex, 0, results.Count - 1)];
            // Target geometry was captured in root-local coordinates during baking.
            items.Add(new MeshViewport3D.Item(r.mesh, Matrix4x4.identity, r.material ? Enumerable.Repeat(r.material, r.mesh.subMeshCount).ToArray() : null));

            return true;
        }
    }
}
