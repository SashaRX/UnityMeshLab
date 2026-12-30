// MeshAssetOperations.cs — context-owned saving/export workflows shared by all tools.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;

namespace SashaRX.MeshLab
{
    public sealed class MeshAssetOperations
    {
        const string CancelButton = "Cancel";
        const string AssetPathPrefix = "Assets/";
        readonly UvToolContext ctx;
        internal Action BeforeWrite, AfterWrite, WriteFinished;
        int previewWriteDepth;
        internal Func<string, FbxExportIntent, bool, string> ToolExportPathChooser;
        public MeshAssetOperations(UvToolContext context) => ctx = context ?? throw new ArgumentNullException(nameof(context));

        internal IDisposable PreservePreviewDuringWrite() => new PreviewWriteScope(this);

        sealed class PreviewWriteScope : IDisposable
        {
            MeshAssetOperations operations;
            public PreviewWriteScope(MeshAssetOperations operations) { this.operations = operations; ++operations.previewWriteDepth; }
            public void Dispose()
            {
                var owner = operations; operations = null;
                if (owner != null && --owner.previewWriteDepth == 0) owner.WriteFinished?.Invoke();
            }
        }

        void RestoreAllPreviews() => BeforeWrite?.Invoke();
        void SwitchToPostApplyView(Dictionary<string, List<MeshUv2Entry>> applied = null)
        {
            if (applied != null)
                foreach (var entry in ctx.MeshEntries)
                {
                    if (entry?.sceneEditMesh == null) continue;
                    // The import that applied the channels may have recreated the imported mesh.
                    var imported = ImportOf(entry);
                    if (imported == null) continue;
                    string path = AssetDatabase.GetAssetPath(imported);
                    if (string.IsNullOrEmpty(path) || !applied.TryGetValue(path, out var saved)) continue;
                    var payload = saved.FirstOrDefault(item => item != null && item.meshName == imported.name);
                    if (payload == null) continue;
                    var intent = UvIntent(payload.targetUvChannel)
                        | (payload.auxiliaryUv != null ? UvIntent(payload.auxiliaryTargetUvChannel) : FbxExportIntent.None)
                        | (payload.optimizedColors != null ? FbxExportIntent.VertexColors : FbxExportIntent.None);
                    SyncSceneEditChannels(entry, GetResultMesh(entry), intent, "Apply UV2");
                }
            if (ctx.LodGroup != null) ctx.Refresh(ctx.LodGroup);
            else if (ctx.StandaloneMesh) ctx.RefreshStandalone();
            foreach (var entry in ctx.MeshEntries)
            {
                if (entry == null) continue;
                string path = entry.fbxMesh ? AssetDatabase.GetAssetPath(entry.fbxMesh) : null;
                if (applied == null || string.IsNullOrEmpty(path) || !applied.TryGetValue(path, out var saved)) continue;
                var payload = saved.FirstOrDefault(item => item != null && item.meshName == entry.fbxMesh.name);
                if (payload == null) continue;
                // Sidecar-off imports use a one-shot payload. Restore this result's
                // history after refresh, rather than loading an older disk sidecar.
                entry.reverseTransferJson = null;
                entry.repackedAtlasWidth = entry.repackedAtlasHeight = 0;
                SidecarStore.RestoreReverseProvenance(entry, payload);
            }
            AfterWrite?.Invoke();
        }

        /// <summary>
        /// Puts the new UV2 of the meshes on the model, in the steps of a job: its files imported as they are, for the raw
        /// vertex order, the UV2 of each mesh stored (in the sidecar, or with the sidecars off for the one import that
        /// follows), and the files imported again with it. All files go in one pass of each import. A Cancel before the
        /// first import changes nothing; after it a Cancel waits for the end, since the model shows none of its UV2 in
        /// between, and an error puts back what the model showed. <paramref name="importing"/> takes the files and opens a
        /// scope held from the first import to the end.
        /// </summary>
        internal IEnumerator<float> ApplyUv2Steps(Func<IReadOnlyCollection<string>, IDisposable> importing = null,
            Action<string> previewApplied = null)
        {
            if (!MayApply()) yield break;
            var paths = ApplySourceFbxPaths();
            BeforeImport($"Importing {Files(paths.Count)} without the UV2", 0f);
            yield return 0f;

            using var cancel = UiJob.HoldCancel();
            using var scope = importing?.Invoke(paths);
            RestoreAllPreviews();
            UvtLog.Info("[Apply] Applying UV2 to FBX...");
            bool persistent = PostprocessorDefineManager.IsEnabled();
            var noted = paths.SelectMany(path => ImportsOf(path)).ToList();
            var fbxGroups = new Dictionary<string, List<MeshUv2Entry>>();
            bool shown = false, previewStarted = false;
            try
            {
                ImportRaw(paths, noted);
                yield return .4f;

                // With the sidecars off, the UV2 tried on the files before: the raw import took it off them.
                var tried = persistent ? null : paths.ToDictionary(path => path, UvTransferTriedImports.Entries);
                using (var build = ApplyGroupsSteps(paths, tried, fbxGroups))
                    while (build.MoveNext()) yield return .4f + .1f * build.Current;

                BeforeImport($"Importing {Files(paths.Count)} with the new UV2", .5f);
                yield return .5f;
                // A file read raw that nothing is stored for shows nothing of its sidecar until it is imported once more:
                // the saved UV2, and with the sidecars off too the collision placed at the root.
                var restore = paths.Where(path => !fbxGroups.ContainsKey(path) && SidecarStore.Exists(path));
                if (persistent)
                {
                    foreach (var kv in fbxGroups)
                    {
                        SidecarStore.StoreForImport(kv.Key, kv.Value, true);
                        yield return .5f;
                    }
                    ImportWithUv2(fbxGroups.Keys.Concat(restore));
                }
                else
                {
                    previewStarted = true;
                    ImportPreviews(fbxGroups, restore);
                }
                FindImportsAgain(noted, new ImportedMeshes());
                // Keep the previous try intact until the entire batch has actually taken the new UV2.
                if (!persistent)
                    foreach (var kv in fbxGroups)
                    {
                        UvTransferTriedImports.KeepEntries(kv.Key, kv.Value);
                        previewApplied?.Invoke(kv.Key);
                    }
                shown = true;
                yield return .9f;
            }
            finally { if (!shown) PutUv2Back(paths, persistent, noted, previewStarted ? fbxGroups : null); }

            if (fbxGroups.Count == 0) { UvtLog.Warn("[Apply] No meshes with UV2 data."); yield break; }
            UvtLog.Info($"[Apply] Done — {fbxGroups.Count} FBX(es) updated.");
            // Over for whoever asks from here on: the refresh of the model stops a save it finds in flight.
            if (UiJob.Current == saveJob) saveJob = null;
            SwitchToPostApplyView(fbxGroups);
        }

        // Whether Apply may start; what keeps it is in the log.
        bool MayApply()
        {
            if (ctx?.MeshEntries == null || ctx.MeshEntries.Count == 0)
            {
                UvtLog.Warn("[Apply] No meshes loaded.");
                return false;
            }
            // After the write the model is read again and every working mesh released: a result Apply
            // cannot store, beside one it writes, would be lost with it, so nothing is written until it is left out.
            var unstored = ResultsApplyCannotStore(out bool writesAny);
            if (!writesAny || unstored.Count == 0) return true;
            UvtLog.Warn("[Apply] Not applied: " + string.Join(", ", unstored) +
                (unstored.Count == 1 ? " is" : " are") + " not from a model file, so the new UV2 cannot be stored there " +
                "and would be lost after the write. Untick " + (unstored.Count == 1 ? "it" : "them") + ", then save again.");
            return false;
        }

        // The strip is drawn once more before the import holds the editor. The words are for a job of its own: in a caller's
        // steps (Prepare's) the strip says what the caller does.
        void BeforeImport(string words, float progress)
        {
            if (saveJob != null) UvProgress.SetPhase(words, progress);
            UiJob.RestOfFrame();
        }

        static string Files(int count) => count == 1 ? "the model" : count + " model files";

        // Imports the files without their sidecars and binds the entries to what they hold: the raw vertex order the
        // sidecars' entries are built from.
        void ImportRaw(HashSet<string> paths, List<(MeshEntry entry, string fbxPath, string meshName, long localId)> noted)
        {
            if (paths.Count == 0) return;
            var models = new List<string>();
            foreach (string p in paths)
            {
                var imp = AssetImporter.GetAtPath(p) as ModelImporter;
                if (imp == null) continue;
                // The import that follows runs with these settings off: what is on now is noted, to be put back when
                // the UV2 does not stay.
                UvTransferInputPreparation.Remember(p, imp, generateUv2: true);
                if (imp.generateSecondaryUV)
                {
                    imp.generateSecondaryUV = false;
                    UvtLog.Info($"[Apply] Generate Lightmap UVs turned off in the import settings of '{p}': it would replace the new UV2.");
                }
                AssetDatabase.WriteImportSettingsIfDirty(p);
                models.Add(p);
            }
            if (models.Count > 0) FbxExport.ReimportWithoutSidecars(models, () => ModelReimport.ImportTogether("Apply", models));
            foreach (var e in ctx.MeshEntries)
            {
                if (e.meshFilter == null || e.meshFilter.sharedMesh == null) continue;
                // A scene edit on the renderer keeps the imported mesh, found again after the reimport, as the file reference.
                var shown = e.meshFilter.sharedMesh;
                // The entry's own work, which has no file: its imported mesh stays what it was.
                if (IsWorkingCopyOf(e, shown)) continue;
                e.fbxMesh = SceneEditRegistry.TryGetImported(e.meshFilter, shown, out var imported) ? imported : shown;
            }
            FindImportsAgain(noted, new ImportedMeshes());
        }

        // The import that puts the stored UV2 on the models' meshes.
        static void ImportWithUv2(IEnumerable<string> paths)
        {
            // One whose settings would move the new UV2 is imported by itself as they are turned off. The pipeline has
            // turned them off already in the models it worked on.
            var together = paths.Where(path => !Uv2AssetPostprocessor.PrepareImportSettings(path)).ToList();
            if (together.Count > 0) ModelReimport.ImportTogether("Apply", together);
        }

        // One request per file. Even a callback that refused a mesh has consumed its request.
        internal static void ImportPreviews(Dictionary<string, List<MeshUv2Entry>> groups, IEnumerable<string> restore)
        {
            var requests = new Dictionary<string, Uv2ForOneImport.Request>();
            try
            {
                foreach (var kv in groups) requests[kv.Key] = SidecarStore.StoreForImport(kv.Key, kv.Value, false);
                ImportWithUv2(groups.Keys.Concat(restore));
                foreach (var kv in requests)
                    if (kv.Value?.applied != true)
                        throw new InvalidOperationException($"The new UV2 could not be applied to every requested mesh of '{kv.Key}'. See the Console.");
            }
            finally
            {
                foreach (string path in requests.Keys) Uv2ForOneImport.Give(path, null);
            }
        }

        // An error after the raw import: the files show again what their sidecars hold (UV2, collision placed at the root) or
        // the UV2 that was tried on them, and the new one stays in the entries. The error itself goes on to the caller.
        void PutUv2Back(HashSet<string> paths, bool persistent, List<(MeshEntry entry, string fbxPath, string meshName, long localId)> noted,
            Dictionary<string, List<MeshUv2Entry>> attempted)
        {
            try
            {
                var tried = new Dictionary<string, List<MeshUv2Entry>>();
                if (!persistent)
                    foreach (string path in paths)
                    {
                        var entries = UvTransferTriedImports.Entries(path);
                        if (entries.Count > 0) tried.Add(path, entries);
                    }
                // A partially applied first try has no earlier entries. Reload its file to undo it too.
                ImportPreviews(tried, paths.Where(path => !tried.ContainsKey(path)
                    && (attempted?.ContainsKey(path) == true || SidecarStore.Exists(path))));
            }
            catch (Exception error)
            {
                UvtLog.Error("[Apply] The UV2 the model had could not be put back on it: " + error.Message + ". Reimport the model.");
            }
            FindImportsAgain(noted, new ImportedMeshes());
            ShowBaselines();
        }

        /// <summary>
        /// <see cref="ApplyUv2Steps"/> as the job <paramref name="title"/>, or in this call where a save runs in it too
        /// (<see cref="SavesInline"/>). <paramref name="over"/> hears how it ended; its error is in the log by then.
        /// </summary>
        internal void ApplyUv2(string title, Func<IReadOnlyCollection<string>, IDisposable> importing, Action<UiJobOutcome, Exception> over)
        {
            var previewWrite = PreservePreviewDuringWrite();
            void Over(UiJobOutcome outcome, Exception error)
            {
                saveJob = null;
                try { over(outcome, error); }
                finally { previewWrite.Dispose(); }
            }
            IEnumerator<float> Steps()
            {
                using var apply = ApplyUv2Steps(importing);
                bool Next()
                {
                    // A stop asked for in here, by a callback of the import, waits for the step's end.
                    writingFile = true;
                    try { return apply.MoveNext(); }
                    finally { writingFile = false; }
                }
                while (Next()) yield return apply.Current;
            }
            if (!SavesInline)
            {
                var job = new UiJob(title).InSlices("Importing", Steps).Then(Over);
                saveJob = job;
                if (job.Start()) return;
                saveJob = null;
            }
            Exception failed = null;
            try { UiJob.RunToEnd(Steps()); }
            catch (Exception error)
            {
                failed = error;
                UvtLog.Error("[" + title + "] " + error);
            }
            Over(failed == null ? UiJobOutcome.Done : UiJobOutcome.Failed, failed);
        }

        // The included meshes with a result Apply cannot store (a mesh with no file, a .asset mesh), and
        // whether it stores any: one from a model file. UV2 Transfer says it at its button. One not ticked is let go
        // by the user's own hand: it holds nothing back here, and Apply names it in the log.
        internal List<string> ResultsApplyCannotStore(out bool writesAny)
        {
            var names = new List<string>();
            writesAny = false;
            foreach (var e in ctx.MeshEntries)
            {
                if (!e.TakenBySave || GetResultMesh(e) == null) continue;
                Mesh pathMesh = e.fbxMesh ?? e.originalMesh;
                string path = pathMesh ? AssetDatabase.GetAssetPath(pathMesh) : null;
                if (!string.IsNullOrEmpty(path) && AssetImporter.GetAtPath(path) is ModelImporter) writesAny = true;
                else if (e.include) names.Add("'" + (e.renderer ? e.renderer.name : pathMesh ? pathMesh.name : "?") + "'");
            }
            return names;
        }

        // The files that hold a mesh with work to store: one with nothing new keeps its import and its sidecar as they are.
        HashSet<string> ApplySourceFbxPaths()
        {
            var fbxPathSet = new HashSet<string>();
            foreach (var e in ctx.MeshEntries)
            {
                var result = GetResultMesh(e);
                if (!e.HasNewUv2 && !(e.include && result != null && !EditorUtility.IsPersistent(result))) continue;
                Mesh m = e.fbxMesh ?? e.originalMesh;
                if (m == null) continue;
                string p = AssetDatabase.GetAssetPath(m);
                if (!string.IsNullOrEmpty(p)) fbxPathSet.Add(p);
            }
            return fbxPathSet;
        }

        // The sidecar entries to store, by file, into fbxGroups, one mesh a step. read: the files just imported raw, whose
        // meshes show what the FBX itself holds. tried: the UV2 tried on each before, null with the sidecars on.
        IEnumerator<float> ApplyGroupsSteps(HashSet<string> read, Dictionary<string, List<MeshUv2Entry>> tried,
            Dictionary<string, List<MeshUv2Entry>> fbxGroups)
        {
            // The UV2 made here before for meshes of these files that have no new one now: kept in the sidecar, or, with
            // the sidecars off, tried on the model, which the raw import just took off it.
            bool MadeBefore(string path, Mesh mesh) => tried == null
                ? SidecarStore.Load(path)?.FindRobust(mesh.name, MeshFingerprint.Compute(mesh)) != null
                : tried[path].Any(entry => entry.meshName == mesh.name);
            var taken = MeshInstances.SaveTakes(ctx.MeshEntries);
            var withoutPlace = MeshInstances.WithoutPlaceInSidecar(taken);
            var fresh = taken.Where(e => e.HasNewUv2).ToList();
            for (int i = 0; i < taken.Count; i++)
            {
                var e = taken[i];
                if (withoutPlace.Contains(e)) continue;
                Mesh resultMesh = GetResultMesh(e);
                if (resultMesh == null) continue;

                Mesh pathMesh = e.fbxMesh ?? e.originalMesh;
                string fbxPath = AssetDatabase.GetAssetPath(pathMesh);
                if (string.IsNullOrEmpty(fbxPath)) continue;
                // A built-in or .asset mesh (more likely among a model's meshes without a LODGroup)
                // has no model import to replay a sidecar into.
                if (!(AssetImporter.GetAtPath(fbxPath) is ModelImporter))
                {
                    UvtLog.Warn($"[Apply] '{pathMesh.name}' is not from a model file ({fbxPath}); its UV2 is not applied.");
                    continue;
                }

                if (!read.Contains(fbxPath)) continue;
                // Nothing new for it: what its raw import shows would take the place of the UV2 made for it before.
                if (!e.HasNewUv2 && MadeBefore(fbxPath, pathMesh)) continue;

                if (TryBuildSidecarEntry(e, resultMesh, out var sidecarEntry))
                {
                    if (!fbxGroups.ContainsKey(fbxPath))
                        fbxGroups[fbxPath] = new List<MeshUv2Entry>();
                    fbxGroups[fbxPath].Add(sidecarEntry);
                }
                else if (tried != null && e.HasNewUv2)
                    throw new InvalidOperationException($"Cannot prepare the new UV2 of '{pathMesh.name}' for '{fbxPath}'.");
                yield return (i + 1f) / taken.Count;
                // Released between two steps (a tab's own cleanup): the model is not given a part of its new UV2.
                if (fresh.Any(entry => !entry.HasNewUv2))
                    throw new InvalidOperationException("The meshes with the new UV2 were released while it was being stored. Make the lightmap UVs again.");
            }
            // A sidecar keeps its other entries by itself; a try puts on the model only what it is given.
            if (tried != null)
                foreach (var kv in tried)
                    if (kv.Value.Count > 0)
                        fbxGroups[kv.Key] = WithMadeBefore(fbxGroups.TryGetValue(kv.Key, out var made) ? made : null, kv.Value);
        }

        /// <summary>The entries <paramref name="made"/> now, and of those made before the ones of meshes that have none among them.</summary>
        internal static List<MeshUv2Entry> WithMadeBefore(List<MeshUv2Entry> made, IEnumerable<MeshUv2Entry> before)
        {
            var all = new List<MeshUv2Entry>(made ?? new List<MeshUv2Entry>());
            var names = new HashSet<string>(all.Select(entry => entry.meshName), StringComparer.Ordinal);
            all.AddRange(before.Where(entry => names.Add(entry.meshName)));
            return all;
        }

        public Mesh GetResultMesh(MeshEntry e)
        {
            if (!string.IsNullOrEmpty(e.reverseTransferJson))
            {
                // A reverse transfer's result is its repacked or transferred mesh. Restored from the
                // sidecar after a refresh, the file has the result and an import has nothing to
                // write; a scene edit (checked against the record when it was restored) is still
                // the renderer's unsaved mesh.
                var reverse = e.repackedMesh ?? e.transferredMesh;
                if (reverse != null || e.sceneEditMesh == null) return reverse;
            }
            // Source LOD: prefer repacked mesh
            if (e.lodIndex == ctx.SourceLodIndex && e.repackedMesh != null)
                return e.repackedMesh;
            // Target LODs: prefer transferred mesh
            if (e.transferredMesh != null)
                return e.transferredMesh;
            // Welded/modified meshes
            if (e.wasWelded || e.wasEdgeWelded || e.wasSymmetrySplit)
                return e.originalMesh;
            // Generated LODs or any mesh that differs from the original FBX
            if (e.originalMesh != null && e.originalMesh != e.fbxMesh)
                return e.originalMesh;
            // Generated LODs: originalMesh == fbxMesh but it's not from a .fbx file
            if (e.originalMesh != null)
            {
                string path = AssetDatabase.GetAssetPath(e.originalMesh);
                // Mesh not from .fbx = generated in memory or .asset → include it
                if (string.IsNullOrEmpty(path) || !path.EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase))
                    return e.originalMesh;
            }
            // Fallback: return original mesh as-is for clean re-export
            // (allows "Overwrite Source FBX" to fix FBX metadata like
            // material names and collider attributes without UV2 pipeline)
            return e.originalMesh;
        }

        public void ExportFbxPublic(bool overwriteSource) => ExportFbxPublic(overwriteSource, FbxExportIntent.All);
        public void ExportFbxPublic(bool overwriteSource, FbxExportIntent intent)
        {
            // A save that runs as a job keeps the previews parked until it is over: the job takes the scope.
            var previewWrite = PreservePreviewDuringWrite();
            bool handedOff = false;
            try { if (!UvProgress.IsActive && !Saving) handedOff = ExportFbx(overwriteSource, intent, previewWrite); }
            finally { if (!handedOff) previewWrite.Dispose(); }
        }

        /// <summary>A save of the context's meshes is in flight as a job: the model must not change under it.</summary>
        internal bool Saving => saveJob != null || continuing;
        UiJob saveJob;
        bool writingFile;
        // Between the check's job and the save's: the save counts as in flight. A stop meanwhile drops the save
        // (stopsAsked moves on, the waiting save sees it).
        bool continuing;
        int stopsAsked;
        // The save itself reads the model again in one of its steps: the window gives the working meshes back for it, which
        // is no reason to stop the save.
        bool refreshing;

