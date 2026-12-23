using System;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Menu entry points can also be invoked through Unity MCP execute_menu_item.</summary>
    internal static class TransferDiagnosticCommands
    {
        static bool replayRunning;
        const string Menu = "Tools/Mesh Lab/Diagnostics/";
        const string CaptureLogPrefix = "[TransferCapture] ";

        internal static UvToolHub FindHub()
        {
            foreach (var hub in Resources.FindObjectsOfTypeAll<UvToolHub>())
                if (hub.DiagnosticContext != null && hub.DiagnosticContext.MeshEntries.Count > 0) return hub;
            throw new InvalidOperationException("Open Mesh Lab and select a LODGroup first.");
        }

        [MenuItem(Menu + "Capture Current Transfer State")]
        internal static void CaptureCurrent()
        {
            try { CaptureCurrentSafe(FindHub().DiagnosticContext); }
            catch (Exception error) { UvtLog.Error(UvtLog.Category.Benchmark, CaptureLogPrefix + error.Message); }
        }

        internal static void CaptureCurrentSafe(UvToolContext ctx)
        {
            try { TransferCaseCapture.CaptureCurrent(ctx); }
            catch (Exception error) { UvtLog.Error(UvtLog.Category.Benchmark, CaptureLogPrefix + error.Message); }
        }

        [MenuItem(Menu + "Capture Next Transfer Run")]
        static void Arm()
        {
            try {
                FindHub().DiagnosticContext.CaptureNextTransfer = true;
                UvtLog.Info(UvtLog.Category.Benchmark, CaptureLogPrefix + "Armed for the next Full Pipeline or Transfer run.");
            }
            catch (Exception error) { UvtLog.Error(UvtLog.Category.Benchmark, CaptureLogPrefix + error.Message); }
        }

        [MenuItem(Menu + "Run Captured Full Pipeline")]
        internal static void RunCapturedPipeline()
        {
            try {
                var hub = FindHub();
                var workflow = hub.DiagnosticWorkflow;
                if (workflow == null) throw new InvalidOperationException("Enable the UV Transfer library first.");
                // The tab takes the model shown when it is opened: it has none before.
                hub.SelectToolById(((IUvTool)workflow).ToolId);
                workflow.RunCapturedPipeline();
            }
            catch (Exception error) { UvtLog.Error(UvtLog.Category.Benchmark, CaptureLogPrefix + error.Message); }
        }

        [MenuItem(Menu + "Replay Last Transfer Capture")]
        internal static void ReplayLast() => _ = Replay(TransferCaseCapture.LastManifest);

        [MenuItem(Menu + "Replay Transfer Capture File")]
        static void ReplayFile()
        {
            string path = UiDialogs.OpenFile("Transfer capture manifest", SweepRunner.ReportsRoot(), "json");
            if (!string.IsNullOrEmpty(path)) _ = Replay(path);
        }

        internal static async Task Replay(string path)
        {
            if (replayRunning) return;
            replayRunning = true;
            try { await TransferCaseReplay.Replay(path); }
            catch (Exception error) { UvtLog.Error(UvtLog.Category.Benchmark, "[TransferReplay] " + error.Message); }
            finally { replayRunning = false; }
        }

        internal static void Draw(UvToolContext ctx)
        {
            EditorGUILayout.LabelField("Transfer capture & replay", EditorStyles.boldLabel);
            if (ctx == null) return;
            using (new EditorGUI.DisabledScope(UvProgress.IsActive || ctx.DiagnosticCapture != null)) {
                ctx.CaptureNextTransfer = EditorGUILayout.ToggleLeft("Capture next Full Pipeline / Transfer run", ctx.CaptureNextTransfer);
                using (new EditorGUI.DisabledScope(ctx.MeshEntries.Count == 0))
                    if (GUILayout.Button("Capture current state")) CaptureCurrentSafe(ctx);
                using (new EditorGUI.DisabledScope(!File.Exists(TransferCaseCapture.LastManifest)))
                {
                    if (GUILayout.Button("Replay last capture (twice)")) ReplayLast();
                    if (GUILayout.Button("Compare transfer methods on last capture")) TransferBenchmarkCommands.LastCapture();
                }
                if (GUILayout.Button("Run synthetic transfer benchmark")) TransferBenchmarkCommands.Synthetic();
            }
            EditorGUILayout.HelpBox("Next-run capture records exact mesh inputs and cross-LOD hints. Replay compares UV2 and shell matching without changing the scene.", MessageType.Info);
        }
    }
}
