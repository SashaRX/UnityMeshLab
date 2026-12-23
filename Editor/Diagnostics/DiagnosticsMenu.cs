// DiagnosticsMenu.cs — Tools ▸ Mesh Lab ▸ Diagnostics: the order of its items and the one rule for all of them.
//
// The items are for who develops Mesh Lab: some run the whole UV2 pipeline on the shown model, others copy models
// into the project. They work only with Project Settings ▸ Mesh Lab ▸ Developer ▸ Show Debug UI on. Unity greys an
// item, it does not hide one, so the submenu stands last.
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal static class DiagnosticsMenu
    {
        internal const string Root = "Tools/Mesh Lab/Diagnostics/";

        // Items more than ten apart are parted by a line in the menu.
        internal const int Transfer = 900;
        internal const int Compare = 920;
        internal const int Reports = 940;
        internal const int Timing = 960;
        internal const int Smoke = 980;

        /// <summary>
        /// Whether an item works now. The ones named here have no other condition; an item with one of its own (a
        /// selection, no job running) asks <see cref="DebugUi.Enabled"/> first in its own validation.
        /// </summary>
        [MenuItem(TransferDiagnosticCommands.CaptureNowPath, true)]
        [MenuItem(TransferDiagnosticCommands.CaptureNextPath, true)]
        [MenuItem(TransferDiagnosticCommands.CapturedPipelinePath, true)]
        [MenuItem(TransferDiagnosticCommands.ReplayLastPath, true)]
        [MenuItem(TransferDiagnosticCommands.ReplayFilePath, true)]
        [MenuItem(TransferBenchmarkCommands.SyntheticPath, true)]
        [MenuItem(TransferBenchmarkCommands.LastCapturePath, true)]
        [MenuItem(TransferBenchmarkCommands.ConfigFilePath, true)]
        [MenuItem(ReverseUvBenchmark.MenuPath, true)]
        [MenuItem(FbxMetricsExporter.ProjectPath, true)]
        [MenuItem(FbxMetricsExporter.HierarchyPath, true)]
        [MenuItem(SmokeRun.EditListPath, true)]
        [MenuItem(ProbeLightDebug.MenuPath, true)]
        internal static bool Shown() => DebugUi.Enabled;
    }
}