        /// <summary>
        /// Stops a save in flight before the next file and runs its end now: a file already written is finished, the
        /// files not reached keep their edits unsaved. For the window's close, which destroys the working meshes the save reads.
        /// </summary>
        internal void StopSave()
        {
            if (refreshing) return;
            stopsAsked++;
            continuing = false;
            var job = saveJob;
            if (job == null || !job.IsRunning) return;
            job.Cancel();
            // Asked from inside a file's write (an import's callback): the job ends after that step, as on Cancel.
            if (writingFile) return;
            // A file already written finishes first (its import, the scene's relink, the sidecar kept in step): those
            // steps hold the Cancel, and the meshes they read are released only after this returns.
            while (job.CancelHeld) job.Advance();
            // The cancel is seen before any further step: this Advance ends the job and calls its Then.
            job.Advance();
        }

        // A step of a reading; a failure ends it.
        static bool MoreToRead(IEnumerator<float> reading, ref Exception failure)
        {
            try { return reading.MoveNext(); }
            catch (Exception ex) { failure = ex; return false; }
        }

        // Between two files of a save something else destroyed the meshes it writes (a reset of the working copies, a
        // tab's own cleanup): what is left is not written from destroyed meshes. The save stops, the edits stay unsaved.
        bool InputsGone(string path, List<(MeshEntry entry, Mesh resultMesh)> group)
        {
            bool gone = group.Any(p => p.entry == null || (p.resultMesh is Mesh m && m == null));
            if (!gone) return false;
            UvtLog.Warn($"[FBX Export] '{path}': its meshes were released during the save; the save stops here and the files left keep their edits unsaved.");
            MarkUnsaved(group);
            saveJob?.Cancel();
            return true;
        }

        // A save runs in the call where nothing can draw a frame (batch mode), where a tool decides the paths (tests,
        // automation that reads the result right after), or where another job holds the editor.
        internal bool SavesInline => ToolExportPathChooser != null || Application.isBatchMode || UiJob.BusyReason != null;

        // The files the user picked in the one question before this save (FbxOverwritePrompt); null outside such a save,
        // where an overwrite asks for its own file.
        HashSet<string> approvedOverwrites;

        // Asks once which of the groups' files to overwrite. Null when a tool chooses the paths itself. Each row says what
        // the save changes in its file: what the full save found (fileChanges, from LeaveOutUnchangedFiles), else the
        // channels asked and the sidecar's collision.
        HashSet<string> AskOverwrites(IEnumerable<KeyValuePair<string, List<(MeshEntry entry, Mesh resultMesh)>>> groups, FbxExportIntent intent,
            IReadOnlyDictionary<string, Uv2DataAsset> collisions = null, IReadOnlyDictionary<string, FbxSaveChanges.Found> fileChanges = null)
        {
            if (ToolExportPathChooser != null) return null;
            string Changes(string path)
            {
                if (fileChanges != null && fileChanges.TryGetValue(path, out var found)) return found.words;
                Uv2DataAsset data = null;
                if ((intent & FbxExportIntent.Collision) != 0) collisions?.TryGetValue(path, out data);
                return FbxSaveChanges.Join(FbxSaveChanges.OfIntent(intent), FbxSaveChanges.OfCollision(data));
            }
            return FbxOverwritePrompt.Ask(FbxOverwritePrompt.Title, Words(intent), groups.Select(g => (g.Key, g.Value.Count, Changes(g.Key))));
        }

        static string Words(FbxExportIntent intent)
        {
            if (intent == FbxExportIntent.All) return "every edit of the meshes (UV sets, vertex colours, generated LODs, collision, edited faces)";
            var parts = new List<string>();
            for (int uv = 0; uv < 8; uv++) if (intent.IncludesUv(uv)) parts.Add("UV" + uv);
            if ((intent & FbxExportIntent.VertexColors) != 0) parts.Add("vertex colours");
            if ((intent & FbxExportIntent.Normals) != 0) parts.Add("normals");
            if ((intent & FbxExportIntent.Tangents) != 0) parts.Add("tangents");
            if ((intent & FbxExportIntent.Collision) != 0) parts.Add("collision");
            if ((intent & (FbxExportIntent.Hierarchy | FbxExportIntent.LodGroup)) != 0) parts.Add("the LOD hierarchy");
            return parts.Count == 0 ? intent.ToString() : string.Join(", ", parts);
        }

        // A Cancel hold taken once, at the step that needs it, and let go with the scope.
        sealed class CancelHoldSlot : IDisposable
        {
            IDisposable hold;
            internal void Take() => hold ??= UiJob.HoldCancel();
            /// <summary>Held: the steps after it run to the end whatever Cancel, so they may give the editor a frame.</summary>
            internal bool Held => hold != null;
            public void Dispose()
            {
                hold?.Dispose();
                hold = null;
            }
        }

        /// <summary>
        /// Saves <paramref name="count"/> files one by one: <paramref name="saveOne"/> writes file i and says whether it
        /// was written. As a job, one file a step, so the editor draws between two files, the strip at the bottom shows
        /// which file is written and Cancel stops before the next one; <paramref name="finish"/> runs when it is over,
        /// with the number written and the first file not reached. True when a job took <paramref name="scope"/>.
        /// </summary>
        /// <paramref name="saveSteps"/>, when given, is file i in steps for the job (done hears whether it was written; not called
        /// when its steps are stopped first; the batch is the one its written file waits in, to be imported with the others,
        /// null for a file alone): the files are written first and imported together (SaveTogetherSteps), and a Cancel before
        /// that import puts every written file back.
        /// <paramref name="following"/>, when given, is what follows the files into the scene, in the job's last steps once every
        /// file was reached; stopped half way, or where the save runs in the call, <paramref name="finish"/> does it.
        bool RunSaves(string title, IReadOnlyList<string> names, Func<int, bool> saveOne, Action<int, int> finish, IDisposable scope,
            Func<int, Action<bool>, ModelImportBatch, IEnumerator<float>> saveSteps = null, Func<IEnumerator<float>> following = null)
        {
            int count = names.Count, written = 0, next = 0;
            void SaveRest()
            {
                try
                {
                    while (next < count)
                    {
                        if (saveOne(next)) written++;
                        next++;
                    }
                }
                finally { finish(written, next); }
            }
            if (SavesInline || scope == null)
            {
                SaveRest();
                return false;
            }
            bool Step(IEnumerator<float> file)
            {
                writingFile = true;
                FbxSavePhases.StepStarts();
                try { return file.MoveNext(); }
                finally { writingFile = false; FbxSavePhases.StepEnds(); }
            }
            IEnumerator<float> Steps()
            {
                // Taken with the last file's write: the scene follows the files whatever is pressed meanwhile, and the Cancel
                // ends the job after that.
                using var pastWrites = new CancelHoldSlot();
                using (var files = saveSteps != null ? SaveTogether(pastWrites) : OneByOne(pastWrites))
                    while (files.MoveNext()) yield return files.Current;
                if (following == null || next < count) yield break;
                pastWrites.Take();
                UvProgress.SetPhase("Showing the saved files in the scene", 1f);
                using var follow = following();
                while (Step(follow)) yield return 1f;
            }
            IEnumerator<float> OneByOne(CancelHoldSlot pastWrites)
            {
                while (next < count)
                {
                    UvProgress.SetPhase($"Saving {System.IO.Path.GetFileName(names[next])} ({next + 1}/{count})", (float)next / count);
                    int one = next++;
                    writingFile = true;
                    FbxSavePhases.StepStarts();
                    try { if (saveOne(one)) written++; }
                    finally { writingFile = false; FbxSavePhases.StepEnds(); }
                    if (next == count && following != null) pastWrites.Take();
                    yield return (float)next / count;
                }
            }
            // Every file written first, then imported together, then each relinked (SaveTogetherSteps). A file counts as
            // reached once its steps are over: one stopped half way keeps its edits unsaved, and one waiting for the import
            // when the save stops is put back as it was.
            IEnumerator<float> SaveTogether(CancelHoldSlot pastWrites)
            {
                var ok = new bool[count];
                var ended = new bool[count];
                try
                {
                    IEnumerator<float> File(int i, ModelImportBatch batch)
                    {
                        UvProgress.SetPhase($"Saving {System.IO.Path.GetFileName(names[i])} ({i + 1}/{count})", .8f * i / count);
                        return saveSteps(i, r => ok[i] = r, batch);
                    }
                    using var steps = SaveTogetherSteps(count, File, Step, i => ended[i] = true, pastWrites);
                    while (steps.MoveNext()) yield return steps.Current;
                }
                finally
                {
                    next = Reached(ended);
                    written = 0;
                    for (int i = 0; i < count; i++) if (ended[i] && ok[i]) written++;
                }
            }
            var job = new UiJob(title).InSlices("Saving FBX", Steps);
            job.Then((outcome, error) =>
            {
                saveJob = null;
                try
                {
                    if (outcome == UiJobOutcome.Cancelled && next < count)
                        UvtLog.Warn($"[FBX Export] Save stopped: {written} file(s) saved, {count - next} not reached. Their edits stay unsaved.");
                    else if (outcome == UiJobOutcome.Failed)
                        UvtLog.Error(next < count
                            ? $"[FBX Export] Save stopped by an error: {error?.Message}. {count - next} file(s) not reached; their edits stay unsaved."
                            : $"[FBX Export] The save went through its files; an error stopped what follows them in the scene: {error?.Message}.");
                    finish(written, next);
                }
                finally { scope.Dispose(); }
            });
            saveJob = job;
            if (job.Start()) return true;
            saveJob = null;
            SaveRest();
            return false;
        }
        // How many files, from the first, a save reached to the end of their steps.
        static int Reached(bool[] ended)
        {
            int n = 0;
            while (n < ended.Length && ended[n]) n++;
            return n;
        }

        /// <summary>
        /// The files' saves with their imports together (<see cref="ModelImportBatch"/>): each file's steps
        /// (<paramref name="fileSteps"/>; null stops the writes there, the files waiting still imported) run until its file is written and waits for the import,
        /// then the next file's; the waiting files are imported in one pass; then each file's steps go on to their end, in
        /// order. <paramref name="step"/> advances a file's steps (the caller's timing around it); <paramref name="ended"/>
        /// hears each file whose steps ran to their end. Stopped before the import (Cancel, an error), every file waiting is
        /// put back as it was; from the import on (a file alone: from its replacement on), Cancel waits for as long as the
        /// caller keeps <paramref name="pastWrites"/>. Progress: the writes to 0.8, the import to 0.9.
        /// </summary>
        static IEnumerator<float> SaveTogetherSteps(int count, Func<int, ModelImportBatch, IEnumerator<float>> fileSteps,
            Func<IEnumerator<float>, bool> step, Action<int> ended, CancelHoldSlot pastWrites)
        {
            using var batch = new ModelImportBatch();
            var waiting = new List<(int index, IEnumerator<float> steps)>();
            try
            {
                using (var writes = WriteFilesSteps(count, fileSteps, step, ended, batch, waiting, pastWrites))
                    while (writes.MoveNext()) yield return writes.Current;
                if (waiting.Count == 0) yield break;
                pastWrites.Take();
                using (var rest = ImportAndFinishSteps(batch, waiting, step, ended))
                    while (rest.MoveNext()) yield return rest.Current;
            }
            finally
            {
                // Stopped half way: the waiting files' steps end, the last first, each putting its file back.
                for (int k = waiting.Count - 1; k >= 0; k--) waiting[k].steps?.Dispose();
            }
        }

        // The writes: each file's steps until its file waits for the import (into waiting) or its steps end.
        static IEnumerator<float> WriteFilesSteps(int count, Func<int, ModelImportBatch, IEnumerator<float>> fileSteps,
            Func<IEnumerator<float>, bool> step, Action<int> ended, ModelImportBatch batch, List<(int index, IEnumerator<float> steps)> waiting,
            CancelHoldSlot pastWrites)
        {
            for (int i = 0; i < count; i++)
            {
                int before = batch.Waiting;
                // One file alone gains nothing from a batch: it is written and imported in its own steps, as before.
                var active = fileSteps(i, count > 1 ? batch : null);
                // A file whose inputs are gone stops the save there, as before the batch: the files after it are not written.
                if (active == null) yield break;
                bool waits = false;
                try
                {
                    while (!waits && step(active))
                    {
                        // A file alone holds Cancel itself once it is replaced: held on from there, with no gap at its end.
                        if (count == 1 && UiJob.Current is { CancelHeld: true }) pastWrites.Take();
                        waits = batch.Waiting > before;
                        if (!waits) yield return .8f * (i + Mathf.Clamp01(active.Current)) / count;
                    }
                }
                finally
                {
                    if (waits) waiting.Add((i, active));
                    else active.Dispose();
                }
                if (!waits) ended(i);
                yield return .8f * (i + 1f) / count;
            }
        }

        // The waiting files imported together, then each file's steps to their end, in order; the caller holds Cancel.
        static IEnumerator<float> ImportAndFinishSteps(ModelImportBatch batch, List<(int index, IEnumerator<float> steps)> waiting,
            Func<IEnumerator<float>, bool> step, Action<int> ended)
        {
            UvProgress.SetPhase($"Importing {waiting.Count} written file(s)", .8f);
            yield return .8f;
            batch.ImportAll();
            yield return .9f;
            for (int k = 0; k < waiting.Count; k++)
            {
                var (i, steps) = waiting[k];
                waiting[k] = (i, null);
                using (steps)
                    while (step(steps)) yield return .9f + .1f * k / waiting.Count;
                ended(i);
            }
        }

        /// <summary>Tool-owned results, independent of the hub's last preview selection.
        /// All groups share the standard path picker, channel writer and sidecar sync.
        /// The owner retains its meshes; unrelated context working copies are never released.
        /// Written in the caller's call: the files written are returned.</summary>
        public IReadOnlyList<string> ExportToolEntries(IEnumerable<MeshEntry> results, FbxExportIntent intent, bool overwriteSource,
            Func<string, FbxExportIntent, bool, string> choosePath = null)
        {
            IReadOnlyList<string> written = Array.Empty<string>();
            ExportToolEntriesCore(results, intent, overwriteSource, choosePath, null, w => written = w, asJob: false);
            return written;
        }

        /// <summary>
        /// A tab's save of its own results, as a job when it can be one: one file a step, the editor drawing between two
        /// files, Cancel before the next one. The save takes <paramref name="release"/> over: it runs once, when the
        /// last file is written or the save stopped (in this call when the save ran in it or never started), so what the
        /// entries' meshes are made of lives until then. <paramref name="done"/> gets the files written. True when the
        /// save runs on as a job after this call.
        /// </summary>
        internal bool SaveToolEntries(IEnumerable<MeshEntry> results, FbxExportIntent intent, bool overwriteSource,
            Action release, Action<IReadOnlyList<string>> done = null)
            => ExportToolEntriesCore(results, intent, overwriteSource, null, null, done, asJob: true, release);

        /// <summary>The Collision tab's save: <paramref name="prepared"/> sidecars per file, released by <paramref name="release"/> as in <see cref="SaveToolEntries"/>.</summary>
        internal bool SaveCollisionEntries(IEnumerable<MeshEntry> sources,
            IReadOnlyDictionary<string, Uv2DataAsset> prepared, bool overwriteSource, Action release,
            Action<IReadOnlyList<string>> done = null)
            => ExportToolEntriesCore(sources, FbxExportIntent.Collision, overwriteSource, null, prepared, done, asJob: true, release);

        /// <summary>
        /// The collision save in the caller's call: the files written are returned. <paramref name="insideJob"/>: the
        /// caller is a step of the job that owns the progress strip (the Prepare chain's Collision step), so the
        /// strip being taken is no other operation's work in the way.
        /// </summary>
        internal IReadOnlyList<string> ExportCollisionEntries(IEnumerable<MeshEntry> sources,
            IReadOnlyDictionary<string, Uv2DataAsset> prepared, bool overwriteSource, bool insideJob = false)
        {
            IReadOnlyList<string> written = Array.Empty<string>();
            ExportToolEntriesCore(sources, FbxExportIntent.Collision, overwriteSource, null, prepared, w => written = w, asJob: false, insideJob: insideJob);
            return written;
        }

        /// <summary>
        /// How the last save of a tab's result ended, for the tab to say where the user looks: the files written, the
        /// ones written though an import setting they need could not be set, the ones that already held what was asked
        /// for, or a save cancelled before its first file.
        /// </summary>
        internal sealed class ToolSaveEnd
        {
            internal bool cancelled;
            internal readonly List<string> written = new List<string>();
            internal readonly List<string> unfinished = new List<string>();
            internal readonly List<string> upToDate = new List<string>();
            /// <summary>
            /// The models' own files whose result is in the file it was saved into, whichever of the three ways it got
            /// there: what a tab counts as saved.
            /// </summary>
            internal readonly List<string> saved = new List<string>();
            internal int FilesReached => written.Count + unfinished.Count + upToDate.Count;
        }

        /// <summary>The last tab save's end; read it where the save says it is over.</summary>
        internal ToolSaveEnd LastToolSave { get; private set; } = new ToolSaveEnd();

        sealed class ToolSaveScope : IDisposable
        {
            IDisposable previewWrite;
            Action release;
            public ToolSaveScope(IDisposable previewWrite, Action release) { this.previewWrite = previewWrite; this.release = release; }
            public void Dispose()
            {
                var preview = previewWrite; var free = release;
                previewWrite = null; release = null;
                try { free?.Invoke(); }
                finally { preview?.Dispose(); }
            }
        }

        const string SaveFbxTitle = "Save FBX";

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        sealed class ToolSaveFile
        {
            public string source, output;
            public Uv2DataAsset collision;
            public List<(MeshEntry entry, Mesh resultMesh)> group;
            public FbxExportIntent intent;
        }

        // Every path is chosen, and every overwrite asked, before the first file is written. Null when the user
        // cancelled the one overwrite question.
        List<ToolSaveFile> ChooseToolSaveFiles(Dictionary<string, List<(MeshEntry entry, Mesh resultMesh)>> groups,
            FbxExportIntent intent, bool overwriteSource, Func<string, FbxExportIntent, bool, string> choosePath,
            IReadOnlyDictionary<string, Uv2DataAsset> collisions)
        {
            try
            {
                // One question for every file the tool's save would overwrite.
                if (overwriteSource && choosePath == null)
                {
                    approvedOverwrites = AskOverwrites(groups.Where(g => collisions == null || collisions.ContainsKey(g.Key)), intent, collisions);
                    if (approvedOverwrites != null && approvedOverwrites.Count == 0) return null;
                }
                var chosen = new List<ToolSaveFile>();
                var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var group in groups)
                {
                    Uv2DataAsset collisionData = null;
                    if (collisions != null && !collisions.TryGetValue(group.Key, out collisionData)) continue;
                    if (TryChooseToolOutput(group.Key, intent, overwriteSource, choosePath, taken, out string output))
                        chosen.Add(new ToolSaveFile { source = group.Key, output = output, collision = collisionData, group = group.Value, intent = intent });
                }
                return chosen;
            }
            finally { approvedOverwrites = null; }
        }

        bool TryChooseToolOutput(string source, FbxExportIntent intent, bool overwriteSource,
            Func<string, FbxExportIntent, bool, string> choosePath, HashSet<string> taken, out string output)
        {
            if (choosePath == null) return TryChooseNarrowExportPath(source, intent, overwriteSource, out output, taken);
            output = choosePath(source, intent, overwriteSource);
            if (output == null) return false;
            if (taken.Add(FullOutputPath(source, output))) return true;
            UvtLog.Warn($"[FBX Export] '{output}' is already the output of another file of this save; '{source}' is not saved.");
            return false;
        }

        // One file of a tab's save.
        bool SaveToolFile(ToolSaveFile file)
        {
            if (InputsGone(file.source, file.group)) return false;
            var copies = SavedCopies(file.group);
            bool sourceSave = string.IsNullOrEmpty(file.output) || string.Equals(file.output, file.source, StringComparison.OrdinalIgnoreCase);
            var bindings = sourceSave ? FbxExport.CaptureSceneMeshReferences(file.source,
                file.collision == null ? copies : Array.Empty<MeshEntry>()) : null;
            bool ok = ExportFbxIsolatedCore(file.source, copies, file.intent, file.output, refreshContext: false, collisionData: file.collision) == FbxWriteOutcome.Written;
            // After a failure past the replacement an import may have recreated the file's
            // meshes: the renderers noted take them, and keep theirs otherwise.
            bindings?.Relink(file.source);
            if (!sourceSavesOpen) FitMaterialSlots();
            return ok;
        }
