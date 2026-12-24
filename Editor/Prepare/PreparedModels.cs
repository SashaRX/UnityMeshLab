// PreparedModels.cs — which models had LODs or collision written into their FBX by an Apply, and which of them came
// back without: exporting over the old file is how an artist changes a model, and the new file holds only what the 3D
// program knows of. The prefab made from it then points at nodes that are gone, and nothing in Unity says so.
//
// A note per model stands under Library/ (this computer's, as every import is): written when an Apply made the parts,
// looked at after each import of that model (PrepareOnImportWatcher), moved and dropped with it. A model whose parts
// are gone is named in the log once and stands in Lost until it is prepared again, exported with parts of its own, or
// dismissed: the Prepare tab offers to prepare it again. Nothing is prepared by itself.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class PreparedModels
    {
        const string NotesFolder = "MeshLabPrepared";

        /// <summary>What an Apply wrote into a model's FBX, and whether the file has come back without some of it.</summary>
        [Serializable]
        internal sealed class Note
        {
            public string path;
            public bool lods;
            public bool collision;
            public bool lost;

            /// <summary>What of it a model with <paramref name="hasLods"/> and <paramref name="hasCollision"/> has no more ("LODs and collision"); null for nothing.</summary>
            internal string Missing(bool hasLods, bool hasCollision)
            {
                bool noLods = lods && !hasLods, noCollision = collision && !hasCollision;
                if (noLods && noCollision) return "LODs and collision";
                if (noLods) return "LODs";
                return noCollision ? "collision" : null;
            }
        }

        /// <summary>Raised when <see cref="Lost"/> may have changed.</summary>
        internal static event Action Changed;

        // Read once after a reload: a file is asked for again only when a note was written.
        static List<string> lostModels;

        /// <summary>The models whose new export has none of the LODs or collision an Apply had added, by path.</summary>
        internal static IReadOnlyList<string> Lost => lostModels ??= All().Where(note => note.lost).Select(note => note.path)
            .OrderBy(path => path, StringComparer.Ordinal).ToList();

        static string Folder => Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Library", NotesFolder);

        static string FileOf(string path) => Path.Combine(Folder, Hash128.Compute(path) + ".json");

        /// <summary>After an Apply: what it wrote into the model's FBX is noted, over what an earlier one did.</summary>
        internal static void Applied(PrepareResult result)
        {
            bool lods = Wrote(result, LodStep.StepName), collision = Wrote(result, CollisionStep.StepName);
            if (!lods && !collision) return;
            string path = result.Target.ModelPath;
            if (path == null) return;
            // The LOD step's change may be the names of the source nodes alone: LODs it did not write cannot be lost.
            lods = lods && ModelLods.Has(path, out _);
            if (!lods && !collision) return;
            var note = Read(FileOf(path)) ?? new Note { path = path };
            note.lods |= lods;
            note.collision |= collision;
            // What the run did not make again is looked at anew: a part it left out may still be missing.
            note.lost = MissingOf(note) != null;
            Write(note);
        }

        // The part itself: a LOD step that was stopped once it had named the source nodes changed the file and made no LODs.
        static bool Wrote(PrepareResult result, string step)
            => result.Steps.Any(s => s.Step.Name == step && s.Made && s.Report.Lines.Any(l => l.level == PrepareLevel.Changed && l.check == step));

        /// <summary>
        /// In the main editor, after imports: a noted model that was moved keeps its note, a deleted one loses it, and one
        /// that was imported is looked at once the imports are over.
        /// </summary>
        internal static void AfterImports(IReadOnlyList<string> imported, IReadOnlyList<string> deleted, IReadOnlyList<string> moved, IReadOnlyList<string> movedFrom)
        {
            if (AssetDatabase.IsAssetImportWorkerProcess() || !Directory.Exists(Folder)) return;
            for (int i = 0; i < Math.Min(moved.Count, movedFrom.Count); i++)
            {
                var note = Read(FileOf(movedFrom[i]));
                if (note == null) continue;
                Forget(movedFrom[i]);
                note.path = moved[i];
                Write(note);
            }
            foreach (string path in deleted) Forget(path);
            var noted = imported.Where(path => File.Exists(FileOf(path))).ToList();
            if (noted.Count > 0) UiLater.Run(() => LookAt(noted));
        }

        // The import an Apply's own write causes ends here too: the parts are there then, or are being made by the run.
        static void LookAt(IReadOnlyList<string> paths)
        {
            var gone = new List<string>();
            foreach (string path in paths)
            {
                var note = Read(FileOf(path));
                if (note == null) continue;
                string missing = MissingOf(note);
                if (missing != null && !note.lost) gone.Add($"'{path}' (its {missing})");
                if (note.lost == (missing != null)) continue;
                note.lost = missing != null;
                Write(note);
            }
            if (gone.Count > 0)
                UvtLog.Warn($"[{PrepareRunner.Tag}] exported again without what Prepare had added to the FBX: {string.Join(", ", gone)}. "
                    + "Its prefab has lost these parts too: prepare it again from the Prepare tab");
        }

        static string MissingOf(Note note) => note.Missing(ModelLods.Has(note.path, out _), ModelCollision.Has(note.path, out _));

        /// <summary>The model is no longer looked after: it was deleted, or its new export is meant to be as it is.</summary>
        internal static void Forget(string path)
        {
            string file = FileOf(path);
            if (!File.Exists(file)) return;
            try { File.Delete(file); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                UvtLog.Verbose($"[{PrepareRunner.Tag}] the note of the prepared model '{path}' was not removed: {error.Message}");
            }
            Told();
        }

        static void Told()
        {
            lostModels = null;
            Changed?.Invoke();
        }

        static IEnumerable<Note> All()
            => Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*.json").Select(Read).Where(note => note != null) : Enumerable.Empty<Note>();

        static Note Read(string file)
        {
            if (!File.Exists(file)) return null;
            try
            {
                var note = JsonUtility.FromJson<Note>(File.ReadAllText(file));
                return string.IsNullOrEmpty(note?.path) ? null : note;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException)
            {
                UvtLog.Verbose($"[{PrepareRunner.Tag}] a note of a prepared model was not read: {error.Message}");
                return null;
            }
        }

        static void Write(Note note)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                WholeFile.WriteAllText(FileOf(note.path), JsonUtility.ToJson(note));
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                UvtLog.Warn($"[{PrepareRunner.Tag}] '{note.path}' could not be noted as prepared: a later export without its LODs or collision will go unnoticed. {error.Message}");
            }
            Told();
        }
    }
}
