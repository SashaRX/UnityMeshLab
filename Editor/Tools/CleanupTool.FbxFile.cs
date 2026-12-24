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

        // The FBX row's notes: what could not be read, and what its last Fix refused.
        void DrawFbxFileNotes()
        {
            if (StateOf(MeshCheck.FbxFile) == CheckState.NotChecked) return;
            foreach (string line in meshReport.fbxUnread) UiStatus.Message(UiState.Warning, "FBX geometry: " + line + ".");
            foreach (string line in meshReport.fbxKept) UiStatus.Message(UiState.Warning, "FBX geometry: " + line + ".");
            foreach (string line in meshReport.fbxFixRefusals) UiStatus.Message(UiState.Error, "FBX geometry: " + line);
        }

        // The FBX files the checked meshes are imported from, each once, with the names of those meshes: the path of a mesh
        // is asked for once, however many files the model has.
        static List<IGrouping<string, string>> ModelFiles(IEnumerable<MeshEntry> entries)
            => entries.Where(e => e.fbxMesh != null)
                .Select(e => (path: AssetDatabase.GetAssetPath(e.fbxMesh), e.fbxMesh.name))
                .Where(mesh => SidecarStore.IsFbxPath(mesh.path))
                .GroupBy(mesh => mesh.path, mesh => mesh.name, StringComparer.OrdinalIgnoreCase).ToList();

        // A file's meshes with faults, of those the checked meshes show (a file's other meshes are
        // not this model's), matched by the node Unity names each mesh after. What could not be
        // read is kept apart: such a file is not reported clean.
        // The file is read through the FBX SDK on a worker; the frame is the editor's meanwhile.
        IEnumerator<float> ReadFbxFile(string path, IEnumerable<string> names, float progress)
        {
            var input = FbxGeometryCleanup.ReadScan(path, names);
            FbxCleanupScan scan = null;
            using (var wait = UiJob.Wait("Reading " + path, _ => FbxGeometryCleanup.ScanFile(input), read => scan = read, progress))
                while (wait.MoveNext()) yield return wait.Current;
            foreach (var pair in scan.found)
                meshReport.fbxFindings.Add(new FbxFileFinding { path = path, mesh = pair.Key, plan = pair.Value });
            if (scan.Incomplete) meshReport.fbxUnread.Add(scan.Unread());
            meshReport.fbxKept.AddRange(scan.Kept());
        }

        string FbxFileStatus()
        {
            string found = meshReport.fbxFindings.Count > 0 ? $"{PlanWords(meshReport.fbxFindings)} in {Meshes(meshReport.fbxFindings.Count)}" : null;
            string kept = meshReport.fbxKept.Count > 0 ? Meshes(meshReport.fbxKept.Count) + " left as they are" : null;
            string unread = meshReport.fbxUnread.Count > 0
                ? (meshReport.fbxUnread.Count == 1 ? "1 file" : $"{meshReport.fbxUnread.Count} files") + " not read in full"
                : null;
            return string.Join("; ", new[] { found, kept, unread }.Where(s => s != null));
        }

        // Without the FBX Exporter package nothing can be written: the row only shows what it found.
        static bool WritesFbx =>
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            true;
#else
            false;
#endif

        // The files the user agreed to in the question before the fix; null: every file with faults.
        HashSet<string> filesToFix;

        // The one fix of the table that writes a file at once asks as every save does: which files, and what changes in them.
        void AskThenFixFbxFiles()
        {
            var files = meshReport.fbxFindings.GroupBy(f => f.path).Select(file => (file.Key, file.Count(), PlanWords(file)));
            var picked = FbxOverwritePrompt.Ask(FbxOverwritePrompt.Title,
                "the geometry without the faults found: polygons without area, repeated polygons, doubled corners, unused points", files);
            if (picked.Count == 0) return;
            filesToFix = picked;
            StartMeshRow(MeshCheck.FbxFile, true);
        }

        static string PlanWords(IEnumerable<FbxFileFinding> findings)
        {
            var total = new FbxCleanupPlan();
            foreach (var f in findings)
            {
                total.doubledCorners += f.plan.doubledCorners;
                total.flatPolygons += f.plan.flatPolygons;
                total.repeatedPolygons += f.plan.repeatedPolygons;
                total.unusedPoints += f.plan.unusedPoints;
            }
            return total.Words();
        }

        // Each file with faults cleaned and imported again; a file that cannot be is left as it is, with the reason.
        // A file at a time: its faults removed and the file written through the FBX SDK on a worker, then swapped in and
        // imported on the main thread.
        IEnumerator<float> FixFbxFiles()
        {
            meshReport.fbxFixRefusals.Clear();
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            var agreed = filesToFix;
            filesToFix = null;
            var files = meshReport.fbxFindings.Where(f => agreed == null || agreed.Contains(f.path)).GroupBy(f => f.path).ToList();
            for (int i = 0; i < files.Count; i++)
            {
                var file = files[i];
                var log = new List<string>();
                FbxGeometryCleanup.Edited edited = null;
                Exception failed = null;
                FbxGeometryCleanup.WriteInput input = null;
                try { input = FbxGeometryCleanup.ReadWrite(file.Key, file.Select(f => f.mesh).ToList(), FbxCleanupFaults.All); }
                catch (Exception ex) { failed = ex; }
                if (input != null && failed == null)
                {
                    // Disposed when the job stops meanwhile: the worker's token is cancelled then.
                    using (var wait = UiJob.Wait<(FbxGeometryCleanup.Edited, Exception)>("Cleaning " + file.Key, token =>
                    {
                        try { return (FbxGeometryCleanup.EditFile(input, token), (Exception)null); }
                        catch (Exception ex) when (!(ex is OperationCanceledException)) { return (null, ex); }
                    }, done => (edited, failed) = done, (float)i / files.Count,
                        // The job stopped after the edit ended: the loaded document and its scratch copy are let go.
                        abandon: done => done.Item1?.Dispose()))
                        while (wait.MoveNext()) yield return wait.Current;
                }
                if (input == null && failed == null) continue;
                var outcome = FbxWriteOutcome.NotWritten;
                if (failed == null)
                    using (var save = FbxGeometryCleanup.CommitSteps(edited, log, true, made => outcome = made))
                        while (true)
                        {
                            try { if (!save.MoveNext()) break; }
                            catch (Exception ex) { failed = ex; break; }
                            yield return (i + save.Current) / files.Count;
                        }
                try
                {
                    if (failed != null) throw failed;
                    if (outcome == FbxWriteOutcome.Unchanged) UvtLog.Info($"[Cleanup] '{file.Key}': nothing left to clean.");
                }
                catch (FbxExport.PostCommitException ex)
                {
                    // The cleaned file is on disk; what failed came after it, and its import did not run.
                    UvtLog.Error($"[Cleanup] '{file.Key}' was cleaned, but what follows the write failed: {ex.Message} Fix the cause and reimport it.");
                    meshReport.fbxFixRefusals.Add($"'{file.Key}' was cleaned, but what follows the write failed: {ex.Message} Fix the cause and reimport it.");
                }
                catch (Exception ex) when (ex is System.IO.IOException || ex is InvalidOperationException || ex is ArgumentException)
                {
                    UvtLog.Error($"[Cleanup] '{file.Key}' was left as it is: {ex.Message}");
                    meshReport.fbxFixRefusals.Add($"'{file.Key}' was left as it is: {ex.Message}");
                }
            }
#endif
            yield break;
        }
    }
}
