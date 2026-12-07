// WholeFile.cs — a file written whole or not at all.
//
// The content goes to a temporary file beside the target and takes the target's place in one step once it is complete.
// A write that throws, a job cancelled in the middle of it or an editor that dies leaves the old file as it was and no
// half of a new one. What a tab saves goes through here; the FBX writes have their own swap in FbxExport, which also
// checks the new file before it replaces the old.
//
// The temporary file ends in .tmp, which Unity does not import. Safe on any thread.

using System;
using System.Collections.Generic;
using System.IO;

namespace SashaRX.UnityMeshLab
{
    internal static class WholeFile
    {
        internal static void WriteAllText(string path, string text) => Write(path, temporary => File.WriteAllText(temporary, text));

        internal static void WriteAllBytes(string path, byte[] bytes) => Write(path, temporary => File.WriteAllBytes(temporary, bytes));

        internal static void WriteAllLines(string path, IEnumerable<string> lines) => Write(path, temporary => File.WriteAllLines(temporary, lines));

        /// <summary>
        /// <paramref name="write"/> fills the temporary file it is given, which then takes the place of
        /// <paramref name="path"/>; the folder is made when missing. With <paramref name="overwrite"/> off a file
        /// already there is kept and the answer is false. Throws what the write or the swap throws, the target untouched.
        /// </summary>
        internal static bool Write(string path, Action<string> write, bool overwrite = true)
        {
            string target = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            // A short name of its own in the target's folder: on the same volume, so the swap is one step, and no
            // longer than a name the folder already takes, however long the target's is.
            string temporary = Path.Combine(Path.GetDirectoryName(target), Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                write(temporary);
                if (overwrite && File.Exists(target))
                    File.Replace(temporary, target, null);
                else
                {
                    try { File.Move(temporary, target); }
                    catch (IOException) when (!overwrite && File.Exists(target)) { return false; }
                }
                return true;
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }
    }
}
