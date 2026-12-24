// PrepareRecipe.cs — which prepare steps a target takes, and with what settings. A recipe
// (Project Settings ▸ Mesh Lab ▸ Prepare: Recipes) names the targets it is for by a name
// pattern and a folder pattern, and turns each step of the chain (Validate → Fix → Preset →
// Materials → LOD → UV2 → Collision → Colliders → Prefab) on or off with the step's settings, Validate's being the
// requirements an error of which blocks Apply. A target takes the first recipe of the list
// that matches it: by its own name and folder, or, for a prefab or a scene object made from a
// model, by the model's. The default list holds one recipe, for SM_ models.
//
// PrepareChain is a target's chain: the recipe it matched and why, and its steps, a step
// the recipe turns off (or every step, when no recipe matches) skipped with the reason, so the
// report says why each step did not act.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor.Presets;

namespace SashaRX.UnityMeshLab
{
    /// <summary>The targets a recipe is for and the steps it takes them through.</summary>
    [Serializable]
    internal sealed class PrepareRecipe
    {
        /// <summary>The recipe's name in the settings and the report.</summary>
        public string name = "Static meshes";

        /// <summary>
        /// The name the target (or its model) must have: '*' stands for any run of characters,
        /// '?' for one; several patterns separated by ';'; empty matches any name, unless the folder is
        /// empty too: a recipe with neither takes nothing yet (<see cref="TakesNothing"/>). Case is ignored.
        /// </summary>
        public string namePattern = "SM_*";

        /// <summary>
        /// The folder the target (or its model) must be in, or under: '*' stands for one folder's
        /// name or part of it, '**' for any path; several separated by ';'; empty matches any folder.
        /// </summary>
        public string folderPattern = "";

        /// <summary>
        /// Whether a model this recipe matches is prepared by itself the first time it is imported
        /// (PrepareOnImport); off by default: the recipe runs from the Prepare tab, the menu or a batch.
        /// </summary>
        public bool runOnImport;

        public bool validate = true;

        /// <summary>What the Validate step holds the model to, each check Off, Warning or Error.</summary>
        public ModelRequirements requirements = new ModelRequirements();

        public bool fix = true;

        /// <summary>The farthest outside [0,1] the Fix step clamps a lightmap UV from, in UV units; farther is left for a repack.</summary>
        public float fixLightmapClamp = FixStep.DefaultMaxClamp;

        /// <summary>
        /// What the Fix step's scene cleanup takes out of the model's FBX (FbxSceneCleanup). Hidden objects and animation
        /// are left until they are asked for: an artist may keep a helper hidden, and an animation just exported is
        /// used by nothing yet.
        /// </summary>
        public FbxSceneFaults fixScene = DefaultCleanup;

        internal const FbxSceneFaults DefaultCleanup = FbxSceneFaults.CamerasAndLights | FbxSceneFaults.EmptyDummies | FbxSceneFaults.EmbeddedMedia;

        /// <summary>
        /// Whether the Fix step converts a file in centimetres (or another unit) to metres, the model in Unity staying as it is
        /// (FbxUnits).
        /// </summary>
        public bool fixUnits = true;

        public bool preset = true;

        /// <summary>The model importer preset the Preset step applies; none skips the step.</summary>
        public Preset importerPreset;

        /// <summary>Whether the preset's LOD screen percentages are applied too.</summary>
        public bool presetLodScreenPercentages;

        public bool materials = true;

        /// <summary>
        /// Whether a model with no LOD levels gets them made by LOD Gen and written into its FBX (the LOD step). Off until
        /// it is turned on: it changes the model's file.
        /// </summary>
        public bool lods;

        /// <summary>The levels the LOD step makes after LOD0, 1 to 4.</summary>
        public int lodCount = ModelLods.DefaultCount;

        /// <summary>
        /// Whether a model whose lightmap UV UV2 Transfer has not made gets it made and applied (the UV2
        /// step). Off until it is turned on: it changes what the model imports.
        /// </summary>
        public bool uv2;

        /// <summary>
        /// Whether a model with no collision gets it made and written into its FBX (the Collision step). Off until
        /// it is turned on: it changes the model's file.
        /// </summary>
        public bool collision;

