// CleanupTool.Levels.cs — every Cleanup finding at one of two levels. An error breaks the model
// in the game, the bake or the import (a red ✗): a collision mesh drawn, an empty material slot,
// faces without area in the lightmap UV. An observation is worth a look and is no defect (a
// yellow !): open edges on an open surface, faces a palette texture maps to one texel, vertices
// left to weld. The group headers count the two apart.

using System.Linq;

using MaterialIssue = SashaRX.UnityMeshLab.CleanupMaterials.Issue;
using ColliderIssue = SashaRX.UnityMeshLab.CleanupColliders.Issue;
using SceneIssue = SashaRX.UnityMeshLab.CleanupScene.Issue;

namespace SashaRX.UnityMeshLab
{
    public partial class CleanupTool
    {
        const string ErrorTip = "Error: breaks the model in the game, the bake or the import. ";
        const string ObservationTip = "Observation: worth a look, no defect. ";

        static UiState Level(bool error) => error ? UiState.Error : UiState.Warning;

        static string LevelTip(UiState level) => level == UiState.Error ? ErrorTip : ObservationTip;

        static UiState LevelOf(SceneIssue.Kind kind) => Level(kind == SceneIssue.Kind.OrphanedLod
            || kind == SceneIssue.Kind.LodGroupMismatch || kind == SceneIssue.Kind.MissingCollider);

        // A collision object drawn in the game, or one no collider uses, is an error; a copy or
        // channels it does not need are observations.
        static UiState LevelOf(ColliderIssue.Kind kind) => Level(kind == ColliderIssue.Kind.RendererActive);

        // An empty slot or a tool's preview material left on the model shows wrong in the game; a
        // LOD with its own material, a spare slot or a material in two slots may be meant. A default
        // name in the file is an error while the import has no other material for it (current: the
        // one it shows, remapSourceName: the name in the file).
        internal static UiState LevelOf(MaterialIssue issue) => Level(issue.kind == MaterialIssue.Kind.NullSlot
            || issue.kind == MaterialIssue.Kind.HiddenShader
            || issue.kind == MaterialIssue.Kind.ImporterRemap && (issue.current == null || issue.current.name == issue.remapSourceName));

        static UiState LevelOf(MeshHygieneUtility.ImportSettingsIssue issue) => Level(issue.isHardIssue);

        // A row of the Mesh check table with findings: an error where it breaks shading, the bake
        // or skinning; open edges, faces collapsed in UV0 alone and weights over four influences
        // are the observations of their rows (DefectEntry.extra).
        UiState RowLevel(MeshCheck check) => check switch
        {
            MeshCheck.Degenerate or MeshCheck.Duplicates or MeshCheck.NonFinite
                or MeshCheck.Normals or MeshCheck.Winding => UiState.Error,
            MeshCheck.Edges or MeshCheck.UvArea or MeshCheck.BoneWeights => Level(Defects(check).Any(d => d.count > 0)),
            // A polygon without area or a repeated one is the Degenerate / Duplicates rows' error; a doubled corner or an unused point is untidy.
            MeshCheck.FbxFile => Level(meshReport.fbxFindings.Any(f => f.plan.flatPolygons + f.plan.repeatedPolygons > 0)),
            _ => UiState.Warning,
        };

        /// <summary>"2 errors, 1 observation", "OK" when there is neither.</summary>
        static string Counted(int errors, int observations) => UiCheckRow.Counted(errors, observations);

        (int errors, int observations) HierarchyCounts()
        {
            int errors = 0, observations = 0;
            foreach (var issue in sceneIssues ?? Enumerable.Empty<SceneIssue>())
                if (LevelOf(issue.kind) == UiState.Error) errors++; else observations++;
            foreach (var issue in colliderIssues ?? Enumerable.Empty<ColliderIssue>())
                if (LevelOf(issue.kind) == UiState.Error) errors++; else observations++;
            return (errors, observations);
        }

        (int errors, int observations) MaterialCounts()
        {
            int errors = materialIssues?.Count(i => LevelOf(i) == UiState.Error) ?? 0;
            return (errors, (materialIssues?.Count ?? 0) - errors);
        }

        // The rows of the Mesh check table with findings, by level. What Split and Merge may take is no finding: they
        // are offers, on a sound model too.
        (int errors, int observations) MeshCounts()
        {
            int errors = 0, observations = 0;
            if (meshReport != null)
                foreach (var check in AllMeshChecks)
                {
                    if (StateOf(check) == CheckState.NotChecked || !HasIssues(check)) continue;
                    if (RowLevel(check) == UiState.Error) errors++; else observations++;
                }
            return (errors, observations);
        }

        // Unity's own defaults on a model without lightmap UVs of the tool are no finding (ImportRow).
        (int errors, int observations) ImportCounts() => (importIssues?.Count(i => i.isHardIssue) ?? 0, 0);

        /// <summary>
        /// A group's closed header: what its checks found, by level, or "not checked" before any ran, or "nothing read" when
        /// the model has nothing for them (<paramref name="nothingRead"/>, <see cref="NothingRead"/>).
        /// </summary>
        static string Summary(bool scanned, (int errors, int observations) counts, string nothingRead = null)
        {
            if (!scanned) return UiCheckRow.NotCheckedWords;
            return nothingRead != null ? UiCheckRow.NothingReadWords : Counted(counts.errors, counts.observations);
        }
    }
}
