// CollisionMeshTool.Result.cs — what Generate made: of what, whether that still stands, where it was saved, and
// what comes after the save.
//
// A result is made of a model's meshes at the settings and the plan of one moment. While all of that stands it can
// be saved; once a setting, a method or the model changed, what is on screen is something else, and the save waits
// for another Generate. It is dropped only when the meshes it was made of are gone: an Undo, a refresh or a click on
// the same model leaves it. Under it stand the collision meshes the model has already, with what each still needs.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class CollisionMeshTool : IUvToolSave, IUvToolUnsaved
    {
        /// <summary>What a result was made of, as it stood when its job began.</summary>
        sealed class MadeOf
        {
            internal CollisionMode mode;
            internal int level, group;
            // The meshes it needs to be saved, the settings (a plan, or the mode's values), and all of the model it read.
            internal string meshes, settings, model;
            internal string name;
        }

        const string SettingsChangedWords = "The settings changed: press Generate first";
        const string ModelChangedWords = "The model changed: press Generate first";

        // Null for no result, and for one put here by hand (a test), which counts as unchanged.
        MadeOf resultOf;
        // Why the result is not what stands now, null while it is.
        string resultChanged;
        // Its meshes are in memory only: neither in the FBX nor in the sidecar.
        bool unsaved;
        // The model meshes the job in flight reads; null while the job is a save, which no refresh stops.
        string jobMeshes;
        // How the last save of this result ended, and what became of a result that had to go.
        UiState saveState;
        string saveWords, droppedWords;
        // Whether the model's own FBX holds it, or only a new file it was exported to.
        bool savedToFile, savedToNewFile;
        // A save is on: its import tells the window of changed meshes, which are the result's own doing.
        bool saving;

        bool HasResult => generatedMeshes.Count > 0 || lastResults.Count > 0 || lastReport.Count > 0;

        MadeOf Now() => new MadeOf
        {
            mode = mode, level = ctx.SourceLodIndex, group = ctx.LodGroup.GetInstanceID(), meshes = MeshesKey(), settings = SettingsKey(),
            model = ModelKey(), name = ctx.LodGroup.name,
        };

        // The model and each entry's mesh, by identity: what a result is saved against. Not the level it is made from,
        // which is a setting.
        string MeshesKey()
        {
            if (ctx?.LodGroup == null) return null;
            unchecked
            {
                int hash = ctx.LodGroup.GetInstanceID();
                if (ctx.MeshEntries != null)
                    foreach (var entry in ctx.MeshEntries)
                    {
                        var mesh = entry.originalMesh != null ? entry.originalMesh : entry.fbxMesh;
                        hash = hash * 31 + (mesh != null ? mesh.GetInstanceID() : 0);
                        hash = hash * 31 + (entry.include ? 1 : 0) + entry.lodIndex * 2;
                    }
                return hash.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        // What the generator is asked for, in the mode that is shown.
        string SettingsKey()
        {
            if (mode == CollisionMode.Parts) return JsonUtility.ToJson(plan);
            string keeps = KeepsExisting ? "|keep" : "";
            if (mode == CollisionMode.Simplified)
                return FormattableString.Invariant($"{simplifyTriangles}|{simplifyMaxError:R}|{simplifyFeatureAngle:R}|{openMeshes}") + keeps;
            var s = ConvexSettings();
            return FormattableString.Invariant($"{s.engine}|{s.openMeshes}|{s.concavity:R}|{s.maxHulls}|{s.resolution}|{s.maxVertsPerHull}|{s.minVolumePerHull:R}|{s.maxRecursionDepth}|") +
                   FormattableString.Invariant($"{s.shrinkWrap}|{s.fillMode}|{s.minEdgeLength}|{s.findBestPlane}|{s.groupNearbyParts}|{s.partMergeDistance:R}|{s.partMergeAngle:R}|") +
                   FormattableString.Invariant($"{s.prepareElements}|{s.boxFillThreshold:R}|{s.elementFitError:R}|{s.elementRemeshResolution}|{s.elementTargetTriangles}|") +
                   FormattableString.Invariant($"{s.preferSimpleShapes}|{s.shapeFitError:R}|{s.projectionThicknessRatio:R}|{s.maxClosedGap:R}") + keeps;
        }

        // The model as the generator reads it. Parts are put together by where their nodes stand; in the other modes a
        // mesh is made on its own, and only its contents count.
        string ModelKey()
        {
            if (mode == CollisionMode.Parts) return PartsModelKey();
            var key = new System.Text.StringBuilder(MeshesKey());
            if (ctx.MeshEntries != null)
                foreach (var entry in ctx.MeshEntries)
                    key.Append('|').Append(LodSourceCache.Stamp(entry.originalMesh != null ? entry.originalMesh : entry.fbxMesh));
            return key.ToString();
        }

        /// <summary>Holds the result against what stands now. Never from a pass of drawing: it reads the model.</summary>
        void LookAtResult()
        {
            string words = null;
            if (resultOf != null && ctx?.LodGroup != null && HasResult)
            {
                if (resultOf.mode != mode || resultOf.level != ctx.SourceLodIndex || resultOf.settings != SettingsKey()) words = SettingsChangedWords;
                else if (resultOf.model != ModelKey()) words = ModelChangedWords;
            }
            if (words == resultChanged) return;
            resultChanged = words;
            Repaint();
        }

        // Seconds between two looks from the editor's update: a node moved in the scene raises no event of its own.
        const double ResultLookSeconds = .25;
        double resultNextLook;

        void ResultStep()
        {
            KeepPlanWhenDue();
            // A save that ended without its last word (its job failed) holds nothing back any more.
            if (saving && !Busy && !UvProgress.IsActive && ctx?.Assets?.Saving != true) saving = false;
            double now = EditorApplication.timeSinceStartup;
            if (now < resultNextLook || !IsActive || Busy || saving) return;
            resultNextLook = now + ResultLookSeconds;
            if (resultOf != null) LookAtResult();
        }

        string seenModel;

        /// <summary>
        /// The window read its model again (another one, an Undo, a save): what was made of meshes that are no longer
        /// the shown ones goes, the rest stays.
        /// </summary>
        void CheckModel()
        {
            if (saving) return;
            string meshes = MeshesKey();
            if (Busy && jobMeshes != null && jobMeshes != meshes) CancelJob();
            string model = ctx?.LodGroup != null ? meshes + "/" + Stamps() : null;
            if (model != seenModel)
            {
                seenModel = model;
                StopPreview();
                DropPreview();
                previewStoppedKey = null;
                previewNow = null;
                ForgetElements();
                partRowsStale = true;
                droppedWords = null;
                if (ctx?.LodGroup != removeOf) removeWords = null;
                if (ctx?.LodGroup != collidersOf) collidersWords = null;
            }
            if (HasResult && (resultOf == null || resultOf.meshes != meshes)) DropResult();
            LookAtResult();
        }

        // Whether any mesh of the model was edited in place, on any level.
        string Stamps()
        {
            var stamps = new System.Text.StringBuilder();
            if (ctx.MeshEntries != null)
                foreach (var entry in ctx.MeshEntries)
                    stamps.Append(LodSourceCache.Stamp(entry.originalMesh != null ? entry.originalMesh : entry.fbxMesh)).Append('|');
            return stamps.ToString();
        }

        // The result cannot stay. When it was not saved, the place where it stood says what became of it.
        void DropResult()
        {
            string words = null;
            if (unsaved && resultOf != null)
                words = ctx?.LodGroup == null || ctx.LodGroup.GetInstanceID() != resultOf.group
                    ? $"The collision meshes made for '{resultOf.name}' were dropped: another model is shown. Select '{resultOf.name}' and press Generate to make them again."
                    : "The result was dropped: the model's meshes are not the ones it was made of any more. Press Generate to make it again.";
            DestroyGeneratedMeshes();
            droppedWords = words;
            SceneView.RepaintAll();
            Repaint();
        }

        // With the meshes goes everything said about them.
        void ForgetResult()
        {
            resultOf = null;
            resultChanged = null;
            unsaved = false;
            savedToFile = savedToNewFile = false;
            saveWords = null;
            droppedWords = null;
        }

        // ── What the window asks ──

        string IUvToolSave.SaveNote => "Writes the collision meshes into the model's FBX as _COL objects. The rest of the file stays as it is. They become colliders in the next step, Make Colliders.";

        string IUvToolSave.SaveBlockedBy => ResultBlockedBy ?? NoFileWords;

        /// <summary>Why the result is not one to save, whatever file its meshes are of; null when it is.</summary>
        internal string ResultBlockedBy
        {
            get
            {
                if (ctx?.LodGroup == null) return "Select a model with a LODGroup first";
                if (!HasResult) return "Nothing to save yet: press Generate";
                return resultChanged ?? (generatedMeshes.Count == 0 && !HasRemovals ? "Nothing to save: the result has no collision mesh" : null);
            }
        }

        (int version, int results, int level, int read) noFileOf = (-1, 0, 0, 0);
        string noFileWords;

        // Why the result has no file to go into, or null. Asked while drawing, so looked up once for a result and a read of
        // the model: which file a mesh is in is asked of Unity.
        string NoFileWords
        {
            get
            {
                if (ctx?.MeshEntries == null) return null;
                var now = (resultVersion, lastResults.Count, ctx.SourceLodIndex, refreshCount);
                if (now == noFileOf) return noFileWords;
                noFileOf = now;
                noFileWords = null;
                foreach (var result in lastResults)
                    if (FileOf(result) == null)
                    {
                        noFileWords = $"The mesh '{result.meshName}' comes from no FBX file, and collision is saved into the model's FBX";
                        break;
                    }
                if (lastResults.Count == 0 && HasRemovals && !RemovalFiles().Any()) noFileWords = "The model comes from no FBX file, and collision is saved into the model's FBX";
                return noFileWords;
            }
        }

        string IUvToolUnsaved.Unsaved => unsaved ? "the collision meshes made" : null;

        void IUvToolUnsaved.DropUnsaved()
        {
            CancelJob();
            DestroyGeneratedMeshes();
            SceneView.RepaintAll();
            Repaint();
        }

        // ── The save's end ──

        const string CancelledWords = "Not saved: the save was cancelled, no file was changed";

        // Said in the log for whoever looks there, and in the tab, where the user pressed the button.
        void Refuse(string words, string log)
        {
            saving = false;
            UvtLog.Warn(log);
            saveState = UiState.Error;
            saveWords = "Not saved: " + words;
            Repaint();
        }

        void SaveEnded(int version, int files)
        {
            saving = false;
            // The result the save was of is gone: nothing here speaks of it.
            if (version != resultVersion) return;
            var end = ctx.Assets.LastToolSave;
            var done = Done(end);
            if (end.cancelled && done.Count == 0)
            {
                saveState = UiState.NotRun;
                saveWords = CancelledWords;
            }
            else if (done.Count == 0)
            {
                saveState = UiState.Error;
                saveWords = "Not saved: the FBX was not written. The Console says why";
            }
            else
            {
                string time = TimeNow;
                saveState = done.Count < files || end.unfinished.Count > 0 ? UiState.Warning : UiState.Ok;
                saveWords = end.written.Count + end.unfinished.Count == 0
                    ? $"{Files(done)} already held this collision, {time}"
                    : $"Saved into {Files(done)}, {time}";
                saveWords += LeftToSay(end, files);
                unsaved = done.Count < files && unsaved;
                var own = SidecarStore.FbxPaths(ctx.MeshEntries);
                bool intoModel = done.Exists(path => own.Contains(path, StringComparer.OrdinalIgnoreCase));
                savedToFile |= intoModel;
                savedToNewFile = !intoModel;
                KeepPlan();
                // Saved with the collision, where the project keeps a sidecar: then it needs no file of its own.
                CollisionMeshToolPlans.Save(CollisionMeshToolPlans.PathOf(planModel), plan, SidecarStore.CollisionPlanOf(planModel));
                StandsAsSaved();
                // The import gives the model its new nodes a moment later: they are no change of it either.
                Later(() => { if (version == resultVersion) StandsAsSaved(); });
            }
            existingStale = true;
            Repaint();
        }

        // The save put the collision under the model: that is the result's own doing, not a change that makes it old.
        void StandsAsSaved()
        {
            if (resultOf == null || ctx?.LodGroup == null || resultOf.group != ctx.LodGroup.GetInstanceID()) return;
            partRowsStale = existingStale = true;
            previewHierarchy++;
            resultOf.meshes = MeshesKey();
            if (resultOf.mode == mode && resultOf.settings == SettingsKey())
            {
                resultOf.model = ModelKey();
                if (madeKey != null) previewNow = madeKey = PreviewKey();
            }
            seenModel = resultOf.meshes + "/" + Stamps();
            LookAtResult();
        }

        // The files that hold now what the save was to put into them: also one written without an import setting it needed.
        static List<string> Done(MeshAssetOperations.ToolSaveEnd end) => end.written.Concat(end.unfinished).Concat(end.upToDate).ToList();

        // What did not go as asked, after the words of what did.
        static string LeftToSay(MeshAssetOperations.ToolSaveEnd end, int files)
        {
            string words = end.unfinished.Count > 0 ? $". An import setting of {Files(end.unfinished)} could not be set: the Console says which" : "";
            int missing = files - Done(end).Count;
            return missing > 0 ? words + $". {CountOf(missing, "file was", "files were")} not written: the Console says why" : words;
        }

        /// <summary>How a save that took the collision out of <paramref name="files"/> files ended, as the tab words it.</summary>
        internal static (UiState state, string words) RemovedWords(MeshAssetOperations.ToolSaveEnd end, int files, string time)
        {
            var done = Done(end);
            if (done.Count > 0)
                return (done.Count < files || end.unfinished.Count > 0 ? UiState.Warning : UiState.Ok, $"Taken out of {Files(done)}, {time}" + LeftToSay(end, files));
            return end.cancelled ? (UiState.NotRun, "Not removed: the save was cancelled, no file was changed")
                : (UiState.Error, "Not removed: the FBX was not written. The Console says why");
        }

        static string Files(IEnumerable<string> paths)
        {
            var names = paths.Select(System.IO.Path.GetFileName).ToList();
            return names.Count == 1 ? names[0] : names.Count + " files";
        }

        // The time a line in the tab is of.
        static string TimeNow => DateTime.Now.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);

        static string CountOf(int count, string one, string many) => count == 1 ? "1 " + one : count + " " + many;

        // ── Drawing ──

        void DrawResult() => UiSection.Draw("Result", () =>
        {
            if (resultChanged != null)
                UiStatus.Line(UiState.Stale, "Of before the last change: it cannot be saved until you press Generate again.");
            if (saveWords != null) UiStatus.Line(saveState, saveWords);
            // The key of the views' colours stands with what they show: here for the result, over Generate for the preview.
            if (!PreviewShown) DrawMethodKey();
            foreach (var node in lastReport) DrawReportNode(node);
            if (CollisionReport.Says(modelBudget))
                UiStatus.Line(modelBudget.Over ? UiState.Warning : UiState.Ok, CollisionReport.Line(modelBudget));
            foreach (var made in handMadeReport) UiStatus.Line(UiState.Warning, CollisionReport.Line(made), made.name);
            if (lastResults.Any(r => r.elementReports != null && r.elementReports.Count > 0 || r.shapeReports != null)
                && UiSection.Fold("Collision.Details", "Shape analysis", false, "boxes, profiles, hulls per group"))
                DrawDetails();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Copy Report", "Copy the lines above as text, for a message or a task."))
                    EditorGUIUtility.systemCopyBuffer = CollisionReport.Text(lastReport, handMadeReport, modelBudget);
                if (UiActions.Button("Clear Result", "Drop the meshes Generate made. The scene and the FBX are not touched.", UiRole.Danger, JobBlockedBy))
                    Later(() =>
                    {
                        DestroyGeneratedMeshes();
                        SceneView.RepaintAll();
                        Repaint();
                    });
            }
            if (savedToFile) DrawMakeColliders(true);
            else if (savedToNewFile)
                UiStatus.Note("Next: put the new file's model into the scene, select it, and make colliders of its collision meshes. The model selected now has none in its own file: Overwrite FBX puts them there.");
            else if (generatedMeshes.Count > 0)
                UiStatus.Note("Next: 1. Overwrite FBX at the foot of this column puts these meshes into the file. 2. Make colliders of them: the button for it stands here after the save.");
        });

        // ── The colliders ──

        // How the last Make Colliders ended, and how many collision meshes it left with none; for the model it was of.
        LODGroup collidersOf;
        UiState collidersState;
        string collidersWords;
        int collidersLeft;

        // The tab makes meshes; what collides is a component on the model in the scene. Prepare's step Colliders makes
        // it, run here on its own: for every collision mesh, whether one of the project's recipes takes the model or not.
        void DrawMakeColliders(bool saved)
        {
            if (collidersWords != null) UiStatus.Line(collidersState, collidersWords);
            if (bareMeshes == 0)
            {
                if (collidersWords != null) return;
                if (unnamedWords != null) UiStatus.Line(UiState.Warning, unnamedWords);
                else if (existingObjects.Exists(o => o.collides)) UiStatus.Line(UiState.Ok, "Every collision mesh under this model has its collider.");
                else if (colliderOn != null) UiStatus.Line(UiState.Ok, $"The model collides by the collider on {colliderOn}.");
                else UiStatus.Note("The file has the collision meshes now, but this object in the scene has none of them under it. Put the model's file into the scene, select that object, and make their colliders here.");
                return;
            }
            UiStatus.Note(saved ? "The file has the collision meshes now, but nothing collides with them yet: they need collider components."
                : "Nothing collides with a collision mesh that has no collider component.");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Make Colliders",
                        "Gives every collision mesh under this model in the scene its collider: a Mesh Collider, convex for a hull; a hull shaped like a box, a sphere or a capsule gets that simple collider. " +
                        "The largest one goes on the model's root, and the collision meshes are no longer drawn. Only this object in the scene changes, not its file or its prefab. Undo takes it back.",
                        UiRole.Apply, MakeCollidersBlockedBy))
                    Later(MakeColliders);
                if (!MeshLabProjectSettings.Instance.disabledToolIds.Contains(PrepareId) && UiActions.Button("Open Prepare…",
                        "Selects this model and opens the tab Prepare, where colliders are one step of several. Its Apply does every step ticked there, not the colliders alone: " +
                        "it checks the model and can change its FBX, its import settings, its materials and the object itself (its name, Static). Untick what you do not want. " +
                        "A model that none of the project's recipes is for needs a recipe there first."))
                    Later(OpenPrepare);
            }
        }

        const string PrepareId = "prepare";

        string MakeCollidersBlockedBy => JobBlockedBy ??
            (EditorUtility.IsPersistent(ctx.LodGroup.gameObject) ? "The model is an asset, not a scene object: put it into the scene and select it there"
                : unsaved ? "Save the result first, or clear it: the save changes the collision meshes" : null);

        void OpenPrepare()
        {
            if (ctx?.LodGroup == null) return;
            Selection.activeGameObject = ctx.LodGroup.gameObject;
            UvToolHub.OpenWithTool(PrepareId);
        }

        void MakeColliders()
        {
            // Asked again: a run may have begun since the click.
            if (ctx?.LodGroup == null || MakeCollidersBlockedBy != null) return;
            var job = MakeCollidersJob();
            if (job == null) return;
            jobMeshes = null;
            Run(job);
        }

        /// <summary>
        /// A job that gives every collision mesh under the model in the scene its collider, by Prepare's step Colliders
        /// alone; null with none to give.
        /// </summary>
        internal UiJob MakeCollidersJob()
        {
            var model = ctx.LodGroup;
            ReadExisting();
            if (bareMeshes == 0 || !model.gameObject.scene.IsValid()) return null;
            var chain = new PrepareChain(null, null, new IPrepareStep[] { CollidersStep(model.gameObject) });
            var targets = new[] { (PrepareTarget.ForSceneObject(model.gameObject), chain) };
            LookAtResult();
            int bare = bareMeshes, version = resultVersion;
            // The colliders are no change of a result that is in the file: only one that stood stays so.
            bool stood = resultChanged == null && savedToFile && !unsaved;
            return PrepareJob.Make("Make colliders", targets, true, (outcome, results) =>
            {
                ReadExisting();
                if (ctx?.LodGroup == model)
                {
                    collidersOf = model;
                    collidersLeft = bareMeshes;
                    (collidersState, collidersWords) = CollidersMade(outcome, bare, bareMeshes, results.Any(result => result.Level >= PrepareLevel.Warning),
                        TimeNow);
                    if (stood && version == resultVersion) StandsAsSaved();
                }
                Repaint();
            });
        }

        /// <summary>How Make Colliders ended: how many collision meshes had none before it, and how many have none now.</summary>
        internal static (UiState state, string words) CollidersMade(UiJobOutcome outcome, int before, int left, bool warned, string time)
        {
            if (left <= 0)
                return (warned ? UiState.Warning : UiState.Ok,
                    (before == 1 ? "The collision mesh has its collider" : $"All {before} collision meshes have their colliders") + $", {time}" + (warned ? ". The Console says what to look at" : ""));
            if (left < before) return (UiState.Warning, $"{before - left} of {before} collision meshes have their colliders, {time}. The Console says what happened to the others");
            return outcome == UiJobOutcome.Cancelled ? (UiState.NotRun, "No colliders were made: cancelled") : (UiState.Error, "No colliders were made. The Console says why");
        }

        // The step as the recipe for the model sets it (which surface a collider gets), as it is where there is no such
        // recipe; for every collision mesh of the model, however deep it stands.
        static ColliderStep CollidersStep(GameObject model)
        {
            var target = PrepareTarget.ForSceneObject(PrepareTarget.InstanceRoot(model));
            var recipe = target != null ? PrepareRecipes.Match(PrepareRecipes.Subjects(target), MeshLabProjectSettings.Instance.recipes).recipe : null;
            var step = recipe?.Steps().OfType<ColliderStep>().FirstOrDefault() ?? new ColliderStep();
            step.AnyDepth = true;
            return step;
        }

        static UiState ReportState(CollisionReport.Node node)
        {
            if (CollisionReport.Failed(node)) return UiState.Error;
            if (CollisionReport.HasWarning(node)) return UiState.Warning;
            return CollisionReport.Empty(node) && node.built != CollisionReport.Built.Apart ? UiState.Skipped : UiState.Ok;
        }

        static void DrawReportNode(CollisionReport.Node node)
        {
            UiStatus.Line(ReportState(node), CollisionReport.Headline(node), node.mesh);
            foreach (var line in CollisionReport.Remarks(node)) UiStatus.Note(line);
        }

        void DrawDetails()
        {
            foreach (var r in lastResults)
            {
                GUILayout.Label(r.hierarchyPath ?? r.meshName, EditorStyles.miniBoldLabel);
                if (r.shapeReports != null)
                    foreach (var shape in r.shapeReports)
                    {
                        string fit = shape.sampledError >= 0 ? UiNumber.Of(shape.sampledError, "0.#%") : "n/a";
                        GUILayout.Label(new GUIContent($"  Group {shape.groupIndex + 1}: {ShapeWords(shape.kind)}, up to {fit} of its size off", shape.detail), EditorStyles.miniLabel);
                    }
                if (r.elementReports == null) continue;
                foreach (var element in r.elementReports)
                {
                    string fill = element.boxFill >= 0 ? $"fills {UiNumber.Of(element.boxFill, "0%")} of its box" : "open or not valid as a solid";
                    GUILayout.Label(new GUIContent(
                        $"  Group {element.groupIndex + 1}, piece {element.elementIndex + 1}: {fill}, {PreparedWords(element.preparation)}, {UiNumber.Count(element.sourceTriangles)} → {UiNumber.Count(element.preparedTriangles)} tris",
                        $"Size along its own axes: {element.principalSize}. Off by up to {UiNumber.Of(element.sampledError, "0.##%")} of its size. {element.detail}"), EditorStyles.miniLabel);
                }
            }
        }

        static string ShapeWords(CollisionMeshBuilder.ShapeKind kind) => kind == CollisionMeshBuilder.ShapeKind.Box ? "a box"
            : kind == CollisionMeshBuilder.ShapeKind.Projected ? "an extruded outline" : "cut in 3D";

        static string PreparedWords(CollisionMeshBuilder.ElementPreparation preparation)
        {
            switch (preparation)
            {
                case CollisionMeshBuilder.ElementPreparation.Box: return "a box in its place";
                case CollisionMeshBuilder.ElementPreparation.RemeshDecimate: return "rebuilt and simplified";
                case CollisionMeshBuilder.ElementPreparation.Decimate: return "simplified";
                default: return "as it is";
            }
        }

        // ── The collision the model has ──

        struct ExistingObject
        {
            internal string name, info;
            // It has a collider, or one is made of it elsewhere; how many of its meshes have none, and how many have none
            // and are not named as collision, so that they get none.
            internal bool collides;
            internal int bare, unnamed;
        }

        // The collision objects under the model and in its file, read on an event, never while drawing.
        readonly List<ExistingObject> existingObjects = new List<ExistingObject>();
        int existingInFile;
        // The meshes whose collision only the sidecar keeps: its FBX has no collision mesh.
        int keptBeside;
        // Of them, the meshes that nothing collides with, and those that get no collider for their names, in words; and the
        // first object of the model with a collider, in words.
        int bareMeshes;
        string unnamedWords, colliderOn;
        // How the last Remove from FBX ended; for the model it was of.
        LODGroup removeOf;
        UiState removeState;
        string removeWords;
        bool existingStale = true;

        void DrawExisting()
        {
            if (existingObjects.Count == 0 && existingInFile == 0 && keptBeside == 0 && removeWords == null && (collidersWords == null || savedToFile)) return;
            UiSection.Gap();
            UiSection.Draw("Already in the Model", () =>
            {
                bool any = existingObjects.Exists(o => o.collides);
                if (existingObjects.Count > 0)
                {
                    UiStatus.Line(bareMeshes > 0 || unnamedWords != null ? UiState.Warning : UiState.Ok, CountOf(existingObjects.Count, "collision object in the scene", "collision objects in the scene") +
                        (bareMeshes == 0 ? any ? ", with colliders" : "" : any ? $", {CountOf(bareMeshes, "mesh", "meshes")} with no collider yet" : ", no collider yet"));
                    if (unnamedWords != null) UiStatus.Line(UiState.Warning, unnamedWords);
                    if (UiSection.Fold("Collision.Existing", "Objects", false, $"{existingObjects.Count}"))
                        foreach (var existing in existingObjects)
                            GUILayout.Label(new GUIContent($"  {existing.name}: {existing.info}", existing.name), EditorStyles.miniLabel);
                }
                else if (colliderOn != null && (existingInFile > 0 || collidersWords != null))
                    UiStatus.Line(UiState.Ok, $"The model collides by the collider on {colliderOn}" +
                        (existingInFile > 0 ? $"; {CountOf(existingInFile, "collision mesh", "collision meshes")} in the FBX" : ""));
                else UiStatus.Line(UiState.NotRun, existingInFile == 0 ? "The model has no collision mesh"
                    : $"None in the scene, {CountOf(existingInFile, "collision mesh", "collision meshes")} in the FBX");
                if (keptBeside > 0)
                    UiStatus.Note(KeptBesideWords(keptBeside, existingInFile));
                if (!savedToFile && (bareMeshes > 0 || collidersWords != null)) DrawMakeColliders(false);
                if (removeWords != null) UiStatus.Line(removeState, removeWords);
                using (new EditorGUILayout.HorizontalScope())
                {
                    string asset = EditorUtility.IsPersistent(ctx.LodGroup.gameObject) ? "The model is an asset, not a scene object" : null;
                    if (UiActions.Button("Remove from Scene",
                            $"Deletes {(existingObjects.Count == 1 ? "the collision object" : $"all {existingObjects.Count} collision objects")} under this model in the scene, also ones made by hand. The FBX keeps them. Undo brings them back.",
                            UiRole.Danger, existingObjects.Count == 0 ? "There is no collision object under the model in the scene" : asset))
                        Later(RemoveFromScene);
                    if (UiActions.Button("Remove from FBX…", RemoveFromFileTooltip, UiRole.Danger, RemoveFromFileBlockedBy))
                        Later(RemoveFromFile);
                }
            }, "The collision meshes this model has now, made here or by hand: objects whose names end in _COL.", "Collision.AlreadyInModel");
        }

        // The collision of a model can be in one of its files and only beside another: "the FBX has none" is said of the second.
        internal static string KeptBesideWords(int kept, int inFile) => $"The collision of {CountOf(kept, "mesh", "meshes")} is still kept beside " + (inFile == 0
            ? "the FBX (_uv2data.asset), though the FBX has none. Remove from FBX… drops it."
            : "another FBX of this model (_uv2data.asset), which has none itself. Remove from FBX… drops it too.");

        string RemoveFromFileTooltip
        {
            get
            {
                if (existingInFile == 0 && keptBeside > 0)
                    return "Drops the collision kept beside the FBX (_uv2data.asset); it asks first. The FBX has no collision mesh and is not changed. " +
                        "The settings the collision was made by stay. Undo does not bring it back.";
                string all = existingInFile == 0 ? "every collision mesh" : existingInFile == 1 ? "the collision mesh" : $"all {existingInFile} collision meshes";
                return $"Takes {all} out of the model's FBX, also ones made by hand, and drops any collision kept beside it (_uv2data.asset); it asks before the file is changed. " +
                    "The file is written anew, so Undo does not bring them back. A Mesh Collider that uses one of them is left without a mesh.";
            }
        }

        string RemoveFromFileBlockedBy
        {
            get
            {
                if (existingInFile == 0) return keptBeside == 0 ? "The model's FBX has no collision mesh, and none is kept beside it" : JobBlockedBy;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
                return JobBlockedBy;
#else
                return "The FBX Exporter package is not installed";
#endif
            }
        }

        // Read once after the hierarchy changed (an event), not on every repaint.
        void ReadExisting()
        {
            existingStale = false;
            existingObjects.Clear();
            existingInFile = keptBeside = bareMeshes = 0;
            unnamedWords = colliderOn = null;
            if (ctx?.LodGroup == null) return;
            // A collision mesh is often the mesh of a collider on the model's root, not on its own node.
            var users = new Dictionary<Mesh, string>();
            var instance = PrepareTarget.InstanceRoot(ctx.LodGroup.gameObject);
            var files = SidecarStore.FbxPaths(ctx.MeshEntries);
            var source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(instance);
            bool ofFile = source != null && files.Contains(AssetDatabase.GetAssetPath(source));
            foreach (var collider in instance.GetComponentsInChildren<Collider>(true))
            {
                if (colliderOn == null && Collides(collider) && (ofFile || OfModel(collider, files)))
                    colliderOn = collider.transform == ctx.LodGroup.transform ? "its root" : $"'{collider.name}'";
                if (collider is MeshCollider of && of.sharedMesh != null && !users.ContainsKey(of.sharedMesh)) users[of.sharedMesh] = of.name;
            }
            foreach (var go in FindExistingCollisionObjects(ctx.LodGroup.transform))
            {
                var one = ExistingInfo(go, users);
                existingObjects.Add(one);
                bareMeshes += one.bare;
            }
            unnamedWords = UnnamedWords(existingObjects.FindAll(one => one.unnamed > 0));
            // Made, and then taken back by an Undo or by hand: the words are not true any more.
            if (bareMeshes > collidersLeft || collidersLeft == 0 && colliderOn == null) collidersWords = null;
            CountInFiles(files);
        }

        // The collision meshes in the model's files, and what is kept beside a file that has none.
        void CountInFiles(List<string> files)
        {
            foreach (string fbx in files)
            {
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbx);
                int inFile = model != null ? FindExistingCollisionObjects(model.transform).Count : 0;
                existingInFile += inFile;
                if (inFile == 0) keptBeside += SidecarStore.CollisionCount(fbx);
            }
        }

        // In a prefab of more than this model (a house and what stands in it) a collider is the model's when it is on or under
        // it, or made of a mesh of its file.
        bool OfModel(Collider collider, List<string> files) => collider.transform.IsChildOf(ctx.LodGroup.transform)
            || collider is MeshCollider made && files.Contains(AssetDatabase.GetAssetPath(made.sharedMesh));

        // Make Colliders goes by the names: a mesh under a collision object that has another kind of name gets none.
        static string UnnamedWords(List<ExistingObject> holders)
        {
            if (holders.Count == 0) return null;
            int count = holders.Sum(holder => holder.unnamed);
            string which = $"{CountOf(count, "mesh", "meshes")} under {PrepareRunStamp.Named(holders.ConvertAll(holder => holder.name))}";
            return count == 1 ? $"{which} is not named as collision, so it gets no collider. Give its object, not only the mesh, a name that ends in _COL in the 3D program."
                : $"{which} are not named as collision, so they get no collider. Give their objects, not only the meshes, names that end in _COL in the 3D program.";
        }

        // A collision object in words: its triangles, and the collider that is made of it.
        static ExistingObject ExistingInfo(GameObject go, Dictionary<Mesh, string> users)
        {
            long triangles = 0;
            int meshes = 0, bare = 0, unnamed = 0;
            string user = null;
            foreach (var filter in go.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null) continue;
                meshes++;
                triangles += TriangleCount(filter.sharedMesh);
                bool used = users.TryGetValue(filter.sharedMesh, out string by);
                if (user == null) user = by;
                if (used || Collides(filter.gameObject)) continue;
                if (MeshNaming.IsCollision(filter.name)) bare++;
                else unnamed++;
            }
            var kinds = new List<string>();
            foreach (var collider in go.GetComponentsInChildren<Collider>(true))
            {
                var mesh = collider as MeshCollider;
                if (mesh != null && mesh.sharedMesh == null) continue;
                // A node whose mesh was taken off keeps its collider: its triangles are the collider's.
                if (mesh != null && meshes == 0) triangles += TriangleCount(mesh.sharedMesh);
                string kind = mesh != null ? mesh.convex ? "convex Mesh Collider" : "Mesh Collider" : ObjectNames.NicifyVariableName(collider.GetType().Name);
                if (!kinds.Contains(kind)) kinds.Add(kind);
            }
            string size = triangles == 0 ? "" : FormattableString.Invariant($"{triangles:N0} tris") + (meshes > 1 ? $" in {meshes} meshes" : "") + ", ";
            return new ExistingObject
            {
                name = go.name, collides = kinds.Count > 0 || user != null, bare = bare, unnamed = unnamed,
                info = size + (kinds.Count > 0 ? string.Join(" and ", kinds) : user != null ? $"used by the Mesh Collider on '{user}'"
                    : meshes > 0 ? "mesh, no collider yet" : "empty") + (bare > 0 && (kinds.Count > 0 || user != null) ? $", {bare} of {meshes} with no collider yet" : "") +
                    (unnamed > 0 ? $", {unnamed} of {meshes} not named as collision" : ""),
            };
        }

        // Whether an object has a collider that stops things: not a trigger, nor a Mesh Collider with no mesh.
        static bool Collides(GameObject go) => go.GetComponents<Collider>().Any(Collides);
        static bool Collides(Collider collider) => !collider.isTrigger && (!(collider is MeshCollider mesh) || mesh.sharedMesh != null);

        // Counted from the submesh index counts: no copy of the triangle array.
        static long TriangleCount(Mesh mesh)
        {
            long indices = 0;
            for (int s = 0; s < mesh.subMeshCount; s++) indices += mesh.GetIndexCount(s);
            return indices / 3;
        }

        void RemoveFromScene()
        {
            if (ctx.LodGroup == null) return;
            if (EditorUtility.IsPersistent(ctx.LodGroup.gameObject)) return;

            var existing = FindExistingCollisionObjects(ctx.LodGroup.transform);
            if (existing.Count == 0)
            {
                UvtLog.Info("No collision objects found to remove.");
                return;
            }

            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Remove Collision Meshes");
            try
            {
                foreach (var go in existing)
                    Undo.DestroyObjectImmediate(go);
            }
            finally { Undo.CollapseUndoOperations(undoGroup); }

            existingStale = true;
            UvtLog.Info($"Removed {existing.Count} collision object(s).");
        }

        /// <summary>
        /// Every collision node out of the model's files, whoever made it, with the entries the sidecars hold of them, also
        /// those of a file that has no collision node any more. The plan stays as it is: it says how to make collision, not
        /// whether there is some. The save asks as Overwrite FBX does; with no file to write, a question of its own.
        /// </summary>
        void RemoveFromFile()
        {
            if (ctx?.LodGroup == null || RemoveFromFileBlockedBy != null) return;
            var staged = StagedRemovals(out var beside);
            if (staged.Count == 0)
            {
                DropBeside(beside);
                return;
            }
            saving = true;
            removeOf = ctx.LodGroup;
            int version = resultVersion;
            ctx.Assets.SaveCollisionEntries(ctx.MeshEntries, staged, true, () => DestroyAll(staged.Values), _ =>
            {
                saving = false;
                existingStale = true;
                var end = ctx.Assets.LastToolSave;
                (removeState, removeWords) = RemovedWords(end, staged.Count, TimeNow);
                // One press for all the model's files: with none of them written, nothing kept beside another goes either.
                if (Done(end).Count > 0 && SidecarStore.ClearCollisionEntries(beside) > 0)
                    removeWords += $". The collision kept beside {Files(beside)} is dropped too";
                if (version == resultVersion)
                {
                    // What was made here is not in the file any more, if it was.
                    if (savedToFile && Done(end).Count > 0)
                    {
                        savedToFile = false;
                        saveWords = null;
                        unsaved = generatedMeshes.Count > 0;
                    }
                    StandsAsSaved();
                }
                CheckModel();
                Repaint();
            });
        }

        // The files whose collision a save takes out, each with its staged sidecar (the caller owns them), and those with
        // none in the file whose sidecar still keeps some.
        Dictionary<string, Uv2DataAsset> StagedRemovals(out List<string> beside)
        {
            var staged = new Dictionary<string, Uv2DataAsset>(StringComparer.OrdinalIgnoreCase);
            beside = new List<string>();
            foreach (string fbx in SidecarStore.FbxPaths(ctx.MeshEntries))
            {
                var data = WithNoCollision(fbx);
                if (data != null) staged[fbx] = data;
                else if (SidecarStore.CollisionCount(fbx) > 0) beside.Add(fbx);
            }
            return staged;
        }

        // The files have no collision mesh, only the sidecars keep some: once the user says so it goes from there, and no
        // FBX is written.
        void DropBeside(List<string> files)
        {
            if (files.Count == 0)
            {
                // The sidecar went meanwhile (deleted in the Project window raises no event here): what is said is read again.
                existingStale = true;
                Repaint();
                return;
            }
            removeOf = ctx.LodGroup;
            if (UiDialogs.Ask("Remove Collision", $"Drop the collision kept beside {Files(files)}?\n\n" +
                    "No FBX is changed: there is no collision mesh in it. The settings the collision was made by stay. Undo does not bring it back.", "Remove", "Cancel"))
            {
                SidecarStore.ClearCollisionEntries(files);
                (removeState, removeWords) = (UiState.Ok, $"The collision kept beside {Files(files)} is dropped, {TimeNow}");
                existingStale = partRowsStale = true;
            }
            else (removeState, removeWords) = (UiState.NotRun, "Not removed: the collision beside the FBX is kept");
            Repaint();
        }

        // The file's sidecar, staged with none of its collision and every collision node of the file to take out; null
        // where the file has none. The caller owns it.
        static Uv2DataAsset WithNoCollision(string fbx)
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbx);
            if (model == null) return null;
            var nodes = FindExistingCollisionObjects(model.transform);
            if (nodes.Count == 0) return null;
            var saved = SidecarStore.Load(fbx);
            var data = saved != null ? UnityEngine.Object.Instantiate(saved) : ScriptableObject.CreateInstance<Uv2DataAsset>();
            data.collisionEntries.Clear();
            var removals = new CollisionRemovals();
            foreach (var node in nodes) removals.handMade.Add(CollisionHierarchyAnalyzer.RelativePath(model.transform, node.transform));
            data.collisionRemovals = removals;
            return data;
        }

        static List<GameObject> FindExistingCollisionObjects(Transform root)
        {
            var result = new List<GameObject>();
            var pending = new Stack<Transform>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                var parent = pending.Pop();
                for (int i = 0; i < parent.childCount; i++)
                {
                    var child = parent.GetChild(i);
                    if (MeshNaming.IsCollision(child.name))
                        result.Add(child.gameObject);
                    else pending.Push(child);
                }
            }
            return result;
        }
    }
}
