// MeshLabProjectSettingsPage.Recipes.cs — the recipes of Prepare on the settings page, and what they share: the
// surface words of the Colliders step and the components of an object with LODs. A recipe is a fold whose header
// says which models it takes and what it does; inside stand its name and folder, how many models of the project
// that is (counted when asked), and its steps in the order they run, each with its settings under its box. The
// requirements of Validate are a row per check, under the name a report gives it, with its limit in a unit.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Presets;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static partial class MeshLabProjectSettingsPage
    {
        static string RecipeKey(int index) => "Settings.Recipe." + index;

        static void DrawRecipes(List<PrepareRecipe> recipes)
        {
            Part(Recipes, "Prepare: Recipes", () => recipes.Count == 1 ? $"1 recipe, {recipes[0]?.name}" : $"{recipes.Count} recipes", () =>
            {
                UiStatus.Note("A recipe says which steps Prepare runs on a model, and is chosen by the model's name and folder. "
                    + "A model takes the first recipe of the list that fits it; a prefab or an object in a scene, the one its model takes.");
                int remove = -1, up = -1;
                for (int i = 0; i < recipes.Count; i++)
                {
                    var recipe = recipes[i] ??= PrepareRecipe.StaticMeshes();
                    using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                    {
                        bool open;
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            open = UiSection.Fold(RecipeKey(i), $"{i + 1}. {recipe.name}", recipes.Count == 1, "takes " + recipe.Patterns());
                            if (UiActions.Row("↑", "Try this recipe before the one above it: of two that fit a model, the first is taken.",
                                    UiTheme.RowIconButtonWidth, blockedBy: i == 0 ? "This recipe is the first." : null)) up = i;
                            if (UiActions.Row("−", "Remove this recipe. No Undo.", UiTheme.RowIconButtonWidth)
                                && UiDialogs.Ask("Remove Recipe", $"Remove the recipe '{recipe.name}'?\n\nIts settings are lost. The models it prepared stay as they are.", "Remove", "Cancel"))
                                remove = i;
                        }
                        if (open) DrawRecipe(recipe, i);
                    }
                }
                if (remove >= 0)
                {
                    recipes.RemoveAt(remove);
                    GUI.changed = true;
                }
                else if (up > 0)
                {
                    (recipes[up - 1], recipes[up]) = (recipes[up], recipes[up - 1]);
                    bool open = UiFolds.Get(RecipeKey(up), false);
                    UiFolds.Set(RecipeKey(up), UiFolds.Get(RecipeKey(up - 1), false));
                    UiFolds.Set(RecipeKey(up - 1), open);
                    GUI.changed = true;
                }
                if (UiActions.Button("Add Recipe", "Adds a recipe at the end of the list. It takes no model until you fill in its Name or Folder."))
                {
                    recipes.Add(new PrepareRecipe { name = "New recipe", namePattern = "" });
                    UiFolds.Set(RecipeKey(recipes.Count - 1), true);
                    GUI.changed = true;
                }
            });
        }

        static void DrawRecipe(PrepareRecipe recipe, int index)
        {
            recipe.name = UiFields.Text("Recipe", "What this recipe is called, here and in the results of Prepare.", recipe.name);
            recipe.namePattern = UiFields.Text("Name",
                "The names of the models it takes: * stands for any characters, ? for one (SM_*). Several stand with ; between them. * alone takes every name. "
                + "Upper and lower case are the same.", recipe.namePattern);
            recipe.folderPattern = UiFields.Text("Folder",
                "The folder its models are in, or under (Assets/Art/Props): * stands for part of one folder's name, ** for any folders. Several stand with ; between them. "
                + "Empty: any folder, when a Name is given.", recipe.folderPattern);
            DrawTakes(recipe, index);
            recipe.runOnImport = UiFields.Check("Run on First Import",
                "Prepares a model by itself when its file is new to the project. A file exported again over an old one is not prepared again: "
                + "the Prepare tab says when such a model has lost its LODs or collision.", recipe.runOnImport);

            recipe.validate = Step(1, new ValidateStep(), recipe.validate, "", () => DrawRequirements(recipe.requirements ??= new ModelRequirements(), index));
            recipe.fix = Step(2, new FixStep(), recipe.fix, "", () =>
            {
                recipe.fixUnits = UiFields.Check("Convert to Metres",
                    "A file exported in centimetres or another unit is converted to metres. The model in Unity stays as it is: its size, objects, colliders, LODs, lightmap UVs and "
                    + "the prefabs made of it. It is imported both ways first and compared; if anything differs, the file is left alone and the result says why. "
                    + "Two things may change, and the result says so: a lightmap UV that Unity generates may be laid out anew (bake the light again), "
                    + "and with Mesh Compression the shading, within what the compression changed already. No Undo.", recipe.fixUnits);
                recipe.fixLightmapClamp = Mathf.Max(0f, UiFields.Float("Move UVs Within",
                    "How far outside [0,1] a lightmap UV may lie and still be moved onto the edge, as a share of the lightmap (0.02: 2%). "
                    + "Farther out its faces would be squashed there: it stays an error, for a new layout.", recipe.fixLightmapClamp));
                using (new EditorGUILayout.HorizontalScope())
                {
                    UiFields.Label("Scene Cleanup",
                        "What is taken out of the FBX file: cameras and lights, objects hidden in the 3D program, empty objects with nothing under them, animation, "
                        + "and textures stored inside the file that also stand beside it. What a scene or a prefab uses stays, and the result says why. No Undo.");
                    recipe.fixScene = (FbxSceneFaults)EditorGUILayout.EnumFlagsField(recipe.fixScene, GUILayout.Width(UiFields.FieldWidth));
                    GUILayout.FlexibleSpace();
                }
            });
            recipe.preset = Step(3, new PresetStep(null), recipe.preset, "", () =>
            {
                recipe.importerPreset = UiFields.Object("Importer Preset",
                    "A preset of a model's import settings: set up one model, then save its settings with the slider icon at the top right of its Inspector. Empty: the step does nothing.",
                    recipe.importerPreset, false);
                recipe.presetLodScreenPercentages = UiFields.Check("Apply LOD Percentages",
                    "Also sets the screen sizes the LODs switch at from the preset. Off: each model keeps its own.", recipe.presetLodScreenPercentages);
            });
            recipe.materials = Step(4, new MaterialStep(), recipe.materials, "", null);
            recipe.lods = Step(5, new LodStep(), recipe.lods, " Off until you turn it on: it writes the FBX.", () =>
                recipe.lodCount = UiFields.IntSlider("Levels",
                    "How many LODs to make after LOD0: about 1/3, 1/9, 1/27, 1/81 of the triangles.", Mathf.Clamp(recipe.lodCount, 1, 4), 1, 4));
            recipe.uv2 = Step(6, new Uv2Step(), recipe.uv2,
                " It takes the settings saved with the model in UV2 Transfer, else the defaults. Off until you turn it on: it changes what the model imports as.", () =>
            {
                if (!MeshLabProjectSettings.Instance.sidecarMode)
                    UiStatus.Line(UiState.Warning, "Sidecar UV2 Mode is off (Saving): the lightmap UV lasts until the model is imported again.");
            });
            recipe.collision = Step(7, new CollisionStep(), recipe.collision, " Off until you turn it on: it writes the FBX.", () =>
            {
                var kinds = CollisionPresets.Kinds.ToArray();
                int kind = Mathf.Max(0, Array.FindIndex(kinds, name => string.Equals(name, recipe.collisionKind, StringComparison.OrdinalIgnoreCase)));
                int picked = UiFields.Popup("Kind of Object",
                    "What a model that was not set up in the Collision tab is taken for, as in that tab's presets. " + CollisionPresets.All[PresetIndex(kinds[kind])].tooltip, kind, kinds);
                // An unknown name stays until another is picked: a kind of a later version is not lost by a look at the page.
                if (picked != kind || string.Equals(kinds[kind], recipe.collisionKind, StringComparison.OrdinalIgnoreCase)) recipe.collisionKind = kinds[picked];
            });
            recipe.colliders = Step(8, new ColliderStep(), recipe.colliders, " An FBX needs step 9 for it: its colliders are kept in its prefab.", () =>
            {
                recipe.colliderSurfaces = UiFields.Check("Surfaces",
                    "Each collider is told what it is made of (wood, metal…), as set under Prepare: Collider Surfaces.", recipe.colliderSurfaces);
                recipe.colliderFallbackLod = UiFields.Popup("Fallback LOD",
                    "The LOD a model without collision meshes collides with. Coarsest: the one with the fewest triangles.",
                    Mathf.Clamp(recipe.colliderFallbackLod + 1, 0, FallbackLods.Length - 1), FallbackLods) - 1;
            });
            recipe.prefab = Step(9, new PrefabStep(), recipe.prefab, " Off: the FBX gets no colliders either, since they are kept in its prefab.", () =>
            {
                recipe.prefabStatic = UiFields.Check("Static",
                    "Marks the object and everything under it Static, as for something that never moves.", recipe.prefabStatic);
                recipe.prefabLodComponents = UiFields.Check("LOD Components",
                    "Adds the components listed under Prepare: LOD Group Components to a model with LODs.", recipe.prefabLodComponents);
            });
        }

        /// <summary>The Fallback LOD list: the coarsest, stored as -1, then each LOD by its number.</summary>
        internal static readonly string[] FallbackLods =
            new[] { "Coarsest" }.Concat(Enumerable.Range(0, MeshNaming.MaxLodLevels).Select(i => $"LOD{i}")).ToArray();

        // A step in its box: its switch with what it does as the tooltip, its settings under it while it is on.
        static bool Step(int number, IPrepareStep step, bool on, string more, Action settings)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                on = UiFields.Check($"{number}  {step.Name}", step.Purpose + more, on);
                if (on) settings?.Invoke();
            }
            return on;
        }

        // The preset of a kind of object, among all the Collision tab's presets.
        static int PresetIndex(string kind) => Mathf.Max(0, Array.FindIndex(CollisionPresets.All, preset => preset.name == kind));

        // ── Which models a recipe takes ──

        static PrepareRecipeCount count;

        // The models are counted on a click: it looks through every asset of the project.
        static void DrawTakes(PrepareRecipe recipe, int index)
        {
            if (recipe.TakesNothing)
            {
                UiStatus.Line(UiState.Warning, "Fill Name or Folder: this recipe takes no model yet. * as the Name takes every model.");
                return;
            }
            var recipes = MeshLabProjectSettings.Instance.recipes;
            bool current = count != null && count.IsOf(recipes);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Row("Count Models", "Looks through the project for the FBX and other model files this recipe takes.",
                        UiTheme.RowLabelWidth, UiRole.Check, UiJob.BusyReason))
                    PrepareRecipeCount.Start(recipes, counted =>
                    {
                        count = counted;
                        SettingsService.RepaintAllSettingsWindow();
                    });
                if (current) GUILayout.Label(count.Words(index), EditorStyles.wordWrappedMiniLabel);
                GUILayout.FlexibleSpace();
            }
        }

        // ── Requirements ──

        static void DrawRequirements(ModelRequirements requirements, int index)
        {
            int errors = ModelRequirements.Rows.Count(r => r.Get(requirements) == RequirementLevel.Error);
            int warnings = ModelRequirements.Rows.Count(r => r.Get(requirements) == RequirementLevel.Warning);
            if (!UiSection.Fold(RequirementsKey(index), "Requirements", false, $"{errors} checks stop Apply, {warnings} only warn")) return;
            UiStatus.Note("Error: a model that fails the check is not prepared. Warning: it is, and the result says so. The names are those of the results.");
            string group = null;
            foreach (var row in ModelRequirements.Rows)
            {
                if (row.Heading != group)
                {
                    group = row.Heading;
                    EditorGUILayout.LabelField(group, EditorStyles.boldLabel);
                }
                DrawRequirement(requirements, row);
            }
        }

        static string RequirementsKey(int recipe) => "Settings.Requirements." + recipe;

        /// <summary>Opens the page at the requirements of a recipe, where a check's level is set.</summary>
        internal static void OpenRequirements(PrepareRecipe recipe)
        {
            int index = MeshLabProjectSettings.Instance.recipes?.IndexOf(recipe) ?? -1;
            if (index >= 0) UiFolds.Set(RequirementsKey(index), true);
            Open(Recipes, index);
        }

        static void DrawRequirement(ModelRequirements requirements, ModelRequirements.Row row)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                UiFields.Label(row.Check, PrepareHelp.TryGet(row.Check, out var hint) ? hint.Why : row.Check);
                var level = row.Get(requirements);
                var picked = (RequirementLevel)EditorGUILayout.EnumPopup(level, GUILayout.Width(UiTheme.RowWideButtonWidth));
                if (picked != level) row.Set(requirements, picked);
                using (new EditorGUI.DisabledScope(picked == RequirementLevel.Off))
                {
                    foreach (var limit in row.Limits) DrawLimit(requirements, limit);
                    if (row.Check == ModelRequirements.ChannelsCheck) DrawChannels(requirements);
                }
                GUILayout.FlexibleSpace();
            }
        }

        static void DrawLimit(ModelRequirements requirements, ModelRequirements.Limit limit)
        {
            GUILayout.Label(new GUIContent(limit.Label, limit.Tooltip), EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
            float value = limit.Get(requirements);
            float edited = limit.Whole
                ? EditorGUILayout.DelayedIntField((int)value, GUILayout.Width(UiTheme.NumberWidth))
                : EditorGUILayout.DelayedFloatField(value, GUILayout.Width(UiTheme.NumberWidth));
            // Only an edited number is written back: the unit it is shown in would round the stored one.
            if (!Mathf.Approximately(edited, value)) limit.Set(requirements, edited);
        }

        static void DrawChannels(ModelRequirements requirements)
        {
            UiActions.Chip(ref requirements.requireUv0, "UV0", "The UV the textures are laid out on.");
            UiActions.Chip(ref requirements.requireNormals, "Normals", "The directions the surface is lit by.");
            UiActions.Chip(ref requirements.requireTangents, "Tangents", "What a normal map needs.");
        }

        // ── What the recipes share ──

        static void DrawSurfaces(SurfaceBindingSettings binding)
        {
            Part(Surfaces, "Prepare: Collider Surfaces", () => string.IsNullOrWhiteSpace(binding.componentType) ? "not used" : binding.componentType, () =>
            {
                UiStatus.Note("For a game that plays a sound or an effect by what is hit: each collider gets a component of the game that holds a surface asset.");
                binding.componentType = UiFields.Text("Component",
                    "The game's component that says what an object is made of, by its class name (with its namespace where two share a name). Empty: colliders get no surface.",
                    binding.componentType);
                binding.field = UiFields.Text("Field",
                    "The field of that component that holds the surface asset, as it is named in the code (_surface).", binding.field);
                binding.dataType = UiFields.Text("Asset Type",
                    "The class of the surface assets. The one named as the surface is taken, the nearest to the model where several are.", binding.dataType);
                string unavailable = new ComponentSurfaceBinding(binding).Unavailable;
                UiStatus.Line(unavailable == null ? UiState.Ok : UiState.Skipped,
                    unavailable ?? "Each collider gets the surface that its own name, its materials or the model's name says.");
                DrawSurfaceWords(binding.rules ??= new List<SurfaceRule>());
            });
        }

        static void DrawSurfaceWords(List<SurfaceRule> rules)
        {
            UiFields.Label("Surface Words", "Which word in a name stands for which surface: Seat_Wood_COL is wood, and takes the asset named on the right.");
            int remove = -1;
            for (int i = 0; i < rules.Count; i++)
            {
                var rule = rules[i] ??= new SurfaceRule();
                using (new EditorGUILayout.HorizontalScope())
                {
                    rule.keyword = EditorGUILayout.DelayedTextField(rule.keyword ?? "", GUILayout.Width(UiTheme.LabelWidth));
                    GUILayout.Label(new GUIContent("→", "A name with the word on the left takes the surface asset named on the right."), GUILayout.ExpandWidth(false));
                    rule.asset = EditorGUILayout.DelayedTextField(rule.asset ?? "", GUILayout.Width(UiTheme.LabelWidth));
                    if (UiActions.Row("−", "Remove this word.", UiTheme.RowIconButtonWidth)) remove = i;
                    GUILayout.FlexibleSpace();
                }
            }
            if (remove >= 0)
            {
                rules.RemoveAt(remove);
                GUI.changed = true;
            }
            if (!UiActions.Button("Add Surface Word", "Adds a word and the name of the surface asset it stands for.")) return;
            rules.Add(new SurfaceRule("", ""));
            GUI.changed = true;
        }

        static void DrawLodComponents(List<string> components)
        {
            Part(LodComponents, "Prepare: LOD Group Components", () => components.Count == 0 ? "none" : string.Join(", ", components), () =>
            {
                UiStatus.Note("Components that step 9 Prefab adds to the object with a model's LOD Group, such as a lightmapper's setting that lets LODs share one bake. A model without LODs gets none.");
                int remove = -1;
                for (int i = 0; i < components.Count; i++)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        UiFields.Label("Component", "The component's class name, with its namespace where two share a name.");
                        components[i] = EditorGUILayout.DelayedTextField(components[i] ?? "", GUILayout.Width(UiFields.FieldWidth));
                        if (UiActions.Row("−", "Remove this component from the list. The prefabs that have it keep it.", UiTheme.RowIconButtonWidth)) remove = i;
                        GUILayout.FlexibleSpace();
                    }
                    if (string.IsNullOrWhiteSpace(components[i])) continue;
                    var type = ComponentSurfaceBinding.FindType(components[i], typeof(Component));
                    UiStatus.Line(type != null ? UiState.Ok : UiState.Warning, type != null ? type.FullName : $"This project has no component '{components[i].Trim()}'.");
                }
                if (remove >= 0)
                {
                    components.RemoveAt(remove);
                    GUI.changed = true;
                }
                if (!UiActions.Button("Add Component", "Adds a line for another component.")) return;
                components.Add("");
                GUI.changed = true;
            });
        }
    }
}