#endif

        // The files are written through RunSaves once their paths are chosen. True when a job took the save over.
        bool ExportToolEntriesCore(IEnumerable<MeshEntry> results, FbxExportIntent intent, bool overwriteSource,
            Func<string, FbxExportIntent, bool, string> choosePath, IReadOnlyDictionary<string, Uv2DataAsset> collisions,
            Action<IReadOnlyList<string>> done, bool asJob, Action release = null, bool insideJob = false)
        {
            var scope = new ToolSaveScope(PreservePreviewDuringWrite(), release);
            var end = LastToolSave = new ToolSaveEnd();
            bool handedOff = false;
            try
            {
                var written = new List<string>();
                choosePath ??= ToolExportPathChooser;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
                // Another operation's progress is in the way of a save; the job this save is a step of is not.
                if ((UvProgress.IsActive && !insideJob) || Saving || intent == FbxExportIntent.None) { done?.Invoke(written); return false; }
                var entries = results?.Where(e => e != null && e.include).ToList() ?? new List<MeshEntry>();
                var groups = FbxExport.GroupByFbx(entries, WorkingMesh, null);
                var chosen = ChooseToolSaveFiles(groups, intent, overwriteSource, choosePath, collisions);
                if (chosen == null)
                {
                    UvtLog.Info("[FBX Export] Save cancelled: no file overwritten.");
                    end.cancelled = true;
                    done?.Invoke(written);
                    return false;
                }
                end.cancelled = chosen.Count == 0 && groups.Count > 0;
                RestoreAllPreviews();
                handedOff = RunSaves(SaveFbxTitle, chosen.Select(c => c.source).ToList(), i =>
                {
                    int reachedBefore = end.FilesReached;
                    bool ok = SaveToolFile(chosen[i]);
                    if (ok)
                    {
                        written.Add(chosen[i].source);
                        end.written.Add(string.IsNullOrEmpty(chosen[i].output) ? chosen[i].source : chosen[i].output);
                    }
                    if (end.FilesReached > reachedBefore) end.saved.Add(chosen[i].source);
                    return ok;
                }, (okCount, reached) =>
                {
                    UvtLog.Info($"[FBX Export] Tool results: {okCount}/{groups.Count} file(s) written.");
                    done?.Invoke(written);
                }, asJob ? scope : null);
#else
                UvtLog.Error("[FBX Export] FBX Exporter package not installed.");
                done?.Invoke(written);
#endif
                return handedOff;
            }
            finally { if (!handedOff) scope.Dispose(); }
        }

        internal static string ResolveModelFbx(GameObject source)
        {
            if (source == null) return null;
            string prefab = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(source);
            if (SidecarStore.IsFbxPath(prefab)) return prefab;
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var filter in source.GetComponentsInChildren<MeshFilter>(true))
            {
                string path = AssetDatabase.GetAssetPath(filter.sharedMesh);
                if (SidecarStore.IsFbxPath(path)) paths.Add(path);
            }
            foreach (var skin in source.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                string path = AssetDatabase.GetAssetPath(skin.sharedMesh);
                if (SidecarStore.IsFbxPath(path)) paths.Add(path);
            }
            return paths.Count == 1 ? paths.Single() : null;
        }

        /// <summary>New model geometry (Remesh): the same atomic FBX writer and import policy.</summary>
        internal static void WriteModelResult(string path, GameObject root, IReadOnlyList<Material> materials,
            bool normalizedTransforms, Action committed = null, Action<string, ImportAssetOptions> importAsset = null)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            UiJob.RunToEnd(WriteModelResultSteps(path, root, materials, normalizedTransforms, committed, importAsset, sliced: false));
#else
            throw new InvalidOperationException("FBX Exporter package not installed.");
#endif
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        /// <summary>
        /// <see cref="WriteModelResult"/> in steps: the atomic write (<see cref="FbxExport.WriteAtomicSteps"/>, its file
        /// passes on a worker when <paramref name="sliced"/>), the file's import, then its import settings and the
        /// reimport they need, each import a step of its own.
        /// </summary>
        internal static IEnumerator<float> WriteModelResultSteps(string path, GameObject root, IReadOnlyList<Material> materials,
            bool normalizedTransforms, Action committed, Action<string, ImportAssetOptions> importAsset, bool sliced)
        {
            using (var write = FbxExport.WriteAtomicSteps(path, root, normalizedTransforms, () => {
                // The rename already committed, even if a subsequent import fails.
                // Old UV2 replay must never be applied to this replacement geometry.
                try { SidecarStore.ClearUv2Entries(new[] { path }); }
                finally { committed?.Invoke(); }
            }, null, null, sliced))
                while (write.MoveNext()) yield return write.Current * .8f;
            yield return .8f;
            importAsset ??= AssetDatabase.ImportAsset;
            FbxExport.ReimportWithoutSidecars(path, () => importAsset(path, ImportAssetOptions.ForceSynchronousImport));
            yield return .9f;
            var importer = AssetImporter.GetAtPath(path) as ModelImporter;
            if (importer == null) throw new InvalidOperationException("FBX reimport failed: " + path);
            importer.importNormals = ModelImporterNormals.Import;
            importer.importTangents = ModelImporterTangents.Import;
            importer.generateSecondaryUV = false;
            importer.meshCompression = ModelImporterMeshCompression.Off;
            importer.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
            // The parts come back in the order they were written, which is the order of the materials: sorted by name, as
            // Unity does unless told not to, one part would stand where another's material is given.
            if (materials.Count > 1) importer.sortHierarchyByName = false;
            foreach (var material in materials)
                importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), material.name), material);
            if (normalizedTransforms)
            {
                importer.globalScale = 1;
                importer.useFileScale = true;
                importer.bakeAxisConversion = true;
            }
            FbxExport.ReimportWithoutSidecars(path, importer.SaveAndReimport);
        }
#endif

        public void ApplyUv2Public()
        {
            using var previewWrite = PreservePreviewDuringWrite();
            UiJob.RunToEnd(ApplyUv2Steps());
        }

        /// <summary>
        /// Export only vertex colors (e.g. baked AO) to FBX without running the
        /// UV2 pipeline. Copies vertex colors from scene meshes onto the FBX clone
        /// and overwrites the source FBX. Only updates included mesh entries.
        /// </summary>
        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public void ExportVertexColorsToFbx()
        {
            using var previewWrite = PreservePreviewDuringWrite();
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (ctx?.MeshEntries == null || ctx.MeshEntries.Count == 0)
            {
                UvtLog.Error("[FBX Export] No meshes loaded.");
                return;
            }

            RestoreAllPreviews();

            string sourceFbxPath = ResolveFbxPath();
            if (string.IsNullOrEmpty(sourceFbxPath))
            {
                UvtLog.Error("[FBX Export] Cannot find source FBX path.");
                return;
            }

            if (!FbxOverwritePrompt.Ask(FbxOverwritePrompt.Title, Words(VertexColorIntent(-1)) + " only (the mesh topology stays as it is)",
                    new[] { (sourceFbxPath, ctx.MeshEntries.Count(e => e != null && e.include)) },
                    changes: FbxSaveChanges.OfIntent(VertexColorIntent(-1))).Contains(sourceFbxPath))
                return;

            ExportVertexColorsToFbxCore(sourceFbxPath, ctx.MeshEntries);
#else
            UvtLog.Error("[FBX Export] FBX Exporter package not installed.");
#endif
        }

        // Hierarchy-mode entry point: export a specific FBX using a filtered
        // entry list. Caller (VertexColorBakingTool) owns user confirmation. The FBX
        // structure is preserved as-is (no LOD-style hierarchy normalization)
        // so unrelated submeshes / instanced refs are not mutated.
        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public void ExportVertexColorsToFbx(string sourceFbxPath, IEnumerable<MeshEntry> entries, int uvChannelOverride = -1)
        {
            using var previewWrite = PreservePreviewDuringWrite();
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (string.IsNullOrEmpty(sourceFbxPath))
            {
                UvtLog.Error("[FBX Export] Missing source FBX path.");
                return;
            }
            var list = entries?.ToList();
            if (list == null || list.Count == 0)
            {
                UvtLog.Warn($"[FBX Export] No entries for '{sourceFbxPath}'.");
                return;
            }

            RestoreAllPreviews();
            ExportVertexColorsToFbxCore(sourceFbxPath, list, uvChannelOverride);
#else
            UvtLog.Error("[FBX Export] FBX Exporter package not installed.");
#endif
        }

        // Variant export: write painted meshes into a NEW FBX next to the
        // source (or any caller-chosen path) without mutating the source FBX
        // importer settings, scene mesh bindings, or working copies. Caller
        // (VariantExportPipeline) owns suffix validation and asks about a file
        // already there.
        // Writes the vertex colours, and the UV channel uvChannelOverride
        // names (0..7) when one is given.
        public bool ExportVertexColorsToFbxAs(
            string sourceFbxPath,
            string outputFbxPath,
            IEnumerable<MeshEntry> entries,
            int uvChannelOverride = -1)
        {
            using var previewWrite = PreservePreviewDuringWrite();
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (string.IsNullOrEmpty(sourceFbxPath) || string.IsNullOrEmpty(outputFbxPath))
            {
                UvtLog.Error("[FBX Export] Variant export needs both source and output paths.");
                return false;
            }
            var list = entries?.ToList();
            if (list == null || list.Count == 0)
            {
                UvtLog.Warn($"[FBX Export] No entries for variant export to '{outputFbxPath}'.");
                return false;
            }

            RestoreAllPreviews();
            // Never the Hierarchy bit: VariantExportPipeline matches the new
            // FBX's meshes to the source prefab's by file identity and name,
            // and hierarchy normalization (rename to baseName_LOD{N}) would
            // break that. The variant FBX mirrors the source FBX's naming.
            // Colours only, unless a UV channel is asked for: the AO channel
            // last applied in the tab (VertexChannels.LastAppliedTargetChannel)
            // is the source's unsaved edit, not a part of the variant, and a
            // UV1 written into a variant would switch its lightmap UVs off.
            var intent = FbxExportIntent.VertexColors;
            if (uvChannelOverride >= 0 && uvChannelOverride <= 7)
                intent |= (FbxExportIntent)(1 << uvChannelOverride);
            return ExportFbxIsolatedCore(sourceFbxPath, list, intent, outputFbxPath) == FbxWriteOutcome.Written;
#else
            UvtLog.Error("[FBX Export] FBX Exporter package not installed.");
            return false;
#endif
        }

        /// <summary>
        /// <see cref="ExportVertexColorsToFbxAs"/>, the colours alone, in the steps of a job: the source FBX loaded and edited
        /// on a worker, the save and its import in steps of their own. Once the file is written the steps hold Cancel; one
        /// stopped before leaves no file. <paramref name="done"/> hears whether the variant's file is there and imported.
        /// </summary>
        internal IEnumerator<float> ExportVertexColorsToFbxAsSteps(string sourceFbxPath, string outputFbxPath,
            IReadOnlyCollection<MeshEntry> entries, Action<bool> done)
        {
            using var previewWrite = PreservePreviewDuringWrite();
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            RestoreAllPreviews();
            var run = new FbxChannelWrite.WriteRun();
            Exception failure = null;
            using (var steps = FbxChannelWrite.WriteSteps(sourceFbxPath, entries, FbxExportIntent.VertexColors, outputFbxPath,
                null, null, null, false, null, run, sliced: true))
                while (true)
                {
                    bool more;
                    try { more = steps.MoveNext(); }
                    catch (Exception ex) { failure = ex; break; }
                    if (!more) break;
                    yield return steps.Current;
                }
            if (failure is FbxExport.PostCommitException postCommit) AfterPostCommitFailure(outputFbxPath, postCommit, null);
            else if (failure != null)
            {
                UvtLog.Error($"[FBX Export] '{sourceFbxPath}' was not written: {failure.Message}");
                UvtLog.Verbose(failure.ToString());
            }
            // A file that already holds what this export would write is the variant asked for.
            done(failure == null && (run.outcome == FbxWriteOutcome.Written || run.outcome == FbxWriteOutcome.Unchanged));
#else
            UvtLog.Error("[FBX Export] FBX Exporter package not installed.");
            done(false);
            yield break;
#endif
        }

        // Resolve the legacy vcolor flow's "AO target UV channel".
        // Used by the vcolor wrappers to fold their args into a
        // FbxExportIntent for the unified isolated-export core.
        static int ResolveLegacyAoUvChannel(int uvChannelOverride)
        {
            if (uvChannelOverride >= 0) return uvChannelOverride;
            var aoChannel = VertexChannels.LastAppliedTargetChannel;
            return aoChannel.HasValue ? VertexChannels.UvChannel(aoChannel.Value) : -1;
        }

        // Vertex colours, and the UV channel the last AO bake wrote into when it wrote one.
        static FbxExportIntent VertexColorIntent(int uvChannelOverride)
        {
            var intent = FbxExportIntent.VertexColors;
            int aoUvIdx = ResolveLegacyAoUvChannel(uvChannelOverride);
            if (aoUvIdx >= 0 && aoUvIdx <= 7)
                intent |= (FbxExportIntent)(1 << aoUvIdx);
            return intent;
        }

        // Legacy shim. The implementation has been folded into
        // ExportFbxIsolatedCore — this method only computes the
        // FbxExportIntent for vcolor + optional AO-UV and delegates.
        // Public wrappers (ExportVertexColorsToFbx) keep their signatures.
        // Source re-saves only: a variant (ExportVertexColorsToFbxAs) takes
        // no AO channel it was not given.
        bool ExportVertexColorsToFbxCore(
            string sourceFbxPath,
            IEnumerable<MeshEntry> entries,
            int uvChannelOverride = -1)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            return ExportFbxIsolatedCore(sourceFbxPath, entries, VertexColorIntent(uvChannelOverride), outputFbxPathOverride: null) == FbxWriteOutcome.Written;
#else
            UvtLog.Error("[FBX Export] FBX Exporter package not installed.");
            return false;
#endif
        }

        // Narrow-intent group dispatcher for ExportFbx. One core call
        // per source FBX, reusing the standard "overwrite vs save-as"
        // dialog flow but routing the actual write through the safe
        // atomic core. Save-as without a project-relative path
        // gracefully degrades to the absolute path the user picked
        // (Unity's FBX exporter accepts both).
        bool ExportNarrowIntentGroups(
            Dictionary<string, List<(MeshEntry entry, Mesh resultMesh)>> fbxGroups,
            FbxExportIntent intent,
            bool overwriteSource,
            IDisposable scope)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            BeginSourceSaves();
            var chosen = new List<(string source, string output, List<(MeshEntry entry, Mesh resultMesh)> group)>();
            try
            {
                // Every path is chosen before the first write: the save never waits on a path or overwrite dialog
                // (only a file the structure write refuses asks Rebuild FBX? in its own step). Two files never get one path.
                var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in fbxGroups)
                {
                    if (TryChooseNarrowExportPath(kv.Key, intent, overwriteSource, out string outputFbxPath, taken))
                        chosen.Add((kv.Key, outputFbxPath, kv.Value));
                    else MarkUnsaved(kv.Value);
                }
            }
            catch { EndSourceSaves(); throw; }
            finally { approvedOverwrites = null; }

            int upToDate = 0;
            return RunSaves(SaveFbxTitle, chosen.Select(c => c.source).ToList(), i =>
            {
                var (sourceFbxPath, outputFbxPath, group) = chosen[i];
                if (InputsGone(sourceFbxPath, group)) return false;
                var entries = SavedCopies(group);
                RestoreAllPreviews();
                var outcome = ExportFbxIsolatedCore(sourceFbxPath, entries, intent, outputFbxPath);
                if (outcome == FbxWriteOutcome.Unchanged) upToDate++;
                if (outcome != FbxWriteOutcome.NotWritten) return true;
                MarkUnsaved(group);
                return false;
            }, (okCount, reached) =>
            {
                for (int i = reached; i < chosen.Count; i++) MarkUnsaved(chosen[i].group);
                EndSourceSaves();
                UvtLog.Info($"[FBX Export] Narrow-intent export: {SavedWords(okCount, upToDate, fbxGroups.Count)}.");
            }, scope, following: FollowWrittenFilesSteps);
#else
            UvtLog.Error("[FBX Export] FBX Exporter package not installed.");
            return false;
#endif
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        // A persistent sidecar re-applies its UV2 on every import; after a save wrote the
        // meshes' UVs into the file, its entries must hold the same UVs or the next import
        // would bring the old ones back. The entries are built before the write, from the
        // meshes the file was read with (the import that follows recreates them), and stored
        // only once the write succeeded.
        sealed class SidecarSync
        {
            public string fbxPath;
            public List<MeshUv2Entry> entries;
            public List<string> dropped;
        }

        SidecarSync PrepareSidecarSync(string fbxPath, List<(MeshEntry entry, Mesh resultMesh)> group)
        {
            SidecarSync sync = null;
            UiJob.RunToEnd(SidecarSyncSteps(fbxPath, group, made => sync = made));
            return sync;
        }

        // One mesh a step; done is not called when there is no sidecar to keep in step.
        IEnumerator<float> SidecarSyncSteps(string fbxPath, List<(MeshEntry entry, Mesh resultMesh)> group, Action<SidecarSync> done)
        {
            if (!PostprocessorDefineManager.IsEnabled() || SidecarStore.Load(fbxPath) == null) yield break;
            // A UV1 the working mesh dropped leaves the file too; its entry would bring it back.
            const UnityEngine.Rendering.VertexAttribute uv1 = UnityEngine.Rendering.VertexAttribute.TexCoord1;
            var dropped = group.Where(p => p.entry.fbxMesh != null && p.resultMesh != null && p.resultMesh != p.entry.fbxMesh
                && p.entry.fbxMesh.HasVertexAttribute(uv1) && !p.resultMesh.HasVertexAttribute(uv1)).ToList();
            var sync = new SidecarSync { fbxPath = fbxPath, dropped = dropped.Select(p => p.entry.fbxMesh.name).ToList(), entries = new List<MeshUv2Entry>() };
            using (var build = SidecarEntriesSteps(group.Except(dropped).ToList(), sync.entries))
                while (build.MoveNext()) yield return build.Current;
            done(sync);
        }

        static void RenameSidecarSync(SidecarSync sync, Dictionary<string, string> meshNames)
        {
            if (meshNames.Count == 0) return;
            foreach (var entry in sync.entries)
                if (entry != null && meshNames.TryGetValue(entry.meshName, out string renamed)) entry.meshName = renamed;
            for (int i = 0; i < sync.dropped.Count; i++)
                if (meshNames.TryGetValue(sync.dropped[i], out string renamed)) sync.dropped[i] = renamed;
        }

        static void ApplySidecarSync(SidecarSync sync)
        {
            if (sync == null) return;
            var (removed, saved) = SidecarStore.UpdateEntries(sync.fbxPath, sync.dropped, sync.entries);
            if (saved + removed > 0)
                UvtLog.Info($"[FBX Export] Updated {saved} and removed {removed} UV2 entr(ies) in '{SidecarStore.PathFor(sync.fbxPath)}' to match the saved FBX.");
        }

        // A save whose file is written but whose steps after the replacement failed (media, .meta,
        // housekeeping): the import and the relink did not run. The persistent sidecar must still
        // hold the written UVs, or an import after the one the marker covers would replay the old
        // ones over them; the scene keeps its working copies, and a save once the cause is fixed
        // finishes the import and the relink.
        static void AfterPostCommitFailure(string writtenFbxPath, FbxExport.PostCommitException ex, SidecarSync sidecar)
        {
            UvtLog.Error($"[FBX Export] {ex.Message} The import of the written file and the scene relink did not run; fix the cause and save '{writtenFbxPath}' again.");
            UvtLog.Verbose(ex.ToString());
            ApplySidecarSync(sidecar);
        }

        // taken: the files already chosen in this save (full paths); a path in it is refused, so two sources never
        // write one file and the second never replaces the first. The chosen path joins it. suffix: what the name proposed
        // for a new file ends in; by the intent when it is not given.
        bool TryChooseNarrowExportPath(string sourceFbxPath, FbxExportIntent intent, bool overwriteSource, out string outputFbxPath,
            ISet<string> taken = null, string suffix = null)
        {
            bool chosen = ChooseNarrowExportPath(sourceFbxPath, intent, overwriteSource, out outputFbxPath, taken, suffix ?? NewFileSuffix(intent));
            if (chosen && taken != null) taken.Add(FullOutputPath(sourceFbxPath, outputFbxPath));
            return chosen;
        }

        // Named as the button that opens it.
        const string NewFileTitle = "Export New FBX";

        // The ending of a new file's name when no one kind of change gives it.
        const string AnyChange = "_new";

        /// <summary>What a new file's name says it holds: Crate_uv.fbx, Crate_vcolor.fbx, Crate_collision.fbx.</summary>
        internal static string NewFileSuffix(FbxExportIntent intent)
        {
            if ((intent & FbxExportIntent.AnyUv) != 0) return "_uv";
            if ((intent & FbxExportIntent.VertexColors) != 0) return "_vcolor";
            if ((intent & FbxExportIntent.Collision) != 0) return "_collision";
            return (intent & FbxExportIntent.Normals) != 0 ? "_normals" : AnyChange;
        }

        /// <summary>
        /// The same for the full save, which writes whatever the model has: by the channels it found changed, else by the
        /// LODs it adds or makes again, else by the collision.
        /// </summary>
        internal static string NewFileSuffix(FbxExportIntent channels, bool lods, bool collision)
            => channels != FbxExportIntent.None ? NewFileSuffix(channels) : lods ? "_lods" : collision ? "_collision" : AnyChange;

        static string FullOutputPath(string sourceFbxPath, string outputFbxPath)
            => System.IO.Path.GetFullPath(string.IsNullOrEmpty(outputFbxPath) ? sourceFbxPath : outputFbxPath);

        bool ChooseNarrowExportPath(string sourceFbxPath, FbxExportIntent intent, bool overwriteSource, out string outputFbxPath,
            ISet<string> taken, string suffix)
        {
            if (ToolExportPathChooser != null)
            {
                outputFbxPath = ToolExportPathChooser(sourceFbxPath, intent, overwriteSource);
                if (outputFbxPath != null && taken != null && taken.Contains(FullOutputPath(sourceFbxPath, outputFbxPath)))
                {
                    UvtLog.Warn($"[FBX Export] '{outputFbxPath}' is already the output of another file of this save; '{sourceFbxPath}' is not saved.");
                    outputFbxPath = null;
                }
                return outputFbxPath != null;
            }
            outputFbxPath = null;

            if (overwriteSource)
            {
                // Asked already, with the save's other files; else this file alone.
                var approved = approvedOverwrites
                    ?? FbxOverwritePrompt.Ask(FbxOverwritePrompt.Title, Words(intent), new[] { (sourceFbxPath, -1) },
                        changes: FbxSaveChanges.OfIntent(intent));
                if (!approved.Contains(sourceFbxPath)) return false;
            }
            else
            {
                string dir = System.IO.Path.GetDirectoryName(sourceFbxPath);
                string baseName = System.IO.Path.GetFileNameWithoutExtension(sourceFbxPath);
                string picked = UiDialogs.SaveFile(NewFileTitle, dir, baseName + suffix + ".fbx", "fbx");
                while (!string.IsNullOrEmpty(picked) && taken != null && taken.Contains(System.IO.Path.GetFullPath(picked)))
                {
                    UiDialogs.Ask(NewFileTitle,
                        $"{System.IO.Path.GetFileName(picked)} is already where another file of this save goes. Pick another name for {System.IO.Path.GetFileName(sourceFbxPath)}.", "OK");
                    picked = UiDialogs.SaveFile(NewFileTitle, dir, baseName + suffix + ".fbx", "fbx");
                }
                if (string.IsNullOrEmpty(picked)) return false;
                string dataPath = Application.dataPath;
                if (picked.StartsWith(dataPath, StringComparison.OrdinalIgnoreCase))
                    outputFbxPath = "Assets" + picked.Substring(dataPath.Length);
                else
                    outputFbxPath = picked;
            }

            return true;
        }