        /// <summary>
        /// The kind of object a model with no plan saved in the Collision tab is made as: a preset of the plan of
        /// parts by name (CollisionPresets.Kinds); empty: Static Prop.
        /// </summary>
        public string collisionKind = CollisionStep.DefaultKind;

        public bool colliders = true;

        /// <summary>Whether each collider gets its surface (Project Settings ▸ Mesh Lab ▸ Prepare: Collider Surfaces).</summary>
        public bool colliderSurfaces = true;

        /// <summary>The LOD level a model without collision nodes collides with; -1 for its coarsest.</summary>
        public int colliderFallbackLod = -1;

        public bool prefab = true;

        /// <summary>Whether the Prefab step marks the whole hierarchy Static.</summary>
        public bool prefabStatic = true;

        /// <summary>Whether a model with LODs gets the project's LOD group components (Project Settings ▸ Mesh Lab ▸ Prepare: LOD Group Components).</summary>
        public bool prefabLodComponents = true;

        /// <summary>The steps' names in the order of the chain (<see cref="Steps"/>).</summary>
        internal static readonly IReadOnlyList<string> StepNames = new[]
        {
            ValidateStep.StepName, FixStep.StepName, PresetStep.StepName, MaterialStep.StepName, LodStep.StepName,
            Uv2Step.StepName, CollisionStep.StepName, ColliderStep.StepName, PrefabStep.StepName,
        };

        /// <summary>The recipe the project starts with: SM_ models through every step.</summary>
        internal static PrepareRecipe StaticMeshes() => new PrepareRecipe();

        /// <summary>
        /// Whether the recipe names no model at all: neither a name nor a folder. It then takes none, since an empty field
        /// is one not filled in yet; '*' as the name takes every model.
        /// </summary>
        internal bool TakesNothing => string.IsNullOrWhiteSpace(namePattern) && string.IsNullOrWhiteSpace(folderPattern);

        /// <summary>Whether the recipe has the step of this name on.</summary>
        internal bool Has(string step)
        {
            switch (step)
            {
                case ValidateStep.StepName: return validate;
                case FixStep.StepName: return fix;
                case PresetStep.StepName: return preset;
                case MaterialStep.StepName: return materials;
                case LodStep.StepName: return lods;
                case Uv2Step.StepName: return uv2;
                case CollisionStep.StepName: return collision;
                case ColliderStep.StepName: return colliders;
                case PrefabStep.StepName: return prefab;
                default: return false;
            }
        }

        /// <summary>Turns the step of this name on or off.</summary>
        internal void Turn(string step, bool on)
        {
            switch (step)
            {
                case ValidateStep.StepName: validate = on; break;
                case FixStep.StepName: fix = on; break;
                case PresetStep.StepName: preset = on; break;
                case MaterialStep.StepName: materials = on; break;
                case LodStep.StepName: lods = on; break;
                case Uv2Step.StepName: uv2 = on; break;
                case CollisionStep.StepName: collision = on; break;
                case ColliderStep.StepName: colliders = on; break;
                case PrefabStep.StepName: prefab = on; break;
            }
        }

        /// <summary>The recipe's chain, a step it turns off skipped with the reason.</summary>
        internal List<IPrepareStep> Steps()
        {
            string off = $"off in the recipe '{name}'";
            return new List<IPrepareStep>
            {
                validate ? new ValidateStep(requirements) : (IPrepareStep)new SkippedStep(new ValidateStep(), off),
                fix ? new FixStep(fixLightmapClamp, scene: fixScene, metres: fixUnits) : (IPrepareStep)new SkippedStep(new FixStep(), off),
                preset ? new PresetStep(importerPreset, presetLodScreenPercentages) : (IPrepareStep)new SkippedStep(new PresetStep(null), off),
                materials ? new MaterialStep() : (IPrepareStep)new SkippedStep(new MaterialStep(), off),
                lods ? new LodStep(lodCount) : (IPrepareStep)new SkippedStep(new LodStep(), off),
                uv2 ? new Uv2Step(importedAfter: collision ? CollisionStep.Makes : null) : (IPrepareStep)new SkippedStep(new Uv2Step(), off),
                collision ? new CollisionStep(collisionKind) : (IPrepareStep)new SkippedStep(new CollisionStep(), off),
                colliders ? Colliders() : (IPrepareStep)new SkippedStep(new ColliderStep(), off),
                prefab ? new PrefabStep(prefabStatic, prefabLodComponents ? MeshLabProjectSettings.Instance.lodGroupComponents : null) : (IPrepareStep)new SkippedStep(new PrefabStep(), off),
            };
        }

