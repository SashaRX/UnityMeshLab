using System;
using System.Threading;
using System.Threading.Tasks;
namespace SashaRX.UnityMeshLab
{
    internal sealed class StructureProxyPreviewWork<T> : IDisposable
    {
        Task<T> pending;
        CancellationTokenSource cancellation;
        bool invalidated, disposed;
        internal bool IsRunning => pending != null;
        // All lifecycle methods are called on the owner thread. Only detached managed work
        // enters Task.Run; no completion callback can touch a closed/reloaded Unity window.
        internal bool Start(Func<CancellationToken,T> operation, int timeoutMilliseconds = 30000)
        {
            if (disposed || pending != null) return false;
            if (operation == null || timeoutMilliseconds < 1 || timeoutMilliseconds > 120000)
                throw new ArgumentException("A bounded operation and timeout are required.");
            invalidated = false;
            cancellation = new CancellationTokenSource();
            cancellation.CancelAfter(timeoutMilliseconds);
            var token = cancellation.Token;
            pending = Task.Run(() => operation(token), token);
            return true;
        }
        internal void Cancel() { invalidated = true; cancellation?.Cancel(); }
        internal bool TryTake(out T result, out string error)
        {
            result = default; error = null;
            if (pending == null || !pending.IsCompleted) return false;
            try {
                var value = pending.GetAwaiter().GetResult();
                if (invalidated || cancellation.IsCancellationRequested) error = "Cancelled or timed out; no result published.";
                else result = value;
            }
            catch (OperationCanceledException) { error = "Cancelled or timed out; no result published."; }
            catch (Exception exception) { error = exception.Message; }
            finally { pending = null; cancellation.Dispose(); cancellation = null; invalidated = false; }
            return true;
        }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true; Cancel();
            var task = pending; var source = cancellation;
            pending = null; cancellation = null;
            if (task == null) { source?.Dispose(); return; }
            // Observe even a late fault and dispose only after the worker releases its token.
            task.ContinueWith(completed => { var ignored = completed.Exception; source.Dispose(); },
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }
}