#endif

        /// <summary>
        /// Re-save the FBX at <paramref name="sourceFbxPath"/> overwriting
        /// only the per-vertex channels listed in <paramref name="intent"/>.
        /// Mesh names, hierarchy, transforms, material assignments, and all
        /// untouched per-vertex channels are preserved from the source FBX.
        /// </summary>
        /// <param name="sourceFbxPath">Project path to the FBX to overwrite.</param>
        /// <param name="entries">Mesh entries supplying source data. Matched
        /// to the FBX's meshes by sub-asset name.</param>
        /// <param name="intent">Channels the caller is allowed to write: UV sets, vertex colours,
        /// normals and tangents; an intent with anything else is refused (logged + returns false).
        /// <see cref="FbxExportIntent.None"/> is a no-op (logged + returns false).</param>
        public bool ExportIsolatedChannelsToFbx(
            string sourceFbxPath,
            IEnumerable<MeshEntry> entries,
            FbxExportIntent intent)
        {
            using var previewWrite = PreservePreviewDuringWrite();
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (intent == FbxExportIntent.None)
            {
                UvtLog.Warn("[FBX Export] ExportIsolatedChannelsToFbx called with FbxExportIntent.None — nothing to write.");
                return false;
            }
            if (string.IsNullOrEmpty(sourceFbxPath))
            {
                UvtLog.Error("[FBX Export] ExportIsolatedChannelsToFbx: missing source FBX path.");
                return false;
            }
            var list = entries?.ToList();
            if (list == null || list.Count == 0)
            {
                UvtLog.Warn($"[FBX Export] ExportIsolatedChannelsToFbx: no entries for '{sourceFbxPath}'.");
                return false;
            }
            RestoreAllPreviews();
            return ExportFbxIsolatedCore(sourceFbxPath, list, intent, outputFbxPathOverride: null) == FbxWriteOutcome.Written;
#else
            UvtLog.Error("[FBX Export] FBX Exporter package not installed.");
            return false;
#endif
        }

        // Every in-tool re-save of channels goes through FbxExport.WriteChannels — there is no
        // parallel "destructive" pipeline. It writes UV sets, vertex colours, normals and
        // tangents and refuses an intent with anything else. A new caller-side
        // ModelExporter.ExportObjects call is a checklist violation (§12). The tool's part:
        // previews are restored by the callers before, the scene is refreshed after a source re-save.
        FbxWriteOutcome ExportFbxIsolatedCore(
            string sourceFbxPath,
            IEnumerable<MeshEntry> entries,
            FbxExportIntent intent,
            string outputFbxPathOverride,
            bool refreshContext = true,
            Uv2DataAsset collisionData = null)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            bool isVariantExport = !string.IsNullOrEmpty(outputFbxPathOverride)
                && !string.Equals(outputFbxPathOverride, sourceFbxPath, StringComparison.OrdinalIgnoreCase);
            var list = entries as IList<MeshEntry> ?? entries.ToList();
            // Every UV1 save leaves a persistent sidecar replaying the same: the source's, or a
            // variant's written into the project that may already have one of its own.
            string sidecarFbx = intent.IncludesUv(1) ? SidecarFbxPath(sourceFbxPath, outputFbxPathOverride, isVariantExport) : null;
            var sidecar = sidecarFbx == null ? null
                : PrepareSidecarSync(sidecarFbx, list.Select(e => (e, WorkingMesh(e))).Where(p => p.Item2 != null).ToList());
            if (!isVariantExport && refreshContext) NoteImports(sourceFbxPath);
            // The written file's collision is what the sidecar must hold from here on. In FBX mode
            // (Sidecar UV2 Mode off) the collision lives in the file alone: no sidecar is created
            // for it, and one already there is kept in step so it never replays older collision.
            string collisionTarget = isVariantExport ? outputFbxPathOverride : sourceFbxPath;
            void SaveCollisionSidecar()
            {
                if (collisionData == null || !collisionTarget.StartsWith(AssetPathPrefix, StringComparison.Ordinal)) return;
                if (!PostprocessorDefineManager.IsEnabled() && !SidecarStore.Exists(collisionTarget)) return;
                var saved = SidecarStore.LoadOrCreate(collisionTarget);
                Undo.RecordObject(saved, "Save Collision Sidecar");
                saved.collisionEntries = new List<CollisionMeshEntry>(collisionData.collisionEntries);
                // The plan the collision was made by goes with it: the Collision tab reads it back for this model.
                if (collisionData.collisionPlan != null)
                    saved.collisionPlan = JsonUtility.FromJson<CollisionPlan.Model>(JsonUtility.ToJson(collisionData.collisionPlan));
                // A mesh made by hand that left the file is no longer one the import puts at the root.
                var gone = collisionData.collisionRemovals?.handMade;
                if (gone != null && gone.Count > 0)
                    saved.collisionAtRoot?.RemoveAll(path => gone.Exists(left => path == left || path.StartsWith(left + "/", StringComparison.Ordinal)));
                SidecarStore.Save(saved);
            }
            // The renderers with materials of their own follow a mesh whose submeshes the written channels change (a seam
            // through a quad cuts it: a triangle its material had not). A collision mesh is drawn by none.
            using var slots = isVariantExport || collisionData != null ? null : MaterialSlotConsumers.Capture(sourceFbxPath, list, null, ctx?.MeshEntries);
            if (slots != null && slots.keepsQuads) Drain(slots.FaceSteps());
            bool exported;
            // The file is written though the save did not finish (an import setting could not be set):
            // its sidecar follows it, the scene keeps its working copies for the save that completes.
            bool collisionWrittenOnly = false, channelsWrittenOnly = false;
            // The file already holds the collision asked for: nothing is written, and its sidecar follows it all the same.
            bool collisionAlreadyThere = false;
            // The model's own file already holds the channels asked for: nothing is written, and the result is saved.
            bool channelsAlreadyThere = false;
            try
            {
                if (collisionData != null)
                {
                    using var plan = FbxStructureWrite.CollisionPlan(collisionData);
                    try
                    {
                        var outcome = FbxChannelWrite.WriteOutcome(sourceFbxPath, Array.Empty<MeshEntry>(), FbxExportIntent.None, outputFbxPathOverride, null, plan);
                        exported = outcome == FbxWriteOutcome.Written;
                        collisionWrittenOnly = outcome == FbxWriteOutcome.WrittenUnconfigured;
                        collisionAlreadyThere = outcome == FbxWriteOutcome.Unchanged;
                    }
                    catch (Exception ex) when (!(ex is FbxExport.PostCommitException))
                    {
                        UvtLog.Error($"[FBX Export] '{sourceFbxPath}' was not written: {ex.Message}");
                        UvtLog.Verbose(ex.ToString());
                        exported = false;
                    }
                }
                else
                {
                    var outcome = FbxExport.WriteChannelsOutcome(
                        sourceFbxPath, list, intent, outputFbxPathOverride,
                        isVariantExport || !refreshContext ? null : ctx?.LodGroup);
                    exported = outcome == FbxWriteOutcome.Written;
                    channelsWrittenOnly = outcome == FbxWriteOutcome.WrittenUnconfigured;
                    channelsAlreadyThere = outcome == FbxWriteOutcome.Unchanged;
                }
            }
            catch (FbxExport.PostCommitException ex)
            {
                // The file is written: the sidecars take what is in it; the scene follows the save
                // that finishes the job. An import on the way out may have recreated the file's
                // meshes: the renderers noted take them then, and keep theirs when no import ran.
                AfterPostCommitFailure(collisionTarget, ex, sidecar);
                SaveCollisionSidecar();
                RelinkStandalone(new ImportedMeshes());
                if (!isVariantExport && refreshContext && ctx?.LodGroup != null)
                    FbxExport.RelinkSceneMeshReferences(sourceFbxPath, null, ctx.LodGroup);
                if (slots != null) Drain(MaterialSlotSteps(slots));
                LastToolSave.unfinished.Add(collisionTarget);
                exported = false;
            }
            // Also where the file has it all: a save of several files may release the copies of this one at its end.
            if (slots != null && (exported || channelsWrittenOnly || channelsAlreadyThere)) Drain(MaterialSlotSteps(slots));
            if (!exported)
            {
                // The sidecar holds what the file holds: a file written without an import setting has the collision.
                if (collisionWrittenOnly)
                {
                    SaveCollisionSidecar();
                    RelinkStandalone(new ImportedMeshes());
                    LastToolSave.unfinished.Add(collisionTarget);
                }
                if (collisionAlreadyThere)
                {
                    SaveCollisionSidecar();
                    LastToolSave.upToDate.Add(collisionTarget);
                }
                // As after a failure past the replacement: the sidecar takes the written UVs, so a later
                // import does not replay the old ones over the file.
                if (channelsWrittenOnly)
                {
                    ApplySidecarSync(sidecar);
                    RelinkStandalone(new ImportedMeshes());
                    LastToolSave.unfinished.Add(collisionTarget);
                }
                if (channelsAlreadyThere)
                {
                    // An older UV2 in the sidecar would come back over the file's with the next import.
                    ApplySidecarSync(sidecar);
                    foreach (var e in list) SyncSceneEditChannels(e, WorkingMesh(e), intent, "FBX Export");
                    LastToolSave.upToDate.Add(sourceFbxPath);
                }
                // A save of several files keeps them for its end: the files after this one may still be written.
                if (!sourceSavesOpen) notedImports.Clear();
                if (refreshContext && !sourceSavesOpen) FitMaterialSlots();
                return channelsAlreadyThere || collisionAlreadyThere ? FbxWriteOutcome.Unchanged : FbxWriteOutcome.NotWritten;
            }
            ApplySidecarSync(sidecar);
            if (!isVariantExport)
                foreach (var e in list) SyncSceneEditChannels(e, WorkingMesh(e), intent, "FBX Export");
            SaveCollisionSidecar();
            if (!isVariantExport && refreshContext) AfterSourceSave();
            return FbxWriteOutcome.Written;
#else
            UvtLog.Error("[FBX Export] FBX Exporter package not installed.");
            return FbxWriteOutcome.NotWritten;
#endif
        }

        // A source re-save leaves the entries holding copies of what the file now has: the
        // copies are freed and the scene reloaded. Within a save of several files that waits
        // for the last one, since the groups still to be written hold the same entries.
        // A file of the batch that was not written (cancelled, refused, failed) while its
        // entries hold working copies keeps them: they are the only record of that work, so
        // the batch then ends without freeing, adopting or reloading anything.
        bool sourceSavesOpen, sceneReloadPending, lodAdoptionPending, workLeftUnsaved, boundsPending;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        // The group whose saved levels wait for LOD0's name in their FBX (LodSourceRename).
        LODGroup lod0RenameGroup;
        // An error stopped the name in the steps of this save's job: the call that ends the save does not write it again.
        bool lod0NameFailed;
#endif
        // The steps of this save's job have done what follows the files up to the refresh of the model (FollowWrittenFilesSteps),
        // and since when they are at it.
        bool followed;
        System.Diagnostics.Stopwatch sinceFollowed;

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        // What a save's splits and merges take out of the file, and the meshes that take their faces: who uses them is not read yet.
        static MeshStructureConsumers StructureConsumers(string fbxPath, FbxStructurePlan plan)
        {
            if (plan.splits.Count == 0 && plan.merges.Count == 0) return null;
            var splits = plan.splits.Select(split =>
            {
                var s = new MeshStructureConsumers.Split { sourceMesh = split.source.meshName, sourceNode = split.source.nodeName };
                foreach (var part in split.parts) s.parts.Add((part.name, part.submeshes));
                return s;
            }).ToList();
            return MeshStructureConsumers.Begin(fbxPath, splits,
                plan.merges.SelectMany(m => m.absorbed.Select(p => (p, m.kept))));
        }
#endif
        // The files a save wrote splits into, whose part objects take the imported nodes after it.
        readonly List<string> splitAdoptionsPending = new List<string>();
        // Who refers to those part objects, read in the steps of the save's job for the step they end in; null: asked there.
        SceneReferrers splitReferrers;

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        // The written files whose meshes may have other submeshes now. The scenes' objects take their materials over once
        // the save has released the working copies it wrote (FitMaterialSlots): only then do they show what they keep.
        readonly List<MaterialSlotConsumers> slotsPending = new List<MaterialSlotConsumers>();

        // After a file's write and import: the prefab assets now, the scenes' objects at the end of the save.
        IEnumerator<float> MaterialSlotSteps(MaterialSlotConsumers slots)
        {
            slots.Keep();
            slotsPending.Add(slots);
            return slots.PrefabSteps();
        }

        static void Drain(IEnumerator<float> steps)
        {
            using (steps) while (steps.MoveNext()) { /* one call: each step right after the last */ }
        }

#endif
        // Once every file of the save is written and the working copies it wrote are gone.
        void FitMaterialSlots()
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            var pending = slotsPending.ToList();
            slotsPending.Clear();
            foreach (var slots in pending)
            {
                slots.Release();
                slots.FitScenes();
            }
