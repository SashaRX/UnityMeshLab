// EditorCommands.cs — the commands about the editor and the window rather than a model: how things stand now (what runs,
// what is open and selected), the guide's pages as text, and a tab opened for the person to go on in. A caller asks the first
// before it starts anything: a scene with unsaved changes or an operation in flight is a reason to wait or to ask.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    internal static class EditorCommands
    {
        // What is selected can be a whole level: the first of it says what it is.
        const int SelectionShown = 50;

        internal const string GuideId = "guide.read";

        internal static string Version => UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(EditorCommands).Assembly)?.version ?? "";

        internal static IEnumerable<MeshLabCommand> All()
        {
            yield return new MeshLabCommand("editor.status",
                "How things stand: whether something runs and how far it is, Play mode, compiling, the open scenes and whether they are saved, what is selected, and what this project has switched off. Ask it before you start.",
                CommandEffect.ReadOnly, Status)
            {
                Gives = "ready (whether a command can start now) and why not, the operation in flight, the scenes, the selection, the project's settings that matter to a run.",
            };
            yield return new MeshLabCommand(GuideId,
                "A page of Mesh Lab's guide as Markdown: what a tab does, when to use it, what each of its controls does, what to do when something goes wrong. Without a page: the list of pages.",
                CommandEffect.ReadOnly, ReadGuide,
                CommandParameter.Text("page", $"The page's name as the list gives it, as prepare, jobs, words or {GuideLibrary.FirstLesson}."),
                CommandParameter.Text("language", "The language of the page.").OneOf(new[] { "en", "ru" }).Otherwise("en"))
            {
                Gives = "The page's text and its file; or every page with its title.",
                Example = "{\"page\": \"prepare\"}",
            };
            yield return new MeshLabCommand("window.open",
                "Opens a tab of the Mesh Lab window, with a model or an object selected for it if you name one: where a person goes on with what no command does.",
                CommandEffect.Window, OpenWindow,
                CommandParameter.Text("tab", "The tab, by its name in the list help gives.").Needed().OneOf(Tabs().Select(t => t.ToolId)),
                CommandParameter.Text("select", $"A model or prefab (Assets/…) or an object of an open scene ({CommandTargets.ScenePrefix}Root/Child) to select: the window works on what is selected."))
            {
                Gives = "The tab that is open, the job it is for, and what is selected.",
                Changes = "The window in front and, with select, what is selected in the editor. No file.",
                Example = "{\"tab\": \"lod_generation\", \"select\": \"scene:Props/SM_Chair\"}",
            };
        }

        static IEnumerable<HubTabInfo> Tabs() => HubTabGroups.All.SelectMany(g => g.Tabs);

        // ── editor.status ──

        static void Status(CommandRun run)
        {
            string wait = EditorApplication.isPlayingOrWillChangePlaymode ? "The editor is in Play mode."
                : EditorApplication.isCompiling ? "The editor compiles scripts."
                : EditorApplication.isUpdating ? "The editor imports assets."
                : UiJob.BusyReason;
            var settings = MeshLabProjectSettings.Instance;
            var status = new Dictionary<string, object>
            {
                ["ready"] = wait == null,
                ["mesh_lab"] = Version,
                ["unity"] = Application.unityVersion,
                ["play_mode"] = EditorApplication.isPlaying,
            };
            if (wait != null) status["not_ready_because"] = wait;
            if (UvProgress.IsActive) status["running"] = Running();
            if (UiJob.LeftBehind > 0) status["still_stopping"] = $"{UiJob.LeftBehind} cancelled operations still run on their threads: the scripts are not reloaded until they end.";
            status["scenes"] = Scenes();
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null) status["open_prefab"] = stage.assetPath;
            status["selected"] = Selected();
            status["settings"] = new Dictionary<string, object>
            {
                ["uv2_kept_beside_the_fbx"] = ModelUv2.Kept,
                ["fbx_can_be_written"] = FbxCanBeWritten,
                ["prepare_recipes"] = settings.recipes.Where(r => r != null).Select(r => r.name).ToList(),
                ["tabs_switched_off"] = settings.disabledToolIds,
            };
            run.Answer(wait == null ? "The editor is ready." : wait, status);
        }

        // The FBX Exporter package comes with Mesh Lab; without it no step writes a model's file.
        const bool FbxCanBeWritten =
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            true;
#else
            false;
