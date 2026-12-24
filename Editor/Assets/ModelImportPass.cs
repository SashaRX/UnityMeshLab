// ModelImportPass.cs — models imported in one pass of the asset database, and a lone one in the editor itself.
//
// Every AssetDatabase call that changes a file (ImportAsset, DeleteAsset, CreateFolder) ends in a refresh of its own,
// and in a large project a refresh costs over half a second with nothing to import: the project's postprocessors
// hear of it and the loaded assets are looked through. What one step needs changed goes into one pass.
//
// With Parallel Import on (Project Settings ▸ Editor ▸ Asset Pipeline) Unity hands every model to an import worker
// and waits for it, a lone one too. That pays for models side by side. For one it only adds the hand-over: the
// editor waits either way (a car body in fps-project: of the 1.3 s its import took, 0.09 s were the worker's).
using System;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal static class ModelImportPass
    {
        /// <summary>
        /// Runs <paramref name="queue"/> (imports, deletions) as one pass of the asset database: what it asked for is done when
        /// this returns. <paramref name="models"/>: how many models it imports; one is imported in the editor's own process.
        /// Unity's refresh can be neither split nor moved: <paramref name="what"/> names it as such in the log of a job's step.
        /// </summary>
        internal static void Run(string what, int models, Action queue)
        {
            UiJob.UnityCall(what);
            using (InEditor(models))
            using (new AssetDatabase.AssetEditingScope())
                queue();
            UiJob.Doing("after " + what);
        }

        /// <summary>
        /// While held, one model is imported in the editor's own process, whatever Parallel Import says; several go to the
        /// import workers as the project has it (null). The session's mode is put back, the project's setting never touched.
        /// </summary>
        internal static IDisposable InEditor(int models = 1)
            => models == 1 && AssetDatabase.ActiveRefreshImportMode != AssetDatabase.RefreshImportMode.InProcess ? new Held() : null;

        sealed class Held : IDisposable
        {
            readonly AssetDatabase.RefreshImportMode before = AssetDatabase.ActiveRefreshImportMode;
            bool released;

            internal Held() => AssetDatabase.ActiveRefreshImportMode = AssetDatabase.RefreshImportMode.InProcess;

            public void Dispose()
            {
                if (released) return;
                released = true;
                AssetDatabase.ActiveRefreshImportMode = before;
            }
        }
    }
}
