// UiEscapeStop.cs — Escape held down stops the work that holds the editor.
//
// A loop on the main thread that runs long holds the editor: no frame is drawn, so the
// strip's Cancel cannot be pressed, and a loop that polls UvProgress.CancelRequested never
// sees it. The main thread cannot be stopped from outside; what this does is let the user
// ask from outside. A watch thread looks ten times a second: when the main thread has drawn
// no frame for HeldSeconds while a cancelable operation is in flight (a UiJob's, or a tool's
// own UvProgress.Begin(..., cancelable: true)) and Escape is down in the editor's window, it
// sets the operation's cancel, as the strip's Cancel does. The loop sees it at its next look
// at UvProgress.CancelRequested, a UiJob's step at its next UiJob.Checkpoint or UiLoopGuard
// round, and stops there as it would after Cancel. Work that never looks is not stopped; it is
// named in the log, with what holds the editor.
//
// Escape is read from the keyboard's state, not from an event: events wait for the main
// thread. Only on Windows, and only while a window of this process is in front; elsewhere it
// does nothing. A short tap is no stop: Escape must be seen down twice in a row.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal static class UiEscapeStop
    {
        /// <summary>How long the main thread draws no frame before it counts as held.</summary>
        internal const double HeldSeconds = 1.0;

        const int LookMilliseconds = 100;
        // Looks in a row Escape must be seen down: a tap meant for a dialog is no stop.
        const int DownLooks = 2;

        static long lastFrame = Stopwatch.GetTimestamp();
        static int downInRow;
        static Timer timer;

        /// <summary>While set, the watch thread does not look (tests give the looks themselves).</summary>
        internal static bool Paused { get => paused; set => paused = value; }
        static volatile bool paused;

        /// <summary>Whether Escape is down in a window of this editor. Read on the watch thread; tests replace it.</summary>
        internal static Func<bool> EscapeDown { get; set; } = KeyboardEscapeDown;

        [InitializeOnLoadMethod]
        static void Hook()
        {
            EditorApplication.update -= Frame;
            EditorApplication.update += Frame;
            Frame();
            if (timer == null && Works) timer = new Timer(_ => { if (!Paused) Look(); }, null, LookMilliseconds, LookMilliseconds);
            AssemblyReloadEvents.beforeAssemblyReload -= Unhook;
            AssemblyReloadEvents.beforeAssemblyReload += Unhook;
        }

        static void Unhook()
        {
            timer?.Dispose();
            timer = null;
        }

        // The main thread drew a frame.
        static void Frame() => Interlocked.Exchange(ref lastFrame, Stopwatch.GetTimestamp());

        /// <summary>Forgets the looks that saw Escape down (tests start from none).</summary>
        internal static void ForgetLooks() => downInRow = 0;

        /// <summary>How long since the main thread's last frame, in seconds.</summary>
        internal static double SinceFrame(long now) => (now - Interlocked.Read(ref lastFrame)) / (double)Stopwatch.Frequency;

        /// <summary>One look of the watch thread. Returns whether it asked the operation in flight to stop.</summary>
        internal static bool Look() => Look(Stopwatch.GetTimestamp());

        internal static bool Look(long now)
        {
            try
            {
                if (!UvProgress.CancelableNow || SinceFrame(now) < HeldSeconds)
                {
                    downInRow = 0;
                    return false;
                }
                if (!EscapeDown())
                {
                    downInRow = 0;
                    return false;
                }
                if (++downInRow < DownLooks) return false;
                downInRow = 0;
                if (!UvProgress.RequestCancelFromAnyThread()) return false;
                UvtLog.Warn("Escape held while \"" + UvProgress.CancelableTitle + "\" held the editor: it is asked to stop, as Cancel does. "
                    + "It stops at its next look at its cancel; work that never looks runs to its end.");
                return true;
            }
            catch (Exception)
            {
                // A domain going away, or no keyboard to read: nothing to stop.
                return false;
            }
        }

        /// <summary>Whether Escape held down stops work on this computer: the keyboard's state is read on Windows only.</summary>
        internal static bool Works => Environment.OSVersion.Platform == PlatformID.Win32NT;

        static bool KeyboardEscapeDown()
        {
            if (!Works) return false;
            IntPtr front = GetForegroundWindow();
            if (front == IntPtr.Zero) return false;
            GetWindowThreadProcessId(front, out uint process);
            if (process != (uint)CurrentProcess.Value) return false;
            return (GetAsyncKeyState(VkEscape) & 0x8000) != 0;
        }

        const int VkEscape = 0x1B;

        static readonly Lazy<int> CurrentProcess = new Lazy<int>(() =>
        {
            using (var self = Process.GetCurrentProcess()) return self.Id;
        });

        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int key);

        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    }
}
