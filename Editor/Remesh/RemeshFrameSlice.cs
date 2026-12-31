using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// The main-thread steps of a run that awaits its stages: they go on until a few ms of a frame are used, then the editor
    /// has its turn. The same share as a slice of a <see cref="UiJob"/>.
    /// </summary>
    internal sealed class RemeshFrameSlice
    {
        readonly Stopwatch used = Stopwatch.StartNew();

        /// <summary>After a step: gives the frame back once its share is used, and ends a run cancelled meanwhile.</summary>
        internal async Task Rest(CancellationToken token)
        {
            if (used.Elapsed.TotalSeconds < UiJob.SliceSeconds) return;
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            used.Restart();
        }
    }
}
