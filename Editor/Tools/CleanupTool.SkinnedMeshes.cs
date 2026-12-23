// CleanupTool.SkinnedMeshes.cs — what Cleanup says of the meshes it does not read. Its checks of the materials, the
// mesh data and the import settings take meshes without bones (UvToolContext.MeshEntries): on a character they read
// nothing, and a row that said OK would promise a check that did not take place. The checks of the hierarchy read
// every renderer.
// Drawn through the shared layer (Editor/Ui, Documentation~/Dev/UI_GUIDELINES.md).

using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public partial class CleanupTool
    {
        const string ValidateWords = "Validate Models, in the menu Tools > Mesh Lab, checks the meshes of a model or a prefab, skinned ones too.";

        // The shown model's skinned meshes, counted once each time the model is read.
        int skinnedCount, skinnedVersion = -1;

        int SkinnedMeshes()
        {
            if (skinnedVersion == ctx.PreviewCacheVersion) return skinnedCount;
            skinnedVersion = ctx.PreviewCacheVersion;
            skinnedCount = 0;
            if (ctx.LodGroup != null)
                skinnedCount = ctx.LodGroup.GetLODs().Where(lod => lod.renderers != null).SelectMany(lod => lod.renderers)
                    .OfType<SkinnedMeshRenderer>().Where(r => r != null && r.sharedMesh != null).Distinct().Count();
            else if (ctx.StandaloneRoot != null)
                skinnedCount = ctx.StandaloneRoot.GetComponentsInChildren<SkinnedMeshRenderer>().Count(StandaloneRendererCount.CountsAsSkinned);
            return skinnedCount;
        }

        // The levels have no mesh the checks of the materials, the mesh data and the import settings could read. A mesh in no
        // level may stand beside them: the words are about the levels.
        bool ReadsNoMesh => ctx != null && ctx.MeshEntries.Count == 0;

        /// <summary>What a row that reads meshes says instead of OK when the model has none it could read; null when it has some.</summary>
        internal string NothingRead
        {
            get
            {
                if (!ReadsNoMesh) return null;
                return UiCheckRow.NothingReadWords + (SkinnedMeshes() > 0 ? ": skinned meshes" : ": empty levels");
            }
        }

        // Why a button that changes meshes is off; null when there are some to change.
        string NothingToChange
        {
            get
            {
                if (!ReadsNoMesh) return null;
                return SkinnedMeshes() > 0 ? "The levels have only skinned meshes: this tab changes meshes without bones." : "The LODGroup's levels have no meshes.";
            }
        }

        // Said over the checks, before one is run.
        void DrawSkinnedNote()
        {
            int skinned = SkinnedMeshes();
            if (skinned == 0) return;
            if (ReadsNoMesh)
                UiStatus.Message(UiState.Skipped, "The levels of this model have only skinned meshes, which move with bones. The checks of the hierarchy work on it. " +
                    "The checks of the materials, the mesh data and the import settings take meshes without bones and read nothing here. " + ValidateWords);
            else
                UiStatus.Line(UiState.Skipped, skinned == 1 ? "1 skinned mesh is not read" : $"{UiNumber.Count(skinned)} skinned meshes are not read",
                    "They move with bones. The checks of the materials, the mesh data and the import settings take meshes without bones. " + ValidateWords);
        }
    }
}
