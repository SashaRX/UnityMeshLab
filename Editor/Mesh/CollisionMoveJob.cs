// CollisionMoveJob.cs — collision put at a model's origin, or back, over the models chosen, as one job: the menu items of
// FbxCollisionPlacement (in the FBX) and CollisionRootPlacement (on import, through the sidecar). A model after another, each
// in the steps its class gives; what the project's prefabs are made of is read once for them all.

using System;
using System.Collections.Generic;
using System.IO;

namespace SashaRX.UnityMeshLab
{
    internal static class CollisionMoveJob
    {
        /// <summary>
        /// Moves the collision of <paramref name="paths"/> by <paramref name="move"/>, the steps over one model. A Cancel
        /// leaves the model at work as it was, unless its file or sidecar is changed by then: what uses its collision is
        /// kept in place first. False when another operation holds the editor: nothing has run then, and the reason is logged.
        /// </summary>
        internal static bool Start(string title, IReadOnlyList<string> paths, Func<string, CollisionConsumers.ProjectPrefabs, IEnumerator<float>> move)
        {
            if (paths.Count == 0) return false;
            int over = 0;
            IEnumerator<float> Steps()
            {
                using var project = new CollisionConsumers.ProjectPrefabs();
                project.WatchProject();
                for (; over < paths.Count; over++)
                {
                    float Share(float done) => (over + done) / paths.Count;
                    UvProgress.SetPhase($"{Path.GetFileName(paths[over])}{(paths.Count > 1 ? $" ({over + 1} of {paths.Count})" : "")}", Share(0f));
                    // Unity tells of a change some frames after it was made: what was changed before this model (by the user, by
                    // the model before it) must not count as one made while this model is at work.
                    for (int frame = 0; frame < SettleFrames; frame++)
                    {
                        UiJob.RestOfFrame();
                        yield return Share(0f);
                    }
                    using var steps = move(paths[over], project);
                    while (steps.MoveNext()) yield return Share(steps.Current);
                }
            }
            var job = new UiJob(title).InSlices("Moving collision", Steps).Then((outcome, _) =>
            {
                if (outcome == UiJobOutcome.Cancelled && paths.Count > 1)
                    UvtLog.Info($"[Collision] {title}: stopped after {over} of {paths.Count} models; the rest are as they were.");
            });
            if (job.Start()) return true;
            UvtLog.Warn($"[Collision] {title} was not started: {UiJob.BusyReason ?? "another operation holds the editor"}");
            return false;
        }

        const int SettleFrames = 3;
    }
}