        ColliderStep Colliders()
        {
            var step = colliderSurfaces ? new ColliderStep(SurfaceBinding.FromSettings(), SurfaceBinding.Vocabulary()) : new ColliderStep();
            step.FallbackLod = colliderFallbackLod;
            return step;
        }

        /// <summary>
        /// A copy of the recipe that takes only the models of <paramref name="folder"/> and under it, by the same name
        /// pattern, named after the folder.
        /// </summary>
        internal PrepareRecipe ForFolder(string folder)
        {
            var copy = Copy();
            copy.name = PrepareRecipes.FolderName(folder);
            copy.folderPattern = folder;
            return copy;
        }

        /// <summary>The recipe again, to change without changing this one.</summary>
        internal PrepareRecipe Copy()
        {
            var copy = UnityEngine.JsonUtility.FromJson<PrepareRecipe>(UnityEngine.JsonUtility.ToJson(this));
            copy.importerPreset = importerPreset;
            return copy;
        }

        /// <summary>Whether a name and a folder (an asset's, without a trailing '/') match the recipe's patterns.</summary>
        internal bool Matches(string targetName, string folder)
            => !TakesNothing && PrepareRecipes.NameMatches(namePattern, targetName) && PrepareRecipes.FolderMatches(folderPattern, folder);

        internal string Patterns()
        {
            if (TakesNothing) return "no model: Name and Folder are empty";
            string names = string.IsNullOrWhiteSpace(namePattern) || namePattern.Trim() == "*" ? "any name" : $"'{namePattern.Trim()}'";
            return string.IsNullOrWhiteSpace(folderPattern) ? names : $"{names} in '{folderPattern.Trim()}'";
        }
    }

    /// <summary>A step the target does not take, with the reason; its name and purpose are the step's.</summary>
    internal sealed class SkippedStep : IPrepareStep
    {
        internal SkippedStep(IPrepareStep step, string reason)
        {
            Step = step; Reason = reason;
        }

        /// <summary>The step that is skipped.</summary>
        internal IPrepareStep Step { get; }

        internal string Reason { get; }

        public string Name => Step.Name;

        public string Purpose => Step.Purpose;

        public string SkipReason(PrepareContext context) => Reason;

        public void Plan(PrepareContext context, PrepareReport report) { /* skipped: never planned */ }

        public void Apply(PrepareContext context, PrepareReport report) { /* skipped: never applied */ }
    }

    /// <summary>A target's chain: the recipe it matched (or none) and why, and its steps.</summary>
    internal sealed class PrepareChain
    {
        internal PrepareChain(PrepareRecipe recipe, string match, IReadOnlyList<IPrepareStep> steps)
        {
            Recipe = recipe; Match = match; Steps = steps;
        }

        /// <summary>The recipe the target matched; null when none did.</summary>
        internal PrepareRecipe Recipe { get; }

        /// <summary>Which recipe and why ("Recipe 'Static meshes': the name 'SM_Bench' matches 'SM_*'"), or that none matches.</summary>
        internal string Match { get; }

        internal IReadOnlyList<IPrepareStep> Steps { get; }

        /// <summary>
        /// The check of this chain's recipe alone, whether or not the recipe has Validate on; by the default requirements,
        /// said in the match, when no recipe takes the target.
        /// </summary>
        internal PrepareChain ChecksOnly()
            => new PrepareChain(Recipe, Recipe != null ? Match : "No recipe takes it: checked by the default requirements",
                new IPrepareStep[] { new ValidateStep(Recipe?.requirements) });

        /// <summary>
        /// This chain with each step named in <paramref name="off"/> skipped for
        /// <paramref name="reason"/> (a run's choice; the recipe is unchanged), the others as they are.
        /// </summary>
        internal PrepareChain Without(ICollection<string> off, string reason)
        {
            if (off == null || off.Count == 0) return this;
            return new PrepareChain(Recipe, Match,
                Steps.Select(s => off.Contains(s.Name) && !(s is SkippedStep) ? new SkippedStep(s, reason) : s).ToList());
        }
    }