#endif
        }

        // The scene edits (MeshEntry.sceneEditMesh) whose geometry a save writes into the file, with
        // the file, local id and name that find the written mesh after the import. They are marked
        // before a whole-mesh write, or after confirming a Weld against the fresh import using
        // the identity captured before writing. Only these are released: a save of channels alone
        // leaves an edit the only record of its faces, so it stays on the renderer.
        readonly List<(MeshEntry entry, string fbxPath, string meshName, long localId)> savedSceneEdits = new List<(MeshEntry, string, string, long)>();

        internal void BeginSourceSaves()
        {
            sourceSavesOpen = true;
            sceneReloadPending = lodAdoptionPending = workLeftUnsaved = boundsPending = followed = false;
            sinceFollowed = null;
            splitReferrers = null;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            lod0NameFailed = false;
#endif
            splitAdoptionsPending.Clear();
            savedSceneEdits.Clear();
            notedImports.Clear();
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            foreach (var slots in slotsPending) slots.Release();
            slotsPending.Clear();
#endif
        }

        /// <summary>Records, before the write, that a save writes the scene edits of the <paramref name="entries"/> that <paramref name="written"/> accepts into <paramref name="fbxPath"/>.</summary>
        internal void MarkSceneEditsSaved(string fbxPath, IEnumerable<MeshEntry> entries, Func<MeshEntry, bool> written)
        {
            foreach (var e in entries)
            {
                if (e?.sceneEditMesh == null || e.fbxMesh == null || !written(e) || savedSceneEdits.Any(saved => saved.entry == e)) continue;
                long localId = AssetDatabase.TryGetGUIDAndLocalFileIdentifier(e.fbxMesh, out string _, out long id) ? id : 0;
                savedSceneEdits.Add((e, fbxPath, e.fbxMesh.name, localId));
            }
        }

        /// <summary>Forgets the marks of <paramref name="fbxPath"/>: its write did not happen.</summary>
        internal void UnmarkSceneEditsSaved(string fbxPath)
            => savedSceneEdits.RemoveAll(saved => string.Equals(saved.fbxPath, fbxPath, StringComparison.OrdinalIgnoreCase));

        internal void MarkUnsaved(List<(MeshEntry entry, Mesh resultMesh)> group)
        {
            if (group.Any(p => HoldsWorkingCopy(p.entry))) workLeftUnsaved = true;
        }

        static bool HoldsWorkingCopy(MeshEntry e)
            => e != null && (e.repackedMesh != null || e.transferredMesh != null
                || (e.originalMesh != null && e.originalMesh != e.fbxMesh && !EditorUtility.IsPersistent(e.originalMesh)));

        internal void EndSourceSaves()
        {
            sourceSavesOpen = false;
            if (!sceneReloadPending) { FitMaterialSlots(); return; }
            sceneReloadPending = false;
            // The relink of a batch runs here, after the files' own timed lines: it gets a line of its own.
            var clock = sinceFollowed ?? System.Diagnostics.Stopwatch.StartNew();
            sinceFollowed = null;
            try { RelinkAfterSourceSaves(); }
            finally { UvtLog.Info($"[FBX Export] After the save: relink of the model to the written files {clock.Elapsed.TotalSeconds:F2} s."); }
        }

        /// <summary>
        /// In the steps of a save's job, after its last file: what <see cref="EndSourceSaves"/> does before it reads the model
        /// again, a few ms a step: who refers to the parts of a written split read from the scenes, LOD0's name written into its
        /// FBX on workers. EndSourceSaves, called in the step these end in, has the refresh left; stopped half way (an error),
        /// it does what is left in its call. A Cancel the job holds meanwhile leaves a name not written yet to the next save.
        /// </summary>
        internal IEnumerator<float> FollowWrittenFilesSteps()
        {
            if (!sceneReloadPending) yield break;
            sinceFollowed = System.Diagnostics.Stopwatch.StartNew();
            // Asked to stop inside another's callback (an Undo reads the model again), the reading may not have heard yet of what
            // changed: it is left, and every component is asked in the step that takes the parts out.
            int stops = stopsAsked;
            using (var read = SceneReferrers.Read(MeshSplitMerge.PartsToAdopt(ctx, splitAdoptionsPending), found => splitReferrers = found))
                while (stops == stopsAsked && read.MoveNext()) yield return read.Current;
            // Work left unsaved stays loaded: what follows then is short and the call's, in this same step.
            if (workLeftUnsaved) yield break;
            using (var steps = FollowSteps(sliced: true))
                while (steps.MoveNext()) yield return steps.Current;
            followed = true;
        }

        void RelinkAfterSourceSaves()
        {
            if (workLeftUnsaved)
            {
                UvtLog.Warn("[FBX Export] Some mesh edits are still unsaved. Their working copies stay loaded.");
                lodAdoptionPending = false;
                // The file holds the split whatever else stayed unsaved: its parts take its nodes.
                AdoptSplits();
                if (boundsPending && ctx?.LodGroup != null) ctx.LodGroup.RecalculateBounds();
                boundsPending = false;
                // No refresh follows, so the entries keep their work: they and the renderers take the meshes the imports made.
                var meshes = new ImportedMeshes();
                FindImportsAgain(notedImports, meshes);
                ReleaseSavedSceneEdits(meshes);
                ShowBaselines();
                RelinkStandalone(meshes);
                FitMaterialSlots();
                notedImports.Clear();
                AfterWrite?.Invoke();
                return;
            }
            AfterSourceSave();
        }

        // adoptLods: the save wrote generated LODs, whose slots take the imported renderers.
        // splitFile: the save wrote a split into that file, whose parts take the imported nodes.
        internal void AfterSourceSave(bool adoptLods = false, string splitFile = null)
        {
            lodAdoptionPending |= adoptLods;
            if (splitFile != null && !splitAdoptionsPending.Contains(splitFile)) splitAdoptionsPending.Add(splitFile);
            if (sourceSavesOpen) { sceneReloadPending = true; return; }
            if (!followed) UiJob.RunToEnd(FollowSteps(sliced: false));
            followed = false;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            lod0NameFailed = false;
#endif
            if (ctx?.LodGroup != null) ctx.Refresh(ctx.LodGroup);
            else if (ctx != null && ctx.StandaloneMesh)
            {
                // No LODGroup for the write to relink: the renderers take their reimported meshes here.
                var meshes = new ImportedMeshes();
                ReleaseWorkingMeshes(meshes);
                RelinkStandalone(meshes);
                ctx.RefreshStandalone();
            }
            FitMaterialSlots();
            notedImports.Clear();
            AfterWrite?.Invoke();
        }

        void AdoptSplits()
        {
            // Of this step only: read again for the next save.
            var referrers = splitReferrers;
            splitReferrers = null;
            foreach (string file in splitAdoptionsPending) MeshSplitMerge.AdoptWrittenSplits(ctx, file, referrers);
            splitAdoptionsPending.Clear();
        }

        // What follows the written files into the scene before the model is read again: the first step what the scene takes from
        // the files, then LOD0's name.
        IEnumerator<float> FollowSteps(bool sliced)
        {
            if (ctx?.LodGroup != null)
            {
                ReleaseWorkingMeshes(new ImportedMeshes());
                // Before the levels just written take over the materials of the generated ones: those are for the new meshes.
                FitMaterialSlots();
            }
            if (lodAdoptionPending) LodGroupUtility.AdoptImportedLods(ctx);
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (lodAdoptionPending) lod0RenameGroup = ctx?.LodGroup;
#endif
            lodAdoptionPending = false;
            AdoptSplits();
            // The parts and the merged mesh have bounds of their own: the group's follow them.
            if (boundsPending && ctx?.LodGroup != null)
            {
                Undo.RecordObject(ctx.LodGroup, "Recalculate LODGroup Bounds");
                ctx.LodGroup.RecalculateBounds();
            }
            boundsPending = false;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            using (var naming = NameLod0Steps(sliced))
                while (naming.MoveNext()) yield return naming.Current;
#else
            yield break;
#endif
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        void RefreshInStep()
        {
            refreshing = true;
            try { ctx.Refresh(ctx.LodGroup); }
            finally { refreshing = false; }
        }

        // A save that wrote generated levels also writes LOD0's scene name (X_LOD0, given by LOD Gen)
        // into its node and mesh; refused, it stays pending for this group's next save.
        IEnumerator<float> NameLod0Steps(bool sliced)
        {
            if (ctx?.LodGroup == null || lod0RenameGroup != ctx.LodGroup || lod0NameFailed) yield break;
            Func<bool> cancelled = null;
            if (sliced)
            {
                cancelled = () => UiJob.Current?.CancelWaiting == true;
                // The naming takes seconds in a large project: the window shows the model as it was saved meanwhile.
                if (LodSourceRename.Find(ctx.LodGroup).Count > 0) RefreshInStep();
            }
            // The group is another object once its scene was opened again.
            using (var naming = LodSourceRename.ApplySteps(ctx.LodGroup, !asksNothing, sliced, now => ctx.LodGroup = lod0RenameGroup = now, cancelled))
                while (true)
                {
                    bool more;
                    try { more = naming.MoveNext(); }
                    catch
                    {
                        lod0NameFailed = sliced;
                        throw;
                    }
                    if (!more) break;
                    yield return naming.Current;
                }
            lod0RenameGroup = ctx.LodGroup != null && LodSourceRename.Find(ctx.LodGroup).Count > 0 ? ctx.LodGroup : null;
        }
#endif

        // The entries whose file a source save writes, each with the file, name and local id of its imported mesh, noted
        // before the write: the import that follows may recreate the mesh, and these find it again.
        readonly List<(MeshEntry entry, string fbxPath, string meshName, long localId)> notedImports = new List<(MeshEntry, string, string, long)>();

        // renamed: the names the write gives meshes of the file.
        internal void NoteImports(string fbxPath, Dictionary<string, string> renamed = null) => notedImports.AddRange(ImportsOf(fbxPath, renamed));

        IEnumerable<(MeshEntry entry, string fbxPath, string meshName, long localId)> ImportsOf(string fbxPath, Dictionary<string, string> renamed = null)
            => (ctx?.MeshEntries ?? new List<MeshEntry>()).Where(e => IsMeshOf(e?.fbxMesh, fbxPath))
                .Select(e => (e, fbxPath, ImportedName(renamed, e.fbxMesh.name), LocalId(e.fbxMesh)));

        static string ImportedName(Dictionary<string, string> renamed, string name)
            => renamed != null && renamed.TryGetValue(name, out string now) ? now : name;

        static bool IsMeshOf(Mesh mesh, string fbxPath)
            => mesh != null && string.Equals(AssetDatabase.GetAssetPath(mesh), fbxPath, StringComparison.OrdinalIgnoreCase);

        static long LocalId(Mesh mesh) => AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string _, out long id) ? id : 0;

        // The entries whose imported mesh went with an import take the one it made; work they hold stays theirs.
        static void FindImportsAgain(IEnumerable<(MeshEntry entry, string fbxPath, string meshName, long localId)> noted, ImportedMeshes meshes)
        {
            foreach (var (entry, fbxPath, meshName, localId) in noted)
            {
                if (entry.fbxMesh != null) continue;
                var fresh = meshes.Find(fbxPath, localId, meshName);
                if (fresh == null) continue;
                entry.fbxMesh = fresh;
                if (entry.originalMesh == null) entry.originalMesh = entry.Baseline;
            }
        }

        // The renderers show the baselines while the work is in the entries alone: a working copy left on one would be stored
        // in the scene, and be taken for the file's mesh. A copy was put there without Undo, and goes without it.
        void ShowBaselines()
        {
            if (ctx?.MeshEntries == null) return;
            foreach (var e in ctx.MeshEntries)
            {
                if (e?.meshFilter == null || e.Baseline == null) continue;
                var shown = e.meshFilter.sharedMesh;
                if (shown == null || IsWorkingCopyOf(e, shown)) e.meshFilter.sharedMesh = e.Baseline;
            }
        }

        static bool IsWorkingCopyOf(MeshEntry e, Mesh mesh)
            => mesh != e.fbxMesh && mesh != e.sceneEditMesh && (mesh == e.repackedMesh || mesh == e.transferredMesh || mesh == e.originalMesh)
                && !EditorUtility.IsPersistent(mesh);

        // The renderers of a model without a LODGroup take their reimported meshes here: the write relinks a LODGroup's own.
        // One that still shows a mesh of the file is right as it is, whatever other mesh of the file has the same name.
        void RelinkStandalone(ImportedMeshes meshes)
        {
            if (ctx == null || ctx.LodGroup != null || !ctx.StandaloneMesh) return;
            foreach (var (entry, fbxPath, meshName, localId) in notedImports)
            {
                var filter = entry.meshFilter;
                if (filter == null || IsMeshOf(filter.sharedMesh, fbxPath)) continue;
                // A scene edit the save did not write stays the renderer's mesh, as does a working copy of one.
                if (SceneEditRegistry.KeepsRenderer(filter, filter.sharedMesh)) continue;
                var fresh = meshes.Find(fbxPath, localId, meshName);
                if (fresh == null)
                {
                    UvtLog.Warn($"[FBX Export] '{filter.name}': which mesh of '{fbxPath}' its '{meshName}' is after the save cannot be told (none has the name, or several do); the object is left as it is.", filter);
                    continue;
                }
                Undo.RecordObject(filter, "Relink Saved Mesh");
                FbxExport.ShowImported(filter, fresh, fbxPath);
            }
        }

        static Mesh WorkingMesh(MeshEntry e) => e.repackedMesh ?? e.transferredMesh ?? e.originalMesh ?? e.fbxMesh;

        /// <summary>
        /// The entries of one file's save, each a copy with its result as its mesh. The group has decided what is saved: a
        /// mesh in it for the result it holds, though not ticked, is written like the others.
        /// </summary>
        internal static List<MeshEntry> SavedCopies(IEnumerable<(MeshEntry entry, Mesh resultMesh)> group) => group.Select(p =>
        {
            var copy = p.entry.PreviewCopy(p.resultMesh);
            copy.include = true;
            return copy;
        }).ToList();

        // After a source re-save the working copies are in the file, and the refresh that
        // follows drops the entries holding them: give the renderers their baseline meshes
        // back and free the copies instead of leaking them. A scene edit is a baseline, not a
        // copy: it goes only when this save wrote its geometry (MarkSceneEditsSaved).
        internal void ReleaseWorkingMeshes() => ReleaseWorkingMeshes(new ImportedMeshes());

        void ReleaseWorkingMeshes(ImportedMeshes meshes)
        {
            if (ctx?.MeshEntries == null) return;
            foreach (var e in ctx.MeshEntries) ReleaseWorkingCopies(e);
            ReleaseSavedSceneEdits(meshes);
        }

        static void ReleaseWorkingCopies(MeshEntry e)
        {
            // The import the save recreated took the entry's baseline with it: a working copy
            // on the renderer that the registry knows still names what it is released to.
            var baseline = e.Baseline;
            if (baseline == null) baseline = SceneEditRegistry.BaselineBehindWorkingCopy(e);
            var copies = new[] { e.transferredMesh, e.repackedMesh,
                e.originalMesh != e.fbxMesh && e.originalMesh != e.sceneEditMesh ? e.originalMesh : null };
            foreach (var copy in copies)
            {
                if (copy == null || EditorUtility.IsPersistent(copy)) continue;
                if (e.meshFilter != null && baseline != null && e.meshFilter.sharedMesh == copy) e.meshFilter.sharedMesh = baseline;
                UnityEngine.Object.DestroyImmediate(copy);
            }
            e.transferredMesh = e.repackedMesh = null;
        }

        // The scene edits a save wrote into their file go the way of every saved working copy:
        // every renderer showing the edit takes the file's mesh and the edit is destroyed, both
        // through Undo like the edit itself; the registry keeps the edit's links to the written
        // mesh, so an Undo of the save brings the edit back as what it was. An edit whose written
        // mesh cannot be found stays, and says so.
        void ReleaseSavedSceneEdits(ImportedMeshes meshes)
        {
            var showing = LodGroupUtility.FiltersShowing(new HashSet<Mesh>(savedSceneEdits.Select(saved => saved.entry.sceneEditMesh).Where(edit => edit != null)));
            foreach (var (entry, fbxPath, meshName, localId) in savedSceneEdits)
            {
                var edit = entry.sceneEditMesh;
                // The import may have recreated the sub-asset: find it again by its identity.
                var fresh = entry.fbxMesh != null ? entry.fbxMesh : meshes.Find(fbxPath, localId, meshName);
                if (fresh == null)
                {
                    UvtLog.Warn($"[FBX Export] '{meshName}' was not found in '{fbxPath}' after the save; the scene keeps its edited mesh.");
                    continue;
                }
                if (edit != null)
                {
                    // Every renderer showing the edit takes the file's mesh (a duplicated object
                    // shares it), each with its link for the Undo of the save; then the edit goes.
                    foreach (var filter in showing.TryGetValue(edit, out var filters) ? filters : new List<MeshFilter>())
                    {
                        if (filter.sharedMesh != edit) continue;
                        Undo.RecordObject(filter, SaveFbxTitle);
                        filter.sharedMesh = fresh;
                        if (PrefabUtility.IsPartOfPrefabInstance(filter))
                            PrefabUtility.RecordPrefabInstancePropertyModifications(filter);
                        SceneEditRegistry.Register(filter, fresh, edit);
                    }
                    SceneEditRegistry.Register(entry.meshFilter, fresh, edit);
                }
                entry.sceneEditMesh = null;
                if (entry.originalMesh == edit || entry.originalMesh == null) entry.originalMesh = fresh;
                entry.fbxMesh = fresh;
                if (edit != null && !EditorUtility.IsPersistent(edit)) Undo.DestroyObjectImmediate(edit);
            }
            savedSceneEdits.Clear();
        }

        // A scene edit kept through a save (its faces were not written) takes the channels the
        // save wrote, from the result they were taken from, while the result still has the edit's
        // vertices: otherwise the renderer would show, and the next save write, the channels the
        // save has just replaced. A result with other vertices (a weld or a split ran) cannot be
        // mapped back and says so; the file has the channels, the edit keeps its own.
        internal static void SyncSceneEditChannels(MeshEntry e, Mesh written, FbxExportIntent intent, string label)
        {
            var edit = e?.sceneEditMesh;
            intent &= FbxExportIntent.AnyUv | FbxExportIntent.VertexColors | FbxExportIntent.Normals | FbxExportIntent.Tangents;
            if (edit == null || written == null || written == edit || intent == FbxExportIntent.None) return;
            if (!SameVertices(written, edit))
            {
                UvtLog.Warn($"[{label}] '{edit.name}': the scene edit keeps its vertex channels; the ones written were made for other vertices (the file has them). Save the FBX document to write the edited faces with them.");
                return;
            }
            Undo.RecordObject(edit, label);
            for (int channel = 0; channel < 8; ++channel)
            {
                if (!intent.IncludesUv(channel)) continue;
                if (written.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord0 + channel)) FbxExport.OverwriteUvChannel(edit, written, channel);
                else edit.SetUVs(channel, new List<Vector2>());
            }
            if ((intent & FbxExportIntent.VertexColors) != 0) VertexChannels.SetColors(edit, written.colors);
            if ((intent & FbxExportIntent.Normals) != 0) edit.normals = written.normals;
            if ((intent & FbxExportIntent.Tangents) != 0) edit.tangents = written.tangents;
            VertexChannels.RaiseChanged(edit);
        }

        static bool SameVertices(Mesh a, Mesh b) => a.vertexCount == b.vertexCount && a.vertices.SequenceEqual(b.vertices);

        // How an edit's vertices differ from those a save wrote the channels for.
        static string VerticesAgainst(Mesh edit, Mesh result) => edit.vertexCount == result.vertexCount
            ? $"the same {edit.vertexCount} vertices as the channels were written for, in another order or place"
            : $"{edit.vertexCount}; the channels were written for {result.vertexCount}";

        static FbxExportIntent UvIntent(int channel) => (uint)channel > 7u ? FbxExportIntent.None : (FbxExportIntent)(1 << channel);

        // The entry's file reference, found again through its scene edit's link when a reimport the
        // entry has not been refreshed for recreated the imported mesh.
        static Mesh ImportOf(MeshEntry entry)
        {
            if (entry.fbxMesh == null && entry.sceneEditMesh != null
                && SceneEditRegistry.TryGetImported(entry.meshFilter, entry.sceneEditMesh, out var imported))
                entry.fbxMesh = imported;
            return entry.fbxMesh;
        }

        string ResolveFbxPath()
            => !string.IsNullOrEmpty(ctx.SourceFbxPath) ? ctx.SourceFbxPath
             : FbxExport.ResolveSourceFbxPath(ctx.MeshEntries, null, null);

        // ExportFbx with intent. Narrow intent (no Hierarchy and no LodGroup bits)
        // delegates per group to the isolated channel re-save (atomic write, nothing but the
        // intended channels touched; Materials or Collision in it is refused). The hub's All edits the FBX document
        // (channels plus generated LODs, sidecar collision and edited faces as nodes next to
        // their source). Other wide intents (Hierarchy or LodGroup named by a caller outside the package:
        // no tab passes them, LOD Setup saves with All) are the LOD-rebuild pipeline: mesh replacement by name, new LOD children, stale-
        // child pruning, hierarchy normalisation, collision injection from the sidecar.
        // The mechanics live in FbxExport; the policy — dialogs, backups, importer lock,
        // sidecar storage, relink, what to refresh — stays here.
        bool ExportFbx(bool overwriteSource, FbxExportIntent intent, IDisposable scope = null)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (intent == FbxExportIntent.None)
            {
                UvtLog.Warn("[FBX Export] ExportFbx called with FbxExportIntent.None — nothing to write.");
                return false;
            }
            if (ctx?.MeshEntries == null || ctx.MeshEntries.Count == 0)
            {
                UvtLog.Error("[FBX Export] No meshes loaded.");
                return false;
            }

            // Restore any active preview (checker, AO, shell colors) before export
            // so that original materials are captured, not preview materials.
            RestoreAllPreviews();

            // The source FBX: the entries' own, else the LODGroup's prefab source, else
            // the path cached at Refresh. Generated LODs (.asset paths) export into it.
            if (intent == FbxExportIntent.All)
                foreach (var entry in ctx.MeshEntries)
                    if (entry != null) ImportOf(entry);
            string sourceFbxFile = FbxExport.ResolveSourceFbxPath(ctx.MeshEntries, ctx.LodGroup, ctx.SourceFbxPath);
            var fbxGroups = FbxExport.GroupByFbx(ctx.MeshEntries, GetResultMesh, sourceFbxFile);
            if (fbxGroups.Count == 0) { UvtLog.Error("[FBX Export] No processed meshes to export."); return false; }
            // The full save takes only the files it would change: one with nothing to write is neither asked about nor queued.
            // Read as a job of its own when the save is one (the meshes one a step), the save going on after it.
            if (intent == FbxExportIntent.All && scope != null && !SavesInline)
                return CheckThenSave(fbxGroups, overwriteSource, scope);
            // What the full save found it would change in each file, for this save's questions only.
            var fileChanges = new Dictionary<string, FbxSaveChanges.Found>(StringComparer.OrdinalIgnoreCase);
            if (intent == FbxExportIntent.All && LeaveOutUnchangedFiles(fbxGroups, fileChanges) == 0) return SaveNoFile(overwriteSource, scope);
            return SaveGroups(fbxGroups, overwriteSource, intent, scope, fileChanges);
#else
            return false;
#endif
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        // The full save's look at which files it would change, as a job: the meshes read a step each while the editor
        // draws, Cancel clickable. Then, in the editor's next update (one job at a time), the Overwrite question and the
        // save's own job. The previews stay parked throughout: the scope goes to the save or is given back here.
        bool CheckThenSave(Dictionary<string, List<(MeshEntry entry, Mesh resultMesh)>> fbxGroups, bool overwriteSource, IDisposable scope)
        {
            var fileChanges = new Dictionary<string, FbxSaveChanges.Found>(StringComparer.OrdinalIgnoreCase);
            var job = new UiJob(SaveFbxTitle).InSlices("Checking what to save", () => LeaveOutUnchangedFilesSteps(fbxGroups, fileChanges, sliced: true));
            job.Then((outcome, error) =>
            {
                saveJob = null;
                if (outcome != UiJobOutcome.Done)
                {
                    if (outcome == UiJobOutcome.Failed) UvtLog.Error($"[FBX Export] Save stopped while checking the files: {error?.Message}. Nothing was written.");
                    else UvtLog.Info("[FBX Export] Save cancelled before any file was written.");
                    scope.Dispose();
                    return;
                }
                // The save is a job of its own, started once this one is over; meanwhile it counts as in flight.
                continuing = true;
                int stops = stopsAsked;
                UiLater.Run(() =>
                {
                    continuing = false;
                    bool handedOff = false;
                    try
                    {
                        if (stops != stopsAsked)
                            UvtLog.Info("[FBX Export] Save stopped before any file was written.");
                        else if (fbxGroups.Count == 0)
                            handedOff = SaveNoFile(overwriteSource, scope);
                        else if (ctx?.MeshEntries == null || fbxGroups.Values.Any(g => g.Any(p => p.entry == null || (p.resultMesh is Mesh m && m == null))))
                            UvtLog.Warn("[FBX Export] The model changed before the save could start; nothing was written.");
                        else
                            handedOff = SaveGroups(fbxGroups, overwriteSource, FbxExportIntent.All, scope, fileChanges);
                    }
                    finally { if (!handedOff) scope.Dispose(); }
                });
            });
            saveJob = job;
            if (job.Start()) return true;
            saveJob = null;
            // No job could start: the check and the save run here.
            fileChanges.Clear();
            if (LeaveOutUnchangedFiles(fbxGroups, fileChanges) == 0) return SaveNoFile(overwriteSource, scope);
            return SaveGroups(fbxGroups, overwriteSource, FbxExportIntent.All, scope, fileChanges);
        }

        // The full save of a model none of whose files holds an edit. LOD0's name may still wait for its file, left there by an
        // earlier save (a Cancel, an open scene that holds the model): the steps that follow a save's files write it.
        bool SaveNoFile(bool overwriteSource, IDisposable scope)
        {
            var names = overwriteSource && ctx?.LodGroup != null && lod0RenameGroup == ctx.LodGroup
                ? LodSourceRename.Find(ctx.LodGroup) : new List<LodSourceRename.Pending>();
            if (names.Count == 0)
            {
                UvtLog.Info("[FBX Export] Nothing to save: no file of the model holds an edit.");
                return false;
            }
            // The names are written into every file that waits for one, or into none.
            if (ToolExportPathChooser == null && FbxOverwritePrompt.Ask(FbxOverwritePrompt.Title, "LOD0's name (the node and its mesh)",
                    names.GroupBy(p => p.modelPath).Select(file => (file.Key, file.Count(), "named " + string.Join(", ", file.Select(p => p.change.name)))),
                    partial: false).Count == 0)
            {
                UvtLog.Info("[FBX Export] Save cancelled: no file overwritten.");
                return false;
            }
            BeginSourceSaves();
            sceneReloadPending = true;
            return RunSaves(SaveFbxTitle, Array.Empty<string>(), _ => false, (_, __) => EndSourceSaves(), scope, following: FollowWrittenFilesSteps);
        }
#endif

        // fileChanges: what the full save's check found it would change in each file, for the overwrite question and the
        // names of new files; null for none.
        bool SaveGroups(Dictionary<string, List<(MeshEntry entry, Mesh resultMesh)>> fbxGroups, bool overwriteSource, FbxExportIntent intent, IDisposable scope,
            IReadOnlyDictionary<string, FbxSaveChanges.Found> fileChanges = null)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            // One question for every file this save would overwrite, before anything is written.
            if (overwriteSource)
            {
                approvedOverwrites = AskOverwrites(fbxGroups, intent, fileChanges: fileChanges);
                if (approvedOverwrites != null && approvedOverwrites.Count == 0)
                {
                    approvedOverwrites = null;
                    UvtLog.Info("[FBX Export] Save cancelled: no file overwritten.");
                    return false;
                }
            }

            // Narrow-intent fast path: no hierarchy / LOD-chain mutation asked for, so
            // every group goes through the safe core. This is the path UV2 transfer, UV
            // pack and vertex color baking take — node names, transforms, materials and
            // untouched per-vertex channels stay as they are in the FBX document.
            if ((intent & (FbxExportIntent.Hierarchy | FbxExportIntent.LodGroup)) == 0)
                return ExportNarrowIntentGroups(fbxGroups, intent, overwriteSource, scope);

            // "Save everything" (the hub's Overwrite / Export New FBX): changed UV sets and
            // vertex colours, generated LODs, sidecar collision and edited faces all go into the
            // FBX document itself (FbxChannelWrite + FbxStructureWrite). A rebuild through
            // Unity's FBX Exporter runs only when that is refused and the user picks it.
            if (intent == FbxExportIntent.All)
                return ExportDocumentGroups(fbxGroups, overwriteSource, scope, fileChanges);

            bool allGroupsSucceeded = true;
            var batch = new HierarchyExportBatch();
            try
            {
                foreach (var kv in fbxGroups)
                    if (!ExportHierarchyGroup(kv.Key, kv.Value, overwriteSource, batch)) allGroupsSucceeded = false;
            }
            finally { approvedOverwrites = null; }

            FinishHierarchyExports(batch, overwriteSource, allGroupsSucceeded);
            return false;
#else
            return false;
