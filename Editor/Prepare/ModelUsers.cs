// ModelUsers.cs — the project's files that use a model, read before Fix's plan asks for them. Its Scene Cleanup leaves
// an object, a take or an image in the model's file while a scene or a prefab uses it, and to know that every scene,
// prefab and asset of the project is read. In a job's run they are read on a worker first (FileIdRebind.ProjectFiles)
// and kept until the target's turn is over (PrepareJob); in batch mode the plan reads them itself.

using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;

namespace SashaRX.MeshLab
{
    internal static class ModelUsers
    {
        static FileIdRebind.ProjectFiles kept;

        /// <summary>
        /// Inside a job's sliced step: the files that use the model at <paramref name="modelPath"/>, for the plan of its Scene
        /// Cleanup (<see cref="Of"/>). Nothing is read when its scene (<paramref name="graph"/>; null for an ASCII file) holds
        /// nothing that <paramref name="faults"/> would take out: the plan asks nothing then.
        /// </summary>
        internal static IEnumerator<float> ReadAhead(string modelPath, FbxSceneGraph graph, FbxSceneFaults faults, float progress)
        {
            Forget();
            using var read = FbxSceneCleanup.ReadProject(modelPath, graph, faults, files => kept = files);
            while (true)
            {
                try { if (!read.MoveNext()) yield break; }
                // Left to the plan, which reads the project itself and reports what cannot be read (several files at once: an AggregateException).
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is AggregateException) { yield break; }
                yield return progress;
            }
        }

        /// <summary>The files that use the model at <paramref name="modelPath"/> as they were read ahead; null when they were not.</summary>
        internal static FileIdRebind.ProjectFiles Of(string modelPath)
            => kept != null && kept.guid == AssetDatabase.AssetPathToGUID(modelPath) ? kept : null;

        /// <summary>Drops what was read: the target's turn is over, and the project's files may change from here on.</summary>
        internal static void Forget() => kept = null;
    }
}
