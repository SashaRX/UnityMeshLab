using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// A tab that moved to the shared interface layer stays on it: its file holds no colour
    /// literal, no tint of its own, no numeric size, no help box, no file written in place and no copy of a helper
    /// (Documentation~/Dev/UI_GUIDELINES.md). A tab's pull request adds its files to the list.
    /// </summary>
    public class UiMigratedTabsTests
    {
        static readonly string[] Migrated =
        {
            "Editor/Tools/VisibilityTool.cs",
            "Editor/Tools/VisibilityTool.Actions.cs",
            "Editor/Tools/VisibilityTool.Kept.cs",
            "Editor/Tools/VisibilityTurnedOff.cs",
            "Editor/Tools/VisibilityExport.cs",
            "Editor/Tools/CollisionMeshTool.cs",
            "Editor/Tools/CollisionMeshTool.Batch.cs",
            "Editor/Tools/CollisionMeshTool.Parts.cs",
            "Editor/Tools/CollisionMeshTool.Preview.cs",
            "Editor/Tools/CollisionMeshTool.Result.cs",
            "Editor/Tools/CollisionMeshTool.Scene.cs",
            "Editor/Tools/CollisionMeshTool.Settings.cs",
            "Editor/Tools/CollisionMeshToolPlans.cs",
            "Editor/Tools/CollisionMeshToolState.cs",
            // Light Probes, every file of the tab.
            "Editor/Tools/LightProbesTool.cs",
            "Editor/Tools/LightProbesLayout.cs",
            "Editor/Tools/LightProbesDiagrams.cs",
            "Editor/Tools/LightProbesRooms.cs",
            "Editor/Tools/LightProbesResult.cs",
            "Editor/Tools/LightProbesDraftPanel.cs",
            "Editor/Tools/LightProbesBaked.cs",
            "Editor/Tools/LightProbesPrediction.cs",
            "Editor/Tools/LightProbesNext.cs",
            "Editor/Tools/LightProbesGroups.cs",
            "Editor/Tools/LightProbesAreas.cs",
            "Editor/Tools/LightProbesHeader.cs",
            "Editor/Tools/LightProbesDebug.cs",
            "Editor/Tools/LightProbesInspect.cs",
            "Editor/Tools/LightProbesOverlay.cs",
            "Editor/Tools/LightProbesStructure.cs",
            "Editor/Tools/LightProbesSight.cs",
            "Editor/Tools/LightProbesShown.cs",
            "Editor/Tools/LightProbesPipeline.cs",
            "Editor/Tools/LightProbesFoundRooms.cs",
            "Editor/Tools/LightProbesRefine.cs",
            // Prepare, every file of the tab, and the Project Settings page with its recipes.
            "Editor/Tools/PrepareTool.cs",
            "Editor/Tools/PrepareTool.Results.cs",
            "Editor/Tools/PrepareTool.Finding.cs",
            "Editor/Tools/PrepareTool.Validate.cs",
            "Editor/Settings/MeshLabProjectSettingsPage.cs",
            "Editor/Settings/MeshLabProjectSettingsPage.Recipes.cs",
            "Editor/Tools/VertexColorBakingTool.cs",
            "Editor/Tools/VertexColorBakingTool.Layers.cs",
            "Editor/Tools/VertexColorBakingTool.Keep.cs",
            "Editor/Tools/VertexColorBakingTool.Save.cs",
            "Editor/Tools/TextureAoBakePanel.cs",
            "Editor/Tools/LodGenerationTool.cs",
            "Editor/Tools/LodGenerationTool.Preview.cs",
            "Editor/Tools/PivotTool.cs",
            "Editor/Tools/PivotTool.Elements.cs",
            "Editor/Tools/PivotTool.Meshes.cs",
            "Editor/Tools/PivotTool.Models.cs",
            "Editor/Tools/PivotTool.Picked.cs",
            "Editor/Tools/PivotTool.Tree.cs",
            "Editor/Tools/FoliageNormalsTool.cs",
            "Editor/Tools/FoliageNormalsTool.Sidebar.cs",
            "Editor/Tools/RemeshBakeTool.cs",
            "Editor/Tools/RemeshBakeTool.Stages.cs",
            "Editor/Tools/RemeshBakeTool.Result.cs",
            // Texture Packer: the tab and the panel it shows.
            "Editor/Tools/TextureChannelPackerTool.cs",
            "Editor/Textures/TextureChannelPackerPanel.cs",
            // UV2 Transfer: the sidebar of the shared UV workflow (its canvas and Scene view drawing stay in UvTransferWorkflow.cs).
            "Editor/Uv/UvTransferWorkflow.Panel.cs",
            "Editor/Uv/UvTransferWorkflow.Stages.cs",
            "Editor/Uv/UvTransferWorkflow.Result.cs",
            "Editor/Uv/UvTransferWorkflow.Settings.cs",
            // UV2 Transfer: the Setup list of a model's meshes (switches, All / None, one mesh again).
            "Editor/Uv/UvTransferWorkflow.MeshParts.cs",
            // Remove Saved UV2: the one question of the tab's button and the canvas's.
            "Editor/Uv/SavedUv2Removal.cs",
            // Cleanup, every file of the tab.
            "Editor/Tools/CleanupTool.cs",
            "Editor/Tools/CleanupTool.CheckModel.cs",
            "Editor/Tools/CleanupTool.FbxFile.cs",
            "Editor/Tools/CleanupTool.Findings.cs",
            "Editor/Tools/CleanupTool.Levels.cs",
            "Editor/Tools/CleanupTool.MaterialReplace.cs",
            "Editor/Tools/CleanupTool.MeshChecks.cs",
            "Editor/Tools/CleanupTool.MeshDefects.cs",
            "Editor/Tools/CleanupTool.SkinnedMeshes.cs",
            "Editor/Tools/CleanupTool.WithoutLodGroup.cs",
            // The question before a save overwrites FBX files.
            "Editor/Assets/FbxOverwritePrompt.cs",
            // The FBX files of a group of models, each with its tick, in Hierarchy Mode.
            "Editor/Framework/FbxSaveSelection.cs",
            // LOD Setup.
            "Editor/Tools/PrefabBuilderTool.cs",
            "Editor/Tools/PrefabBuilderTool.Levels.cs",
            "Editor/Tools/PrefabBuilderTool.WithoutLodGroup.cs",
            // Diagnostics.
            "Editor/Tools/DiagnosticsTool.cs",
            // The Start tab, and the guide beside every tab.
            "Editor/Tools/StartTool.cs",
            "Editor/Guide/GuidePane.cs",
            "Editor/Guide/GuidePageView.cs",
        };

        static readonly (string pattern, string instead)[] Banned =
        {
            (@"new\s+Color(32)?\s*\(", "a colour literal: name a UiRole or a UiState; a Scene view colour goes to the tab's palette"),
            (@"\bGUI\.(backgroundColor|contentColor|color)\s*=", "a tint set by hand: UiActions and UiStatus colour by role and state"),
            (@"GUILayout\.(Min|Max)?(Width|Height)\(\s*[0-9.]", "a numeric size: UiTheme, or a named column of the tab's list"),
            (@"EditorGUILayout\.HelpBox\(", "a help box: UiStatus.Message or UiEmptyState"),
            (@"Display(Cancelable)?ProgressBar\(", "a modal progress dialog: UiJob"),
            (@"\bFile\.(WriteAll\w+|AppendAll\w+|Create|OpenWrite)\(", "a file written in place: WholeFile writes it whole or not at all"),
            (@"\bclass\s+Ui[A-Z]\w*", "a private copy of a helper of Editor/Ui"),
            (@"KeyCode\.(UpArrow|DownArrow|PageUp|PageDown|Home|End|F2)\b", "a list's key read by hand: UiKeys (UiList.Keys, UiKeys.Tree)"),
        };

        // What a migrated tab still does against a rule, with what ends it. An entry that matches nothing any more
        // fails APendingExceptionIsStillNeeded: the debt is paid, remove the line.
        // None now: Visibility's read of the open scenes was the last (a modal bar, until the read became a UiJob).
        static readonly (string file, string pattern, string until)[] Pending = { };

        static string PackageRoot => UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(UvToolHub).Assembly).resolvedPath;

        // The lines of a source that break a rule, each with what to use instead. Comment lines do not count.
        static List<string> Violations(string source, string file = null)
        {
            var found = new List<string>();
            string[] lines = source.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.StartsWith("//") || IsPending(file, line)) continue;
                foreach (var (pattern, instead) in Banned)
                    if (Regex.IsMatch(line, pattern))
                        found.Add($"line {i + 1}: {instead}: {line}");
            }
            return found;
        }

        static bool IsPending(string file, string line)
        {
            foreach (var (pendingFile, pattern, _) in Pending)
                if (pendingFile == file && Regex.IsMatch(line, pattern)) return true;
            return false;
        }

        [TestCaseSource(nameof(Migrated))]
        public void AMigratedTabDrawsThroughTheLayer(string file)
        {
            string path = Path.Combine(PackageRoot, file);
            Assert.IsTrue(File.Exists(path), "The migrated tab's file is where the list says: " + path);
            var violations = Violations(File.ReadAllText(path), file);
            Assert.IsEmpty(violations, file + " left the shared layer:\n" + string.Join("\n", violations));
        }

        [Test]
        public void APendingExceptionIsStillNeeded()
        {
            foreach (var (file, pattern, until) in Pending)
            {
                string source = File.ReadAllText(Path.Combine(PackageRoot, file));
                Assert.IsTrue(Regex.IsMatch(source, pattern), $"{file} no longer needs its exception ({until}): remove it from Pending");
                Assert.Contains(file, Migrated);
            }
        }

        [Test]
        public void TheRulesCatchWhatTheyName()
        {
            Assert.AreEqual(1, Violations("var c = new Color(1f, 0f, 0f);").Count);
            Assert.AreEqual(1, Violations("GUI.backgroundColor = tint;").Count);
            Assert.AreEqual(1, Violations("GUI.contentColor = colour;").Count);
            Assert.AreEqual(1, Violations("GUILayout.Button(label, GUILayout.Height(30));").Count);
            Assert.AreEqual(1, Violations("GUILayout.Label(text, GUILayout.MaxWidth(200f));").Count);
            Assert.AreEqual(1, Violations("EditorGUILayout.HelpBox(text, MessageType.Info);").Count);
            Assert.AreEqual(1, Violations("EditorUtility.DisplayProgressBar(title, info, 0.5f);").Count);
            Assert.AreEqual(1, Violations("static class UiFields").Count);
            Assert.AreEqual(1, Violations("if (e.keyCode == KeyCode.DownArrow) picked++;").Count);

            Assert.IsEmpty(Violations("// GUI.backgroundColor = tint; was here before"));
            Assert.IsEmpty(Violations("GUILayout.Label(text, GUILayout.Width(UiTheme.LabelWidth));"));
            Assert.IsEmpty(Violations("GUILayout.Label(text, GUILayout.Width(StateColumn));"));
            Assert.IsEmpty(Violations("Handles.color = VisibilityPalette.Of(r.state);"));
            Assert.IsEmpty(Violations("var previous = GUI.contentColor;"));
        }

        // A full-window tab's branch of the hub's OnGUI left before the strips were drawn: its tabs had no progress
        // and no Cancel.
        [Test]
        public void AFullWindowTabHasTheProgressStripsUnderIt()
        {
            string source = File.ReadAllText(Path.Combine(PackageRoot, "Editor/Framework/UvToolHub.cs"));
            int content = source.IndexOf("fullWindow.OnDrawWindowContent();", System.StringComparison.Ordinal);
            Assert.GreaterOrEqual(content, 0);
            int leaves = source.IndexOf("return;", content, System.StringComparison.Ordinal);
            int strips = source.IndexOf("DrawProgressStrips();", content, System.StringComparison.Ordinal);
            Assert.IsTrue(strips > content && strips < leaves, "The strips are drawn before the full-window branch returns");
        }
    }
}
