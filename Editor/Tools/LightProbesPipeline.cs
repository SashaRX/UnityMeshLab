// LightProbesPipeline.cs — what in the project makes the tab's work of no use, or a part of the ground missing from it, said
// before a calculation of minutes and not after it: Adaptive Probe Volumes, with which Unity ignores every LightProbeGroup,
// and Unity Terrain, whose ground the calculation does not read. ProbeVolumesSetting reads the first from the render pipeline
// asset by the name of its setting (the package references no render pipeline).

using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    // The render pipeline asset's Light Probe System: Light Probe Groups, or Adaptive Probe Volumes.
    internal static class ProbeVolumesSetting
    {
        // The setting as the Universal and the High Definition pipeline keep it: an enum whose second value is Adaptive Probe
        // Volumes in both.
        static readonly string[] Paths = { "m_LightProbeSystem", "m_RenderPipelineSettings.lightProbeSystem" };
        const int AdaptiveProbeVolumes = 1;

        /// <summary>Whether the pipeline asset lights moving objects with Adaptive Probe Volumes. No asset (the Built-in pipeline)
        /// and an asset without the setting (another pipeline, another version) say no.</summary>
        internal static bool On(Object pipeline)
        {
            if (pipeline == null)
                return false;
            using (var asset = new SerializedObject(pipeline))
            {
                foreach (string path in Paths)
                {
                    var setting = asset.FindProperty(path);
                    if (setting != null && (setting.propertyType == SerializedPropertyType.Enum || setting.propertyType == SerializedPropertyType.Integer))
                        return setting.intValue == AdaptiveProbeVolumes;
                }
            }
            return false;
        }
    }

    internal sealed partial class LightProbesTool
    {
        const string ProbeVolumesWarning = "This project lights moving objects with Adaptive Probe Volumes. Unity ignores Light Probe Groups in this mode. "
            + "To use this tab, choose Light Probe Groups in the render pipeline asset (Light Probe System).";
        const string ProbeVolumesNoBake = "The project uses Adaptive Probe Volumes: a bake gives no light to the probes of a Light Probe Group.";

        bool probeVolumes;
        // The window had the focus at the last frame drawn: the setting is changed in another window, so it is read again when
        // the user is back in this one, never per frame.
        bool windowFocused;

        // The asset in use: the quality level's own where it has one, else the project's.
        void ReadPipeline() => probeVolumes = ProbeVolumesSetting.On(GraphicsSettings.currentRenderPipeline);

        // Once a frame, on Layout.
        void ReadPipelineOnFocus()
        {
            bool focused = EditorWindow.focusedWindow is UvToolHub;
            if (focused && !windowFocused)
                ReadPipeline();
            windowFocused = focused;
        }

        void DrawPipelineWarning() => UiStatus.Message(UiState.Warning, probeVolumes ? ProbeVolumesWarning : null);

        // ── Unity Terrain ──

        // The scene's terrains with a collider a player stands on, from Unity's own list of terrains (no scan of the scene), read on
        // Layout: what is drawn does not change between the events of a frame.
        int terrains;

        int Terrains()
        {
            if (Event.current.type != EventType.Layout)
                return terrains;
            var scene = SceneManager.GetActiveScene();
            terrains = 0;
            foreach (var terrain in Terrain.activeTerrains)
                if (terrain.gameObject.scene == scene && terrain.TryGetComponent(out TerrainCollider ground) && ground.enabled && !ground.isTrigger)
                    terrains++;
            return terrains;
        }

        internal static string TerrainWords(int terrains) => terrains == 0 ? null
            : $"The scene has {MeshValidation.Plural(terrains, "Unity Terrain", "Unity Terrains")}, and the ground of a Terrain is not read yet: it gets no probes. "
                + "Add a mesh or box collider over it, or place those probes by hand.";
    }
}
