// WholeFile.cs — a file written whole or not at all.
//
// The content goes to a temporary file beside the target and takes the target's place in one step once it is complete.
// A write that throws, a job cancelled in the middle of it or an editor that dies leaves the old file as it was and no
// half of a new one. What a tab saves goes through here; the FBX writes have their own swap in FbxExport, which also
// checks the new file before it replaces the old.
//
// The temporary file ends in .tmp, which Unity does not import. Safe on any thread.
//
// On Windows the swap fails for a moment while another process holds the target open without letting it be deleted
// (Unity's own file watch, an indexer, an antivirus scan just after the file changed): "Unable to remove the file
// to be replaced". The swap is tried again a few times over about a second before that is thrown.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace SashaRX.UnityMeshLab
{
    internal static class WholeFile
    {
        // Retries of a swap another process holds up, after 20, 40, ... 640 ms: about 1.3 s in all.
        internal const int SwapRetries = 6;
        const int SwapDelayMs = 20;

        internal static void WriteAllText(string path, string text) => Write(path, temporary => File.WriteAllText(temporary, text));

        internal static void WriteAllBytes(string path, byte[] bytes) => Write(path, temporary => File.WriteAllBytes(temporary, bytes));

        internal static void WriteAllLines(string path, IEnumerable<string> lines) => Write(path, temporary => File.WriteAllLines(temporary, lines));

        // The lines of a worker that can be cancelled: a cancel asked while they were made or written is seen once they
        // stand in the temporary file and throws there, the target as it was. Past it only the swap is left.
        internal static void WriteAllLines(string path, IEnumerable<string> lines, CancellationToken cancel) => Write(path, temporary =>
        {
            File.WriteAllLines(temporary, lines);
            cancel.ThrowIfCancellationRequested();
        });

        /// <summary>
        /// <paramref name="write"/> fills the temporary file it is given, which then takes the place of
        /// <paramref name="path"/>; the folder is made when missing. With <paramref name="overwrite"/> off a file
        /// already there is kept and the answer is false. Throws what the write or the swap throws, the target untouched.
        /// Once <paramref name="giveUp"/> answers true, a swap that another process holds up is not tried again: its failure is thrown.
        /// </summary>
        internal static bool Write(string path, Action<string> write, bool overwrite = true, Func<bool> giveUp = null)
        {
            string target = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            // A short name of its own in the target's folder: on the same volume, so the swap is one step, and no
            // longer than a name the folder already takes, however long the target's is.
            string temporary = Path.Combine(Path.GetDirectoryName(target), Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                write(temporary);
                int attempt = 0;
                while (true)
                {
                    try
                    {
                        if (overwrite && File.Exists(target))
                            File.Replace(temporary, target, null);
                        else
                        {
                            try { File.Move(temporary, target); }
                            catch (IOException) when (!overwrite && File.Exists(target)) { return false; }
                        }
                        return true;
                    }
                    // Each try looks again whether the target is there: a failed replace can leave it renamed away.
                    catch (IOException) when (attempt < SwapRetries && File.Exists(temporary) && !(giveUp?.Invoke() ?? false))
                    {
                        System.Threading.Thread.Sleep(SwapDelayMs << attempt);
                        // Asked again after the wait: what it asks about may have come true in it.
                        if (giveUp?.Invoke() ?? false) throw;
                        attempt++;
                    }
                }
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }
    }
}
