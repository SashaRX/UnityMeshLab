using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    // Standalone texture mode in the existing AO tab. Scene meshes/materials are
    // never replaced: its previews are owned transient meshes in the shared canvas.
    // Two bakes share it: the source's AO (linear), or with Lighting the model as the player sees it, its
    // albedo lit by the scene (RemeshBakeMode.Beauty: lights with ray shadows, lightmaps, ambient, reflection
    // probes) into one sRGB colour texture in its own UVs.
    // A baked texture is kept while its mesh stands as it was, also behind another tab, until it is saved or baked again.
    internal sealed class TextureAoBakePanel
    {
        readonly bool lighting;
        string Name => lighting ? "Texture Lighting" : "Texture AO";
        static readonly (UiState state, string text) Idle = (UiState.NotRun, "Nothing baked yet.");

        internal TextureAoBakePanel(bool lighting = false)
        {
            this.lighting = lighting;
            settings = StartSettings(lighting);
            status = Idle;
        }

        static RemeshSettings StartSettings(bool lighting)
        {
            var start = new RemeshSettings { bakeSourceAO = !lighting, textureResolution = 512,
                bakeSamples = 1, padding = 4, gpuProjection = true, vertexColorTint = false };
            if (lighting) start.bakeMode = RemeshBakeMode.Beauty;
            return start;
        }

        sealed class Result
        {
            internal string name;
            // The geometry and the pixels until the preview is made of them; a result kept in the list holds neither.
            internal RemeshNative.Geometry geometry;
            internal Color32[] pixels;
            // What the bake says about itself; its maps are dropped (TakePixels).
            internal RemeshBaker.Maps maps;
            internal byte[] tga;
            internal Mesh mesh;
            internal Texture2D texture;
            internal Material material;
            internal MeshEntry entry;
            // The mesh of the model it was baked for, as it stood then, and the UV channel it is laid out in.
            internal Mesh target;
            // The object it was baked for: two objects can show one mesh.
            internal Renderer renderer;
            internal BakedMeshPrint print;
            internal int uv, lodIndex;
            // Where it was saved; null while it is only in memory.
            internal string savedPath;
        }
        /// <summary>The level of the model baked into, chosen here or by the canvas's LOD buttons, which are the same choice.</summary>
        internal sealed class Levels
        {
            internal int count;
            /// <summary>The level, or <see cref="count"/> for every one.</summary>
            internal int chosen;
            internal Action<int> choose;
            /// <summary>Shows a level in the canvas, the choice of what is baked into left as it is.</summary>
            internal Action<int> show;

            internal string Name => chosen >= count ? AllLevels : "LOD" + chosen;
        }
        const string AllLevels = "All LODs";
        readonly RemeshSettings settings;
        static readonly string[] backendLabels = { "CPU", "GPU" };
        readonly List<Result> results = new List<Result>();
        GameObject sourceRoot;
        int uvChannel, resultIndex, generation;
        bool lod0Only = true, running;
        // What the last bake or save came to, or what the one in flight is at.
        (UiState state, string text) status;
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
        // A bake's textures take the place of those of the same objects. What was baked for other objects and LODs stays, saved
        // or not. The list stands by LOD, and the first new one is shown.
        void TakeResults(List<Result> baked)
        {
            foreach (var old in results.Where(held => baked.Exists(item => item.target == held.target && item.renderer == held.renderer)).ToList())
            {
                results.Remove(old);
                Destroy(old);
            }
            var all = results.Concat(baked).OrderBy(result => result.lodIndex).ToList();
            results.Clear();
            results.AddRange(all);
            resultIndex = results.IndexOf(baked[0]);
        }
        /// <summary>The model was read anew: a bake in flight was for the meshes as they were. What is baked stays (KeepResultsOf).</summary>
        internal void Stop()
        {
            if (!running) return;
            ++generation; cancellation?.Cancel();
            status = (UiState.Warning, "The model changed while the bake ran, so it was stopped. Bake again.");
        }
        /// <summary>A baked texture is only in memory.</summary>
        internal bool Unsaved
        {
            get
            {
                foreach (var result in results) if (result.savedPath == null) return true;
                return false;
            }
        }
        /// <summary>The results whose mesh is not among <paramref name="model"/>'s any more, or not as it was, are let go.</summary>
        internal void KeepResultsOf(HashSet<Mesh> model)
        {
            var gone = results.Where(r => r.target == null || !model.Contains(r.target) || !r.print.Holds(r.target)).ToList();
            if (gone.Count == 0) return;
            bool unsaved = gone.Any(r => r.savedPath == null);
            foreach (var result in gone) { results.Remove(result); Destroy(result); }
            resultIndex = Mathf.Clamp(resultIndex, 0, Mathf.Max(0, results.Count - 1));
            if (running) return;
            status = unsaved ? (UiState.Warning, "The meshes changed since the bake, so the texture was dropped. Bake again.")
                : results.Count == 0 ? Idle : status;
        }
        /// <summary>The tab is left: a bake in flight goes on, and what is baked waits for the return.</summary>
        internal void Deactivate() => repaint = null;
        static void Destroy(Result r)
        {
            if (r.mesh) Object.DestroyImmediate(r.mesh);
            if (r.texture) Object.DestroyImmediate(r.texture);
            if (r.material) Object.DestroyImmediate(r.material);
        }

        static readonly (string label, int value)[] RayCounts =
            { ("16", 16), ("32", 32), ("64", 64), ("128", 128), ("256", 256), ("512", 512), ("1024", 1024) };

        /// <summary>The occlusion's settings in one list, for a tab that has other things to call rays and radius (Remesh &amp; Bake).</summary>
        internal static void DrawSourceSettings(SourceAoSettings s)
        {
            DrawRays(s, AmongOthers);
            DrawRayTuning(s, AmongOthers);
        }

        // The same settings in two tabs, each label a whole string: the guide finds a setting by its label.
        sealed class RayLabels
        {
            public string rays, radius, ground, darkness, straight, distance, backFaces, normalMap, rayOffset, groundOffset;
        }

        // Here the words are the vertex bake's. Its distances are in metres, these are parts of the model's size: "(of size)".
        static readonly RayLabels Own = new RayLabels
        {
            rays = "Rays", radius = "Radius (of size)", ground = "Ground Plane", darkness = "Darkness", straight = "Favour Straight Rays",
            distance = "Ignore Distance", backFaces = "Ignore Back Faces", normalMap = "Source Normal Map",
            rayOffset = "Ray Offset (of size)", groundOffset = "Ground Offset (of size)",
        };

        // Among the settings of another bake each says that it is the occlusion's.
        static readonly RayLabels AmongOthers = new RayLabels
        {
            rays = "AO rays", radius = "AO radius (of size)", ground = "AO ground plane", darkness = "AO darkness", straight = "AO favours straight rays",
            distance = "AO ignores distance", backFaces = "AO ignores back faces", normalMap = "AO uses normal map",
            rayOffset = "AO ray offset (of size)", groundOffset = "AO ground gap (of size)",
        };

        static void DrawRays(SourceAoSettings s, RayLabels label)
        {
            s.samples = IntChoice(label.rays, "How many rays each point sends out. More: smoother and slower.", s.samples, RayCounts);
            s.radius = UiFields.Slider(label.radius, "How far away a surface can still darken another, as a part of the model's size (the diagonal of its box): 0.2 is a fifth of it.\nToo large: everything turns grey. Too small: only the tightest corners darken.", s.radius, .001f, 2f);
            s.groundPlane = UiFields.Check(label.ground, "The model stands on a ground that darkens it from below.", s.groundPlane);
        }

        static void DrawRayTuning(SourceAoSettings s, RayLabels label)
        {
            s.intensity = UiFields.Slider(label.darkness, "How dark the occluded places get. Above 1: darker, below 1: lighter.", s.intensity, .25f, 4f);
            s.cosineWeighted = UiFields.Check(label.straight, "On: what stands straight in front of a surface darkens it more than what stands to its side, as light does (cosine weighted).\nOff: every direction counts the same, for harder shadows.", s.cosineWeighted);
            s.binaryHit = UiFields.Check(label.distance, "On: anything within the radius darkens fully, however far it is.\nOff: what is farther darkens less.", s.binaryHit);
            s.backfaceCulling = UiFields.Check(label.backFaces, "A face seen from behind does not darken. Less false shadow on thin walls and open meshes.", s.backfaceCulling);
            s.normalMap = UiFields.Check(label.normalMap, "The bumps of the material's normal map darken too, with its tiling and strength.", s.normalMap);
            s.bias = UiFields.Slider(label.rayOffset, "How far off the surface a ray starts, as a part of the model's size, so that a surface does not darken itself. Raise it when flat surfaces get dark spots.", s.bias, .000001f, .005f);
            if (s.groundPlane) s.groundOffset = UiFields.Slider(label.groundOffset, "How far below the lowest point of the model the ground is, as a part of the model's size.", s.groundOffset, 0, .2f);
        }

        internal string SaveLabel => lighting ? "Save Lit TGA" : "Save AO TGA";
        const string BakeKeeps = "Nothing is saved yet. A texture baked before for the same object is replaced; those of other objects and LODs stay in the list.";
        string BakeLabel => lighting ? "Bake Texture Lighting" : "Bake Texture AO";

        // What ResolveOccluderRoot of the tab hands over: with no LODGroup or prefab around a mesh, its top object in the
        // scene, so that the parts of a model put together by hand still shade each other.
        const string SourceWhenEmpty = "Empty: the selected model, all of its LODGroup or prefab. " +
            "For a mesh in neither of them, and in Hierarchy Mode, everything under the same top object of the Hierarchy: set this field to take less.";

        /// <summary>A UV channel by its number and its use: UV1 is the lightmap's, the one Unity's importer calls UV2.</summary>
        internal static string UvLabel(int uv) => uv == 0 ? "UV0 (textures)" : uv == 1 ? "UV1 (lightmap)" : "UV" + uv;
        static readonly string[] UvLabels = Enumerable.Range(0, 8).Select(UvLabel).ToArray();

        /// <summary><paramref name="tickWords"/> says where a mesh that is left out is ticked again.</summary>
        internal void Draw(List<MeshEntry> targets, GameObject defaultSource, string tickWords, Levels levels)
        {
            var root = sourceRoot ? sourceRoot : defaultSource;
            using (new EditorGUI.DisabledScope(running))
                UiSection.Draw("Bake", () =>
                {
                    if (levels != null)
                    {
                        int level = UiFields.Popup("Bake Into", "The LOD that gets a texture. The LOD buttons over the canvas are the same choice.",
                            levels.chosen, Enumerable.Range(0, levels.count).Select(i => "LOD" + i).Append(AllLevels).ToArray());
                        if (level != levels.chosen) levels.choose(level);
                    }
                    uvChannel = UiFields.Popup("Target UV", "The UVs of the model the texture is laid out in: the ones the material reads it with. UV0 for most materials.", uvChannel, UvLabels);
                    settings.textureResolution = IntChoice("Texture Size", "Width and height of the texture, in pixels.", settings.textureResolution, TextureSizes);
                    sourceRoot = UiFields.Object("Bake From", lighting
                        ? "The model whose lit look is baked, with its own materials. " + SourceWhenEmpty
                        : "The model whose shading is baked: a detailed version of the target, in the same place. " + SourceWhenEmpty, sourceRoot);
                    if (!lighting) DrawRays(settings.sourceAO, Own);
                    if (UiSection.Tuning(lighting ? "VertexColors.TextureLightTuning" : "VertexColors.TextureAoTuning", TuningIsDefault, ResetTuning))
                        DrawTuning();
                    if (lighting)
                        UiStatus.Note("Bakes the scene's lights with their shadows, lightmaps, ambient and reflection probes, as the player sees them. For light per vertex: Vertices, Colours, a layer with Fill set to Lighting. For a new mesh with UVs of its own: Remesh & Bake, with Bake mode set to Lit look.");
                }, "Which mesh gets a texture, what it is baked from and how finely.", "VertexColors.TextureBake");
            UiSection.Gap();
            string blocked = running ? "A bake is running: the strip at the bottom of the window shows it, with Cancel."
                : targets.Count == 0 ? (levels == null ? "There is no mesh to bake into: " + tickWords : levels.Name + " has no mesh to bake into. Choose another LOD, or " + tickWords)
                : !root ? "Set Bake From, or select a model in the scene." : UiJob.BusyReason;
            if (targets.Count > 0)
                UiStatus.Note((levels == null ? "Bakes into " : $"Bakes into {levels.Name}: ") +
                              (targets.Count == 1 ? "1 mesh, 1 texture." : $"{targets.Count} meshes, a texture each."));
            if (UiActions.Primary(BakeLabel, lighting
                    ? "Bake the model as the scene lights it into a texture in its UVs. " + BakeKeeps
                    : "Bake soft shadows in corners and crevices into a texture in the model's UVs. " + BakeKeeps, blocked))
            {
                var inputs = targets.ToArray();
                _ = Bake(inputs, root);
            }
            UiStatus.Line(running ? UiState.Running : status.state, status.text);
            if (results.Count == 0) return;
            UiSection.Gap();
            UiSection.Draw("Result", () => DrawResult(levels), "The baked textures: look at one, save it as a file.", "VertexColors.TextureResult");
        }

        void DrawResult(Levels levels)
        {
            int before = Mathf.Clamp(resultIndex, 0, results.Count - 1);
            resultIndex = UiFields.Popup("Texture", "The baked texture shown below and in the canvas.", before,
                results.Select((r, i) => $"{i + 1}. {r.name}" + (r.savedPath == null ? " (not saved)" : "")).ToArray());
            var selected = results[resultIndex];
            // The canvas shows the result of the level its LOD buttons stand on: they follow the one picked.
            if (resultIndex != before) levels?.show(selected.lodIndex);
            if (selected.texture) GUILayout.Label(selected.texture, GUILayout.Width(UiTheme.PreviewSize), GUILayout.Height(UiTheme.PreviewSize));
            if (UiActions.Button(SaveLabel, lighting
                    ? "Save the texture shown as a TGA file in the project, set up as a colour texture."
                    : "Save the texture shown as a TGA file in the project, set up as a mask (linear, no colour correction).", UiRole.Apply, running ? "A bake is running." : null))
                _ = Save(selected);
            if (selected.savedPath == null)
            {
                UiStatus.Line(UiState.Warning, $"Not saved yet: {SaveLabel} saves it.",
                    "The texture is kept while this window is open and its mesh stays as it is, also when another tab is opened. Pressing Play or compiling scripts drops it.");
                return;
            }
            UiStatus.Line(UiState.Ok, "Saved: " + selected.savedPath, selected.savedPath);
            UiStatus.Note(NextStep(lighting, selected.uv));
            if (UiActions.Button("Show in Project", "Find the saved texture in the Project window."))
                EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(selected.savedPath));
        }

        /// <summary>What to do with a saved texture: no material is changed by the tab.</summary>
        internal static string NextStep(bool lighting, int uv)
        {
            string slot = lighting ? "Next: put it into the colour slot of an unlit material on the model." : "Next: put it into the Occlusion slot of the model's material.";
            return slot + (uv == 0 ? " It uses UV0, as most materials do." : $" It uses UV{uv}: the material's shader has to read it with those UVs.");
        }

        // ── Fine-tuning ──

        void DrawTuning()
        {
            settings.gpuProjection = UiFields.Popup("Device", "Where the bake runs. GPU: fast. CPU: slower, works on every machine. Both give the same result.", settings.gpuProjection ? 1 : 0, backendLabels) == 1;
            if (!lighting && settings.gpuProjection && !SourceAoBaker.GpuSupported)
                UiStatus.Line(UiState.Warning, "This graphics device cannot trace the rays: the bake uses the CPU.");
            lod0Only = UiFields.Check("Source LOD0 Only", lighting ? "On: only LOD0 of the source is read for the colour and casts shadows. Off: all its LODs." : "On: only LOD0 of the source darkens. Off: all its LODs.", lod0Only);
            if (!lighting)
            {
                DrawRayTuning(settings.sourceAO, Own);
                settings.multiplySourceAO = UiFields.Check("Multiply by Its AO Map", "The occlusion map the source's material already has darkens the result too.", settings.multiplySourceAO);
            }
            settings.projectionDistance = UiFields.Slider("Projection (of size)", "How far from the target's surface the source is looked for, as a part of the model's size. Raise it when texels find no source, lower it when the bake picks up a wrong part.",
                settings.projectionDistance, .001f, .2f);
            settings.bakeSamples = IntChoice("Samples per Texel", "How many times each pixel is measured. More: smoother edges and slower.", settings.bakeSamples, TexelSamples);
            settings.padding = UiFields.IntSlider("Padding (px)", "Pixels added around each UV island, so that no dark line shows at its border from afar.", settings.padding, 1, 32);
            settings.dilationRadius = Mathf.Clamp(UiFields.Int("Dilation (px)",
                "After the padding the colour spreads this many pixels more into the empty space. 0: the padding alone.",
                settings.dilationRadius), 0, RemeshSettings.MaxDilationRadius);
        }

        static (bool, bool, float, int, int, int) TextureTuning(RemeshSettings s)
            => (s.gpuProjection, s.multiplySourceAO, s.projectionDistance, s.bakeSamples, s.padding, s.dilationRadius);

        static (float, bool, bool, bool, bool, float, float) RayTuning(SourceAoSettings s)
            => (s.intensity, s.cosineWeighted, s.binaryHit, s.backfaceCulling, s.normalMap, s.bias, s.groundOffset);

        bool TuningIsDefault
        {
            get
            {
                start ??= StartSettings(lighting);
                return lod0Only && TextureTuning(settings).Equals(TextureTuning(start)) &&
                       (lighting || RayTuning(settings.sourceAO).Equals(RayTuning(start.sourceAO)));
            }
        }
        RemeshSettings start;

        void ResetTuning()
        {
            var to = StartSettings(lighting);
            lod0Only = true;
            settings.gpuProjection = to.gpuProjection;
            settings.multiplySourceAO = to.multiplySourceAO;
            settings.projectionDistance = to.projectionDistance;
            settings.bakeSamples = to.bakeSamples;
            settings.padding = to.padding;
            settings.dilationRadius = to.dilationRadius;
            // What stands above the fold is no part of it.
            to.sourceAO.samples = settings.sourceAO.samples;
            to.sourceAO.radius = settings.sourceAO.radius;
            to.sourceAO.groundPlane = settings.sourceAO.groundPlane;
            settings.sourceAO = to.sourceAO;
        }

        // ── Kept between sessions, with the tab's settings ──

        [Serializable]
        sealed class SavedSettings
        {
            public string settings = "";
            public int uv;
            public bool lod0Only = true;
        }

        internal string SaveSettings() => JsonUtility.ToJson(new SavedSettings { settings = JsonUtility.ToJson(settings), uv = uvChannel, lod0Only = lod0Only });

        internal void RestoreSettings(string json)
        {
            if (string.IsNullOrEmpty(json)) return;
            try
            {
                var saved = JsonUtility.FromJson<SavedSettings>(json);
                var kept = RemeshSettings.FromSavedJson(saved.settings);
                if (kept?.sourceAO == null) return;
                // Which of the two bakes this is belongs to the panel, whatever the text says.
                var own = StartSettings(lighting);
                kept.bakeSourceAO = own.bakeSourceAO;
                kept.bakeMode = own.bakeMode;
                kept.Validate();
                kept.sourceAO.Validate();
                JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(kept), settings);
                uvChannel = Mathf.Clamp(saved.uv, 0, UvLabels.Length - 1);
                lod0Only = saved.lod0Only;
            }
            catch (ArgumentException error)
            {
                UvtLog.Warn($"[{Name}] The settings of the last session could not be read: {error.Message}");
            }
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
            running = true;
            // A script reload in the middle would drop the bake without a word, its GPU buffers never released.
            EditorApplication.LockReloadAssemblies();
            var cts = new CancellationTokenSource(); cancellation = cts;
            // What was baked before stays until this bake has its result.
            var token = cts.Token; int version = ++generation;
            var completed = new List<Result>();
            RemeshSource readLightmaps = null;
            // One source under every mesh of the bake: its trees are built once.
            RemeshSourceTrees trees = null;
            try {
                // Leave OnGUI before reading meshes/materials; all rasterization,
                // CPU sampling/encoding runs on workers; GPU dispatch and asynchronous
                // AO readback run on the editor thread without blocking for AO results.
                status = (UiState.Running, "Reading the source…"); repaint?.Invoke();
                await Task.Yield(); token.ThrowIfCancellationRequested();
                var options = JsonUtility.FromJson<RemeshSettings>(JsonUtility.ToJson(settings));
                options.Validate();
                int uv = uvChannel;
                var renderers = new List<Renderer>();
                var frame = new RemeshFrameSlice();
                foreach (bool _ in RemeshSource.CollectRendererSteps(root, lod0Only, renderers)) await frame.Rest(token);
                if (!root) throw new InvalidOperationException("The model was deleted while it was read.");
                var source = await RemeshSource.CaptureModelAsync(root.transform, renderers, lighting ? null : options, token);
                await GpuReadback.AwaitReadbacks(source.TextureReadbacks, token);
                // The scene's light is read once on the main thread, in the capture's space (the root's frame);
                // its lightmap regions are read for the bake and dropped after it.
                RemeshBeauty beauty = null;
                if (lighting)
                {
                    status = (UiState.Running, "Reading the scene's lights…"); repaint?.Invoke();
                    await Task.Yield(); token.ThrowIfCancellationRequested();
                    beauty = (await RemeshBeauty.CaptureAsync(root, source.diagonal, token)).ForSpace(root.transform.localToWorldMatrix, source.diagonal);
                    await Task.Yield(); token.ThrowIfCancellationRequested();
                    readLightmaps = source;
                    await source.ReadLightmapsAsync(token);
                    await Task.Yield(); token.ThrowIfCancellationRequested();
                }
                trees = new RemeshSourceTrees(source, options);
                for (int i = 0; i < entries.Length; ++i) {
                    token.ThrowIfCancellationRequested();
                    var entry = entries[i]; var mesh = entry.originalMesh;
                    if (!mesh || !entry.renderer) continue;
                    status = (UiState.Running, $"{Name}: {i + 1} of {entries.Length}, {entry.renderer.name}"); repaint?.Invoke();
                    await Task.Yield(); token.ThrowIfCancellationRequested();
                    var geometry = CaptureTarget(mesh, uv);
                    Matrix4x4 toSource = PreviewSpace.LocalToRoot(entry.renderer.transform, root.transform);
                    await Task.Run(() => TransformTarget(geometry, toSource), token);
                    var item = new Result { name = entry.renderer.name, geometry = geometry, target = mesh, renderer = entry.renderer,
                        print = new BakedMeshPrint(mesh), uv = uv, lodIndex = entry.lodIndex };
                    item.maps = await BakeMaps(trees, geometry, options, token, beauty);
                    var pixels = item.pixels = TakePixels(item.maps, lighting);
                    item.tga = await Task.Run(() => TextureAssets.EncodeTgaRle(pixels, item.maps.size, item.maps.size, token), token);
                    completed.Add(item);
                }
                token.ThrowIfCancellationRequested();
                if (completed.Count == 0) throw new InvalidOperationException("None of the meshes to bake into is there any more.");
                if (version != generation) return;
                foreach (var item in completed) {
                    token.ThrowIfCancellationRequested();
                    item.mesh = new Mesh { name = item.name + (lighting ? "_Lit_Preview" : "_AO_Preview"), hideFlags = HideFlags.HideAndDontSave,
                        indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
                    item.mesh.vertices = item.geometry.positions; item.mesh.normals = item.geometry.normals;
                    item.mesh.uv = item.geometry.uv; item.mesh.triangles = item.geometry.indices; item.mesh.RecalculateBounds();
                    item.texture = TextureAssets.FromPixels(item.pixels, item.maps.size, item.maps.size, !lighting);
                    var shader = Shader.Find("Unlit/Texture");
                    if (shader) item.material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, mainTexture = item.texture };
                    item.entry = new MeshEntry { originalMesh = item.mesh, previewTexture = item.texture, lodIndex = item.lodIndex };
                    item.geometry = null; item.pixels = null;
                }
                status = Outcome(completed.Count, completed.Sum(r => r.maps.misses), string.Join(", ", completed.Select(r => BackendLabel(r.maps)).Distinct()),
                    !lighting && options.gpuProjection && completed.Any(r => !r.maps.gpuAO), beauty?.occluderSummary);
                TakeResults(completed);
                if (results.Count > completed.Count) status.text += " The textures baked before for other objects stay in the list.";
                completed.Clear();
                UvtLog.Info($"[{Name}] " + status.text);
            }
            catch (OperationCanceledException) { UvProgress.NoteCutShort(); if (version == generation) status = (UiState.Skipped, "Cancelled. What was there before stays."); }
            catch (Exception ex) { UvProgress.NoteCutShort(); if (version == generation) { status = (UiState.Error, ex.Message); UvtLog.Error($"[{Name}] " + ex.Message); } }
            finally {
                EditorApplication.UnlockReloadAssemblies();
                trees?.Dispose();
                readLightmaps?.ReleaseLightmaps();
                foreach (var item in completed) Destroy(item);
                if (ReferenceEquals(cancellation, cts)) cancellation = null;
                cts.Dispose(); running = false; repaint?.Invoke();
            }
        }

        /// <summary>
        /// The one map a texture is made of, taken out of the baker's; the others are let go with it. Together they are
        /// eight times its size, 128 MB at 2048, and the results of a long bake stand in memory side by side.
        /// </summary>
        internal static Color32[] TakePixels(RemeshBaker.Maps maps, bool lighting)
        {
            var pixels = lighting ? maps.color : maps.ao;
            maps.color = maps.normal = maps.metal = maps.ao = null;
            maps.emission = maps.vertexColors = null;
            return pixels;
        }

        /// <summary>A bake that ended, in a line: how many textures, on what, and what is wrong with them.</summary>
        internal static (UiState state, string text) Outcome(int textures, int misses, string device, bool cpuInstead, string shadowsFrom)
        {
            string text = $"Baked {(textures == 1 ? "1 texture" : textures + " textures")} ({device}).";
            if (cpuInstead) text += " The GPU could not trace the rays: the CPU did.";
            if (!string.IsNullOrEmpty(shadowsFrom)) text += " Shadows also from " + shadowsFrom + ".";
            if (misses > 0) text += $" {UiNumber.Count(misses)} {(misses == 1 ? "texel" : "texels")} found no source: raise Projection under Fine-tuning.";
            return (misses > 0 ? UiState.Warning : UiState.Ok, text);
        }

        // beauty (Lighting only): the scene's light in the source's space, folded into the colour map.
        internal static Task<RemeshBaker.Maps> BakeMaps(RemeshSourceTrees trees, RemeshNative.Geometry geometry,
            RemeshSettings options, CancellationToken token, RemeshBeauty beauty = null)
        {
            bool aoRays = beauty == null;
            return options.gpuProjection && (aoRays ? SourceAoBaker.GpuSupported : GpuBvh.Supported)
                ? RemeshBaker.BakeOverAsync(trees, geometry, geometry.tangents, options, token, beauty, gpuSourceAO: aoRays)
                : Task.Run(() => RemeshBaker.BakeOver(trees, geometry, geometry.tangents, options, token, beauty), token);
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
                    throw new InvalidOperationException($"'{mesh.name}' has only temporary UVs in UV0. Give it real UVs first, or choose another Target UV.");
                var uv = UvTopology.ReadUv(readable, channel);
                if (uv == null || uv.Length != readable.vertexCount) throw new InvalidOperationException($"'{mesh.name}' has no UV{channel}. Choose another Target UV" + (channel == 1 ? ", or make lightmap UVs for it." : "."));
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
                ? UiDialogs.SaveFileInProject("Save lit texture", result.name + "_Lit", "tga", "Where to save the baked light texture.")
                : UiDialogs.SaveFileInProject("Save texture AO", result.name + "_AO", "tga", "Where to save the baked occlusion texture.");
            if (string.IsNullOrEmpty(path)) return;
            running = true;
            // A script reload between the write and the import settings would leave the texture with the default ones.
            EditorApplication.LockReloadAssemblies();
            // Cancel from the strip stops a save that has not written yet; once the write starts it ends whole
            // (WholeFile), and the import of that whole file follows.
            var cts = new CancellationTokenSource(); cancellation = cts;
            var token = cts.Token;
            try {
                string absolute = Path.GetFullPath(path); byte[] tga = result.tga;
                await Task.Run(() => { token.ThrowIfCancellationRequested(); WholeFile.WriteAllBytes(absolute, tga); }, token);
                AssetDatabase.ImportAsset(path);
                TextureAssets.Configure(path, lighting ? TextureAssets.Kind.Color : TextureAssets.Kind.Linear, result.maps.size);
                result.savedPath = path;
                status = (UiState.Ok, "Saved " + Path.GetFileName(path) + ".");
            }
            catch (OperationCanceledException) { UvProgress.NoteCutShort(); status = (UiState.Skipped, "Cancelled: nothing was saved."); }
            catch (Exception ex) { UvProgress.NoteCutShort(); status = (UiState.Error, "Not saved: " + ex.Message); UvtLog.Error($"[{Name}] Save failed: " + ex.Message); }
            finally {
                EditorApplication.UnlockReloadAssemblies();
                if (ReferenceEquals(cancellation, cts)) cancellation = null;
                cts.Dispose();
                running = false; repaint?.Invoke();
            }
        }

        internal bool GetUvContent(List<MeshEntry> entries)
        {
            if (results.Count == 0) return false;
            entries.Add(results[Mathf.Clamp(resultIndex, 0, results.Count - 1)].entry);
            return true;
        }
        /// <param name="previewLod">The level the hub's LOD row shows; below 0 the result picked is shown whatever its level.</param>
        internal bool Get3DContent(List<MeshViewport3D.Item> items, int previewLod = -1)
        {
            if (results.Count == 0) return false;
            var r = results[Mathf.Clamp(resultIndex, 0, results.Count - 1)];
            // The hub's LOD row shows that level's result, or the model's own meshes where none was baked on it.
            if (previewLod >= 0 && r.entry != null && r.entry.lodIndex != previewLod) {
                int atLod = results.FindIndex(result => result.entry != null && result.entry.lodIndex == previewLod);
                if (atLod < 0) return false;
                resultIndex = atLod;
                r = results[atLod];
            }
            // Target geometry was captured in root-local coordinates during baking.
            items.Add(new MeshViewport3D.Item(r.mesh, Matrix4x4.identity, r.material ? Enumerable.Repeat(r.material, r.mesh.subMeshCount).ToArray() : null));

            return true;
        }
    }
}
