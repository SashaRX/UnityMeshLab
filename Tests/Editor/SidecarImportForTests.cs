// SidecarImportForTests.cs — Mesh Lab's step of the models' import, for the tests of what sidecars put on a model. The
// package compiles its own only with MESHLAB_SIDECAR_IMPORT, and Unity cannot compile between two tests: this one stands in
// for it, calls the same code, and does nothing where a project would not have the step.
#if !MESHLAB_SIDECAR_IMPORT
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    internal sealed class SidecarImportForTests : AssetPostprocessor
    {
        public override int GetPostprocessOrder() => 10000;

        static bool Stands(string path) =>
            PostprocessorDefineManager.IsEnabled() || SidecarStore.Load(path)?.collisionAtRoot?.Count > 0;

        void OnPostprocessAnimation(GameObject root, AnimationClip clip)
        {
            if (Stands(assetPath)) Uv2AssetPostprocessor.AnimationImported(assetPath, clip);
        }

        void OnPostprocessModel(GameObject root)
        {
            if (Stands(assetPath)) Uv2AssetPostprocessor.ModelImported(assetPath, root);
        }
    }
}
#endif
