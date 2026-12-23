// DiagnosticResults.cs — what the last diagnostic of each group came to, for the line the Diagnostics tab draws under
// the group: started there or from the menu, the answer stands in one place, with the file it wrote.
using System;
using System.Collections.Generic;

namespace SashaRX.UnityMeshLab
{
    /// <summary>The box of the Diagnostics tab a result is told in.</summary>
    internal enum DiagnosticGroup { Capture, Bench, Reports }

    /// <summary>How a diagnostic ended: in words, and the file or folder it wrote (null: none).</summary>
    internal readonly struct DiagnosticResult
    {
        internal readonly UiState state;
        internal readonly string words, path;
        internal readonly DateTime time;

        internal DiagnosticResult(UiState state, string words, string path, DateTime time)
        {
            this.state = state;
            this.words = words;
            this.path = path;
            this.time = time;
        }
    }

    internal static class DiagnosticResults
    {
        static readonly Dictionary<DiagnosticGroup, DiagnosticResult> last = new Dictionary<DiagnosticGroup, DiagnosticResult>();

        /// <summary>A result was told: the tab redraws.</summary>
        internal static event Action Changed;

        internal static void Tell(DiagnosticGroup group, UiState state, string words, string path = null)
        {
            last[group] = new DiagnosticResult(state, words, path, DateTime.Now);
            Changed?.Invoke();
        }

        /// <summary>The same for a diagnostic that failed: the reason in its first line, the rest is in the Console.</summary>
        internal static void Failed(DiagnosticGroup group, string what, string reason)
            => Tell(group, UiState.Error, what + ": " + FirstLine(reason));

        internal static bool TryGet(DiagnosticGroup group, out DiagnosticResult result) => last.TryGetValue(group, out result);

        internal static void Forget() => last.Clear();

        internal static string FirstLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return "no reason given";
            int end = text.IndexOfAny(new[] { '\r', '\n' });
            return end < 0 ? text : text.Substring(0, end);
        }

        /// <summary>"24 of 24 runs", and "stopped after 3 of 24 runs" for what did not get to its end.</summary>
        internal static string Count(int done, int asked, string one, string many, bool stopped)
            => (stopped ? "stopped after " : "") + done + " of " + asked + " " + (asked == 1 ? one : many);
    }
}
