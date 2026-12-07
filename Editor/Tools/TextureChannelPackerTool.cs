// TextureChannelPackerTool.cs — the Texture Packer tab: the hub's side of TextureChannelPackerPanel.
// The panel holds the sources, the settings and the export; the tab shows it in the whole window
// (settings column and the three textures, UiColumns), keeps it alive behind another tab while a
// load or an export is in flight, and names that work to the hub: progress and Cancel stand in
// the strip at the bottom of the window, as for every tab.

using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    [MeshLabTool("texture_channel_packer", MeshLabLibraries.Core)]
    internal sealed class TextureChannelPackerTool : MeshLabTab, IUvToolFullWindow, IUvToolWindowPreferences, IUvToolRestoreWindowPreferences
    {
        TextureChannelPackerPanel panel;

        public override string ToolName => "Texture Packer";
        public override string ToolId => "texture_channel_packer";
        public override int ToolOrder => 80;

        protected override void OnActivated()
        {
            if (!panel)
            {
                panel = ScriptableObject.CreateInstance<TextureChannelPackerPanel>();
                panel.hideFlags = HideFlags.HideAndDontSave;
                panel.RequestRepaint = PanelChanged;
                panel.RestoreWindowPreferences();
            }
            panel.Shown = true;
        }

        // The panel holds decoded sources and GPU thumbnails: it goes with the tab, unless its work is in flight,
        // which goes on behind the next tab and ends there.
        protected override void OnDeactivating()
        {
            if (!panel) return;
            SaveWindowPreferences();
            panel.Shown = false;
            if (!panel.Working) Release();
        }

        protected override void OnClosing() => Release();

        // The panel repaints whenever its work moves or ends: behind another tab, once nothing is in flight,
        // it goes as it would have gone on leaving the tab (after the panel's own call has returned).
        void PanelChanged()
        {
            Repaint();
            if (panel && !panel.Shown && !panel.Working) Later(ReleaseIfIdle);
        }

        void ReleaseIfIdle()
        {
            if (panel && !panel.Shown && !panel.Working) Release();
        }

        void Release()
        {
            if (!panel) return;
            panel.RequestRepaint = null;
            Object.DestroyImmediate(panel);
            panel = null;
        }

        protected override bool OwnWork => panel && panel.Working;
        protected override string OwnWorkWords => panel ? panel.WorkWords : null;
        protected override bool OwnWorkCancelling => panel && panel.WorkCancelling;
        protected override void CancelOwnWork() { if (panel) panel.CancelWork(); }

        public void SaveWindowPreferences() { if (panel) panel.SaveWindowPreferences(); }
        public void RestoreWindowPreferences() { if (panel) panel.RestoreWindowPreferences(); }
        public void OnDrawWindowContent() { if (panel) panel.DrawContent(); }
    }
}
