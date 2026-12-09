// UiDialogs.cs — every dialog and file panel Mesh Lab opens, each through UiHoldMeter.WhileUserAnswers:
// the time a user spends reading and answering one is theirs, not a hold of the editor, so the meter
// leaves it out of the span it falls in. Never call EditorUtility.DisplayDialog or a file panel elsewhere.

using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal static class UiDialogs
    {
        /// <summary>EditorUtility.DisplayDialog: true when the user chose <paramref name="ok"/>.</summary>
        internal static bool Ask(string title, string message, string ok, string cancel = "") =>
            UiHoldMeter.WhileUserAnswers(() => EditorUtility.DisplayDialog(title, message, ok, cancel));

        /// <summary>EditorUtility.DisplayDialogComplex: 0 ok, 1 cancel, 2 alt.</summary>
        internal static int Choose(string title, string message, string ok, string cancel, string alt) =>
            UiHoldMeter.WhileUserAnswers(() => EditorUtility.DisplayDialogComplex(title, message, ok, cancel, alt));

        internal static string SaveFile(string title, string directory, string defaultName, string extension) =>
            UiHoldMeter.WhileUserAnswers(() => EditorUtility.SaveFilePanel(title, directory, defaultName, extension));

        internal static string SaveFileInProject(string title, string defaultName, string extension, string message) =>
            UiHoldMeter.WhileUserAnswers(() => EditorUtility.SaveFilePanelInProject(title, defaultName, extension, message));

        internal static string OpenFile(string title, string directory, string extension) =>
            UiHoldMeter.WhileUserAnswers(() => EditorUtility.OpenFilePanel(title, directory, extension));

        internal static string OpenFolder(string title, string folder, string defaultName) =>
            UiHoldMeter.WhileUserAnswers(() => EditorUtility.OpenFolderPanel(title, folder, defaultName));

        /// <summary>A window of ours shown modal (EditorWindow.ShowModalUtility), its wait left out of the meter.</summary>
        internal static void ShowModal(EditorWindow window) =>
            UiHoldMeter.WhileUserAnswers(() => { window.ShowModalUtility(); return true; });
    }
}
