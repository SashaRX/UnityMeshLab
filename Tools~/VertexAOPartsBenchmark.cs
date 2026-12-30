// Developer harness: Vertex AO baked whole (A) against baked in parts (B, as the tab does), on synthetic scenes and,
// when given, on a COPY of a real scene (Level_Plan). Writes one JSON report.
//
// Setup: copy this file into Assets/Editor of a scratch Unity 6000.2.6f2 project that references the package
// (or of a COPY of the game project for Level_Plan). It reaches the package's internals by reflection only and
// changes nothing in the package. It never saves a scene or an asset: synthetic scenes are built in an additive
// scene that is closed unsaved, the real scene is opened and left unsaved, meshes are only read.
//
// Batch (no -quit: the GPU bake needs the editor update; no -nographics: it needs a device):
//   Unity.exe -batchmode -projectPath P -executeMethod VertexAOPartsBenchmark.RunBatch
//     -aoBenchOut D:\Temp\ao-ab.json            report path (default: Temp/VertexAOPartsBenchmark.json)
//     [-aoBenchSamples 64]                      rays per vertex (the tab's default is 256)
//     [-aoBenchGpu 1]                           also time the GPU path (0: CPU only)
//     [-aoBenchScene Assets/.../Level_Plan.unity]   the real scene (a copy), opened unsaved
//     [-aoBenchRoot "Path/To/Root"]             its root in Hierarchy mode (default: the root with most renderers)
//     [-aoBenchMaxRadius 3] [-aoBenchRadiusMul 2]   settings for the real scene
//     [-aoBenchLevelFull 1]                     bake all of the real scene's parts too (long), not only windows
//     [-aoBenchWindows 3] [-aoBenchWindowSize 300]  whole-vs-parts windows on the real scene
// Interactive: Tools > Mesh Lab Bench > Vertex AO A-B (synthetic only, or the scene in EditorPrefs key
// VertexAOPartsBenchmark.Scene). Exit code in batch: 0 done, 1 failed (report holds the error).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;
using SashaRX.MeshLab;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

public static class VertexAOPartsBenchmark
{
    // ── Options ──
    sealed class Options
    {
        public string output = Path.Combine("Temp", "VertexAOPartsBenchmark.json");
        public int samples = 64;
        public bool gpu = true;
        public string scene;
        public string root;
        public float maxRadius = 3f;
        public float radiusMul = 2f;
        public bool levelFull;
        public int windows = 3;
        public int windowSize = 300;
        public bool batch;
    }

    // ── Reflection onto the package (internal types) ──
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    static Type ToolT, BatchT, CpuT, JobT, AccessT;
    static MethodInfo mBuild, mSettingsFor, mValidate, mDispose, mRead, mBake, mCorrect, mRelease, mRaw, mFace, mStartGpu, mReadableCopy, mGroundY;
    static FieldInfo fGroundBaseY;

    static List<string> Resolve()
    {
        var missing = new List<string>();
        var asm = typeof(VertexAOSettings).Assembly;
        T Need<T>(Func<T> get, string what) where T : class
        {
            T value = null;
            try { value = get(); } catch (Exception e) { missing.Add(what + ": " + e.Message); return null; }
            if (value == null) missing.Add(what);
            return value;
        }
        ToolT = Need(() => asm.GetType("SashaRX.MeshLab.VertexColorBakingTool"), "VertexColorBakingTool");
        AccessT = Need(() => asm.GetType("SashaRX.MeshLab.MeshAccess"), "MeshAccess");
        CpuT = Need(() => typeof(VertexAOBaker).GetNestedType("CpuBake", All), "VertexAOBaker.CpuBake");
        JobT = Need(() => typeof(VertexAOBaker).GetNestedType("GpuAOBakeJob", All), "VertexAOBaker.GpuAOBakeJob");
        fGroundBaseY = Need(() => typeof(VertexAOSettings).GetField("groundBaseY", All), "VertexAOSettings.groundBaseY");
        mGroundY = Need(() => typeof(VertexAOSettings).GetMethod("GroundY", All), "VertexAOSettings.GroundY");
        if (ToolT != null)
        {
            BatchT = Need(() => ToolT.GetNestedType("LodBakeBatch", All), "LodBakeBatch");
            mBuild = Need(() => ToolT.GetMethod("LodBatchSteps", All), "LodBatchSteps");
            mSettingsFor = Need(() => ToolT.GetMethod("SettingsFor", All), "SettingsFor");
            mValidate = Need(() => ToolT.GetMethod("TryValidateBakeWorkload", All), "TryValidateBakeWorkload");
            mDispose = Need(() => ToolT.GetMethod("DisposeBatchTemporaryMeshes", All), "DisposeBatchTemporaryMeshes");
        }
        if (CpuT != null)
        {
            mRead = Need(() => CpuT.GetMethod("Read", All), "CpuBake.Read");
            mBake = Need(() => CpuT.GetMethod("Bake", All), "CpuBake.Bake");
            mCorrect = Need(() => CpuT.GetMethod("Correct", All), "CpuBake.Correct");
            mRelease = Need(() => CpuT.GetMethod("Release", All), "CpuBake.Release");
            mRaw = Need(() => CpuT.GetMethod("Raw", All), "CpuBake.Raw");
            mFace = Need(() => CpuT.GetMethod("Face", All), "CpuBake.Face");
        }
        mStartGpu = Need(() => typeof(VertexAOBaker).GetMethods(All)
            .FirstOrDefault(m => m.Name == "StartGPUBake" && m.GetParameters().Length == 5), "StartGPUBake(5)");
        if (AccessT != null) mReadableCopy = Need(() => AccessT.GetMethod("ReadableCopy", All), "MeshAccess.ReadableCopy");
        return missing;
    }

