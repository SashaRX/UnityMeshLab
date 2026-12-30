using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// Writes a baked <see cref="RemeshPipeline"/> result to a new, uniquely named folder:
    /// the maps per node (five, or four where nothing emits; imported with the right texture settings), one material
    /// per node, the meshes and a prefab. A single-node (weld) result ships as an FBX
    /// when the FBX exporter package is present, otherwise as a mesh asset; a
    /// keep-hierarchy result is always mesh assets under a rebuilt root prefab.
    /// The shared footer can also replace a source FBX with the complete baked model.
    /// A failure before the file commits deletes the new output folder again.
    /// </summary>
    internal static class RemeshExporter
    {
        static readonly string[] MapNames = { "BaseColor", "Normal", "MetallicSmoothness", "Occlusion", "Emission" };
        const int EmissionMap = 4;
        // What the file of a result without a name is called.
        const string NoName = "Remesh";

        /// <summary>
        /// "<source asset folder>/remesh" when the source root resolves to an imported
        /// asset (a prefab/model instance, or any mesh asset under it), created if
        /// missing; null when the source is scene-only and a folder must be picked.
        /// </summary>
        public static string ResolveDefaultFolder(GameObject source) => ResolveDefaultFolder(AssetPathOf(source));

        static string AssetPathOf(GameObject source)
        {
            string assetPath = null;
            if (source) {
                assetPath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(source);
                if (string.IsNullOrEmpty(assetPath)) {
                    var filter = source.GetComponentInChildren<MeshFilter>();
                    if (filter && filter.sharedMesh) assetPath = AssetDatabase.GetAssetPath(filter.sharedMesh);
                }
            }
            return assetPath;
        }

        internal static string ResolveDefaultFolder(string assetPath)
        {
            string dir = FolderBeside(assetPath);
            if (dir == null) return null;
            string remesh = dir + "/remesh";
            if (!AssetDatabase.IsValidFolder(remesh)) AssetDatabase.CreateFolder(dir, "remesh");
            return AssetDatabase.IsValidFolder(remesh) ? remesh : null;
        }

        // The folder of an asset under Assets that a new folder can be made in; null for anything else.
        static string FolderBeside(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return null;
            string dir = Path.GetDirectoryName(assetPath);
            if (string.IsNullOrEmpty(dir)) return null;
            dir = dir.Replace('\\', '/');
            return dir.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) && AssetDatabase.IsValidFolder(dir) ? dir : null;
        }

        /// <summary>
        /// The folder a save of this result goes to, for the tab to say before it: nothing is created. With the number the
        /// save gives it where a folder of the name is there already (<see cref="ExportSteps"/> asks the same way). Null
        /// when the source is only in the scene, so the save asks for a folder.
        /// </summary>
        internal static string FolderToBe(string fbxPath, GameObject source, string resultName)
        {
            string dir = FolderBeside(fbxPath ?? AssetPathOf(source));
            if (dir == null) return null;
            string path = dir + "/remesh/" + SafeName(resultName, NoName) + "_Remesh";
            return AssetDatabase.IsValidFolder(path) ? AssetDatabase.GenerateUniqueAssetPath(path) : path;
        }

        /// <summary>Folder picker restricted to Assets; null with a reason when declined or invalid.</summary>
        public static string PickFolder(out string error)
        {
            error = null;
            string parent = UiDialogs.OpenFolder("Save Remesh Result", Application.dataPath, "");
            if (string.IsNullOrEmpty(parent)) return null;
            parent = parent.Replace('\\', '/');
            string assets = Application.dataPath.Replace('\\', '/');
            if (parent != assets && !parent.StartsWith(assets + "/", StringComparison.Ordinal)) {
                error = "Not saved: choose a folder inside Assets."; return null;
            }
            string relative = "Assets" + parent.Substring(assets.Length);
            // The folder panel can create a directory the AssetDatabase has not imported
            // yet; GenerateUniqueAssetPath/CreateFolder then fail on the unknown parent.
            if (!AssetDatabase.IsValidFolder(relative)) AssetDatabase.Refresh();
            if (!AssetDatabase.IsValidFolder(relative)) {
                error = "Not saved: Unity has not read the folder " + relative + " yet. Refresh the Project window and save again."; return null;
            }
            return relative;
        }

        /// <summary>Exports the baked result into a new folder under parentFolder and
        /// returns the status line. Throws after rolling the folder back on failure.</summary>
        public static string Export(RemeshPipeline pipeline, RemeshSettings settings, string parentFolder, string outputFbxPath = null, bool fbxModel = false)
        {
            string status = null;
            UiJob.RunToEnd(ExportSteps(pipeline, settings, parentFolder, outputFbxPath, fbxModel, said => status = said, sliced: false));
            return status;
        }

        /// <summary>
        /// <see cref="Export"/> in the steps of a job: the folder, the maps of each node encoded (on a worker when
        /// <paramref name="sliced"/>) then written and imported one map a step, the model a node a step, the materials,
        /// the FBX through <see cref="MeshAssetOperations.WriteModelResultSteps"/> (or the meshes), the prefab and the
        /// save, each a step. <paramref name="done"/> takes the status line. A failure throws after the folder is rolled
        /// back; a job cancelled before the FBX write rolls it back too, and from the write on Cancel waits for the end.
        /// <paramref name="saved"/> takes the path of the prefab, <paramref name="sourceReplaced"/> is told as soon as
        /// the original's FBX is the new model: what fails after that does not bring the original back.
        /// The pipeline's nodes must stand still until the steps end.
        /// </summary>
        internal static IEnumerator<float> ExportSteps(RemeshPipeline pipeline, RemeshSettings settings, string parentFolder,
            string outputFbxPath, bool fbxModel, Action<string> done, bool sliced, Action<string> saved = null, Action sourceReplaced = null)
        {
            if (pipeline.Nodes.Count == 0 || !pipeline.Has(RemeshPipeline.Stage.Bake)) throw new InvalidOperationException("There is no result to save: press Run All Stages first.");
            var run = new ExportRun {
                clean = SafeName(pipeline.ResultName, NoName),
                sourceOverwrite = !string.IsNullOrEmpty(outputFbxPath) && System.IO.File.Exists(outputFbxPath),
                sourceReplaced = sourceReplaced,
            };
            run.folder = AssetDatabase.GenerateUniqueAssetPath(parentFolder + "/" + run.clean + "_Remesh");
            bool ended = false, failed = false;
            try {
                using var body = ExportBody(run, pipeline, settings, parentFolder, outputFbxPath, fbxModel, sliced);
                while (true)
                {
                    bool more;
                    try { more = body.MoveNext(); }
                    catch (Exception e) {
                        failed = true;
                        ReportFailure(run.folder, run.createdFolder, run.sourceCommitted, e);
                        throw;
                    }
                    if (!more) break;
                    yield return body.Current;
                }
                ended = true;
                saved?.Invoke(run.folder + "/" + run.clean + ".prefab");
                done?.Invoke(run.status);
            }
            finally {
                // Left before the end without a failure: the job was cancelled. The steps hold Cancel from the FBX write
                // on; a job let go after it all the same leaves the source replaced, and RollBack keeps what it needs.
                if (!ended && !failed) RollBack(run);
                DestroyTemporary(run.temporary);
                if (run.model != null && run.model.scene.IsValid())
                    UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(run.model.scene);
            }
        }

        sealed class ExportRun
        {
            public string clean, folder, status;
            public bool sourceOverwrite, createdFolder, sourceCommitted;
            public Action sourceReplaced;
            public readonly List<Object> temporary = new List<Object>();
            public SavedModel model;

            // The FBX is written and in place; only over the original's own is there anything to tell.
            public void Committed()
            {
                if (!sourceOverwrite) return;
                sourceCommitted = true;
                sourceReplaced?.Invoke();
            }
        }

        static IEnumerator<float> ExportBody(ExportRun run, RemeshPipeline pipeline, RemeshSettings settings, string parentFolder,
            string outputFbxPath, bool fbxModel, bool sliced)
        {
            var model = run.model = new SavedModel(pipeline, settings, run.sourceOverwrite);
            string guid = AssetDatabase.CreateFolder(parentFolder, Path.GetFileName(run.folder));
            // Where it fails, Unity may answer with an ID of zeros, which names no place: the files would go to the root of the drive.
            string created = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(created)) throw new IOException("Could not create " + run.folder + ".");
            run.createdFolder = true;
            run.folder = created;
            var names = ExportNames(pipeline.Nodes, model.hierarchy, run.sourceOverwrite, outputFbxPath);
            yield return .02f;

            var nodes = pipeline.Nodes;
            var paths = new string[nodes.Count][];
            for (int i = 0; i < nodes.Count; ++i)
            {
                int node = i;
                using (var maps = WriteNodeMapsSteps(run.folder, model.hierarchy ? names[i] + "_" : "", nodes[i].maps, written => paths[node] = written,
                           sliced, .02f + .3f * i / nodes.Count, .3f / nodes.Count))
                    while (maps.MoveNext()) yield return maps.Current;
            }

            if (settings.normalizeSize && model.hierarchy)
                UvtLog.Warn("[Remesh export] A model saved with Keep hierarchy keeps the original's scale on its root: Normalize transform works on a single mesh only.");
            BeginResultModel(model, pipeline, names, run.sourceOverwrite, run.temporary);
            for (int i = 0; i < nodes.Count; ++i)
            {
                CreateNodeAssets(model, nodes[i], i, names[i], paths[i], run.sourceOverwrite, run.temporary);
                yield return .35f + .1f * (i + 1) / nodes.Count;
            }

            Object ping = null;
            using (var result = WriteResultModelSteps(model, run.folder, run.clean, names, outputFbxPath, fbxModel,
                       run.Committed, written => ping = written, sliced))
                while (result.MoveNext()) yield return .45f + .5f * result.Current;
            AssetDatabase.SaveAssets();
            EditorGUIUtility.PingObject(ping);
            // No step after this one: the files are kept, and a Cancel held through the write finds the steps over.
            run.status = ExportStatus(pipeline, run.folder, model);
            UvtLog.Info("[Remesh export] " + run.status);
        }

        static void RollBack(ExportRun run)
        {
            if (run.sourceCommitted)
            {
                UvtLog.Warn("[Remesh export] Cancelled after the source FBX was replaced; its maps and materials stay at " + run.folder + ".");
                return;
            }
            if (run.createdFolder && AssetDatabase.IsValidFolder(run.folder)) AssetDatabase.DeleteAsset(run.folder);
            UvtLog.Info("[Remesh export] Cancelled: nothing saved.");
        }

        sealed class SavedModel
        {
            public readonly Shader shader;
            public readonly bool urp, hierarchy, normalize, sourceOverwrite;
            public readonly Material[] materials;
            public readonly Mesh[] meshes;
            public GameObject root;
            public UnityEngine.SceneManagement.Scene scene;
            public bool twoSidedWarned;

            public SavedModel(RemeshPipeline pipeline, RemeshSettings settings, bool sourceOverwrite)
            {
                this.sourceOverwrite = sourceOverwrite;
                hierarchy = pipeline.IsHierarchy;
                normalize = settings.normalizeSize && !hierarchy && !sourceOverwrite;
                shader = ResolveShader(pipeline.Primary.maps.beauty, out urp);
                materials = new Material[pipeline.Nodes.Count];
                meshes = new Mesh[pipeline.Nodes.Count];
            }
        }

        static string[] ExportNames(IReadOnlyList<RemeshPipeline.Node> nodes, bool hierarchy, bool sourceOverwrite, string outputFbxPath)
        {
            var names = UniqueNames(nodes, hierarchy);
            if (!sourceOverwrite || nodes.Count != 1) return names;
            // Preserve the sub-asset file ID of a single-mesh FBX overwrite.
            var importedMeshes = new List<Mesh>();
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(outputFbxPath))
                if (asset is Mesh mesh) importedMeshes.Add(mesh);
            if (importedMeshes.Count == 1) names[0] = importedMeshes[0].name;
            return names;
        }

        // One node's maps: encoded, each given its place in the project, then written there (both on a worker when sliced),
        // then each importer configured in a step, whose reimport is the one import of the whole map.
        static IEnumerator<float> WriteNodeMapsSteps(string folder, string prefix, RemeshBaker.Maps maps, Action<string[]> written,
            bool sliced, float from, float span)
        {
            byte[][] encoded = null;
            if (sliced)
            {
                using var wait = UiJob.Wait("Encoding the maps", _ => EncodeAll(maps), bytes => encoded = bytes, from);
                while (wait.MoveNext()) yield return wait.Current;
            }
            else encoded = EncodeAll(maps);
            var paths = new string[MapNames.Length];
            for (int i = 0; i < paths.Length; ++i)
            {
                if (encoded[i] != null) paths[i] = PlaceMap(folder, prefix, i);
                yield return from + span * (i + 1) / (10f * paths.Length);
            }
            if (sliced)
            {
                // Cancel waits for the files: one still being written would stand in the way of taking the folder back.
                using (UiJob.HoldCancel())
                using (var wait = UiJob.Wait("Writing the maps", _ => { WriteMaps(paths, encoded); return true; }, _ => { }, from + span / 10f))
                    while (wait.MoveNext()) yield return wait.Current;
            }
            else WriteMaps(paths, encoded);
            for (int i = 0; i < paths.Length; ++i)
            {
                if (paths[i] != null) ConfigureMap(paths[i], i, maps.size);
                yield return from + span * (.1f + .9f * (i + 1) / paths.Length);
            }
            written(paths);
        }

        // Starts the model: its root; the nodes are added by CreateNodeAssets one at a time.
        static void BeginResultModel(SavedModel model, RemeshPipeline pipeline, string[] names, bool sourceOverwrite, List<Object> temporary)
        {
            string clean = SafeName(pipeline.ResultName, NoName);
            model.root = new GameObject(sourceOverwrite && !model.hierarchy ? names[0] : clean + "_LOD0");
            temporary.Add(model.root);
            // The steps yield while the model stands: it waits in a preview scene of its own, never in the user's
            // scene, where a save meanwhile would keep it. Its nodes join it there as they are parented to it.
            model.scene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(model.root, model.scene);
            model.root.transform.localScale = model.normalize || sourceOverwrite ? Vector3.one : pipeline.RootScale;
            model.root.transform.localRotation = model.normalize || sourceOverwrite ? Quaternion.identity : pipeline.RootRotation;
        }

        static void CreateNodeAssets(SavedModel model, RemeshPipeline.Node node, int index, string name,
            string[] paths, bool sourceOverwrite, List<Object> temporary)
        {
            var material = CreateMaterial(model.shader, model.urp, node.maps.beauty, name + "_Remesh", paths);
            model.materials[index] = material;
            temporary.Add(material);
            ConfigureTwoSidedMaterial(model, node, material);
            var mesh = Object.Instantiate(node.mesh);
            model.meshes[index] = mesh;
            mesh.name = sourceOverwrite ? name : name + "_LOD0";
            mesh.hideFlags = HideFlags.None;
            temporary.Add(mesh);
            if (model.normalize)
            {
                var linear = node.spaceToWorld;
                linear.SetColumn(3, new Vector4(0, 0, 0, 1));
                MeshTransform.BakeMatrix(mesh, linear);
            }
            var go = model.hierarchy ? new GameObject(name) : model.root;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = material;
            if (!model.hierarchy) return;
            go.transform.localPosition = node.localPosition;
            go.transform.localRotation = node.localRotation;
            go.transform.localScale = node.localScale;
            go.transform.SetParent(model.root.transform, false);
        }

        static void ConfigureTwoSidedMaterial(SavedModel model, RemeshPipeline.Node node, Material material)
        {
            if (!node.twoSided) return;
            if (material.HasProperty("_Cull"))
            {
                material.SetFloat("_Cull", (float)CullMode.Off);
                material.doubleSidedGI = true;
            }
            else if (!model.twoSidedWarned)
            {
                model.twoSidedWarned = true;
                UvtLog.Warn("[Remesh export] The source renders both sides, but " + model.shader.name + " has no two-sided mode; assign a two-sided shader to the result material or its back faces will be culled.");
            }
        }

        static IEnumerator<float> WriteResultModelSteps(SavedModel model, string folder, string clean, string[] names,
            string outputFbxPath, bool fbxModel, Action committed, Action<Object> written, bool sliced)
        {
            string prefabPath = Path.Combine(folder, clean + ".prefab").Replace('\\', '/');
            for (int i = 0; i < names.Length; ++i)
            {
                AssetDatabase.CreateAsset(model.materials[i], Path.Combine(folder, names[i] + ".mat").Replace('\\', '/'));
                yield return .1f * (i + 1) / names.Length;
            }
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (!model.hierarchy || outputFbxPath != null || fbxModel)
            {
                // The FBX identifier is separate from the readable .mat filename. ASCII survives Maya name conversion;
                // the index distinguishes parts even when their authored names collide after that conversion.
                for (int i = 0; i < names.Length; ++i) model.materials[i].name = "MeshLab_Remesh_" + i;
                try
                {
                    // From the write on, Cancel waits for the end: a replaced source with no prefab or a half-saved folder is worse than a wait.
                    using (UiJob.HoldCancel())
                    using (var fbx = ExportFbxSteps(outputFbxPath ?? Path.Combine(folder, clean + ".fbx").Replace('\\', '/'), model.root, model.materials, prefabPath,
                               model.normalize || model.sourceOverwrite, committed, written, sliced))
                        while (fbx.MoveNext()) yield return .1f + .9f * fbx.Current;
                }
                finally
                {
                    // The importer keeps the identifiers. The material is saved under its file's name: Unity warns of an asset named otherwise.
                    for (int i = 0; i < names.Length; ++i) if (model.materials[i]) model.materials[i].name = names[i];
                }
                yield break;
            }
#endif
            using (UiJob.HoldCancel())
            {
                for (int i = 0; i < names.Length; ++i)
                {
                    AssetDatabase.CreateAsset(model.meshes[i], Path.Combine(folder, names[i] + "_LOD0.asset").Replace('\\', '/'));
                    yield return .1f + .6f * (i + 1) / names.Length;
                }
                PrefabUtility.SaveAsPrefabAsset(model.root, prefabPath, out bool success);
                if (!success) throw new IOException("Prefab save failed.");
                written(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath));
            }
        }

        static string ExportStatus(RemeshPipeline pipeline, string folder, SavedModel model)
        {
            string status = "Saved to " + folder + (model.hierarchy ? ", " + RemeshPipeline.Count(pipeline.Nodes.Count, "part") + "." : ".");
            if (model.twoSidedWarned) return status + " The original shows both sides, and the result's shader cannot: give its material a two-sided shader (see the Console).";
            return pipeline.ResultTwoSided ? status + " Its material shows both sides, as the original's." : status;
        }

        static void ReportFailure(string folder, bool createdFolder, bool sourceCommitted, Exception error)
        {
            if (createdFolder && !sourceCommitted && AssetDatabase.IsValidFolder(folder)) AssetDatabase.DeleteAsset(folder);
            if (sourceCommitted) UvtLog.Error("[Remesh export] FBX committed; maps and materials retained at " + folder + ". Fix the import and reimport the FBX.");
            UvtLog.Error("[Remesh export] " + error);
        }

        static void DestroyTemporary(List<Object> temporary)
        {
            // Persistent assets are now owned by the AssetDatabase.
            foreach (var item in temporary.Where(item => item && !AssetDatabase.Contains(item)))
                Object.DestroyImmediate(item);
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        // The model ships as an FBX (geometry, split normals, UV0, tangents, vertex
        // colors); the material stays a curated asset next to it that the prefab
        // references. This is brand-new geometry in a uniquely created folder, not a
        // channel re-save of a source FBX, so the isolated-export core's same-vertex-
        // count snapshot contract does not apply; a failed export still rolls the
        // whole folder back.
        static IEnumerator<float> ExportFbxSteps(string fbxPath, GameObject root, Material[] materials, string prefabPath,
            bool normalizedTransforms, Action committed, Action<Object> written, bool sliced)
        {
            using (var write = MeshAssetOperations.WriteModelResultSteps(fbxPath, root, materials, normalizedTransforms, committed, null, sliced))
                while (write.MoveNext()) yield return .9f * write.Current;
            yield return .9f;
            var fbxRoot = AssetDatabase.LoadMainAssetAtPath(fbxPath) as GameObject;
            if (!fbxRoot) throw new IOException("FBX reimport failed.");
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(fbxRoot);
            try {
                // The FBX's own mesh/material links, remapped by identifier, survive a changed traversal order.
                // Never guess by count or node name: a bad import must not quietly save somebody else's atlas.
                ValidateImportedMaterials(instance, materials);
                PrefabUtility.SaveAsPrefabAsset(instance, prefabPath, out bool success);
                if (!success) throw new IOException("Prefab save failed.");
            }
            finally { Object.DestroyImmediate(instance); }
            written(fbxRoot);
        }
#endif

        internal static void ValidateImportedMaterials(GameObject root, IReadOnlyList<Material> materials)
        {
            var remaining = new HashSet<Material>(materials);
            var renderers = root.GetComponentsInChildren<MeshRenderer>(true);
            if (remaining.Count != materials.Count || renderers.Length != materials.Count)
                throw new IOException("The FBX parts do not match the baked materials.");
            foreach (var renderer in renderers)
            {
                var slots = renderer.sharedMaterials;
                var filter = renderer.GetComponent<MeshFilter>();
                if (!filter || !filter.sharedMesh || filter.sharedMesh.subMeshCount != 1 ||
                    slots.Length != 1 || !slots[0] || !remaining.Remove(slots[0]))
                    throw new IOException("The FBX material of '" + renderer.name + "' could not be matched to one baked part.");
            }
        }

        // ── pieces ──

        /// <summary>
        /// Why this project's render pipeline takes no result, or null: said before a run, since a run of minutes could
        /// only end in a save that fails.
        /// </summary>
        internal static string RenderPipelineProblem()
        {
            var pipeline = GraphicsSettings.currentRenderPipeline;
            return pipeline ? RenderPipelineProblem(pipeline.GetType().Name) : null;
        }

        /// <summary>The same for a render pipeline asset of this type.</summary>
        internal static string RenderPipelineProblem(string assetType)
        {
            if (assetType.Contains("Universal")) return null;
            string used = assetType.Contains("HDRenderPipeline") ? "HDRP" : assetType;
            return $"Remesh & Bake makes materials for the Built-in Render Pipeline and URP only. This project uses {used}, so a result could not be saved.";
        }

        internal static Shader ResolveShader(bool unlit, out bool urp)
        {
            urp = GraphicsSettings.currentRenderPipeline != null;
            if (RenderPipelineProblem() is string problem) throw new InvalidOperationException(problem);
            string shaderName = unlit ? (urp ? "Universal Render Pipeline/Unlit" : "Unlit/Texture")
                : urp ? "Universal Render Pipeline/Lit" : "Standard";
            var shader = Shader.Find(shaderName);
            if (!shader) throw new InvalidOperationException("Result shader is unavailable: " + shaderName);
            return shader;
        }

        // Node file names: the sanitized node name, made unique; the weld uses the
        // result name itself.
        static string[] UniqueNames(IReadOnlyList<RemeshPipeline.Node> nodes, bool hierarchy)
        {
            var names = new string[nodes.Count];
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < nodes.Count; ++i) {
                string clean = SafeName(nodes[i].name, hierarchy ? "Node" : NoName);
                string unique = clean;
                int suffix = 2;
                while (!used.Add(unique)) unique = clean + "_" + suffix++;
                names[i] = unique;
            }
            return names;
        }

        internal static string SafeName(string name, string fallback)
        {
            string clean = name ?? "";
            foreach (char c in Path.GetInvalidFileNameChars()) clean = clean.Replace(c, '_');
            clean = clean.Replace('/', '_').Replace('\\', '_');
            return string.IsNullOrWhiteSpace(clean) ? fallback : clean;
        }

        // Makes one of the five maps an asset, for its importer to take settings: with a stand-in of a few texels, since
        // an import of the whole map before its settings would only be done again after them. These are new exports in a
        // uniquely created folder, never source-asset writes.
        static string PlaceMap(string folder, string prefix, int index)
        {
            const int size = 4;
            bool emission = index == EmissionMap;
            string path = folder + "/" + prefix + MapNames[index] + (emission ? ".exr" : ".png");
            TextureAssets.WriteFile(path, emission ? TextureAssets.EncodeExr(new Color[size * size], size, size)
                : TextureAssets.EncodePng(new Color32[size * size], size, size));
            AssetDatabase.ImportAsset(path);
            return path;
        }

        static void WriteMaps(string[] paths, byte[][] encoded)
        {
            for (int i = 0; i < paths.Length; ++i) TextureAssets.WriteFile(paths[i], encoded[i]);
        }

        // Base color is sRGB, the normal map a normal map, the rest linear data.
        static void ConfigureMap(string path, int index, int size) =>
            TextureAssets.Configure(path, index == 0 ? TextureAssets.Kind.Color : index == 1 ? TextureAssets.Kind.NormalMap : TextureAssets.Kind.Linear, size);

        static Material CreateMaterial(Shader shader, bool urp, bool unlit, string name, string[] paths)
        {
            var material = new Material(shader) { name = name };
            var maps = new Texture[paths.Length];
            for (int i = 0; i < paths.Length; ++i)
                if (paths[i] != null) maps[i] = AssetDatabase.LoadAssetAtPath<Texture2D>(paths[i]);
            ConfigureMaterial(material, urp, unlit, maps);
            return material;
        }

        // Preview and export use the same shader, channels and strengths. Preview
        // textures are transient; exported ones are imported assets.
        internal static void ConfigureMaterial(Material material, bool urp, bool unlit, IReadOnlyList<Texture> maps)
        {
            material.SetTexture(urp ? "_BaseMap" : "_MainTex", maps[0]);
            string colorProperty = urp ? "_BaseColor" : "_Color";
            if (material.HasProperty(colorProperty)) material.SetColor(colorProperty, Color.white);
            if (unlit) {
                // One lit texture in, one texture out — the other maps still export
                // alongside for reference, but nothing samples them.
                return;
            }
            material.SetTexture("_BumpMap", maps[1]);
            material.SetTexture("_MetallicGlossMap", maps[2]);
            material.SetTexture("_OcclusionMap", maps[3]);
            material.SetTexture("_EmissionMap", maps[4]);
            material.SetColor("_EmissionColor", maps[4] ? Color.white : Color.black);
            material.SetFloat("_Metallic", maps[2] ? 1 : 0); material.SetFloat(urp ? "_Smoothness" : "_GlossMapScale", maps[2] ? 1 : 0);
            if (!urp) material.SetFloat("_Glossiness", 0);
            material.SetFloat("_BumpScale", 1); material.SetFloat("_OcclusionStrength", 1);
            SetKeyword(material, "_NORMALMAP", maps[1]);
            SetKeyword(material, "_EMISSION", maps[4]);
            SetKeyword(material, urp ? "_METALLICSPECGLOSSMAP" : "_METALLICGLOSSMAP", maps[2]);
            if (urp) SetKeyword(material, "_OCCLUSIONMAP", maps[3]);
        }

        /// <summary>Whether any texel gives light. The alpha says nothing: it is 1 all over. Safe on a worker.</summary>
        internal static bool Emits(Color[] emission)
        {
            foreach (var e in emission) if (e.r > 0 || e.g > 0 || e.b > 0) return true;
            return false;
        }

        static void SetKeyword(Material material, string keyword, bool enabled)
        {
            if (enabled) material.EnableKeyword(keyword); else material.DisableKeyword(keyword);
        }

        // The five maps' files, straight from the buffers (safe on a worker thread) and side by side; null for an emission that
        // gives no light, which the material does without.
        static byte[][] EncodeAll(RemeshBaker.Maps maps)
        {
            var bytes = new byte[MapNames.Length][];
            try { Parallel.For(0, bytes.Length, i => bytes[i] = Encode(maps, i)); }
            catch (AggregateException e) { ExceptionDispatchInfo.Capture(e.GetBaseException()).Throw(); }
            return bytes;
        }

        static byte[] Encode(RemeshBaker.Maps maps, int index)
        {
            if (index == EmissionMap && maps.emission?.Length == maps.size * maps.size && !Emits(maps.emission)) return null;
            var pixels = index == 0 ? maps.color : index == 1 ? maps.normal : index == 2 ? maps.metal : maps.ao;
            var bytes = index == EmissionMap
                ? TextureAssets.EncodeExr(maps.emission, maps.size, maps.size)
                : TextureAssets.EncodePng(pixels, maps.size, maps.size);
            // A missing or mis-sized buffer is a bake bug; say which map, and let the
            // export roll its folder back as it does for every other failure.
            if (bytes == null) throw new InvalidOperationException($"Map '{MapNames[index]}' has no {maps.size}×{maps.size} pixel buffer to write.");
            return bytes;
        }
    }
}