#endif
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        internal Action<string, ImportAssetOptions> DocumentImporter = AssetDatabase.ImportAsset;

        // Only retry the import of an already written Weld after its import failed. The
        // next write can legitimately join zero additional points in that file.
        readonly Dictionary<string, HashSet<string>> weldsAwaitingImport =
            new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        // Drops the files the full save would leave as they are: no channel edit read as the write reads it (without the
        // lightmap UV baseline, which only takes edits away), no structure change, no weld import to retry. Each is named
        // in the log. What each file left would change is noted in fileChanges for the overwrite question and the
        // name of a new file. Answers the files left.
        int LeaveOutUnchangedFiles(Dictionary<string, List<(MeshEntry entry, Mesh resultMesh)>> fbxGroups, Dictionary<string, FbxSaveChanges.Found> fileChanges)
        {
            UiJob.RunToEnd(LeaveOutUnchangedFilesSteps(fbxGroups, fileChanges, sliced: false));
            return fbxGroups.Count;
        }

        // LeaveOutUnchangedFiles in steps: a file's faces compared on a worker (in a job's steps, sliced), its plan in one
        // step, its meshes one a step after it (the share of the files looked at is each step's answer). The files are
        // taken out of fbxGroups at the end.
        IEnumerator<float> LeaveOutUnchangedFilesSteps(Dictionary<string, List<(MeshEntry entry, Mesh resultMesh)>> fbxGroups,
            Dictionary<string, FbxSaveChanges.Found> fileChanges, bool sliced)
        {
            var unchanged = new List<string>();
            var files = fbxGroups.ToList();
            for (int f = 0; f < files.Count; f++)
            {
                var kv = files[f];
                if (weldsAwaitingImport.ContainsKey(kv.Key)) { fileChanges[kv.Key] = new FbxSaveChanges.Found("weld re-import", AnyChange); continue; }
                if (f > 0) yield return (float)f / files.Count;
                var faces = new FbxStructureWrite.FaceCheck();
                if (sliced)
                    using (var check = faces.Steps(kv.Key, kv.Value, withEdits: false))
                        while (check.MoveNext()) yield return (f + 0.1f * check.Current) / files.Count;
                using (var users = FbxNodeRename.InSave.ReadAhead(kv.Key, kv.Value.Select(p => p.entry).ToList(), (float)f / files.Count))
                {
                    bool read = true;
                    while (read)
                    {
                        try { read = users.MoveNext(); }
                        // A project file that cannot be read stops this file's plan below, as it would without the reading
                        // ahead; the other files are looked at all the same.
                        catch (Exception ex) when (!(ex is OperationCanceledException))
                        {
                            UvtLog.Verbose($"[FBX Export] '{kv.Key}': the project's files were not read ahead: {ex.Message}");
                            read = false;
                        }
                        if (read) yield return users.Current;
                    }
                }
                List<MeshEntry> entries;
                bool structure, lods, collision;
                string structureWords;
                ICollection<string> wholeMeshes;
                try
                {
                    using var plan = FbxStructureWrite.Plan(kv.Key, kv.Value, ctx.SourceLodIndex, faces);
                    structure = !plan.IsEmpty;
                    lods = plan.lods.Count > 0;
                    collision = plan.collisions.Count > 0;
                    structureWords = structure ? FbxSaveChanges.Of(plan, FbxExportIntent.None) : null;
                    // The channel step leaves out the meshes the structure step writes whole.
                    wholeMeshes = structure ? plan.WholeMeshNames() : null;
                    entries = SavedCopies(kv.Value);
                }
                // A file that cannot be read here goes on to the save, which reports why.
                catch (Exception) { continue; }
                yield return (f + 0.1f) / files.Count;
                bool may = true;
                var written = FbxExportIntent.None;
                using (var read = FbxChannelWrite.MayWriteChannelsSteps(kv.Key, entries, FbxChannelWrite.Supported, m => may = m, wholeMeshes,
                           w => written = w))
                {
                    while (true)
                    {
                        try { if (!read.MoveNext()) break; }
                        catch (Exception) { may = true; break; }
                        yield return (f + 0.1f + 0.9f * read.Current) / files.Count;
                    }
                }
                if (!may && !structure) { unchanged.Add(kv.Key); continue; }
                // Kept with no words: the check could not tell which channels (the meshes not read here), not that none change.
                fileChanges[kv.Key] = new FbxSaveChanges.Found(FbxSaveChanges.Join(FbxSaveChanges.Channels(written), structureWords) ?? FbxSaveChanges.Unread,
                    NewFileSuffix(written, lods, collision));
            }
            foreach (string path in unchanged) fbxGroups.Remove(path);
            if (unchanged.Count > 0)
                UvtLog.Info($"[FBX Export] {unchanged.Count} file(s) with nothing to save left out of the save: " +
                    string.Join(", ", unchanged.Take(8).Select(System.IO.Path.GetFileName)) + (unchanged.Count > 8 ? ", …" : "") + ".");
        }

        // The hub's full save, one FBX at a time, through the document edit. As a job, one file a step.
        bool ExportDocumentGroups(Dictionary<string, List<(MeshEntry entry, Mesh resultMesh)>> fbxGroups, bool overwriteSource, IDisposable scope,
            IReadOnlyDictionary<string, FbxSaveChanges.Found> fileChanges)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            // A rebuild picked for a refused file finishes after the loop, like the document saves.
            var rebuilds = new HierarchyExportBatch();
            BeginSourceSaves();
            var chosen = new List<(string source, string output, List<(MeshEntry entry, Mesh resultMesh)> group)>();
            try
            {
                // Every path is chosen before the first write: the save never waits on a path or overwrite dialog
                // (only a file the structure write refuses asks Rebuild FBX? in its own step, which holds the job
                // while it is open). Two files never get one path.
                var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in fbxGroups)
                {
                    string suffix = fileChanges != null && fileChanges.TryGetValue(kv.Key, out var found) ? found.suffix : AnyChange;
                    if (TryChooseNarrowExportPath(kv.Key, FbxExportIntent.All, overwriteSource, out string outputFbxPath, taken, suffix))
                        chosen.Add((kv.Key, outputFbxPath, kv.Value));
                    else MarkUnsaved(kv.Value);
                }
            }
            catch { approvedOverwrites = null; EndSourceSaves(); throw; }
            clock.Restart();

            int upToDate = 0;
            // One file in steps: the meshes read, the FBX loaded on a worker, the edit, the trial imports, then the save
            // and its import in the last step; Cancel between two steps leaves the file as it was.
            IEnumerator<float> SaveFile(int i, Action<bool> done, bool sliced, ModelImportBatch batch = null)
            {
                if (InputsGone(chosen[i].source, chosen[i].group)) { done(false); yield break; }
                // Between two steps before the file is written the write itself looks again (SaveDocumentGroup): past the
                // write, the save releases the working copies it wrote, and nothing it has left to do reads them.
                using var steps = SaveDocumentGroup(chosen[i].source, chosen[i].group, chosen[i].output, overwriteSource, rebuilds, outcome =>
                {
                    if (outcome == FbxWriteOutcome.Unchanged) upToDate++;
                    done(outcome != FbxWriteOutcome.NotWritten);
                }, sliced, batch);
                while (steps.MoveNext()) yield return steps.Current;
            }
            return RunSaves(SaveFbxTitle, chosen.Select(c => c.source).ToList(),
                i =>
                {
                    bool ok = false;
                    UiJob.RunToEnd(SaveFile(i, r => ok = r, sliced: false));
                    return ok;
                },
                (okCount, reached) =>
                {
                    // A rebuild of a refused file overwrites the file the user picked: it asks nothing more.
                    approvedOverwrites = null;
                    for (int i = reached; i < chosen.Count; i++) MarkUnsaved(chosen[i].group);
                    EndSourceSaves();
                    // Files skipped, failed or not reached keep their results: the whole-context cleanup of a fully
                    // successful rebuild (generated LODs cleared, the view switched) runs only when every file was written.
                    bool everyFile = okCount == chosen.Count && chosen.Count == fbxGroups.Count;
                    try { if (rebuilds.Groups > 0) FinishHierarchyExports(rebuilds, overwriteSource, rebuilds.AllSucceeded && everyFile); }
                    // An error on the way may have left one that nothing follows any more.
                    finally { foreach (var slots in rebuilds.SlotsByFbx.Values) slots.Release(); }
                    UvtLog.Info($"[FBX Export] FBX document save: {SavedWords(okCount, upToDate, fbxGroups.Count)} in {clock.Elapsed.TotalSeconds:F1} s (the Overwrite dialog's wait not counted; a rebuild's dialogs are).");
                }, scope, (i, done, batch) => SaveFile(i, done, sliced: true, batch), FollowWrittenFilesSteps);
        }

        /// <summary>
        /// The hub's full save (Overwrite FBX: channels, generated LODs, sidecar collision, edited faces) of every file of
        /// the context's model, in steps of the caller's job: no question is asked and no job of its own is started, the
        /// files are written where <see cref="ToolExportPathChooser"/> puts them (a batch puts them over their sources).
        /// <paramref name="sliced"/>: the steps are a job's (the FBX read on a worker, the editor drawing meanwhile); else they
        /// run in the call that drains them. A file the document edit refuses is not rebuilt: it is left as it was, the
        /// reason in the Console. <paramref name="done"/> hears the files written; it is not called when the steps are
        /// stopped first, and a file not reached is then as it was.
        /// </summary>
        internal IEnumerator<float> SaveModelSteps(bool sliced, Action<IReadOnlyList<string>> done)
        {
            var written = new List<string>();
            if (ctx?.MeshEntries == null || ctx.MeshEntries.Count == 0 || ToolExportPathChooser == null)
            {
                if (ToolExportPathChooser == null) UvtLog.Warn("[FBX Export] A save in steps needs the paths chosen by the caller; nothing was written.");
                done(written);
                yield break;
            }
            RestoreAllPreviews();
            foreach (var entry in ctx.MeshEntries)
                if (entry != null) ImportOf(entry);
            string sourceFbxFile = FbxExport.ResolveSourceFbxPath(ctx.MeshEntries, ctx.LodGroup, ctx.SourceFbxPath);
            var fbxGroups = FbxExport.GroupByFbx(ctx.MeshEntries, GetResultMesh, sourceFbxFile);
            using (var check = LeaveOutUnchangedFilesSteps(fbxGroups, new Dictionary<string, FbxSaveChanges.Found>(StringComparer.OrdinalIgnoreCase), sliced))
                while (check.MoveNext())
                    if (sliced) yield return .2f * check.Current;
            if (fbxGroups.Count == 0)
            {
                UvtLog.Info("[FBX Export] Nothing to save: no file of the model holds an edit.");
                done(written);
                yield break;
            }
            var chosen = new List<(string source, string output, List<(MeshEntry entry, Mesh resultMesh)> group)>();
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in fbxGroups)
                if (TryChooseNarrowExportPath(kv.Key, FbxExportIntent.All, true, out string output, taken)) chosen.Add((kv.Key, output, kv.Value));
            var rebuilds = new HierarchyExportBatch();
            var ended = new bool[chosen.Count];
            var savedFiles = new bool[chosen.Count];
            asksNothing = true;
            BeginSourceSaves();
            using var pastWrites = new CancelHoldSlot();
            try
            {
                // Every file written first, then imported together, then each relinked (SaveTogetherSteps).
                IEnumerator<float> File(int i, ModelImportBatch batch)
                {
                    var (source, output, group) = chosen[i];
                    if (InputsGone(source, group)) return null;
                    return SaveDocumentGroup(source, group, output, true, rebuilds, outcome => savedFiles[i] = outcome != FbxWriteOutcome.NotWritten, sliced, batch);
                }
                using (var steps = SaveTogetherSteps(chosen.Count, File, s => s.MoveNext(), i => ended[i] = true, pastWrites))
                    while (steps.MoveNext())
                        if (sliced) yield return .2f + .8f * Mathf.Clamp01(steps.Current);
                if (sliced && Reached(ended) == chosen.Count)
                {
                    pastWrites.Take();
                    using var follow = FollowWrittenFilesSteps();
                    while (follow.MoveNext()) yield return 1f;
                }
            }
            finally
            {
                for (int i = Reached(ended); i < chosen.Count; i++) MarkUnsaved(chosen[i].group);
                try { EndSourceSaves(); }
                finally { asksNothing = false; }
            }
            for (int i = 0; i < chosen.Count; i++)
                if (savedFiles[i]) written.Add(chosen[i].source);
            done(written);
        }

        // A save in a caller's steps (SaveModelSteps) asks nothing: a file the document edit refuses is left as it was, and
        // LOD0's name is written only when no open scene with unsaved changes holds the model (no prompt to save them).
        bool asksNothing;

        // How many of a save's files are saved, those that held it all before told apart: ok counts both.
        static string SavedWords(int ok, int upToDate, int count)
            => $"{ok - upToDate}/{count} file(s) written" + (upToDate > 0 ? $", {upToDate} already up to date" : "");

        // One file of the hub's full save, in steps (FbxChannelWrite.WriteSteps); done hears what it came to (Written,
        // Unchanged: the file held it all before, or NotWritten: its edits stay unsaved), and
        // is not called when the steps are stopped before their end (the file untouched, its edits left unsaved). Each
        // phase's seconds go to the log when the file is done (the write's own phases come in under it), the line saying
        // whether it was written.
        IEnumerator<float> SaveDocumentGroup(string sourceFbxPath, List<(MeshEntry entry, Mesh resultMesh)> group, string outputFbxPath,
            bool overwriteSource, HierarchyExportBatch rebuilds, Action<FbxWriteOutcome> done, bool sliced, ModelImportBatch batch = null)
        {
            using var phases = FbxSavePhases.Begin(string.IsNullOrEmpty(outputFbxPath) ? sourceFbxPath : outputFbxPath);
            var outcome = FbxWriteOutcome.NotWritten;
            bool over = false;
            using (var steps = SaveDocumentGroupTimed(sourceFbxPath, group, outputFbxPath, overwriteSource, rebuilds,
                r => { outcome = r; over = true; }, sliced, batch))
                while (steps.MoveNext()) yield return steps.Current;
            if (!over) yield break;
            if (outcome == FbxWriteOutcome.Written) FbxSavePhases.Written();
            done(outcome);
        }

        IEnumerator<float> SaveDocumentGroupTimed(string sourceFbxPath, List<(MeshEntry entry, Mesh resultMesh)> group, string outputFbxPath,
            bool overwriteSource, HierarchyExportBatch rebuilds, Action<FbxWriteOutcome> done, bool sliced, ModelImportBatch batch)
        {
            var kv = new KeyValuePair<string, List<(MeshEntry entry, Mesh resultMesh)>>(sourceFbxPath, group);
            var faces = new FbxStructureWrite.FaceCheck();
            if (sliced)
            {
                using (var check = faces.Steps(sourceFbxPath, kv.Value, withEdits: true))
                    while (check.MoveNext()) yield return 0.02f * check.Current;
                FbxSavePhases.Mark("faces");
                using (var users = FbxNodeRename.InSave.ReadAhead(sourceFbxPath, kv.Value.Select(p => p.entry).ToList(), 0.02f))
                    while (users.MoveNext()) yield return users.Current;
                FbxSavePhases.Mark("project files");
                if (InputsGone(sourceFbxPath, kv.Value)) yield break;
            }
            // The plan reads renderer materials: previews (checker, AO, shells) must be off.
            RestoreAllPreviews();
            FbxSavePhases.Mark("previews off");
            using var plan = FbxStructureWrite.Plan(sourceFbxPath, kv.Value, ctx.SourceLodIndex, faces);
            FbxSavePhases.Mark("plan");
            // The plan and the reads after it (sidecar, users of the model) in steps of their own: nothing is changed yet,
            // so a stop here leaves the save as if it never began.
            if (sliced) yield return 0.02f;
            if (InputsGone(sourceFbxPath, kv.Value)) yield break;
            bool isVariant = !string.IsNullOrEmpty(outputFbxPath)
                && !string.Equals(outputFbxPath, sourceFbxPath, StringComparison.OrdinalIgnoreCase);
            // A source node the write renames (its generated levels group with it): the project's files that may use
            // the model are read on a worker now, for the rebind after the import.
            if (!isVariant && plan.nodeRenames != null && plan.refusals.Count == 0)
            {
                using (var read = plan.nodeRenames.ReadSteps(sliced, 0.02f))
                    while (read.MoveNext()) yield return read.Current;
                FbxSavePhases.Mark("project files");
                if (InputsGone(sourceFbxPath, kv.Value)) yield break;
            }
            // The objects beyond this model that show meshes a split or a merge takes out of the
            // file (other scenes' objects, prefab assets): read before the write, bound after it.
            using var consumers = isVariant ? null : StructureConsumers(sourceFbxPath, plan);
            if (consumers != null)
            {
                using (var read = consumers.Scanning(RestoreAllPreviews))
                    while (read.MoveNext())
                    {
                        if (!sliced) continue;
                        yield return 0.02f;
                        if (InputsGone(sourceFbxPath, kv.Value)) yield break;
                    }
                plan.refusals.AddRange(consumers.Refusals);
            }
            FbxSavePhases.Mark("users of the model");
            using var slots = isVariant ? null : MaterialSlotConsumers.Capture(sourceFbxPath, kv.Value.Select(p => p.entry), plan, ctx.MeshEntries);
            if (slots != null && slots.keepsQuads)
            {
                using (var read = slots.FaceSteps())
                    while (read.MoveNext())
                        if (sliced) yield return 0.02f;
                FbxSavePhases.Mark("material slots");
                if (InputsGone(sourceFbxPath, kv.Value)) yield break;
            }
            var entries = SavedCopies(kv.Value);
            RestoreAllPreviews();
            // The source's persistent sidecar, or a variant's written into the project that
            // may already have one of its own.
            string sidecarFbx = SidecarFbxPath(sourceFbxPath, outputFbxPath, isVariant);
            SidecarSync sidecar = null;
            if (sidecarFbx != null)
            {
                using (var steps = SidecarSyncSteps(sidecarFbx, kv.Value, made => sidecar = made))
                    while (steps.MoveNext())
                    {
                        if (!sliced) continue;
                        yield return 0.02f;
                        if (InputsGone(sourceFbxPath, kv.Value)) yield break;
                    }
                FbxSavePhases.Mark("sidecar entries");
            }
            // The sidecar's entries (the source's, or the variant's own) take the names the renamed nodes give their
            // meshes in the written file.
            if (sidecar != null && plan.nodeRenames != null) RenameSidecarSync(sidecar, plan.nodeRenames.MeshNames);
            if (!isVariant) NoteImports(sourceFbxPath, plan.nodeRenames?.MeshNames);
            // Reimport may replace the Unity objects. Capture every Weld target's identity first.
            weldsAwaitingImport.TryGetValue(sourceFbxPath, out var retry);
            var reshaped = new HashSet<MeshEntry>(kv.Value.Select(p => p.entry)
                .Where(e => e.fbxMesh != null && plan.reshaped.Any(r => r.name == e.fbxMesh.name)));
            var welds = new Dictionary<MeshEntry, (string name, long id, Mesh result)>();
            // A source node the save renames to _LOD0 gives its mesh the new name on import: the identities
            // looked up after it take that name.
            var renamedMeshes = isVariant ? null : plan.nodeRenames?.MeshNames;
            foreach (var (entry, result) in kv.Value)
            {
                var source = entry.fbxMesh;
                if (source == null || source == result || reshaped.Contains(entry)) continue;
                bool planned = plan.joins.Contains(source.name) && result.vertexCount < source.vertexCount;
                if (!planned && !(retry?.Contains(source.name) == true && HoldsWorkingCopy(entry))) continue;
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(source, out string _, out long id);
                welds.Add(entry, (ImportedName(renamedMeshes, source.name), id, result));
            }
            // Only an edit whose mesh the channel step writes: a name the structure step writes
            // whole (a generated LOD may take it) keeps its channels out of the file.
            var whole = plan.WholeMeshNames();
            var superseded = new HashSet<MeshEntry>(kv.Value.Where(p => !reshaped.Contains(p.entry) && !welds.ContainsKey(p.entry)
                    && SaveSupersedesEdit(p.entry, p.resultMesh, faces) && !whole.Contains(p.entry.fbxMesh.name))
                .Select(p => p.entry));
            // Read before the write: its import replaces the file meshes these compare with.
            // A variant never reports a released edit.
            // What the warning says of each is worded now too: after the write the result is no longer the save's to read.
            var editsLosingVertices = (isVariant ? Enumerable.Empty<MeshEntry>() : superseded.Where(EditChangesFileVertices))
                .ToDictionary(e => e, e => VerticesAgainst(e.sceneEditMesh, kv.Value.First(p => p.entry == e).resultMesh));
            if (!isVariant) MarkSceneEditsSaved(sourceFbxPath, reshaped.Concat(superseded), _ => true);
            if (renamedMeshes != null && renamedMeshes.Count > 0)
                for (int i = 0; i < savedSceneEdits.Count; i++)
                {
                    var saved = savedSceneEdits[i];
                    if (string.Equals(saved.fbxPath, sourceFbxPath, StringComparison.OrdinalIgnoreCase))
                        savedSceneEdits[i] = (saved.entry, saved.fbxPath, ImportedName(renamedMeshes, saved.meshName), saved.localId);
                }

            var report = !isVariant && welds.Count > 0 ? new FbxChannelWrite.WeldWriteReport { importAsset = DocumentImporter } : null;
            bool retriedImport = false;
            bool written = false, writtenOnly = false, upToDate = false;
            // The write in its steps. Stopped before its end (Cancel, the inputs released), the file is as it was:
            // the edits stay unsaved, as after a write that did not happen.
            var run = new FbxChannelWrite.WriteRun();
            Exception failure = null;
            bool settled = false;
            // Once the file is written (the write holds Cancel from there), Cancel waits for this save's last step too:
            // the sidecar, the welds and the scene edits follow the written file in steps of their own.
            using var pastWrite = new CancelHoldSlot();
            try
            {
                using var steps = FbxChannelWrite.WriteSteps(sourceFbxPath, entries, FbxChannelWrite.Supported, outputFbxPath,
                    isVariant ? null : ctx?.LodGroup, plan, null, false, report, run, sliced, batch);
                while (true)
                {
                    bool more;
                    if (!run.written && consumers != null)
                    {
                        using var changed = consumers.ReadingChanged(RestoreAllPreviews);
                        while (MoreToRead(changed, ref failure)) yield return steps.Current;
                        if (failure != null) break;
                        if (InputsGone(sourceFbxPath, kv.Value)) yield break;
                    }
                    try
                    {
                        if (!run.written && consumers?.RefusedNow is string why) throw new FbxStructureRefusalException(why);
                        more = steps.MoveNext();
                        if (run.written) consumers?.Dispose();
                    }
                    catch (Exception ex) { failure = ex; break; }
                    if (!more) break;
                    if (sliced && UiJob.Current is { CancelHeld: true }) pastWrite.Take();
                    yield return steps.Current;
                    // Until the file is written, something else between two steps (a reset of the working copies, a tab's
                    // own cleanup) may release the meshes the write reads: it stops, the file as it was. Once written, the
                    // file no longer reads them, and this save's own steps that follow release them (a finished Weld).
                    if (!run.written && InputsGone(sourceFbxPath, kv.Value)) yield break;
                }
                settled = true;
            }
            finally
            {
                if (!settled)
                {
                    UnmarkSceneEditsSaved(sourceFbxPath);
                    MarkUnsaved(kv.Value);
                }
            }
            // A working mesh whose faces are not the file's is refused like a structure the document cannot take: the
            // rebuild is offered for it, as for any refusal, instead of an error.
            string refusalMessage = null;
            if (failure is FbxStructureRefusalException refusal) refusalMessage = refusal.Message;
            else if (failure is FbxChannelWrite.CornerPairingException pairing && pairing.geometryDiffers) refusalMessage = pairing.Message;
            if (refusalMessage != null)
            {
                UnmarkSceneEditsSaved(sourceFbxPath);
                bool rebuilt = false;
                using (var steps = ExportAfterRefusalSteps(sourceFbxPath, kv.Value, entries, outputFbxPath, overwriteSource, refusalMessage, rebuilds,
                    slots, r => rebuilt = r, sliced))
                    while (steps.MoveNext()) yield return steps.Current;
                written = rebuilt;
                if (!written) MarkUnsaved(kv.Value);
                done(written ? FbxWriteOutcome.Written : FbxWriteOutcome.NotWritten);
                yield break;
            }
            if (failure is FbxExport.PostCommitException postCommit)
            {
                // The file is written, its import and relink did not run: the sidecar takes
                // the written UVs now, the scene keeps its working copies for the save that
                // finishes the job.
                AfterPostCommitFailure(isVariant ? outputFbxPath : sourceFbxPath, postCommit, sidecar);
            }
            else if (failure != null)
            {
                UnmarkSceneEditsSaved(sourceFbxPath);
                UvtLog.Error($"[FBX Export] '{sourceFbxPath}' was not written: {failure.Message}");
                UvtLog.Verbose(failure.ToString());
                MarkUnsaved(kv.Value);
                done(FbxWriteOutcome.NotWritten);
                yield break;
            }
            else
            {
                var outcome = run.outcome;
                written = outcome == FbxWriteOutcome.Written;
                writtenOnly = outcome == FbxWriteOutcome.WrittenUnconfigured;
                // The file holds all of it already: the scene follows it as it follows a file just written.
                upToDate = outcome == FbxWriteOutcome.Unchanged;
                if (!isVariant && !written && !writtenOnly && retry != null && welds.Values.Any(w => retry.Contains(w.name)))
                {
                    UnmarkSceneEditsSaved(sourceFbxPath);
                    bool retryFailed = false;
                    try { DocumentImporter(sourceFbxPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport); }
                    catch (Exception ex)
                    {
                        UvtLog.Error($"[FBX Export] Retrying the import of '{sourceFbxPath}' failed: {ex.Message}. The scene keeps its working meshes.");
                        MarkUnsaved(kv.Value);
                        retryFailed = true;
                    }
                    if (retryFailed) { done(FbxWriteOutcome.NotWritten); yield break; }
                    retriedImport = true;
                }
            }
            if (pastWrite.Held) yield return .94f;
            // The objects with materials of their own follow the submeshes the file has now: after what is bound by the ones
            // they had (consumers), before the relink of the model.
            IEnumerator<float> OthersMaterials()
            {
                if (slots == null || !run.written && !retriedImport && !upToDate) yield break;
                using (var steps = MaterialSlotSteps(slots))
                    while (steps.MoveNext())
                        if (pastWrite.Held) yield return .985f;
                FbxSavePhases.Mark("material slots");
            }
            // Written without an import setting it needs: the edits stay unsaved, but the file
            // holds them, and its sidecar follows the file as after a failure past the
            // replacement. Outside the write's try: a sidecar that cannot be saved is its own error.
            if (writtenOnly)
            {
                if (report?.retryImport == true && report.joined.Values.Any(n => n > 0))
                {
                    retry ??= new HashSet<string>(StringComparer.Ordinal);
                    retry.UnionWith(report.joined.Where(pair => pair.Value > 0).Select(pair => pair.Key));
                    weldsAwaitingImport[sourceFbxPath] = retry;
                }
                ApplySidecarSync(sidecar);
            }
            if (!written && !upToDate && !retriedImport)
            {
                // An import setting could not be written, the file was: the next save finds its submeshes as they are now,
                // and would leave the objects a slot short.
                using (var steps = OthersMaterials()) while (steps.MoveNext()) yield return steps.Current;
                UnmarkSceneEditsSaved(sourceFbxPath);
                MarkUnsaved(kv.Value);
                done(FbxWriteOutcome.NotWritten);
                yield break;
            }
            var end = written ? FbxWriteOutcome.Written : upToDate ? FbxWriteOutcome.Unchanged : FbxWriteOutcome.NotWritten;
            if (written || upToDate) ApplySidecarSync(sidecar);
            if (isVariant) { done(end); yield break; }
            // What follows the written file into the scene, a piece a step: the sidecar, each weld, each entry.
            if (pastWrite.Held) yield return .95f;
            var keptEdits = new HashSet<Mesh>();
            foreach (var (entry, target) in welds)
            {
                if (!FinishWeld(sourceFbxPath, entry, target) && entry.sceneEditMesh != null)
                    keptEdits.Add(entry.sceneEditMesh);
                if (pastWrite.Held) yield return .96f;
            }
            // Duplicated renderers may still share the same scene-edit object.
            if (keptEdits.Count > 0) savedSceneEdits.RemoveAll(saved => keptEdits.Contains(saved.entry.sceneEditMesh));
            weldsAwaitingImport.Remove(sourceFbxPath);
            if (retriedImport)
            {
                if (kv.Value.Any(p => !welds.ContainsKey(p.entry) && HoldsWorkingCopy(p.entry))) workLeftUnsaved = true;
                using (var steps = OthersMaterials()) while (steps.MoveNext()) yield return steps.Current;
                AfterSourceSave();
                done(end);
                yield break;
            }
            foreach (var (entry, resultMesh) in kv.Value)
            {
                // An edit on the file's own vertices loses nothing: the file has its faces
                // and the written channels.
                if (superseded.Contains(entry) && !editsLosingVertices.ContainsKey(entry))
                    UvtLog.Verbose($"[FBX Export] '{entry.sceneEditMesh.name}': released; the file has its faces and the written channels.");
                else if (superseded.Contains(entry))
                    UvtLog.Warn($"[FBX Export] '{entry.sceneEditMesh.name}': the scene edit has the file's faces on other vertices " +
                        $"({editsLosingVertices[entry]}), so it cannot take them. " +
                        "The renderer shows the file's mesh now; the edit's vertex changes (such as removed unused vertices) are not in the file, and Undo brings the edit back.");
                else if (!reshaped.Contains(entry) && !welds.ContainsKey(entry)) SyncSceneEditChannels(entry, resultMesh, FbxChannelWrite.Supported, "FBX Export");
                if (pastWrite.Held) yield return .97f;
            }
            FbxSavePhases.Mark("scene edits");
            if (consumers != null)
                using (var binding = consumers.Applying())
                    while (binding.MoveNext())
                        if (pastWrite.Held) yield return .98f;
            using (var steps = OthersMaterials()) while (steps.MoveNext()) yield return steps.Current;
            if (plan.splits.Count > 0 || plan.merges.Count > 0) boundsPending = true;
            AfterSourceSave(plan.lods.Count > 0, plan.splits.Count > 0 ? sourceFbxPath : null);
            FbxSavePhases.Mark("relink");
            done(end);
        }

        // The import decides: a file whose points were joined before, or never apart, joins none
        // in this save and still holds the Weld.
        bool FinishWeld(string path, MeshEntry entry, (string name, long id, Mesh result) target)
        {
            var fresh = SceneEditRegistry.FindImported(path, target.id, target.name);
            if (fresh != null && fresh.name != target.name) fresh = SceneEditRegistry.FindImported(path, 0, target.name);
            if (fresh != null) entry.fbxMesh = fresh;
            if (!FbxStructureWrite.ImportKeepsWeld(fresh, target.result, out string why))
            {
                workLeftUnsaved = true;
                UvtLog.Warn($"[FBX Export] '{target.name}': the imported mesh does not confirm the complete Weld ({why}). Its working mesh stays unsaved.");
                return false;
            }
            // A sibling can still be unsaved, in which case the batch skips its global refresh.
            ReleaseWorkingCopies(entry);
            entry.originalMesh = entry.Baseline;
            if (entry.sceneEditMesh != null) savedSceneEdits.Add((entry, path, target.name, target.id));
            return true;
        }

        // A kept scene edit takes the written channels only while the result has its vertices. An
        // edit with the file's faces on other vertices (a cleanup that removed or merged vertices)
        // cannot: kept, it would show, and the next save write, the channels this save replaced.
        // The file has its faces and the written channels, so the save releases it as one it wrote.
        // An edit with the file's faces on the file's own vertices (Mesh Optimize only reorders the
        // triangles) and the file's normals and tangents holds nothing this save does not write:
        // kept, the scene save would set it aside as unsaved after every export, so the save
        // releases it too.
        internal static bool SaveSupersedesEdit(MeshEntry e, Mesh result, FbxStructureWrite.FaceCheck faces = null)
        {
            var edit = e?.sceneEditMesh;
            if (edit == null || e.fbxMesh == null || result == null || result == edit) return false;
            if (FbxStructureWrite.GeometryDiffers(e.fbxMesh, edit, faces)) return false;
            return !SameVertices(edit, result) || !EditChangesFileVertices(e) && !EditChangesFileShading(e);
        }

        // Whether an edit's normals or tangents differ from the file mesh's (Cleanup's Apply
        // Attributes): a channel the importer calculates is left out of the write, so the edit is
        // its only record and stays. A file mesh that cannot be read keeps the edit too.
        internal static bool EditChangesFileShading(MeshEntry e)
        {
            Mesh file = null;
            bool isCopy = false;
            try
            {
                file = MeshAccess.Readable(e.fbxMesh, out isCopy);
                if (file == null) return true;
                var edit = e.sceneEditMesh;
                return !SameShading(file, edit, UnityEngine.Rendering.VertexAttribute.Normal, m => m.normals)
                    || !SameShading(file, edit, UnityEngine.Rendering.VertexAttribute.Tangent, m => m.tangents);
            }
            catch (Exception ex)
            {
                UvtLog.Verbose($"[FBX Export] '{e.sceneEditMesh.name}': the file's shading could not be read ({ex.Message}).");
                return true;
            }
            finally { if (isCopy) UnityEngine.Object.DestroyImmediate(file); }
        }

        static bool SameShading<T>(Mesh a, Mesh b, UnityEngine.Rendering.VertexAttribute attribute, Func<Mesh, T[]> values)
        {
            bool has = a.HasVertexAttribute(attribute);
            if (has != b.HasVertexAttribute(attribute)) return false;
            return !has || values(a).SequenceEqual(values(b));
        }

        // Whether a released edit had vertex changes of its own (a cleanup that removed or merged
        // vertices) that the file does not take. One on the file's vertices loses nothing. A file
        // mesh that cannot be read keeps the warning: nothing shows the edit loses nothing.
        internal static bool EditChangesFileVertices(MeshEntry e)
        {
            Mesh file = null;
            bool isCopy = false;
            try
            {
                file = MeshAccess.Readable(e.fbxMesh, out isCopy);
                return file == null || !SameVertices(file, e.sceneEditMesh);
            }
            catch (Exception ex)
            {
                UvtLog.Verbose($"[FBX Export] '{e.sceneEditMesh.name}': the file's vertices could not be read ({ex.Message}).");
                return true;
            }
            finally { if (isCopy) UnityEngine.Object.DestroyImmediate(file); }
        }

        // The document edit refused the structure (the file is untouched): say why and let the
        // user pick the rebuild, the channels alone, or nothing.
        // A rebuild goes into rebuilds; the caller finishes them after its last file.
        IEnumerator<float> ExportAfterRefusalSteps(string sourceFbxPath, List<(MeshEntry entry, Mesh resultMesh)> group, List<MeshEntry> entries,
            string outputFbxPath, bool overwriteSource, string reason, HierarchyExportBatch rebuilds, MaterialSlotConsumers slots, Action<bool> done, bool sliced)
        {
            UvtLog.Warn($"[FBX Export] '{sourceFbxPath}': {reason}.");
            if (asksNothing)
            {
                UvtLog.Warn($"[FBX Export] '{sourceFbxPath}' is left as it was: a save that asks nothing does not rebuild a file. Save it from its tab to choose.");
                done(false);
                yield break;
            }
            int choice = UiDialogs.Choose("Rebuild FBX?",
                $"'{System.IO.Path.GetFileName(sourceFbxPath)}' cannot take this save as an edit of the file:\n\n{reason}.\n\n" +
                "A rebuild re-exports every mesh from Unity's data through the FBX Exporter: polygons become triangles, " +
                "vertices are split at seams, vertex colours are stored as 8-bit, and the hierarchy is normalised.\n\n" +
                "'Save channels only' writes the changed UV sets and vertex colours into the existing file and leaves the rest of it untouched.",
                "Rebuild", CancelButton, "Save channels only");
            if (choice == 1) { done(false); yield break; }
            // The answer ends the step: the rebuild's import and export begin in steps of their own, not added to the
            // step that read the file's tags and waited for the dialog.
            if (sliced) yield return 0f;
            if (choice == 2) { done(ExportFbxIsolatedCore(sourceFbxPath, entries, FbxChannelWrite.ChannelsOnly, outputFbxPath) != FbxWriteOutcome.NotWritten); yield break; }
            // The rebuild turns Keep Quads on, which takes the quads and the triangles of a material apart.
            if (slots != null)
            {
                using (var read = slots.FaceSteps())
                    while (read.MoveNext())
                        if (sliced) yield return 0f;
                slots.Keep();
                rebuilds.SlotsByFbx[sourceFbxPath] = slots;
            }
            // A save-as rebuild writes to the path chosen before the save began, never asks for another one.
            bool ok = false;
            using (var steps = ExportHierarchyGroupSteps(sourceFbxPath, group, overwriteSource, rebuilds, outputFbxPath, r => ok = r, sliced))
                while (steps.MoveNext()) yield return steps.Current;
            rebuilds.Groups++;
            rebuilds.AllSucceeded &= ok;
            done(ok);
        }

        internal void FinishHierarchyExports(HierarchyExportBatch batch, bool overwriteSource, bool allGroupsSucceeded)
        {
            // Generated scene LOD objects are embedded in the exported FBX
            // now and would duplicate on reimport.
            if (overwriteSource && allGroupsSucceeded)
                LodGroupUtility.ClearGeneratedLods(ctx);

            // UV2 is baked into the FBX AND kept in the sidecar (for re-application after
            // third-party postprocessors like Bakery); the sidecar entries stay. A batch with a
            // failed group imports only the files whose write (and, for an overwrite, .meta
            // restore) succeeded: a file whose .meta could not be restored must not be imported
            // before it is, or it takes a new GUID.
            var ready = ImportHierarchyExports(batch, allGroupsSucceeded);

            var imported = ready.Where(batch.OverwrittenFbxPaths.Contains).ToList();
            // Stale "Lit" / "No Name" material remaps the importer created for collision-
            // only nodes must not survive an overwrite. Removing one reimports the file, so
            // this goes before the relink.
            if (overwriteSource)
            {
                RemoveHierarchyMaterialRemaps(batch, imported);
            }

            // Unity recreates sub-asset meshes on reimport; old MeshFilter references go
            // Missing even when names did not change. Every renderer noted before the write
            // takes the recreated mesh of the name it showed, or of the name the normalisation gave
            // it; under a LODGroup the by-name pass then covers the nodes the export renamed and
            // what the bindings could not place. Every overwritten file that was imported is
            // relinked, in a partly failed batch too, after the remap removal's reimport, which
            // recreates the meshes once more.
            if (overwriteSource)
            {
                foreach (string fbxPath in imported)
                {
                    batch.MeshRenamesByFbx.TryGetValue(fbxPath, out var renameMap);
                    if (batch.SlotsByFbx.TryGetValue(fbxPath, out var slots)) slots.RenamedBy(renameMap);
                    if (batch.BindingsByFbx.TryGetValue(fbxPath, out var bindings)) bindings.Relink(fbxPath, renameMap);
                    if (ctx?.LodGroup == null) continue;
                    FbxExport.RelinkSceneMeshReferences(fbxPath, renameMap, ctx.LodGroup);
                }
            }

            // A rebuild writes every mesh from the scene: the scene edits of the files it
            // overwrote are in them, and their renderers take the written meshes.
            ReleaseSavedSceneEdits(new ImportedMeshes());
            foreach (var (fbxPath, slots) in batch.SlotsByFbx)
                if (imported.Contains(fbxPath)) Drain(MaterialSlotSteps(slots)); else slots.Release();
            FitMaterialSlots();

            if (allGroupsSucceeded)
                SwitchToPostApplyView();
        }

        void RemoveHierarchyMaterialRemaps(HierarchyExportBatch batch, List<string> imported)
        {
            foreach (string fbxPath in imported.ToList())
            {
                // One reimport that throws leaves the other files, and the relink below, to run;
                // the file itself waits for the reimport that finishes, with its scene edits.
                try { FbxExport.RemoveDefaultMaterialRemaps(fbxPath, () => batch.ReArm(fbxPath)); }
                catch (Exception ex)
                {
                    imported.Remove(fbxPath);
                    UnmarkSceneEditsSaved(fbxPath);
                    UvtLog.Error($"[FBX Export] '{fbxPath}': removing the default material remaps failed: {ex.Message} Reimport it once the cause is fixed.");
                    UvtLog.Verbose(ex.ToString());
                }
            }
        }

        static string SidecarFbxPath(string sourceFbxPath, string outputFbxPath, bool isVariant)
        {
            if (!isVariant) return sourceFbxPath;
            return outputFbxPath.StartsWith(AssetPathPrefix, StringComparison.Ordinal) ? outputFbxPath : null;
        }

        List<string> ImportHierarchyExports(HierarchyExportBatch batch, bool allGroupsSucceeded)
        {
            var ready = new List<string>();
            if (allGroupsSucceeded) { AssetDatabase.Refresh(); ready.AddRange(batch.ImportReadyFbxPaths); }
            else
                foreach (string fbxPath in batch.ImportReadyFbxPaths)
                {
                    // One import that throws (a third-party postprocessor) leaves the others to run.
                    try { AssetDatabase.ImportAsset(fbxPath, ImportAssetOptions.ForceUpdate); ready.Add(fbxPath); }
                    catch (Exception ex)
                    {
                        // Its scene edits stay on their renderers: the release below would hand them
                        // the meshes of the import that did not happen.
                        UnmarkSceneEditsSaved(fbxPath);
                        UvtLog.Error($"[FBX Export] '{fbxPath}' was written, but its import failed: {ex.Message} Fix the cause and reimport it.");
                        UvtLog.Verbose(ex.ToString());
                    }
                }

            return ready;
        }

