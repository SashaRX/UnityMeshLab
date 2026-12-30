using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// The one way this package reads texture data back from the GPU: blit the
    /// source (through an optional material, optionally a sub-rectangle) into a
    /// temporary linear render texture and ReadPixels it into a CPU copy. Every
    /// capture — source maps, lightmap regions, probe cubemaps — goes through here
    /// so the format, colour-space and cleanup rules live in one place. Main thread
    /// only (GPU access); the pixel arrays it returns are free to use on workers.
    /// </summary>
    internal static class GpuReadback
    {
        /// <summary>
        /// How long an asynchronous readback may go unanswered, in editor time seen running, before its task fails with a
        /// <see cref="TimeoutException"/>. A readback is answered within a few frames; one that never is (a lost device,
        /// a request Unity dropped) would leave its awaiting operation waiting for ever, the progress strip taken.
        /// </summary>
        internal const double ReadbackSeconds = 60.0;

        // Time the editor did not run (the machine asleep, a modal dialog) is not counted against a readback.
        const double UnseenSeconds = 10.0;

        /// <summary>
        /// A readable copy of <paramref name="source"/> at width × height. hdr selects
        /// RGBAFloat (linear floats) over RGBA32. material (optional) is the blit
        /// shader; scale/offset (optional) sample the source at uv × scale + offset, so
        /// a sub-rectangle can be read without reading the whole texture. The caller
        /// owns the returned texture (destroy it when done); null when the blit failed.
        /// </summary>
        public static Texture2D Read(Texture source, int width, int height, bool hdr, Material material = null,
            Vector2? scale = null, Vector2? offset = null)
        {
            if (!source || width < 1 || height < 1) return null;
            var previous = RenderTexture.active;
            var rt = RenderTexture.GetTemporary(width, height, 0, hdr ? RenderTextureFormat.ARGBFloat : RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            Texture2D copy = null;
            try {
                if (material) Graphics.Blit(source, rt, material);
                else if (scale.HasValue || offset.HasValue) Graphics.Blit(source, rt, scale ?? Vector2.one, offset ?? Vector2.zero);
                else Graphics.Blit(source, rt);
                RenderTexture.active = rt;
                copy = new Texture2D(width, height, hdr ? TextureFormat.RGBAFloat : TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave };
                copy.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                copy.Apply();
                return copy;
            }
            catch (System.Exception) {
                if (copy) Object.DestroyImmediate(copy);
                return null;
            }
            finally {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        /// <summary>Observe abandoned readbacks while their callbacks retain responsibility for GPU cleanup.</summary>
        internal static Task ObserveFailure(Task task)
            => task.ContinueWith(failed => { _ = failed.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        /// <summary>Cancel the caller's wait without blocking or cancelling the GPU cleanup callback.</summary>
        internal static async Task AwaitReadbacks(Task readbacks, CancellationToken token)
        {
            if (token.CanBeCanceled && !readbacks.IsCompleted) {
                var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (token.Register(() => cancelled.TrySetResult(true))) {
                    if (await Task.WhenAny(readbacks, cancelled.Task) != readbacks) {
                        _ = ObserveFailure(readbacks);
                        token.ThrowIfCancellationRequested();
                    }
                }
            }
            await readbacks;
            token.ThrowIfCancellationRequested();
        }

        /// <summary>Submit on the main thread; complete after GPU readback without waiting for the GPU.</summary>
        public static Task<Color32[]> ReadPixels32Async(Texture source, int width, int height, Material material = null)
            => ReadPixelsAsync<Color32>(source, width, height, RenderTextureFormat.ARGB32, TextureFormat.RGBA32, material);

        /// <summary>Linear HDR pixels, with the same asynchronous lifetime as the byte readback.</summary>
        public static Task<Color[]> ReadColorsAsync(Texture source, int width, int height, Material material = null)
            => ReadPixelsAsync<Color>(source, width, height, RenderTextureFormat.ARGBFloat, TextureFormat.RGBAFloat, material);

        static Task<T[]> ReadPixelsAsync<T>(Texture source, int width, int height, RenderTextureFormat renderFormat,
            TextureFormat pixelFormat, Material material) where T : struct
        {
            if (!source || width < 1 || height < 1) throw new ArgumentException("A valid source texture is required.");
            if (!SystemInfo.supportsAsyncGPUReadback)
                throw new NotSupportedException("Asynchronous texture readback is unavailable on this graphics device.");
            var completion = new TaskCompletionSource<T[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var previous = RenderTexture.active;
            var rt = RenderTexture.GetTemporary(width, height, 0, renderFormat, RenderTextureReadWrite.Linear);
            try {
                if (material) Graphics.Blit(source, rt, material);
                else Graphics.Blit(source, rt);
                AsyncGPUReadback.Request(rt, 0, pixelFormat, request => {
                    try {
                        if (request.hasError) completion.TrySetException(new InvalidOperationException("Asynchronous source texture readback failed."));
                        else completion.TrySetResult(request.GetData<T>().ToArray());
                    }
                    catch (Exception exception) { completion.TrySetException(exception); }
                    finally { RenderTexture.ReleaseTemporary(rt); }
                });
                FailUnanswered(completion, $"{width}×{height} {pixelFormat} texture");
            }
            catch {
                RenderTexture.ReleaseTemporary(rt);
                throw;
            }
            finally { RenderTexture.active = previous; }
            return completion.Task;
        }

        /// <summary>
        /// Fails a readback's task once it has gone unanswered for <paramref name="seconds"/> of editor time, called on the
        /// main thread right after the request. The buffer or the render texture stays with the request: a late answer may
        /// still release it, and the GPU may still be reading it meanwhile.
        /// </summary>
        internal static void FailUnanswered<T>(TaskCompletionSource<T> completion, string what, double seconds = ReadbackSeconds)
        {
            double waited = 0, last = EditorApplication.timeSinceStartup;
            EditorApplication.CallbackFunction watch = null;
            watch = () => {
                double now = EditorApplication.timeSinceStartup, frame = now - last;
                last = now;
                if (frame < UnseenSeconds) waited += frame;
                if (completion.Task.IsCompleted) {
                    EditorApplication.update -= watch;
                    return;
                }
                if (waited < seconds) return;
                EditorApplication.update -= watch;
                if (completion.TrySetException(new TimeoutException(
                        $"The GPU did not answer a {what} readback within {seconds:0} s.")))
                    UvtLog.Warn($"[GPU readback] A {what} readback went unanswered for {seconds:0} s; the operation waiting for it is told it failed.");
            };
            EditorApplication.update += watch;
        }

        /// <summary>Linear float pixels of the source (or of its sub-rectangle) at width × height; null when the blit failed.</summary>
        public static Color[] ReadColors(Texture source, int width, int height, Material material = null,
            Vector2? scale = null, Vector2? offset = null)
        {
            var copy = Read(source, width, height, true, material, scale, offset);
            if (!copy) return null;
            try { return copy.GetPixels(); }
            finally { Object.DestroyImmediate(copy); }
        }
    }
}
