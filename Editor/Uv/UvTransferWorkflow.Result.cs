// UvTransferWorkflow.Result.cs — the new lightmap UV once it is made: where it is (in memory, on the model, in the
// sidecar, in the FBX), how it is saved, how it is dropped, and why a run or a mesh of it failed.
//
// One save button stands on both pages. It keeps the UV2 for good: in the sidecar with Sidecar UV2 Mode on, else in the
// FBX through the window's own Overwrite, which asks and lists the files. Trying it on the model for one import is
// apart, and says that no file holds it. The two ways back are named for what goes: the new UV2, or the saved one.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    public partial class UvTransferWorkflow : IUvToolSave, IUvToolUnsaved
    {
        const string UnsavedWords = "the new lightmap UVs";
        const string NoTextureUv = "no texture UV (UV0)";
        const string NoFaces = "no faces, only lines or points";
        const int NamedMeshes = 3;

        /// <summary>Where the lightmap UV the model shows comes from.</summary>
        internal enum Uv2Place { None, Fbx, Mesh, Unity, Sidecar, SidecarNotUsed, OnModelOnly }

        Uv2Place uv2Place;
        // The model's FBX files.
        List<string> fbxFiles = new List<string>();
        // The first FBX of the model whose sidecar holds a UV2; null for none.
        string savedUv2Fbx;
        // The UV2 was put on the model for one import only: a save still has it to write.
        bool triedOnModel;
        // What the last save wrote, with its time, until another run or another model.
        string savedWords;
        // A result was held when an asset write began: gone after it, it was saved by that write.
        bool heldAtWrite, applying;
        // A result was held when the tab was last drawn. Gone when the same model is read again, with no save and no
        // Discard between, it was dropped: an Undo or an edit of the model does that, and the tab says so.
        bool heldWhenDrawn, droppedUnsaved;
        // The renderers whose mesh held a new UV2 when the run in flight began, and how many of them hold none after it.
        List<Renderer> heldBeforeRun = new List<Renderer>();
        int lostInRun;
        // The number of the last run before it (uv2Runs), and what is said, when it failed, of a new UV2 of such a run that is
        // still held; null for none.
        int runsBefore;
        string keptInRun;
        // The import settings turned off for a new UV2 that are still off, by the model's files and in words.
        List<string> turnedOff = new List<string>();
        string turnedOffWords = "";
        // Why the last run or save stopped, in the words of its error.
        string runProblem;
        // Why a mesh has no result from the last run.
        readonly Dictionary<MeshEntry, string> meshProblems = new Dictionary<MeshEntry, string>();
        readonly string[] stageProblems = new string[kStageCount];

        bool HoldsResult => ctx != null && CanApplyUv2(ctx.HasRepack, ctx.HasTransfer);

        string IUvToolUnsaved.Unsaved => OwnUnsaved;
        void IUvToolUnsaved.DropUnsaved() => ResetWorkingCopies();

        string IUvToolSave.SaveNote => HoldsResult
            ? "Writes the new lightmap UVs into the FBX, with every other change made to this model in Mesh Lab."
            : "Writes every change made to this model in Mesh Lab into its FBX, the new lightmap UVs once they are made.";
        string IUvToolSave.SaveBlockedBy => null;

        /// <summary>The save keeps the UV2 beside the FBX (Sidecar UV2 Mode); else it goes into the FBX.</summary>
        static bool SavesToSidecar => PostprocessorDefineManager.IsEnabled();

        // ──────────────── Where the UV2 is ────────────────

        /// <summary>The first line of the tab: whether the model has a lightmap UV and what holds it.</summary>
        internal static (UiState state, string words) PlaceWords(bool held, Uv2Place place, string sidecarName)
        {
            const string what = "Lightmap UV (UV2, UV1 in the canvas): ";
            if (held) return (UiState.Warning, what + "made here, not saved");
            switch (place)
            {
                case Uv2Place.Sidecar: return (UiState.Ok, what + "made here, saved in " + sidecarName);
                case Uv2Place.SidecarNotUsed:
                    return (UiState.Warning, what + "saved in " + sidecarName + ", not used while Sidecar UV2 Mode is off");
                case Uv2Place.OnModelOnly: return (UiState.Warning, what + "on the model until its next import, in no file");
                case Uv2Place.Unity: return (UiState.Ok, what + "made by Unity at import");
                case Uv2Place.Fbx: return (UiState.Ok, what + "from the FBX");
                case Uv2Place.Mesh: return (UiState.Ok, what + "from the mesh");
                default: return (UiState.NotRun, what + "none");
            }
        }

        void DrawPlaceLine()
        {
            var (state, words) = PlaceWords(HoldsResult, uv2Place, savedUv2Fbx == null ? null : Path.GetFileName(SidecarStore.PathFor(savedUv2Fbx)));
            UiStatus.Line(state, words, "Where the light of a bake lies on the model: mesh.uv2 in Unity's scripts, UV1 in the canvas, which numbers the UV sets from 0. "
                + (savedUv2Fbx == null ? "" : "\n" + SidecarStore.PathFor(savedUv2Fbx)));
        }

        // Looked for when the model is read, never while drawing.
        void ReadUv2Place()
        {
            uv2Place = Uv2Place.None;
            savedUv2Fbx = null;
            var paths = fbxFiles = SidecarStore.FbxPaths(ctx?.MeshEntries);
            ReadTurnedOff();
            if (ctx?.MeshEntries == null) return;
            triedOnModel = paths.Any(UvTransferTriedImports.Holds);
            if (triedOnModel) MarkTriedUv2();
            if (SidecarStore.TryFindFirst(paths, out string fbx, out _, withUv2: true)) savedUv2Fbx = fbx;
            if (savedUv2Fbx != null && SavesToSidecar) uv2Place = Uv2Place.Sidecar;
            else if (triedOnModel) uv2Place = Uv2Place.OnModelOnly;
            else if (savedUv2Fbx != null) uv2Place = Uv2Place.SidecarNotUsed;
            else if (ctx.MeshEntries.Any(e => e != null && e.hasExistingUv2 && e.lodIndex == ctx.SourceLodIndex))
            {
                bool unity = paths.Count > 0 && AssetImporter.GetAtPath(paths[0]) is ModelImporter { generateSecondaryUV: true };
                if (unity) uv2Place = Uv2Place.Unity;
                else uv2Place = paths.Count > 0 ? Uv2Place.Fbx : Uv2Place.Mesh;
            }
        }

        // Read with the model and after a run, never while drawing.
        void ReadTurnedOff()
        {
            turnedOff = UvTransferInputPreparation.TurnedOffHere(fbxFiles);
            turnedOffWords = turnedOff.Count == 0 ? "" : UvTransferInputPreparation.TurnedOffWords(turnedOff[0]);
        }

        // Import settings are off for a UV2 that is not there: dropped, or a try that another import ended. A UV2 held,
        // saved or tried was made for the import as it is, so that import stays.
        bool ImportLeftOff => turnedOff.Count > 0 && !HoldsResult && savedUv2Fbx == null && !triedOnModel;

        // The imported mesh holds the UV2 tried on it and its file does not: named as written, so that a save into the FBX
        // takes it for the edit it is (the asset mesh as imported counts as unchanged otherwise).
        void MarkTriedUv2()
        {
            foreach (var e in ctx.MeshEntries)
                if (e?.fbxMesh != null && e.hasExistingUv2 && UvTransferTriedImports.Holds(AssetDatabase.GetAssetPath(e.fbxMesh)))
                    e.writtenChannels |= FbxExportIntent.UV1;
        }

        // ──────────────── What the last run came to ────────────────

        // One line that always stands under the run button, whatever happened: the column under it never jumps.
        void DrawRunResult()
        {
            if (Event.current.type == EventType.Layout) heldWhenDrawn = HoldsResult && !_pipelineInFlight;
            var (state, words, tooltip) = RunResult();
            UiStatus.Line(state, words, tooltip);
            if (words != null && words == savedWords) UiStatus.Note(AfterSaveWords(triedOnModel));
        }

        /// <summary>What to do after a save, and what stays changed in the model's import, under the line that says what was saved.</summary>
        internal static string AfterSaveWords(bool tried) => tried
            ? "Bake a test now. " + ImportSettingsMadeOff + " are off in the model's import settings meanwhile; Remove Saved UV2 puts them back."
            : "Bake the light again: an older bake does not fit the new UVs. " + ImportSettingsMadeOff
                + " stay off in the model's import settings (its .meta): leave them off, they would change the mesh or its UVs.";

        const string ImportSettingsMadeOff = "Mesh Compression, Optimize Mesh, Weld Vertices and Generate Lightmap UVs";

        (UiState state, string words, string tooltip) RunResult()
        {
            if (_pipelineInFlight)
                return (UiState.Running, "Working. Progress and Cancel are at the bottom of the window.", null);
            var (state, words, tooltip) = LastRunResult();
            string lost = LostWords(lostInRun, HoldsResult);
            string kept = state == UiState.Error && HoldsResult ? keptInRun : null;
            if (lost == null && kept == null) return (state, words, tooltip);
            // An error's own words may end without a full stop.
            if (!words.EndsWith(".", StringComparison.Ordinal)) words += ".";
            return (state == UiState.Error ? state : UiState.Warning, string.Join(" ", new[] { words, lost, kept }.Where(part => part != null)),
                tooltip ?? "A run drops the new UV2 of the meshes it works on before it makes another.");
        }

        /// <summary>
        /// That a run which failed left a new UV2 of an earlier one: <paramref name="all"/> of it, or that of the meshes it did
        /// not work on. Of a part no save is named: after a Repack alone it is the other LODs', made from a layout that is gone.
        /// </summary>
        internal static string KeptWords(bool all) => all
            ? "The new UV2 made before is still there and can be saved."
            : "The new UV2 of the other meshes is still there.";

        /// <summary>
        /// That a run which came to nothing for <paramref name="meshes"/> meshes took the new UV2 they had, not saved;
        /// <paramref name="othersHold"/>: other meshes still hold theirs. Null when none was lost.
        /// </summary>
        internal static string LostWords(int meshes, bool othersHold)
        {
            if (meshes == 0) return null;
            return othersHold ? "The new UV2 made before for " + MeshCount(meshes) + ", not saved, is gone."
                : "The new UV2 made before, not saved, is gone too.";
        }

        // Around a run: what is held before it, and what of that the run dropped without making it anew.
        void NoteHeldBeforeRun()
        {
            runsBefore = uv2Runs;
            heldBeforeRun = ctx?.MeshEntries == null ? new List<Renderer>()
                : ctx.MeshEntries.Where(e => e != null && e.HasNewUv2 && e.renderer).Select(e => e.renderer).ToList();
        }

        void NoteLostInRun()
        {
            if (heldBeforeRun.Count == 0) return;
            // By renderer: a run may read the model anew, and its entries with it.
            var held = ctx.MeshEntries.Where(e => e != null && e.HasNewUv2 && e.renderer).ToList();
            var holding = new HashSet<Renderer>(held.Select(e => e.renderer));
            lostInRun = heldBeforeRun.Count(renderer => !holding.Contains(renderer));
            int kept = held.Count(e => e.uv2Run <= runsBefore);
            keptInRun = kept == 0 ? null : KeptWords(kept == heldBeforeRun.Count);
            heldBeforeRun.Clear();
        }

        (UiState state, string words, string tooltip) LastRunResult()
        {
            if (partialRunRefused != null) return (UiState.Warning, partialRunRefused, null);
            if (runProblem != null) return (UiState.Error, runProblem, "The Console has the details.");
            for (int n = 1; n < kStageCount; n++)
                if (stageOutcome[n] == StageStatus.Failed)
                    return (UiState.Error, StageTitles[n] + ": " + (StageProblem(n) ?? "failed"), "Nothing was saved. The Console has the details.");
            if (HoldsResult && fullPipelineCancelled && lostInRun > 0) return (UiState.Warning, "Cancelled.", null);
            if (HoldsResult) return HeldResult();
            if (droppedUnsaved)
                return (UiState.Warning, "The new UV2 was dropped before it was saved. Make it again, then save.",
                    "Undo, Redo and a change of the model drop what is not saved.");
            if (savedWords != null) return (triedOnModel ? UiState.Warning : UiState.Ok, savedWords, null);
            if (fullPipelineCancelled) return (UiState.NotRun, "Cancelled: nothing new was made.", null);
            if (ImportChanges)
                return (UiState.NotRun, "The model will be reimported with Mesh Compression, Optimize Mesh and Weld Vertices off (saved in its .meta).",
                    "These import settings change the mesh, and with it the UVs just made. Discard New UV2 offers to put them back.");
            if (ImportLeftOff)
                return (UiState.Warning, "Import settings turned off for new UVs are still off: " + turnedOffWords + ". Check & Save can put them back.", null);
            return (UiState.NotRun, "Not made in this session yet.", null);
        }

        // A mesh holds a new UV2: packed, or from the source LOD.
        static bool HasNewUv2(MeshEntry e) => e.HasNewUv2;

        (UiState, string, string) HeldResult()
        {
            int lods = ctx.MeshEntries.Where(e => e != null && HasNewUv2(e)).Select(e => e.lodIndex).Distinct().Count();
            string made = lods + (lods == 1 ? " LOD." : " LODs.");
            const string look = " Look at it in the canvas (UV1), then save.", numbers = "The canvas numbers the UV sets from 0: UV1 is the lightmap UV.";
            if (!string.IsNullOrEmpty(reverseSummary)) return (UiState.Ok, "New UV2 made by Reverse UV for " + made + look, numbers);
            var (targets, missing) = TransferCounts();
            var transfer = Stage(5);
            // With no LOD missing a Transfer that was skipped is none that failed: a run over a mesh without other LODs skips it.
            if (!WithoutLodGroup && missing > 0 && transfer.State != UiState.Ok && transfer.State != UiState.Stale)
                return missing == targets
                    ? (UiState.Warning, $"LOD{ctx.SourceLodIndex} has its new UV2, the other LODs do not: run Transfer to LODs.",
                        "The button stands on the page Check & Save and in Fine-tuning.")
                    : (UiState.Warning, StageProblem(5) ?? transfer.Title + ": not complete.", null);
            if (Stage(4).State == UiState.Stale || transfer.State == UiState.Stale)
                return (UiState.Stale, "The settings changed since: make the lightmap UVs again to use them.", null);
            return (UiState.Ok, (WithoutLodGroup ? "New UV2 made." : "New UV2 made for " + made) + look, numbers);
        }

        // The target LODs' meshes a Transfer takes, and those of them that have no UV2 from it.
        (int targets, int missing) TransferCounts()
        {
            int targets = 0, missing = 0;
            foreach (var e in ctx.MeshEntries)
            {
                if (e == null || !e.include || e.lodIndex == ctx.SourceLodIndex || e.originalMesh == null || LeftWithoutUv2(e)) continue;
                targets++;
                if (!HasNewUv2(e)) missing++;
            }
            return (targets, missing);
        }

        /// <summary>Why a stage failed or left meshes out; null when it did neither.</summary>
        string StageProblem(int n)
        {
            if (n == 5)
            {
                var (targets, missing) = TransferCounts();
                if (ctx.HasTransfer && missing > 0)
                    return missing + " of " + targets + " meshes " + (missing == 1 ? "has" : "have") + " no new UV2: " + ProblemNames(ctx.MeshEntries.Where(e => e != null && e.include
                        && e.lodIndex != ctx.SourceLodIndex && e.originalMesh != null && !HasNewUv2(e) && !LeftWithoutUv2(e)));
            }
            if (stageProblems[n] != null) return stageProblems[n];
            if (n != 4 && n != 5) return null;
            var failed = meshProblems.Keys.Where(e => e.lodIndex == ctx.SourceLodIndex == (n == 4) && !HasNewUv2(e)).ToList();
            return failed.Count == 0 ? null : ProblemNames(failed);
        }

        string ProblemNames(IEnumerable<MeshEntry> entries)
        {
            var list = entries.ToList();
            string names = string.Join(", ", list.Take(NamedMeshes).Select(e => (e.renderer ? e.renderer.name : e.meshGroupKey ?? "a mesh")
                + (meshProblems.TryGetValue(e, out string why) ? " (" + why + ")" : "")));
            return list.Count > NamedMeshes ? names + " and " + (list.Count - NamedMeshes) + " more" : names;
        }

        void ProblemOf(MeshEntry entry, string why)
        {
            if (entry == null) return;
            if (why == null) meshProblems.Remove(entry);
            else meshProblems[entry] = why;
        }

        // A stage that ended on an exception. An error: its row and the line under the run button say the error's own words.
        // A cancellation is no fault of the stage: it has not run.
        void StageStopped(int n, Exception error)
        {
            bool cancelled = error is OperationCanceledException;
            stageOutcome[n] = cancelled ? StageStatus.Idle : StageStatus.Failed;
            stageProblems[n] = cancelled ? null : error?.Message;
        }

        // A run ended on an error: said under the run button, unless a stage already says it.
        void RunStopped(Exception error)
        {
            string words = error?.Message ?? "It stopped on an error.";
            if (Array.IndexOf(stageProblems, words) < 0) runProblem = words;
        }

        // The same model was read again (another one has forgotten everything already).
        void NoteDropped()
        {
            droppedUnsaved |= heldWhenDrawn && !HoldsResult;
            heldWhenDrawn = false;
        }

        // A new run starts with nothing said of the one before: a stage that failed in it neither, or its row and the line
        // would still say so after Reverse UV or Transfer to LODs made the UVs.
        void ForgetRunProblems()
        {
            runProblem = partialRunRefused = savedWords = null;
            fullPipelineCancelled = heldWhenDrawn = droppedUnsaved = false;
            lostInRun = 0;
            keptInRun = null;
            meshProblems.Clear();
            Array.Clear(stageProblems, 0, stageProblems.Length);
            for (int n = 0; n < stageOutcome.Length; n++)
                if (stageOutcome[n] == StageStatus.Failed) stageOutcome[n] = StageStatus.Idle;
        }

        // ──────────────── Before the first run: the model's import ────────────────

        bool importChanges, importChangesRead;

        /// <summary>
        /// Whether a run reimports the model with import settings turned off first. Read once after the model or its
        /// import changed, on a layout pass, so the line that says it is the same through one draw.
        /// </summary>
        bool ImportChanges
        {
            get
            {
                if (!importChangesRead && (Event.current == null || Event.current.type == EventType.Layout))
                {
                    importChanges = UvTransferInputPreparation.FindPaths(ctx.MeshEntries).Count > 0;
                    importChangesRead = true;
                }
                return importChanges;
            }
        }

        // ──────────────── Saving ────────────────

        void DrawSaveButton()
        {
            bool sidecar = SavesToSidecar;
            if (UiActions.Button(sidecar ? "Save UV2 (Sidecar)" : "Save UV2 into FBX",
                    sidecar
                        ? "Keep the new lightmap UVs in a file beside the FBX, the sidecar: every import puts them on the model again. "
                            + "Every mesh with new ones is saved, ticked or not. The FBX itself is not changed, and the settings of this tab are saved with them."
                        : "Write the new lightmap UVs into the model's own FBX, of every mesh that has new ones, ticked or not, with every other change made to this model in Mesh Lab. "
                            + "Asks first and lists the files; Undo does not bring the old file back.",
                    sidecar ? UiRole.Apply : UiRole.Overwrite, SaveBlocked))
            {
                SaveUv2();
                GUIUtility.ExitGUI();
            }
            UiStatus.Note(SaveWords(sidecar, SavedFileName(sidecar)));
        }

        /// <summary>Where the save goes, under its button.</summary>
        internal static string SaveWords(bool sidecar, string file)
        {
            if (file == null) return "This model has no FBX file to save into.";
            // Of what a press would do: nothing is written while this stands here.
            return sidecar ? "Goes into " + file + " beside the FBX. The FBX is not changed." : "Goes into " + file + ". Asks first.";
        }

        string SavedFileName(bool sidecar)
        {
            if (fbxFiles.Count > 1) return sidecar ? "the sidecars of " + fbxFiles.Count + " FBX files" : fbxFiles.Count + " FBX files";
            string fbx = ctx.SourceFbxPath;
            return string.IsNullOrEmpty(fbx) ? null : Path.GetFileName(sidecar ? SidecarStore.PathFor(fbx) : fbx);
        }

        string SaveBlocked
        {
            get
            {
                if (Busy != null) return Busy;
                if (!HoldsResult && !(triedOnModel && !SavesToSidecar)) return "There is no new UV2 to save. Make the lightmap UVs first.";
                if (string.IsNullOrEmpty(ctx.SourceFbxPath)) return "This model has no FBX file to save into.";
#if !LIGHTMAP_UV_TOOL_FBX_EXPORTER
                if (!SavesToSidecar)
                    return "Writing an FBX needs the package FBX Exporter (com.unity.formats.fbx). Install it, or turn on Sidecar UV2 Mode in "
                        + "Project Settings ▸ Mesh Lab to keep the UV2 beside the FBX.";
#endif
                return null;
            }
        }

        void SaveUv2()
        {
            runProblem = null;
            if (SavesToSidecar) ApplyNow("Save UV2");
            // The window's own save: every change of the model in one question, so no other unsaved work is lost with it.
            else ctx.Assets.ExportFbxPublic(true);
        }

        // Stored for the model's import and the model reimported: kept in the sidecar, or for this one import.
        void ApplyNow(string title)
        {
            // What is said from here on is of the save, not of a run before it.
            keptInRun = null;
            var unstored = ctx.Assets.ResultsApplyCannotStore(out bool writesAny);
            if (unstored.Count > 0)
            {
                runProblem = UnstoredWords(unstored, writesAny, TicksInMeshList);
                return;
            }
            // Held from the click: by the write itself another tab may be the one shown, and hear of it in place of this one.
            applying = heldAtWrite = true;
            var paths = SidecarStore.FbxPaths(ctx.MeshEntries.Where(e => e != null && HasNewUv2(e)));
            Func<IReadOnlyCollection<string>, IDisposable> trying = null;
            if (!SavesToSidecar) trying = files => UvTransferTriedImports.Begin(paths, files);
            ctx.Assets.ApplyUv2(title, trying, (outcome, error) => Applied(title, paths, outcome, error));
        }

        // The save or the try is over, whichever way.
        void Applied(string title, List<string> paths, UiJobOutcome outcome, Exception error)
        {
            // Of a write the hub tells the tab shown, by now another one.
            if (heldAtWrite && !HoldsResult) AfterAssetWrite();
            applying = heldAtWrite = false;
            RequestRepaint?.Invoke();
            // Cancelled before the model was touched: the new UV2 is there to be saved as before.
            if (!HoldsResult || outcome == UiJobOutcome.Cancelled) return;
            // What an earlier try put on a model is on it still.
            UvTransferTriedImports.Forget(paths.Where(path => UvTransferTriedImports.Entries(path).Count == 0));
            runProblem = outcome == UiJobOutcome.Failed
                ? title + " failed: " + error?.Message
                : title + " wrote nothing. The Console says why.";
        }

        /// <summary>
        /// Why nothing was saved: the meshes <paramref name="names"/> hold a new UV2 no FBX can take. With
        /// <paramref name="writesAny"/> others can be saved once these are unticked, in the list of meshes
        /// (<paramref name="meshList"/>) or, for a model of one mesh, in Fine-tuning.
        /// </summary>
        internal static string UnstoredWords(IReadOnlyList<string> names, bool writesAny, bool meshList)
        {
            bool one = names.Count == 1;
            string words = "Not saved: " + string.Join(", ", names.Take(NamedMeshes)) + (names.Count > NamedMeshes ? " and others" : "")
                + (one ? " does" : " do") + " not come from a model file. ";
            if (!writesAny) return words + "Only a mesh of an FBX can be saved.";
            return words + "Untick " + (one ? "it " : "them ") + TicksPlace(meshList) + ", then save again: " + (one ? "its" : "their") + " new UV2 is not kept.";
        }

        void DrawTryButton()
        {
            if (SavesToSidecar) return;
            EditorGUILayout.Space(UiTheme.RowGap);
            if (!UiActions.Button("Try UV2 on the Model",
                    "Reimport the model with the new lightmap UVs, to bake a test. They last until the model is imported again, on this "
                    + "computer only: no file of the project holds them. Save them before you build the game. Save UV2 into FBX still keeps them after it.\n"
                    + "The model's import settings change with it: Generate Lightmap UVs is turned off, since Unity's own UVs would take the new ones' place. "
                    + "Remove Saved UV2 puts it back.",
                    UiRole.Neutral, Busy ?? (HoldsResult ? null : "There is no new UV2 to try. Make the lightmap UVs first.")))
                return;
            runProblem = null;
            ApplyNow("Try UV2 on the Model");
            GUIUtility.ExitGUI();
        }

        // After an asset write: a result held before it and gone now was written by it.
        void NoteSaved()
        {
            heldWhenDrawn = false;
            bool written = heldAtWrite || triedOnModel && !applying && !fbxFiles.Any(UvTransferTriedImports.Holds);
            heldAtWrite = false;
            if (!written || HoldsResult) return;
            ForgetRunProblems();
            savedWords = SavedWords(applying, SavesToSidecar, SavedFileName(applying), DateTime.Now);
            // In the FBX for good, the import it was made for stays: nothing to put back any more. Beside the FBX or on the
            // model alone it can still be removed, and its import settings go back then.
            if (!applying) UvTransferInputPreparation.Keep(fbxFiles);
        }

        /// <summary>What a write did with the new UV2: <paramref name="applied"/>, stored for the model's import; else written into the FBX.</summary>
        internal static string SavedWords(bool applied, bool sidecar, string file, DateTime at)
        {
            string time = at.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            if (!applied) return "UV2 written into " + file + ", " + time + ".";
            return sidecar ? "UV2 saved in " + file + ", " + time + "."
                : "UV2 is on the model until its next import, " + time + ". No file holds it: save it to keep it.";
        }

        // ──────────────── Going back ────────────────

        void DrawGoBackButtons()
        {
            EditorGUILayout.Space(UiTheme.RowGap);
            bool copies = ctx.MeshEntries.Any(e => e != null && (e.wasWelded || e.wasEdgeWelded || e.repackedMesh != null || e.transferredMesh != null));
            if (UiActions.Button("Discard New UV2",
                    "Drop the new lightmap UVs that are not saved: the model shows its own again. Nothing in the project's files changes.",
                    UiRole.Danger, Busy ?? (copies ? null : "There is no new UV2 to discard.")))
            {
                DiscardNewUv2();
                GUIUtility.ExitGUI();
            }
            EditorGUILayout.Space(UiTheme.RowGap);
            if (UiActions.Button(SavedUv2Removal.Title, SavedUv2Removal.Tooltip,
                    UiRole.Danger, Busy ?? (savedUv2Fbx != null || triedOnModel ? null
                        : "No UV2 made here is saved beside the FBX. One written into the FBX is part of that file.")))
            {
                RemoveSavedUv2();
                GUIUtility.ExitGUI();
            }
            if (!ImportLeftOff) return;
            EditorGUILayout.Space(UiTheme.RowGap);
            if (UiActions.Button("Put Import Settings Back",
                    "Turn on again what was turned off in the model's import settings for new UVs, as it was: " + turnedOffWords + ". The model is imported again.",
                    UiRole.Neutral, Busy ?? ctx.ModelKeptBy))
            {
                PutImportSettingsBack();
                GUIUtility.ExitGUI();
            }
            UiStatus.Note("Still off since the UVs they were turned off for are gone: " + turnedOffWords + ".");
        }

        void DiscardNewUv2()
        {
            ResetWorkingCopies();
            ForgetRunProblems();
            ReadTurnedOff();
            // The run before may have turned import settings off for nothing now: offered back, never done unasked. Left off,
            // or while another tab holds work the import would take, the button under this one puts them back later.
            if (ImportLeftOff && ctx.ModelKeptBy == null && UiDialogs.Ask("Import settings", "To make the UVs, the model was reimported with import settings turned off: "
                    + turnedOffWords + ". Put them back as they were?", "Put Them Back", "Leave Them Off"))
                PutImportSettingsBack();
        }

        void PutImportSettingsBack()
        {
            if (SavedUv2Removal.ReimportShown(ctx, "Put import settings back", turnedOff, UvTransferInputPreparation.PutBack, () =>
                {
                    RefreshModel();
                    ModelReadAgain();
                })) return;
            // The button is off while other work holds the editor; work that began since then is said here, not in the log alone.
            ForgetRunProblems();
            runProblem = "The import settings are not put back yet. " + (UiJob.BusyReason ?? "Other work holds the editor: try again when it is over.");
        }

        void RemoveSavedUv2()
        {
            if (!HasModel) return;
            var files = SavedUv2Removal.Files(fbxFiles);
            if (files.Count == 0)
            {
                // Taken away meanwhile, by a pull: the tab only has not heard of it.
                ReadUv2Place();
                return;
            }
            if (!SavedUv2Removal.Ask(ctx, files, ctx.UnsavedIn(files) ?? OwnUnsaved) || SavedUv2Removal.Start(ctx, files)) return;
            ForgetRunProblems();
            runProblem = SavedUv2Removal.NotStarted;
        }

        /// <summary>
        /// The saved UV2 of the model went, by this tab's button or the one over the canvas (<see cref="SavedUv2Removal"/>),
        /// and the model was read again.
        /// </summary>
        internal void AfterSavedUv2Removed() => ModelReadAgain();

        // The model was imported and read again at the user's word: what was held went with it, and is not lost unawares.
        void ModelReadAgain()
        {
            ForgetRunProblems();
            OnRefresh();
            RequestRepaint?.Invoke();
        }

        // What another model in the place of this one would lose: every tab's work, not this one's alone.
        string UnsavedOver(GameObject next) => ctx.UnsavedWork(next) ?? OwnUnsaved;

        string OwnUnsaved => HoldsResult ? UnsavedWords : null;

        /// <summary>
        /// Before the tab itself takes the model <paramref name="next"/>: true when nothing unsaved is held of this one, or
        /// the user lets it go.
        /// </summary>
        bool MayDropResult(GameObject next)
        {
            string unsaved = UnsavedOver(next);
            if (unsaved == null) return true;
            if (!UiDialogs.Ask("Not saved yet", "This model holds work that is in no file yet: " + unsaved
                    + ". Another model takes its place here. Drop the work and go on?", "Drop It", CancelButton)) return false;
            ctx.DropUnsavedWork(next);
            return true;
        }

        /// <summary>Before a sweep of the Diagnostics tab makes UVs of its own on this model: true when no new ones are held or the user lets them go.</summary>
        internal bool MayDropNewUvs() => !HoldsResult || UiDialogs.Ask("New UV2 not saved",
            "This model has new lightmap UVs that are not saved. A sweep makes its own in their place. Drop them and go on?", "Drop Them", CancelButton);
    }
}