#endif

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        internal sealed class HierarchyExportBatch
        {
            public readonly HashSet<string> OverwrittenFbxPaths = new HashSet<string>();
            /// <summary>The project files whose write (and, for an overwrite, .meta restore) succeeded: the ones a partly failed batch imports and relinks.</summary>
            public readonly HashSet<string> ImportReadyFbxPaths = new HashSet<string>();
            /// <summary>The renderers showing each overwritten file's meshes, noted before the write that recreates them.</summary>
            public readonly Dictionary<string, FbxExport.SceneMeshBindings> BindingsByFbx = new Dictionary<string, FbxExport.SceneMeshBindings>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, List<MeshUv2Entry>> TransientReplayEntriesByPath = new Dictionary<string, List<MeshUv2Entry>>();
            public readonly Dictionary<string, Dictionary<string, string>> MeshRenamesByFbx = new Dictionary<string, Dictionary<string, string>>();
            /// <summary>The submeshes the meshes of each file of a document save had, for the objects with materials of their own.</summary>
            public readonly Dictionary<string, MaterialSlotConsumers> SlotsByFbx = new Dictionary<string, MaterialSlotConsumers>(StringComparer.OrdinalIgnoreCase);
            public readonly bool PersistentSidecarMode = PostprocessorDefineManager.IsEnabled();
            /// <summary>Groups exported into this batch, and whether all of them succeeded.</summary>
            public int Groups;
            public bool AllSucceeded = true;
            public readonly SidecarStore.AoUvTarget Ao = AoTarget;
            public void ReArm(string path)
            {
                if (TransientReplayEntriesByPath.TryGetValue(path, out var entries)) SidecarStore.ArmTransientReplay(path, entries);
            }
        }

        bool ExportHierarchyGroup(string sourceFbxPath, List<(MeshEntry entry, Mesh resultMesh)> entries, bool overwriteSource, HierarchyExportBatch batch,
            string chosenPath = null)
        {
            bool ok = false;
            UiJob.RunToEnd(ExportHierarchyGroupSteps(sourceFbxPath, entries, overwriteSource, batch, chosenPath, r => ok = r, sliced: false));
            return ok;
        }

        // A rebuild of one file through Unity's FBX Exporter, in steps (sliced: the passes over the files on a worker).
        IEnumerator<float> ExportHierarchyGroupSteps(string sourceFbxPath, List<(MeshEntry entry, Mesh resultMesh)> entries, bool overwriteSource,
            HierarchyExportBatch batch, string chosenPath, Action<bool> done, bool sliced)
        {
            if (!TryPrepareHierarchyExportPath(sourceFbxPath, overwriteSource, approvedOverwrites, chosenPath,
                    out string exportPath, out string tempDir, out string fullSourcePath, out string fbxBakName))
            {
                done(false);
                yield break;
            }
            using var steps = ExportHierarchyGroupPreparedSteps(sourceFbxPath, entries, overwriteSource, batch, exportPath, tempDir, fullSourcePath,
                fbxBakName, done, sliced);
            while (steps.MoveNext()) yield return steps.Current;
        }

        internal Action<string, GameObject> HierarchyWriter;
        internal Func<string, GameObject> HierarchyPrefabLoader;

        internal bool ExportHierarchyGroupPrepared(string sourceFbxPath, List<(MeshEntry entry, Mesh resultMesh)> entries,
            bool overwriteSource, HierarchyExportBatch batch, string exportPath, string tempDir, string fullSourcePath, string backupName)
        {
            bool ok = false;
            UiJob.RunToEnd(ExportHierarchyGroupPreparedSteps(sourceFbxPath, entries, overwriteSource, batch, exportPath, tempDir, fullSourcePath,
                backupName, r => ok = r, sliced: false));
            return ok;
        }

        IEnumerator<float> ExportHierarchyGroupPreparedSteps(string sourceFbxPath, List<(MeshEntry entry, Mesh resultMesh)> entries,
            bool overwriteSource, HierarchyExportBatch batch, string exportPath, string tempDir, string fullSourcePath, string backupName,
            Action<bool> done, bool sliced)
        {
            bool written = false, failed = false, madeReadable = false, importReady = false;
            GameObject tempRoot = null;
            ModelImporter importer = null;
            var tempMeshes = new List<Mesh>();
            int collisions = 0;
            IEnumerator<float> write = null;
            try
            {
              try
              {
                // Every import below recreates the file's meshes, the importer preparation's included:
                // the renderers showing them are noted first, by name, to take the recreated ones
                // after the last one (FinishHierarchyExports).
                if (overwriteSource) batch.BindingsByFbx[sourceFbxPath] = FbxExport.CaptureSceneMeshReferences(sourceFbxPath, entries.Select(p => p.entry));
                if (overwriteSource)
                    Uv2AssetPostprocessor.PrepareImportSettings(sourceFbxPath, force: true, lockForFbxOverwrite: true);
                importer = AssetImporter.GetAtPath(sourceFbxPath) as ModelImporter;
                if (!overwriteSource && importer != null && !importer.isReadable)
                {
                    madeReadable = true;
                    importer.isReadable = true;
                    FbxExport.ReimportWithoutSidecars(sourceFbxPath, importer.SaveAndReimport);
                }
                var prefab = HierarchyPrefabLoader != null ? HierarchyPrefabLoader(sourceFbxPath) : AssetDatabase.LoadAssetAtPath<GameObject>(sourceFbxPath);
                if (prefab == null) throw new InvalidOperationException("Cannot load FBX prefab: " + sourceFbxPath);
                // The rebuild writes every mesh from the scene: the scene edits of an overwritten file
                // are in it. Marked before the write, while their imported meshes are there to name.
                if (overwriteSource) MarkSceneEditsSaved(sourceFbxPath, entries.Select(p => p.entry), _ => true);
                tempRoot = UnityEngine.Object.Instantiate(prefab);
                tempRoot.name = prefab.name;
                FbxExport.PromoteRootMeshToLod0Child(tempRoot);
                collisions = PrepareExportHierarchy(tempRoot, sourceFbxPath, entries, tempMeshes, batch);
                write = WriteHierarchyExportSteps(exportPath, tempRoot, sourceFbxPath, sliced);
              }
              catch (Exception ex) { UvtLog.Error("[FBX Export] Export failed: " + ex); failed = true; }
              if (write != null)
              {
                // Past the export the file is being replaced: a Cancel waits for the write to end.
                using (UiJob.HoldCancel())
                using (write)
                    while (true)
                    {
                        bool more;
                        try { more = write.MoveNext(); }
                        catch (FbxExport.PostCommitException ex)
                        {
                            // The file is written; the .meta backup restored below covers a failed .meta restore.
                            UvtLog.Warn("[FBX Export] " + ex.Message);
                            more = false;
                        }
                        catch (Exception ex) { UvtLog.Error("[FBX Export] Export failed: " + ex); failed = true; more = false; }
                        if (!more) break;
                        yield return write.Current;
                    }
                if (!failed)
                {
                    written = true;
                    FbxSavePhases.Written();
                    if (overwriteSource) batch.OverwrittenFbxPaths.Add(sourceFbxPath);
                    UvtLog.Info($"[FBX Export] Exported ({FbxWriteSettings.FromProject().FormatName}) {entries.Count + collisions} mesh(es) -> {exportPath}");
                }
              }
            }
            finally
            {
                if (tempRoot != null) UnityEngine.Object.DestroyImmediate(tempRoot);
                FbxExport.DestroyTempMeshes(tempMeshes);
                // An overwrite is ready for import once its .meta is back; a new file as soon as it
                // is written. The source importer's readability is restored separately: its failure
                // fails the group, not the file the group wrote.
                bool restored = true;
                if (overwriteSource)
                {
                    restored = RestoreHierarchyBackup(tempDir, backupName, fullSourcePath, sourceFbxPath, written);
                    failed |= !restored;
                }
                importReady = written && restored;
                if (madeReadable && importer != null)
                    failed |= !RestoreHierarchyReadability(importer, sourceFbxPath);
            }
            // A completed write needs replay even if restoring its importer metadata failed.
            if (overwriteSource && written) StoreHierarchyExportSidecars(sourceFbxPath, entries, true, batch);
            if (overwriteSource && !(written && !failed)) UnmarkSceneEditsSaved(sourceFbxPath);
            // A new file outside the project is not an asset; nothing imports it.
            if (importReady && IsProjectAssetPath(exportPath)) batch.ImportReadyFbxPaths.Add(exportPath);
            done(written && !failed);
        }

        static bool IsProjectAssetPath(string path) =>
            path != null && (path.StartsWith(AssetPathPrefix, StringComparison.OrdinalIgnoreCase) || path.StartsWith("Assets\\", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase) || path.StartsWith("Packages\\", StringComparison.OrdinalIgnoreCase));

        // The file is replaced in one rename once the new one is complete and checked (FbxExport.WriteAtomic): the
        // source, and an FBX already at the path chosen for a new file, whose .meta (its GUID and import settings) stays.
        // The rebuild is compared with the source's polygons, to warn of those that became triangles.
        IEnumerator<float> WriteHierarchyExportSteps(string path, GameObject root, string sourceFbxPath, bool sliced)
        {
            if (HierarchyWriter != null)
            {
                HierarchyWriter(path, root);
                yield break;
            }
            using var steps = FbxExport.WriteAtomicSteps(path, root, false, null, sourceFbxPath, null, sliced);
            while (steps.MoveNext()) yield return steps.Current;
        }

        static bool RestoreHierarchyReadability(ModelImporter importer, string path)
        {
            try {
                importer.isReadable = false;
                // The model's last import of the export: with its sidecar, unlike the one the export read.
                importer.SaveAndReimport();
                return true;
            }
            catch (Exception ex) {
                UvtLog.Error("[FBX Export] Readability restore failed: " + ex.Message);
                return false;
            }
        }

        // After a write that did not complete the source and its .meta come back from the backup
        // (the atomic replace leaves the source as it was; putting it back is a belt and braces) and the
        // backup goes; after a completed one the .meta is restored and the backup of the original
        // stays where the dialog said it would, one per source file, replaced by the next save.
        internal static bool RestoreHierarchyBackup(string directory, string name, string fullSourcePath, string assetPath, bool written)
        {
            string fbxBackup = System.IO.Path.Combine(directory, name + ".bak");
            string metaBackup = System.IO.Path.Combine(directory, name + ".meta.bak");
            try
            {
                if (!written) PutBack(fbxBackup, fullSourcePath);
                if (System.IO.File.Exists(metaBackup)) PutBack(metaBackup, fullSourcePath + ".meta");
                // The file is the one its sidecar was made for: with it, as any import of the model.
                if (!written && !string.IsNullOrEmpty(assetPath)) AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            }
            catch (Exception ex) {
                UvtLog.Error($"[FBX Export] Backup restore failed; copies kept in {directory}: {ex.Message}");
                return false;
            }
            // The source and its .meta are as they should be from here: a backup copy that cannot be
            // deleted is housekeeping, not a failed restore.
            try
            {
                if (System.IO.File.Exists(metaBackup)) System.IO.File.Delete(metaBackup);
                if (!written && System.IO.File.Exists(fbxBackup)) System.IO.File.Delete(fbxBackup);
            }
            catch (Exception ex) { UvtLog.Warn($"[FBX Export] Backup copies left in {directory}: {ex.Message}"); }
            if (written) UvtLog.Info($"[FBX Export] The original of '{assetPath}' is kept at '{fbxBackup}' until the next save of this file.");
            return true;
        }

        // Whole or not at all, and only over a file that differs: a full disk or a killed editor must not leave a cut FBX,
        // or a cut .meta that costs the model its GUID, where a good one stood.
        static void PutBack(string backup, string target)
        {
            byte[] bytes = System.IO.File.ReadAllBytes(backup);
            if (System.IO.File.Exists(target) && ModelImportBatch.SameBytes(bytes, System.IO.File.ReadAllBytes(target))) return;
            WholeFile.WriteAllBytes(target, bytes);
        }

        /// <summary>Eight hex digits of the path's SHA-256: the same in every process and runtime, unlike string.GetHashCode.</summary>
        internal static string StablePathHash(string fullPath)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            var digest = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(fullPath));
            return System.BitConverter.ToString(digest, 0, 4).Replace("-", "");
        }

        // chosenPath: a save-as destination already picked (the document save picks every path first); null asks for one.
        static bool TryPrepareHierarchyExportPath(string sourceFbxPath, bool overwriteSource, HashSet<string> approved, string chosenPath,
            out string exportPath, out string backupDirectory, out string fullSourcePath, out string backupName)
        {
            exportPath = null;
            backupDirectory = System.IO.Path.Combine(
                System.IO.Path.GetDirectoryName(Application.dataPath), "Library", "MeshLab");
            // Hash the full path so two FBX files with the same filename
            // (e.g. Assets/A/Chair.fbx and Assets/B/Chair.fbx) get distinct
            // backup names and never overwrite each other. The backup stays after the save,
            // so the hash is one that does not change between editor sessions.
            fullSourcePath = System.IO.Path.GetFullPath(sourceFbxPath);
            backupName = System.IO.Path.GetFileName(fullSourcePath) + "." + StablePathHash(fullSourcePath);
            if (overwriteSource)
            {
                // Asked already with the save's other files; else this file alone. The original is kept as a .fbx.bak
                // under Library/MeshLab until the next save of this file.
                approved ??= FbxOverwritePrompt.Ask(FbxOverwritePrompt.Title, "the whole model, rebuilt through the FBX Exporter (a .fbx.bak of the original is kept under Library/MeshLab)",
                    new[] { (sourceFbxPath, -1) }, rewrites: true, changes: "rebuilt whole by the FBX Exporter");
                if (!approved.Contains(sourceFbxPath)) return false;
                exportPath = sourceFbxPath;
                string fullMeta = fullSourcePath + ".meta";
                try
                {
                    System.IO.Directory.CreateDirectory(backupDirectory);
                    System.IO.File.Copy(fullSourcePath, System.IO.Path.Combine(backupDirectory, backupName + ".bak"), true);
                    if (System.IO.File.Exists(fullMeta))
                    {
                        string metaBackup = System.IO.Path.Combine(backupDirectory, backupName + ".meta.bak");
                        System.IO.File.Copy(fullMeta, metaBackup, true);
                        // The copy of a read-only .meta is read-only too: it could not be deleted, nor replaced by the next save.
                        System.IO.File.SetAttributes(metaBackup, System.IO.FileAttributes.Normal);
                    }
                }
                catch (Exception ex) { UvtLog.Error("[FBX Export] Backup failed: " + ex.Message); return false; }
            }
            else
            {
                string dir = System.IO.Path.GetDirectoryName(sourceFbxPath);
                string baseName = System.IO.Path.GetFileNameWithoutExtension(sourceFbxPath);
                exportPath = !string.IsNullOrEmpty(chosenPath) ? chosenPath
                    : UiDialogs.SaveFile("Export FBX", dir, baseName + "_uv2.fbx", "fbx");
                if (string.IsNullOrEmpty(exportPath))
                {
                    return false;
                }
                // A destination inside the project (Assets, an embedded or local package) is an
                // asset path from here on; one outside stays a file path.
                string relative = FileUtil.GetProjectRelativePath(exportPath.Replace('\\', '/'));
                if (!string.IsNullOrEmpty(relative)) exportPath = relative;
            }

            return true;
        }

        int PrepareExportHierarchy(GameObject tempRoot, string sourceFbxPath, List<(MeshEntry entry, Mesh resultMesh)> entries,
            List<Mesh> tempMeshes, HierarchyExportBatch batch)
        {
            var lastLodRendererTemplate = FbxExport.FindLastLodRenderer(entries);
            // Sidecar positions belong to their source mesh, not the normalized
            // model root. Preserve the source frames before replacement and baking.
            var collisionSourceFrames = FbxExport.CollisionSourceFrames(tempRoot);

            // export mesh name → export mesh / scene renderer whose settings it takes
            var meshReplacements = new Dictionary<string, Mesh>();
            var meshRendererTemplates = new Dictionary<string, Renderer>();
            foreach (var (entry, resultMesh) in entries)
            {
                var exportMesh = FbxExport.BuildExportMesh(entry, resultMesh, batch.Ao, tempMeshes);
                meshReplacements[exportMesh.name] = exportMesh;
                if (entry.renderer != null)
                    meshRendererTemplates[exportMesh.name] = entry.renderer;
            }

            var replaced = FbxExport.ReplaceMeshes(tempRoot, meshReplacements, meshRendererTemplates);

            // Meshes the clone did not have (generated LODs) become new children.
            foreach (var (entry, resultMesh) in entries)
            {
                string meshName = FbxExport.ResolveExportMeshName(entry, resultMesh);
                if (replaced.Contains(meshName)) continue;
                FbxExport.AddLodChild(tempRoot, meshName, meshReplacements[meshName], entry.renderer, lastLodRendererTemplate);
            }

            // Full LOD workflows prune renderable leftovers outside the export set;
            // a standalone / partial overwrite keeps untouched siblings and only
            // replaces the selected mesh. Before NormalizeExportHierarchy, which
            // renames LOD0.
            if (!(ctx != null && ctx.StandaloneMesh))
                FbxExport.PruneStaleChildren(tempRoot, new HashSet<string>(meshReplacements.Keys));
            else
                UvtLog.Verbose("[FBX Export] Standalone overwrite: preserving untouched sibling meshes in source FBX.");

            // Clean root pivot, _LOD0 suffix on the root-named child, contiguous
            // LOD numbering, transforms baked into the meshes.
            var nodeRenameMap = FbxExport.NormalizeExportHierarchy(tempRoot, tempMeshes);
            if (nodeRenameMap.Count > 0)
                batch.MeshRenamesByFbx[sourceFbxPath] = nodeRenameMap;

            // Collision from the sidecar replaces the clone's _COL children; every
            // _COL mesh is then stripped to geometry and given a real material.
            int collisionMeshCount = FbxExport.InjectCollisionMeshes(tempRoot, SidecarStore.CollisionMeshes(sourceFbxPath), tempMeshes,
                collisionSourceFrames, SidecarStore.CollisionSources(sourceFbxPath));
            FbxExport.StripCollisionMeshes(tempRoot, FbxExport.FirstRealMaterial(entries.Select(p => p.entry)), tempMeshes);
            FbxExport.TrimMaterialArrays(tempRoot);

            return collisionMeshCount;
        }

        void StoreHierarchyExportSidecars(string sourceFbxPath, List<(MeshEntry entry, Mesh resultMesh)> entries,
                    bool groupSucceeded, HierarchyExportBatch batch)
                {
                    // Store the UV2 entries so that they are put on the meshes again after
                    // third-party postprocessors (e.g. Bakery auto-unwrap): in the sidecar, for our
                    // postprocessor (order=10000), when Sidecar UV2 Mode is on, else for one import.
                    var sidecarEntries = BuildSidecarEntriesForExport(entries);
                    if (batch.PersistentSidecarMode)
                    {
                        int saved = SidecarStore.SaveEntries(sourceFbxPath, sidecarEntries);
                        if (saved > 0)
                            UvtLog.Info($"[FBX Export] Saved {saved} UV2 entries to sidecar '{SidecarStore.PathFor(sourceFbxPath)}' for post-import re-application");
                        Uv2AssetPostprocessor.managedImportPaths.Add(sourceFbxPath);
                    }
                    else
                    {
                        batch.TransientReplayEntriesByPath[sourceFbxPath] = sidecarEntries;
                        batch.ReArm(sourceFbxPath);
                    }

                    // Re-apply the UV2-friendly importer flags after the .meta backup was
                    // restored above: the backup predates the pre-export lock, so it carries
                    // the user's original settings (possibly keepQuads=false, globalScale=0.01,
                    // generateSecondaryUV=true) and restoring it as-is would undo every flag.
                    // peek mode skips the second SaveAndReimport when nothing drifted.
                    // The settings are off for the UV2 the file now holds, and are no longer offered back.
                    if (groupSucceeded && sidecarEntries.Count > 0) UvTransferInputPreparation.Keep(new[] { sourceFbxPath });
                    if (groupSucceeded &&
                        Uv2AssetPostprocessor.PrepareImportSettings(sourceFbxPath, force: true, peek: true, lockForFbxOverwrite: true))
                    {
                        if (!batch.PersistentSidecarMode) batch.ReArm(sourceFbxPath);
                        Uv2AssetPostprocessor.PrepareImportSettings(sourceFbxPath, force: true, lockForFbxOverwrite: true);
                    }
        }
