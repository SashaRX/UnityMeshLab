using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    public enum MeshLabFbxFormat { Binary, ASCII }

    class MeshLabProjectSettings : ScriptableObject
    {
        const string AssetPath = "ProjectSettings/MeshLabSettings.asset";

        // ── Repack defaults ──
        public int atlasResolution = 256;
        // Texels per meter of a new model's lightmap layout, where UV2 Transfer sizes it by density (its default).
        public float lightmapDensity = 10f;
        public int shellPaddingPx  = 2;
        public int borderPaddingPx = 0;
        public bool repackPerMesh;

        // ── Output ──
        // Set nowhere and read by no tab: it only travels with the pipeline's settings into a model's sidecar. Kept so
        // that files saved with it read as they are.
        public string savePath = "Assets/UnityMeshLab/Output";
        public MeshLabFbxFormat fbxFormat = MeshLabFbxFormat.Binary;

        // ── UV2 pipeline ──
        public bool sidecarMode;

        // ── Vertex AO defaults ──
        public int aoChannelType;   // 0=VertexColor, 1-5=UV0-UV4
        public int aoChannelComp;   // 0=R/X, 1=G/Y, 2=B, 3=A, 4=RGB

        // ── Prepare ──
        // What the Colliders step gives each collider's object so a game knows its surface
        // (a component by type name, its asset field, the asset type) and the surface words.
        [SerializeField] internal SurfaceBindingSettings surfaceBinding = new SurfaceBindingSettings();
        // The components the Prefab step puts on each object with a LODGroup (a lightmapper's LOD
        // sharing, say), by full or short type name; the package names none itself.
        [SerializeField] internal List<string> lodGroupComponents = new List<string>();
        // Which steps a target takes and with what settings: the first recipe whose name and
        // folder patterns match it (PrepareRecipe); one for SM_ models to begin with.
        [SerializeField] internal List<PrepareRecipe> recipes = new List<PrepareRecipe> { PrepareRecipe.StaticMeshes() };
        // The recipes' format, so a recipe saved before a field existed gets that field's default
        // once (MigrateRecipes); 1 added Validate and its requirements, 2 Fix and its clamp limit,
        // 3 the Prefab step's Static, 4 its LOD group components, 5 the scene cleanup, 6 the level of a
        // missing lightmap UV and a name for the recipe that took every model by naming none.
        const int RecipesVersion = 7;
        [SerializeField] int recipesVersion;
        // The importer preset before recipes (1.2.112): read once, moved into a recipe (MoveLegacyPreset).
        [SerializeField] internal UnityEditor.Presets.Preset importerPreset;
        [SerializeField] internal bool presetLodScreenPercentages;

        // ── Light probes ──
        // How the project's scenes are laid out for light probe placement: zones, the shell, objects, glass, the player's layer.
        [SerializeField] internal ProbeSceneRules probeScene = new ProbeSceneRules();

        // The probes and Visibility live in assemblies of their own that cannot see these settings: they read the rules here.
        [InitializeOnLoadMethod]
        static void ShareProbeSceneRules() => ProbeSceneRules.ProjectSource = () => Instance.probeScene;

        // ── Visibility ──
        // The player whose eyes the Visibility tab looks through.
        [SerializeField] internal VisibilityPlayer visibilityPlayer = new VisibilityPlayer();

        [InitializeOnLoadMethod]
        static void ShareVisibilityPlayer() => VisibilityPlayer.ProjectSource = () => Instance.visibilityPlayer;

        // ── Developer UI ──
        // When true, the UV2 Transfer tool exposes diagnostic / benchmarking
        // sections (Parameter Sweep, Log Filters, UV0 Analysis & Fix, the
        // SymSplit "Split the other LODs too (debug)" toggle, Skip SymSplit
        // diagnostic). Off by default — keeps the day-to-day UI minimal for
        // production users. Toggleable per project from Project Settings ▸
        // Mesh Lab ▸ Debug.
        public bool showDebugUI;

        // Additive project-local module settings; stable IDs preserve existing assets.
        public List<string> disabledToolIds = new List<string>();
        public List<string> disabledLibraryIds = new List<string>();
        internal static event Action ModulesChanged;
        // Raised when a setting is changed in Project Settings (the Prepare tab reads its recipes again).
        internal static event Action Changed;

        // A settings file saved before the field existed, or one edited to nothing, gives the default.
        internal float StartDensity => lightmapDensity > 0f ? lightmapDensity : 10f;

        static MeshLabProjectSettings s_Instance;

        /// <summary>Whether this project has settings of its own: reading <see cref="Instance"/> writes the file where there is none.</summary>
        internal static bool Exists => s_Instance != null || System.IO.File.Exists(AssetPath);

        // An import worker can outlive a mode switch that kept the postprocessor compiled.
        // Only a sidecar with UV entries needs this read. Do not migrate or save settings from a worker.
        internal static bool SidecarModeForImport()
        {
            if (!AssetDatabase.IsAssetImportWorkerProcess()) return Instance.sidecarMode;
            if (!System.IO.File.Exists(AssetPath)) return false;
            var loaded = UnityEditorInternal.InternalEditorUtility.LoadSerializedFileAndForget(AssetPath);
            if (loaded == null) return false;
            try { return loaded.Length > 0 && loaded[0] is MeshLabProjectSettings current && current.sidecarMode; }
            finally { foreach (var item in loaded) if (item != null) DestroyImmediate(item); }
        }

        // The object keeps itself from being unloaded (HideAndDontSave), and a reload of the scripts clears the field that
        // holds it: the next read loads another from the file, which may have changed meanwhile. The one of before is let go,
        // for Unity's next unload of what nothing refers to, or each reload would leave one more behind. It is not destroyed:
        // a window closing after this event still reads its settings from it.
        [InitializeOnLoadMethod]
        static void LetGoOnReload() => AssemblyReloadEvents.beforeAssemblyReload += () =>
        {
            if (s_Instance != null) s_Instance.hideFlags &= ~HideFlags.DontUnloadUnusedAsset;
        };

        public static MeshLabProjectSettings Instance
        {
            get
            {
                if (s_Instance != null) return s_Instance;
                var objs = UnityEditorInternal.InternalEditorUtility
                    .LoadSerializedFileAndForget(AssetPath);
                if (objs != null && objs.Length > 0)
                    s_Instance = objs[0] as MeshLabProjectSettings;
                bool created = s_Instance == null;
                if (created)
                {
                    s_Instance = CreateInstance<MeshLabProjectSettings>();
                    s_Instance.hideFlags = HideFlags.HideAndDontSave;
                    // The recipe a new project starts with is of today's format: nothing of it to bring up to date.
                    s_Instance.recipesVersion = RecipesVersion;
                }
                bool migrated = s_Instance.MigrateRecipes();
                bool moved = s_Instance.MoveLegacyPreset();
                if (created || migrated || moved)
                    Save();
                return s_Instance;
            }
        }

        /// <summary>
        /// Brings recipes saved in an older format up to date, once: each recipe from before
        /// Validate has it on with the default requirements (fields its file lacked, which load
        /// unset), each from before Fix has it on with the default clamp limit, and each from before
        /// the scene cleanup or the conversion to metres takes what a new recipe does. A missing lightmap UV is held to the level the recipe gave
        /// a missing channel, which it was one of; a recipe that named neither a name nor a folder, and so
        /// took every model, names '*'. Whether anything changed; a recipe's later choice is kept.
        /// </summary>
        internal bool MigrateRecipes()
        {
            if (recipesVersion >= RecipesVersion) return false;
            foreach (var recipe in (recipes ?? new List<PrepareRecipe>()).Where(r => r != null))
            {
                if (recipesVersion < 1)
                {
                    recipe.validate = true;
                    recipe.requirements = new ModelRequirements();
                }
                if (recipesVersion < 2)
                {
                    recipe.fix = true;
                    recipe.fixLightmapClamp = FixStep.DefaultMaxClamp;
                }
                if (recipesVersion < 3) recipe.prefabStatic = true;
                // As a new recipe has it: nobody asked an old one to take hidden objects and animation out of the FBX.
                if (recipesVersion < 5) recipe.fixScene = PrepareRecipe.DefaultCleanup;
                if (recipesVersion < 4) recipe.prefabLodComponents = true;
                if (recipesVersion < 7) recipe.fixUnits = true;
                if (recipesVersion < 6)
                {
                    if (recipesVersion >= 1 && recipe.requirements != null) recipe.requirements.missingLightmapUv = recipe.requirements.channels;
                    if (recipe.TakesNothing) recipe.namePattern = "*";
                }
            }
            recipesVersion = RecipesVersion;
            return true;
        }

        /// <summary>
        /// Moves the importer preset set before recipes into the first recipe without one, and
        /// clears the old setting; whether there was one to move.
        /// </summary>
        internal bool MoveLegacyPreset()
        {
            if (importerPreset == null) return false;
            var recipe = recipes?.FirstOrDefault(r => r != null && r.importerPreset == null);
            if (recipe != null)
            {
                recipe.importerPreset = importerPreset;
                recipe.presetLodScreenPercentages = presetLodScreenPercentages;
            }
            importerPreset = null;
            presetLodScreenPercentages = false;
            return true;
        }

        public static void Save()
        {
            if (s_Instance == null) return;
            UnityEditorInternal.InternalEditorUtility
                .SaveToSerializedFileAndForget(
                    new UnityEngine.Object[] { s_Instance }, AssetPath, true);
        }

        /// <summary>Saves a change of a setting and tells those who read the settings (the Prepare tab, its recipes).</summary>
        internal static void SaveAndTell()
        {
            Save();
            Changed?.Invoke();
        }

        /// <summary>Saves a change of the tabs or libraries turned on, and has the window list its tabs again.</summary>
        internal static void SaveModules()
        {
            Save();
            ModulesChanged?.Invoke();
        }

        /// <summary>
        /// A recipe for the models of <paramref name="folder"/> and under it, added after the others and saved: each step
        /// as in the recipe a project starts with. No other recipe took them, so its place in the list decides nothing.
        /// </summary>
        internal static PrepareRecipe AddRecipeFor(string folder)
        {
            var recipe = new PrepareRecipe
            {
                name = PrepareRecipes.FolderName(folder),
                namePattern = "",
                folderPattern = folder ?? "",
            };
            (Instance.recipes ??= new List<PrepareRecipe>()).Add(recipe);
            SaveAndTell();
            return recipe;
        }

        /// <summary>
        /// A recipe for the models of <paramref name="folder"/> and under it that <paramref name="general"/> takes now: a copy
        /// of it, before it in the list and saved. The models are the new one's from then on; the general one is unchanged.
        /// </summary>
        internal static PrepareRecipe AddRecipeFor(string folder, PrepareRecipe general)
        {
            var recipe = PrepareRecipes.AddOwn(Instance.recipes ??= new List<PrepareRecipe>(), folder, general);
            SaveAndTell();
            return recipe;
        }

        internal static void SetDisabled(List<string> disabled, string id, bool value)
        {
            if (value) { if (!disabled.Contains(id)) disabled.Add(id); }
            else disabled.Remove(id);
        }

        // Re-stamp every settable field with the value of a fresh instance —
        // single source of truth, no risk of skipping a future field.
        internal static void ResetToDefaults()
        {
            var inst = Instance;
            var fresh = CreateInstance<MeshLabProjectSettings>();
            try
            {
                inst.atlasResolution = fresh.atlasResolution;
                inst.lightmapDensity = fresh.lightmapDensity;
                inst.shellPaddingPx  = fresh.shellPaddingPx;
                inst.borderPaddingPx = fresh.borderPaddingPx;
                inst.repackPerMesh   = fresh.repackPerMesh;
                inst.savePath        = fresh.savePath;
                inst.fbxFormat       = fresh.fbxFormat;
                inst.sidecarMode     = fresh.sidecarMode;
                inst.aoChannelType   = fresh.aoChannelType;
                inst.aoChannelComp   = fresh.aoChannelComp;
                inst.showDebugUI     = fresh.showDebugUI;
                inst.disabledToolIds = fresh.disabledToolIds;
                inst.disabledLibraryIds = fresh.disabledLibraryIds;
                inst.surfaceBinding  = fresh.surfaceBinding;
                inst.lodGroupComponents = fresh.lodGroupComponents;
                inst.recipes         = fresh.recipes;
                inst.probeScene      = fresh.probeScene;
                inst.visibilityPlayer = fresh.visibilityPlayer;
                SaveModules();
                Changed?.Invoke();
            }
            finally
            {
                DestroyImmediate(fresh);
            }
        }
    }
}