#endif

        static Dictionary<string, object> Running()
        {
            var now = UvProgress.Current;
            var running = new Dictionary<string, object> { ["operation"] = now.title ?? "", ["phase"] = now.phase ?? "" };
            if (now.fraction >= 0f) running["fraction"] = Math.Round(now.fraction, 3);
            // Whose it is decides whether a caller may cancel it: a person's never.
            if (CommandRuns.Current != null) running["run"] = CommandRuns.Current.Id;
            else running["started_by"] = "a person at the window, or a recipe that prepares a new model by itself";
            return running;
        }

        static List<object> Scenes()
        {
            var scenes = new List<object>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                scenes.Add(new Dictionary<string, object>
                {
                    ["scene"] = string.IsNullOrEmpty(scene.path) ? "(never saved)" : scene.path,
                    ["unsaved_changes"] = scene.isDirty,
                    ["loaded"] = scene.isLoaded,
                });
            }
            return scenes;
        }

        static List<string> Selected()
        {
            var selected = Selection.assetGUIDs.Select(AssetDatabase.GUIDToAssetPath)
                .Concat(Selection.gameObjects.Where(o => o.scene.IsValid()).Select(o => CommandTargets.ScenePrefix + PathOf(o.transform))).ToList();
            if (selected.Count <= SelectionShown) return selected;
            int more = selected.Count - SelectionShown;
            selected.RemoveRange(SelectionShown, more);
            selected.Add($"and {more} more");
            return selected;
        }

        internal static string PathOf(Transform node)
        {
            var names = new List<string>();
            for (var t = node; t != null; t = t.parent) names.Add(t.name);
            names.Reverse();
            return string.Join("/", names);
        }

        // ── guide.read ──

        static void ReadGuide(CommandRun run)
        {
            string root = GuideLibrary.Root;
            string folder = root == null ? null : Path.Combine(root, run.Arguments.Text("language")).Replace('\\', '/');
            if (folder == null || !Directory.Exists(folder)) throw new CommandRefusedException("The guide is not in this copy of the package. It is on GitHub: https://github.com/SashaRX/UnityMeshLab/tree/main/Documentation~/Guide");
            var files = Directory.GetFiles(folder, "*.md", SearchOption.AllDirectories).Select(f => f.Replace('\\', '/'))
                .Where(f => !f.EndsWith("/README.md", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.Ordinal).ToList();
            string page = run.Arguments.Text("page");
            if (string.IsNullOrWhiteSpace(page))
            {
                run.Answer($"{files.Count} pages.", new Dictionary<string, object>
                {
                    ["pages"] = files.Select(f => (object)new Dictionary<string, object> { ["page"] = GuideLibrary.IdOf(f), ["title"] = TitleOf(f) }).ToList(),
                });
                return;
            }
            string id = GuideLibrary.IdOf(page.Trim());
            string file = files.FirstOrDefault(f => string.Equals(GuideLibrary.IdOf(f), id, StringComparison.OrdinalIgnoreCase));
            if (file == null)
            {
                string near = CommandArguments.Nearest(id, files.Select(GuideLibrary.IdOf));
                throw new CommandRefusedException($"The guide has no page '{page}'{(near == null ? "" : $": did you mean {near}?")} Without a page, {run.Way.Name(GuideId)} lists them.");
            }
            run.Answer(TitleOf(file), new Dictionary<string, object> { ["page"] = GuideLibrary.IdOf(file), ["text"] = File.ReadAllText(file) },
                brief: () => new Dictionary<string, object> { ["read_the_page_in_its_file"] = file });
        }

        // The first heading, from the first lines alone: the list reads every page.
        static string TitleOf(string file)
        {
            string heading = File.ReadLines(file).Take(10).FirstOrDefault(line => line.StartsWith("# ", StringComparison.Ordinal));
            return heading == null ? Path.GetFileNameWithoutExtension(file) : heading.Substring(2).Trim();
        }

        // ── window.open ──

        static void OpenWindow(CommandRun run)
        {
            if (Application.isBatchMode) throw new CommandRefusedException("This editor runs without windows (batch mode).");
            string tab = run.Arguments.Text("tab");
            if (MeshLabProjectSettings.Instance.disabledToolIds.Contains(tab))
                throw new CommandRefusedException($"The tab {tab} is switched off in this project: Project Settings > Mesh Lab > Tabs Shown turns it on.");
            if (tab == "diagnostics" && !DebugUi.Enabled) throw new CommandRefusedException("The tab diagnostics is shown only with Show Debug UI on (Project Settings > Mesh Lab > Debug).");
            string select = run.Arguments.Text("select");
            var selected = string.IsNullOrWhiteSpace(select) ? null : ToSelect(select.Trim());
            if (selected != null)
            {
                Selection.activeObject = selected;
                EditorGUIUtility.PingObject(selected);
            }
            UvToolHub.OpenWithTool(tab);
            var info = HubTabGroups.Info(tab);
            run.Answer($"The tab {tab} is open{(selected == null ? "" : $" and '{selected.name}' is selected")}.", new Dictionary<string, object>
            {
                ["tab"] = tab,
                ["job"] = info.Job,
                ["does"] = info.About,
            });
        }

        static UnityEngine.Object ToSelect(string name)
        {
            if (name.StartsWith(CommandTargets.ScenePrefix, StringComparison.OrdinalIgnoreCase))
            {
                var found = CommandTargets.InScenes(name.Substring(CommandTargets.ScenePrefix.Length), CommandTargets.AnotherName, out string problem);
                return found != null ? found : throw new CommandRefusedException(problem);
            }
            string path = CommandTargets.ProjectPath(name);
            var asset = path == null ? null : AssetDatabase.LoadMainAssetAtPath(path);
            return asset != null ? asset : throw new CommandRefusedException($"There is no asset at '{name}'.");
        }
    }
}