#endif

        // Where vertex AO was written, as the export and the sidecar need it.
        static SidecarStore.AoUvTarget AoTarget => SidecarStore.AoUvTarget.From(VertexChannels.LastAppliedTargetChannel);

        bool TryBuildSidecarEntry(MeshEntry entry, Mesh resultMesh, out MeshUv2Entry sidecarEntry)
            => SidecarStore.TryBuildEntry(entry, resultMesh, entry != null && entry.lodIndex == ctx.SourceLodIndex, AoTarget, out sidecarEntry);

        List<MeshUv2Entry> BuildSidecarEntriesForExport(List<(MeshEntry entry, Mesh resultMesh)> entries)
        {
            var sidecarEntries = new List<MeshUv2Entry>();
            UiJob.RunToEnd(SidecarEntriesSteps(entries, sidecarEntries));
            return sidecarEntries;
        }

        // The entries into made, one mesh a step: each copies its mesh and takes the print of the file's.
        IEnumerator<float> SidecarEntriesSteps(List<(MeshEntry entry, Mesh resultMesh)> entries, List<MeshUv2Entry> made)
        {
            var withoutPlace = MeshInstances.WithoutPlaceInSidecar(entries.Select(p => p.entry));
            for (int i = 0; i < entries.Count; i++)
            {
                var (e, resultMesh) = entries[i];
                if (resultMesh == null || withoutPlace.Contains(e) || !TryBuildSidecarEntry(e, resultMesh, out var sidecarEntry)) continue;
                made.Add(sidecarEntry);
                yield return (i + 1f) / entries.Count;
            }
        }

        internal static bool EnsureOutputFolder(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string[] parts = path.Replace('\\', '/').TrimEnd('/').Split('/');
            if (parts[0] != "Assets") return false;
            foreach (string part in parts)
                if (string.IsNullOrEmpty(part) || part == "." || part == ".." ||
                    part.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0) return false;
            string parent = "Assets";
            for (int i = 1; i < parts.Length; ++i)
            {
                string folder = parent + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(folder))
                {
                    // Never accept CreateFolder's auto-renamed sibling when a
                    // file already occupies the requested output path.
                    if (!string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(folder, AssetPathToGUIDOptions.OnlyExistingAssets))) return false;
                    string guid = AssetDatabase.CreateFolder(parent, parts[i]);
                    if (string.IsNullOrEmpty(guid) || AssetDatabase.GUIDToAssetPath(guid) != folder ||
                        !AssetDatabase.IsValidFolder(folder)) return false;
                }
                parent = folder;
            }
            return AssetDatabase.IsValidFolder(parent);
        }
    }
}
