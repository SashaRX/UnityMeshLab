// UiDialogs.cs — every dialog and file panel Mesh Lab opens, each through UiHoldMeter.WhileUserAnswers:
// the time a user spends reading and answering one is theirs, not a hold of the editor, so the meter
// leaves it out of the span it falls in. Never call EditorUtility.DisplayDialog or a file panel elsewhere.
//
// In a step of a job nobody sits before (UiJob.Unattended: a command an agent gave) nothing is shown: a dialog would hold
// the editor until somebody came by. It is answered as its Cancel answers it, and the job hears what was asked.

using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal static class UiDialogs
    {
        /// <summary>EditorUtility.DisplayDialog: true when the user chose <paramref name="ok"/>.</summary>
        internal static bool Ask(string title, string message, string ok, string cancel = "") =>
            Unattended(title, message) ? string.IsNullOrEmpty(cancel) : UiHoldMeter.WhileUserAnswers(() => EditorUtility.DisplayDialog(title, message, ok, cancel));

        /// <summary>EditorUtility.DisplayDialogComplex: 0 ok, 1 cancel, 2 alt.</summary>
        internal static int Choose(string title, string message, string ok, string cancel, string alt) =>
            Unattended(title, message) ? 1 : UiHoldMeter.WhileUserAnswers(() => EditorUtility.DisplayDialogComplex(title, message, ok, cancel, alt));

        internal static string SaveFile(string title, string directory, string defaultName, string extension) =>
            Unattended(title, "a file to save as") ? "" : UiHoldMeter.WhileUserAnswers(() => EditorUtility.SaveFilePanel(title, directory, defaultName, extension));

        internal static string SaveFileInProject(string title, string defaultName, string extension, string message) =>
            Unattended(title, message) ? "" : UiHoldMeter.WhileUserAnswers(() => EditorUtility.SaveFilePanelInProject(title, defaultName, extension, message));

        internal static string OpenFile(string title, string directory, string extension) =>
            Unattended(title, "a file to open") ? "" : UiHoldMeter.WhileUserAnswers(() => EditorUtility.OpenFilePanel(title, directory, extension));

        internal static string OpenFolder(string title, string folder, string defaultName) =>
            Unattended(title, "a folder") ? "" : UiHoldMeter.WhileUserAnswers(() => EditorUtility.OpenFolderPanel(title, folder, defaultName));

        /// <summary>A window of ours shown modal (EditorWindow.ShowModalUtility), its wait left out of the meter; not shown where nobody would answer it.</summary>
        internal static void ShowModal(EditorWindow window)
        {
            if (Unattended(window.titleContent?.text, "a question of its own"))
            {
                // As its closing would: what it was to answer stays as it was made.
                UnityEngine.Object.DestroyImmediate(window);
                return;
            }
            UiHoldMeter.WhileUserAnswers(() => { window.ShowModalUtility(); return true; });
        }

        // Whether nobody is there to answer: the job whose step asks hears the question, and nothing is shown.
        static bool Unattended(string title, string message)
        {
            var hears = UiJob.AskedInstead;
            if (hears == null) return false;
            hears($"{title}: {message}");
            return true;
        }
    }
}
