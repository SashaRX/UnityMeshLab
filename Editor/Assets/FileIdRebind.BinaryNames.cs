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
        /// What the binary files depend on read for <paramref name="files"/> (<see cref="ReadBinaryNames(double, Action)"/>),
        /// then kept in Library/ with the model's users taken again: file work, on a worker when <paramref name="sliced"/>.
        /// </summary>
        internal static IEnumerator<float> ReadBinaryNames(ProjectFiles files, double stepSeconds, bool sliced)
        {
            bool added = false;
            using (var names = ReadBinaryNames(stepSeconds, () => added = true))
                while (names.MoveNext()) yield return .9f * names.Current;
            if (!added) yield break;
            using var kept = UiJob.WaitIf(sliced, "keeping what the binary files depend on", _ => files.KeepNames(), .95f);
            while (kept.MoveNext()) yield return kept.Current;
        }

        /// <summary>
        /// Reads into the reference index what each binary file it has not read yet depends on directly, as the asset
        /// database says, a file per call and <paramref name="stepSeconds"/> per step. Main thread. When anything was read,
        /// <paramref name="added"/> is called at the end: the caller then keeps it (<see cref="ProjectFiles.KeepNames"/>). A
        /// file read once stays read in Library/ until it changes, so a project pays this once.
        /// </summary>
        internal static IEnumerator<float> ReadBinaryNames(double stepSeconds, Action added)
        {
            var unread = ReferenceIndex.With(index => index.BinaryUnread());
            if (unread.Count == 0)
            {
                yield return 1f;
                yield break;
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool any = false;
            for (int i = 0; i < unread.Count; i++)
            {
                var (file, stamp) = unread[i];
                // One asset's direct dependencies, from the asset database (nothing loaded): a step per few files. A
                // chain through indexed files follows their names as they stand at each check; one through a scene,
                // prefab or asset the index does not list (in a package) is marked, and the file asked about each time.
                UiJob.UnityCall("AssetDatabase.GetDependencies");
                string[] named = AssetDatabase.GetDependencies(file, false);
                UiJob.Doing("the binary files' dependencies noted");
                var direct = named
                    .Where(d => !string.Equals(d, file, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                bool outside = direct.Any(d => !d.StartsWith("Assets/", StringComparison.Ordinal) && IsTextAssetPath(d));
                string[] guids = direct
                    .Select(AssetDatabase.AssetPathToGUID)
                    .Where(g => !string.IsNullOrEmpty(g))
                    .Distinct(StringComparer.Ordinal)
                    .Select(string.Intern)
                    .ToArray();
                if (ReferenceIndex.With(index => index.SetBinaryNames(file, stamp, guids, outside))) any = true;
                if (clock.Elapsed.TotalSeconds > stepSeconds)
                {
                    yield return (i + 1f) / unread.Count;
                    clock.Restart();
                }
            }
            if (any) added();
            yield return 1f;
        }

        static bool IsTextAssetPath(string path) => TextExtensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));

        // Whether the reference index lists this asset: a file of a listed kind under Assets/ (a package's are not read).
        internal static bool Indexed(string path)
            => !string.IsNullOrEmpty(path) && path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) && IsTextAssetPath(path);

        // Whether the index alone answers which assets path reaches: it is listed, and no chain from it passes through a
        // scene, prefab or asset the index does not list (one in a package). Main thread (asks the asset database for the
        // paths of the GUIDs the chain names outside the index: a few for one prefab).
        internal static bool IndexAnswers(string path)
        {
            if (!Indexed(path)) return false;
            var outside = ReferenceIndex.With(index => index.TryGet(path, out _) ? index.NamesOutside(path) : null);
            if (outside == null) return false;
            foreach (string g in outside)
            {
                string other = UnityEditor.AssetDatabase.GUIDToAssetPath(g);
                if (!string.IsNullOrEmpty(other) && !other.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) && IsTextAssetPath(other))
                    return false;
            }
            return true;
        }
    }
}
