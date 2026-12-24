// CollisionMeshToolPlans.cs — the plans of the Collision tab that no sidecar holds: the method chosen for each part
// of a model, kept as a file per model under Library/, so that they are there again after the window is closed and
// after Unity is. A project with sidecars on keeps a plan with the collision it made; this one is what the user
// chose since, and in a project without sidecars all there is.

using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class CollisionMeshToolPlans
    {
        [Serializable]
        sealed class Kept
        {
            // The sidecar's plan this one was changed from, as text; empty for a model with none.
            public string saved = "";
            public CollisionPlan.Model plan = new CollisionPlan.Model();
        }

        static string Folder => Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/MeshLab/CollisionPlans"));

        /// <summary>Where the plan of the model at <paramref name="model"/> is kept, by its GUID (a moved file keeps its plan); null for no asset.</summary>
        internal static string PathOf(string model)
        {
            string guid = string.IsNullOrEmpty(model) ? null : AssetDatabase.AssetPathToGUID(model);
            return string.IsNullOrEmpty(guid) ? null : Path.Combine(Folder, guid + ".json");
        }

        /// <summary>
        /// The plan kept in <paramref name="file"/>, or null: there is none, it cannot be read, or the sidecar's plan
        /// (<paramref name="saved"/>) is no longer the one it was changed from, when the sidecar's is the later word
        /// (a colleague's, through version control).
        /// </summary>
        internal static CollisionPlan.Model Load(string file, CollisionPlan.Model saved)
        {
            if (file == null || !File.Exists(file)) return null;
            try
            {
                var kept = JsonUtility.FromJson<Kept>(File.ReadAllText(file));
                return kept?.plan != null && Plain(kept.saved) == Text(saved) ? kept.plan : null;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException)
            {
                UvtLog.Warn("[Collision] The methods chosen for the model's parts could not be read: " + error.Message);
                return null;
            }
        }

        /// <summary>
        /// Keeps <paramref name="plan"/> in <paramref name="file"/>. One that says what the sidecar's says, or nothing
        /// where there is no sidecar, needs no file of its own: the file goes.
        /// </summary>
        internal static void Save(string file, CollisionPlan.Model plan, CollisionPlan.Model saved)
        {
            if (file == null) return;
            try
            {
                string text = Text(plan), before = Text(saved);
                if (text == before)
                {
                    if (File.Exists(file)) File.Delete(file);
                    return;
                }
                WholeFile.WriteAllText(file, JsonUtility.ToJson(new Kept { saved = before, plan = plan }, true));
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                UvtLog.Warn("[Collision] The methods chosen for the model's parts could not be kept: " + error.Message);
            }
        }

        // The plan written down as text, as this version writes it: one of a version before has fewer fields and says the same.
        static string Plain(string text) => string.IsNullOrEmpty(text) ? "" : Text(JsonUtility.FromJson<CollisionPlan.Model>(text));

        // A plan that sets nothing is no plan, whether the sidecar holds an empty one or none.
        static string Text(CollisionPlan.Model plan) => plan != null && CollisionPlan.SetsAnything(plan) ? JsonUtility.ToJson(plan) : "";
    }
}
