// SavedUv2Removal.cs — Remove Saved UV2: the one question and the one job behind the button of that name in UV2 Transfer
// and over the canvas. The UV2 made here leaves the sidecar beside the FBX and the model, and the import settings turned
// off for it go back to what they were. The FBX is not written: a UV2 written into it is part of that file.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal static class SavedUv2Removal
    {
        internal const string Title = "Remove Saved UV2";

        internal const string Tooltip = "Take the lightmap UVs made here off the model and out of the file beside its FBX, and import the FBX again "
            + "without them. Asks first and says what goes. Saved collision and settings stay.";

        /// <summary>The files of <paramref name="fbxPaths"/> with a UV2 made here to remove: kept in the sidecar, or tried on the model.</summary>
        internal static List<string> Files(IEnumerable<string> fbxPaths) =>
            fbxPaths.Where(path => SidecarStore.Load(path)?.entries?.Count > 0 || UvTransferTriedImports.Holds(path)).ToList();

        /// <summary>
        /// What the removal does, asked before it. <paramref name="unsaved"/>: the work of the model no file has yet, which
        /// goes with its meshes. <paramref name="putBack"/>: the import settings that go back to what they were;
        /// <paramref name="off"/>: the ones that stay off, nothing being known of what they were before.
        /// </summary>
        internal static string Question(string model, int files, string unsaved, string putBack, string off)
        {
            string words = "Remove the lightmap UVs made here for '" + model + "'"
                + (files > 1 ? " and " + (files - 1) + " more FBX file" + (files > 2 ? "s" : "") + " of the model" : "")
                + "? The model goes back to the UV2 in its FBX, or to none where the FBX has none.";
            if (!string.IsNullOrEmpty(unsaved)) words += "\n\nNot saved yet, and lost with them: " + unsaved + ".";
            if (!string.IsNullOrEmpty(putBack)) words += "\n\nImport settings turned off for them are turned on again: " + putBack + ".";
            if (!string.IsNullOrEmpty(off)) words += "\n\nThese import settings stay off: " + off + ". Turn on the ones you want in the model's Inspector.";
            return words + "\n\nSaved collision and settings stay. Undo does not bring the UVs back.";
        }

        // Off in every import a UV2 is made for; off in a model nothing is noted of, they may have been off before.
        static string Off(string path)
        {
            if (!(AssetImporter.GetAtPath(path) is ModelImporter importer)) return null;
            var words = new List<string>();
            if (importer.meshCompression == ModelImporterMeshCompression.Off) words.Add("Mesh Compression");
            if (importer.meshOptimizationFlags == 0) words.Add("Optimize Mesh");
            if (!importer.weldVertices) words.Add("Weld Vertices");
            if (!importer.generateSecondaryUV) words.Add("Generate Lightmap UVs");
            return string.Join(", ", words);
        }

        /// <summary>Asks, naming what goes with the UV2 of <paramref name="files"/>. True when the user lets it go.</summary>
        internal static bool Ask(UvToolContext ctx, IReadOnlyList<string> files, string unsaved)
        {
            string putBack = files.Select(UvTransferInputPreparation.TurnedOffWords).FirstOrDefault(words => words.Length > 0);
            return UiDialogs.Ask(Title, Question(Path.GetFileNameWithoutExtension(files[0]), files.Count, Shows(ctx, files) ? unsaved : null,
                putBack, putBack == null ? Off(files[0]) : null), "Remove", "Cancel");
        }

        // The model of ctx is made of one of the files: its import is read again, and what is not saved of it goes.
        static bool Shows(UvToolContext ctx, IReadOnlyList<string> files) =>
            SidecarStore.FbxPaths(ctx?.MeshEntries).Any(path => files.Contains(path, StringComparer.OrdinalIgnoreCase));

        /// <summary>
        /// Takes the UV2 made here out of the sidecars of <paramref name="files"/> and imports them again together, as a job.
        /// Once they are gone the model of <paramref name="ctx"/>, when it is made of them, is read again and the window told
        /// (<see cref="UvToolContext.SavedUv2Removed"/>); a Cancel before the import leaves everything as it was. False when
        /// another job holds the editor.
        /// </summary>
        internal static bool Start(UvToolContext ctx, IReadOnlyList<string> files)
        {
            bool shown = Shows(ctx, files), removed = false;
            return ReimportShown(ctx, Title, files,
                fbx =>
                {
                    // Taken out in the import's own step: a Cancel before it leaves every file whole.
                    removed = true;
                    SidecarStore.ClearUv2Entries(new[] { fbx });
                    UvTransferInputPreparation.PutBack(fbx);
                },
                () =>
                {
                    if (!removed) return;
                    UvtLog.Info($"[{Title}] The UV2 made here is off {Names(files)}: out of the sidecar, the FBX imported without it.");
                    if (shown) ctx.RefreshShown();
                    ctx.SavedUv2Removed?.Invoke(shown);
                });
        }

        /// <summary>What to say when <see cref="Start"/> could not start.</summary>
        internal static string NotStarted => "Nothing was removed. " + (UiJob.BusyReason ?? "Other work holds the editor: try again when it is over.");

        /// <summary>
        /// The FBX files <paramref name="paths"/> imported together (<see cref="ModelReimport"/>), each after its own step
        /// <paramref name="each"/>, the previews of <paramref name="ctx"/> put aside meanwhile. False when it could not start:
        /// nothing has run then.
        /// </summary>
        internal static bool ReimportShown(UvToolContext ctx, string title, IReadOnlyList<string> paths, Action<string> each, Action after)
        {
            var previewWrite = ctx.Assets.PreservePreviewDuringWrite();
            bool started = ModelReimport.Start(title, paths, () => ctx.Assets.BeforeWrite?.Invoke(),
                _ =>
                {
                    try { after(); }
                    finally { previewWrite.Dispose(); }
                }, each);
            if (!started) previewWrite.Dispose();
            return started;
        }

        static string Names(IReadOnlyList<string> files) =>
            files.Count == 1 ? "'" + Path.GetFileName(files[0]) + "'" : files.Count + " FBX files";
    }
}