    internal static class PrepareRecipes
    {
        /// <summary>What a recipe is matched against: the target's name and folder, and its model's.</summary>
        internal readonly struct Subject
        {
            internal Subject(string what, string name, string folder)
            {
                What = what; Name = name; Folder = folder ?? "";
            }

            /// <summary>"the name", "its model".</summary>
            internal string What { get; }
            internal string Name { get; }
            internal string Folder { get; }

            public override string ToString() => string.IsNullOrEmpty(Folder) ? $"{What} '{Name}'" : $"{What} '{Name}' in '{Folder}'";
        }

        /// <summary>The chain the first of <paramref name="recipes"/> that matches <paramref name="target"/> gives it.</summary>
        internal static PrepareChain Chain(PrepareTarget target, IEnumerable<PrepareRecipe> recipes)
        {
            var subjects = Subjects(target);
            var (recipe, match) = Match(subjects, recipes);
            if (recipe != null) return new PrepareChain(recipe, match, recipe.Steps());
            string reason = $"no recipe matches '{target.Name}'";
            // The chain's steps, for their names and purposes; no surface settings needed.
            var steps = new PrepareRecipe { colliderSurfaces = false }.Steps();
            return new PrepareChain(null, match, steps.Select(s => (IPrepareStep)new SkippedStep(s, reason)).ToList());
        }

        /// <summary>
        /// The first recipe one of <paramref name="subjects"/> matches, with why; (null, why none)
        /// when no recipe matches any.
        /// </summary>
        internal static (PrepareRecipe recipe, string match) Match(IReadOnlyList<Subject> subjects, IEnumerable<PrepareRecipe> recipes)
        {
            // In the recipes' order, then the subjects': the first pair that matches.
            var (recipe, subject) = (recipes ?? Enumerable.Empty<PrepareRecipe>()).Where(r => r != null)
                .SelectMany(r => subjects.Where(s => r.Matches(s.Name, s.Folder)).Select(s => (r, s)))
                .FirstOrDefault();
            if (recipe != null) return (recipe, $"Recipe '{recipe.name}': {subject} matches {recipe.Patterns()}");
            string none = subjects.Count > 1 ? $"neither {string.Join(" nor ", subjects)} matches a recipe" : $"{subjects.FirstOrDefault()} matches no recipe";
            return (null, $"No recipe: {none}; add one in Project Settings ▸ Mesh Lab ▸ Prepare: Recipes");
        }

        /// <summary>The target's name and folder, then its model's when it is a prefab or a scene object made from one.</summary>
        internal static List<Subject> Subjects(PrepareTarget target)
        {
            var subjects = new List<Subject> { new Subject("the name", target.Name, FolderOf(target.AssetPath ?? target.SceneObject?.scene.path)) };
            string model = target.ModelPath;
            if (model != null && model != target.AssetPath)
                subjects.Add(new Subject("its model", Path.GetFileNameWithoutExtension(model), FolderOf(model)));
            return subjects;
        }

        /// <summary>The folder a recipe for the target would name: its model's, else its own; empty for one in no folder.</summary>
        internal static string FolderFor(PrepareTarget target) => FolderOf(target.ModelPath ?? target.AssetPath);

        /// <summary>What a recipe for a folder is called: the folder's own name.</summary>
        internal static string FolderName(string folder) => Path.GetFileName((folder ?? "").TrimEnd('/'));

        /// <summary>
        /// <paramref name="folder"/>, when a recipe of its own would take from <paramref name="recipe"/> what that one takes
        /// by the name alone; null when that one is for a folder already, when the folder is no more than the whole project,
        /// or when it is another of the <paramref name="subjects"/> the recipe matches by.
        /// </summary>
        internal static string OwnFolder(PrepareRecipe recipe, string folder, IReadOnlyList<Subject> subjects)
        {
            if (recipe == null || !string.IsNullOrWhiteSpace(recipe.folderPattern)) return null;
            if (string.IsNullOrEmpty(folder) || folder == "Assets") return null;
            return subjects.Any(s => s.Folder == folder && recipe.Matches(s.Name, s.Folder)) ? folder : null;
        }

