// LastTransferCapture.cs — the last transfer capture in one line: when it was made, of what, and whether it holds a
// finished run that can be replayed. Its manifest may be tens of megabytes, so it is read on a worker, once per write.
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class LastTransferCapture
    {
        /// <summary>What a manifest says about its capture.</summary>
        internal sealed class Summary
        {
            internal string run, error;
            internal DateTime made;
            internal int finished, pairs;
        }

        internal const string NoCapture = "There is no capture yet: tick Capture the next UV2 run, then run UV2 Transfer.";
        internal const string NoOtherLods = "The captured model has no other LODs, so the run has no transfer to replay.";
        internal const string NothingToReplay = "This capture has no finished run: tick Capture the next UV2 run, then run UV2 Transfer.";
        internal const string NoFinishedRun = "The last capture has no finished run: tick Capture the next UV2 run, then run UV2 Transfer.";

        string path;
        DateTime written;
        bool reading;

        /// <summary>The capture on disk, null while there is none or it is being read.</summary>
        internal Summary Current { get; private set; }

        /// <summary>
        /// Looks whether another capture was made since the last look and reads it: a look at the file's date, cheap enough
        /// for every layout. <paramref name="changed"/> is called on the main thread once it is read.
        /// </summary>
        internal void Look(string manifest, Action changed)
        {
            if (reading) return;
            var file = string.IsNullOrEmpty(manifest) ? null : new FileInfo(manifest);
            if (file == null || !file.Exists)
            {
                path = null;
                Current = null;
                return;
            }
            if (path == manifest && written == file.LastWriteTimeUtc) return;
            path = manifest;
            written = file.LastWriteTimeUtc;
            _ = Read(changed);
        }

        // Nobody waits for the task: what went wrong is the summary's error.
        async Task Read(Action changed)
        {
            reading = true;
            string from = path;
            try { Current = await Task.Run(() => Summarise(from)); }
            catch (Exception ex) { Current = new Summary { error = DiagnosticResults.FirstLine(ex.Message) }; }
            finally { reading = false; }
            changed?.Invoke();
        }

        /// <summary>Safe on a worker. A manifest that cannot be read is a summary with its error.</summary>
        internal static Summary Summarise(string manifest)
        {
            try
            {
                if (new FileInfo(manifest).Length > TransferCaseCapture.MaxManifestBytes)
                    return new Summary { error = "its file is too large" };
                return Summarise(JsonUtility.FromJson<TransferCaseCapture.Manifest>(File.ReadAllText(manifest)));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                return new Summary { error = DiagnosticResults.FirstLine(ex.Message) };
            }
        }

        internal static Summary Summarise(TransferCaseCapture.Manifest data)
        {
            if (data?.pairs == null) return new Summary { error = "its file is not a capture" };
            DateTime.TryParse(data.createdUtc, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var made);
            return new Summary
            {
                run = data.run, made = made, pairs = data.pairs.Count(p => p.status != "superseded"), finished = data.pairs.Count(IsFinished),
            };
        }

        /// <summary>A transfer onto one mesh that ended with a UV2: what a replay runs again.</summary>
        internal static bool IsFinished(TransferCaseCapture.Pair pair) => pair.status == "complete";

        /// <summary>The capture in a line under the buttons; null when there is none.</summary>
        internal string Words
        {
            get
            {
                if (reading) return "Reading the last capture…";
                if (Current == null) return null;
                if (Current.error != null) return "The last capture cannot be read: " + Current.error + ".";
                string made = Current.made.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
                if (Current.run == TransferCaseCapture.ModelOnly) return $"Last capture: {made}, the model as it was, no run in it.";
                return Current.pairs == 0
                    ? $"Last capture: {made}, a run on a model with no other LODs."
                    : $"Last capture: {made}, a run with {Current.finished} of {Current.pairs} transfers finished.";
            }
        }

        /// <summary>Why the last capture cannot be replayed or compared on; null when it can.</summary>
        internal string BlockedBy
        {
            get
            {
                if (reading) return "Wait until the last capture is read.";
                if (Current == null) return NoCapture;
                if (Current.error != null) return "The last capture cannot be read: " + Current.error + ".";
                if (Current.pairs == 0 && Current.run != TransferCaseCapture.ModelOnly) return NoOtherLods;
                return Current.finished == 0 ? NoFinishedRun : null;
            }
        }
    }
}
