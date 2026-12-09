// FileIdRebind.BinaryNames.cs — what each binary asset under Assets/ depends on, read into the reference index a few
// files a step: a binary file's GUIDs are not in its text, so the checks of a model's change asked the asset database
// about every binary file of the project in one main-thread step (Bake Scale held the editor seconds on "reading the model").

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal static partial class FileIdRebind
    {
        /// <summary>
        /// Reads into the reference index what each binary file it has not read yet depends on, directly or not, as the asset
        /// database says, a file per call and <paramref name="stepSeconds"/> per step, then takes <paramref name="files"/>'
        /// users again. Main thread. A file read once stays read in Library/ until it changes, so a project pays this once.
        /// </summary>
        internal static IEnumerator<float> ReadBinaryNames(ProjectFiles files, double stepSeconds)
        {
            var unread = ReferenceIndex.With(index => index.BinaryUnread());
            if (unread.Count == 0)
            {
                yield return 1f;
                yield break;
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool added = false;
            for (int i = 0; i < unread.Count; i++)
            {
                var (file, stamp) = unread[i];
                // One asset's dependencies, from the asset database (nothing loaded): a step per few files. Every
                // asset it reaches, not only those it names: a chain through an asset the index does not list (a prefab
                // in a package) still leads to the model. A chain through indexed files follows their own names as well.
                string[] guids = AssetDatabase.GetDependencies(file, true)
                    .Where(d => !string.Equals(d, file, StringComparison.OrdinalIgnoreCase))
                    .Select(AssetDatabase.AssetPathToGUID)
                    .Where(g => !string.IsNullOrEmpty(g))
                    .Distinct(StringComparer.Ordinal)
                    .Select(string.Intern)
                    .ToArray();
                if (ReferenceIndex.With(index => index.SetBinaryNames(file, stamp, guids))) added = true;
                if (clock.Elapsed.TotalSeconds > stepSeconds)
                {
                    yield return (i + 1f) / unread.Count;
                    clock.Restart();
                }
            }
            if (added)
            {
                ReferenceIndex.SaveIfChanged();
                files?.Retake();
            }
            yield return 1f;
        }
    }
}
