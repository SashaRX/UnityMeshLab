// BenchmarkStage.cs — where a benchmark of the Diagnostics tab runs: a context and a UV workflow of its own.
//
// A benchmark binds its host to one spawned model after another. On the window's context that would take the shown
// model away from every tab for as long as it runs, and drop what is not saved on it. Here the window keeps its
// model and only its UV2 settings are taken over, as they stand when the benchmark starts.
using System;

namespace SashaRX.MeshLab
{
    internal sealed class BenchmarkStage
    {
        readonly UvToolContext context = new UvToolContext();
        readonly UvCanvasView canvas = new UvCanvasView();
        readonly UvTransferWorkflow workflow = new UvTransferWorkflow();
        bool closed;

        internal IBenchmarkHost Host => workflow;

        internal BenchmarkStage(UvToolContext settings, SymmetrySplitShells.ThresholdMode symmetry)
        {
            CopySettings(settings, context);
            // Every model runs with these: one with settings of its own in its sidecar does not put them in their place.
            context.SettingsLent = true;
            canvas.Init();
            workflow.OnActivate(context, canvas);
            workflow.SymmetrySplitMode = symmetry;
        }

        /// <summary>Lets go of the workflow and its materials. The benchmark has put its spawned models away before.</summary>
        internal void Close()
        {
            if (closed) return;
            closed = true;
            try { workflow.OnDeactivate(); }
            catch (Exception ex) { UvtLog.Warn(UvtLog.Category.Benchmark, "[Bench] Closing the benchmark's workflow: " + ex.Message); }
            finally { canvas.Cleanup(); }
        }

        /// <summary>Every setting of a UV2 run, and nothing of the model shown or of how it is shown.</summary>
        internal static void CopySettings(UvToolContext from, UvToolContext to)
        {
            UvTransferPipelineSettings.Of(from).ApplyTo(to);
            // What a model's own settings do not hold.
            to.PipeSettings = from.PipeSettings;
            to.XatlasBlockSize = from.XatlasBlockSize;
            to.LodsShareLod0Lightmap = from.LodsShareLod0Lightmap;
        }
    }
}
