using System;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>Menu entry points can also be invoked through Unity MCP execute_menu_item.</summary>
    internal static class TransferDiagnosticCommands
    {
        static bool replayRunning;
        internal const string CaptureNowPath = DiagnosticsMenu.Root + "Capture Current Transfer State";
        internal const string CaptureNextPath = DiagnosticsMenu.Root + "Capture Next Transfer Run";
        internal const string CapturedPipelinePath = DiagnosticsMenu.Root + "Run Captured Full Pipeline";
        internal const string ReplayLastPath = DiagnosticsMenu.Root + "Replay Last Transfer Capture";
        internal const string ReplayFilePath = DiagnosticsMenu.Root + "Replay Transfer Capture File";
        const string CaptureLogPrefix = "[TransferCapture] ";

        static void CaptureFailed(Exception error)
        {
            UvtLog.Error(UvtLog.Category.Benchmark, CaptureLogPrefix + error.Message);
            DiagnosticResults.Failed(DiagnosticGroup.Capture, "Nothing was captured", error.Message);
        }

        internal static UvToolHub FindHub()
        {
            foreach (var hub in UvToolHub.OpenWindows)
                if (hub.DiagnosticContext != null && hub.DiagnosticContext.MeshEntries.Count > 0) return hub;
            throw new InvalidOperationException("Open Mesh Lab and select a LODGroup first.");
        }

        [MenuItem(CaptureNowPath, false, DiagnosticsMenu.Transfer)]
        internal static void CaptureCurrent()
        {
            try { CaptureCurrentSafe(FindHub().DiagnosticContext); }
            catch (Exception error) { CaptureFailed(error); }
        }

        internal static void CaptureCurrentSafe(UvToolContext ctx)
        {
            try { TransferCaseCapture.CaptureCurrent(ctx); }
            catch (Exception error) { CaptureFailed(error); }
        }

        [MenuItem(CaptureNextPath, false, DiagnosticsMenu.Transfer + 1)]
        static void Arm()
        {
            try {
                FindHub().DiagnosticContext.CaptureNextTransfer = true;
                UvtLog.Info(UvtLog.Category.Benchmark, CaptureLogPrefix + "Armed for the next Full Pipeline or Transfer run.");
            }
            catch (Exception error) { CaptureFailed(error); }
        }

        [MenuItem(CapturedPipelinePath, false, DiagnosticsMenu.Transfer + 2)]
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
            catch (Exception error) { CaptureFailed(error); }
        }

        [MenuItem(ReplayLastPath, false, DiagnosticsMenu.Transfer + 3)]
        internal static void ReplayLast() => _ = Replay(TransferCaseCapture.LastManifest);

        [MenuItem(ReplayFilePath, false, DiagnosticsMenu.Transfer + 4)]
        internal static void ReplayFile()
        {
            string path = UiDialogs.OpenFile("Transfer capture manifest", SweepRunner.ReportsRoot(), "json");
            if (!string.IsNullOrEmpty(path)) _ = Replay(path);
        }

        internal static async Task Replay(string path)
        {
            if (replayRunning) return;
            replayRunning = true;
            try
            {
                var report = await TransferCaseReplay.Replay(path);
                var (state, words) = ReplayTold(report);
                DiagnosticResults.Tell(DiagnosticGroup.Capture, state, words, Path.Combine(report.folder, "replay.json"));
            }
            catch (OperationCanceledException)
            {
                DiagnosticResults.Tell(DiagnosticGroup.Capture, UiState.Warning, "The replay was stopped before its first transfer.");
            }
            catch (Exception error)
            {
                UvtLog.Error(UvtLog.Category.Benchmark, "[TransferReplay] " + error.Message);
                DiagnosticResults.Failed(DiagnosticGroup.Capture, "The capture was not replayed", error.Message);
            }
            finally { replayRunning = false; }
        }

        /// <summary>What a replay found, for the Diagnostics tab: whether every transfer came out as captured, both times.</summary>
        internal static (UiState state, string words) ReplayTold(TransferCaseReplay.Report report)
        {
            int same = report.pairs.FindAll(pair => string.IsNullOrEmpty(pair.error) && pair.baselineEqual && pair.repeatEqual).Count;
            string of = same + " of " + report.pairs.Count + (report.pairs.Count == 1 ? " transfer" : " transfers");
            if (report.complete) return (UiState.Ok, "Replayed twice: " + of + " gave the same UV2 as the capture.");
            return same == report.pairs.Count
                ? (UiState.Warning, "The replay was stopped: " + of + " replayed gave the same UV2 as the capture.")
                : (UiState.Warning, "Replayed twice: only " + of + " gave the same UV2 as the capture.");
        }
    }
}
