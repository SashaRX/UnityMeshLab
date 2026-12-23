// UvToolHub.Footer.cs — the foot of the sidebar: the two buttons that write the model's FBX.
//
// They are the same on every tab, and what they save is not: the line over them says it
// (IUvToolSave, or the hub's own words), and a button that is off says why. A tab whose save
// is another one draws it beside its result, and has no foot (IUvToolOwnSave).
using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public partial class UvToolHub
    {
        const string OverwriteTooltip =
            "Write the changes into the model's own FBX. Asks first and lists the files; Undo does not bring the old file back.";
        const string ExportTooltip = "Write the model with the changes into a new FBX file. The old one stays as it is.";
        const string MainVersionTooltip =
            "Save the FBX as it is on the git branch main beside this one, under the same name with _main at its end: to compare with, or to go back to. Asks before it replaces a copy saved so before.";

        void DrawSidebarFooter()
        {
            if (ActiveTool is IUvToolOwnSave) return;
            var exporter = ActiveTool as IUvToolFbxExport;
            bool hasMeshEntries = ctx != null && ctx.MeshEntries != null && ctx.MeshEntries.Count > 0;
            bool hasFbx = ctx != null && !string.IsNullOrEmpty(ctx.SourceFbxPath);
            if (modules.LibraryUnavailableReason(MeshLabLibraries.Assets) != null) return;
            if (!hasMeshEntries && exporter == null)
            {
                // A tab that works on the whole hierarchy (reStruct) says "press Overwrite FBX below" for such a model too.
                if (onlyMeshesBelow)
                    UiStatus.Note($"To save changes of '{onlyMeshesBelow.name}' into its FBX, click one of its meshes in the Hierarchy: the save buttons then stand here.");
                return;
            }

            EditorGUILayout.Space(2);
            EditorGUI.DrawRect(GUILayoutUtility.GetRect(0, 1, GUILayout.ExpandWidth(true)), UiTheme.StateColor(UiState.NotRun));
            EditorGUILayout.Space(2);

            if (exporter == null && !hasFbx)
            {
                UiStatus.Message(UiState.NotRun, "This model has no FBX file: its changes stay in the open scene. Mesh Lab saves results into FBX files.");
                return;
            }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            UiStatus.Note(SaveNote(ActiveTool));
            string blockedBy = SaveBlockedBy(ActiveTool, UvProgress.IsActive);
            using (new EditorGUILayout.HorizontalScope())
            {
                bool overwrite = UiActions.Button("Overwrite FBX", OverwriteTooltip, UiRole.Overwrite, blockedBy);
                bool export = UiActions.Button("Export New FBX", ExportTooltip, UiRole.Neutral, blockedBy);
                if (overwrite || export)
                {
                    ExportSidebarFbx(overwrite);
                    GUIUtility.ExitGUI();
                }
            }
            if (blockedBy != null) UiStatus.Note(blockedBy);
#else
            UiStatus.Message(UiState.NotRun, "To save into FBX files, install the package FBX Exporter (com.unity.formats.fbx) in the Package Manager.");
#endif

            if (exporter == null && hasFbx && InGitRepository
                && UiActions.Button("Get Version from main", MainVersionTooltip, blockedBy: UiJob.BusyReason))
            {
                GetVersionFromMain(ctx.SourceFbxPath);
                GUIUtility.ExitGUI();
            }
        }

        // A copy saved before may have been changed or be in use since, and no Undo brings it back: asked about first.
        static void GetVersionFromMain(string fbxPath)
        {
            string copy = MainVersionPath(fbxPath);
            if (File.Exists(copy) && !UiDialogs.Ask("Replace the Copy", "'" + Path.GetFileName(copy) + "' is already there, saved before. "
                    + "It is replaced by the file as it is on the branch main now. Undo does not bring it back.", "Replace", CancelLabel))
                return;
            BackupFbxFromGitMain(fbxPath);
        }

        /// <summary>Where Get Version from main saves an asset's file: beside it, with _main at the end of its name.</summary>
        internal static string MainVersionPath(string assetPath)
        {
            string path = assetPath.Replace('\\', '/');
            string ext = Path.GetExtension(path);
            return path.Substring(0, path.Length - ext.Length) + "_main" + ext;
        }

        /// <summary>What a save from this tab writes.</summary>
        internal static string SaveNote(IUvTool tool)
        {
            string said = (tool as IUvToolSave)?.SaveNote;
            if (!string.IsNullOrEmpty(said)) return said;
            return tool is IUvToolFbxExport
                ? "Saves the result of " + tool.ToolName + " into the model's FBX."
                : "Saves what is already on this model's meshes into its FBX. A result another tab still holds is saved from that tab.";
        }

        /// <summary>Why nothing can be saved now; null when it can.</summary>
        internal static string SaveBlockedBy(IUvTool tool, bool working)
        {
            if (working) return "Work is in flight: wait for it to finish, or cancel it at the bottom of the window.";
            if (!(tool is IUvToolFbxExport exporter) || exporter.CanExportFbx) return null;
            string said = (tool as IUvToolSave)?.SaveBlockedBy;
            return string.IsNullOrEmpty(said) ? "There is no result to save yet." : said;
        }

        static bool? inGitRepository;

        // The branch main can be asked for a file only where the project is the root of a git repository (a worktree has
        // a file named .git in place of the folder). Looked at once.
        static bool InGitRepository
        {
            get
            {
                if (inGitRepository.HasValue) return inGitRepository.Value;
                string git = Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? "", ".git");
                inGitRepository = Directory.Exists(git) || File.Exists(git);
                return inGitRepository.Value;
            }
        }
    }
}
