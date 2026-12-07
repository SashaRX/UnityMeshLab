// CleanupTool.FbxFile.cs — the FBX geometry row of the Mesh check table: the faults of the
// model's FBX file itself that Unity's import hides (a doubled corner, a polygon without area, a
// repeated polygon, an unused control point), read from each file the checked meshes come from
// and removed in the file by FbxGeometryCleanup, which keeps what stays as the file has it.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    public partial class CleanupTool
    {
        // One mesh of a model file with faults: the file, the mesh's name in it, and what a cleanup removes.
        struct FbxFileFinding
        {
            public string path;
            public string mesh;
            public FbxCleanupPlan plan;
        }

        // The FBX files the checked meshes are imported from, each once.
        static List<string> ModelFiles(IEnumerable<MeshEntry> entries)
            => entries.Select(e => e.fbxMesh != null ? AssetDatabase.GetAssetPath(e.fbxMesh) : null)
                .Where(path => !string.IsNullOrEmpty(path) && path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        // A file's meshes with faults, of those the checked meshes show (a file's other meshes are not this model's).
        void ReadFbxFile(string path, List<MeshEntry> entries)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            var shown = new HashSet<string>(entries.Where(e => e.fbxMesh != null && AssetDatabase.GetAssetPath(e.fbxMesh) == path)
                .Select(e => e.fbxMesh.name), StringComparer.Ordinal);
            foreach (var pair in FbxGeometryCleanup.Scan(path))
                if (shown.Contains(pair.Key))
                    meshReport.fbxFindings.Add(new FbxFileFinding { path = path, mesh = pair.Key, plan = pair.Value });
#endif
        }

        string FbxFileStatus()
        {
            var total = new FbxCleanupPlan();
            foreach (var f in meshReport.fbxFindings)
            {
                total.doubledCorners += f.plan.doubledCorners;
                total.flatPolygons += f.plan.flatPolygons;
                total.repeatedPolygons += f.plan.repeatedPolygons;
                total.unusedPoints += f.plan.unusedPoints;
            }
            return $"{total.Words()} in {Meshes(meshReport.fbxFindings.Count)}";
        }

        // Each file with faults cleaned and imported again; a file that cannot be is left as it is, with the reason.
        void FixFbxFiles()
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            foreach (var file in meshReport.fbxFindings.GroupBy(f => f.path).ToList())
            {
                var log = new List<string>();
                try
                {
                    var outcome = FbxGeometryCleanup.Write(file.Key, file.Select(f => f.mesh).ToList(), FbxCleanupFaults.All, log);
                    if (outcome == FbxWriteOutcome.Unchanged) UvtLog.Info($"[Cleanup] '{file.Key}': nothing left to clean.");
                }
                catch (Exception ex) when (ex is System.IO.IOException || ex is InvalidOperationException || ex is ArgumentException)
                {
                    UvtLog.Error($"[Cleanup] '{file.Key}' was left as it is: {ex.Message}");
                }
            }
#endif
        }
    }
}
