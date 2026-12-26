// MeshLabProjectSettingsPage.cs — Project Settings ▸ Mesh Lab, the page over MeshLabProjectSettings: which tabs
// are shown, how files are saved, the values new work starts with, how a level is read, the player, the recipes of Prepare
// with what they share, the instructions for AI agents, and the settings for whoever works on Mesh Lab itself. Each
// part is a fold whose closed header says what is set in it, so the page is a list of ten lines to begin with.
//
// A tab opens the page at the part it is about: Open(Recipes), Open(SceneRules). The other parts fold then, so
// the one asked for is what the page shows. The recipes are drawn in MeshLabProjectSettingsPage.Recipes.cs, the
// agents' part in MeshLabProjectSettingsPage.Agents.cs.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static partial class MeshLabProjectSettingsPage
    {
        /// <summary>Where the page stands in the Project Settings window.</summary>
        internal const string Path = "Project/Mesh Lab";

        // The parts of the page, by the names Open takes: in the page's order.
        internal const string Tabs = "Tabs", Saving = "Saving", Defaults = "Defaults", SceneRules = "SceneRules", Player = "Player",
            Recipes = "Recipes", Surfaces = "Surfaces", LodComponents = "LodComponents", Agents = "Agents", Debug = "Debug";

        /// <summary>The parts in the order they stand on the page.</summary>
        internal static readonly IReadOnlyList<string> Sections = new[] { Tabs, Saving, Defaults, SceneRules, Player, Recipes, Surfaces, LodComponents, Agents, Debug };

        static string FoldKey(string section) => "Settings." + section;

        /// <summary>
        /// Opens Project Settings ▸ Mesh Lab at a part of it (<see cref="Recipes"/>, <see cref="SceneRules"/>, …), the
        /// others folded; without one, as the page was left. <paramref name="recipe"/>: the recipe to unfold among the
        /// recipes, by its place in the list.
        /// </summary>
        internal static void Open(string section = null, int recipe = -1)
        {
            if (Sections.Contains(section))
                foreach (string part in Sections) UiFolds.Set(FoldKey(part), part == section);
            if (section == Recipes && recipe >= 0)
                for (int i = 0; i < (MeshLabProjectSettings.Instance.recipes?.Count ?? 0); i++) UiFolds.Set(RecipeKey(i), i == recipe);
            UiHoldMeter.UnityCall("opening the Project Settings window", () => SettingsService.OpenProjectSettings(Path));
            SettingsService.RepaintAllSettingsWindow();
        }

        /// <summary><see cref="Open(string, int)"/> at a recipe of the project; at the recipes when it is none of them.</summary>
        internal static void Open(PrepareRecipe recipe) =>
            Open(Recipes, recipe == null ? -1 : MeshLabProjectSettings.Instance.recipes?.IndexOf(recipe) ?? -1);

        [SettingsProvider]
        static SettingsProvider CreateProvider()
        {
            return new SettingsProvider(Path, SettingsScope.Project)
            {
                guiHandler = _ => Draw(),
                activateHandler = (search, root) =>
                {
                    namesInScene.Clear();
                    ForgetAgents();
                },
                keywords = new HashSet<string>
                {
                    "mesh", "lab", "tab", "atlas", "repack", "padding",
                    "uv", "sidecar", "ao", "vertex", "lightmap", "fbx", "binary",
                    "prepare", "collider", "surface", "preset", "recipe", "requirement",
                    "probe", "light", "room", "zone", "glass", "scene", "rules", "visibility", "player", "log", "debug", "rays",
                    "agent", "ai", "codex", "claude", "mcp",
                },
            };
        }

        static void Draw()
        {
            var settings = MeshLabProjectSettings.Instance;
            // The window's list of pages stands beside the page; the fields take the rest up to their limit.
            float width = Mathf.Clamp(EditorGUIUtility.currentViewWidth - UiTheme.SettingsWidth,
                UiTheme.SettingsWidth, UiTheme.SettingsWidth + UiTheme.FieldMaxWidth - UiTheme.FieldWidth);
            float outer = UiFields.BeginColumn(width);
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = UiTheme.LabelWidth;
            try
            {
                UiSection.Gap();
                UiStatus.Note("Settings of this project, kept in ProjectSettings/MeshLabSettings.asset and saved as you change them, with no Undo. "
                    + "What is yours alone on this computer says so.");
                DrawTabs(settings);

                EditorGUI.BeginChangeCheck();
                DrawSaving(settings);
                DrawDefaults(settings);
                DrawSceneRules(settings.probeScene ??= new ProbeSceneRules());
                DrawPlayer(settings.visibilityPlayer ??= new VisibilityPlayer());
                DrawRecipes(settings.recipes ??= new List<PrepareRecipe>());
                DrawSurfaces(settings.surfaceBinding ??= new SurfaceBindingSettings());
                DrawLodComponents(settings.lodGroupComponents ??= new List<string>());
                if (EditorGUI.EndChangeCheck()) SaveIfChanged(settings);

                DrawAgents();
                DrawDebug(settings);
            }
            finally
            {
                EditorGUIUtility.labelWidth = labelWidth;
                UiFields.EndColumn(outer);
            }
        }

        // The settings as they were last saved from here; null while something else may have changed them since.
        static string saved;

        [InitializeOnLoadMethod]
        static void HearChanges() => MeshLabProjectSettings.Changed += () => saved = null;

        // A fold opened inside the page is a change to IMGUI and none of the settings: the file is written, and its
        // readers told, only when a value differs.
        static void SaveIfChanged(MeshLabProjectSettings settings)
        {
            string now = EditorJsonUtility.ToJson(settings);
            if (now == saved) return;
            MeshLabProjectSettings.SaveAndTell();
            saved = now;
        }

        static void Part(string section, string title, Func<string> summary, Action body, bool openByDefault = false)
        {
            UiSection.Gap();
            UiSection.FoldBox(FoldKey(section), title, summary, body, openByDefault);
        }

        // ── Which tabs are shown ──

        /// <summary>A tab as the list names it: in the order of the window's own rows.</summary>
        sealed class TabRow
        {
            internal Type type;
            internal string id, name, about;
        }

        static List<TabRow> tabs;

        // A tab's name is a constant of its class, read without making the tab: its constructor may hold what only the window needs.
        static List<TabRow> TabRows() => tabs ??= MeshLabModuleRegistry.ToolTypes()
            .Select(type => (type, id: MeshLabModuleRegistry.Metadata(type)?.Id))
            .Select(t => new TabRow { type = t.type, id = t.id, name = NameOf(t.type), about = t.id == null ? null : HubTabGroups.Info(t.id)?.About })
            .OrderBy(t => PlaceOf(t.id)).ThenBy(t => t.name, StringComparer.Ordinal).ToList();

        static string NameOf(Type type)
        {
            try { return ((IUvTool)FormatterServices.GetUninitializedObject(type)).ToolName ?? type.Name; }
            catch (Exception error)
            {
                UvtLog.Verbose($"[Settings] the name of the tab {type.Name} was not read: {error.Message}");
                return type.Name;
            }
        }

        static int PlaceOf(string id)
        {
            int at = 0;
            foreach (var group in HubTabGroups.All)
                foreach (var tab in group.Tabs)
                {
                    if (tab.ToolId == id) return at;
                    at++;
                }
            return int.MaxValue;
        }

        static void DrawTabs(MeshLabProjectSettings settings)
        {
            settings.disabledToolIds ??= new List<string>();
            settings.disabledLibraryIds ??= new List<string>();
            Part(Tabs, "Tabs Shown", () =>
            {
                int hidden = TabRows().Count(t => t.id != null && settings.disabledToolIds.Contains(t.id));
                return hidden == 0 ? "all" : $"{MeshValidation.Plural(hidden, "tab is", "tabs are")} hidden";
            }, () =>
            {
                UiStatus.Note("Untick the tabs this project has no use for. A hidden tab's saved work stays as it is.");
                var registry = new MeshLabModuleRegistry(settings.disabledToolIds, settings.disabledLibraryIds);
                EditorGUI.BeginChangeCheck();
                foreach (var tab in TabRows())
                {
                    if (tab.id == null)
                    {
                        UiStatus.Line(UiState.Warning, $"{tab.name}: its class carries no MeshLabTool attribute, so the window does not show it.");
                        continue;
                    }
                    bool shown = UiFields.Check(tab.name, tab.about ?? "Show this tab in the Mesh Lab window.", !settings.disabledToolIds.Contains(tab.id));
                    MeshLabProjectSettings.SetDisabled(settings.disabledToolIds, tab.id, !shown);
                    string reason = shown ? registry.ToolUnavailableReason(tab.type) : null;
                    if (reason != null) UiStatus.Line(UiState.Warning, $"Not shown: {reason}. Turn it on under Debug ▸ Shared Libraries.");
                }
                if (EditorGUI.EndChangeCheck()) MeshLabProjectSettings.SaveModules();
            }, openByDefault: true);
        }

        // ── How files are saved ──

        static void DrawSaving(MeshLabProjectSettings settings)
        {
            Part(Saving, "Saving", () => $"{settings.fbxFormat} FBX, UV2 {(settings.sidecarMode ? "kept in sidecars" : "without sidecars")}", () =>
            {
                settings.fbxFormat = UiFields.Choice("FBX Format",
                    "How every FBX that Mesh Lab writes is stored. Binary is smaller, loads faster and is what 3D programs write; ASCII is text, for a comparison in version control.",
                    settings.fbxFormat);
                bool sidecars = UiFields.Check(PostprocessorDefineManager.Title,
                    "On: the lightmap UV made by UV2 Transfer is also kept in a file beside the model (<model>_uv2data.asset) and put back on every import, "
                    + "so it outlives a new export from the 3D program. Off: a lightmap UV that is not saved into the FBX lasts until the model is imported again.\n"
                    + "Unity reimports all models when the import step changes, or the FBX files with saved UVs when the step stays. Mesh Lab asks first.",
                    settings.sidecarMode);
                // Asked once the page is drawn: the answer may start a compile.
                if (sidecars != settings.sidecarMode) UiLater.RunOnce(sidecars ? TurnSidecarsOn : (EditorApplication.CallbackFunction)TurnSidecarsOff);
                if (settings.sidecarMode)
                {
                    if (!PostprocessorDefineManager.InModelImport)
                        UiStatus.Line(UiState.Warning, "Unity has not compiled Mesh Lab's step of the models' import yet: until it has, no model takes the UV2 of its sidecar. An error in the Console holds it up.");
                    return;
                }
                UiStatus.Note("Off: only what is saved into the FBX stays. Prepare's step 6 UV2 does not write the FBX, so what it makes lasts one import.");
                if (!PostprocessorDefineManager.InModelImport) return;
                UiStatus.Note("Mesh Lab is still a step of the models' import. Only sidecars that keep collision at the model's origin need it.");
                if (UiActions.Button("Take Mesh Lab out of the Import",
                        "For when no sidecar keeps collision at the model's origin any more. Unity then compiles the scripts and imports every model of the project again, once; it asks first."))
                    UiLater.RunOnce(TurnSidecarsOff);
            });
        }

        static void TurnSidecarsOn() => PostprocessorDefineManager.Switch(true);

        static void TurnSidecarsOff() => PostprocessorDefineManager.Switch(false);

        // ── What new work starts with ──

        static readonly string[] ChannelTypes = { "Vertex Color", "UV0", "UV1", "UV2", "UV3", "UV4" };
        static readonly string[] ColourComponents = { "R", "G", "B", "A", "RGB" };
        static readonly string[] UvComponents = { "X", "Y" };

        static void DrawDefaults(MeshLabProjectSettings settings)
        {
            settings.aoChannelType = Mathf.Clamp(settings.aoChannelType, 0, ChannelTypes.Length - 1);
            string[] components = settings.aoChannelType == 0 ? ColourComponents : UvComponents;
            if (settings.aoChannelComp < 0 || settings.aoChannelComp >= components.Length) settings.aoChannelComp = 0;
            Part(Defaults, "Defaults", () => $"lightmap UV {settings.StartDensity:0.##} texels per meter, occlusion in {ChannelTypes[settings.aoChannelType]} {components[settings.aoChannelComp]}", () =>
            {
                UiStatus.Note("What a tab starts with when the Mesh Lab window opens. A model with settings of its own keeps them.");
                settings.lightmapDensity = UiFields.Slider("Texels per Meter",
                    "UV2 Transfer: how fine the lightmap layout of a model with no settings of its own is. Set it to your scenes' Lightmap Resolution.", settings.StartDensity, .5f, 100f);
                settings.atlasResolution = Mathf.Max(1, UiFields.Int("Atlas Resolution",
                    "UV2 Transfer: the side of the layout in pixels. Used only where the layout is sized by a fixed resolution in place of texels per meter.", settings.atlasResolution));
                settings.shellPaddingPx = UiFields.IntSlider("Island Spacing",
                    "The gap between two UV islands, in pixels of the atlas. Too small a gap lets the light of one island bleed into the next.", settings.shellPaddingPx, 0, 16);
                settings.borderPaddingPx = UiFields.IntSlider("Border Spacing",
                    "The gap between the islands and the edge of the atlas, in pixels.", settings.borderPaddingPx, 0, 16);
                settings.repackPerMesh = UiFields.Check("Atlas per Mesh",
                    "On: each mesh of a model fills a lightmap layout of its own. Off: the meshes share one.", settings.repackPerMesh);
                settings.aoChannelType = UiFields.Popup("Occlusion Channel",
                    "Where a new bake of the tab Baking writes ambient occlusion: the vertex colours or a UV set of the mesh.", settings.aoChannelType, ChannelTypes);
                settings.aoChannelComp = UiFields.Popup("Occlusion Component",
                    "Which value of that channel takes the occlusion: a colour's R, G, B or A (RGB: all three), or a UV's X or Y.",
                    Mathf.Min(settings.aoChannelComp, (settings.aoChannelType == 0 ? ColourComponents : UvComponents).Length - 1),
                    settings.aoChannelType == 0 ? ColourComponents : UvComponents);
            });
        }

        // ── How a level is read ──

        static void DrawSceneRules(ProbeSceneRules rules)
        {
            Part(SceneRules, "Scene Rules", () => string.IsNullOrEmpty(rules.zonePrefix) ? "no rooms by name" : $"rooms are named {rules.zonePrefix}…", () =>
            {
                UiStatus.Note("How the Light Probes and Visibility tabs read a level: which objects are rooms, which hold the walls, what is one piece of furniture. "
                    + "The names in a new project are examples from another one: leave a field empty that does not fit your levels, everything works without them. "
                    + "Names are matched exactly, case included; several stand with commas between them.");
                rules.zonePrefix = UiFields.Text("Room Name Prefix",
                    "An object whose name starts with this is a room, listed under its name. Empty: no room is known by its name, and the rooms are found from "
                    + "the hierarchy and the geometry.", rules.zonePrefix);
                rules.openGroundContainers = UiFields.Words("Open Ground Container",
                    "An object named as a room under (or itself) an object with this name is the street, not a room: "
                    + "it is not offered as a room, and the open ground takes it.", rules.openGroundContainers);
                SayWhichAreMissing(rules.openGroundContainers);
                rules.architectureContainers = UiFields.Words("Shell Container",
                    "What is drawn on or under an object with this name is the room's shell: walls, floors, ceilings. The rest is furniture.", rules.architectureContainers);
                SayWhichAreMissing(rules.architectureContainers);
                rules.objectContainers = UiFields.Words("Object Container",
                    "Each direct child of an object with this name is one object (a chair with all its parts). "
                    + "What stands under none belongs to the topmost object of the scene it is in.", rules.objectContainers);
                SayWhichAreMissing(rules.objectContainers);
                rules.glassWords = UiFields.Words("Glass Word",
                    "A material whose name holds this word is glass: a window, not a wall. Case is ignored.", rules.glassWords);
                rules.transparentIsGlass = UiFields.Check("Transparent Is Glass",
                    "A transparent material (render queue above 2500) is glass too, whatever its name.", rules.transparentIsGlass);
                rules.ignoredNamespaces = UiFields.Words("Ignored Namespace",
                    "Objects under a component of this C# namespace (another probe tool's helpers, say) are left out.", rules.ignoredNamespaces);
                rules.centreComponents = UiFields.Words("Probe at Centre",
                    "An object with a component of this type (the class name, or with its namespace: a door, a breakable pane) gets a probe at the centre of what it shows "
                    + "outside the lightmaps. A leaf that takes part in the bake (Contribute GI, Receive GI from the probes) gets two instead, one at each side, "
                    + "where it is while it opens. These probes are always kept.", rules.centreComponents);
                rules.referenceRoot = UiFields.Text("Reference Root",
                    "The topmost object of the scene whose sphere colliders mark probes placed by hand, to compare a result with. It is left out of the level itself. Empty: none.",
                    rules.referenceRoot);
                SayWhichAreMissing(rules.referenceRoot);
                using (new EditorGUILayout.HorizontalScope())
                {
                    UiFields.Label("Player Layer",
                        "The layer of the player's body. A collider on a layer this one does not collide with (Project Settings ▸ Physics) does not stop the player.");
                    rules.playerLayer = EditorGUILayout.LayerField(Mathf.Clamp(rules.playerLayer, 0, 31), GUILayout.Width(UiFields.FieldWidth));
                    GUILayout.FlexibleSpace();
                }
            });
        }

        static void DrawPlayer(VisibilityPlayer player)
        {
            var settings = new VisibilitySettings();
            player.PutInto(settings);
            Part(Player, "Player", () => VisibilityPlayerFields.Summary(settings), () =>
            {
                UiStatus.Note("The player of this game, whose eyes the tab Visibility looks through. Everyone in the project starts from these numbers, "
                    + "so a level gives all of you the same result. Numbers typed in the tab itself are a try: they stay on the computer they were typed on.");
                VisibilityPlayerFields.Draw(settings);
                player.Take(settings);
            });
        }

        // The names the page asked the open scenes for: once when it opens, and once for a name typed.
        static readonly Dictionary<string, bool> namesInScene = new Dictionary<string, bool>();

        // Names of the rules that no active object of the open scenes has, said under their field: examples left in, or a
        // typing error.
        static void SayWhichAreMissing(IEnumerable<string> names)
        {
            string missing = string.Join(", ", names.Where(name => !InOpenScene(name)));
            if (missing.Length > 0) UiStatus.Note("No active object of this name in the open scene: " + missing + ".");
        }

        static void SayWhichAreMissing(string name) => SayWhichAreMissing(new[] { name });

        static bool InOpenScene(string name)
        {
            // A slash asks Unity for a path, not for a name.
            if (string.IsNullOrWhiteSpace(name) || name.Contains("/")) return true;
            if (!namesInScene.TryGetValue(name, out bool found)) namesInScene[name] = found = GameObject.Find(name) != null;
            return found;
        }

        // ── For whoever works on Mesh Lab, and what is this computer's alone ──

        static void DrawDebug(MeshLabProjectSettings settings)
        {
            Part(Debug, "Debug", () => settings.showDebugUI ? "Show Debug UI is on" : $"log level {UvtLog.Current}", () =>
            {
                EditorGUI.BeginChangeCheck();
                settings.showDebugUI = UiFields.Check("Show Debug UI",
                    "Shows what is made for the work on Mesh Lab itself: the Diagnostics tab (sweeps, benchmarks, log filters, FBX metrics) and the Debug folds of the other tabs. "
                    + "It also turns on the menu Tools ▸ Mesh Lab ▸ Diagnostics, and Sweep Test Suite under Assets ▸ Create ▸ Mesh Lab. Without it these items are grey.", settings.showDebugUI);
                if (EditorGUI.EndChangeCheck()) MeshLabProjectSettings.SaveAndTell();

                UvtLog.Current = UiFields.Choice("Log Level",
                    "How much Mesh Lab writes to the Console. Info is the usual; Verbose adds every step, for a report of a problem. Yours alone, on this computer.", UvtLog.Current);
                RayBackendSetting.Draw();
                DrawLibraries(settings);
                DrawMaintenance();
            });
        }

        static void DrawLibraries(MeshLabProjectSettings settings)
        {
            int off = MeshLabModuleRegistry.Libraries.Count(l => settings.disabledLibraryIds.Contains(l.Id));
            if (!UiSection.Fold("Settings.Libraries", "Shared Libraries", false, off == 0 ? "all on" : $"{off} off")) return;
            UiStatus.Note("The parts of Mesh Lab the tabs are built on. A library turned off takes away every tab that needs it.");
            EditorGUI.BeginChangeCheck();
            foreach (var library in MeshLabModuleRegistry.Libraries)
            {
                string needs = library.Requires.Length == 0 ? "Needs no other library." : "Needs: " + string.Join(", ", library.Requires.Select(LibraryName)) + ".";
                bool on = UiFields.Check(library.Name, needs, !settings.disabledLibraryIds.Contains(library.Id));
                MeshLabProjectSettings.SetDisabled(settings.disabledLibraryIds, library.Id, !on);
            }
            if (EditorGUI.EndChangeCheck()) MeshLabProjectSettings.SaveModules();
        }

        static string LibraryName(string id) => MeshLabModuleRegistry.Libraries.FirstOrDefault(l => l.Id == id)?.Name ?? id;

        static void DrawMaintenance()
        {
            UiSection.Gap();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Delete All Sidecars",
                        "Deletes every <model>_uv2data.asset of the project: the lightmap UVs, collision and settings Mesh Lab keeps beside the models. "
                        + "It counts them and asks first. No Undo.", UiRole.Danger))
                    UiLater.Run(UvToolHub.NukeAllSidecarsStatic);
                if (UiActions.Button("Reset to Defaults",
                        "Puts the settings on this page back to what a new project starts with, the recipes too: all but Log Level and Fast Ray Queries, which are yours alone and not the project's. "
                        + "The models, their sidecars and the scenes stay as they are.", UiRole.Danger)
                    && UiDialogs.Ask("Reset Mesh Lab Settings",
                        "Put every Mesh Lab setting of this project back to its default?\n\nThe recipes of Prepare, the scene rules and the hidden tabs are reset too. Log Level and Fast Ray Queries stay as they are: they are yours alone, on this computer. There is no Undo.",
                        "Reset", "Cancel"))
                    UiLater.Run(ResetProject);
                void ResetProject()
                {
                    if (PostprocessorDefineManager.IsEnabled())
                        PostprocessorDefineManager.Switch(false, MeshLabProjectSettings.ResetToDefaults);
                    else MeshLabProjectSettings.ResetToDefaults();
                }
                GUILayout.FlexibleSpace();
            }
        }
    }
}