    // A batch of the tab, read and written through its public fields.
    sealed class Batch
    {
        public readonly object raw;
        public Batch(object raw) { this.raw = raw; }
        public static Batch New(int lodIndex)
        {
            var b = new Batch(Activator.CreateInstance(BatchT, true));
            b.Set("lodIndex", lodIndex);
            return b;
        }
        object Get(string f) => BatchT.GetField(f, All).GetValue(raw);
        public void Set(string f, object v) => BatchT.GetField(f, All).SetValue(raw, v);
        public List<(Mesh mesh, Matrix4x4 transform)> Targets => (List<(Mesh, Matrix4x4)>)Get("targetMeshes");
        public List<(Mesh mesh, Matrix4x4 transform)> Occluders => (List<(Mesh, Matrix4x4)>)Get("occluderMeshes");
        public List<MeshEntry> Entries => (List<MeshEntry>)Get("targetEntries");
        public List<Mesh> Temporary => (List<Mesh>)Get("temporaryMeshesToDestroy");
        public int Renderable => (int)Get("renderableOccluderCount");
        public int Colliders => (int)Get("colliderOccluderCount");
        public float GroundBaseY => (float)Get("groundBaseY");
        public string Label => (string)BatchT.GetProperty("Label", All).GetValue(raw);
        public void Dispose() => mDispose.Invoke(null, new[] { raw });
    }

