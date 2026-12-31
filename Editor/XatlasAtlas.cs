using System;
using System.Threading;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// The native atlas of a pack that runs inline on a worker: made here, destroyed with this. A cancel of the token asks the
    /// library to stop, so that a long pack ends at its next check and the one native session is free again; what the pack left
    /// is no result then, so the caller looks at the token before it reads. The caller holds the session
    /// (<see cref="XatlasRepack.TryAcquireNativeSession"/>) and frees it after this.
    /// </summary>
    internal sealed class XatlasAtlas : IDisposable
    {
        readonly CancellationTokenRegistration stop;
        volatile bool stopRaised;

        internal XatlasAtlas(CancellationToken token)
        {
            XatlasNative.xatlasCreate();
            stop = token.Register(() => stopRaised = XatlasNative.xatlasRequestStop());
        }

        public void Dispose()
        {
            // Waits for a request being made, so that none reaches the atlas of the next pack.
            stop.Dispose();
            try
            {
                // A request stands in the library until a new atlas is made, and the unwraps, which make none, would all end
                // without a result meanwhile.
                if (stopRaised) XatlasNative.xatlasCreate();
            }
            finally { XatlasNative.xatlasDestroy(); }
        }
    }
}
