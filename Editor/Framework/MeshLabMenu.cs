// MeshLabMenu.cs — the item of Tools ▸ Mesh Lab that opens the package's page of the Project Settings: which tabs
// are shown, how files are saved, the defaults, the scene rules of Light Probes and Visibility, the recipes of
// Prepare, Show Debug UI.
//
// The menu from top to bottom: the window (0), the checks of what is selected and Prepare (20–23), collision in the
// file (40–42), this item (60), and the developer's Diagnostics (DiagnosticsMenu, 900 on). Each item stands with the
// code it runs; a new one takes its place by its priority, and items more than ten apart are parted by a line.
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal static class MeshLabMenu
    {
        internal const string SettingsPath = "Tools/Mesh Lab/Project Settings…";

        [MenuItem(SettingsPath, false, 60)]
        static void OpenSettings() => MeshLabProjectSettingsPage.Open();
    }
}