    static List<Batch> Build(object tool, List<MeshEntry> entries, VertexAOSettings settings)
    {
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(BatchT));
        var building = (IEnumerator)mBuild.Invoke(tool, new object[] { entries, settings, list });
        while (building.MoveNext()) { /* the job's steps, run in one go */ }
        return list.Cast<object>().Select(o => new Batch(o)).ToList();
    }

    static VertexAOSettings SettingsFor(Batch b, VertexAOSettings s) => (VertexAOSettings)mSettingsFor.Invoke(null, new object[] { b.raw, s });

    static (bool ok, string error) Validate(IEnumerable<Batch> batches)
    {
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(BatchT));
        foreach (var b in batches) list.Add(b.raw);
        var args = new object[] { list, null };
        bool ok = (bool)mValidate.Invoke(null, args);
        return (ok, (string)args[1]);
    }

    // ── Entry points ──
    [MenuItem("Tools/Mesh Lab Bench/Vertex AO A-B")]
    static void RunMenu()
    {
        var o = new Options { scene = EditorPrefs.GetString("VertexAOPartsBenchmark.Scene", null) };
        if (!string.IsNullOrEmpty(o.scene) && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        Start(o);
    }

    public static void RunBatch()
    {
        var o = new Options { batch = true };
        var args = Environment.GetCommandLineArgs();
        string Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        float F(string s, float d) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : d;
        int I(string s, int d) => int.TryParse(s, out var v) ? v : d;
        o.output = Arg("-aoBenchOut") ?? o.output;
        o.samples = I(Arg("-aoBenchSamples"), o.samples);
        o.gpu = I(Arg("-aoBenchGpu"), 1) != 0;
        o.scene = Arg("-aoBenchScene");
        o.root = Arg("-aoBenchRoot");
        o.maxRadius = F(Arg("-aoBenchMaxRadius"), o.maxRadius);
        o.radiusMul = F(Arg("-aoBenchRadiusMul"), o.radiusMul);
        o.levelFull = I(Arg("-aoBenchLevelFull"), 0) != 0;
        o.windows = I(Arg("-aoBenchWindows"), o.windows);
        o.windowSize = I(Arg("-aoBenchWindowSize"), o.windowSize);
        Start(o);
    }

    static IEnumerator running;
    static Dictionary<string, object> report;
    static Options options;

    static void Start(Options o)
    {
        if (running != null) { Debug.LogWarning("[AO bench] Already running."); return; }
        options = o;
        report = new Dictionary<string, object>
        {
            ["harness"] = "VertexAOPartsBenchmark",
            ["unity"] = Application.unityVersion,
            ["started"] = DateTime.UtcNow.ToString("o"),
            ["device"] = SystemInfo.graphicsDeviceName + " / " + SystemInfo.graphicsDeviceType,
            ["cpu"] = SystemInfo.processorType + " x" + SystemInfo.processorCount,
            ["samples"] = o.samples,
        };
        running = Main();
        EditorApplication.update += Step;
    }

    static void Step()
    {
        bool more;
        try { more = running.MoveNext(); }
        catch (Exception e)
        {
            report["error"] = e.ToString();
            Debug.LogError("[AO bench] Failed: " + e);
            more = false;
        }
        if (more) return;
        EditorApplication.update -= Step;
        running = null;
        report["finished"] = DateTime.UtcNow.ToString("o");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(options.output)));
        File.WriteAllText(options.output, Json.Write(report));
        Debug.Log("[AO bench] Report: " + Path.GetFullPath(options.output));
        if (options.batch) EditorApplication.Exit(report.ContainsKey("error") ? 1 : 0);
    }

    static IEnumerator Main()
    {
        var missing = Resolve();
        if (missing.Count > 0) throw new InvalidOperationException("Package members not found (does this script belong to the package's version?): " + string.Join("; ", missing));
        report["gpuAvailable"] = SystemInfo.supportsComputeShaders && options.gpu;
        report["limits"] = new Dictionary<string, object>
        {
            ["meshesPerPart"] = ToolConst("MaxMeshesPerLodBatch"),
            ["verticesPerPart"] = ToolConst("MaxVerticesPerLodBatch"),
            ["indicesPerPart"] = ToolConst("MaxIndicesPerLodBatch"),
            ["targetVerticesPerBake"] = ToolConst("MaxTargetVerticesPerBake"),
            ["targetsPerPart"] = ToolConst("MaxTargetsPerPart"),
        };

        var scenarios = new List<object>();
        report["synthetic"] = scenarios;
        foreach (var make in new Func<Synthetic>[] { Grid, Terraces, SelfOnlyCrowd, CollisionWalls })
        {
            var s = make();
            var result = new Dictionary<string, object> { ["name"] = s.name, ["about"] = s.about };
            scenarios.Add(result);
            try
            {
                var it = AB(s.entries, s.settings, s.tool, result, wholeFits: true);
                while (it.MoveNext()) yield return null;
            }
            finally { s.Close(); }
            yield return null;
        }

        report["extentSweep"] = ExtentSweep();
        yield return null;

        if (!string.IsNullOrEmpty(options.scene))
        {
            var level = new Dictionary<string, object>();
            report["level"] = level;
            var it = Level(level);
            while (it.MoveNext()) yield return null;
        }
    }

    static object ToolConst(string name) => ToolT.GetField(name, All)?.GetValue(null);

    // ── Synthetic scenes ──
    sealed class Synthetic
    {
        public string name, about;
        public Scene scene;
        public GameObject root;
        public object tool;
        public List<MeshEntry> entries = new List<MeshEntry>();
        public VertexAOSettings settings;
        public readonly List<Mesh> meshes = new List<Mesh>();
        public void Close()
        {
            foreach (var m in meshes) if (m != null) Object.DestroyImmediate(m);
            if (scene.IsValid()) EditorSceneManager.CloseScene(scene, true);
        }
    }

    static Synthetic NewSynthetic(string name, string about, VertexAOSettings settings)
    {
        var s = new Synthetic { name = name, about = about, settings = settings };
        s.scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
        s.root = new GameObject("AoBench_" + name);
        SceneManager.MoveGameObjectToScene(s.root, s.scene);
        s.tool = Activator.CreateInstance(ToolT, true);
        return s;
    }

    static VertexAOSettings Settings(VertexAOOccluderMode mode, float maxRadius, float mul, bool collision = false) => new VertexAOSettings
    {
        sampleCount = options.samples, maxRadius = maxRadius, occluderMode = mode, occluderRadiusMultiplier = mul,
        includeCollisionOccluders = collision, groundPlane = true, groundOffset = 0.01f, intensity = 1f,
        backfaceCulling = true, cosineWeighted = true, useGPU = options.gpu,
    };

    // A box of n×n quads a side: enough vertices for AO to vary along its faces.
    static Mesh BoxMesh(Vector3 size, int n, string name)
    {
        var v = new List<Vector3>(); var nr = new List<Vector3>(); var t = new List<int>();
        Vector3[] normals = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
        foreach (var nrm in normals)
        {
            Vector3 u = Mathf.Abs(nrm.y) > .5f ? Vector3.right : Vector3.up;
            Vector3 w = Vector3.Cross(nrm, u);
            int start = v.Count;
            for (int i = 0; i <= n; i++)
            for (int j = 0; j <= n; j++)
            {
                Vector3 p = nrm * .5f + u * (i / (float)n - .5f) + w * (j / (float)n - .5f);
                v.Add(Vector3.Scale(p, size)); nr.Add(nrm);
            }
            for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                int a = start + i * (n + 1) + j, b = a + 1, c = a + n + 1, d = c + 1;
                t.AddRange(new[] { a, c, b, b, c, d });
            }
        }
        // Keep outward winding: flip any triangle whose face normal points inward.
        for (int k = 0; k < t.Count; k += 3)
        {
            var fn = Vector3.Cross(v[t[k + 1]] - v[t[k]], v[t[k + 2]] - v[t[k]]);
            if (Vector3.Dot(fn, nr[t[k]]) < 0) { int x = t[k + 1]; t[k + 1] = t[k + 2]; t[k + 2] = x; }
        }
        var mesh = new Mesh { name = name, hideFlags = HideFlags.DontSave };
        mesh.SetVertices(v); mesh.SetNormals(nr); mesh.SetTriangles(t, 0); mesh.RecalculateBounds();
        return mesh;
    }

    static GameObject Box(Synthetic s, string name, Vector3 position, Vector3 size, bool target, int n = 6, Quaternion? rotation = null)
    {
        var go = new GameObject(name);
        go.transform.SetParent(s.root.transform, false);
        go.transform.localPosition = position;
        go.transform.localRotation = rotation ?? Quaternion.identity;
        var mesh = BoxMesh(size, n, name);
        s.meshes.Add(mesh);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>();
        if (target)
            s.entries.Add(new MeshEntry { lodIndex = 0, renderer = r, meshFilter = go.GetComponent<MeshFilter>(), originalMesh = mesh, fbxMesh = mesh, include = true });
        return go;
    }

    static Synthetic Grid()
    {
        var s = NewSynthetic("grid", "20x20 crates (0.5-2 m) 2.5 m apart, 6 long walls across part borders as occluders, one 30 m slab target; SameRootNearby x2, Max Radius 3",
            Settings(VertexAOOccluderMode.SameRootNearby, 3f, 2f));
        var rnd = new System.Random(1);
        for (int x = 0; x < 20; x++)
        for (int z = 0; z < 20; z++)
        {
            var size = new Vector3(.5f + (float)rnd.NextDouble() * 1.5f, .5f + (float)rnd.NextDouble() * 1.5f, .5f + (float)rnd.NextDouble() * 1.5f);
            Box(s, $"Crate_{x}_{z}", new Vector3(x * 2.5f, size.y * .5f, z * 2.5f), size, true);
        }
        for (int i = 0; i < 6; i++)
            Box(s, $"Wall_{i}", new Vector3(i * 9f + 3.7f, 1.5f, 24f), new Vector3(.3f, 3f, 50f), false, 12);
        Box(s, "Slab", new Vector3(24f, -.25f, 24f), new Vector3(30f, .5f, 30f), true, 24);
        return s;
    }

    static Synthetic Terraces()
    {
        var s = NewSynthetic("terraces", "3 plateaus (tops at 0, 5, 12 m), 150 crates on each; tests one ground for every part (B) against each part's own ground (B-localGround)",
            Settings(VertexAOOccluderMode.SameRootNearby, 3f, 2f));
        var rnd = new System.Random(2);
        float[] tops = { 0f, 5f, 12f };
        for (int p = 0; p < 3; p++)
        {
            float ox = p * 40f;
            if (tops[p] > 0f) Box(s, $"Plateau_{p}", new Vector3(ox + 15f, tops[p] * .5f, 15f), new Vector3(34f, tops[p], 34f), false, 16);
            for (int i = 0; i < 150; i++)
            {
                var size = Vector3.one * (.6f + (float)rnd.NextDouble());
                Box(s, $"Crate_{p}_{i}", new Vector3(ox + (i % 12) * 2.6f, tops[p] + size.y * .5f, (i / 12) * 2.6f), size, true);
            }
        }
        return s;
    }

    static Synthetic SelfOnlyCrowd()
    {
        var s = NewSynthetic("selfOnly", "300 crates 1.4 m apart in Self Only, Max Radius 2: only the other baked meshes occlude",
            Settings(VertexAOOccluderMode.SelfOnly, 2f, 2f));
        for (int i = 0; i < 300; i++)
            Box(s, $"Crate_{i}", new Vector3((i % 20) * 1.4f, .5f, (i / 20) * 1.4f), Vector3.one, true);
        return s;
    }

    static Synthetic CollisionWalls()
    {
        var s = NewSynthetic("collision", "300 crates and 40 walls with _COL BoxColliders, Collision Occludes on; box proxies are made per part",
            Settings(VertexAOOccluderMode.SameRootNearby, 3f, 2f, collision: true));
        for (int i = 0; i < 300; i++)
            Box(s, $"Crate_{i}", new Vector3((i % 20) * 2.5f, .5f, (i / 20) * 2.5f), Vector3.one, true);
        for (int i = 0; i < 40; i++)
        {
            var wall = Box(s, $"Wall_{i}", new Vector3((i % 8) * 6.2f + 1.25f, 1f, (i / 8) * 7.5f + 1.25f), new Vector3(.2f, 2f, 2f), false);
            var col = new GameObject($"Wall_{i}_COL");
            col.transform.SetParent(wall.transform, false);
            var box = col.AddComponent<BoxCollider>();
            box.size = new Vector3(.2f, 2f, 2f);
        }
        return s;
    }

    // ── One A/B: plan, the variants, the comparisons ──
    sealed class Run
    {
        public string name;
        public Dictionary<Mesh, float[]> raw = new Dictionary<Mesh, float[]>(), face = new Dictionary<Mesh, float[]>();
        public Dictionary<string, object> stats = new Dictionary<string, object>();
    }

    static IEnumerator AB(List<MeshEntry> entries, VertexAOSettings settings, object tool, Dictionary<string, object> result, bool wholeFits)
    {
        int meshesBefore = Resources.FindObjectsOfTypeAll<Mesh>().Length;
        var clock = Stopwatch.StartNew();
        var parts = Build(tool, entries, settings);
        result["planMs"] = clock.Elapsed.TotalMilliseconds;
        int proxies = parts.Sum(p => p.Temporary.Count);
        result["plan"] = Plan(parts, settings);
        var whole = WholeOf(entries, parts);
        var reference = ReferenceOf(entries, whole, settings);
        result["wholeOccluders"] = whole.Occluders.Count;
        result["referenceOccluders"] = reference.Occluders.Count;
        var (wholeOk, wholeError) = Validate(new[] { whole });
        var (refOk, refError) = Validate(new[] { reference });
        result["wholeFits"] = wholeOk; if (!wholeOk) result["wholeRefused"] = wholeError;
        result["referenceFits"] = refOk; if (!refOk) result["referenceRefused"] = refError;
        var (partsOk, partsError) = Validate(parts);
        result["partsFit"] = partsOk; if (!partsOk) result["partsRefused"] = partsError;

        var partOf = new Dictionary<Mesh, int>();
        for (int i = 0; i < parts.Count; i++) foreach (var (m, _) in parts[i].Targets) partOf[m] = i;
        var border = BorderTargets(parts, settings);
        result["borderTargets"] = border.Count;

        var runs = new Dictionary<string, Run>();
        if (partsOk) runs["B_parts"] = CpuRun("B_parts", parts, settings);
        yield return null;
        if (partsOk && parts.Count > 1)
        {
            // Each part on its own targets' ground, as before all parts of a LOD shared one ground.
            var keep = parts.Select(p => p.GroundBaseY).ToList();
            foreach (var p in parts) p.Set("groundBaseY", float.NaN);
            runs["B_localGround"] = CpuRun("B_localGround", parts, settings);
            for (int i = 0; i < parts.Count; i++) parts[i].Set("groundBaseY", keep[i]);
            yield return null;
        }
        if (wholeOk) { runs["A_whole"] = CpuRun("A_whole", new List<Batch> { whole }, settings); yield return null; }
        if (refOk) { runs["R_reference"] = CpuRun("R_reference", new List<Batch> { reference }, settings); yield return null; }
        result["cpu"] = runs.ToDictionary(kv => kv.Key, kv => (object)kv.Value.stats);

        var cmp = new Dictionary<string, object>();
        void Compare(string label, string a, string b, string what)
        {
            if (!runs.ContainsKey(a) || !runs.ContainsKey(b)) return;
            cmp[label] = new Dictionary<string, object>
            {
                ["what"] = what,
                ["raw"] = Diff(runs[a].raw, runs[b].raw, border),
                ["faceCorrected"] = Diff(runs[a].face, runs[b].face, border),
            };
        }
        Compare("parts_vs_whole", "B_parts", "A_whole", "partition alone: same occluder set, batches split (part borders)");
        Compare("whole_vs_reference", "A_whole", "R_reference", "reach: occluders beyond a target's radius x Occluder Radius left out (same in the old code)");
        Compare("parts_vs_reference", "B_parts", "R_reference", "everything together");
        Compare("localGround_vs_parts", "B_localGround", "B_parts", "ground: each part's own ground against the LOD's one ground");
        result["compare"] = cmp;

        if (options.gpu && SystemInfo.supportsComputeShaders)
        {
            var gpu = new Dictionary<string, object>();
            result["gpu"] = gpu;
            if (partsOk) { var it = GpuRun(parts, settings, gpu, "B_parts"); while (it.MoveNext()) yield return null; }
            if (wholeOk) { var it = GpuRun(new List<Batch> { whole }, settings, gpu, "A_whole"); while (it.MoveNext()) yield return null; }
            if (partsOk) { var it = GpuCancel(parts, settings, gpu); while (it.MoveNext()) yield return null; }
        }
        result["cpuCancel"] = CpuCancel(parts, settings);

        // Release: every batch's temporary meshes (box proxies) go, and no mesh is left behind.
        foreach (var p in parts) p.Dispose();
        whole.Dispose(); reference.Dispose();
        int proxiesLeft = parts.Sum(p => p.Temporary.Count(m => m != null));
        int meshesAfter = Resources.FindObjectsOfTypeAll<Mesh>().Length;
        result["release"] = new Dictionary<string, object>
        {
            ["boxProxiesMade"] = proxies, ["boxProxiesLeft"] = proxiesLeft,
            ["meshObjectsBefore"] = meshesBefore, ["meshObjectsAfter"] = meshesAfter,
            ["leakedMeshObjects"] = meshesAfter - meshesBefore,
        };
    }

    static Dictionary<string, object> Plan(List<Batch> parts, VertexAOSettings settings)
    {
        var list = new List<object>();
        foreach (var p in parts)
        {
            var b = CombinedBounds(p.Targets);
            var extents = p.Targets.Select(t => CombinedBounds(new List<(Mesh, Matrix4x4)> { t }).extents.magnitude).ToList();
            list.Add(new Dictionary<string, object>
            {
                ["label"] = p.Label, ["targets"] = p.Targets.Count, ["renderable"] = p.Renderable, ["colliders"] = p.Colliders,
                ["vertices"] = p.Targets.Concat(p.Occluders).Sum(t => t.mesh != null ? (long)t.mesh.vertexCount : 0),
                ["extent"] = b.extents.magnitude, ["smallestTargetExtent"] = extents.DefaultIfEmpty().Min(), ["largestTargetExtent"] = extents.DefaultIfEmpty().Max(),
                ["groundY"] = mGroundY.Invoke(SettingsFor(p, settings), new object[] { b }),
            });
        }
        return new Dictionary<string, object> { ["parts"] = parts.Count, ["each"] = list };
    }

    // The whole LOD in one batch, with every occluder any part took (targets excluded): the partition alone differs.
    static Batch WholeOf(List<MeshEntry> entries, List<Batch> parts)
    {
        var whole = Batch.New(0);
        var targetKeys = new HashSet<string>();
        foreach (var p in parts)
            for (int i = 0; i < p.Targets.Count; i++)
            {
                whole.Targets.Add(p.Targets[i]); whole.Entries.Add(p.Entries[i]);
                targetKeys.Add(Key(p.Targets[i]));
            }
        var seen = new HashSet<string>();
        foreach (var p in parts)
            foreach (var o in p.Occluders)
                if (!targetKeys.Contains(Key(o)) && seen.Add(Key(o))) whole.Occluders.Add(o);
        return whole;
    }

    // The whole LOD with everything a ray could hit: the whole batch's occluders and every other renderer under the
    // root within Max Radius of a target.
    static Batch ReferenceOf(List<MeshEntry> entries, Batch whole, VertexAOSettings settings)
    {
        var reference = Batch.New(0);
        reference.Targets.AddRange(whole.Targets); reference.Entries.AddRange(whole.Entries);
        var keys = new HashSet<string>(whole.Targets.Select(Key));
        foreach (var o in whole.Occluders) if (keys.Add(Key(o))) reference.Occluders.Add(o);
        if (entries.Count == 0) return reference;
        var targetIds = new HashSet<int>(entries.Select(e => e.renderer.GetInstanceID()));
        var targetBounds = whole.Targets.Select(t => WorldBounds(t.mesh, t.transform)).ToList();
        float reach = settings.maxRadius > 0f ? settings.maxRadius * 1.01f + .01f : float.PositiveInfinity;
        foreach (var r in entries[0].renderer.transform.root.GetComponentsInChildren<MeshRenderer>())
        {
            if (!r.enabled || !r.gameObject.activeInHierarchy || targetIds.Contains(r.GetInstanceID()) || IsCollisionName(r.name)) continue;
            var mf = r.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) continue;
            var o = (mf.sharedMesh, r.transform.localToWorldMatrix);
            if (keys.Contains(Key(o))) continue;
            var b = WorldBounds(o.sharedMesh, o.localToWorldMatrix);
            if (targetBounds.Any(t => BoundsDistance(t, b) <= reach)) { reference.Occluders.Add(o); keys.Add(Key(o)); }
        }
        return reference;
    }

    // Targets within Max Radius of a target in another part: where a part border can change the answer.
    static HashSet<Mesh> BorderTargets(List<Batch> parts, VertexAOSettings settings)
    {
        var border = new HashSet<Mesh>();
        if (parts.Count < 2) return border;
        float reach = settings.maxRadius > 0f ? settings.maxRadius : float.PositiveInfinity;
        var all = new List<(Mesh mesh, Bounds bounds, int part)>();
        for (int i = 0; i < parts.Count; i++) foreach (var (m, x) in parts[i].Targets) all.Add((m, WorldBounds(m, x), i));
        foreach (var a in all)
            foreach (var b in all)
                if (a.part != b.part && BoundsDistance(a.bounds, b.bounds) <= reach) { border.Add(a.mesh); break; }
        return border;
    }

    // ── CPU runs, as the tab's CPU job: a batch read, baked, corrected and released at a time ──
    static Run CpuRun(string name, List<Batch> batches, VertexAOSettings settings)
    {
        var run = new Run { name = name };
        double read = 0, bake = 0, correct = 0;
        long vertices = 0;
        using (var sampler = new MemorySampler())
        {
            foreach (var b in batches)
            {
                var s = SettingsFor(b, settings);
                var clock = Stopwatch.StartNew();
                object cpu = mRead.Invoke(null, new object[] { b.Targets, b.Occluders, s });
                read += clock.Elapsed.TotalMilliseconds; clock.Restart();
                mBake.Invoke(cpu, new object[] { (Func<bool>)(() => false), null });
                bake += clock.Elapsed.TotalMilliseconds; clock.Restart();
                mCorrect.Invoke(cpu, new object[] { (Func<bool>)(() => false), null });
                correct += clock.Elapsed.TotalMilliseconds;
                vertices += (int)CpuT.GetProperty("VertexCount", All).GetValue(cpu);
                sampler.Mark();
                mRelease.Invoke(cpu, null);
                foreach (DictionaryEntry kv in (IDictionary)mRaw.Invoke(cpu, null)) run.raw[(Mesh)kv.Key] = (float[])kv.Value;
                foreach (DictionaryEntry kv in (IDictionary)mFace.Invoke(cpu, null)) run.face[(Mesh)kv.Key] = (float[])kv.Value;
            }
            run.stats["batches"] = batches.Count;
            run.stats["vertices"] = vertices;
            run.stats["readMs"] = read; run.stats["bakeMs"] = bake; run.stats["correctMs"] = correct;
            run.stats["totalMs"] = read + bake + correct;
            run.stats["peakWorkingSetDeltaMB"] = sampler.PeakWorkingSetDelta / 1048576.0;
            run.stats["peakManagedDeltaMB"] = sampler.PeakManagedDelta / 1048576.0;
        }
        return run;
    }

    // Cancel in the middle of a part's rays: Bake answers false, Release drops the geometry, nothing stays.
    static Dictionary<string, object> CpuCancel(List<Batch> parts, VertexAOSettings settings)
    {
        var b = parts.OrderByDescending(p => p.Targets.Count).First();
        int meshesBefore = Resources.FindObjectsOfTypeAll<Mesh>().Length;
        object cpu = mRead.Invoke(null, new object[] { b.Targets, b.Occluders, SettingsFor(b, settings) });
        int calls = 0;
        var clock = Stopwatch.StartNew();
        bool done = (bool)mBake.Invoke(cpu, new object[] { (Func<bool>)(() => ++calls > 512), null });
        double ms = clock.Elapsed.TotalMilliseconds;
        mRelease.Invoke(cpu, null);
        var geometry = CpuT.GetField("geometry", All).GetValue(cpu);
        var allVerts = geometry.GetType().GetProperty("AllVerts", All).GetValue(geometry);
        var bvh = CpuT.GetField("bvh", All)?.GetValue(cpu);
        return new Dictionary<string, object>
        {
            ["part"] = b.Label, ["stoppedEarly"] = !done, ["msToStop"] = ms,
            ["geometryReleased"] = allVerts == null && bvh == null,
            ["leakedMeshObjects"] = Resources.FindObjectsOfTypeAll<Mesh>().Length - meshesBefore,
        };
    }

    // ── GPU runs: the jobs one after another, as the tab runs them; their time holds the face-area correction too ──
    static IEnumerator GpuRun(List<Batch> batches, VertexAOSettings settings, Dictionary<string, object> into, string name)
    {
        var raw = new Dictionary<Mesh, float[]>();
        long gfxBefore = Profiler.GetAllocatedMemoryForGraphicsDriver(), gfxPeak = gfxBefore;
        int meshesBefore = Resources.FindObjectsOfTypeAll<Mesh>().Length;
        var clock = Stopwatch.StartNew();
        string error = null;
        using (var sampler = new MemorySampler())
        {
            foreach (var b in batches)
            {
                bool finished = false;
                Action<Dictionary<Mesh, float[]>> ok = r => { foreach (var kv in r) raw[kv.Key] = kv.Value; finished = true; };
                Action<string> fail = e => { error = e; finished = true; };
                var job = mStartGpu.Invoke(null, new object[] { b.Targets, b.Occluders, SettingsFor(b, settings), ok, fail });
                if (job == null) { error = error ?? "StartGPUBake returned null"; break; }
                while (!finished)
                {
                    gfxPeak = Math.Max(gfxPeak, Profiler.GetAllocatedMemoryForGraphicsDriver());
                    yield return null;
                }
                if (error != null) break;
            }
            into[name] = new Dictionary<string, object>
            {
                ["batches"] = batches.Count, ["totalMs"] = clock.Elapsed.TotalMilliseconds, ["error"] = error,
                ["meshesBaked"] = raw.Count,
                ["peakGraphicsDriverDeltaMB"] = (gfxPeak - gfxBefore) / 1048576.0,
                ["peakWorkingSetDeltaMB"] = sampler.PeakWorkingSetDelta / 1048576.0,
                ["leakedMeshObjects"] = Resources.FindObjectsOfTypeAll<Mesh>().Length - meshesBefore,
            };
        }
    }

    // Cancel a GPU job once it has dispatched: it ends, its buffers and its reload lock go.
    static IEnumerator GpuCancel(List<Batch> parts, VertexAOSettings settings, Dictionary<string, object> into)
    {
        var b = parts.OrderByDescending(p => p.Targets.Count).First();
        int meshesBefore = Resources.FindObjectsOfTypeAll<Mesh>().Length;
        long gfxBefore = Profiler.GetAllocatedMemoryForGraphicsDriver();
        bool completed = false; string error = null;
        Action<Dictionary<Mesh, float[]>> ok = r => completed = true;
        Action<string> fail = e => error = e;
        var job = mStartGpu.Invoke(null, new object[] { b.Targets, b.Occluders, SettingsFor(b, settings), ok, fail });
        if (job == null) { into["cancel"] = "StartGPUBake returned null"; yield break; }
        var running = JobT.GetProperty("IsRunning", All);
        var progress = JobT.GetProperty("Progress", All);
        // The meshes are read and the tree is built on a worker before the first dispatch.
        var waited = Stopwatch.StartNew();
        while ((float)progress.GetValue(job) <= 0f && (bool)running.GetValue(job) && waited.Elapsed.TotalSeconds < 120) yield return null;
        float at = (float)progress.GetValue(job);
        if (at <= 0f) error = error ?? "cancelled before the first dispatch: the release of buffers in use was not tried";
        var clock = Stopwatch.StartNew();
        JobT.GetMethod("Cancel", All).Invoke(job, null);
        while ((bool)running.GetValue(job)) yield return null;
        yield return null;
        GC.Collect();
        into["cancel"] = new Dictionary<string, object>
        {
            ["part"] = b.Label, ["cancelledAtProgress"] = at, ["msToStop"] = clock.Elapsed.TotalMilliseconds,
            ["completedAnyway"] = completed, ["error"] = error,
            ["buffersReleased"] = JobT.GetField("slots", All).GetValue(job) == null && JobT.GetField("gpuBvh", All).GetValue(job) == null,
            ["reloadLockReleased"] = !(bool)JobT.GetField("reloadLocked", All).GetValue(job),
            ["graphicsDriverDeltaMB"] = (Profiler.GetAllocatedMemoryForGraphicsDriver() - gfxBefore) / 1048576.0,
            ["leakedMeshObjects"] = Resources.FindObjectsOfTypeAll<Mesh>().Length - meshesBefore,
        };
    }

    // ── normal offset / min hit distance: the same cluster baked alone, then with a far dummy target ──
    static Dictionary<string, object> ExtentSweep()
    {
        var s = NewSynthetic("extentSweep", "", Settings(VertexAOOccluderMode.SelfOnly, 3f, 2f));
        try
        {
            for (int i = 0; i < 10; i++) Box(s, $"Crate_{i}", new Vector3((i % 5) * 1.3f, .5f, (i / 5) * 1.3f), Vector3.one, true, 8);
            var cluster = s.entries.Select(e => (e.originalMesh, e.renderer.transform.localToWorldMatrix)).ToList();
            var dummy = BoxMesh(Vector3.one * .1f, 1, "Dummy"); s.meshes.Add(dummy);
            var baseline = CpuOnce(cluster, s.settings);
            var rows = new List<object>();
            foreach (float d in new[] { 20f, 100f, 400f, 1500f })
            {
                var targets = new List<(Mesh, Matrix4x4)>(cluster) { (dummy, Matrix4x4.Translate(new Vector3(d, 0f, 0f))) };
                var raw = CpuOnce(targets, s.settings);
                rows.Add(new Dictionary<string, object>
                {
                    ["dummyAt"] = d, ["extent"] = CombinedBounds(targets).extents.magnitude,
                    ["clusterDiff"] = Diff(raw, baseline, new HashSet<Mesh>()),
                });
            }
            return new Dictionary<string, object>
            {
                ["about"] = "10 crates 0.3 m apart baked alone (extent ~3 m) and with a dummy target far away: normal offset and min hit distance go by each target's own size, so the crates keep their near contact shadow however large the batch is.",
                ["baselineExtent"] = CombinedBounds(cluster).extents.magnitude,
                ["rows"] = rows,
            };
        }
        finally { s.Close(); }
    }

    static Dictionary<Mesh, float[]> CpuOnce(List<(Mesh mesh, Matrix4x4 transform)> targets, VertexAOSettings settings)
    {
        object cpu = mRead.Invoke(null, new object[] { targets, new List<(Mesh, Matrix4x4)>(), settings });
        mBake.Invoke(cpu, new object[] { (Func<bool>)(() => false), null });
        mRelease.Invoke(cpu, null);
        var r = new Dictionary<Mesh, float[]>();
        foreach (DictionaryEntry kv in (IDictionary)mRaw.Invoke(cpu, null)) r[(Mesh)kv.Key] = (float[])kv.Value;
        return r;
    }

    // ── The real scene (a copy): the plan of all its targets, the parts baked, A/B on windows of it ──
    static IEnumerator Level(Dictionary<string, object> level)
    {
        level["scene"] = options.scene;
        var scene = EditorSceneManager.OpenScene(options.scene, OpenSceneMode.Single);
        GameObject root = null;
        if (!string.IsNullOrEmpty(options.root)) root = GameObject.Find(options.root);
        if (root == null)
            root = scene.GetRootGameObjects().OrderByDescending(g => g.GetComponentsInChildren<MeshRenderer>(true).Length).FirstOrDefault();
        if (root == null) throw new InvalidOperationException("No root in " + options.scene);
        level["root"] = root.name;

        // Hierarchy mode on the root, as the tab gathers it: active renderers with a mesh, collision nodes left out.
        var copies = new List<Mesh>();
        var all = new List<MeshEntry>();
        try
        {
            foreach (var r in root.GetComponentsInChildren<MeshRenderer>(false))
            {
                var mf = r.GetComponent<MeshFilter>();
                if (!r.enabled || mf == null || mf.sharedMesh == null || IsCollisionName(r.name)) continue;
                // A copy per target: the tab keys answers by mesh, and an instanced mesh would share one answer.
                var copy = (Mesh)mReadableCopy.Invoke(null, new object[] { mf.sharedMesh });
                copy.name = mf.sharedMesh.name; copy.hideFlags = HideFlags.HideAndDontSave;
                copies.Add(copy);
                all.Add(new MeshEntry { lodIndex = 0, renderer = r, meshFilter = mf, originalMesh = copy, fbxMesh = copy, include = true });
            }
            level["targets"] = all.Count;
            level["targetVertices"] = all.Sum(e => (long)e.originalMesh.vertexCount);
            var settings = Settings(VertexAOOccluderMode.SameRootNearby, options.maxRadius, options.radiusMul);
            level["settings"] = new Dictionary<string, object> { ["maxRadius"] = options.maxRadius, ["occluderRadius"] = options.radiusMul };

            var tool = Activator.CreateInstance(ToolT, true);
            ToolT.GetField("hierarchyMode", All).SetValue(tool, true);
            ToolT.GetField("hierarchyRoot", All).SetValue(tool, root);

            var clock = Stopwatch.StartNew();
            List<Batch> parts;
            using (var sampler = new MemorySampler())
            {
                parts = Build(tool, all, settings);
                level["planMs"] = clock.Elapsed.TotalMilliseconds;
                level["planPeakWorkingSetDeltaMB"] = sampler.PeakWorkingSetDelta / 1048576.0;
            }
            var plan = Plan(parts, settings);
            level["plan"] = new Dictionary<string, object>
            {
                ["parts"] = parts.Count,
                ["maxTargetsInPart"] = parts.Max(p => p.Targets.Count),
                ["maxOccludersInPart"] = parts.Max(p => p.Occluders.Count),
                ["occludersTotal"] = parts.Sum(p => p.Occluders.Count),
                ["each"] = plan["each"],
            };
            var (ok, error) = Validate(parts);
            level["partsFit"] = ok; if (!ok) level["partsRefused"] = error;
            var whole = WholeOf(all, parts);
            var (wholeOk, wholeError) = Validate(new[] { whole });
            level["wholeMeshes"] = whole.Targets.Count + whole.Occluders.Count;
            level["wholeFits"] = wholeOk; if (!wholeOk) level["wholeRefused"] = wholeError;
            yield return null;

            if (options.levelFull && ok)
            {
                var run = CpuRun("B_parts", parts, settings);
                level["fullCpu"] = run.stats;
                yield return null;
                if (options.gpu && SystemInfo.supportsComputeShaders)
                {
                    var gpu = new Dictionary<string, object>();
                    level["fullGpu"] = gpu;
                    var it = GpuRun(parts, settings, gpu, "B_parts");
                    while (it.MoveNext()) yield return null;
                }
            }
            foreach (var p in parts) p.Dispose();

            // Windows: the targets nearest a seed, small enough to bake whole within the limits.
            var windows = new List<object>();
            level["windows"] = windows;
            var rnd = new System.Random(7);
            for (int w = 0; w < options.windows && all.Count > 0; w++)
            {
                var seed = all[rnd.Next(all.Count)];
                var c = seed.renderer.bounds.center;
                int size = Math.Min(options.windowSize, all.Count);
                Dictionary<string, object> result = null;
                while (size >= 129)
                {
                    var window = all.OrderBy(e => (e.renderer.bounds.center - c).sqrMagnitude).Take(size).ToList();
                    var probe = Build(tool, window, settings);
                    var (fits, _) = Validate(new[] { WholeOf(window, probe) });
                    foreach (var p in probe) p.Dispose();
                    if (!fits) { size = size * 3 / 4; continue; }
                    result = new Dictionary<string, object> { ["seed"] = seed.renderer.name, ["targets"] = size };
                    windows.Add(result);
                    var it = AB(window, settings, tool, result, wholeFits: true);
                    while (it.MoveNext()) yield return null;
                    break;
                }
                if (result == null) windows.Add(new Dictionary<string, object> { ["seed"] = seed.renderer.name, ["skipped"] = "no window over 128 targets fits whole within the limits" });
            }
        }
        finally
        {
            foreach (var m in copies) if (m != null) Object.DestroyImmediate(m);
        }
    }

    // ── Differences between two runs, per vertex ──
    static Dictionary<string, object> Diff(Dictionary<Mesh, float[]> a, Dictionary<Mesh, float[]> b, HashSet<Mesh> border)
    {
        var allD = new List<float>(); var borderD = new List<float>(); var innerD = new List<float>();
        int missing = 0;
        foreach (var kv in a)
        {
            if (!b.TryGetValue(kv.Key, out var other) || other.Length != kv.Value.Length) { missing++; continue; }
            var into = border.Contains(kv.Key) ? borderD : innerD;
            for (int i = 0; i < other.Length; i++) { float d = Math.Abs(kv.Value[i] - other[i]); allD.Add(d); into.Add(d); }
        }
        return new Dictionary<string, object>
        {
            ["meshesMissing"] = missing, ["all"] = Stats(allD), ["borderTargets"] = Stats(borderD), ["innerTargets"] = Stats(innerD),
        };
    }

    static Dictionary<string, object> Stats(List<float> d)
    {
        if (d.Count == 0) return new Dictionary<string, object> { ["vertices"] = 0 };
        d.Sort();
        double sum = 0, sq = 0; int over02 = 0, over05 = 0;
        foreach (var x in d) { sum += x; sq += x * x; if (x > .02f) over02++; if (x > .05f) over05++; }
        float P(double q) => d[Math.Min(d.Count - 1, (int)(q * d.Count))];
        return new Dictionary<string, object>
        {
            ["vertices"] = d.Count, ["meanAbs"] = sum / d.Count, ["rmse"] = Math.Sqrt(sq / d.Count),
            ["p95"] = P(.95), ["p99"] = P(.99), ["max"] = d[d.Count - 1],
            ["over0.02"] = over02 / (double)d.Count, ["over0.05"] = over05 / (double)d.Count,
        };
    }

    // ── Small helpers ──
    static string Key((Mesh mesh, Matrix4x4 transform) o)
    {
        var p = o.transform.GetColumn(3);
        return o.mesh.GetInstanceID() + "|" + o.transform.GetHashCode() + "|" + p.x.ToString("R") + "," + p.y.ToString("R") + "," + p.z.ToString("R");
    }

    static bool IsCollisionName(string name)
    {
        var n = name.ToLowerInvariant();
        return n.EndsWith("_col") || n.Contains("_col_") || n.EndsWith("_collider") || n.EndsWith("_collision");
    }

    static Bounds WorldBounds(Mesh mesh, Matrix4x4 m)
    {
        var b = mesh.bounds;
        var world = new Bounds(m.MultiplyPoint3x4(b.center), Vector3.zero);
        for (int i = 0; i < 8; i++)
            world.Encapsulate(m.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1))));
        return world;
    }

    static Bounds CombinedBounds(IEnumerable<(Mesh mesh, Matrix4x4 transform)> items)
    {
        bool any = false; var all = new Bounds();
        foreach (var (mesh, m) in items)
        {
            if (mesh == null) continue;
            var b = WorldBounds(mesh, m);
            if (!any) { all = b; any = true; } else all.Encapsulate(b);
        }
        return all;
    }

    static float BoundsDistance(Bounds a, Bounds b)
    {
        var d = Vector3.Max(Vector3.zero, Vector3.Max(a.min - b.max, b.min - a.max));
        return d.magnitude;
    }

    // Peak process working set and managed heap above the start, sampled every 10 ms on a thread of its own.
    sealed class MemorySampler : IDisposable
    {
        readonly long ws0, gc0;
        long wsPeak, gcPeak;
        volatile bool stop;
        readonly Thread thread;
        public MemorySampler()
        {
            var p = Process.GetCurrentProcess();
            ws0 = wsPeak = p.WorkingSet64; gc0 = gcPeak = GC.GetTotalMemory(false);
            thread = new Thread(() =>
            {
                while (!stop) { Mark(); Thread.Sleep(10); }
            }) { IsBackground = true };
            thread.Start();
        }
        public void Mark()
        {
            using (var p = Process.GetCurrentProcess())
            {
                long ws = p.WorkingSet64, gc = GC.GetTotalMemory(false);
                if (ws > Interlocked.Read(ref wsPeak)) Interlocked.Exchange(ref wsPeak, ws);
                if (gc > Interlocked.Read(ref gcPeak)) Interlocked.Exchange(ref gcPeak, gc);
            }
        }
        public long PeakWorkingSetDelta => Interlocked.Read(ref wsPeak) - ws0;
        public long PeakManagedDelta => Interlocked.Read(ref gcPeak) - gc0;
        public void Dispose() { stop = true; thread.Join(200); }
    }

    // A JSON writer for dictionaries, lists, strings, numbers and booleans.
    static class Json
    {
        public static string Write(object value) { var sb = new StringBuilder(); W(sb, value, 0); return sb.ToString(); }
        static void W(StringBuilder sb, object v, int depth)
        {
            string pad = new string(' ', depth * 2), inner = new string(' ', (depth + 1) * 2);
            switch (v)
            {
                case null: sb.Append("null"); break;
                case string s: sb.Append('"').Append(s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "")).Append('"'); break;
                case bool b: sb.Append(b ? "true" : "false"); break;
                case float f: sb.Append(float.IsFinite(f) ? f.ToString("R", CultureInfo.InvariantCulture) : "null"); break;
                case double d: sb.Append(double.IsFinite(d) ? d.ToString("R", CultureInfo.InvariantCulture) : "null"); break;
                case IDictionary dict:
                    sb.Append("{\n"); bool first = true;
                    foreach (DictionaryEntry kv in dict)
                    {
                        if (!first) sb.Append(",\n"); first = false;
                        sb.Append(inner); W(sb, kv.Key.ToString(), 0); sb.Append(": "); W(sb, kv.Value, depth + 1);
                    }
                    sb.Append('\n').Append(pad).Append('}'); break;
                case IEnumerable list:
                    sb.Append("[\n"); bool head = true;
                    foreach (var item in list) { if (!head) sb.Append(",\n"); head = false; sb.Append(inner); W(sb, item, depth + 1); }
                    sb.Append('\n').Append(pad).Append(']'); break;
                default: sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture)); break;
            }
        }
    }
}