        internal const string SeveralFolders = "The selected models lie in several folders, and none of these folders holds all the others (Assets itself does not count). "
            + "A recipe of their own is for one folder and the folders inside it: select the models of one such folder.";
        internal const string SeveralRecipes = "The selected models take different recipes, and a recipe of their own is a copy of one. Select models that take one recipe.";

        /// <summary>
        /// One recipe of their own for several models: the recipe to copy and the folder to make the copy for, one that holds
        /// every one of them; with the reason when there is no such folder. All null when none of the models can have one.
        /// </summary>
        internal static (PrepareRecipe general, string folder, string problem) OwnForAll(
            IReadOnlyList<(PrepareRecipe recipe, string folder, IReadOnlyList<Subject> subjects)> models)
        {
            var offers = models.Select(m => (m.recipe, folder: OwnFolder(m.recipe, m.folder, m.subjects))).Where(o => o.folder != null).ToList();
            if (offers.Count == 0) return (null, null, null);
            var general = offers[0].recipe;
            if (models.Any(m => m.recipe != general)) return (general, null, SeveralRecipes);
            // As the copy will match: a subject of the model in the folder or under it.
            string shared = offers.Select(o => o.folder).Distinct().FirstOrDefault(folder =>
                models.All(m => m.subjects.Any(s => FolderMatches(folder, s.Folder) && general.Matches(s.Name, s.Folder))));
            return (general, shared, shared == null ? SeveralFolders : null);
        }

        /// <summary>
        /// Puts a copy of <paramref name="general"/> for the models of <paramref name="folder"/> before it in
        /// <paramref name="recipes"/>: the first recipe that matches takes a model.
        /// </summary>
        internal static PrepareRecipe AddOwn(List<PrepareRecipe> recipes, string folder, PrepareRecipe general)
        {
            var own = general.ForFolder(folder);
            recipes.Insert(Math.Max(0, recipes.IndexOf(general)), own);
            return own;
        }

        static string FolderOf(string path) => string.IsNullOrEmpty(path) ? "" : (Path.GetDirectoryName(path) ?? "").Replace('\\', '/');

        /// <summary>Whether <paramref name="value"/> matches one of the ';'-separated patterns: '*' any run, '?' one character; empty matches all.</summary>
        internal static bool NameMatches(string patterns, string value)
            => Any(patterns, pattern => Regex(pattern, false).IsMatch(value ?? ""));

        /// <summary>
        /// Whether <paramref name="folder"/> is, or is under, a folder one of the ';'-separated
        /// patterns names: '*' within one folder's name, '**' across folders; empty matches all.
        /// </summary>
        internal static bool FolderMatches(string patterns, string folder)
            => Any(patterns, pattern => Regex(FolderPattern(pattern), true).IsMatch((folder ?? "").TrimEnd('/')));

        // A folder pattern names the folder and every folder under it, so a trailing '/**' adds nothing
        // ('Assets/Art/**' is 'Assets/Art', which an asset right in Assets/Art matches too).
        static string FolderPattern(string pattern)
        {
            pattern = pattern.TrimEnd('/');
            while (pattern.EndsWith("/**", StringComparison.Ordinal)) pattern = pattern.Substring(0, pattern.Length - 3).TrimEnd('/');
            return pattern.Length > 0 ? pattern : "**";
        }

        static bool Any(string patterns, Func<string, bool> matches)
        {
            var list = (patterns ?? "").Split(';').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
            return list.Count == 0 || list.Any(matches);
        }

        static System.Text.RegularExpressions.Regex Regex(string pattern, bool folder)
        {
            // '**/' is any number of folders, none included; '**' any path; '*' and '?' stay in one folder.
            string body = System.Text.RegularExpressions.Regex.Escape(pattern)
                .Replace(@"\*\*/", "\u0002").Replace(@"\*\*", "\u0001")
                .Replace(@"\*", folder ? "[^/]*" : ".*").Replace(@"\?", folder ? "[^/]" : ".")
                .Replace("\u0002", "(?:.*/)?").Replace("\u0001", ".*");
            return new System.Text.RegularExpressions.Regex("^" + body + (folder ? "(/.*)?$" : "$"),
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(1));
        }
    }
}
